using System.Text.Json;
using GravirGlyph.Api.Glyphs;
using Npgsql;

namespace GravirGlyph.Api.Puzzles;

public sealed record ImportResult(int ImportedCount, int FixedCount, IReadOnlyList<DateOnly> MissingUpcomingDates);

public static class PuzzleImporter
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static PuzzleManifest ParseManifest(string json) =>
        JsonSerializer.Deserialize<PuzzleManifest>(json, JsonOpts)
        ?? throw new InvalidOperationException("Manifest JSON was empty or invalid.");

    public static void ValidateManifest(PuzzleManifest manifest, GlyphSet glyphSet, string? audioDir, bool requireAudioDir = false)
    {
        if (manifest.GlyphSetVersion != glyphSet.Data.Version)
            throw new InvalidOperationException(
                $"Manifest glyphSetVersion ({manifest.GlyphSetVersion}) does not match loaded glyph set ({glyphSet.Data.Version}).");

        if (requireAudioDir && (string.IsNullOrWhiteSpace(audioDir) || !Directory.Exists(audioDir)))
            throw new DirectoryNotFoundException($"Audio directory not found: '{audioDir}'. Pass --skip-audio-check to bypass.");

        var checkAudio = !string.IsNullOrWhiteSpace(audioDir) && Directory.Exists(audioDir);
        var seenNumbers = new HashSet<int>();
        var seenDates = new HashSet<DateOnly>();

        foreach (var p in manifest.Puzzles)
        {
            if (!seenNumbers.Add(p.Number))
                throw new InvalidOperationException($"Duplicate puzzle number #{p.Number} in manifest.");
            if (!seenDates.Add(p.PublishDate))
                throw new InvalidOperationException($"Duplicate publishDate {p.PublishDate:yyyy-MM-dd} in manifest.");
            if (p.Slots.Count == 0)
                throw new InvalidOperationException($"Puzzle #{p.Number} must have at least one slot.");

            foreach (var s in p.Slots)
            {
                if (s.Onset is not null && !glyphSet.HasConsonant(s.Onset))
                    throw new InvalidOperationException($"Puzzle #{p.Number}: unknown onset glyph '{s.Onset}'.");
                if (!glyphSet.HasVowel(s.Nucleus))
                    throw new InvalidOperationException($"Puzzle #{p.Number}: unknown nucleus glyph '{s.Nucleus}'.");
                if (s.Coda is not null && !glyphSet.HasConsonant(s.Coda))
                    throw new InvalidOperationException($"Puzzle #{p.Number}: unknown coda glyph '{s.Coda}'.");
                if (s.Rhythm is not ("short" or "long"))
                    throw new InvalidOperationException($"Puzzle #{p.Number}: invalid rhythm '{s.Rhythm}'.");
            }

            if (checkAudio)
            {
                var clipFile = Path.Combine(audioDir!, $"{p.ClipId}.m4a");
                if (!File.Exists(clipFile))
                    throw new InvalidOperationException($"Puzzle #{p.Number}: missing audio clip {clipFile}.");
            }
        }
    }

    public static async Task<ImportResult> ImportAsync(
        NpgsqlDataSource db,
        PuzzleManifest manifest,
        GlyphSet glyphSet,
        DateTime utcNow,
        string? audioDir,
        bool allowFix = false,
        bool requireAudioDir = false)
    {
        ValidateManifest(manifest, glyphSet, audioDir, requireAudioDir);

        var utcToday = DateOnly.FromDateTime(utcNow);
        // Freeze any puzzle already live anywhere on Earth (up to UTC+14).
        var freezeCutoff = DateWindow.FreezeCutoffDate(utcNow);

        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        var imported = 0;
        var fixedCount = 0;

        try
        {
            foreach (var p in manifest.Puzzles)
            {
                var acceptedNorm = p.Accepted.ToArray();

                ExistingPuzzle? existing = null;
                await using (var checkCmd = new NpgsqlCommand("""
                    SELECT publish_date, heard, answer, accepted, clip_id
                    FROM puzzles
                    WHERE number = $1
                    """, conn, tx))
                {
                    checkCmd.Parameters.AddWithValue(p.Number);
                    await using var r = await checkCmd.ExecuteReaderAsync();
                    if (await r.ReadAsync())
                    {
                        existing = new ExistingPuzzle(
                            r.GetFieldValue<DateOnly>(0),
                            r.GetString(1),
                            r.GetString(2),
                            r.GetFieldValue<string[]>(3),
                            r.GetString(4)
                        );
                    }
                }

                if (existing is not null && existing.PublishDate <= freezeCutoff)
                {
                    var existingSlots = await LoadExistingSlotsAsync(conn, tx, p.Number);
                    var slotsChanged = !SlotsEqual(existingSlots, p.Slots);

                    var coreChanged =
                        existing.PublishDate != p.PublishDate ||
                        existing.Heard != p.Heard ||
                        existing.Answer != p.Answer ||
                        existing.ClipId != p.ClipId ||
                        slotsChanged;

                    var acceptedChanged = !existing.Accepted.SequenceEqual(acceptedNorm);

                    if (coreChanged)
                        throw new InvalidOperationException(
                            $"Puzzle #{p.Number} ({existing.PublishDate:yyyy-MM-dd}) is frozen (live in UTC+14); core fields and slots cannot be changed.");

                    if (acceptedChanged)
                    {
                        if (!allowFix)
                            throw new InvalidOperationException(
                                $"Puzzle #{p.Number} ({existing.PublishDate:yyyy-MM-dd}) is frozen; pass --fix to update accepted alternates.");

                        await using var fixCmd = new NpgsqlCommand("""
                            UPDATE puzzles
                            SET accepted = $2, updated_at = now()
                            WHERE number = $1
                            """, conn, tx);
                        fixCmd.Parameters.AddWithValue(p.Number);
                        fixCmd.Parameters.AddWithValue(acceptedNorm);
                        await fixCmd.ExecuteNonQueryAsync();

                        await using var auditCmd = new NpgsqlCommand("""
                            INSERT INTO import_audit (puzzle_number, note)
                            VALUES ($1, $2)
                            """, conn, tx);
                        auditCmd.Parameters.AddWithValue(p.Number);
                        auditCmd.Parameters.AddWithValue($"--fix updated accepted ({acceptedNorm.Length} entries)");
                        await auditCmd.ExecuteNonQueryAsync();

                        fixedCount++;
                    }

                    continue;
                }

                await using (var upsertCmd = new NpgsqlCommand("""
                    INSERT INTO puzzles (
                        number, publish_date, heard, answer, accepted, clip_id,
                        glyph_set_version, scoring_version
                    ) VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
                    ON CONFLICT (number) DO UPDATE SET
                        publish_date = EXCLUDED.publish_date,
                        heard = EXCLUDED.heard,
                        answer = EXCLUDED.answer,
                        accepted = EXCLUDED.accepted,
                        clip_id = EXCLUDED.clip_id,
                        glyph_set_version = EXCLUDED.glyph_set_version,
                        scoring_version = EXCLUDED.scoring_version,
                        updated_at = now()
                    """, conn, tx))
                {
                    upsertCmd.Parameters.AddWithValue(p.Number);
                    upsertCmd.Parameters.AddWithValue(p.PublishDate);
                    upsertCmd.Parameters.AddWithValue(p.Heard);
                    upsertCmd.Parameters.AddWithValue(p.Answer);
                    upsertCmd.Parameters.AddWithValue(acceptedNorm);
                    upsertCmd.Parameters.AddWithValue(p.ClipId);
                    upsertCmd.Parameters.AddWithValue(manifest.GlyphSetVersion);
                    upsertCmd.Parameters.AddWithValue(manifest.ScoringVersion);
                    await upsertCmd.ExecuteNonQueryAsync();
                }

                await using (var delSlots = new NpgsqlCommand(
                    "DELETE FROM puzzle_slots WHERE puzzle_number = $1;", conn, tx))
                {
                    delSlots.Parameters.AddWithValue(p.Number);
                    await delSlots.ExecuteNonQueryAsync();
                }

                for (var idx = 0; idx < p.Slots.Count; idx++)
                {
                    var s = p.Slots[idx];
                    await using var slotCmd = new NpgsqlCommand("""
                        INSERT INTO puzzle_slots (puzzle_number, idx, onset, nucleus, coda, rhythm, contour)
                        VALUES ($1, $2, $3, $4, $5, $6, $7)
                        """, conn, tx);
                    slotCmd.Parameters.AddWithValue(p.Number);
                    slotCmd.Parameters.AddWithValue((short)idx);
                    slotCmd.Parameters.AddWithValue((object?)s.Onset ?? DBNull.Value);
                    slotCmd.Parameters.AddWithValue(s.Nucleus);
                    slotCmd.Parameters.AddWithValue((object?)s.Coda ?? DBNull.Value);
                    slotCmd.Parameters.AddWithValue(s.Rhythm);
                    slotCmd.Parameters.AddWithValue((float)s.Contour);
                    await slotCmd.ExecuteNonQueryAsync();
                }

                imported++;
            }

            var covered = new HashSet<DateOnly>();
            await using (var gapCmd = new NpgsqlCommand("""
                SELECT publish_date FROM puzzles
                WHERE publish_date >= $1 AND publish_date < $2
                """, conn, tx))
            {
                gapCmd.Parameters.AddWithValue(utcToday);
                gapCmd.Parameters.AddWithValue(utcToday.AddDays(14));
                await using var r = await gapCmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                    covered.Add(r.GetFieldValue<DateOnly>(0));
            }

            await tx.CommitAsync();

            var missing = Enumerable.Range(0, 14)
                .Select(utcToday.AddDays)
                .Where(d => !covered.Contains(d))
                .ToList();

            return new ImportResult(imported, fixedCount, missing);
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    private static async Task<List<PuzzleSlot>> LoadExistingSlotsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, int puzzleNumber)
    {
        var list = new List<PuzzleSlot>();
        await using var cmd = new NpgsqlCommand("""
            SELECT onset, nucleus, coda, rhythm, contour
            FROM puzzle_slots
            WHERE puzzle_number = $1
            ORDER BY idx ASC;
            """, conn, tx);
        cmd.Parameters.AddWithValue(puzzleNumber);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new PuzzleSlot(
                r.IsDBNull(0) ? null : r.GetString(0),
                r.GetString(1),
                r.IsDBNull(2) ? null : r.GetString(2),
                r.GetString(3),
                r.GetFloat(4)
            ));
        }
        return list;
    }

    private static bool SlotsEqual(IReadOnlyList<PuzzleSlot> a, IReadOnlyList<PuzzleSlot> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Onset != b[i].Onset ||
                a[i].Nucleus != b[i].Nucleus ||
                a[i].Coda != b[i].Coda ||
                a[i].Rhythm != b[i].Rhythm ||
                Math.Abs(a[i].Contour - b[i].Contour) > 0.001)
            {
                return false;
            }
        }
        return true;
    }

    private sealed record ExistingPuzzle(
        DateOnly PublishDate,
        string Heard,
        string Answer,
        string[] Accepted,
        string ClipId
    );
}

using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace GravirGlyph.Api.Db;

public static class Migrator
{
    private const long MigrationAdvisoryLockKey = 8419205123456789L;

    public static string ComputeChecksum(string sql)
    {
        var normalized = sql.Replace("\r\n", "\n").Replace("\r", "\n");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    public static async Task<IReadOnlyList<string>> ApplyAsync(NpgsqlDataSource db, string migrationsDir)
    {
        if (!Directory.Exists(migrationsDir))
            throw new DirectoryNotFoundException($"Migrations directory not found: {migrationsDir}");

        await using var conn = await db.OpenConnectionAsync();

        // Serialize concurrent startup / CLI `import` invocations against the same database.
        await using (var lockCmd = new NpgsqlCommand("SELECT pg_advisory_lock($1);", conn))
        {
            lockCmd.Parameters.AddWithValue(MigrationAdvisoryLockKey);
            await lockCmd.ExecuteNonQueryAsync();
        }

        try
        {
            await using (var initCmd = new NpgsqlCommand("""
                CREATE TABLE IF NOT EXISTS schema_migrations (
                    version    text PRIMARY KEY,
                    checksum   text NULL,
                    applied_at timestamptz NOT NULL DEFAULT now()
                );
                ALTER TABLE schema_migrations ADD COLUMN IF NOT EXISTS checksum text NULL;
                """, conn))
            {
                await initCmd.ExecuteNonQueryAsync();
            }

            var applied = new Dictionary<string, string?>(StringComparer.Ordinal);
            await using (var listCmd = new NpgsqlCommand("SELECT version, checksum FROM schema_migrations;", conn))
            await using (var reader = await listCmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                    applied[reader.GetString(0)] = reader.IsDBNull(1) ? null : reader.GetString(1);
            }

            var files = Directory.GetFiles(migrationsDir, "*.sql")
                .OrderBy(Path.GetFileName, StringComparer.Ordinal)
                .ToList();

            var newlyApplied = new List<string>();
            foreach (var file in files)
            {
                var version = Path.GetFileName(file);
                var sql = await File.ReadAllTextAsync(file);
                var checksum = ComputeChecksum(sql);

                if (applied.TryGetValue(version, out var existingChecksum))
                {
                    if (existingChecksum is not null && !string.Equals(existingChecksum, checksum, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException(
                            $"Migration '{version}' checksum mismatch (expected {existingChecksum}, found {checksum}). " +
                            "Applied migrations must not be edited in place; add a new numbered migration or reset your dev DB with `docker compose down -v`.");
                    }
                    continue;
                }

                await using var tx = await conn.BeginTransactionAsync();
                try
                {
                    await using (var runCmd = new NpgsqlCommand(sql, conn, tx))
                        await runCmd.ExecuteNonQueryAsync();

                    await using (var markCmd = new NpgsqlCommand(
                        "INSERT INTO schema_migrations (version, checksum) VALUES ($1, $2);", conn, tx))
                    {
                        markCmd.Parameters.AddWithValue(version);
                        markCmd.Parameters.AddWithValue(checksum);
                        await markCmd.ExecuteNonQueryAsync();
                    }

                    await tx.CommitAsync();
                    newlyApplied.Add(version);
                }
                catch
                {
                    await tx.RollbackAsync();
                    throw;
                }
            }

            return newlyApplied;
        }
        finally
        {
            // Never mask the original exception if the DB connection already dropped.
            try
            {
                await using var unlockCmd = new NpgsqlCommand("SELECT pg_advisory_unlock($1);", conn);
                unlockCmd.Parameters.AddWithValue(MigrationAdvisoryLockKey);
                await unlockCmd.ExecuteNonQueryAsync();
            }
            catch
            {
                // Advisory lock is automatically released when the Postgres session closes.
            }
        }
    }
}

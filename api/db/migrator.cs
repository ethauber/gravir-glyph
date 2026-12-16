using Npgsql;

namespace GravirGlyph.Api.Db;

public static class Migrator
{
    private const long MigrationAdvisoryLockKey = 8419205123456789L;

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
                    applied_at timestamptz NOT NULL DEFAULT now()
                );
                """, conn))
            {
                await initCmd.ExecuteNonQueryAsync();
            }

            var applied = new HashSet<string>(StringComparer.Ordinal);
            await using (var listCmd = new NpgsqlCommand("SELECT version FROM schema_migrations;", conn))
            await using (var reader = await listCmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                    applied.Add(reader.GetString(0));
            }

            var files = Directory.GetFiles(migrationsDir, "*.sql")
                .OrderBy(Path.GetFileName, StringComparer.Ordinal)
                .ToList();

            var newlyApplied = new List<string>();
            foreach (var file in files)
            {
                var version = Path.GetFileName(file);
                if (applied.Contains(version)) continue;

                var sql = await File.ReadAllTextAsync(file);
                await using var tx = await conn.BeginTransactionAsync();
                try
                {
                    await using (var runCmd = new NpgsqlCommand(sql, conn, tx))
                        await runCmd.ExecuteNonQueryAsync();

                    await using (var markCmd = new NpgsqlCommand(
                        "INSERT INTO schema_migrations (version) VALUES ($1);", conn, tx))
                    {
                        markCmd.Parameters.AddWithValue(version);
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
            await using var unlockCmd = new NpgsqlCommand("SELECT pg_advisory_unlock($1);", conn);
            unlockCmd.Parameters.AddWithValue(MigrationAdvisoryLockKey);
            await unlockCmd.ExecuteNonQueryAsync();
        }
    }
}

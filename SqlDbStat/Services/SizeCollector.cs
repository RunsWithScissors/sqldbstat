using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

namespace SqlDbStat.Services
{
    /// <summary>
    /// Runs the read-only scan against a server and returns one v2 snapshot: tables split by
    /// index (with usage), data and log files, drive space, and when SQL Server started.
    ///
    /// Safety rules:
    ///   * Read-only DMV and catalog queries only (see SqlQueries).
    ///   * A 5-second lock timeout: a database that would make us wait is skipped.
    ///   * A failure in one database never stops the scan, and a missing server-level
    ///     permission (VIEW SERVER STATE) only blanks the parts that need it.
    /// </summary>
    public static class SizeCollector
    {
        #region Fields

        private const int CONNECT_TIMEOUT_SECONDS = 15;
        private const int COMMAND_TIMEOUT_SECONDS = 120;
        private const string APPLICATION_NAME = "SQL DbStat (SSMS)";
        private const string SCOPE_INSTANCE = "instance";

        #endregion

        #region Methods

        /// <summary>
        /// Scans the server. If <paramref name="singleDatabase"/> is null, sweeps every
        /// accessible database; otherwise measures just that one.
        /// </summary>
        public static async Task<ScanSnapshot> CollectAsync(
            string connectionString,
            string singleDatabase,
            bool includeSystemDatabases,
            IProgress<string> progress,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new ArgumentException("A connection string is required.", nameof(connectionString));

            var csb = new SqlConnectionStringBuilder(connectionString)
            {
                ConnectTimeout = CONNECT_TIMEOUT_SECONDS,
                CommandTimeout = COMMAND_TIMEOUT_SECONDS,
                ApplicationName = APPLICATION_NAME
            };

            var snapshot = new ScanSnapshot
            {
                Server = csb.DataSource,
                Scope = singleDatabase ?? SCOPE_INSTANCE,
                ScannedAtUtc = DateTime.UtcNow
            };

            using (var conn = new SqlConnection(csb.ConnectionString))
            {
                await conn.OpenAsync(ct).ConfigureAwait(false);
                await ExecuteAsync(conn, SqlQueries.SET_LOCK_TIMEOUT, ct).ConfigureAwait(false);

                snapshot.SqlServerStartUtc = await TryReadServerStartAsync(conn, ct).ConfigureAwait(false);
                var fileDrives = await TryReadVolumesAsync(conn, snapshot.Volumes, ct).ConfigureAwait(false);

                var databases = string.IsNullOrEmpty(singleDatabase)
                    ? await ReadDatabaseListAsync(conn, includeSystemDatabases, ct).ConfigureAwait(false)
                    : new List<string> { singleDatabase };

                bool usageReadable = true;
                for (int i = 0; i < databases.Count; i++)
                {
                    string db = databases[i];
                    ct.ThrowIfCancellationRequested();
                    progress?.Report($"Measuring {db}…");
                    try
                    {
                        conn.ChangeDatabase(db);

                        var tablesByObject = await ReadIndexSizesAsync(conn, db, ct).ConfigureAwait(false);
                        var usage = usageReadable
                            ? await TryApplyUsageAsync(conn, tablesByObject, ct).ConfigureAwait(false)
                            : UsageResult.PermissionDenied;
                        // A permission error holds for every database; anything else only for this one.
                        if (usage == UsageResult.PermissionDenied) usageReadable = false;
                        if (usage != UsageResult.Read) ClearUsage(tablesByObject.Values);

                        var files = await ReadDatabaseFilesAsync(conn, db, fileDrives, ct).ConfigureAwait(false);

                        // Only add a database's results once all of its queries have worked.
                        snapshot.Tables.AddRange(tablesByObject.Values);
                        snapshot.Files.AddRange(files);
                        snapshot.Databases.Add(new DatabaseEntry { Name = db });
                    }
                    catch (Exception ex) when (ex is SqlException || (ex is InvalidOperationException && conn.State != ConnectionState.Open))
                    {
                        string reason = ex is SqlException sqlEx ? SnapshotMath.SkipReason(sqlEx.Number, sqlEx.Message) : ex.Message;
                        progress?.Report($"Skipped {db}: {reason}");
                        snapshot.Databases.Add(new DatabaseEntry { Name = db, Skipped = reason });

                        // A severe error closes the connection. Keep what was measured and list
                        // the rest as skipped, instead of failing the whole scan.
                        if (conn.State != ConnectionState.Open)
                        {
                            SnapshotMath.SkipRemaining(snapshot.Databases, databases.Skip(i + 1));
                            progress?.Report($"Lost the connection to {snapshot.Server}; showing what was measured.");
                            break;
                        }
                        snapshot.Files.AddRange(await TryReadMasterFilesAsync(conn, db, fileDrives, ct).ConfigureAwait(false));
                    }
                }
            }

            progress?.Report($"Collected {snapshot.Tables.Count} tables from {snapshot.Server}.");
            return snapshot;
        }

        private static async Task ExecuteAsync(SqlConnection conn, string sql, CancellationToken ct)
        {
            using (var cmd = new SqlCommand(sql, conn))
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        private static async Task<DateTime?> TryReadServerStartAsync(SqlConnection conn, CancellationToken ct)
        {
            try
            {
                using (var cmd = new SqlCommand(SqlQueries.SERVER_START_UTC, conn))
                {
                    var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                    return value is DateTime start ? DateTime.SpecifyKind(start, DateTimeKind.Utc) : (DateTime?)null;
                }
            }
            catch (SqlException)
            {
                return null;   // no VIEW SERVER STATE: uptime shows as unknown
            }
        }

        // Fills `volumes` (one per mount point) and returns the drive for each (database, file_id).
        private static async Task<Dictionary<(string, int), string>> TryReadVolumesAsync(
            SqlConnection conn, List<VolumeEntry> volumes, CancellationToken ct)
        {
            var fileDrives = new Dictionary<(string, int), string>();
            try
            {
                using (var cmd = new SqlCommand(SqlQueries.FILE_VOLUMES, conn))
                using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                {
                    while (await r.ReadAsync(ct).ConfigureAwait(false))
                        SnapshotMath.ReadVolumeRow(r, fileDrives, volumes);
                }
            }
            catch (SqlException)
            {
                volumes.Clear();   // no VIEW SERVER STATE: drive columns show "—"
                fileDrives.Clear();
            }
            return fileDrives;
        }

        private static async Task<List<string>> ReadDatabaseListAsync(SqlConnection conn, bool includeSystem, CancellationToken ct)
        {
            var databases = new List<string>();
            using (var cmd = new SqlCommand(SqlQueries.DATABASE_LIST, conn))
            {
                cmd.Parameters.AddWithValue("@IncludeSystem", includeSystem ? 1 : 0);
                using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                    while (await r.ReadAsync(ct).ConfigureAwait(false))
                        databases.Add(r.GetString(0));
            }
            return databases;
        }

        // One TableEntry per object_id, with one IndexEntry per index.
        private static async Task<Dictionary<int, TableEntry>> ReadIndexSizesAsync(SqlConnection conn, string db, CancellationToken ct)
        {
            var tables = new Dictionary<int, TableEntry>();
            using (var cmd = new SqlCommand(SqlQueries.INDEX_SIZES, conn))
            using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    int objectId = r.GetInt32(2);
                    if (!tables.TryGetValue(objectId, out var table))
                    {
                        table = new TableEntry { Database = db, Schema = r.GetString(0), Table = r.GetString(1) };
                        tables.Add(objectId, table);
                    }

                    long emptyKB = r.GetInt64(8);
                    table.EmptyKB += emptyKB;   // the table's total; each index keeps its own share too
                    table.Rows += r.GetInt64(9);
                    table.Indexes.Add(new IndexEntry
                    {
                        IndexId = r.GetInt32(3),
                        Name = r.IsDBNull(4) ? null : r.GetString(4),
                        Type = r.GetString(5),
                        IsUnique = !r.IsDBNull(6) && r.GetBoolean(6),
                        UsedKB = r.GetInt64(7),
                        EmptyKB = emptyKB
                    });
                }
            }
            return tables;
        }

        private enum UsageResult { Read, Unavailable, PermissionDenied }

        // A lock timeout or a closed connection is not caught here: those skip the database.
        private static async Task<UsageResult> TryApplyUsageAsync(SqlConnection conn, Dictionary<int, TableEntry> tables, CancellationToken ct)
        {
            var usage = new Dictionary<(int, int), (long Seeks, long Scans, long Lookups, long Writes)>();
            try
            {
                using (var cmd = new SqlCommand(SqlQueries.INDEX_USAGE, conn))
                using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                    while (await r.ReadAsync(ct).ConfigureAwait(false))
                        usage[(r.GetInt32(0), r.GetInt32(1))] = (r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5));
            }
            catch (SqlException ex) when (ex.Number != SnapshotMath.LOCK_TIMEOUT_ERROR && conn.State == ConnectionState.Open)
            {
                return SnapshotMath.IsPermissionError(ex.Number) ? UsageResult.PermissionDenied : UsageResult.Unavailable;
            }

            foreach (var pair in tables)
            {
                foreach (var index in pair.Value.Indexes)
                {
                    // No row means the index hasn't been touched since SQL Server started.
                    usage.TryGetValue((pair.Key, index.IndexId), out var u);
                    index.Seeks = u.Seeks;
                    index.Scans = u.Scans;
                    index.Lookups = u.Lookups;
                    index.Reads = u.Seeks + u.Scans + u.Lookups;
                    index.Writes = u.Writes;
                }
            }
            return UsageResult.Read;
        }

        private static void ClearUsage(IEnumerable<TableEntry> tables)
        {
            foreach (var index in tables.SelectMany(t => t.Indexes))
            {
                index.Seeks = index.Scans = index.Lookups = index.Reads = index.Writes = null;
            }
        }

        private static async Task<List<FileEntry>> ReadDatabaseFilesAsync(
            SqlConnection conn, string db, Dictionary<(string, int), string> fileDrives, CancellationToken ct)
        {
            var files = new List<FileEntry>();
            using (var cmd = new SqlCommand(SqlQueries.DATABASE_FILES, conn))
            using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    int fileId = r.GetInt32(0);
                    fileDrives.TryGetValue((db, fileId), out var drive);
                    files.Add(SnapshotMath.ToFileEntry(
                        db, drive, r.GetString(1), r.GetString(2), r.GetInt64(3),
                        r.IsDBNull(4) ? (long?)null : r.GetInt64(4),
                        r.GetInt32(5), r.GetBoolean(6), r.GetInt32(7)));
                }
            }

            var logFiles = files.Where(f => f.Type == "LOG").ToList();
            long? logUsedKB = await TryReadLogUsedAsync(conn, ct).ConfigureAwait(false);
            if (logUsedKB.HasValue) SnapshotMath.SplitLogUsed(logFiles, logUsedKB.Value);
            return files;
        }

        // Its own try/catch: a refused log query leaves the log's used space unknown,
        // it does not skip the database.
        private static async Task<long?> TryReadLogUsedAsync(SqlConnection conn, CancellationToken ct)
        {
            try
            {
                using (var cmd = new SqlCommand(SqlQueries.LOG_USED, conn))
                {
                    var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                    return value is long kb ? kb : (long?)null;
                }
            }
            catch (SqlException ex) when (ex.Number != SnapshotMath.LOCK_TIMEOUT_ERROR)
            {
                return null;
            }
        }

        // Files of a skipped database, from the server-level catalog. Used space is unknown.
        private static async Task<List<FileEntry>> TryReadMasterFilesAsync(
            SqlConnection conn, string db, Dictionary<(string, int), string> fileDrives, CancellationToken ct)
        {
            var files = new List<FileEntry>();
            try
            {
                using (var cmd = new SqlCommand(SqlQueries.MASTER_FILES_FOR_DB, conn))
                {
                    cmd.Parameters.AddWithValue("@DatabaseName", db);
                    using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                    {
                        while (await r.ReadAsync(ct).ConfigureAwait(false))
                        {
                            int fileId = r.GetInt32(0);
                            fileDrives.TryGetValue((db, fileId), out var drive);
                            files.Add(SnapshotMath.ToFileEntry(
                                db, drive, r.GetString(1), r.GetString(2), r.GetInt64(3), null,
                                r.GetInt32(4), r.GetBoolean(5), r.GetInt32(6)));
                        }
                    }
                }
            }
            catch (SqlException)
            {
                // No permission to read sys.master_files: the skipped database just has no file rows.
            }
            return files;
        }

        #endregion
    }
}

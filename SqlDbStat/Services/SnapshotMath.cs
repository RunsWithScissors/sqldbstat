using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;

namespace SqlDbStat.Services
{
    /// <summary>
    /// The rules that turn raw catalog values into snapshot values. Kept free of SQL and
    /// SSMS so they can be unit-tested.
    /// </summary>
    public static class SnapshotMath
    {
        #region Fields

        public const int LOCK_TIMEOUT_ERROR = 1222;
        public const string LOCK_TIMEOUT_REASON = "Lock wait over 5 s";
        public const string CONNECTION_LOST_REASON = "Not measured: the connection to the server was lost";

        // Errors that mean "this login can't see index usage anywhere": 229 permission denied on
        // an object, 297 no permission, 300 VIEW SERVER STATE denied. Anything else (a timeout,
        // a transient error) only affects the database it happened in.
        private static readonly HashSet<int> PERMISSION_ERRORS = new HashSet<int> { 229, 297, 300 };

        // sys.database_files / sys.master_files count size, growth and max_size in 8 KB pages.
        private const int KB_PER_PAGE = 8;
        private const int MAX_SIZE_UNLIMITED = -1;
        private const int MAX_SIZE_NO_GROWTH = 0;

        #endregion

        #region Methods

        /// <summary>
        /// Builds a file entry from sys.database_files / sys.master_files values.
        /// growth is a percent when isPercentGrowth, otherwise pages; 0 means the file can't grow.
        /// maxSizePages: -1 unlimited, 0 can't grow past its current size, else pages.
        /// </summary>
        public static FileEntry ToFileEntry(string database, string drive, string name, string typeDesc,
                                            long sizeKB, long? usedKB, int growth, bool isPercentGrowth, int maxSizePages)
        {
            var entry = new FileEntry
            {
                Database = database,
                File = name,
                Type = typeDesc == "LOG" ? "LOG" : "DATA",
                Drive = drive,
                SizeKB = sizeKB,
                UsedKB = usedKB
            };

            if (growth > 0)
            {
                if (isPercentGrowth) entry.GrowthPercent = growth;
                else entry.GrowthKB = (long)growth * KB_PER_PAGE;
            }

            if (maxSizePages == MAX_SIZE_UNLIMITED) entry.MaxSizeKB = null;
            else if (maxSizePages == MAX_SIZE_NO_GROWTH) entry.MaxSizeKB = sizeKB;
            else entry.MaxSizeKB = (long)maxSizePages * KB_PER_PAGE;

            return entry;
        }

        /// <summary>
        /// sys.dm_db_log_space_usage gives one used figure for the whole log. With one log file
        /// it all goes there; with several it is split in proportion to file size, and the last
        /// file takes the rounding remainder so the parts add up exactly.
        /// </summary>
        public static void SplitLogUsed(IList<FileEntry> logFiles, long usedKB)
        {
            if (logFiles == null || logFiles.Count == 0) return;

            long totalSize = logFiles.Sum(f => f.SizeKB);
            long assigned = 0;
            for (int i = 0; i < logFiles.Count; i++)
            {
                long share;
                if (i == logFiles.Count - 1) share = usedKB - assigned;
                else if (totalSize > 0) share = usedKB * logFiles[i].SizeKB / totalSize;
                else share = usedKB / logFiles.Count;

                logFiles[i].UsedKB = share;
                assigned += share;
            }
        }

        /// <summary>
        /// Reads one SqlQueries.FILE_VOLUMES row: records which drive the file is on, and adds
        /// the volume once per mount point.
        /// </summary>
        public static void ReadVolumeRow(IDataRecord r, Dictionary<(string, int), string> fileDrives, List<VolumeEntry> volumes)
        {
            // volume_mount_point is NULL on SQL Server on Linux; that file's drive stays unknown.
            if (r.IsDBNull(0) || r.IsDBNull(2)) return;
            string db = r.GetString(0);
            int fileId = r.GetInt32(1);
            string drive = r.GetString(2);
            fileDrives[(db, fileId)] = drive;

            if (volumes.All(v => v.Drive != drive))
            {
                volumes.Add(new VolumeEntry
                {
                    Drive = drive,
                    Label = r.IsDBNull(3) ? null : r.GetString(3),
                    TotalKB = r.GetInt64(4),
                    FreeKB = r.GetInt64(5)
                });
            }
        }

        /// <summary>True when an error means the login lacks permission (see PERMISSION_ERRORS).</summary>
        public static bool IsPermissionError(int errorNumber) => PERMISSION_ERRORS.Contains(errorNumber);

        /// <summary>After the connection drops, lists the databases not reached yet as skipped,
        /// so the scan returns what it measured instead of failing outright.</summary>
        public static void SkipRemaining(List<DatabaseEntry> databases, IEnumerable<string> remaining)
        {
            foreach (string name in remaining)
                databases.Add(new DatabaseEntry { Name = name, Skipped = CONNECTION_LOST_REASON });
        }

        /// <summary>
        /// The database name in an Object Explorer URN such as
        /// Server[@Name='X']/Database[@Name='Bob''s DB']/Table[...], or null if there is none.
        /// A URN doubles a single quote inside a name, so a plain search for the next quote
        /// would cut "Bob's DB" short. Text inside quotes is skipped while looking for the
        /// marker, so a server name can't fake a Database part.
        /// </summary>
        public static string DatabaseFromUrn(string urn)
        {
            if (string.IsNullOrEmpty(urn)) return null;
            const string marker = "Database[@Name='";
            bool inQuote = false;
            for (int i = 0; i < urn.Length; i++)
            {
                if (!inQuote && (i == 0 || urn[i - 1] == '/') &&
                    string.Compare(urn, i, marker, 0, marker.Length, StringComparison.OrdinalIgnoreCase) == 0)
                    return ReadQuoted(urn, i + marker.Length);
                if (urn[i] == '\'') inQuote = !inQuote;
            }
            return null;
        }

        // Reads a quoted URN value starting just after its opening quote. Null if it never closes or is empty.
        private static string ReadQuoted(string urn, int start)
        {
            var name = new System.Text.StringBuilder();
            for (int i = start; i < urn.Length; i++)
            {
                if (urn[i] != '\'')
                {
                    name.Append(urn[i]);
                    continue;
                }
                if (i + 1 < urn.Length && urn[i + 1] == '\'')
                {
                    name.Append('\'');
                    i++;
                    continue;
                }
                return name.Length > 0 ? name.ToString() : null;
            }
            return null;
        }

        /// <summary>The reason shown for a skipped database.</summary>
        public static string SkipReason(int errorNumber, string message)
            => errorNumber == LOCK_TIMEOUT_ERROR ? LOCK_TIMEOUT_REASON : message;

        #endregion
    }
}

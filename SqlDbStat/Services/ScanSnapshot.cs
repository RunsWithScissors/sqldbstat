using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SqlDbStat.Services
{
    /// <summary>
    /// One scan of a server: the "v2 snapshot". C# builds it, the page renders it, the
    /// history folder stores it, and Compare reads it back. Property names serialize to the
    /// camelCase keys in the design doc (section 4); sizes are KB, times are UTC.
    /// </summary>
    public sealed class ScanSnapshot
    {
        #region Fields

        public const int FORMAT_VERSION = 2;

        /// <summary>The only options used to write or read a snapshot.</summary>
        public static readonly JsonSerializerOptions JSON_OPTIONS = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        #endregion

        #region Properties

        public int FormatVersion { get; set; } = FORMAT_VERSION;
        public string Server { get; set; }
        /// <summary>"instance", or the single database name that was scanned.</summary>
        public string Scope { get; set; }
        public DateTime ScannedAtUtc { get; set; }
        /// <summary>Null when sys.dm_os_sys_info can't be read (no VIEW SERVER STATE).</summary>
        public DateTime? SqlServerStartUtc { get; set; }
        public List<DatabaseEntry> Databases { get; set; } = new List<DatabaseEntry>();
        public List<TableEntry> Tables { get; set; } = new List<TableEntry>();
        public List<FileEntry> Files { get; set; } = new List<FileEntry>();
        public List<VolumeEntry> Volumes { get; set; } = new List<VolumeEntry>();

        #endregion
    }

    public sealed class DatabaseEntry
    {
        public string Name { get; set; }
        /// <summary>Why the database was skipped; left out of the JSON when it wasn't.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Skipped { get; set; }
    }

    public sealed class TableEntry
    {
        public string Database { get; set; }
        public string Schema { get; set; }
        public string Table { get; set; }
        public long Rows { get; set; }
        /// <summary>Reserved but unused pages across all of the table's indexes.</summary>
        public long EmptyKB { get; set; }
        public List<IndexEntry> Indexes { get; set; } = new List<IndexEntry>();
    }

    public sealed class IndexEntry
    {
        /// <summary>0 = heap, 1 = clustered (together: the table data), 2+ = nonclustered.</summary>
        public int IndexId { get; set; }
        /// <summary>Null for a heap.</summary>
        public string Name { get; set; }
        public string Type { get; set; }
        public bool IsUnique { get; set; }
        public long UsedKB { get; set; }
        /// <summary>Pages reserved for this index that hold no data (reserved minus used).
        /// Rebuilding this index is what gives them back to the file.</summary>
        public long EmptyKB { get; set; }
        // Usage since SQL Server started. All null when usage can't be read.
        public long? Seeks { get; set; }
        public long? Scans { get; set; }
        public long? Lookups { get; set; }
        /// <summary>Seeks + Scans + Lookups.</summary>
        public long? Reads { get; set; }
        public long? Writes { get; set; }
    }

    public sealed class FileEntry
    {
        public string Database { get; set; }
        public string File { get; set; }
        /// <summary>"DATA" or "LOG".</summary>
        public string Type { get; set; }
        /// <summary>Volume mount point, e.g. "D:\". Null when volumes can't be read.</summary>
        public string Drive { get; set; }
        public long SizeKB { get; set; }
        /// <summary>Null when unknown (e.g. the database was skipped).</summary>
        public long? UsedKB { get; set; }
        // Exactly one of these is set; both null when the file can't grow.
        public long? GrowthKB { get; set; }
        public int? GrowthPercent { get; set; }
        /// <summary>Null = unlimited.</summary>
        public long? MaxSizeKB { get; set; }
    }

    public sealed class VolumeEntry
    {
        public string Drive { get; set; }
        public string Label { get; set; }
        public long TotalKB { get; set; }
        public long FreeKB { get; set; }
    }
}

namespace SqlDbStat.Services
{
    /// <summary>
    /// Every query the scan runs. All are read-only and use only SQL Server 2012 features
    /// (no FOR JSON). Queries marked "database context" run after ChangeDatabase.
    /// </summary>
    internal static class SqlQueries
    {
        #region Fields

        // Stops the scan from waiting behind a schema change on a busy server; a database
        // that hits it (error 1222) is skipped and the scan moves on.
        public const string SET_LOCK_TIMEOUT = "SET LOCK_TIMEOUT 5000;";

        // sqlserver_start_time is the server's local time; convert with the server's own offset.
        // Needs VIEW SERVER STATE.
        public const string SERVER_START_UTC = @"
SELECT DATEADD(MINUTE, DATEDIFF(MINUTE, GETDATE(), GETUTCDATE()), sqlserver_start_time)
FROM sys.dm_os_sys_info;";

        // One row per database file with the volume it lives on. Needs VIEW SERVER STATE.
        public const string FILE_VOLUMES = @"
SELECT DB_NAME(mf.database_id) AS DatabaseName, mf.file_id, vs.volume_mount_point,
       vs.logical_volume_name, vs.total_bytes / 1024 AS TotalKB, vs.available_bytes / 1024 AS FreeKB
FROM sys.master_files mf
CROSS APPLY sys.dm_os_volume_stats(mf.database_id, mf.file_id) vs;";

        // Online, accessible databases on the instance.
        public const string DATABASE_LIST = @"
SELECT name
FROM sys.databases
WHERE state_desc = 'ONLINE'
  AND HAS_DBACCESS(name) = 1
  AND (@IncludeSystem = 1 OR database_id > 4)
ORDER BY name;";

        // Database context. One row per user-table index. EmptyKB = reserved minus used pages.
        public const string INDEX_SIZES = @"
SELECT s.name AS SchemaName, t.name AS TableName, t.object_id, i.index_id, i.name AS IndexName,
       i.type_desc, i.is_unique,
       CAST(SUM(ps.used_page_count) AS bigint) * 8                          AS UsedKB,
       CAST(SUM(ps.reserved_page_count - ps.used_page_count) AS bigint) * 8 AS EmptyKB,
       CAST(SUM(CASE WHEN ps.index_id < 2 THEN ps.row_count ELSE 0 END) AS bigint) AS [RowCount]
FROM sys.dm_db_partition_stats ps
JOIN sys.tables  t ON t.object_id = ps.object_id
JOIN sys.schemas s ON s.schema_id = t.schema_id
JOIN sys.indexes i ON i.object_id = ps.object_id AND i.index_id = ps.index_id
WHERE t.is_ms_shipped = 0
GROUP BY s.name, t.name, t.object_id, i.index_id, i.name, i.type_desc, i.is_unique;";

        // Database context. Counts since SQL Server started. Needs VIEW SERVER STATE, so it
        // runs on its own: a missing permission must never skip a whole database.
        public const string INDEX_USAGE = @"
SELECT object_id, index_id, user_seeks AS Seeks, user_scans AS Scans, user_lookups AS Lookups,
       user_updates AS Writes
FROM sys.dm_db_index_usage_stats
WHERE database_id = DB_ID();";

        // Database context. size, growth and max_size are 8 KB pages (growth is a percent
        // when is_percent_growth = 1). UsedKB only for data files; the log comes from LOG_USED.
        public const string DATABASE_FILES = @"
SELECT file_id, name, type_desc, CAST(size AS bigint) * 8 AS SizeKB,
       CASE WHEN type_desc = 'ROWS' THEN CAST(FILEPROPERTY(name, 'SpaceUsed') AS bigint) * 8 END AS UsedKB,
       growth, is_percent_growth, max_size
FROM sys.database_files
WHERE type_desc IN ('ROWS', 'LOG');";

        // Database context.
        public const string LOG_USED = @"
SELECT CAST(used_log_space_in_bytes / 1024 AS bigint)
FROM sys.dm_db_log_space_usage;";

        // Files of a database that was skipped, so the Files view still lists them.
        public const string MASTER_FILES_FOR_DB = @"
SELECT file_id, name, type_desc, CAST(size AS bigint) * 8 AS SizeKB, growth, is_percent_growth, max_size
FROM sys.master_files
WHERE database_id = DB_ID(@DatabaseName) AND type_desc IN ('ROWS', 'LOG');";

        #endregion
    }
}

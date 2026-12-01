/*==============================================================================
  SQL Server Storage Size Collector  (for the "SQL DbStat" treemap tool)
  ------------------------------------------------------------------------------
  Produces one flat row per user table across every online database on the
  instance, broken into Data / Index / Unused KB -- the same decomposition
  sp_spaceused reports, but for every table at once.

  HOW TO RUN
    1. Open in SSMS, connect to the target instance.
    2. (Optional) tweak the @Include* switches in the CONFIG section below.
    3. Execute.  The MAIN result set is what the treemap tool consumes.
    4. Copy the grid: click the top-left corner of the results grid to select
       all, then Ctrl+Shift+C (Copy with Headers).  Paste that straight into
       the tool's "Paste data" box.  (Tab-separated with a header row -- the
       tool also accepts CSV, or use Save Results As... -> .csv.)

  PERMISSIONS
    Needs VIEW SERVER STATE + at least db-level access to each database you
    want measured.  Databases it can't read are skipped with a PRINT warning.

  SAFETY
    100% read-only.  Uses sys.dm_db_partition_stats (cached page counts, no
    scans), so it's cheap even on large instances.
==============================================================================*/

SET NOCOUNT ON;

/*----------------------------- CONFIG ---------------------------------------*/
DECLARE @IncludeSystemDatabases bit = 0;   -- 1 = also measure master/model/msdb/tempdb
DECLARE @IncludeEmptyTables      bit = 1;   -- 0 = drop tables with 0 reserved pages
/*----------------------------------------------------------------------------*/

IF OBJECT_ID('tempdb..#TableSizes') IS NOT NULL DROP TABLE #TableSizes;
CREATE TABLE #TableSizes
(
    DatabaseName sysname,
    SchemaName   sysname,
    TableName    sysname,
    DataKB       bigint,
    IndexKB      bigint,
    UnusedKB     bigint,
    [RowCount]   bigint
);

DECLARE @db sysname, @sql nvarchar(max);

DECLARE db_cur CURSOR LOCAL FAST_FORWARD FOR
    SELECT name
    FROM sys.databases
    WHERE state_desc = 'ONLINE'
      AND HAS_DBACCESS(name) = 1
      AND (@IncludeSystemDatabases = 1 OR database_id > 4)   -- >4 skips master/tempdb/model/msdb
    ORDER BY name;

OPEN db_cur;
FETCH NEXT FROM db_cur INTO @db;

WHILE @@FETCH_STATUS = 0
BEGIN
    BEGIN TRY
        SET @sql = N'
USE ' + QUOTENAME(@db) + N';
INSERT INTO #TableSizes (DatabaseName, SchemaName, TableName, DataKB, IndexKB, UnusedKB, [RowCount])
SELECT
    ' + QUOTENAME(@db, '''') + N' AS DatabaseName,
    s.name AS SchemaName,
    t.name AS TableName,
    /* DataKB  = data pages (heap/clustered in-row + lob + row-overflow)               */
    CAST(SUM(CASE WHEN ps.index_id < 2
                  THEN ps.in_row_data_page_count + ps.lob_used_page_count + ps.row_overflow_used_page_count
                  ELSE ps.lob_used_page_count + ps.row_overflow_used_page_count END) AS bigint) * 8  AS DataKB,
    /* IndexKB = used pages minus data pages (i.e. nonclustered index overhead)         */
    (CAST(SUM(ps.used_page_count) AS bigint)
       - CAST(SUM(CASE WHEN ps.index_id < 2
                  THEN ps.in_row_data_page_count + ps.lob_used_page_count + ps.row_overflow_used_page_count
                  ELSE ps.lob_used_page_count + ps.row_overflow_used_page_count END) AS bigint)) * 8 AS IndexKB,
    /* UnusedKB = reserved pages minus used pages (allocated-but-empty slack)           */
    (CAST(SUM(ps.reserved_page_count) AS bigint) - CAST(SUM(ps.used_page_count) AS bigint)) * 8        AS UnusedKB,
    SUM(CASE WHEN ps.index_id < 2 THEN ps.row_count ELSE 0 END)                                        AS [RowCount]
FROM sys.dm_db_partition_stats ps
INNER JOIN sys.tables   t ON t.object_id = ps.object_id
INNER JOIN sys.schemas  s ON s.schema_id = t.schema_id
WHERE t.is_ms_shipped = 0
GROUP BY s.name, t.name'
    + CASE WHEN @IncludeEmptyTables = 1 THEN N';'
           ELSE N' HAVING SUM(ps.reserved_page_count) > 0;' END;

        EXEC sys.sp_executesql @sql;
    END TRY
    BEGIN CATCH
        PRINT 'Skipped database [' + @db + ']: ' + ERROR_MESSAGE();
    END CATCH;

    FETCH NEXT FROM db_cur INTO @db;
END

CLOSE db_cur;
DEALLOCATE db_cur;

/*=============================== MAIN RESULT =================================*/
/*  This is the grid to copy into the treemap tool (Copy with Headers).       */
SELECT
    DatabaseName,
    SchemaName,
    TableName,
    DataKB,
    IndexKB,
    UnusedKB,
    [RowCount]
FROM #TableSizes
ORDER BY (DataKB + IndexKB + UnusedKB) DESC;

/*=============================== EXTRAS ======================================*/
/*  Handy context; not required by the tool.                                  */

-- Per-database rollup (data + log file sizes on disk vs. space actually used)
SELECT
    DB_NAME(mf.database_id)                              AS DatabaseName,
    SUM(CASE WHEN mf.type_desc = 'ROWS' THEN mf.size END) * 8  AS DataFileKB,
    SUM(CASE WHEN mf.type_desc = 'LOG'  THEN mf.size END) * 8  AS LogFileKB,
    SUM(mf.size) * 8                                     AS TotalOnDiskKB
FROM sys.master_files mf
WHERE (@IncludeSystemDatabases = 1 OR mf.database_id > 4)
  AND DB_NAME(mf.database_id) IS NOT NULL
GROUP BY mf.database_id
ORDER BY TotalOnDiskKB DESC;

/*----------------------------------------------------------------------------
  OPTIONAL: JSON output instead of a grid.  Uncomment to emit a single JSON
  document (SQL Server 2016+). Some tools prefer this; the treemap tool reads
  the flat grid above, so you normally don't need this.
------------------------------------------------------------------------------
SELECT
    DatabaseName AS [database],
    SchemaName   AS [schema],
    TableName    AS [table],
    DataKB       AS dataKB,
    IndexKB      AS indexKB,
    UnusedKB     AS unusedKB,
    [RowCount]   AS rows
FROM #TableSizes
ORDER BY (DataKB + IndexKB + UnusedKB) DESC
FOR JSON PATH;
----------------------------------------------------------------------------*/

DROP TABLE #TableSizes;

# SQL DbStat — DBA views: files, index breakdown, growth, safe scanning

Date: 2026-12-01 · Status: draft for Ben's approval
Approved look: [`2026-12-01-dba-views-mockup.html`](2026-12-01-dba-views-mockup.html) (open in a browser; fake data)

## 1. Why

Today SQL DbStat answers one question: *which tables are big?* DBAs also need to know:

- **What is wasting space?** Log files and empty space inside data files don't show up at all
  today, and they are often the biggest surprise. Large indexes that are never read cost disk
  and slow down every write.
- **What grew?** "What filled the disk this month" matters more than "what is big".
- **Is it safe to run on production?** The scan must never sit waiting behind a schema change.

Goal: turn the tool from a picture of the disk into a list of things a DBA can act on.

## 2. Goals, non-goals, anti-goals

**Goals**
1. **Files & drives view** — every data and log file, used vs free, autogrowth, max size, drive
   free space, and flags for settings DBAs usually have to fix.
2. **Index breakdown** — a table splits into its table data, each nonclustered index by name,
   and empty space. Large nonclustered indexes with no reads since SQL Server last started are
   flagged as **never read**.
3. **Growth** — every scan is saved automatically; Compare colors tables by how much they changed
   since an earlier scan.
4. **Safe scanning** — a lock timeout so a busy database is skipped, not waited on; skipped
   databases and the reason are visible.
5. **Flat UI colors** in dark and light themes, per the approved mockup.
6. Rename the menu item and window title (section 9).

**Non-goals (this round)**
- Comparing files or drives between scans (tables only).
- Azure SQL Database support, memory-optimized tables, partitions, compression — separate work.
- A sortable table list, search box, right-click actions — separate work.
- Updating the standalone `sqlserver_size_collector.sql` script.

**Anti-goals — would make this a failure even if it works**
- Any write to a SQL Server. Every query stays read-only.
- A scan that blocks or slows a production server.
- Breaking paste mode: the page must still load the old seven-column data.
- Saving credentials or connection strings anywhere.

## 3. Approaches considered

**How data is collected**
- **A. One scan collects everything** — *chosen.* Index sizes and usage, files, drives and
  server start time are read in the same pass as tables. These are light DMV and catalog reads,
  so the scan is only a little slower. One code path; the Files view opens instantly; one
  snapshot holds everything, which keeps Compare simple.
- B. Files view runs its own scan when opened. Faster first scan, but two collection paths, and
  exports and comparisons would have to handle missing pieces.

**Where earlier scans come from for Compare**
- **B. Save every scan automatically** — *chosen.* The host saves each scan to a local history
  folder; Compare lists earlier scans of the same server, with "Pick a file…" still available.
  Growth tracking works without anyone having to plan ahead.
- A. Pick an exported file only. Simpler, but only works for people who remembered to export.

## 4. The snapshot (data format v2)

One JSON document per scan. C# builds it; the page renders it; history stores it; Compare reads
it. Sizes in KB, times in UTC ISO 8601.

```jsonc
{
  "formatVersion": 2,
  "server": "SQLPROD01",
  "scope": "instance",                 // or the single database name
  "scannedAtUtc": "2026-12-01T14:05:00Z",
  "sqlServerStartUtc": "2026-10-21T03:12:00Z",   // null if not readable
  "databases": [
    { "name": "Sales" },
    { "name": "LegacyEDI", "skipped": "Lock wait over 5 s" }
  ],
  "tables": [
    { "database": "Sales", "schema": "dbo", "table": "SalesOrderDetail", "rows": 121317000,
      "emptyKB": 3993600,
      "indexes": [
        { "indexId": 1, "name": "PK_SalesOrderDetail", "type": "CLUSTERED",
          "isUnique": true, "usedKB": 62464000,
          "seeks": 80114, "scans": 8117, "lookups": 0, "reads": 88231, "writes": 1284331 },
        { "indexId": 7, "name": "IX_SOD_ModifiedDate", "type": "NONCLUSTERED",
          "isUnique": false, "usedKB": 22937600,
          "seeks": 0, "scans": 0, "lookups": 0, "reads": 0, "writes": 1284331 }
      ] }
  ],
  "files": [
    { "database": "Sales", "file": "Sales_log", "type": "LOG", "drive": "L:\\",
      "sizeKB": 188743680, "usedKB": 5662310,            // usedKB null if unknown
      "growthKB": 524288, "growthPercent": null,          // exactly one is set
      "maxSizeKB": null }                                 // null = unlimited
  ],
  "volumes": [
    { "drive": "L:\\", "label": "Logs", "totalKB": 536870912, "freeKB": 115343360 }
  ]
}
```

- `indexId` 0 = heap, 1 = clustered: together these are the **table data**. 2+ are
  nonclustered indexes.
- `seeks`, `scans`, `lookups` = user counts since SQL Server started; `reads` = their sum.
  `writes` = user updates. All five are `null` when usage can't be read.
- `emptyKB` = reserved pages minus used pages, across all of the table's indexes.
- Added 2026-12-01: each index also carries its own `emptyKB` (next to `usedKB`), so the
  page can say which index to rebuild. Scans saved before that have only the table total.

**Paste mode stays as is.** The page still accepts the old seven-column rows (CSV, TSV or JSON
array) and turns each row into one table with "Table data", one combined "Indexes" box and
"Empty space". Pasted data has no Files view, no never-read flags, and cannot be compared.
The column matcher also accepts `EmptyKB` as a name for `UnusedKB`, so the page can re-import
its own CSV export (section 8).

**A v2 snapshot loaded through Load data…** (file or paste, detected by `formatVersion: 2`)
gets the full views, exactly as if it came from a scan.

## 5. Collection (C#, `SizeCollector`)

One connection, as today. Changes:

1. **Lock timeout.** `SET LOCK_TIMEOUT 5000;` once after opening. A database whose queries fail
   with error 1222 is skipped with reason "Lock wait over 5 s"; any other `SqlException` is
   skipped with its message (as today). The scan always continues.
2. **Server facts, once:** `sys.dm_os_sys_info.sqlserver_start_time` (this is the server's
   *local* time; convert to UTC with the server's own `GETUTCDATE() - GETDATE()` offset) and
   `sys.dm_os_volume_stats` for every file's volume. Both need `VIEW SERVER STATE`; if denied,
   record `null` / no volumes and carry on.
3. **Per database** (after `ChangeDatabase`):
   - **Index sizes:** `sys.dm_db_partition_stats` grouped by object and index, joined to
     `sys.indexes`, `sys.tables`, `sys.schemas` (user tables only, as today). `usedKB` =
     used pages × 8; `emptyKB` summed per table; rows from index 0/1.
   - **Index usage:** `sys.dm_db_index_usage_stats` filtered to `database_id = DB_ID()`, read in
     its **own** query (no row = 0 reads, 0 writes). It needs `VIEW SERVER STATE`; if denied,
     `reads`/`writes` are `null` ("unknown") for every index and nothing is flagged never-read.
     Reading it separately means a missing permission never skips a whole database.
   - **Files:** `sys.database_files` (size, growth, is_percent_growth, max_size) with
     `FILEPROPERTY(name, 'SpaceUsed')` for data files and `sys.dm_db_log_space_usage` for the log.
4. **Skipped databases still appear in the Files view:** their files come from
   `sys.master_files` with `usedKB = null` ("unknown").
5. All queries stay inside SQL Server 2012 features, as today.

## 6. History (C#, new `ScanHistory` class)

- After every successful scan the host writes the snapshot to
  `%LOCALAPPDATA%\SqlDbStat\history\<server>\<yyyy-MM-dd_HHmmss>.json`. The server name is made
  file-safe (`\` and other invalid characters become `_`).
- On each save, files older than **90 days** for that server are deleted.
- Single-database scans are saved too; the list shows the scope.
- Snapshots hold names and sizes only — never credentials or connection strings. They stay on
  the local machine.

**Page ↔ host messages** (same `postMessage` / `ExecuteScriptAsync` channel as Export):

| Page sends | Host does |
|---|---|
| `{type:'listHistory', server}` | calls `window.onHostHistory([{id, scannedAtUtc, scope, tableCount}])` for that server (the scan on screen), newest first; the page offers only scans older than the one on screen |
| `{type:'loadHistory', id, server}` | calls `window.onHostBaseline(snapshot)`, or `onHostBaseline(null, message)` when the file is missing or isn't valid JSON |

A server name of `.` or blank is stored under `_local`. Only permission errors (229, 297,
300) turn off index usage for the rest of a scan; other usage errors affect one database.
If the connection drops, the scan keeps what it measured and lists the rest as skipped.

"Pick a file…" uses the page's own file input (already used by paste mode). In a plain browser,
with no host, Compare offers only "Pick a file…".

## 7. Page views (`sql-dbstat.html`)

**Header:** `SQL DbStat` · **Tables | Files** switch · **By database | By growth** switch
(By growth is disabled until a baseline is loaded) · legend · Compare… · Export · Theme.
The old **By content** mode is dropped: shades and patterns now always show content inside
each database's color.

### 7.1 Tables view (treemap)
- Database → table → parts. Parts: **Table data** (index 0/1), **each nonclustered index by
  name**, **Empty space**.
- **Colors:** one Flat family per database, in order Peter River, Emerald, Carrot, Amethyst,
  Turquoise, Sun Flower, Alizarin; databases past the 7th share Asbestos ("Other").
  Inside a family: table data = base; index = base mixed 35% with white; never-read index =
  index shade + white diagonal stripes; empty space = base mixed 72% with white + dots.
- **Never read:** nonclustered (`indexId ≥ 2`), `reads = 0` (not `null`), `usedKB ≥ 100 MB`, and **not
  unique** (unique indexes and primary keys enforce rules even when nothing reads them). Label
  "NEVER READ" when the box is big enough. Tooltip shows reads with the seeks / scans / lookups
  breakdown, writes, server uptime, and "Usage counts reset when SQL Server restarts."
- Breadcrumb bar adds "N never-read indexes = X GB" for the current level.

### 7.2 Files view (list, not treemap)
- Drive cards: used / total, free; bar color Emerald (<70% used), Sun Flower (70–85%),
  Alizarin (>85%). Free part drawn as the pale shade with diagonal lines.
- File list grouped by database, sortable by column: file, type, drive, size, used/free bar,
  free in file, autogrowth, max size, flag. Data = Peter River family, log = Carrot family.
- **Flags** (thresholds are named constants):

  | Flag | Rule | Level |
  |---|---|---|
  | Percent growth | `growthPercent` set | warning |
  | Tiny growth | fixed growth < 64 MB | warning |
  | Next growth won't fit on the drive | next growth > drive free | problem |
  | Near max size | room to max < next growth, or ≤ 10% of max. Room is counted from used space (size when used is unknown), so a file that can't grow but is mostly empty isn't flagged. (Changed after review.) | problem |
  | Log nearly full | log used > 90% | problem |
  | Log mostly empty | log ≥ 1 GB and used < 10% | warning |

### 7.3 Growth (By growth, after Compare)
- Box size = today's size. Color = change in total KB:
  shrank = Peter River shades; within ±5% = Concrete; grew = Carrot → Pumpkin → Pomegranate as
  growth rises; **new** table = Amethyst with white dots.
- Matching key: database + schema + table, case-insensitive. A table is **new** if missing from
  the baseline while its database was in the baseline scan. A table is **dropped** if in the
  baseline, missing now, and its database is in the current scan. Tables in databases scanned
  only once are left out of new/dropped.
- Breadcrumb bar: total now, change since baseline, dropped count and size, new count.
- Header shows "vs. scan of 2026-11-01 (30 days ago) ✕"; ✕ clears the baseline.
- A baseline must be a v2 snapshot. If its `server` differs from the current scan's, the page
  still compares but shows the baseline's server name in the header in Sun Flower, so it's
  obvious. A baseline newer than the current scan is refused with a message.
- Tooltip: was, now, change (size and %), rows was → now, change per day.

### 7.4 Status line (WPF strip above the page)
Summary: `SQLPROD01 · 8 databases · 6,214 tables · SQL Server up 41 days`, plus
"**N databases skipped**" when any were. Hovering it lists each skipped database and why.

### 7.5 Themes
Dark: Midnight Blue / Wet Asphalt shades for page and panels, Clouds and Silver text.
Light: Clouds / Silver backgrounds, Midnight Blue text. Data colors are the same in both.

## 8. Export
Export JSON writes the full v2 snapshot (so an export can be used with "Pick a file…").
Export CSV keeps today's table-level columns, with `UnusedKB` renamed `EmptyKB`.

## 9. Naming
- Tools menu: **SQL DbStat: Analyze Storage…** (matches the Object Explorer item).
- Tool window title: **SQL DbStat**.
- Page header: fix the leftover `SQL&nbsp;DirStat` → `SQL DbStat`.
- ~~"Unused" space is called **Empty space** everywhere.~~ Changed 2026-12-01 after Ben's
  CountTracula check: a table's reserved-but-unused pages are labelled **Reserved, unused**
  (a file shrink can't free them), and the Files view's free-in-file column is
  **Unallocated** (what a shrink can release). "Empty space" read as the same thing as the
  Shrink dialog's free space, and they are different.

## 10. Calls made by Claude (please check)
1. Never-read threshold 100 MB; unique indexes and primary keys are never flagged.
2. Lock timeout 5 seconds per database.
3. File flag rules and thresholds in 7.2.
4. History kept 90 days per server.
5. "By content" mode dropped (shades and patterns replace it).
6. Per-index sizes use each index's used pages. This splits sizes slightly differently from the
   old Data/Index formula: LOB pages inside a nonclustered index now count toward that index,
   not toward table data. Totals per table do not change.
7. Skipped databases still show their files, with "used" unknown.
8. Seven database colors plus Asbestos for the rest (the mockup had eight; Asbestos is kept for
   "Other" so it isn't mistaken for a real database).
9. A baseline from a different server is allowed but highlighted; a baseline newer than the
   current scan is refused.

## 11. Facts and caveats the builder must know
- `sys.dm_db_index_usage_stats` resets when SQL Server restarts or the database goes offline.
  On SQL Server 2012 before SP4, rebuilding an index also clears its row (fixed in 2012 SP4,
  2014 SP2, 2016 SP1). The tooltip always shows uptime so a DBA can judge.
- On an Availability Group, usage stats are per replica: a readable secondary's reads are not
  counted on the primary. Mention in the tooltip note only if cheap; otherwise README.
- `sys.dm_os_volume_stats` and `sys.dm_os_sys_info` need `VIEW SERVER STATE`.
- SSMS 22 redirects `Microsoft.Data.SqlClient` to its own 6.x; no change needed.
- Keep the render-speed fixes: cached CSS variables, skip boxes under 1 px, redraw once after
  resizing stops.

## 12. Verification
- `dotnet build`/MSBuild **Debug and Release** must pass.
- Automated tests are run for this project: Ben allowed it on 2026-12-01 because none of them
  send email or change data, and none connect to SQL Server. `dotnet test` (xUnit) covers the
  C# rules and history; `node --test tests/page/` covers the page's logic.
- Page logic is checked with a browser-openable test page that loads a fake v2 snapshot and a
  fake baseline (headless browsers don't run on this machine).
- Ben checks in SSMS 22: Tables, Files, Compare against a saved scan, skipped-database hover,
  light and dark themes, resize speed on a large server.

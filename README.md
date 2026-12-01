# SQL DbStat

**See where your SQL Server disk space goes — right inside SSMS.**

SQL DbStat is a SQL Server Management Studio extension that draws a storage treemap of
your server, in the style of WinDirStat and WizTree. Every table is a box, sized by the
space it uses. Big tables jump out at once, so you can see what is filling your disks
without writing a single query.

- Works on **SSMS 22** and **SSMS 21**
- Uses the connection you already have open in Object Explorer — no extra login
- **Read-only.** It only reads catalog views and DMVs. It never changes your data.
- Works against SQL Server 2012 and later

---

## Features

- **Whole server or one database.** Pick a server node to sweep every user database, or
  pick a database node to look at just that one.
- **Click to zoom.** Click a database to zoom into its tables, and a table into its
  indexes. Breadcrumbs take you back.
- **Every index, by name.** Each table splits into its table data, each nonclustered
  index, and reserved-but-unused space. Each database gets its own Flat UI color; shades and patterns
  show what kind of space each box is.
- **Never-read indexes.** A nonclustered index of 100 MB or more that nothing has read
  since SQL Server last started is drawn with white stripes. Hover to see its seeks, scans,
  lookups and writes. Unique indexes and primary keys are never flagged — they enforce
  rules even when nothing reads them.
- **Files & drives.** Every data and log file: size, used and free space, autogrowth,
  max size, and the drive's free space. Flags point out the settings DBAs usually have to
  fix: percent growth, tiny growth steps, a next growth that won't fit on the drive, a file
  near its max size, and a log that's nearly full or mostly empty.
- **Growth over time.** Every scan is saved automatically. Click **Compare…** and pick an
  earlier scan of the same server to color each table by how much it grew or shrank, and
  see which tables are new or dropped.
- **Safe on busy servers.** The scan waits at most 5 seconds for any lock. A database that
  would make it wait longer is skipped, and the scan keeps going.
- **Export.** Save the results as CSV, or as JSON (a full scan you can compare with later).
- **Light and dark themes.**
- **Skips what it can't read.** A database you lack access to is skipped, not fatal.
  Hover **N databases skipped** to see which ones and why.

## How to open it

After installing, restart SSMS and connect to a server. Then either:

- Select a server or database in Object Explorer and choose
  **Tools ▸ SQL DbStat: Analyze Storage…**, or
- Right-click a server or database in Object Explorer and choose
  **SQL DbStat: Analyze Storage**.

The treemap opens in a dockable window. Click **Analyze current connection** to refresh it.
Switch between **Tables** and **Files** at the top.

## What it measures

For each user table:

| Value             | Meaning                                                       |
|-------------------|---------------------------------------------------------------|
| **Table data**    | The heap or clustered index: the table's rows, including LOB and row-overflow pages |
| **Each index**    | Pages used by that nonclustered index                         |
| **Reserved, unused** | Space given to the table that holds no data (`sp_spaceused` calls it "unused"). A file shrink can't free it; rebuilding the table or index can. |
| **Rows**          | Row count                                                     |
| **Index usage**   | Seeks, scans, lookups and writes since SQL Server started     |

And for each database file: size, used space, autogrowth, max size, and the drive it's on.
The Files view's **Unallocated** column is space not given to any table — the same
"available free space" SSMS's Shrink File dialog shows, and the only space a shrink can
release. A table can have lots of reserved-but-unused space while its file has almost no
unallocated space; that means the table needs a rebuild before a shrink can help.

The numbers come from `sys.dm_db_partition_stats`, `sys.dm_db_index_usage_stats`,
`sys.database_files`, `sys.dm_db_log_space_usage` and `sys.dm_os_volume_stats`. These are
kept up to date by SQL Server, so the scan is fast even on large servers. System databases
are left out.

### Saved scans

Each scan is saved to `%LOCALAPPDATA%\SqlDbStat\history\<server>\` as a JSON file, and
scans older than 90 days are deleted automatically. They hold names and sizes only —
never passwords or connection strings — and never leave your machine.

The older table-level query is in [`SqlDbStat/Resources/sqlserver_size_collector.sql`](SqlDbStat/Resources/sqlserver_size_collector.sql)
if you want to run it by hand and paste the results into **Load data…**.

### Permissions

You need to be able to connect to each database you want measured and to read its DMVs
(`VIEW DATABASE STATE`). Databases you can't read are skipped, so the rest of the scan
still finishes.

Some parts also need **`VIEW SERVER STATE`** (on SQL Server 2022 and later, the finer
`VIEW SERVER PERFORMANCE STATE` also works): drive free space, how long SQL Server has
been up, and index usage. Depending on the version, a log file's used space
(`sys.dm_db_log_space_usage`) may need it too. Without it the scan still works; those parts
show as unknown, and no index is flagged as never read.

## Requirements

- SQL Server Management Studio **22** or **21** (64-bit)
- Microsoft Edge **WebView2 Runtime** (already on Windows 11 and most Windows 10 machines)
- .NET Framework 4.7.2 or later (comes with SSMS)

## Install

> **Note:** Double-clicking the `.vsix` file will **not** install it into SSMS. The VSIX
> installer only knows about Visual Studio, not SSMS. Use the script below instead.

1. Get the `.vsix` for your SSMS version — download it from
   [Releases](https://github.com/RunsWithScissors/sqldbstat/releases) or build it (see below).
2. Open PowerShell **as Administrator** (it writes under Program Files).
3. From the repository folder, run:

   ```powershell
   .\install-ssms.ps1               # SSMS 22
   .\install-ssms.ps1 -Version 21   # SSMS 21
   ```

4. Restart SSMS.

The script unpacks the extension into
`…\Microsoft SQL Server Management Studio 22\Release\Common7\IDE\Extensions\SqlDbStat\`
and refreshes SSMS's extension cache. If SSMS is installed somewhere else, pass
`-SsmsIdeDir "<path to ...\Common7\IDE>"`. To use a `.vsix` from another location, pass
`-VsixPath`.

**Uninstall:**

```powershell
.\install-ssms.ps1 -Uninstall               # SSMS 22
.\install-ssms.ps1 -Uninstall -Version 21   # SSMS 21
```

You can install into SSMS 21 and 22 side by side. Each has its own Extensions folder.

## Build from source

You need:

- **Visual Studio 2022 or 2026** with the **Visual Studio extension development** workload
- The SSMS version you are building for, installed on the same machine. The build
  references a few DLLs straight from the SSMS install folder. They are not shipped in
  the extension, because SSMS supplies them at runtime.

Then:

```powershell
git clone https://github.com/RunsWithScissors/sqldbstat.git
cd sqldbstat
.\build-all.ps1                 # builds for every SSMS version installed
.\build-all.ps1 -Versions 22    # just SSMS 22
```

This writes `dist\SqlDbStat-ssms22.vsix` (and `-ssms21.vsix` if SSMS 21 is installed).

To build one version by hand:

```powershell
msbuild SqlDbStat\SqlDbStat.Sdk.csproj -restore /p:Configuration=Release /p:SsmsVersion=22
```

If SSMS is not in the default location, pass `-Ssms22Dir` / `-Ssms21Dir` to
`build-all.ps1`, or `/p:Ssms22Dir=...` to msbuild.

You can also open `SqlDbStat\SqlDbStat.Sdk.csproj` in Visual Studio and build it there.
Keep the platform as **AnyCPU** so it loads on ARM64 machines too.

### Expected build warnings

- **MSB3277 about `Microsoft.Data.SqlClient` 5.0 vs 6.0.** SSMS 22 ships SqlClient 6 and
  redirects older versions to it, so at runtime the extension uses SSMS's copy. This
  warning is harmless.

### Running the tests

The tests need neither SSMS nor a SQL Server; nothing in them connects to a database.

```powershell
dotnet test tests/SqlDbStat.Tests/SqlDbStat.Tests.csproj   # C#: file rules, history, JSON format (xUnit)
node --test tests/page/                                    # page: data reading, flags, compare (Node 18+)
node tests/page/build-preview-page.js baseline             # writes tests/page/out/preview.html to look at
```

## How it works

```
Object Explorer selection
        │
        ▼
SsmsConnectionHelper   reads the server, login, and database from the selected node
        │
        ▼
SizeCollector          runs the read-only scan with Microsoft.Data.SqlClient
        │               (tables by index, usage, files, drives; 5-second lock timeout)
        ▼
TreemapControl         saves the scan to history and sends it as JSON to a WebView2 page
        │
        ▼
sql-dbstat.html        draws the views with D3 (bundled, no network needed)
```

| Path | What it is |
|------|------------|
| `SqlDbStat/SqlDbStatPackage.cs` | Extension entry point |
| `SqlDbStat/Commands/ShowTreemapCommand.cs` | The Tools menu command |
| `SqlDbStat/Services/ObjectExplorerMenuInjector.cs` | Adds the Object Explorer right-click item |
| `SqlDbStat/Services/SsmsConnectionHelper.cs` | Reads the current SSMS connection |
| `SqlDbStat/Services/SizeCollector.cs` | Runs the scan |
| `SqlDbStat/Services/SqlQueries.cs` | Every query the scan runs |
| `SqlDbStat/Services/ScanSnapshot.cs` | The scan's data format (JSON) |
| `SqlDbStat/Services/SnapshotMath.cs` | Rules that turn catalog values into scan values |
| `SqlDbStat/Services/ScanHistory.cs` | Saves, lists and loads earlier scans |
| `SqlDbStat/TreemapControl.xaml(.cs)` | The tool window: WebView2 host, status line, export, history |
| `SqlDbStat/Resources/sql-dbstat.html` | The page: tables, files and growth views |
| `tests/` | C# (xUnit) and page (Node) tests |
| `build-all.ps1` | Builds a `.vsix` per SSMS version |
| `install-ssms.ps1` | Installs or removes the extension |

## Known limits

- **SSMS extensions are not officially supported by Microsoft.** This one uses the same
  methods as other community extensions, but a future SSMS update could break it.
- **The Object Explorer right-click item is the most fragile part.** SSMS builds those
  menus on the fly, so the extension hooks into Object Explorer's tree using reflection.
  If a future SSMS changes that, the right-click item quietly goes away. The
  **Tools ▸ SQL DbStat: Analyze Storage…** command keeps working either way.
- **Index usage resets.** SQL Server clears its index usage counts when it restarts or a
  database goes offline. On SQL Server 2012 before SP4 (and 2014 before SP2, 2016 before
  SP1), rebuilding an index also clears its counts. The tooltip shows how long SQL Server
  has been up, so you can judge whether "never read" means much yet.
- **Availability Groups.** Usage counts are kept per replica. Reads on a readable secondary
  are not counted on the primary, so check every replica before dropping an index.
- **Growth is per table.** Compare tracks each table's total size; it doesn't compare
  files or drives between scans.
- **Encryption.** The connection trusts the server's certificate, so older servers without
  a proper certificate still connect.

## Troubleshooting

**The extension doesn't show up after install.**
Make sure you ran `install-ssms.ps1` as Administrator and restarted SSMS fully. Check
that `SqlDbStat.pkgdef` exists in the Extensions\SqlDbStat folder.

**"No connection found".**
Select a server or database node in Object Explorer first, then run the command.

**The treemap area is blank.**
Install or repair the Microsoft Edge WebView2 Runtime.

**Build error MSB4226 (`Microsoft.VsSDK.targets was not found`).**
You are building the older `SqlDbStat.csproj`, which needs Visual Studio 2022 tools. Use
`SqlDbStat.Sdk.csproj` (the default for `build-all.ps1`) instead.

## License

[MIT](LICENSE) © 2026 Ben Sanders

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SqlDbStat.Services
{
    /// <summary>A saved scan, as listed for Compare.</summary>
    public sealed class HistoryEntry
    {
        public string Id { get; set; }
        public DateTime ScannedAtUtc { get; set; }
        public string Scope { get; set; }
        public int TableCount { get; set; }
    }

    /// <summary>
    /// Saves every scan so Compare can show what grew. Layout:
    ///   &lt;root&gt;\&lt;server, file-safe&gt;\&lt;yyyy-MM-dd_HHmmss&gt;.json   one snapshot per scan
    ///   &lt;root&gt;\&lt;server, file-safe&gt;\index.json                  the list Compare shows
    /// Snapshots hold names and sizes only, never credentials or connection strings.
    /// Scans older than 90 days are deleted whenever a new one is saved.
    /// </summary>
    public sealed class ScanHistory
    {
        #region Fields

        public const int KEEP_DAYS = 90;
        public const string ID_FORMAT = "yyyy-MM-dd_HHmmss";
        private const string INDEX_FILE = "index.json";
        private const string LOCAL_FOLDER = "_local";

        // An id is only ever a timestamp. Checking this before touching disk means an id sent
        // by the page can never reach a path outside the server's folder.
        // \z, not $: in .NET, $ also matches just before a trailing newline.
        private static readonly Regex ID_PATTERN = new Regex(@"^\d{4}-\d{2}-\d{2}_\d{6}\z", RegexOptions.CultureInvariant);

        private readonly string _rootFolder;
        private readonly Func<DateTime> _utcNow;

        #endregion

        #region Properties

        /// <summary>%LOCALAPPDATA%\SqlDbStat\history, on the real clock.</summary>
        public static ScanHistory Default { get; } = new ScanHistory(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SqlDbStat", "history"),
            () => DateTime.UtcNow);

        #endregion

        #region Methods

        public ScanHistory(string rootFolder, Func<DateTime> utcNow)
        {
            _rootFolder = rootFolder ?? throw new ArgumentNullException(nameof(rootFolder));
            _utcNow = utcNow ?? throw new ArgumentNullException(nameof(utcNow));
        }

        /// <summary>Writes the scan, adds it to the list, prunes old scans. Returns the id.</summary>
        public string Save(ScanSnapshot snapshot, string json)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));

            string folder = ServerFolder(snapshot.Server);
            Directory.CreateDirectory(folder);

            string id = snapshot.ScannedAtUtc.ToString(ID_FORMAT, CultureInfo.InvariantCulture);
            File.WriteAllText(Path.Combine(folder, id + ".json"), json);

            var entries = ReadIndex(folder);
            entries.RemoveAll(e => e.Id == id);   // two scans in the same second: the later one wins
            entries.Add(new HistoryEntry
            {
                Id = id,
                ScannedAtUtc = snapshot.ScannedAtUtc,
                Scope = snapshot.Scope,
                TableCount = snapshot.Tables?.Count ?? 0
            });

            Prune(folder, entries);
            File.WriteAllText(Path.Combine(folder, INDEX_FILE), JsonSerializer.Serialize(entries, ScanSnapshot.JSON_OPTIONS));
            return id;
        }

        /// <summary>Saved scans of one server, newest first. Empty if there are none.</summary>
        public List<HistoryEntry> List(string server)
        {
            string folder = ServerFolder(server);
            if (!Directory.Exists(folder)) return new List<HistoryEntry>();

            return ReadIndex(folder)
                .Where(e => e.Id != null && ID_PATTERN.IsMatch(e.Id) && File.Exists(Path.Combine(folder, e.Id + ".json")))
                .OrderByDescending(e => e.Id, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// Reads one saved scan. False (and null) for a bad or unknown id, an unreadable file,
        /// or text that isn't valid JSON. The host passes this text to the page as a script
        /// argument, so only parsed-valid JSON is ever returned.
        /// </summary>
        public bool TryLoad(string server, string id, out string json)
        {
            json = null;
            if (!IsValidId(id)) return false;

            string path = Path.Combine(ServerFolder(server), id + ".json");
            if (!File.Exists(path)) return false;

            try
            {
                string text = File.ReadAllText(path);
                using (JsonDocument.Parse(text)) { }
                json = text;
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
                return false;
            }
        }

        /// <summary>True when the id is exactly a yyyy-MM-dd_HHmmss timestamp.</summary>
        public static bool IsValidId(string id) => id != null && ID_PATTERN.IsMatch(id);

        /// <summary>A server name made safe for a folder: SQLPROD01\INST1 -> SQLPROD01_INST1.</summary>
        public static string ToSafeFolderName(string server)
        {
            // "." is how many people type the local server; "." or ".." as a folder name would put
            // scans in (or above) the history root, and a blank name has no folder at all.
            if (string.IsNullOrWhiteSpace(server) || server.Trim().Trim('.').Length == 0) return LOCAL_FOLDER;

            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars()) { '\\', '/', ':' };
            var chars = server.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
            return new string(chars);
        }

        private string ServerFolder(string server) => Path.Combine(_rootFolder, ToSafeFolderName(server));

        // A missing or unreadable index is treated as empty and rewritten on the next save.
        private static List<HistoryEntry> ReadIndex(string folder)
        {
            string path = Path.Combine(folder, INDEX_FILE);
            if (!File.Exists(path)) return new List<HistoryEntry>();
            try
            {
                return JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(path), ScanSnapshot.JSON_OPTIONS)
                       ?? new List<HistoryEntry>();
            }
            catch (JsonException)
            {
                return new List<HistoryEntry>();
            }
        }

        // Deletes scan files whose id date is older than KEEP_DAYS, and drops them from the list.
        private void Prune(string folder, List<HistoryEntry> entries)
        {
            DateTime cutoff = _utcNow().AddDays(-KEEP_DAYS);

            foreach (string file in Directory.GetFiles(folder, "*.json"))
            {
                string id = Path.GetFileNameWithoutExtension(file);
                if (TryParseId(id, out var scannedAt) && scannedAt < cutoff) File.Delete(file);
            }
            entries.RemoveAll(e => !TryParseId(e.Id, out var scannedAt) || scannedAt < cutoff);
        }

        private static bool TryParseId(string id, out DateTime scannedAtUtc)
        {
            scannedAtUtc = default;
            return id != null && ID_PATTERN.IsMatch(id)
                && DateTime.TryParseExact(id, ID_FORMAT, CultureInfo.InvariantCulture,
                                          DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out scannedAtUtc);
        }

        #endregion
    }
}

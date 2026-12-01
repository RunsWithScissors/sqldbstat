using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using SqlDbStat.Services;
using Xunit;

namespace SqlDbStat.Tests
{
    public sealed class ScanHistoryTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "SqlDbStat.Tests." + Guid.NewGuid().ToString("N"));
        private DateTime _now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

        private ScanHistory NewHistory() => new ScanHistory(_root, () => _now);

        private static ScanSnapshot Snapshot(string server, DateTime scannedAtUtc, int tables = 2) => new ScanSnapshot
        {
            Server = server,
            Scope = "instance",
            ScannedAtUtc = scannedAtUtc,
            Tables = Enumerable.Range(0, tables).Select(i => new TableEntry { Database = "Db", Schema = "dbo", Table = "T" + i }).ToList()
        };

        private static string Json(ScanSnapshot s) => JsonSerializer.Serialize(s, ScanSnapshot.JSON_OPTIONS);

        private string Save(ScanHistory history, ScanSnapshot s) => history.Save(s, Json(s));

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }

        [Fact]
        public void SafeFolderName() => Assert.Equal("SQLPROD01_INST1", ScanHistory.ToSafeFolderName(@"SQLPROD01\INST1"));

        [Theory]
        [InlineData(".")]      // the usual way to type the local server
        [InlineData("..")]     // must never point above the history folder
        [InlineData("")]
        [InlineData("  ")]
        [InlineData(null)]
        public void LocalOrBlankServerGetsItsOwnFolder(string server) => Assert.Equal("_local", ScanHistory.ToSafeFolderName(server));

        [Fact]
        public void DotServerIsSavedInsideItsOwnFolder()
        {
            var history = NewHistory();
            Save(history, Snapshot(".", _now));
            Assert.False(File.Exists(Path.Combine(_root, "index.json")));
            Assert.True(File.Exists(Path.Combine(_root, "_local", "index.json")));
        }

        [Theory]
        [InlineData("2026-12-01_120000", true)]
        [InlineData("2026-12-01_120000\n", false)]   // .NET's $ would accept this trailing newline
        [InlineData("2026-12-01_12000", false)]
        public void IdCheckIsExact(string id, bool expected) => Assert.Equal(expected, ScanHistory.IsValidId(id));

        [Fact]
        public void SaveThenListNewestFirst()
        {
            var history = NewHistory();
            Save(history, Snapshot("SRV", new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc)));
            Save(history, Snapshot("SRV", new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc)));

            Assert.Equal(new[] { "2026-12-01_120000", "2026-11-01_120000" }, history.List("SRV").Select(e => e.Id));
        }

        [Fact]
        public void ListCarriesScopeAndCount()
        {
            var history = NewHistory();
            Save(history, Snapshot("SRV", _now, tables: 3));

            var entry = Assert.Single(history.List("SRV"));
            Assert.Equal("instance", entry.Scope);
            Assert.Equal(3, entry.TableCount);
            Assert.Equal(_now, entry.ScannedAtUtc);
        }

        [Fact]
        public void LoadRoundTrips()
        {
            var history = NewHistory();
            var snapshot = Snapshot(@"SQLPROD01\INST1", _now);
            string id = Save(history, snapshot);

            Assert.True(history.TryLoad(@"SQLPROD01\INST1", id, out var json));
            Assert.Equal(Json(snapshot), json);
        }

        [Theory]
        [InlineData(@"..\..\x")]
        [InlineData("2026-12-01_120000.json")]
        [InlineData("")]
        [InlineData(null)]
        public void RejectsBadIds(string id)
        {
            var history = NewHistory();
            Save(history, Snapshot("SRV", _now));

            Assert.False(history.TryLoad("SRV", id, out var json));
            Assert.Null(json);
        }

        [Fact]
        public void DamagedScanFileIsNotLoaded()
        {
            // A truncated or hand-edited file must never reach the page as script.
            var history = NewHistory();
            string id = Save(history, Snapshot("SRV", _now));
            File.WriteAllText(Path.Combine(_root, "SRV", id + ".json"), "{\"formatVersion\":2, \"tables\": [");

            Assert.False(history.TryLoad("SRV", id, out var json));
            Assert.Null(json);
        }

        [Fact]
        public void MissingIdIsFalse() => Assert.False(NewHistory().TryLoad("SRV", "2020-01-01_000000", out _));

        [Fact]
        public void PrunesOlderThan90Days()
        {
            var history = NewHistory();
            var first = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
            _now = first;
            string oldId = Save(history, Snapshot("SRV", first));

            _now = first.AddDays(91);
            Save(history, Snapshot("SRV", _now));

            Assert.DoesNotContain(oldId, history.List("SRV").Select(e => e.Id));
            Assert.False(history.TryLoad("SRV", oldId, out _));
            Assert.Single(history.List("SRV"));
        }

        [Fact]
        public void KeepsScansInside90Days()
        {
            var history = NewHistory();
            _now = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
            Save(history, Snapshot("SRV", _now));
            _now = _now.AddDays(89);
            Save(history, Snapshot("SRV", _now));

            Assert.Equal(2, history.List("SRV").Count);
        }

        [Fact]
        public void CorruptIndexIsTreatedAsEmpty()
        {
            var history = NewHistory();
            string folder = Path.Combine(_root, "SRV");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "index.json"), "{not json");

            Save(history, Snapshot("SRV", _now));

            Assert.Single(history.List("SRV"));
        }

        [Fact]
        public void ServersAreSeparate()
        {
            var history = NewHistory();
            Save(history, Snapshot("B", _now));

            Assert.Empty(history.List("A"));
            Assert.Single(history.List("B"));
        }

        [Fact]
        public void UnknownServerListsNothing() => Assert.Empty(NewHistory().List("never-scanned"));
    }
}

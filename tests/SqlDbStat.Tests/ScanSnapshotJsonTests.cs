using System;
using System.Collections.Generic;
using System.Text.Json;
using SqlDbStat.Services;
using Xunit;

namespace SqlDbStat.Tests
{
    public class ScanSnapshotJsonTests
    {
        private static string SerializeSample()
        {
            var snapshot = new ScanSnapshot
            {
                Server = "SRV",
                Scope = "instance",
                ScannedAtUtc = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc),
                Databases = new List<DatabaseEntry> { new DatabaseEntry { Name = "Sales" } },
                Tables = new List<TableEntry>
                {
                    new TableEntry
                    {
                        Database = "Sales", Schema = "dbo", Table = "Orders", Rows = 5, EmptyKB = 8,
                        Indexes = new List<IndexEntry>
                        {
                            new IndexEntry { IndexId = 1, Name = "PK", Type = "CLUSTERED", IsUnique = true, UsedKB = 16,
                                             EmptyKB = 24, Seeks = 1, Scans = 2, Lookups = 0, Reads = 3, Writes = 4 }
                        }
                    }
                },
                Files = new List<FileEntry> { new FileEntry { Database = "Sales", File = "f", Type = "DATA", SizeKB = 10 } },
                Volumes = new List<VolumeEntry> { new VolumeEntry { Drive = @"D:\", TotalKB = 100, FreeKB = 50 } }
            };
            return JsonSerializer.Serialize(snapshot, ScanSnapshot.JSON_OPTIONS);
        }

        [Theory]
        [InlineData("\"formatVersion\":2")]
        [InlineData("\"table\":\"Orders\"")]
        [InlineData("\"emptyKB\":8")]
        [InlineData("\"indexId\":1")]
        [InlineData("\"usedKB\":16")]
        [InlineData("\"usedKB\":16,\"emptyKB\":24")]   // per-index reserved-unused, next to its used space
        [InlineData("\"seeks\":1")]
        [InlineData("\"lookups\":0")]
        [InlineData("\"growthPercent\":null")]
        [InlineData("\"maxSizeKB\":null")]
        [InlineData("\"scannedAtUtc\":\"2026-12-01T12:00:00Z\"")]
        [InlineData("\"sqlServerStartUtc\":null")]
        public void UsesSpecPropertyNames(string expected) => Assert.Contains(expected, SerializeSample());

        [Fact]
        public void SkippedOmittedWhenNull() => Assert.DoesNotContain("\"skipped\"", SerializeSample());
    }
}

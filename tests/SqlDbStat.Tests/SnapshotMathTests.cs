using System.Collections.Generic;
using System.Linq;
using SqlDbStat.Services;
using Xunit;

namespace SqlDbStat.Tests
{
    public class SnapshotMathTests
    {
        // database, drive, name, typeDesc, sizeKB, usedKB, growth, isPercentGrowth, maxSizePages
        private static FileEntry Map(int growth = 0, bool isPercent = false, int maxSizePages = -1,
                                     string typeDesc = "ROWS", long sizeKB = 5000)
            => SnapshotMath.ToFileEntry("Sales", @"D:\", "Sales_data", typeDesc, sizeKB, 100, growth, isPercent, maxSizePages);

        [Fact]
        public void PercentGrowth()
        {
            var f = Map(growth: 10, isPercent: true);
            Assert.Equal(10, f.GrowthPercent);
            Assert.Null(f.GrowthKB);
        }

        [Fact]
        public void FixedGrowth()
        {
            var f = Map(growth: 8192);
            Assert.Equal(65536L, f.GrowthKB);
            Assert.Null(f.GrowthPercent);
        }

        [Fact]
        public void NoGrowth()
        {
            var f = Map(growth: 0);
            Assert.Null(f.GrowthKB);
            Assert.Null(f.GrowthPercent);
        }

        [Fact]
        public void UnlimitedMax() => Assert.Null(Map(maxSizePages: -1).MaxSizeKB);

        [Fact]
        public void NoGrowthAllowedMax() => Assert.Equal(5000L, Map(maxSizePages: 0, sizeKB: 5000).MaxSizeKB);

        [Fact]
        public void FixedMax() => Assert.Equal(102400L, Map(maxSizePages: 12800).MaxSizeKB);

        [Fact]
        public void TypeNames()
        {
            Assert.Equal("DATA", Map(typeDesc: "ROWS").Type);
            Assert.Equal("LOG", Map(typeDesc: "LOG").Type);
        }

        [Fact]
        public void CarriesNamesAndSizes()
        {
            var f = Map(sizeKB: 7000);
            Assert.Equal("Sales", f.Database);
            Assert.Equal("Sales_data", f.File);
            Assert.Equal(@"D:\", f.Drive);
            Assert.Equal(7000L, f.SizeKB);
            Assert.Equal(100L, f.UsedKB);
        }

        [Fact]
        public void OneLogFileGetsAll()
        {
            var logs = new List<FileEntry> { new FileEntry { SizeKB = 100 } };
            SnapshotMath.SplitLogUsed(logs, 40);
            Assert.Equal(40L, logs[0].UsedKB);
        }

        [Fact]
        public void LogSplitBySize()
        {
            var logs = new List<FileEntry> { new FileEntry { SizeKB = 300 }, new FileEntry { SizeKB = 100 } };
            SnapshotMath.SplitLogUsed(logs, 1000);
            Assert.Equal(750L, logs[0].UsedKB);
            Assert.Equal(250L, logs[1].UsedKB);
        }

        [Fact]
        public void LockTimeoutReason() => Assert.Equal("Lock wait over 5 s", SnapshotMath.SkipReason(1222, "x"));

        [Fact]
        public void OtherReason() => Assert.Equal("no access", SnapshotMath.SkipReason(916, "no access"));

        [Theory]
        [InlineData(229, true)]    // permission denied on an object
        [InlineData(297, true)]    // user doesn't have permission
        [InlineData(300, true)]    // VIEW SERVER STATE permission denied
        [InlineData(-2, false)]    // command timeout: just this database
        [InlineData(1222, false)]  // lock timeout: handled by skipping the database
        [InlineData(4060, false)]
        public void OnlyPermissionErrorsTurnOffUsageForTheRestOfTheScan(int number, bool expected)
            => Assert.Equal(expected, SnapshotMath.IsPermissionError(number));

        [Fact]
        public void LostConnectionSkipsTheRest()
        {
            var databases = new List<DatabaseEntry> { new DatabaseEntry { Name = "A" } };
            SnapshotMath.SkipRemaining(databases, new[] { "B", "C" });

            Assert.Equal(new[] { "A", "B", "C" }, databases.Select(d => d.Name));
            Assert.Null(databases[0].Skipped);
            Assert.All(databases.Skip(1), d => Assert.Equal(SnapshotMath.CONNECTION_LOST_REASON, d.Skipped));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Data;
using SqlDbStat.Services;
using Xunit;

namespace SqlDbStat.Tests
{
    /// <summary>Rows shaped like SqlQueries.FILE_VOLUMES.</summary>
    public class VolumeRowTests
    {
        private static IDataReader Rows(params object[][] rows)
        {
            var table = new DataTable();
            table.Columns.Add("DatabaseName", typeof(string));
            table.Columns.Add("file_id", typeof(int));
            table.Columns.Add("volume_mount_point", typeof(string));
            table.Columns.Add("logical_volume_name", typeof(string));
            table.Columns.Add("TotalKB", typeof(long));
            table.Columns.Add("FreeKB", typeof(long));
            foreach (var row in rows) table.Rows.Add(row);
            return table.CreateDataReader();
        }

        private static (Dictionary<(string, int), string> drives, List<VolumeEntry> volumes) ReadAll(IDataReader reader)
        {
            var drives = new Dictionary<(string, int), string>();
            var volumes = new List<VolumeEntry>();
            while (reader.Read()) SnapshotMath.ReadVolumeRow(reader, drives, volumes);
            return (drives, volumes);
        }

        [Fact]
        public void MapsFilesToDrivesAndDedupesVolumes()
        {
            var (drives, volumes) = ReadAll(Rows(
                new object[] { "Sales", 1, @"D:\", "Data", 1000L, 300L },
                new object[] { "Sales", 2, @"L:\", "Logs", 500L, 200L },
                new object[] { "Ops", 1, @"D:\", "Data", 1000L, 300L }));

            Assert.Equal(@"D:\", drives[("Ops", 1)]);
            Assert.Equal(2, volumes.Count);
            Assert.Equal("Logs", volumes[1].Label);
        }

        [Fact]
        public void NullMountPointIsSkipped()
        {
            // sys.dm_os_volume_stats.volume_mount_point is NULL on SQL Server on Linux.
            var (drives, volumes) = ReadAll(Rows(
                new object[] { "Sales", 1, DBNull.Value, DBNull.Value, 1000L, 300L }));

            Assert.Empty(drives);
            Assert.Empty(volumes);
        }

        [Fact]
        public void NullDatabaseNameIsSkipped()
        {
            var (drives, volumes) = ReadAll(Rows(new object[] { DBNull.Value, 1, @"D:\", "Data", 1000L, 300L }));
            Assert.Empty(drives);
            Assert.Empty(volumes);
        }

        [Fact]
        public void NullLabelIsAllowed()
        {
            var (_, volumes) = ReadAll(Rows(new object[] { "Sales", 1, @"D:\", DBNull.Value, 1000L, 300L }));
            Assert.Null(Assert.Single(volumes).Label);
        }
    }
}

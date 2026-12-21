namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Storage.Distributed;
    using PepperX.StorageNode.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// Where the shards of an extent go (archive/STORAGE_BACKEND_PLAN.md, ST5).
    /// </summary>
    public static class PlacementSuite
    {
        private const string _Suite = "Placement";
        private const int _Extents = 100000;
        private const long _Tib = 1099511627776;

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(_Suite, "Placement of shards (ST5)", new List<TestCaseDescriptor>
            {
                Case("Distribution", "100,000 extents fill equal volumes evenly, and unequal ones in proportion to their free space", Distribution),
                Case("Join", "A storage node that joins takes its share, and nothing moves between the others", Join),
                Case("Domains", "Two shards never share a failure domain, at each level, and racks of two zones may have one name", Domains),
                Case("Space", "Volumes without room are left out, and domains that are taken are not offered again", Space),
                Case("Stable", "Every controller chooses the same volumes, whatever order it knows them in", Stable)
            });
        }

        private static TestCaseDescriptor Case(string id, string name, Action run)
        {
            return new TestCaseDescriptor(_Suite, id, name, (CancellationToken ct) =>
            {
                run();
                return Task.CompletedTask;
            });
        }

        private static TopologyVolume Volume(string id, string zone, string rack, string host, long freeBytes)
        {
            StorageNodeRow row = new StorageNodeRow();
            row.Record.Id = "stn_" + host;
            row.Record.FailureDomain = new FailureDomain { Zone = zone, Rack = rack, Host = host };
            return new TopologyVolume(new StorageVolumeRecord { Id = id, StorageNodeId = row.Record.Id, TotalBytes = 2 * _Tib, FreeBytes = freeBytes }, new TopologyNode(row, null));
        }

        private static List<TopologyVolume> Volumes(int count, Func<int, long>? free = null)
        {
            return Enumerable.Range(0, count).Select(i => Volume("vol_" + i, "zone" + i % 3, "rack" + i % 2, "host" + i, free == null ? _Tib : free(i))).ToList();
        }

        private static Dictionary<string, int> Fill(List<TopologyVolume> volumes, IEnumerable<string> extents, int copies)
        {
            Dictionary<string, int> counts = volumes.ToDictionary(volume => volume.Id, volume => 0, StringComparer.Ordinal);
            foreach (string extent in extents)
            {
                foreach (TopologyVolume volume in ShardPlacement.Rank(volumes, extent, FailureDomainLevelEnum.Host, 0).Take(copies)) counts[volume.Id]++;
            }
            return counts;
        }

        private static void Distribution()
        {
            List<string> extents = Enumerable.Range(0, _Extents).Select(i => IdGenerator.GenerateExtentId()).ToList();
            foreach (int copies in new int[] { 1, 3, 6 })
            {
                double mean = (double)_Extents * copies / 10;
                foreach (KeyValuePair<string, int> volume in Fill(Volumes(10), extents, copies))
                    Check.True(Math.Abs(volume.Value - mean) < 0.05 * mean, copies + " copies: " + volume.Key + " has " + volume.Value + ", the mean is " + mean);
            }
            // Half of the volumes have three times the room.
            Dictionary<string, int> unequal = Fill(Volumes(10, i => i < 5 ? _Tib : 3 * _Tib), extents, 1);
            double ratio = (double)unequal.Where(volume => volume.Key[4] >= '5').Sum(volume => volume.Value) / unequal.Where(volume => volume.Key[4] < '5').Sum(volume => volume.Value);
            Check.True(ratio > 2.85 && ratio < 3.15, "three times the room gets " + ratio + " times the extents");
        }

        private static void Join()
        {
            List<TopologyVolume> before = Volumes(9);
            List<TopologyVolume> after = Volumes(10);
            int moved = 0;
            for (int i = 0; i < _Extents; i++)
            {
                string extent = IdGenerator.GenerateExtentId();
                HashSet<string> old = ShardPlacement.Rank(before, extent, FailureDomainLevelEnum.Host, 0).Take(3).Select(volume => volume.Id).ToHashSet(StringComparer.Ordinal);
                List<string> added = ShardPlacement.Rank(after, extent, FailureDomainLevelEnum.Host, 0).Take(3).Select(volume => volume.Id).Where(id => !old.Contains(id)).ToList();
                if (added.Count == 0) continue;
                Check.Equal("vol_9", String.Join(",", added), "what changes is the new volume alone");
                moved++;
            }
            Check.True(Math.Abs(moved - 0.3 * _Extents) < 0.015 * _Extents, moved + " of " + _Extents + " extents have a shard on the new one of ten");
        }

        private static void Domains()
        {
            // Twelve hosts in three zones with two racks each.
            List<TopologyVolume> volumes = Enumerable.Range(0, 24).Select(i => Volume("vol_" + i, "zone" + i % 3, "rack" + i % 2, "host" + i % 12, _Tib)).ToList();
            for (int i = 0; i < 2000; i++)
            {
                string extent = IdGenerator.GenerateExtentId();
                CheckDistinct(volumes, extent, FailureDomainLevelEnum.Host, 12);
                CheckDistinct(volumes, extent, FailureDomainLevelEnum.Rack, 6);
                CheckDistinct(volumes, extent, FailureDomainLevelEnum.Zone, 3);
            }
        }

        private static void CheckDistinct(List<TopologyVolume> volumes, string extent, FailureDomainLevelEnum level, int count)
        {
            List<TopologyVolume> ranked = ShardPlacement.Rank(volumes, extent, level, 0);
            Check.Equal(count, ranked.Count, "one volume of each " + level);
            Check.Equal(count, ranked.Select(volume => volume.Node.DomainOf(level)).Distinct().Count(), "each " + level + " once");
        }

        private static void Space()
        {
            List<TopologyVolume> volumes = Volumes(6, i => i * 1000);
            List<TopologyVolume> ranked = ShardPlacement.Rank(volumes, "ext_a", FailureDomainLevelEnum.Host, 2500);
            Check.Equal("vol_3,vol_4,vol_5", String.Join(",", ranked.Select(volume => volume.Id).Order(StringComparer.Ordinal)), "volumes with room");
            HashSet<string> used = new HashSet<string>(StringComparer.Ordinal) { volumes[4].Node.DomainOf(FailureDomainLevelEnum.Host) };
            ranked = ShardPlacement.Rank(volumes, "ext_a", FailureDomainLevelEnum.Host, 2500, used);
            Check.Equal("vol_3,vol_5", String.Join(",", ranked.Select(volume => volume.Id).Order(StringComparer.Ordinal)), "volumes in free domains");
            Check.Equal(0, ShardPlacement.Rank(new List<TopologyVolume>(), "ext_a", FailureDomainLevelEnum.Host, 0).Count, "no volumes");
        }

        private static void Stable()
        {
            List<TopologyVolume> volumes = Volumes(8);
            List<TopologyVolume> reversed = Enumerable.Reverse(volumes).ToList();
            for (int i = 0; i < 1000; i++)
            {
                string extent = "ext_" + i;
                Check.Equal(String.Join(",", ShardPlacement.Rank(volumes, extent, FailureDomainLevelEnum.Host, 0).Select(volume => volume.Id)),
                    String.Join(",", ShardPlacement.Rank(reversed, extent, FailureDomainLevelEnum.Host, 0).Select(volume => volume.Id)), "order for " + extent);
            }
        }
    }
}

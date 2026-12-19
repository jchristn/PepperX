namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Collections.Generic;
    using System.IO.Hashing;
    using System.Text;
    using PepperX.Core.Enums;

    /// <summary>
    /// Chooses the volumes of an extent: weighted rendezvous hashing, so that each volume fills in proportion to its free space and a
    /// new one takes only its share. Two shards never share a failure domain.
    /// </summary>
    public static class ShardPlacement
    {
        private const double _Unit = 1.0 / (1UL << 53);

        /// <summary>
        /// Rank volumes for an extent.
        /// </summary>
        /// <param name="volumes">Volumes to choose from.</param>
        /// <param name="extentId">Extent.</param>
        /// <param name="level">What two shards never share.</param>
        /// <param name="bytes">Bytes that each shard needs. Volumes with less free space are left out.</param>
        /// <param name="usedDomains">Failure domains that are taken already, or null.</param>
        /// <returns>The best volume of each failure domain, best first. The first ones are to be used, the others are there to try next.</returns>
        public static List<TopologyVolume> Rank(IReadOnlyList<TopologyVolume> volumes, string extentId, FailureDomainLevelEnum level, long bytes, IReadOnlySet<string>? usedDomains = null)
        {
            ArgumentNullException.ThrowIfNull(volumes);
            if (String.IsNullOrEmpty(extentId)) throw new ArgumentNullException(nameof(extentId));
            ulong extent = XxHash3.HashToUInt64(Encoding.UTF8.GetBytes(extentId));
            List<KeyValuePair<double, TopologyVolume>> scored = new List<KeyValuePair<double, TopologyVolume>>(volumes.Count);
            foreach (TopologyVolume volume in volumes)
            {
                long free = volume.Record.FreeBytes;
                if (free <= bytes) continue;
                double draw = ((Mix(extent ^ volume.Hash) >> 11) + 0.5) * _Unit;
                double score = -free / Math.Log(draw);
                // A storage node that this controller just failed to reach comes last, and is still better than no storage node.
                if (volume.Node.Link != null && volume.Node.Link.IsAvoided) score = -1 / score;
                scored.Add(new KeyValuePair<double, TopologyVolume>(score, volume));
            }
            scored.Sort((a, b) => b.Key.CompareTo(a.Key));

            List<TopologyVolume> chosen = new List<TopologyVolume>();
            HashSet<string> taken = usedDomains == null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(usedDomains, StringComparer.Ordinal);
            foreach (KeyValuePair<double, TopologyVolume> candidate in scored)
            {
                if (taken.Add(candidate.Value.Node.DomainOf(level))) chosen.Add(candidate.Value);
            }
            return chosen;
        }

        private static ulong Mix(ulong value)
        {
            value ^= value >> 30;
            value *= 0xbf58476d1ce4e5b9;
            value ^= value >> 27;
            value *= 0x94d049bb133111eb;
            return value ^ (value >> 31);
        }
    }
}

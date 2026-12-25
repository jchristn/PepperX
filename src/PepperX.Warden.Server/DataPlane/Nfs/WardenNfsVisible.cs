namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// The containers one principal may mount, as last computed.
    /// </summary>
    public sealed class WardenNfsVisible
    {
        /// <summary>
        /// The containers, by name. Never null.
        /// </summary>
        public SortedDictionary<string, FrontendContainer> Containers { get; }

        /// <summary>
        /// When they were computed, in <see cref="Environment.TickCount64"/> milliseconds.
        /// </summary>
        public long ReadMs { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="containers">Containers by name.</param>
        /// <param name="readMs">When they were computed.</param>
        public WardenNfsVisible(SortedDictionary<string, FrontendContainer> containers, long readMs)
        {
            Containers = containers ?? new SortedDictionary<string, FrontendContainer>(StringComparer.Ordinal);
            ReadMs = readMs;
        }
    }
}

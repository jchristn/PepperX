namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Threading;
    using PepperX.StorageNode.Core.Clients;

    /// <summary>
    /// What this controller knows about reaching one storage node, kept while the topology around it changes.
    /// </summary>
    public sealed class StorageNodeLink
    {
        /// <summary>
        /// Client.
        /// </summary>
        public IStorageNodeClient Client { get; }

        /// <summary>
        /// Whether the storage node runs inside this process.
        /// </summary>
        public bool IsInProcess { get; }

        /// <summary>
        /// Moving average of the time to the first byte of a read, in microseconds.
        /// </summary>
        public long LatencyMicroseconds
        {
            get
            {
                return Interlocked.Read(ref _LatencyMicroseconds);
            }
        }

        /// <summary>
        /// Whether this controller has just failed to use the storage node. It is then avoided for a few seconds, long before the
        /// controllers agree on anything.
        /// </summary>
        public bool IsAvoided
        {
            get
            {
                return Environment.TickCount64 < Interlocked.Read(ref _AvoidUntil);
            }
        }

        private const int _AvoidMs = 5000;
        private long _LatencyMicroseconds = 0;
        private long _AvoidUntil = 0;

        /// <summary>
        /// Instantiate the link.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="isInProcess">Whether the storage node runs inside this process.</param>
        public StorageNodeLink(IStorageNodeClient client, bool isInProcess)
        {
            Client = client ?? throw new ArgumentNullException(nameof(client));
            IsInProcess = isInProcess;
        }

        /// <summary>
        /// Record that the storage node answered.
        /// </summary>
        /// <param name="latency">Time that it took, or null when that says nothing.</param>
        public void Succeeded(TimeSpan? latency)
        {
            Interlocked.Exchange(ref _AvoidUntil, 0);
            if (!latency.HasValue) return;
            long sample = (long)latency.Value.TotalMicroseconds;
            long average = Interlocked.Read(ref _LatencyMicroseconds);
            // Two reads at once may lose one sample, which an average can bear.
            Interlocked.Exchange(ref _LatencyMicroseconds, average == 0 ? sample : average + (sample - average) / 8);
        }

        /// <summary>
        /// Record that the storage node did not answer.
        /// </summary>
        public void Failed()
        {
            Interlocked.Exchange(ref _AvoidUntil, Environment.TickCount64 + _AvoidMs);
        }
    }
}

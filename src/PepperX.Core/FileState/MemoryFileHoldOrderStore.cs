namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;

    /// <summary>
    /// Release orders in process memory, for Memory mode, where only servers outside the process need any. Safe for concurrent use.
    /// </summary>
    public sealed class MemoryFileHoldOrderStore : IFileHoldOrderStore
    {
        #region Private-Members

        private readonly object _Lock = new object();
        private readonly SortedDictionary<long, FileHoldOrder> _Orders = new SortedDictionary<long, FileHoldOrder>();
        private readonly Dictionary<long, DateTimeOffset> _Made = new Dictionary<long, DateTimeOffset>();
        private long _Last = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public MemoryFileHoldOrderStore()
        {
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<long> AddAsync(FileHoldRecord hold, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(hold);
            lock (_Lock)
            {
                foreach (FileHoldOrder order in _Orders.Values)
                {
                    if (order.Released == null && String.Equals(order.HoldId, hold.Id, StringComparison.Ordinal)) return Task.FromResult(order.OrderId);
                }
                long id = ++_Last;
                _Orders[id] = new FileHoldOrder { OrderId = id, InstanceId = hold.InstanceId, Protocol = hold.Protocol, HoldId = hold.Id, Kind = hold.Kind };
                _Made[id] = DateTimeOffset.UtcNow;
                return Task.FromResult(id);
            }
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<FileHoldOrder>> ListOpenAsync(IReadOnlyCollection<string> instanceIds, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(instanceIds);
            HashSet<string> wanted = new HashSet<string>(instanceIds, StringComparer.Ordinal);
            List<FileHoldOrder> open = new List<FileHoldOrder>();
            lock (_Lock)
            {
                foreach (FileHoldOrder order in _Orders.Values)
                {
                    if (order.Released == null && wanted.Contains(order.InstanceId)) open.Add(Copy(order));
                }
            }
            return Task.FromResult<IReadOnlyList<FileHoldOrder>>(open);
        }

        /// <inheritdoc />
        public Task<FileHoldOrder?> ReadAsync(long orderId, CancellationToken token)
        {
            lock (_Lock)
            {
                return Task.FromResult(_Orders.TryGetValue(orderId, out FileHoldOrder? order) ? Copy(order) : null);
            }
        }

        /// <inheritdoc />
        public Task AnswerAsync(long orderId, string instanceId, string? failure, CancellationToken token)
        {
            lock (_Lock)
            {
                if (_Orders.TryGetValue(orderId, out FileHoldOrder? order) && order.Released == null && String.Equals(order.InstanceId, instanceId, StringComparison.Ordinal))
                {
                    order.Released = failure == null;
                    order.Message = failure;
                }
            }
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<int> PurgeAsync(DateTimeOffset before, CancellationToken token)
        {
            lock (_Lock)
            {
                List<long> old = new List<long>();
                foreach (KeyValuePair<long, DateTimeOffset> made in _Made)
                {
                    if (made.Value < before) old.Add(made.Key);
                }
                foreach (long id in old)
                {
                    _Made.Remove(id);
                    _Orders.Remove(id);
                }
                return Task.FromResult(old.Count);
            }
        }

        #endregion

        #region Private-Methods

        // The caller changes what it gets.
        private static FileHoldOrder Copy(FileHoldOrder order)
        {
            return new FileHoldOrder { OrderId = order.OrderId, InstanceId = order.InstanceId, Protocol = order.Protocol, HoldId = order.HoldId, Kind = order.Kind, Released = order.Released, Message = order.Message };
        }

        #endregion
    }
}

namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Takes the batches of an audit queue in a test, and can keep the queue waiting. Thread-safe.
    /// </summary>
    internal sealed class AuditStoreProbe
    {
        private readonly object _Sync = new object();
        private List<AuditRecord> _Records = new List<AuditRecord>();

        /// <summary>
        /// True while the database does not answer.
        /// </summary>
        internal volatile bool IsDown = false;
        private TaskCompletionSource _Open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        internal AuditStoreProbe()
        {
            _Open.SetResult();
        }

        internal async Task<IReadOnlyList<AuditRecord>> StoreAsync(IReadOnlyList<AuditRecord> records)
        {
            Task open;
            lock (_Sync) open = _Open.Task;
            await open.ConfigureAwait(false);
            if (IsDown) return records;
            lock (_Sync) _Records.AddRange(records);
            return Array.Empty<AuditRecord>();
        }

        internal void Hold()
        {
            lock (_Sync)
            {
                if (_Open.Task.IsCompleted) _Open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        internal void Release()
        {
            lock (_Sync) _Open.TrySetResult();
        }

        internal List<AuditRecord> Take()
        {
            lock (_Sync)
            {
                List<AuditRecord> taken = _Records;
                _Records = new List<AuditRecord>();
                return taken;
            }
        }
    }
}

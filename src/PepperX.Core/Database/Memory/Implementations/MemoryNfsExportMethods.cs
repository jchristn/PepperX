namespace PepperX.Core.Database.Memory.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;

    /// <summary>
    /// NFS exports held in process memory (Memory mode). An export of a container that no longer exists is dropped the next
    /// time exports are read, which is how deleting a container deletes its exports here.
    /// </summary>
    internal sealed class MemoryNfsExportMethods : INfsExportMethods
    {
        #region Private-Members

        private readonly MemoryStore _Store;
        private readonly object _Sync = new object();
        private readonly Dictionary<string, NfsExport> _Exports = new Dictionary<string, NfsExport>(StringComparer.Ordinal);
        private byte[]? _Secret = null;

        #endregion

        #region Constructors-and-Factories

        internal MemoryNfsExportMethods(MemoryStore store)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        #endregion

        #region Public-Methods

        public Task<List<NfsExport>> ReadAllAsync(CancellationToken token = default)
        {
            lock (_Sync)
            {
                DropOrphansLocked();
                return Task.FromResult(_Exports.Values.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).Select(e => e.Clone()).ToList());
            }
        }

        public Task<NfsExport?> ReadAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            lock (_Sync)
            {
                DropOrphansLocked();
                return Task.FromResult(_Exports.TryGetValue(id, out NfsExport? export) ? export.Clone() : null);
            }
        }

        public Task<bool> CreateAsync(NfsExport export, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(export);
            lock (_Sync)
            {
                DropOrphansLocked();
                if (NameTakenLocked(export.Name, export.Id)) return Task.FromResult(false);
                NfsExport stored = export.Clone();
                stored.Warnings = null;
                _Exports[stored.Id] = stored;
                return Task.FromResult(true);
            }
        }

        public Task<bool> UpdateAsync(NfsExport export, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(export);
            lock (_Sync)
            {
                if (!_Exports.TryGetValue(export.Id, out NfsExport? current)) throw new KeyNotFoundException("No NFS export has ID '" + export.Id + "'.");
                if (NameTakenLocked(export.Name, export.Id)) return Task.FromResult(false);
                NfsExport stored = export.Clone();
                stored.Warnings = null;
                stored.CreatedUtc = current.CreatedUtc;
                stored.LastClientAddress = current.LastClientAddress;
                stored.LastClientUtc = current.LastClientUtc;
                _Exports[stored.Id] = stored;
                return Task.FromResult(true);
            }
        }

        public Task<bool> DeleteAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            lock (_Sync)
            {
                return Task.FromResult(_Exports.Remove(id));
            }
        }

        public Task RecordClientAsync(string id, string address, DateTime utc, CancellationToken token = default)
        {
            lock (_Sync)
            {
                if (_Exports.TryGetValue(id, out NfsExport? export))
                {
                    export.LastClientAddress = address;
                    export.LastClientUtc = utc;
                }
            }
            return Task.CompletedTask;
        }

        public Task<byte[]> ReadOrCreateFileHandleSecretAsync(byte[] candidate, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(candidate);
            lock (_Sync)
            {
                _Secret ??= (byte[])candidate.Clone();
                return Task.FromResult((byte[])_Secret.Clone());
            }
        }

        #endregion

        #region Private-Methods

        private bool NameTakenLocked(string name, string id)
        {
            return _Exports.Values.Any(e => String.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase) && !String.Equals(e.Id, id, StringComparison.Ordinal));
        }

        private void DropOrphansLocked()
        {
            List<string> orphans = _Exports.Values.Where(e => _Store.GetContainer(e.ContainerId) == null).Select(e => e.Id).ToList();
            foreach (string id in orphans) _Exports.Remove(id);
        }

        #endregion
    }
}

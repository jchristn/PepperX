namespace PepperX.Core.Database.Memory.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Models;

    /// <summary>
    /// Memory implementation of <see cref="ISmbMethods"/> (archive/FILE_PROTOCOLS_PLAN.md F6): shares and accounts live in process memory
    /// and are lost on restart. The share service fills in container names.
    /// </summary>
    internal sealed class MemorySmbMethods : ISmbMethods
    {
        #region Private-Members

        private readonly object _Lock = new object();
        private readonly Dictionary<string, SmbShare> _Shares = new Dictionary<string, SmbShare>(StringComparer.Ordinal);
        private readonly Dictionary<string, SmbAccountRecord> _Accounts = new Dictionary<string, SmbAccountRecord>(StringComparer.OrdinalIgnoreCase);
        private string? _AccountKey = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        internal MemorySmbMethods()
        {
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<List<SmbShare>> ListSharesAsync(CancellationToken token = default)
        {
            List<SmbShare> ret = new List<SmbShare>();
            lock (_Lock)
            {
                foreach (SmbShare share in _Shares.Values) ret.Add(share.Clone());
            }
            return Task.FromResult(ret);
        }

        /// <inheritdoc />
        public Task<SmbShare?> ReadShareAsync(string id, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(id);
            lock (_Lock)
            {
                return Task.FromResult(_Shares.TryGetValue(id, out SmbShare? share) ? share.Clone() : null);
            }
        }

        /// <inheritdoc />
        public Task CreateShareAsync(SmbShare share, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(share);
            lock (_Lock)
            {
                if (_Shares.Count >= ISmbMethods.MaxRecords) throw new InvalidOperationException("The cluster has " + ISmbMethods.MaxRecords + " SMB shares, the most it keeps.");
                RequireNameFree(share);
                _Shares[share.Id] = share.Clone();
            }
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<bool> UpdateShareAsync(SmbShare share, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(share);
            lock (_Lock)
            {
                if (!_Shares.TryGetValue(share.Id, out SmbShare? existing)) return Task.FromResult(false);
                RequireNameFree(share);
                SmbShare copy = share.Clone();
                copy.LastClientAddress = existing.LastClientAddress;
                copy.LastClientUtc = existing.LastClientUtc;
                copy.CreatedUtc = existing.CreatedUtc;
                _Shares[share.Id] = copy;
                return Task.FromResult(true);
            }
        }

        /// <inheritdoc />
        public Task TouchShareAsync(string id, string address, DateTime utc, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(id);
            lock (_Lock)
            {
                if (_Shares.TryGetValue(id, out SmbShare? share))
                {
                    share.LastClientAddress = address;
                    share.LastClientUtc = utc;
                }
            }
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<bool> DeleteShareAsync(string id, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(id);
            lock (_Lock)
            {
                return Task.FromResult(_Shares.Remove(id));
            }
        }

        /// <inheritdoc />
        public Task<List<SmbAccountRecord>> ListAccountsAsync(CancellationToken token = default)
        {
            List<SmbAccountRecord> ret = new List<SmbAccountRecord>();
            lock (_Lock)
            {
                foreach (SmbAccountRecord account in _Accounts.Values) ret.Add(account.Clone());
            }
            return Task.FromResult(ret);
        }

        /// <inheritdoc />
        public Task<SmbAccountRecord?> ReadAccountAsync(string name, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(name);
            lock (_Lock)
            {
                return Task.FromResult(_Accounts.TryGetValue(name, out SmbAccountRecord? account) ? account.Clone() : null);
            }
        }

        /// <inheritdoc />
        public Task CreateAccountAsync(SmbAccountRecord account, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(account);
            lock (_Lock)
            {
                if (_Accounts.Count >= ISmbMethods.MaxRecords) throw new InvalidOperationException("The cluster has " + ISmbMethods.MaxRecords + " SMB accounts, the most it keeps.");
                if (_Accounts.ContainsKey(account.Name)) throw new InvalidOperationException("An SMB account named '" + account.Name + "' exists already. Choose another name.");
                _Accounts[account.Name] = account.Clone();
            }
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<bool> UpdateAccountAsync(SmbAccountRecord account, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(account);
            lock (_Lock)
            {
                if (!_Accounts.TryGetValue(account.Name, out SmbAccountRecord? existing)) return Task.FromResult(false);
                SmbAccountRecord copy = account.Clone();
                copy.CreatedUtc = existing.CreatedUtc;
                _Accounts.Remove(account.Name);
                _Accounts[account.Name] = copy;
                return Task.FromResult(true);
            }
        }

        /// <inheritdoc />
        public Task<bool> DeleteAccountAsync(string name, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(name);
            lock (_Lock)
            {
                return Task.FromResult(_Accounts.Remove(name));
            }
        }

        /// <inheritdoc />
        public Task<string> EnsureAccountKeyAsync(string candidate, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(candidate);
            lock (_Lock)
            {
                _AccountKey ??= candidate;
                return Task.FromResult(_AccountKey);
            }
        }

        #endregion

        #region Private-Methods

        private void RequireNameFree(SmbShare share)
        {
            foreach (SmbShare other in _Shares.Values)
            {
                if (other.Id != share.Id && String.Equals(other.Name, share.Name, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("An SMB share named '" + share.Name + "' exists already. Choose another name.");
            }
        }

        #endregion
    }
}

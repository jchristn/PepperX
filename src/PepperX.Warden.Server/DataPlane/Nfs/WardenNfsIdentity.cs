namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Services;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using SyslogLogging;

    /// <summary>
    /// The name Warden's NFS server has on the nodes (FP9.8). It must survive a restart, or the nodes could not tell a restarted
    /// server, whose clients reclaim their locks, from a new one. The names and their secrets are in Warden's database. A server
    /// takes the name it had last time on this host and port; else one no server uses, such as that of a replica that is gone; else
    /// a new one. A lease in the database says which are in use. Thread-safe.
    /// </summary>
    internal sealed class WardenNfsIdentity
    {
        /// <summary>
        /// Names of the leases start with this.
        /// </summary>
        public const string LeasePrefix = "file-instance/";

        private const string _Header = "[WardenNfs] ";
        private const int _SecretBytes = 32;
        private static readonly TimeSpan _Lease = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan _Renew = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan _KeepUnused = TimeSpan.FromDays(30);
        private readonly DatabaseDriverBase _Database;
        private readonly SecretProtector _Protector;
        private readonly string _HostKey;
        private readonly LoggingModule? _Logging;
        private readonly string _Holder = Guid.NewGuid().ToString("N");
        private FileInstance? _Current = null;
        private bool _Moved = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="protector">Encrypts the secrets.</param>
        /// <param name="hostKey">What stays the same when this server restarts: host and port.</param>
        /// <param name="logging">Logging, or null.</param>
        public WardenNfsIdentity(DatabaseDriverBase database, SecretProtector protector, string hostKey, LoggingModule? logging)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Protector = protector ?? throw new ArgumentNullException(nameof(protector));
            ArgumentException.ThrowIfNullOrEmpty(hostKey);
            _HostKey = hostKey;
            _Logging = logging;
        }

        /// <summary>
        /// The name to register under.
        /// </summary>
        /// <param name="refused">A name the nodes refused, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The identity.</returns>
        public async Task<FileStateIdentity> IdentifyAsync(string? refused, CancellationToken token)
        {
            FileInstance? current = Volatile.Read(ref _Current);
            if (current != null)
            {
                bool mine = !String.Equals(current.Id, refused, StringComparison.Ordinal) && await AcquireAsync(current.Id, token).ConfigureAwait(false);
                if (mine) return IdentityOf(current);
                // Another server with this host's name took it. Two of them must not take it from each other in turns.
                _Logging?.Warn(_Header + "another Warden uses the name " + current.Id + " on the nodes; taking another one");
                Volatile.Write(ref _Current, null);
                _Moved = true;
            }

            List<FileInstance> known = await _Database.FileInstances.ListAsync(token).ConfigureAwait(false);
            // A secret encrypted with another key is of no use.
            known.RemoveAll(row => !_Protector.TryUnprotect(row.SecretEncrypted, out string? secret) || String.IsNullOrEmpty(secret));
            foreach (FileInstance row in known)
            {
                if (_Moved || !String.Equals(row.HostKey, _HostKey, StringComparison.Ordinal) || String.Equals(row.Id, refused, StringComparison.Ordinal)) continue;
                // This host's own name: its last holder is a process that is gone, whatever its lease says.
                Lease? held = await _Database.Leases.ReadAsync(LeasePrefix + row.Id, token).ConfigureAwait(false);
                if (held != null && !String.Equals(held.Holder, _Holder, StringComparison.Ordinal)) await _Database.Leases.ReleaseAsync(LeasePrefix + row.Id, held.Holder, token).ConfigureAwait(false);
                if (await AcquireAsync(row.Id, token).ConfigureAwait(false)) return await TakeAsync(row, token).ConfigureAwait(false);
            }

            foreach (FileInstance row in known)
            {
                if (String.Equals(row.Id, refused, StringComparison.Ordinal) || !await AcquireAsync(row.Id, token).ConfigureAwait(false)) continue;
                if (DateTime.UtcNow - row.LastUpdateUtc <= _KeepUnused) return await TakeAsync(row, token).ConfigureAwait(false);
                await _Database.FileInstances.DeleteAsync(row.Id, token).ConfigureAwait(false);
                await _Database.Leases.ReleaseAsync(LeasePrefix + row.Id, _Holder, token).ConfigureAwait(false);
            }

            FileInstance created = new FileInstance
            {
                Id = FileSystemApiService.RemoteInstancePrefix + Guid.NewGuid().ToString("N"),
                HostKey = _Moved ? String.Empty : _HostKey
            };
            created.SecretEncrypted = _Protector.Protect(Convert.ToHexString(RandomNumberGenerator.GetBytes(_SecretBytes)));
            await AcquireAsync(created.Id, token).ConfigureAwait(false);
            await _Database.FileInstances.CreateAsync(created, token).ConfigureAwait(false);
            Volatile.Write(ref _Current, created);
            return IdentityOf(created);
        }

        /// <summary>
        /// Keep the name until cancelled.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RunAsync(CancellationToken token)
        {
            using (PeriodicTimer timer = new PeriodicTimer(_Renew))
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    FileInstance? current = Volatile.Read(ref _Current);
                    if (current == null) continue;
                    try
                    {
                        // Without the lease the name can be taken, and the nodes then refuse this server's calls: nothing else depends
                        // on it.
                        await AcquireAsync(current.Id, token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
                    {
                        _Logging?.Warn(_Header + "the lease on the name " + current.Id + " could not be renewed: " + ex.Message);
                    }
                }
            }
        }

        /// <summary>
        /// Give the name back, for the next server.
        /// </summary>
        /// <returns>Task.</returns>
        public async Task ReleaseAsync()
        {
            FileInstance? current = Interlocked.Exchange(ref _Current, null);
            if (current == null) return;
            try
            {
                await _Database.Leases.ReleaseAsync(LeasePrefix + current.Id, _Holder, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _Logging?.Warn(_Header + "the lease on the name " + current.Id + " could not be released: " + ex.Message);
            }
        }

        private Task<bool> AcquireAsync(string id, CancellationToken token)
        {
            DateTime now = DateTime.UtcNow;
            return _Database.Leases.TryAcquireAsync(LeasePrefix + id, _Holder, now, now.Add(_Lease), token);
        }

        private async Task<FileStateIdentity> TakeAsync(FileInstance row, CancellationToken token)
        {
            row.HostKey = _Moved ? String.Empty : _HostKey;
            row.LastUpdateUtc = DateTime.UtcNow;
            await _Database.FileInstances.UpdateAsync(row, token).ConfigureAwait(false);
            Volatile.Write(ref _Current, row);
            return IdentityOf(row);
        }

        private FileStateIdentity IdentityOf(FileInstance row)
        {
            if (!_Protector.TryUnprotect(row.SecretEncrypted, out string? secret) || String.IsNullOrEmpty(secret)) throw new InvalidOperationException("The secret of the NFS server name " + row.Id + " cannot be read.");
            return new FileStateIdentity(row.Id, secret);
        }
    }
}

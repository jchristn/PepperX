namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Net;
    using System.Threading;
    using OpenNFS.Server;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// The connections NFS calls arrive on: a gauge, and one request history entry per connection with its calls and refusals (FP14).
    /// OpenNFS does not say when a connection ends, so one without calls for <see cref="IdleAfter"/> is taken as ended; if it calls
    /// again it gets another entry.
    /// </summary>
    internal sealed class WardenNfsConnections : IDisposable
    {
        /// <summary>
        /// How long a connection may be silent. NFS 4 clients renew their lease more often, and NFS 3 clients close an idle connection
        /// after five minutes.
        /// </summary>
        internal static readonly TimeSpan IdleAfter = TimeSpan.FromMinutes(5);

        internal int Count
        {
            get
            {
                return _Connections.Count;
            }
        }

        private const int _MaxTracked = 65536;
        private const int _Ok = 200;
        private const int _Unauthorized = 401;
        private const string _Path = "/nfs";
        private static readonly TimeSpan _SweepInterval = TimeSpan.FromSeconds(15);
        private readonly ConcurrentDictionary<IPEndPoint, WardenNfsConnection> _Connections = new ConcurrentDictionary<IPEndPoint, WardenNfsConnection>();
        private readonly Func<RequestHistoryRecorder?> _History;
        private readonly Func<NfsCallerContext, string?> _AddressOf;
        private readonly Timer _Sweep;
        private int _Disposed = 0;

        internal WardenNfsConnections(Func<RequestHistoryRecorder?> history, Func<NfsCallerContext, string?> addressOf)
        {
            _History = history ?? throw new ArgumentNullException(nameof(history));
            _AddressOf = addressOf ?? throw new ArgumentNullException(nameof(addressOf));
            _Sweep = new Timer(_ => End(IdleAfter), null, _SweepInterval, _SweepInterval);
        }

        /// <summary>
        /// Count a call on its connection.
        /// </summary>
        /// <param name="caller">The call's context, or null.</param>
        /// <param name="principal">Who called, or null when the caller was not accepted.</param>
        /// <param name="denied">Whether the call was refused.</param>
        internal void Note(NfsCallerContext? caller, WardenNfsPrincipal? principal, bool denied)
        {
            IPEndPoint? remote = caller?.RemoteEndPoint;
            if (remote == null) return;
            if (!_Connections.TryGetValue(remote, out WardenNfsConnection? connection))
            {
                if (_Connections.Count >= _MaxTracked || Volatile.Read(ref _Disposed) != 0) return;
                WardenNfsConnection created = new WardenNfsConnection(_AddressOf(caller!));
                connection = _Connections.GetOrAdd(remote, created);
                if (ReferenceEquals(connection, created)) WardenTelemetry.ConnectionOpened(ProtocolEnum.Nfs);
            }

            connection.Note(principal, denied);
        }

        /// <summary>
        /// End connections that have been silent for a time.
        /// </summary>
        /// <param name="idle">The time; zero ends all.</param>
        internal void End(TimeSpan idle)
        {
            long before = Environment.TickCount64 - (long)idle.TotalMilliseconds;
            foreach (KeyValuePair<IPEndPoint, WardenNfsConnection> pair in _Connections)
            {
                if (pair.Value.LastMs > before || !_Connections.TryRemove(pair)) continue;
                WardenTelemetry.ConnectionClosed(ProtocolEnum.Nfs);
                _History()?.Enqueue(EntryOf(pair.Value));
            }
        }

        /// <summary>
        /// Stop, and write the entries of the connections that are left.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
            _Sweep.Dispose();
            End(TimeSpan.Zero);
        }

        private static RequestHistoryEntry EntryOf(WardenNfsConnection connection)
        {
            DateTime last = DateTime.UtcNow.AddMilliseconds(connection.LastMs - Environment.TickCount64);
            if (last < connection.FirstUtc) last = connection.FirstUtc;
            RequestHistoryEntry entry = new RequestHistoryEntry
            {
                Protocol = ProtocolEnum.Nfs,
                Method = RequestHistoryEntry.SessionMethod,
                Path = _Path,
                Url = _Path,
                StatusCode = connection.Principal != null ? _Ok : _Unauthorized,
                SourceIp = connection.ClientAddress,
                CreatedUtc = connection.FirstUtc,
                CompletedUtc = last,
                DurationMs = (last - connection.FirstUtc).TotalMilliseconds,
                SessionCommands = connection.Calls,
                SessionDenials = connection.Denials
            };
            if (connection.Principal != null)
            {
                RequestContext context = new RequestContext { TenantId = connection.Principal.TenantId, Authentication = connection.Principal.Authentication };
                entry.TenantId = context.TenantId;
                entry.UserId = context.UserId;
                entry.PrincipalName = RequestHistoryState.PrincipalNameOf(context);
            }

            return entry;
        }
    }
}

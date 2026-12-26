namespace Test.Shared.FileProtocols
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Client;
    using OpenNFS.Client.Sessions;
    using OpenNFS.Protocol.V41.Generated;

    /// <summary>
    /// An NFSv4.1 client with one session that opens, locks, and writes files, one open owner and one lock owner.
    /// </summary>
    public sealed class NfsV41TestClient : IAsyncDisposable
    {
        private const uint _Both = 3;
        private const uint _LengthWrite = 1;
        private readonly OpenNfsV41ClientSession _Session;
        private readonly OpenNfsV41MountSession _Mount;
        private readonly string _Name;

        private NfsV41TestClient(OpenNfsV41ClientSession session, string name)
        {
            _Session = session;
            _Mount = session.CreateMountSession();
            _Name = name;
        }

        /// <summary>
        /// Connect as root.
        /// </summary>
        /// <param name="port">NFS port on the loopback address.</param>
        /// <param name="name">What the client calls itself.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The client.</returns>
        public static async Task<NfsV41TestClient> ConnectAsync(int port, string name, CancellationToken token)
        {
            OpenNfsV41ClientSessionOptions options = new OpenNfsV41ClientSessionOptions(new IPEndPoint(IPAddress.Loopback, port), new OpenNfsV41ClientOwner(Guid.NewGuid().ToByteArray().AsSpan(0, 8).ToArray(), Encoding.UTF8.GetBytes(name)))
            {
                AuthenticationFlavor = OpenNfsAuthenticationFlavor.AuthSys,
                AuthSysCredentials = new OpenNfsAuthSysCredentials(name, 0, 0),
                ReclaimCompleteOnEstablish = true
            };
            return new NfsV41TestClient(await OpenNfsV41ClientSession.EstablishAsync(options, token).ConfigureAwait(false), name);
        }

        /// <summary>
        /// Open a file for reading and writing.
        /// </summary>
        /// <param name="path">Path from the server's root.</param>
        /// <param name="deny">What others may not do: 0 to 3.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status, and the open's state.</returns>
        public async Task<(nfsstat4 Status, stateid4? State)> OpenAsync(string path, uint deny, CancellationToken token)
        {
            OpenNfsV41CompoundResult result = await _Mount.Files.OpenExistingAsync(path, _Session.ClientId, _Name + "-open", 0, _Both, deny, token).ConfigureAwait(false);
            OpenNfsV41CompoundResultReaders.TryGetOpenStateId(result, out stateid4? state);
            return (StatusOf(result), state);
        }

        /// <summary>
        /// Lock a range for writing.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="open">Open.</param>
        /// <param name="offset">Offset.</param>
        /// <param name="length">Length.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status, and the lock's state.</returns>
        public async Task<(nfsstat4 Status, stateid4? State)> LockAsync(string path, stateid4 open, ulong offset, ulong length, CancellationToken token)
        {
            List<nfs_argop4> ops = PathOps(path);
            ops.Add(new nfs_argop4
            {
                argop = nfs_opnum4.OP_LOCK,
                oplock = new LOCK4args
                {
                    locktype = nfs_lock_type4.WRITE_LT,
                    reclaim = false,
                    offset = new offset4 { Value = offset },
                    length = new length4 { Value = length },
                    locker = new locker4
                    {
                        new_lock_owner = true,
                        open_owner = new open_to_lock_owner4
                        {
                            open_seqid = new seqid4 { Value = 0 },
                            open_stateid = open,
                            lock_seqid = new seqid4 { Value = 0 },
                            lock_owner = new lock_owner4 { Value = new state_owner4 { clientid = new clientid4 { Value = _Session.ClientId }, owner = Encoding.UTF8.GetBytes(_Name + "-lock") } }
                        }
                    }
                }
            });
            OpenNfsV41CompoundResult result = await _Session.TrySendCompoundAsync(ops, false, "lock", token).ConfigureAwait(false);
            nfs_resop4? last = result.Outcome?.Response.resarray?.LastOrDefault();
            return (StatusOf(result), last?.oplock?.resok4?.lock_stateid);
        }

        /// <summary>
        /// Release a range.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="held">The lock's state.</param>
        /// <param name="offset">Offset.</param>
        /// <param name="length">Length.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public async Task<nfsstat4> UnlockAsync(string path, stateid4 held, ulong offset, ulong length, CancellationToken token)
        {
            List<nfs_argop4> ops = PathOps(path);
            ops.Add(new nfs_argop4
            {
                argop = nfs_opnum4.OP_LOCKU,
                oplocku = new LOCKU4args { locktype = nfs_lock_type4.WRITE_LT, seqid = new seqid4 { Value = 0 }, lock_stateid = held, offset = new offset4 { Value = offset }, length = new length4 { Value = length } }
            });
            return StatusOf(await _Session.TrySendCompoundAsync(ops, false, "locku", token).ConfigureAwait(false));
        }

        /// <summary>
        /// Write one byte.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="state">An open or a lock.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public async Task<nfsstat4> WriteAsync(string path, stateid4 state, CancellationToken token)
        {
            return StatusOf(await _Mount.Files.WriteAsync(path, state, 0, stable_how4.FILE_SYNC4, new byte[_LengthWrite], token).ConfigureAwait(false));
        }

        /// <summary>
        /// Close.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="state">Open.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public async Task<nfsstat4> CloseAsync(string path, stateid4 state, CancellationToken token)
        {
            return StatusOf(await _Mount.Files.CloseAsync(path, state, 0, token).ConfigureAwait(false));
        }

        /// <summary>
        /// Disconnect.
        /// </summary>
        /// <returns>Task.</returns>
        public ValueTask DisposeAsync()
        {
            return _Session.DisposeAsync();
        }

        private static List<nfs_argop4> PathOps(string path)
        {
            List<nfs_argop4> ops = new List<nfs_argop4>(OpenNfsV41PathOperations.BuildGetAttributesOps(path, OpenNfsV41PathOperations.BuildStatLikeAttributeMask()));
            ops.RemoveAt(ops.Count - 1);
            return ops;
        }

        private static nfsstat4 StatusOf(OpenNfsV41CompoundResult result)
        {
            if (result.Failure != null) throw new InvalidOperationException("The compound failed: " + result.Failure.Message, result.Failure);
            return result.Outcome!.Response.status!.Value;
        }
    }
}

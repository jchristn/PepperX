namespace Test.Shared.FileProtocols
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Protocol.V41.Generated;
    using OpenNFS.Rpc.Generated;
    using OpenNFS.Rpc.RpcMessages;
    using OpenNFS.Rpc.Transport;
    using OpenNFS.Rpc.Xdr;

    /// <summary>
    /// An NFSv4.1 or 4.2 client on one connection, which is also its back channel. It opens files, holds the delegations it is given,
    /// and returns them when they are recalled, or does not (<see cref="Answer"/>).
    /// </summary>
    public sealed class NfsDelegationClient : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// What it does with a recall.
        /// </summary>
        public NfsRecallAnswerEnum Answer { get; set; } = NfsRecallAnswerEnum.Return;

        /// <summary>
        /// Recalls received.
        /// </summary>
        public int Recalls
        {
            get
            {
                return Volatile.Read(ref _Recalls);
            }
        }

        /// <summary>
        /// Flags of the last SEQUENCE reply (sr_status_flags).
        /// </summary>
        public uint StatusFlags { get; private set; } = 0;

        #endregion

        #region Private-Members

        private const uint _CallbackProgram = 0x40000321U;
        private const uint _AuthSys = 1;
        private const uint _BackChannel = 2;
        private const uint _Slots = 2;
        private const uint _CallSlot = 0;
        private const uint _ReturnSlot = 1;
        private const int _MaxMessage = 1024 * 1024;
        private const int _BackMessage = 4096;
        private const uint _AllAccess = 0x3F;
        private const uint _FileMode = 0x1A4;
        private const uint _ListBytes = 256 * 1024;
        private const int _StateIdBytes = 12;
        private const int _VerifierBytes = 8;
        private static readonly TimeSpan _ProbeWait = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan _CallTimeout = TimeSpan.FromSeconds(100);
        private readonly TcpClient _Tcp;
        private readonly RpcTcpTransport _Transport;
        private readonly SemaphoreSlim _SendGate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim[] _SlotGates = new SemaphoreSlim[] { new SemaphoreSlim(1, 1), new SemaphoreSlim(1, 1) };
        private readonly uint[] _Sequences = new uint[_Slots];
        private readonly ConcurrentDictionary<uint, TaskCompletionSource<RpcMessageEnvelope>> _Pending = new ConcurrentDictionary<uint, TaskCompletionSource<RpcMessageEnvelope>>();
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly TaskCompletionSource _Probed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task _Reader;
        private readonly string _Name;
        private readonly uint _Minor;
        private readonly uint _Uid;
        private byte[] _SessionId = Array.Empty<byte>();
        private int _NextXid = 1;
        private int _Recalls = 0;

        #endregion

        #region Constructors-and-Factories

        private NfsDelegationClient(TcpClient tcp, string name, uint minor, uint uid, NfsRecallAnswerEnum answer)
        {
            _Tcp = tcp;
            _Name = name;
            _Minor = minor;
            _Uid = uid;
            Answer = answer;
            _Transport = new RpcTcpTransport(tcp.GetStream());
            _Reader = Task.Run(ReadLoopAsync);
        }

        /// <summary>
        /// Connect, make a session, and wait for the server's probe of the back channel.
        /// </summary>
        /// <param name="port">NFS port on the loopback address.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="name">What the client calls itself; null for a new name.</param>
        /// <param name="minor">Minor version, 1 or 2.</param>
        /// <param name="backChannel">Offer the connection as back channel.</param>
        /// <param name="answer">What it does with calls on the back channel.</param>
        /// <param name="uid">User ID.</param>
        /// <param name="reclaimed">Say that nothing is left to reclaim.</param>
        /// <returns>Client.</returns>
        public static async Task<NfsDelegationClient> ConnectAsync(int port, CancellationToken token, string? name = null, uint minor = 1, bool backChannel = true, NfsRecallAnswerEnum answer = NfsRecallAnswerEnum.Return, uint uid = 0, bool reclaimed = true)
        {
            TcpClient tcp = new TcpClient();
            try
            {
                await tcp.ConnectAsync(IPAddress.Loopback, port, token).ConfigureAwait(false);
            }
            catch
            {
                tcp.Dispose();
                throw;
            }
            NfsDelegationClient client = new NfsDelegationClient(tcp, name ?? "deleg-" + Guid.NewGuid().ToString("N"), minor, uid, answer);
            try
            {
                await client.EstablishAsync(backChannel, reclaimed, token).ConfigureAwait(false);
                return client;
            }
            catch
            {
                await client.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Open a file.
        /// </summary>
        /// <param name="path">Path from the server's root.</param>
        /// <param name="access">1 to read, 2 to write, 3 for both.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="deny">What others may not do.</param>
        /// <returns>The open; its delegation is set when the server granted one.</returns>
        public async Task<NfsDelegatedOpen> OpenAsync(string path, uint access, CancellationToken token, uint deny = 0)
        {
            string[] parts = path.Trim('/').Split('/');
            List<nfs_argop4> ops = new List<nfs_argop4> { new nfs_argop4 { argop = nfs_opnum4.OP_PUTROOTFH } };
            for (int i = 0; i < parts.Length - 1; i++) ops.Add(new nfs_argop4 { argop = nfs_opnum4.OP_LOOKUP, oplookup = new LOOKUP4args { objname = Component(parts[i]) } });
            ops.Add(OpenOp(access, deny, new open_claim4 { claim = open_claim_type4.CLAIM_NULL, file = Component(parts[^1]) }));
            ops.Add(new nfs_argop4 { argop = nfs_opnum4.OP_GETFH });
            return OpenOf(await CallAsync(_CallSlot, ops, token).ConfigureAwait(false), null);
        }

        /// <summary>
        /// Claim an open, and the delegation that came with it, after the server restarted.
        /// </summary>
        /// <param name="file">File handle.</param>
        /// <param name="access">As in <see cref="OpenAsync"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="kind">The kind of delegation claimed.</param>
        /// <returns>The open.</returns>
        public async Task<NfsDelegatedOpen> ReclaimAsync(byte[] file, uint access, CancellationToken token, open_delegation_type4 kind = open_delegation_type4.OPEN_DELEGATE_READ)
        {
            List<nfs_argop4> ops = new List<nfs_argop4> { PutFh(file), OpenOp(access, 0, new open_claim4 { claim = open_claim_type4.CLAIM_PREVIOUS, delegate_type = kind }) };
            return OpenOf(await CallAsync(_CallSlot, ops, token).ConfigureAwait(false), file);
        }

        /// <summary>
        /// Say that nothing is left to reclaim.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public async Task<nfsstat4> ReclaimCompleteAsync(CancellationToken token)
        {
            return StatusOf(await CallAsync(_CallSlot, new List<nfs_argop4> { new nfs_argop4 { argop = nfs_opnum4.OP_RECLAIM_COMPLETE, opreclaim_complete = new RECLAIM_COMPLETE4args { rca_one_fs = false } } }, token).ConfigureAwait(false));
        }

        /// <summary>
        /// Read the start of a file.
        /// </summary>
        /// <param name="open">Open.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="state">State to read under; null for the open's.</param>
        /// <returns>Status and text.</returns>
        public async Task<(nfsstat4 Status, string Text)> ReadAsync(NfsDelegatedOpen open, CancellationToken token, stateid4? state = null)
        {
            COMPOUND4res result = await CallAsync(_CallSlot, new List<nfs_argop4>
            {
                PutFh(open.File),
                new nfs_argop4 { argop = nfs_opnum4.OP_READ, opread = new READ4args { stateid = state ?? open.State, offset = new offset4 { Value = 0 }, count = new count4 { Value = _BackMessage } } }
            }, token).ConfigureAwait(false);
            byte[]? data = result.resarray?.Length == 3 ? result.resarray[2].opread?.resok4?.data : null;
            return (StatusOf(result), data == null ? String.Empty : Encoding.UTF8.GetString(data));
        }

        /// <summary>
        /// Write at the start of a file.
        /// </summary>
        /// <param name="open">Open.</param>
        /// <param name="text">Text.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="stable">Have it on disk before the answer.</param>
        /// <returns>Status.</returns>
        public async Task<nfsstat4> WriteAsync(NfsDelegatedOpen open, string text, CancellationToken token, bool stable = true)
        {
            return StatusOf(await CallAsync(_CallSlot, new List<nfs_argop4>
            {
                PutFh(open.File),
                new nfs_argop4 { argop = nfs_opnum4.OP_WRITE, opwrite = new WRITE4args { stateid = open.State, offset = new offset4 { Value = 0 }, stable = stable ? stable_how4.FILE_SYNC4 : stable_how4.UNSTABLE4, data = Encoding.UTF8.GetBytes(text) } }
            }, token).ConfigureAwait(false));
        }

        /// <summary>
        /// Close an open. A delegation stays.
        /// </summary>
        /// <param name="open">Open.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public async Task<nfsstat4> CloseAsync(NfsDelegatedOpen open, CancellationToken token)
        {
            return StatusOf(await CallAsync(_CallSlot, new List<nfs_argop4> { PutFh(open.File), new nfs_argop4 { argop = nfs_opnum4.OP_CLOSE, opclose = new CLOSE4args { seqid = new seqid4 { Value = 0 }, open_stateid = open.State } } }, token).ConfigureAwait(false));
        }

        /// <summary>
        /// Return a delegation unasked.
        /// </summary>
        /// <param name="open">Open.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public async Task<nfsstat4> ReturnAsync(NfsDelegatedOpen open, CancellationToken token)
        {
            return StatusOf(await CallAsync(_CallSlot, ReturnOps(open.File, open.Delegation!), token).ConfigureAwait(false));
        }

        /// <summary>
        /// Send a SEQUENCE alone, which renews the client.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public async Task<nfsstat4> RenewAsync(CancellationToken token)
        {
            return StatusOf(await CallAsync(_CallSlot, new List<nfs_argop4>(), token).ConfigureAwait(false));
        }

        /// <summary>
        /// Whether the server still knows a delegation (TEST_STATEID).
        /// </summary>
        /// <param name="open">Open.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>NFS4_OK, or why not.</returns>
        public async Task<nfsstat4> TestDelegationAsync(NfsDelegatedOpen open, CancellationToken token)
        {
            COMPOUND4res result = await CallAsync(_CallSlot, new List<nfs_argop4> { new nfs_argop4 { argop = nfs_opnum4.OP_TEST_STATEID, optest_stateid = new TEST_STATEID4args { ts_stateids = new stateid4[] { open.Delegation! } } } }, token).ConfigureAwait(false);
            if (StatusOf(result) != nfsstat4.NFS4_OK) return StatusOf(result);
            return result.resarray![1].optest_stateid!.tsr_resok4!.tsr_status_codes![0];
        }

        /// <summary>
        /// Look a name up as Linux does: LOOKUP, GETFH, GETATTR.
        /// </summary>
        /// <param name="folder">Folder's handle; null for the server's root.</param>
        /// <param name="name">Name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status and handle.</returns>
        public async Task<(nfsstat4 Status, byte[] File)> LookupAsync(byte[]? folder, string name, CancellationToken token)
        {
            return HandleOf(await CallAsync(_CallSlot, new List<nfs_argop4>
            {
                folder == null ? new nfs_argop4 { argop = nfs_opnum4.OP_PUTROOTFH } : PutFh(folder),
                new nfs_argop4 { argop = nfs_opnum4.OP_LOOKUP, oplookup = new LOOKUP4args { objname = Component(name) } },
                new nfs_argop4 { argop = nfs_opnum4.OP_GETFH },
                GetAttributes()
            }, token).ConfigureAwait(false));
        }

        /// <summary>
        /// Ask for the rights on an object and its attributes: ACCESS, GETATTR.
        /// </summary>
        /// <param name="file">Handle.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public async Task<nfsstat4> GetAttributesAsync(byte[] file, CancellationToken token)
        {
            return StatusOf(await CallAsync(_CallSlot, new List<nfs_argop4> { PutFh(file), new nfs_argop4 { argop = nfs_opnum4.OP_ACCESS, opaccess = new ACCESS4args { access = _AllAccess } }, GetAttributes() }, token).ConfigureAwait(false));
        }

        /// <summary>
        /// Create a file as Linux does: OPEN, GETFH, GETATTR.
        /// </summary>
        /// <param name="folder">Folder's handle.</param>
        /// <param name="name">Name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The open.</returns>
        public async Task<NfsDelegatedOpen> CreateAsync(byte[] folder, string name, CancellationToken token)
        {
            nfs_argop4 open = OpenOp(2, 0, new open_claim4 { claim = open_claim_type4.CLAIM_NULL, file = Component(name) });
            open.opopen!.openhow = new openflag4 { opentype = opentype4.OPEN4_CREATE, how = new createhow4 { mode = createmode4.UNCHECKED4, createattrs = ModeOf(_FileMode) } };
            return OpenOf(await CallAsync(_CallSlot, new List<nfs_argop4> { PutFh(folder), open, new nfs_argop4 { argop = nfs_opnum4.OP_GETFH }, GetAttributes() }, token).ConfigureAwait(false), null);
        }

        /// <summary>
        /// Change an object's mode: SETATTR, GETATTR.
        /// </summary>
        /// <param name="file">Handle.</param>
        /// <param name="mode">Mode.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public async Task<nfsstat4> SetModeAsync(byte[] file, uint mode, CancellationToken token)
        {
            return StatusOf(await CallAsync(_CallSlot, new List<nfs_argop4>
            {
                PutFh(file),
                new nfs_argop4 { argop = nfs_opnum4.OP_SETATTR, opsetattr = new SETATTR4args { stateid = new stateid4 { seqid = 0, other = new byte[_StateIdBytes] }, obj_attributes = ModeOf(mode) } },
                GetAttributes()
            }, token).ConfigureAwait(false));
        }

        /// <summary>
        /// Read an object's attributes, change its mode, and read them again, in one request.
        /// </summary>
        /// <param name="file">Handle.</param>
        /// <param name="mode">Mode.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status, and the attributes before and after as sent.</returns>
        public async Task<(nfsstat4 Status, string Before, string After)> SetModeBetweenReadsAsync(byte[] file, uint mode, CancellationToken token)
        {
            COMPOUND4res result = await CallAsync(_CallSlot, new List<nfs_argop4>
            {
                PutFh(file),
                GetAttributes(),
                new nfs_argop4 { argop = nfs_opnum4.OP_SETATTR, opsetattr = new SETATTR4args { stateid = new stateid4 { seqid = 0, other = new byte[_StateIdBytes] }, obj_attributes = ModeOf(mode) } },
                GetAttributes()
            }, token).ConfigureAwait(false);
            List<string> read = new List<string>();
            foreach (nfs_resop4 answer in result.resarray ?? Array.Empty<nfs_resop4>())
                if (answer.resop == nfs_opnum4.OP_GETATTR) read.Add(Convert.ToHexString(answer.opgetattr?.resok4?.obj_attributes?.attr_vals?.Value ?? Array.Empty<byte>()));
            return (StatusOf(result), read.Count > 0 ? read[0] : String.Empty, read.Count > 1 ? read[1] : String.Empty);
        }

        /// <summary>
        /// Rename a name in a folder.
        /// </summary>
        /// <param name="folder">Folder's handle.</param>
        /// <param name="from">Name.</param>
        /// <param name="to">New name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public async Task<nfsstat4> RenameAsync(byte[] folder, string from, string to, CancellationToken token)
        {
            return StatusOf(await CallAsync(_CallSlot, new List<nfs_argop4>
            {
                PutFh(folder),
                new nfs_argop4 { argop = nfs_opnum4.OP_SAVEFH },
                PutFh(folder),
                new nfs_argop4 { argop = nfs_opnum4.OP_RENAME, oprename = new RENAME4args { oldname = Component(from), newname = Component(to) } }
            }, token).ConfigureAwait(false));
        }

        /// <summary>
        /// List a folder with the attributes of its entries, in one READDIR.
        /// </summary>
        /// <param name="folder">Folder's handle.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status and names.</returns>
        public async Task<(nfsstat4 Status, int Names)> ListAsync(byte[] folder, CancellationToken token)
        {
            COMPOUND4res result = await CallAsync(_CallSlot, new List<nfs_argop4>
            {
                PutFh(folder),
                new nfs_argop4
                {
                    argop = nfs_opnum4.OP_READDIR,
                    opreaddir = new READDIR4args
                    {
                        cookie = new nfs_cookie4 { Value = 0 },
                        cookieverf = new verifier4 { Value = new byte[_VerifierBytes] },
                        dircount = new count4 { Value = _ListBytes },
                        maxcount = new count4 { Value = _ListBytes },
                        attr_request = LinuxAttributes()
                    }
                }
            }, token).ConfigureAwait(false);
            int names = 0;
            if (StatusOf(result) == nfsstat4.NFS4_OK) for (entry4? entry = result.resarray![^1].opreaddir!.resok4!.reply!.entries; entry != null; entry = entry.nextentry) names++;
            return (StatusOf(result), names);
        }

        /// <summary>
        /// Disconnect without ending the session, as a client that vanished.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            _Stop.Cancel();
            _Tcp.Dispose();
            await _Reader.ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private async Task EstablishAsync(bool backChannel, bool reclaimed, CancellationToken token)
        {
            COMPOUND4res exchanged = await SendAsync(new List<nfs_argop4>
            {
                new nfs_argop4
                {
                    argop = nfs_opnum4.OP_EXCHANGE_ID,
                    opexchange_id = new EXCHANGE_ID4args
                    {
                        eia_clientowner = new client_owner4 { co_verifier = new verifier4 { Value = Guid.NewGuid().ToByteArray().AsSpan(0, 8).ToArray() }, co_ownerid = Encoding.UTF8.GetBytes(_Name) },
                        eia_flags = 0,
                        eia_state_protect = new state_protect4_a { spa_how = state_protect_how4.SP4_NONE },
                        eia_client_impl_id = Array.Empty<nfs_impl_id4>()
                    }
                }
            }, token).ConfigureAwait(false);
            Require(exchanged, "EXCHANGE_ID");
            EXCHANGE_ID4resok id = exchanged.resarray![0].opexchange_id!.eir_resok4!;
            COMPOUND4res created = await SendAsync(new List<nfs_argop4>
            {
                new nfs_argop4
                {
                    argop = nfs_opnum4.OP_CREATE_SESSION,
                    opcreate_session = new CREATE_SESSION4args
                    {
                        csa_clientid = id.eir_clientid,
                        csa_sequence = new sequenceid4 { Value = id.eir_sequenceid!.Value },
                        csa_flags = backChannel ? _BackChannel : 0U,
                        csa_fore_chan_attrs = Channel(_Slots, _MaxMessage),
                        csa_back_chan_attrs = Channel(1, _BackMessage),
                        csa_cb_program = _CallbackProgram,
                        csa_sec_parms = new callback_sec_parms4[] { new callback_sec_parms4 { cb_secflavor = _AuthSys, cbsp_sys_cred = Credential() } }
                    }
                }
            }, token).ConfigureAwait(false);
            Require(created, "CREATE_SESSION");
            _SessionId = created.resarray![0].opcreate_session!.csr_resok4!.csr_sessionid!.Value!;
            if (reclaimed && await ReclaimCompleteAsync(token).ConfigureAwait(false) != nfsstat4.NFS4_OK) throw new InvalidOperationException("RECLAIM_COMPLETE failed.");
            if (!backChannel || Answer == NfsRecallAnswerEnum.Silent) return;
            // A server that grants no delegations does not probe.
            await Task.WhenAny(_Probed.Task, Task.Delay(_ProbeWait, token)).ConfigureAwait(false);
            // One more round trip, so that the server has read the answer.
            await RenewAsync(token).ConfigureAwait(false);
        }

        private nfs_argop4 OpenOp(uint access, uint deny, open_claim4 claim)
        {
            return new nfs_argop4
            {
                argop = nfs_opnum4.OP_OPEN,
                opopen = new OPEN4args
                {
                    seqid = new seqid4 { Value = 0 },
                    share_access = access,
                    share_deny = deny,
                    owner = new open_owner4 { Value = new state_owner4 { clientid = new clientid4 { Value = 0 }, owner = Encoding.UTF8.GetBytes(_Name + "-open") } },
                    openhow = new openflag4 { opentype = opentype4.OPEN4_NOCREATE },
                    claim = claim
                }
            };
        }

        private static NfsDelegatedOpen OpenOf(COMPOUND4res result, byte[]? file)
        {
            nfsstat4 status = StatusOf(result);
            NfsDelegatedOpen open = new NfsDelegatedOpen { Status = status };
            if (status != nfsstat4.NFS4_OK) return open;
            nfs_resop4[] results = result.resarray!;
            foreach (nfs_resop4 op in results)
            {
                if (op.opopen?.resok4 is OPEN4resok opened)
                {
                    open.State = opened.stateid!;
                    open.Delegation = opened.@delegation?.read?.stateid ?? opened.@delegation?.write?.stateid;
                    open.IsWrite = opened.@delegation?.write != null;
                    open.RecallAtOnce = opened.@delegation?.read?.recall ?? opened.@delegation?.write?.recall ?? false;
                }
                if (op.opgetfh?.resok4 != null) file = op.opgetfh.resok4.@object!.Value;
            }
            open.File = file ?? Array.Empty<byte>();
            return open;
        }

        private static (nfsstat4 Status, byte[] File) HandleOf(COMPOUND4res result)
        {
            byte[] file = Array.Empty<byte>();
            foreach (nfs_resop4 op in result.resarray ?? Array.Empty<nfs_resop4>()) if (op.opgetfh?.resok4 != null) file = op.opgetfh.resok4.@object!.Value!;
            return (StatusOf(result), file);
        }

        private static nfs_argop4 GetAttributes()
        {
            return new nfs_argop4 { argop = nfs_opnum4.OP_GETATTR, opgetattr = new GETATTR4args { attr_request = LinuxAttributes() } };
        }

        // What Linux asks for: type, change, size, fsid, file ID, mode, links, owner, group, device, space, and the times.
        private static bitmap4 LinuxAttributes()
        {
            return new bitmap4 { Value = new uint[] { 0x0010011AU, 0x00B0A23AU } };
        }

        private static fattr4 ModeOf(uint mode)
        {
            return new fattr4 { attrmask = new bitmap4 { Value = new uint[] { 0, 2 } }, attr_vals = new attrlist4 { Value = new byte[] { 0, 0, (byte)(mode >> 8), (byte)mode } } };
        }

        private static List<nfs_argop4> ReturnOps(byte[] file, stateid4 state)
        {
            return new List<nfs_argop4> { PutFh(file), new nfs_argop4 { argop = nfs_opnum4.OP_DELEGRETURN, opdelegreturn = new DELEGRETURN4args { deleg_stateid = state } } };
        }

        private static nfs_argop4 PutFh(byte[] file)
        {
            return new nfs_argop4 { argop = nfs_opnum4.OP_PUTFH, opputfh = new PUTFH4args { @object = new nfs_fh4 { Value = file } } };
        }

        private static component4 Component(string name)
        {
            return new component4 { Value = new utf8str_cs { Value = new utf8string { Value = Encoding.UTF8.GetBytes(name) } } };
        }

        private static channel_attrs4 Channel(uint slots, uint size)
        {
            return new channel_attrs4
            {
                ca_headerpadsize = new count4 { Value = 0 },
                ca_maxrequestsize = new count4 { Value = size },
                ca_maxresponsesize = new count4 { Value = size },
                ca_maxresponsesize_cached = new count4 { Value = _BackMessage },
                ca_maxoperations = new count4 { Value = 16 },
                ca_maxrequests = new count4 { Value = slots },
                ca_rdma_ird = Array.Empty<uint>()
            };
        }

        private authsys_parms Credential()
        {
            return new authsys_parms { stamp = 1, machinename = "pepperx-test", uid = _Uid, gid = _Uid, gids = Array.Empty<uint>() };
        }

        private static nfsstat4 StatusOf(COMPOUND4res result)
        {
            return result.status!.Value;
        }

        private static void Require(COMPOUND4res result, string what)
        {
            if (StatusOf(result) != nfsstat4.NFS4_OK) throw new InvalidOperationException(what + " answered " + StatusOf(result));
        }

        private async Task<COMPOUND4res> CallAsync(uint slot, List<nfs_argop4> operations, CancellationToken token)
        {
            await _SlotGates[slot].WaitAsync(token).ConfigureAwait(false);
            try
            {
                List<nfs_argop4> all = new List<nfs_argop4>
                {
                    new nfs_argop4
                    {
                        argop = nfs_opnum4.OP_SEQUENCE,
                        opsequence = new SEQUENCE4args
                        {
                            sa_sessionid = new sessionid4 { Value = _SessionId },
                            sa_sequenceid = new sequenceid4 { Value = ++_Sequences[slot] },
                            sa_slotid = new slotid4 { Value = slot },
                            sa_highest_slotid = new slotid4 { Value = _Slots - 1 },
                            sa_cachethis = false
                        }
                    }
                };
                all.AddRange(operations);
                COMPOUND4res result = await SendAsync(all, token).ConfigureAwait(false);
                if (result.resarray?.Length > 0 && result.resarray[0].opsequence?.sr_resok4 is SEQUENCE4resok sequence) StatusFlags = sequence.sr_status_flags;
                return result;
            }
            finally
            {
                _SlotGates[slot].Release();
            }
        }

        private async Task<COMPOUND4res> SendAsync(List<nfs_argop4> operations, CancellationToken token)
        {
            XdrWriter writer = new XdrWriter();
            new COMPOUND4args { tag = new utf8str_cs { Value = new utf8string { Value = Array.Empty<byte>() } }, minorversion = _Minor, argarray = operations.ToArray() }.WriteTo(writer);
            uint xid = (uint)Interlocked.Increment(ref _NextXid);
            TaskCompletionSource<RpcMessageEnvelope> answered = new TaskCompletionSource<RpcMessageEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
            _Pending[xid] = answered;
            await SendRecordAsync(RpcMessageFactory.CreateCall(
                xid: xid,
                program: (uint)NFS4_PROGRAM_Program.Program,
                version: (uint)NFS4_PROGRAM_Program.Version_NFS_V4,
                procedure: (uint)NFS4_PROGRAM_Program.Procedure_NFS_V4_NFSPROC4_COMPOUND,
                credential: RpcAuthenticationCodec.CreateSystem(Credential()),
                verifier: RpcAuthenticationCodec.CreateNone(),
                procedurePayload: writer.ToArray()), token).ConfigureAwait(false);
            RpcMessageEnvelope reply = await answered.Task.WaitAsync(_CallTimeout, token).ConfigureAwait(false);
            if (reply.Header.body?.rbody?.areply?.reply_data?.stat != accept_stat.SUCCESS) throw new InvalidOperationException("The server did not accept the call.");
            return COMPOUND4res.ReadFrom(new XdrReader(reply.ProcedurePayload));
        }

        private async Task SendRecordAsync(RpcMessageEnvelope message, CancellationToken token)
        {
            await _SendGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await _Transport.SendAsync(message, token).ConfigureAwait(false);
            }
            finally
            {
                _SendGate.Release();
            }
        }

        private async Task ReadLoopAsync()
        {
            try
            {
                while (!_Stop.IsCancellationRequested)
                {
                    RpcMessageEnvelope message = await _Transport.ReceiveAsync(_Stop.Token).ConfigureAwait(false);
                    call_body? call = message.Header.body?.cbody;
                    if (call == null)
                    {
                        if (_Pending.TryRemove(message.Header.xid, out TaskCompletionSource<RpcMessageEnvelope>? waiting)) waiting.TrySetResult(message);
                        continue;
                    }
                    if (Answer == NfsRecallAnswerEnum.Silent) continue;
                    byte[]? payload = call.proc == 0U ? null : AnswerCallback(message.ProcedurePayload);
                    await SendRecordAsync(payload == null
                        ? RpcMessageFactory.CreateAcceptedReply(message.Header.xid, accept_stat.SUCCESS)
                        : RpcMessageFactory.CreateAcceptedReply(message.Header.xid, accept_stat.SUCCESS, procedurePayload: payload), _Stop.Token).ConfigureAwait(false);
                    if (call.proc == 0U) _Probed.TrySetResult();
                }
            }
            catch (Exception e) when (e is IOException || e is OperationCanceledException || e is ObjectDisposedException || e is SocketException || e is InvalidDataException || e is XdrDataException)
            {
                foreach (TaskCompletionSource<RpcMessageEnvelope> waiting in _Pending.Values) waiting.TrySetException(new IOException("The connection closed."));
            }
        }

        private byte[] AnswerCallback(ReadOnlyMemory<byte> payload)
        {
            CB_COMPOUND4args call = CB_COMPOUND4args.ReadFrom(new XdrReader(payload));
            List<nfs_cb_resop4> results = new List<nfs_cb_resop4>();
            nfsstat4 status = nfsstat4.NFS4_OK;
            foreach (nfs_cb_argop4 op in call.argarray ?? Array.Empty<nfs_cb_argop4>())
            {
                if (op.opcbsequence is CB_SEQUENCE4args sequence)
                {
                    results.Add(new nfs_cb_resop4
                    {
                        resop = op.argop,
                        opcbsequence = new CB_SEQUENCE4res
                        {
                            csr_status = nfsstat4.NFS4_OK,
                            csr_resok4 = new CB_SEQUENCE4resok
                            {
                                csr_sessionid = sequence.csa_sessionid,
                                csr_sequenceid = sequence.csa_sequenceid,
                                csr_slotid = sequence.csa_slotid,
                                csr_highest_slotid = new slotid4 { Value = 0 },
                                csr_target_highest_slotid = new slotid4 { Value = 0 }
                            }
                        }
                    });
                }
                else if (op.opcbrecall is CB_RECALL4args recall)
                {
                    Interlocked.Increment(ref _Recalls);
                    results.Add(new nfs_cb_resop4 { resop = op.argop, opcbrecall = new CB_RECALL4res { status = nfsstat4.NFS4_OK } });
                    if (Answer == NfsRecallAnswerEnum.Return) _ = ReturnQuietlyAsync(recall.fh!.Value!, recall.stateid!);
                }
                else
                {
                    status = nfsstat4.NFS4ERR_OP_ILLEGAL;
                    results.Add(new nfs_cb_resop4 { resop = (uint)nfs_cb_opnum4.OP_CB_ILLEGAL, opcbillegal = new CB_ILLEGAL4res { status = status } });
                    break;
                }
            }
            XdrWriter writer = new XdrWriter();
            new CB_COMPOUND4res { status = status, tag = call.tag ?? new utf8str_cs { Value = new utf8string { Value = Array.Empty<byte>() } }, resarray = results.ToArray() }.WriteTo(writer);
            return writer.ToArray();
        }

        private async Task ReturnQuietlyAsync(byte[] file, stateid4 state)
        {
            try
            {
                await CallAsync(_ReturnSlot, ReturnOps(file, state), _Stop.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException || e is OperationCanceledException || e is ObjectDisposedException || e is InvalidOperationException || e is TimeoutException)
            {
                // Disconnected meanwhile.
            }
        }

        #endregion
    }
}

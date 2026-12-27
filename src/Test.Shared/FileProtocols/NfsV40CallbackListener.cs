namespace Test.Shared.FileProtocols
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Protocol.V40.Generated;
    using OpenNFS.Rpc.Generated;
    using OpenNFS.Rpc.RpcMessages;
    using OpenNFS.Rpc.Transport;
    using OpenNFS.Rpc.Xdr;

    /// <summary>
    /// The callback service of an NFSv4.0 client, on a loopback port. It acknowledges recalls and hands them on.
    /// </summary>
    public sealed class NfsV40CallbackListener : IAsyncDisposable
    {
        /// <summary>
        /// Program number to name in SETCLIENTID.
        /// </summary>
        public const uint Program = 0x40000322U;

        /// <summary>
        /// Address to name in SETCLIENTID, as a universal address.
        /// </summary>
        public string UniversalAddress { get; }

        /// <summary>
        /// Called with the file handle and state of each recall, off the connection.
        /// </summary>
        public Func<byte[], stateid4, Task>? OnRecall { get; set; } = null;

        private readonly TcpListener _Listener;
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();

        /// <summary>
        /// Listen.
        /// </summary>
        public NfsV40CallbackListener()
        {
            _Listener = new TcpListener(IPAddress.Loopback, 0);
            _Listener.Start();
            int port = ((IPEndPoint)_Listener.LocalEndpoint).Port;
            UniversalAddress = "127.0.0.1." + (port >> 8) + "." + (port & 0xFF);
            _ = Task.Run(AcceptAsync);
        }

        /// <summary>
        /// Stop listening.
        /// </summary>
        /// <returns>Task.</returns>
        public ValueTask DisposeAsync()
        {
            _Stop.Cancel();
            _Listener.Stop();
            return ValueTask.CompletedTask;
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true) _ = ServeAsync(await _Listener.AcceptTcpClientAsync(_Stop.Token).ConfigureAwait(false));
            }
            catch (Exception e) when (e is OperationCanceledException || e is SocketException || e is ObjectDisposedException)
            {
                // Stopped.
            }
        }

        private async Task ServeAsync(TcpClient tcp)
        {
            using (tcp)
            {
                try
                {
                    RpcTcpTransport transport = new RpcTcpTransport(tcp.GetStream());
                    while (true)
                    {
                        RpcMessageEnvelope call = await transport.ReceiveAsync(_Stop.Token).ConfigureAwait(false);
                        RpcMessageEnvelope reply = call.Header.body!.cbody!.proc == 0U
                            ? RpcMessageFactory.CreateAcceptedReply(call.Header.xid, accept_stat.SUCCESS)
                            : RpcMessageFactory.CreateAcceptedReply(call.Header.xid, accept_stat.SUCCESS, procedurePayload: Answer(call.ProcedurePayload));
                        await transport.SendAsync(reply, _Stop.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (e is IOException || e is OperationCanceledException || e is ObjectDisposedException || e is SocketException || e is InvalidDataException || e is XdrDataException)
                {
                    // Disconnected.
                }
            }
        }

        private byte[] Answer(ReadOnlyMemory<byte> payload)
        {
            CB_COMPOUND4args call = CB_COMPOUND4args.ReadFrom(new XdrReader(payload));
            List<nfs_cb_resop4> results = new List<nfs_cb_resop4>();
            foreach (nfs_cb_argop4 op in call.argarray ?? Array.Empty<nfs_cb_argop4>())
            {
                if (op.opcbrecall is not CB_RECALL4args recall) continue;
                results.Add(new nfs_cb_resop4 { resop = op.argop, opcbrecall = new CB_RECALL4res { status = nfsstat4.NFS4_OK } });
                if (OnRecall != null) _ = Task.Run(() => OnRecall(recall.fh!.Value!, recall.stateid!));
            }
            XdrWriter writer = new XdrWriter();
            new CB_COMPOUND4res { status = nfsstat4.NFS4_OK, tag = call.tag, resarray = results.ToArray() }.WriteTo(writer);
            return writer.ToArray();
        }
    }
}

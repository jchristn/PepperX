namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Clients;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Format;
    using PepperX.StorageNode.Core.Models;
    using PepperX.StorageNode.Core.Services;
    using PepperX.StorageNode.Core.Settings;
    using PepperX.StorageNode.Server;
    using SyslogLogging;

    /// <summary>
    /// One storage node for a test: in this process, in memory, or behind HTTP on a free port. Can be stopped and started again on the same
    /// volumes.
    /// </summary>
    public sealed class StorageNodeHarness : IDisposable
    {
        public const string ClusterKey = "0123456789abcdef0123456789abcdef";

        public StorageNodeSettings Settings { get; }

        public StorageNodeService Service { get; private set; } = null!;

        public IStorageNodeClient Client { get; private set; } = null!;

        public string Root { get; }

        public bool IsHttp { get; }

        private readonly List<Socket> _Sockets = new List<Socket>();
        private readonly HttpClient _Http;
        private readonly LoggingModule _Logging = new LoggingModule();
        private StorageNodeServer? _Server = null;

        private StorageNodeHarness(StorageNodeSettings settings, string root, bool isHttp)
        {
            Settings = settings;
            Root = root;
            IsHttp = isHttp;
            _Http = HttpStorageNodeClient.CreateHttpClient(new SocketsHttpHandler { ConnectCallback = ConnectAsync });
            _Logging.Settings.EnableConsole = false;
        }

        public static async Task<StorageNodeHarness> StartAsync(string kind, CancellationToken token, int volumes = 1, string? host = null, string? zone = null)
        {
            string root = StorageTestHelper.NewRoot();
            StorageNodeSettings settings = new StorageNodeSettings { Backend = kind.EndsWith("Memory", StringComparison.Ordinal) ? StorageBackendEnum.Memory : StorageBackendEnum.Disk };
            settings.Auth.ClusterKey = ClusterKey;
            settings.Rest.Hostname = "127.0.0.1";
            settings.Rest.Port = FreePort();
            settings.FailureDomain.Host = host;
            if (zone != null) settings.FailureDomain.Zone = zone;
            settings.Memory.MaxMemoryBytes = 64 * 1024 * 1024;
            settings.Volumes = new List<StorageVolumeSettings>();
            if (Environment.GetEnvironmentVariable("PEPPERX_TEST_JOURNAL") == "0") settings.SmallWriteJournal = false;
            if (Environment.GetEnvironmentVariable("PEPPERX_TEST_JOURNAL") == "1")
            {
                // Every suite with storage nodes can run with the journal, on every system.
                settings.Journal.IsForced = true;
                settings.Journal.StartAfter = 0;
                settings.Journal.SegmentBytes = 1048576;
            }
            for (int i = 0; i < volumes; i++) settings.Volumes.Add(new StorageVolumeSettings { Path = Path.Combine(root, "volume" + i), ReservedBytes = 0 });
            StorageNodeHarness harness = new StorageNodeHarness(settings, root, kind.StartsWith("Http", StringComparison.Ordinal));
            await harness.StartAsync(token).ConfigureAwait(false);
            return harness;
        }

        public async Task StartAsync(CancellationToken token)
        {
            if (IsHttp)
            {
                _Server = new StorageNodeServer(Settings, _Logging);
                _Server.Start();
                Service = _Server.Service;
                Client = NewHttpClient(Service.StorageNodeId, ClusterKey);
            }
            else
            {
                Service = new StorageNodeService(Settings, _Logging);
                Client = new InProcessStorageNodeClient(Service);
            }
            await Service.WaitForInventoryAsync(token).ConfigureAwait(false);
        }

        public void Stop()
        {
            if (_Server != null)
            {
                _Server.Dispose();
                // The server goes on with connections that are open, and a process that ended does not.
                lock (_Sockets)
                {
                    foreach (Socket socket in _Sockets) socket.Dispose();
                    _Sockets.Clear();
                }
            }
            else Service.Dispose();
            _Server = null;
        }

        public HttpStorageNodeClient NewHttpClient(string storageNodeId, string key)
        {
            return new HttpStorageNodeClient(_Http, "http://127.0.0.1:" + Settings.Rest.Port, storageNodeId, key);
        }

        /// <summary>
        /// Path of the only file of a shard on the volumes, or null.
        /// </summary>
        public string? FileOf(ShardId id)
        {
            string[] files = Directory.GetFiles(Root, id + StorageNodeConstants.ShardExtension, SearchOption.AllDirectories);
            return files.Length == 0 ? null : files[0];
        }

        public static async Task<ShardWriteResult> WriteAsync(IStorageNodeClient client, ShardHead head, byte[] body, bool defer, CancellationToken token)
        {
            await using (IShardWriter writer = await client.OpenWriteAsync(head, null, defer, token).ConfigureAwait(false))
            {
                for (int offset = 0; offset < body.Length; offset += head.ChunkBytes)
                {
                    ReadOnlyMemory<byte> chunk = body.AsMemory(offset, Math.Min(head.ChunkBytes, body.Length - offset));
                    await writer.WriteChunkAsync(chunk, Crc32C.Compute(chunk.Span), token).ConfigureAwait(false);
                }
                return await writer.CompleteAsync(TrailerOf(body), token).ConfigureAwait(false);
            }
        }

        public static byte[] TrailerOf(byte[] body)
        {
            return StorageNodeJson.Serialize(new ShardTrailer { ExtentSizeBytes = body.Length, ExtentSha256 = Convert.ToHexStringLower(SHA256.HashData(body)) });
        }

        public static async Task<byte[]> ReadAsync(IStorageNodeClient client, ShardId id, int firstChunk, int chunkCount, CancellationToken token)
        {
            using (ShardContent content = await client.OpenReadAsync(id, firstChunk, chunkCount, true, token).ConfigureAwait(false))
            using (MemoryStream copy = new MemoryStream())
            {
                await content.Body.CopyToAsync(copy, token).ConfigureAwait(false);
                return copy.ToArray();
            }
        }

        public static int FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        public void Dispose()
        {
            Stop();
            Client.Dispose();
            _Http.Dispose();
            _Logging.Dispose();
            StorageTestHelper.Cleanup(Root);
        }

        private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken token)
        {
            Socket socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(context.DnsEndPoint, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                socket.Dispose();
                throw;
            }
            lock (_Sockets) _Sockets.Add(socket);
            return new NetworkStream(socket, true);
        }
    }
}

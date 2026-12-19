namespace PepperX.StorageNode.Core.Clients
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Format;
    using PepperX.StorageNode.Core.Models;
    using PepperX.StorageNode.Core.Security;

    /// <summary>
    /// Sends a shard to a storage node as frames. A shard of one small chunk goes in one piece, a larger one while it is produced.
    /// </summary>
    internal sealed class HttpShardWriter : IShardWriter
    {
        private const int _SmallChunkBytes = 131072;
        private readonly HttpStorageNodeClient _Client;
        private readonly ShardId _Id;
        private readonly string _Query;
        private readonly byte[] _HeadFrame;
        private readonly CancellationTokenSource _Stop;
        private readonly byte[] _Prefix = new byte[ShardFrame.PrefixLength];
        // A full chunk may have others after it, and the caller wants to know at once when it does not arrive.
        private readonly int _ChunkBytes;
        private byte[]? _Held = null;
        private ShardPushContent? _Content = null;
        private Task<HttpResponseMessage>? _Response = null;
        private bool _IsComplete = false;

        internal HttpShardWriter(HttpStorageNodeClient client, ShardHead head, string? volumeId, bool deferFlush, CancellationToken token)
        {
            _Client = client;
            _Id = head.ToId();
            _ChunkBytes = head.ChunkBytes;
            _Query = StorageRequestSigner.EncodeQuery(new KeyValuePair<string, string?>[]
            {
                new KeyValuePair<string, string?>("deferFlush", deferFlush ? "true" : null),
                new KeyValuePair<string, string?>("volumeId", volumeId)
            });
            _HeadFrame = ShardFrame.Create(ShardFrameTypeEnum.Head, StorageNodeJson.Serialize(head));
            _Stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        }

        public async Task WriteChunkAsync(ReadOnlyMemory<byte> chunk, uint crc32c, CancellationToken token = default)
        {
            if (chunk.Length == 0) return;
            if (_Content == null && _Held == null && chunk.Length <= _SmallChunkBytes && chunk.Length < _ChunkBytes)
            {
                _Held = new byte[ShardFrame.PrefixLength + chunk.Length];
                ShardFrame.WritePrefix(_Held, ShardFrameTypeEnum.Data, chunk.Length, crc32c);
                chunk.CopyTo(_Held.AsMemory(ShardFrame.PrefixLength));
                return;
            }
            if (_Content == null) await StartAsync(token).ConfigureAwait(false);
            ShardFrame.WritePrefix(_Prefix, ShardFrameTypeEnum.Data, chunk.Length, crc32c);
            await SendAsync(_Prefix, token).ConfigureAwait(false);
            await SendAsync(chunk, token).ConfigureAwait(false);
        }

        public async Task<ShardWriteResult> CompleteAsync(ReadOnlyMemory<byte> trailerJson, CancellationToken token = default)
        {
            byte[] trailer = ShardFrame.Create(ShardFrameTypeEnum.Trailer, trailerJson.Span);
            byte[] end = ShardFrame.Create(ShardFrameTypeEnum.End, ReadOnlySpan<byte>.Empty);
            HttpResponseMessage response;
            if (_Content == null)
            {
                byte[] body = new byte[_HeadFrame.Length + (_Held?.Length ?? 0) + trailer.Length + end.Length];
                _HeadFrame.CopyTo(body, 0);
                _Held?.CopyTo(body, _HeadFrame.Length);
                trailer.CopyTo(body, body.Length - end.Length - trailer.Length);
                end.CopyTo(body, body.Length - end.Length);
                using (CancellationTokenSource both = CancellationTokenSource.CreateLinkedTokenSource(_Stop.Token, token))
                {
                    response = await _Client.SendAsync(CreateRequest(new ByteArrayContent(body)), both.Token).ConfigureAwait(false);
                }
            }
            else
            {
                await SendAsync(trailer, token).ConfigureAwait(false);
                await SendAsync(end, token).ConfigureAwait(false);
                _Content.End();
                response = await _Response!.WaitAsync(token).ConfigureAwait(false);
            }
            using (response)
            {
                ShardWriteResult result = await _Client.ReadJsonAsync<ShardWriteResult>(response, token).ConfigureAwait(false);
                _IsComplete = true;
                return result;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (!_IsComplete && _Response != null)
            {
                _Content!.Abort();
                await _Stop.CancelAsync().ConfigureAwait(false);
                try
                {
                    (await _Response.ConfigureAwait(false)).Dispose();
                }
                catch (Exception e) when (e is StorageNodeException || e is OperationCanceledException)
                {
                    // The caller knows already.
                }
            }
            _Stop.Dispose();
        }

        private HttpRequestMessage CreateRequest(HttpContent content)
        {
            HttpRequestMessage request = _Client.CreateRequest(HttpMethod.Put, HttpStorageNodeClient.PathOf(_Id), _Query, StorageRequestSigner.UnsignedPayload);
            content.Headers.ContentType = new MediaTypeHeaderValue(StorageNodeConstants.ShardMediaType);
            request.Content = content;
            return request;
        }

        private async Task StartAsync(CancellationToken token)
        {
            _Content = new ShardPushContent();
            _Response = _Client.SendAsync(CreateRequest(_Content), _Stop.Token);
            await SendAsync(_HeadFrame, token).ConfigureAwait(false);
            if (_Held != null) await SendAsync(_Held, token).ConfigureAwait(false);
            _Held = null;
        }

        private async Task SendAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
        {
            if (!_Content!.Target.IsCompletedSuccessfully)
            {
                await Task.WhenAny(_Content.Target, _Response!).WaitAsync(token).ConfigureAwait(false);
            }
            if (_Response!.IsCompleted) await ThrowEarlyAnswerAsync().ConfigureAwait(false);
            Stream target = await _Content.Target.ConfigureAwait(false);
            try
            {
                await target.WriteAsync(bytes, token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException || e is HttpRequestException || e is ObjectDisposedException)
            {
                // The answer may say why the connection is gone.
                _Content.Abort();
                await ThrowEarlyAnswerAsync().WaitAsync(token).ConfigureAwait(false);
            }
        }

        private async Task ThrowEarlyAnswerAsync()
        {
            (await _Response!.ConfigureAwait(false)).Dispose();
            throw new StorageNodeException(StorageNodeErrorEnum.InternalError, "Storage node " + _Client.StorageNodeId + " answered before shard " + _Id + " was complete.");
        }
    }
}

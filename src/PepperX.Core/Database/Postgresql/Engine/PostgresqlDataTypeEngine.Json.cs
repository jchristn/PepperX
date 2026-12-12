namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.ExceptionServices;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// JSON documents in the Durable engine (<see cref="IJsonEngine"/>, D28). Each command reads the canonical text
    /// of its keys' documents from <c>json_documents</c> under their advisory locks, decodes them
    /// (<see cref="JsonDocumentCodec.DecodeStored"/>, which keeps typed-array tags), runs <see cref="JsonOperations"/>, and rewrites each changed document
    /// whole, recording the node count and canonical byte length as the value's member counters (one
    /// <c>TouchAsync</c> per value per command). <c>Modified</c> carries the <c>json.*</c> event name; a removed
    /// document deletes the key with <c>Deleted</c> and that name. A document over <see cref="MaxJsonDocumentBytes"/>
    /// fails the command and nothing is stored. When the operation fails part way, the documents it changed are
    /// stored without an event and the error is raised after commit, as RedisJSON keeps such changes.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Members-Json

        /// <summary>
        /// The JSON document cap in canonical bytes (<c>Storage.MaxJsonDocumentBytes</c>, D28). Default 64 MiB;
        /// clamped to 1 KiB to 1 GiB.
        /// </summary>
        public long MaxJsonDocumentBytes
        {
            get
            {
                return _MaxJsonDocumentBytes;
            }
            set
            {
                _MaxJsonDocumentBytes = Math.Clamp(value, 1024L, 1073741824L);
            }
        }

        #endregion

        #region Private-Members-Json

        private long _MaxJsonDocumentBytes = JsonEngineSupport.DefaultMaxDocumentBytes;

        #endregion

        #region Public-Methods-Json

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonGetAsync(DataTypeContext context, JsonGetRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, false, s => JsonOperations.Get(s, request, context.ReplyProtocol), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonMGetAsync(DataTypeContext context, JsonMGetRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, false, s => JsonOperations.MGet(s, request, context.ReplyProtocol), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonSetAsync(DataTypeContext context, JsonSetRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, true, s => JsonOperations.Set(s, request), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonMergeAsync(DataTypeContext context, JsonMergeRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, true, s => JsonOperations.Merge(s, request), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonMSetAsync(DataTypeContext context, JsonMSetRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, true, s => JsonOperations.MSet(s, request), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonDelAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, true, s => JsonOperations.Del(s, request), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonTypeAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, false, s => JsonOperations.Type(s, request, context.ReplyProtocol), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonNumberAsync(DataTypeContext context, JsonNumberRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, true, s => JsonOperations.Number(s, request, context.ReplyProtocol), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonToggleAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, true, s => JsonOperations.Toggle(s, request), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonStrAppendAsync(DataTypeContext context, JsonStrAppendRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, true, s => JsonOperations.StrAppend(s, request), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonStrLenAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, false, s => JsonOperations.StrLen(s, request), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonArrAppendAsync(DataTypeContext context, JsonArrAppendRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, true, s => JsonOperations.ArrAppend(s, request), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonArrIndexAsync(DataTypeContext context, JsonArrIndexRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, false, s => JsonOperations.ArrIndex(s, request), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonArrInsertAsync(DataTypeContext context, JsonArrInsertRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, true, s => JsonOperations.ArrInsert(s, request), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonArrLenAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, false, s => JsonOperations.ArrLen(s, request), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonArrPopAsync(DataTypeContext context, JsonArrPopRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, true, s => JsonOperations.ArrPop(s, request, context.ReplyProtocol), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonArrTrimAsync(DataTypeContext context, JsonArrTrimRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, true, s => JsonOperations.ArrTrim(s, request), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonObjKeysAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, false, s => JsonOperations.ObjKeys(s, request), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonObjLenAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, false, s => JsonOperations.ObjLen(s, request), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonClearAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, true, s => JsonOperations.Clear(s, request), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonDebugMemoryAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, false, s => JsonOperations.DebugMemory(s, request), token);
        }

        /// <inheritdoc/>
        public Task<JsonCommandResult> JsonRespAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunJsonAsync(context, request, false, s => JsonOperations.Resp(s, request), token);
        }

        #endregion

        #region Private-Methods-Json

        /// <summary>
        /// Run one JSON command in the engine's transaction; see the type summary.
        /// </summary>
        private async Task<JsonCommandResult> RunJsonAsync(DataTypeContext context, DataTypeRequest request, bool write, Func<IJsonDocumentStore, JsonCommandResult> operation, CancellationToken token)
        {
            IReadOnlyList<string> keys = request.GetKeys();
            JsonRunOutcome outcome = await RunAsync(context, keys, async s =>
            {
                HashSet<string> distinct = new HashSet<string>(keys, StringComparer.Ordinal);
                Dictionary<string, Extent> rows = await s.GetManyAsync(context.Container, distinct, token).ConfigureAwait(false);
                List<string> ids = new List<string>();
                foreach (Extent e in rows.Values)
                {
                    if (e.ValueType == ValueTypeEnum.Json) ids.Add(e.Id);
                }
                Dictionary<string, byte[]> documents = await Pg.Json.ReadManyAsync(s.Connection, s.Transaction, ids, token).ConfigureAwait(false);
                DurableJsonDocumentStore store = new DurableJsonDocumentStore(rows, documents);

                JsonCommandResult result;
                try
                {
                    result = operation(store);
                }
                catch (CommandException ex)
                {
                    if (write) await KeepPartialJsonAsync(s, context, store, token).ConfigureAwait(false);
                    return new JsonRunOutcome(null, ex);
                }

                if (write && result.Changes.Count > 0) await ApplyJsonAsync(s, context, store, result, token).ConfigureAwait(false);
                return new JsonRunOutcome(result, null);
            }, token).ConfigureAwait(false);

            if (outcome.Error != null) ExceptionDispatchInfo.Capture(outcome.Error).Throw();
            return outcome.Result!;
        }

        private async Task ApplyJsonAsync(PostgresqlEngineSession s, DataTypeContext context, DurableJsonDocumentStore store, JsonCommandResult result, CancellationToken token)
        {
            foreach (JsonDocumentChange change in JsonEngineSupport.FinalChanges(result.Changes))
            {
                Extent? row = store.Row(change.Key);
                if (change.Root == null)
                {
                    if (row == null) continue;
                    if (await s.DeleteAsync(context.Container, row, false, token).ConfigureAwait(false))
                    {
                        s.QueueEvent(ObjectEventTypeEnum.Deleted, context.Container, row, change.Event);
                    }
                    continue;
                }

                long length;
                byte[] document = JsonDocumentCodec.EncodeStored(change.Root, out length);
                if (length > _MaxJsonDocumentBytes) throw new CommandException(JsonEngineSupport.DocumentTooLargeError);
                long nodes = change.Root.NodeCount();
                if (row != null)
                {
                    await s.PrepareChangeAsync(context.Container, row, token).ConfigureAwait(false);
                    await Pg.Json.WriteAsync(s.Connection, s.Transaction, row.Id, document, token).ConfigureAwait(false);
                    s.Changed(context.Container, row, nodes - row.MemberCount, length - row.MemberBytes, change.Event);
                    continue;
                }

                Extent created = await s.CreateAsync(context.Container, change.Key, ValueTypeEnum.Json, null, true, token).ConfigureAwait(false);
                await Pg.Json.WriteAsync(s.Connection, s.Transaction, created.Id, document, token).ConfigureAwait(false);
                s.Changed(context.Container, created, nodes, length, change.Event);
            }
        }

        /// <summary>
        /// After a failed write: store every document the operation was given that it changed in place, without an
        /// event.
        /// </summary>
        private async Task KeepPartialJsonAsync(PostgresqlEngineSession s, DataTypeContext context, DurableJsonDocumentStore store, CancellationToken token)
        {
            foreach (KeyValuePair<string, JsonValue> pair in store.Decoded)
            {
                Extent? row = store.Row(pair.Key);
                byte[]? original = store.Original(pair.Key);
                if (row == null || original == null) continue;
                long length;
                byte[] document = JsonDocumentCodec.EncodeStored(pair.Value, out length);
                if (document.AsSpan().SequenceEqual(original)) continue;
                await s.PrepareChangeAsync(context.Container, row, token).ConfigureAwait(false);
                await Pg.Json.WriteAsync(s.Connection, s.Transaction, row.Id, document, token).ConfigureAwait(false);
                s.Changed(context.Container, row, pair.Value.NodeCount() - row.MemberCount, length - row.MemberBytes, null);
            }
        }

        #endregion

        #region Private-Classes-Json

        /// <summary>
        /// The outcome of a JSON command body: the result, or the operation's error to raise after commit.
        /// </summary>
        private sealed class JsonRunOutcome
        {
            internal JsonCommandResult? Result { get; }

            internal CommandException? Error { get; }

            internal JsonRunOutcome(JsonCommandResult? result, CommandException? error)
            {
                Result = result;
                Error = error;
            }
        }

        /// <summary>
        /// The <see cref="IJsonDocumentStore"/> over the rows and documents read at the start of a command (every key
        /// an operation reaches is one of its request's keys). Documents are decoded on first use.
        /// </summary>
        private sealed class DurableJsonDocumentStore : IJsonDocumentStore
        {
            private readonly Dictionary<string, Extent> _Rows;
            private readonly Dictionary<string, byte[]> _Documents;

            internal Dictionary<string, JsonValue> Decoded { get; } = new Dictionary<string, JsonValue>(StringComparer.Ordinal);

            internal DurableJsonDocumentStore(Dictionary<string, Extent> rows, Dictionary<string, byte[]> documents)
            {
                _Rows = rows;
                _Documents = documents;
            }

            public JsonDocumentStateEnum TryGet(string key, out JsonValue? root)
            {
                root = null;
                Extent? row;
                if (!_Rows.TryGetValue(key, out row)) return JsonDocumentStateEnum.Missing;
                if (row.ValueType != ValueTypeEnum.Json) return JsonDocumentStateEnum.WrongType;
                JsonValue? decoded;
                if (!Decoded.TryGetValue(key, out decoded))
                {
                    byte[]? document;
                    if (!_Documents.TryGetValue(row.Id, out document)) return JsonDocumentStateEnum.Missing;
                    decoded = JsonDocumentCodec.DecodeStored(document);
                    Decoded[key] = decoded;
                }
                root = decoded;
                return JsonDocumentStateEnum.Json;
            }

            internal Extent? Row(string key)
            {
                Extent? row;
                return _Rows.TryGetValue(key, out row) && row.ValueType == ValueTypeEnum.Json ? row : null;
            }

            internal byte[]? Original(string key)
            {
                Extent? row = Row(key);
                byte[]? document;
                return row != null && _Documents.TryGetValue(row.Id, out document) ? document : null;
            }
        }

        #endregion
    }
}

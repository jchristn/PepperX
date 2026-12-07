namespace PepperX.Core.Memory
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.Memory.Engine;

    /// <summary>
    /// JSON documents in the Memory engine (<see cref="IJsonEngine"/>, D28), over <see cref="MemoryJsonOperations"/>.
    /// </summary>
    public sealed partial class MemoryDataTypeEngine
    {
        #region Public-Members-Json

        /// <summary>
        /// The JSON document cap in canonical bytes (<c>Storage.MaxJsonDocumentBytes</c>, D28): a write that would
        /// leave a larger document fails with <see cref="JsonEngineSupport.DocumentTooLargeError"/>, and an envelope
        /// carrying one is refused. Default 64 MiB; clamped to 1 KiB to 1 GiB.
        /// </summary>
        public long MaxJsonDocumentBytes
        {
            get
            {
                return _Core.MaxJsonDocumentBytes;
            }
            set
            {
                _Core.MaxJsonDocumentBytes = Math.Clamp(value, 1024L, 1073741824L);
            }
        }

        #endregion

        #region Private-Members-Json

        private MemoryJsonOperations? _JsonOps = null;

        private MemoryJsonOperations JsonOps
        {
            get
            {
                if (_JsonOps == null) _JsonOps = new MemoryJsonOperations(_Core);
                return _JsonOps;
            }
        }

        #endregion

        #region Public-Methods-Json

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonGetAsync(DataTypeContext context, JsonGetRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, false, s => JsonOperations.Get(s, request, context.ReplyProtocol), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonMGetAsync(DataTypeContext context, JsonMGetRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, false, s => JsonOperations.MGet(s, request, context.ReplyProtocol), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonSetAsync(DataTypeContext context, JsonSetRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, true, s => JsonOperations.Set(s, request), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonMergeAsync(DataTypeContext context, JsonMergeRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, true, s => JsonOperations.Merge(s, request), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonMSetAsync(DataTypeContext context, JsonMSetRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, true, s => JsonOperations.MSet(s, request), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonDelAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, true, s => JsonOperations.Del(s, request), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonTypeAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, false, s => JsonOperations.Type(s, request, context.ReplyProtocol), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonNumberAsync(DataTypeContext context, JsonNumberRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, true, s => JsonOperations.Number(s, request, context.ReplyProtocol), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonToggleAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, true, s => JsonOperations.Toggle(s, request), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonStrAppendAsync(DataTypeContext context, JsonStrAppendRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, true, s => JsonOperations.StrAppend(s, request), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonStrLenAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, false, s => JsonOperations.StrLen(s, request), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonArrAppendAsync(DataTypeContext context, JsonArrAppendRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, true, s => JsonOperations.ArrAppend(s, request), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonArrIndexAsync(DataTypeContext context, JsonArrIndexRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, false, s => JsonOperations.ArrIndex(s, request), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonArrInsertAsync(DataTypeContext context, JsonArrInsertRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, true, s => JsonOperations.ArrInsert(s, request), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonArrLenAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, false, s => JsonOperations.ArrLen(s, request), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonArrPopAsync(DataTypeContext context, JsonArrPopRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, true, s => JsonOperations.ArrPop(s, request, context.ReplyProtocol), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonArrTrimAsync(DataTypeContext context, JsonArrTrimRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, true, s => JsonOperations.ArrTrim(s, request), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonObjKeysAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, false, s => JsonOperations.ObjKeys(s, request), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonObjLenAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, false, s => JsonOperations.ObjLen(s, request), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonClearAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, true, s => JsonOperations.Clear(s, request), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonDebugMemoryAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, false, s => JsonOperations.DebugMemory(s, request), token);
        }

        /// <inheritdoc />
        public Task<JsonCommandResult> JsonRespAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return JsonOps.RunAsync(Checked(context), request, false, s => JsonOperations.Resp(s, request), token);
        }

        #endregion
    }
}

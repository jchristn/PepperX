namespace PepperX.Core.DataTypes.Json
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// RedisJSON commands (<c>JSON.*</c>, Redis 8.12.1) over mutable JSON documents (<see cref="JsonValue"/>).
    /// <para>
    /// Every method has the same shape: lock the request's keys (<see cref="DataTypeRequest.GetKeys"/>; shared for
    /// reads, exclusive for writes, ascending lock order), resolve them through an <see cref="IJsonDocumentStore"/>
    /// (Memory: the live document; Durable: the <c>json_documents</c> row decoded with
    /// <see cref="JsonDocumentCodec.Decode"/>), call the named <see cref="JsonOperations"/> method, then for each
    /// <see cref="JsonCommandResult.Changes"/> entry store the root (or delete the key), recompute the accounting
    /// estimate (<see cref="JsonDocumentCodec.EstimateBytes(JsonValue)"/>) and raise the keyspace event. A write
    /// keeps the key's expiry. When the operation throws a
    /// <see cref="PepperX.Core.Exceptions.CommandException"/>, store the roots handed out (they may be partly
    /// changed, as in RedisJSON) without events, then rethrow.
    /// </para>
    /// <para>Errors: <see cref="PepperX.Core.Exceptions.CommandException"/> with RedisJSON's texts (a key of another
    /// type is <c>Existing key has wrong Redis type</c>; <c>JSON.MGET</c> returns nil for it instead).</para>
    /// </summary>
    public interface IJsonEngine
    {
        /// <summary>
        /// <c>JSON.GET</c>: <see cref="JsonOperations.Get"/>(store, request, context.ReplyProtocol).
        /// <para>Read.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonGetAsync(DataTypeContext context, JsonGetRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.MGET</c>: <see cref="JsonOperations.MGet"/>(store, request, context.ReplyProtocol).
        /// <para>Read, several keys.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonMGetAsync(DataTypeContext context, JsonMGetRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.SET</c>: <see cref="JsonOperations.Set"/>(store, request).
        /// <para>Write.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonSetAsync(DataTypeContext context, JsonSetRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.MERGE</c>: <see cref="JsonOperations.Merge"/>(store, request).
        /// <para>Write.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonMergeAsync(DataTypeContext context, JsonMergeRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.MSET</c>: <see cref="JsonOperations.MSet"/>(store, request).
        /// <para>Write, several keys, atomic across them (D33).</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonMSetAsync(DataTypeContext context, JsonMSetRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.DEL</c> and <c>JSON.FORGET</c>: <see cref="JsonOperations.Del"/>(store, request).
        /// <para>Write.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonDelAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.TYPE</c>: <see cref="JsonOperations.Type"/>(store, request, context.ReplyProtocol).
        /// <para>Read.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonTypeAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.NUMINCRBY</c>, <c>JSON.NUMMULTBY</c> and <c>JSON.NUMPOWBY</c>: <see cref="JsonOperations.Number"/>(store, request, context.ReplyProtocol).
        /// <para>Write.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonNumberAsync(DataTypeContext context, JsonNumberRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.TOGGLE</c>: <see cref="JsonOperations.Toggle"/>(store, request).
        /// <para>Write.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonToggleAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.STRAPPEND</c>: <see cref="JsonOperations.StrAppend"/>(store, request).
        /// <para>Write.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonStrAppendAsync(DataTypeContext context, JsonStrAppendRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.STRLEN</c>: <see cref="JsonOperations.StrLen"/>(store, request).
        /// <para>Read.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonStrLenAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.ARRAPPEND</c>: <see cref="JsonOperations.ArrAppend"/>(store, request).
        /// <para>Write.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonArrAppendAsync(DataTypeContext context, JsonArrAppendRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.ARRINDEX</c>: <see cref="JsonOperations.ArrIndex"/>(store, request).
        /// <para>Read.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonArrIndexAsync(DataTypeContext context, JsonArrIndexRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.ARRINSERT</c>: <see cref="JsonOperations.ArrInsert"/>(store, request).
        /// <para>Write.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonArrInsertAsync(DataTypeContext context, JsonArrInsertRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.ARRLEN</c>: <see cref="JsonOperations.ArrLen"/>(store, request).
        /// <para>Read.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonArrLenAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.ARRPOP</c>: <see cref="JsonOperations.ArrPop"/>(store, request, context.ReplyProtocol).
        /// <para>Write.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonArrPopAsync(DataTypeContext context, JsonArrPopRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.ARRTRIM</c>: <see cref="JsonOperations.ArrTrim"/>(store, request).
        /// <para>Write.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonArrTrimAsync(DataTypeContext context, JsonArrTrimRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.OBJKEYS</c>: <see cref="JsonOperations.ObjKeys"/>(store, request).
        /// <para>Read.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonObjKeysAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.OBJLEN</c>: <see cref="JsonOperations.ObjLen"/>(store, request).
        /// <para>Read.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonObjLenAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.CLEAR</c>: <see cref="JsonOperations.Clear"/>(store, request).
        /// <para>Write.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonClearAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.DEBUG MEMORY</c>: <see cref="JsonOperations.DebugMemory"/>(store, request).
        /// <para>Read.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonDebugMemoryAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>JSON.RESP</c>: <see cref="JsonOperations.Resp"/>(store, request).
        /// <para>Read.</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock, reply protocol).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<JsonCommandResult> JsonRespAsync(DataTypeContext context, JsonPathRequest request, CancellationToken token = default);
    }
}

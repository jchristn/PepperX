namespace PepperX.Core.DataTypes.Engine
{
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The transaction hook (D10) that RESP <c>MULTI</c>/<c>EXEC</c> and the REST, WebSocket, and MCP transaction
    /// operations build on. Queuing, <c>EXECABORT</c>, and the queue limit are the caller's concern; this runs a
    /// queue that is already parsed.
    /// </summary>
    public interface IDataTypeTransactionEngine
    {
        /// <summary>
        /// Run commands atomically and isolated:
        /// <list type="number">
        /// <item><description>Take every lock in <see cref="DataTypeTransactionRequest.GetLockKeys"/> in ascending
        /// lock order (Memory: stripes, plus the write side of each gate in
        /// <see cref="DataTypeTransactionRequest.GetContainerWideContainerIds"/> and the read side of the others;
        /// Durable: one PostgreSQL transaction holding every advisory lock).</description></item>
        /// <item><description>Check each watch with <see cref="DataTypeWatch.IsUnchanged"/>; if any changed, release
        /// and return <see cref="DataTypeTransactionResult.Executed"/> false.</description></item>
        /// <item><description>Fix one <see cref="DataTypeContext.NowUtc"/> for every entry that has none, then run
        /// each entry's <see cref="DataTypeCommand.ExecuteAsync"/> against a transaction-scoped engine that takes no
        /// further locks and (Durable) joins the open PostgreSQL transaction. A
        /// <see cref="PepperX.Core.Exceptions.CommandException"/> becomes an error reply in place and execution
        /// continues; any other exception aborts (Durable: rolls back) and propagates.</description></item>
        /// <item><description>Commit, release, then publish every entry's events (D22).</description></item>
        /// </list>
        /// Blocking commands run as their non-blocking try (<see cref="DataTypeCommand.BlockTimeoutSeconds"/> is
        /// ignored).
        /// <para>Redis: <c>EXEC</c> (with <c>WATCH</c>), REST <c>POST /transaction</c>, WebSocket <c>Transaction</c>,
        /// MCP <c>pepperx_transaction</c>.</para>
        /// <para>Complexity: the sum of the entries' complexities plus O(K log K) to order K locks, in both modes.</para>
        /// <para>Errors: none of its own; per-entry errors are replies.</para>
        /// </summary>
        /// <param name="context">Context of the caller (source and reply protocol); each entry has its own.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<DataTypeTransactionResult> TransactionExecuteAsync(DataTypeContext context, DataTypeTransactionRequest request, CancellationToken token = default);
    }
}

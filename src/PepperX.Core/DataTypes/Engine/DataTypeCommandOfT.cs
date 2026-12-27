namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// A parsed command with a typed request and result: the engine operation is a delegate over
    /// <see cref="IDataTypeEngine"/> (normally a static lambda calling one family method) and the reply is a family
    /// reply mapper (for example <c>HashReplies.HashSet</c>).
    /// </summary>
    /// <typeparam name="TRequest">Request type.</typeparam>
    /// <typeparam name="TResult">Result type.</typeparam>
    public sealed class DataTypeCommand<TRequest, TResult> : DataTypeCommand where TRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The typed request.
        /// </summary>
        public TRequest TypedRequest { get; }

        #endregion

        #region Private-Members

        private readonly Func<IDataTypeEngine, DataTypeContext, TRequest, CancellationToken, Task<TResult>> _Execute;
        private readonly Func<TRequest, TResult, ReplyProtocolEnum, CommandReply> _Reply;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="spec">Table entry.</param>
        /// <param name="request">Request.</param>
        /// <param name="execute">Engine call.</param>
        /// <param name="reply">Reply mapper.</param>
        public DataTypeCommand(DataTypeCommandSpec spec, TRequest request, Func<IDataTypeEngine, DataTypeContext, TRequest, CancellationToken, Task<TResult>> execute, Func<TRequest, TResult, ReplyProtocolEnum, CommandReply> reply)
            : base(spec, request)
        {
            TypedRequest = request;
            _Execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _Reply = reply ?? throw new ArgumentNullException(nameof(reply));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override async Task<CommandReply> ExecuteAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (!DataTypeTelemetry.OperationsEnabled())
            {
                TResult plain = await ExecuteTypedAsync(engine, context, token).ConfigureAwait(false);
                return _Reply(TypedRequest, plain, context.ReplyProtocol);
            }

            // M15-01: one measurement per command on every protocol, with no span of its own (M15-03).
            long started = Stopwatch.GetTimestamp();
            bool ok = false;
            try
            {
                TResult result = await ExecuteTypedAsync(engine, context, token).ConfigureAwait(false);
                CommandReply reply = _Reply(TypedRequest, result, context.ReplyProtocol);
                ok = !reply.IsError;
                return reply;
            }
            finally
            {
                DataTypeTelemetry.RecordOperation(Spec.Family, Spec.LowerName, Stopwatch.GetElapsedTime(started).TotalSeconds, ok);
            }
        }

        /// <summary>
        /// Run the engine operation and return the typed result without mapping it.
        /// </summary>
        /// <param name="engine">Engine.</param>
        /// <param name="context">Context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        public Task<TResult> ExecuteTypedAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token = default)
        {
            if (engine == null && (Spec.Flags & DataTypeCommandFlagsEnum.NoEngine) == 0) throw new ArgumentNullException(nameof(engine));
            if (context == null) throw new ArgumentNullException(nameof(context));
            // FP6.8. The Durable engine checks in the command's transaction.
            if (context.ShareClient != null && engine is MemoryDataTypeEngine memory) memory.Store.ShareModes?.Require(context, Spec, TypedRequest);
            PepperX.Core.FileState.CachingGrantService? caching = Spec.IsWrite ? engine?.CachingGrants : null;
            if (caching != null) return CommandCaching.ExecuteAsync(caching, this, context, engine!.Mode == ServerModeEnum.Memory, () => _Execute(engine!, context, TypedRequest, token), token);
            return _Execute(engine!, context, TypedRequest, token);
        }

        /// <summary>
        /// Map a result to the reply (for callers that ran <see cref="ExecuteTypedAsync"/> themselves).
        /// </summary>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Reply protocol.</param>
        /// <returns>Reply.</returns>
        public CommandReply MapReply(TResult result, ReplyProtocolEnum protocol)
        {
            return _Reply(TypedRequest, result, protocol);
        }

        #endregion
    }
}

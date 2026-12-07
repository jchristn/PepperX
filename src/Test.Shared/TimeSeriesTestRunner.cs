namespace Test.Shared
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Runs time series commands through <see cref="TimeSeriesCommandParser"/>, the reference operations over a
    /// <see cref="TimeSeriesTestKeyspace"/>, and <see cref="TimeSeriesReplies"/>, and renders the reply as RESP wire
    /// text, so the reference logic is compared with Redis before an engine exists. <c>SET key value</c> stores a
    /// key of another type. A <c>TS.READ</c> with <c>BLOCK</c> that would wait is answered as if it timed out.
    /// </summary>
    public static class TimeSeriesTestRunner
    {
        #region Public-Methods

        /// <summary>
        /// Run one command.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="args">Command and arguments.</param>
        /// <param name="protocol">Protocol.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Wire text.</returns>
        public static async Task<string> RunAsync(TimeSeriesTestKeyspace ks, string[] args, ReplyProtocolEnum protocol, CancellationToken token = default)
        {
            CommandReply reply;
            try
            {
                reply = await ExecuteAsync(ks, args, protocol, token).ConfigureAwait(false);
            }
            catch (CommandException e)
            {
                reply = CommandReply.Error(e.Message);
            }
            return CommandReplyWire.Render(reply, protocol);
        }

        /// <summary>
        /// Run one command, letting errors throw.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="args">Command and arguments.</param>
        /// <param name="protocol">Protocol.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        public static async Task<CommandReply> ExecuteAsync(TimeSeriesTestKeyspace ks, string[] args, ReplyProtocolEnum protocol, CancellationToken token = default)
        {
            if (ks == null) throw new ArgumentNullException(nameof(ks));
            if (args.Length == 3 && String.Equals(args[0], "SET", StringComparison.OrdinalIgnoreCase))
            {
                ks.SetOther(args[1]);
                return CommandReply.Ok;
            }
            DataTypeCommand command = TimeSeriesCommandParser.Parse(args);
            string name = command.Spec.Name;
            switch (command)
            {
                case DataTypeCommand<TimeSeriesCreateRequest, OkResult> c:
                    OkResult created = name == "TS.ALTER"
                        ? await TimeSeriesOperations.AlterAsync(ks, c.TypedRequest, token).ConfigureAwait(false)
                        : await TimeSeriesOperations.CreateAsync(ks, c.TypedRequest, token).ConfigureAwait(false);
                    return c.MapReply(created, protocol);
                case DataTypeCommand<TimeSeriesAddRequest, TimeSeriesTimestampResult> c:
                    return c.MapReply(await TimeSeriesOperations.AddAsync(ks, c.TypedRequest, token).ConfigureAwait(false), protocol);
                case DataTypeCommand<TimeSeriesMAddRequest, TimeSeriesMAddResult> c:
                    return c.MapReply(await TimeSeriesOperations.MAddAsync(ks, c.TypedRequest, token).ConfigureAwait(false), protocol);
                case DataTypeCommand<TimeSeriesIncrByRequest, TimeSeriesTimestampResult> c:
                    return c.MapReply(await TimeSeriesOperations.IncrByAsync(ks, c.TypedRequest, token).ConfigureAwait(false), protocol);
                case DataTypeCommand<TimeSeriesDeleteRequest, CountResult> c:
                    return c.MapReply(await TimeSeriesOperations.DeleteAsync(ks, c.TypedRequest, token).ConfigureAwait(false), protocol);
                case DataTypeCommand<TimeSeriesGetRequest, TimeSeriesGetResult> c:
                    return c.MapReply(await TimeSeriesOperations.GetAsync(ks, c.TypedRequest, token).ConfigureAwait(false), protocol);
                case DataTypeCommand<TimeSeriesInfoRequest, TimeSeriesInfoResult> c:
                    return c.MapReply(await TimeSeriesOperations.InfoAsync(ks, c.TypedRequest, token).ConfigureAwait(false), protocol);
                case DataTypeCommand<TimeSeriesRangeRequest, TimeSeriesRangeResult> c:
                    return c.MapReply(await TimeSeriesOperations.RangeAsync(ks, c.TypedRequest, token).ConfigureAwait(false), protocol);
                case DataTypeCommand<TimeSeriesMultiRangeRequest, TimeSeriesMultiResult> c:
                    return c.MapReply(await TimeSeriesMultiOperations.MRangeAsync(ks, c.TypedRequest, token).ConfigureAwait(false), protocol);
                case DataTypeCommand<TimeSeriesMGetRequest, TimeSeriesMultiResult> c:
                    return c.MapReply(await TimeSeriesMultiOperations.MGetAsync(ks, c.TypedRequest, token).ConfigureAwait(false), protocol);
                case DataTypeCommand<TimeSeriesQueryIndexRequest, TimeSeriesKeysResult> c:
                    return c.MapReply(await TimeSeriesMultiOperations.QueryIndexAsync(ks, c.TypedRequest, token).ConfigureAwait(false), protocol);
                case DataTypeCommand<TimeSeriesQueryLabelsRequest, TimeSeriesKeysResult> c:
                    return c.MapReply(await TimeSeriesMultiOperations.QueryLabelsAsync(ks, c.TypedRequest, token).ConfigureAwait(false), protocol);
                case DataTypeCommand<TimeSeriesNRangeRequest, TimeSeriesRangeResult> c:
                    return c.MapReply(await TimeSeriesMultiOperations.NRangeAsync(ks, c.TypedRequest, token).ConfigureAwait(false), protocol);
                case DataTypeCommand<TimeSeriesReadRequest, TimeSeriesRangeResult> c:
                    await TimeSeriesOperations.ResolveReadCursorAsync(ks, c.TypedRequest, token).ConfigureAwait(false);
                    TimeSeriesRangeResult read = await TimeSeriesOperations.ReadAsync(ks, c.TypedRequest, false, token).ConfigureAwait(false);
                    if (read.Pending) read = await TimeSeriesOperations.ReadAsync(ks, c.TypedRequest, true, token).ConfigureAwait(false);
                    return c.MapReply(read, protocol);
                case DataTypeCommand<TimeSeriesCreateRuleRequest, OkResult> c:
                    return c.MapReply(await TimeSeriesOperations.CreateRuleAsync(ks, c.TypedRequest, token).ConfigureAwait(false), protocol);
                case DataTypeCommand<TimeSeriesDeleteRuleRequest, OkResult> c:
                    return c.MapReply(await TimeSeriesOperations.DeleteRuleAsync(ks, c.TypedRequest, token).ConfigureAwait(false), protocol);
                default:
                    throw new InvalidOperationException("No test dispatch for " + name + ".");
            }
        }

        #endregion
    }
}

namespace Test.Shared.Suites.EngineContract
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using Touchstone.Core;

    /// <summary>
    /// Runs T-ENG scripts: against an engine (parse, execute in RESP3, render) and against the reference Redis
    /// (RESP3 on database 15, deleting the case's keys before and after; never flushing).
    /// </summary>
    internal static class EngineScript
    {
        #region Public-Methods

        /// <summary>
        /// The default context: database 0 of <see cref="ContractContainerResolver"/>, RESP3.
        /// </summary>
        /// <returns>Context.</returns>
        internal static DataTypeContext DefaultContext()
        {
            DataTypeContext context = new DataTypeContext(ContractContainerResolver.Container(0));
            context.ReplyProtocol = ReplyProtocolEnum.Resp3;
            context.ContainerResolver = new ContractContainerResolver();
            return context;
        }

        /// <summary>
        /// Run one command against an engine and return its RESP3 wire text; a
        /// <see cref="CommandException"/> becomes <c>-&lt;message&gt;\r\n</c>.
        /// </summary>
        /// <param name="engine">Engine.</param>
        /// <param name="context">Context.</param>
        /// <param name="args">Command and arguments.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Wire text.</returns>
        internal static async Task<string> ExecuteAsync(IDataTypeEngine engine, DataTypeContext context, string[] args, CancellationToken token)
        {
            try
            {
                DataTypeCommand command = DataTypeCommandParser.Parse(args);
                CommandReply reply = await command.ExecuteAsync(engine, context, token).ConfigureAwait(false);
                return CommandReplyWire.Render(reply, ReplyProtocolEnum.Resp3);
            }
            catch (CommandException e)
            {
                return "-" + e.Message + "\r\n";
            }
        }

        /// <summary>
        /// Run one command against an engine and require an exact RESP3 reply (typed cases).
        /// </summary>
        /// <param name="engine">Engine.</param>
        /// <param name="context">Context.</param>
        /// <param name="expected">Expected wire text.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Task.</returns>
        internal static async Task ExpectAsync(IDataTypeEngine engine, DataTypeContext context, string expected, CancellationToken token, params string[] args)
        {
            string actual = await ExecuteAsync(engine, context, args, token).ConfigureAwait(false);
            EngineStep step = new EngineStep(args, expected, false, false, true);
            string? problem = EngineWire.Mismatch(step, actual);
            Check.True(problem == null, problem ?? "");
        }

        /// <summary>
        /// Run one command against an engine and require a RESP3 reply, ignoring aggregate order (typed cases).
        /// </summary>
        /// <param name="engine">Engine.</param>
        /// <param name="context">Context.</param>
        /// <param name="expected">Expected wire text.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Task.</returns>
        internal static async Task ExpectUnorderedAsync(IDataTypeEngine engine, DataTypeContext context, string expected, CancellationToken token, params string[] args)
        {
            string actual = await ExecuteAsync(engine, context, args, token).ConfigureAwait(false);
            EngineStep step = new EngineStep(args, expected, true, false, true);
            string? problem = EngineWire.Mismatch(step, actual);
            Check.True(problem == null, problem ?? "");
        }

        /// <summary>
        /// Run a case against an engine: its typed body, then every step, failing at the first mismatch.
        /// </summary>
        /// <param name="testCase">Case.</param>
        /// <param name="engine">Engine.</param>
        /// <param name="context">Context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task RunEngineAsync(EngineCase testCase, IDataTypeEngine engine, DataTypeContext context, CancellationToken token)
        {
            context.ReplyProtocol = ReplyProtocolEnum.Resp3;
            if (testCase.TypedBody != null) await testCase.TypedBody(engine, context, token).ConfigureAwait(false);
            for (int i = 0; i < testCase.Steps.Count; i++)
            {
                EngineStep step = testCase.Steps[i];
                string actual;
                try
                {
                    actual = await ExecuteAsync(engine, context, step.Args, token).ConfigureAwait(false);
                }
                catch (Exception e) when (!(e is OperationCanceledException))
                {
                    throw new InvalidOperationException(testCase.Id + " step " + (i + 1) + " (" + String.Join(" ", step.Args) + "): " + e.GetType().Name + ": " + e.Message, e);
                }
                string? problem = EngineWire.Mismatch(step, actual);
                Check.True(problem == null, testCase.Id + " step " + (i + 1) + ": " + problem);
            }
        }

        /// <summary>
        /// Replay a Redis-validated case on the reference Redis and return its first mismatch, or null.
        /// </summary>
        /// <param name="redis">RESP3 connection on database 15.</param>
        /// <param name="testCase">Case.</param>
        /// <returns>Null or a message.</returns>
        internal static async Task<string?> RunRedisAsync(RawResp redis, EngineCase testCase)
        {
            List<string> keys = testCase.GetKeys();
            await DeleteAsync(redis, keys).ConfigureAwait(false);
            try
            {
                for (int i = 0; i < testCase.Steps.Count; i++)
                {
                    EngineStep step = testCase.Steps[i];
                    if (step.EngineOnly) continue;
                    string actual = await redis.CommandAsync(step.Args).ConfigureAwait(false);
                    string? problem = EngineWire.Mismatch(step, actual);
                    if (problem != null) return testCase.Id + " step " + (i + 1) + ": " + problem;
                }
                return null;
            }
            finally
            {
                await DeleteAsync(redis, keys).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        private static async Task DeleteAsync(RawResp redis, List<string> keys)
        {
            if (keys.Count == 0) return;
            List<string> args = new List<string> { "DEL" };
            args.AddRange(keys);
            await redis.CommandAsync(args.ToArray()).ConfigureAwait(false);
        }

        #endregion
    }
}

namespace Test.Shared.Suites.Parsing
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
    /// Helpers for the parser and reply-mapper cases (T-PRS): parse, expect exact error texts, and compare errors
    /// and replies with the reference Redis (8.12.1) on its database 15, using keys under a unique prefix that each
    /// case deletes.
    /// </summary>
    internal static class ParserKit
    {
        internal const string Suite = "DataTypeParser";

        /// <summary>
        /// A case that needs no server.
        /// </summary>
        internal static TestCaseDescriptor Fixed(string id, string name, Action body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ =>
            {
                body();
                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// A differential case against the reference Redis; skipped when it is not running. The body gets a RESP2
        /// and a RESP3 connection, both on database 15.
        /// </summary>
        internal static TestCaseDescriptor Diff(string id, string name, Func<RedisPair, Task> body)
        {
            if (!RedisReference.IsAvailable())
            {
                return new TestCaseDescriptor(Suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: RedisReference.SkipReason);
            }
            return new TestCaseDescriptor(Suite, id, id + ": " + name, async _ =>
            {
                using (RedisPair pair = await RedisPair.OpenAsync().ConfigureAwait(false))
                {
                    try
                    {
                        await body(pair).ConfigureAwait(false);
                    }
                    finally
                    {
                        await pair.CleanupAsync().ConfigureAwait(false);
                    }
                }
            });
        }

        /// <summary>
        /// Parse a command.
        /// </summary>
        internal static DataTypeCommand Parse(params string[] args)
        {
            return DataTypeCommandParser.Parse(args);
        }

        /// <summary>
        /// Parse a command and return its typed request.
        /// </summary>
        internal static T Request<T>(params string[] args) where T : DataTypeRequest
        {
            DataTypeCommand cmd = Parse(args);
            T? request = cmd.Request as T;
            Check.NotNull(request, "request type for " + String.Join(" ", args) + " is " + cmd.Request.GetType().Name + ", expected " + typeof(T).Name);
            return request!;
        }

        /// <summary>
        /// The parser's error text for a command, or null when it parses.
        /// </summary>
        internal static string? ErrorOf(params string[] args)
        {
            try
            {
                DataTypeCommandParser.Parse(args);
                return null;
            }
            catch (CommandException e)
            {
                return e.Message;
            }
        }

        /// <summary>
        /// Assert the parser refuses a command with exactly this text.
        /// </summary>
        internal static void Error(string expected, params string[] args)
        {
            string? actual = ErrorOf(args);
            Check.Equal(expected, actual, "error for: " + String.Join(" ", args));
        }

        /// <summary>
        /// Assert a command parses.
        /// </summary>
        internal static void Parses(params string[] args)
        {
            string? actual = ErrorOf(args);
            Check.True(actual == null, "expected '" + String.Join(" ", args) + "' to parse, got: " + actual);
        }

        /// <summary>
        /// Render a reply.
        /// </summary>
        internal static string Wire(CommandReply reply, ReplyProtocolEnum protocol)
        {
            return CommandReplyWire.Render(reply, protocol);
        }

        /// <summary>
        /// Map a typed result through the command's reply mapper.
        /// </summary>
        internal static CommandReply Map<TRequest, TResult>(DataTypeCommand command, TResult result, ReplyProtocolEnum protocol) where TRequest : DataTypeRequest
        {
            DataTypeCommand<TRequest, TResult>? typed = command as DataTypeCommand<TRequest, TResult>;
            Check.NotNull(typed, command.Name + " is not DataTypeCommand<" + typeof(TRequest).Name + ", " + typeof(TResult).Name + ">");
            return typed!.MapReply(result, protocol);
        }
    }
}

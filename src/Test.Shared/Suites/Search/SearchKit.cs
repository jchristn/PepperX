namespace Test.Shared.Suites.Search
{
    using System;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Search;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using Touchstone.Core;

    /// <summary>
    /// Helpers for the T-SRCH cases: they go through <see cref="SearchCommandParser"/> (not the central parser).
    /// </summary>
    internal static class SearchKit
    {
        internal const string Suite = "SearchCommand";

        internal const string EngineSkip = "Needs engine integration (M11E-02)";

        internal static TestCaseDescriptor Fixed(string id, string name, Action body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ =>
            {
                body();
                return Task.CompletedTask;
            });
        }

        internal static TestCaseDescriptor Skipped(string id, string name)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: EngineSkip);
        }

        internal static DataTypeCommand Parse(params string[] args)
        {
            return SearchCommandParser.Parse(args);
        }

        internal static T Request<T>(params string[] args) where T : DataTypeRequest
        {
            DataTypeCommand command = Parse(args);
            T? typed = command.Request as T;
            if (typed == null) throw new InvalidOperationException(String.Join(" ", args) + " built " + command.Request.GetType().Name + ", not " + typeof(T).Name);
            return typed;
        }

        internal static string? ErrorOf(params string[] args)
        {
            try
            {
                SearchCommandParser.Parse(args);
                return null;
            }
            catch (CommandException e)
            {
                return e.Message;
            }
        }

        internal static void Error(string expected, params string[] args)
        {
            Check.Equal(expected, ErrorOf(args), String.Join(" ", args));
        }

        internal static void Deferred(string expected, params string[] args)
        {
            SearchRequest request = Request<SearchRequest>(args);
            Check.Equal(expected, request.ArgumentError, String.Join(" ", args) + " (deferred)");
            Check.Throws<CommandException>(() => request.ThrowIfArgumentError(), "ThrowIfArgumentError raises it");
        }

        internal static void Clean(params string[] args)
        {
            SearchRequest request = Request<SearchRequest>(args);
            Check.Equal<string?>(null, request.ArgumentError, String.Join(" ", args) + " parses cleanly");
        }

        internal static string Wire(CommandReply reply, ReplyProtocolEnum protocol)
        {
            return CommandReplyWire.Render(reply, protocol);
        }

        internal static void Wire(string expected, CommandReply reply, ReplyProtocolEnum protocol, string message)
        {
            Check.Equal(expected, Wire(reply, protocol), message + " (" + protocol + ")");
        }

        internal static CommandReply Map<TRequest, TResult>(DataTypeCommand command, TResult result, ReplyProtocolEnum protocol) where TRequest : DataTypeRequest
        {
            DataTypeCommand<TRequest, TResult>? typed = command as DataTypeCommand<TRequest, TResult>;
            if (typed == null) throw new InvalidOperationException(command.Name + " is not DataTypeCommand<" + typeof(TRequest).Name + ", " + typeof(TResult).Name + ">");
            return typed.MapReply(result, protocol);
        }
    }
}

namespace Test.Shared.Suites.Search
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Responses;
    using Touchstone.Core;

    /// <summary>
    /// Shared helpers for T-FTS (the Query Engine through the engines and protocols, M11E).
    /// </summary>
    internal static class FtsKit
    {
        #region Internal-Members

        /// <summary>Suite id.</summary>
        internal const string Suite = "SearchEngine";

        /// <summary>Skip reason without PostgreSQL.</summary>
        internal const string NoDatabase = "PostgreSQL test database unavailable";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// An asynchronous case.
        /// </summary>
        /// <param name="id">Id.</param>
        /// <param name="name">Name.</param>
        /// <param name="body">Body.</param>
        /// <returns>Case.</returns>
        internal static TestCaseDescriptor Async(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, body);
        }

        /// <summary>
        /// A skipped case.
        /// </summary>
        /// <param name="id">Id.</param>
        /// <param name="name">Name.</param>
        /// <param name="reason">Reason.</param>
        /// <returns>Case.</returns>
        internal static TestCaseDescriptor Skipped(string id, string name, string reason)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: reason);
        }

        /// <summary>
        /// Run a command through the parser against an engine; errors come back as error replies.
        /// </summary>
        /// <param name="engine">Engine.</param>
        /// <param name="context">Context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="args">Arguments.</param>
        /// <returns>Wire text.</returns>
        internal static async Task<string> RunAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token, params string[] args)
        {
            CommandReply reply;
            try
            {
                DataTypeCommand command = DataTypeCommandParser.Parse(CommandArguments.FromStrings(args));
                reply = await command.ExecuteAsync(engine, context, token).ConfigureAwait(false);
            }
            catch (CommandException e)
            {
                reply = CommandReply.Error(e.Message);
            }
            return CommandReplyWire.Render(reply, context.ReplyProtocol);
        }

        /// <summary>
        /// Run a command that must not fail.
        /// </summary>
        /// <param name="engine">Engine.</param>
        /// <param name="context">Context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="args">Arguments.</param>
        /// <returns>Wire text.</returns>
        internal static async Task<string> OkAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token, params string[] args)
        {
            string wire = await RunAsync(engine, context, token, args).ConfigureAwait(false);
            Check.False(wire.StartsWith("-", StringComparison.Ordinal), String.Join(" ", args) + " failed: " + wire.TrimEnd());
            return wire;
        }

        /// <summary>
        /// The matching keys of an <c>FT.SEARCH ... NOCONTENT</c> RESP2 reply, in order.
        /// </summary>
        /// <param name="wire">Wire text.</param>
        /// <returns>Keys.</returns>
        internal static List<string> Keys(string wire)
        {
            List<string> keys = new List<string>();
            string[] lines = wire.Split("\r\n");
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].StartsWith("$", StringComparison.Ordinal) && lines[i] != "$-1" && i + 1 < lines.Length)
                {
                    keys.Add(lines[i + 1]);
                    i++;
                }
            }
            return keys;
        }

        /// <summary>
        /// The bulk and simple strings of a RESP2 reply, in order (index names of <c>FT._LIST</c>).
        /// </summary>
        /// <param name="wire">Wire text.</param>
        /// <returns>Items.</returns>
        internal static List<string> Items(string wire)
        {
            List<string> items = new List<string>();
            string[] lines = wire.Split("\r\n");
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length == 0) continue;
                if (line[0] == '$' && line != "$-1" && i + 1 < lines.Length)
                {
                    items.Add(lines[i + 1]);
                    i++;
                }
                else if (line[0] == '+')
                {
                    items.Add(line.Substring(1));
                }
            }
            return items;
        }

        /// <summary>
        /// One scalar field of a RESP2 <c>FT.INFO</c> reply, as text, or null.
        /// </summary>
        /// <param name="wire">Wire text.</param>
        /// <param name="name">Field name.</param>
        /// <returns>Value.</returns>
        internal static string? Info(string wire, string name)
        {
            string[] lines = wire.Split("\r\n");
            for (int i = 0; i + 1 < lines.Length; i++)
            {
                bool key = (lines[i] == "+" + name) || (lines[i] == name && i > 0 && lines[i - 1].StartsWith("$", StringComparison.Ordinal));
                if (!key) continue;
                string v = lines[i + 1];
                if (v.StartsWith(":", StringComparison.Ordinal) || v.StartsWith("+", StringComparison.Ordinal) || v.StartsWith(",", StringComparison.Ordinal)) return v.Substring(1);
                if (v.StartsWith("$", StringComparison.Ordinal) && v != "$-1" && i + 2 < lines.Length) return lines[i + 2];
                return null;
            }
            return null;
        }

        /// <summary>
        /// The cursor id of a RESP2 <c>WITHCURSOR</c> or <c>FT.CURSOR READ</c> reply (its last integer).
        /// </summary>
        /// <param name="wire">Wire text.</param>
        /// <returns>Cursor id.</returns>
        internal static long CursorId(string wire)
        {
            string[] lines = wire.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            string last = lines[lines.Length - 1];
            if (!last.StartsWith(":", StringComparison.Ordinal)) throw new InvalidOperationException("No cursor id in " + wire);
            return Int64.Parse(last.Substring(1), System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// How many times a fragment occurs.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <param name="fragment">Fragment.</param>
        /// <returns>Count.</returns>
        internal static int CountOccurrences(string text, string fragment)
        {
            int n = 0;
            int at = 0;
            while ((at = text.IndexOf(fragment, at, StringComparison.Ordinal)) >= 0)
            {
                n++;
                at += fragment.Length;
            }
            return n;
        }

        /// <summary>
        /// The total of a RESP2 <c>FT.SEARCH</c> reply.
        /// </summary>
        /// <param name="wire">Wire text.</param>
        /// <returns>Total, or -1.</returns>
        internal static long Total(string wire)
        {
            int star = wire.IndexOf("\r\n:", StringComparison.Ordinal);
            if (star < 0) return -1;
            int end = wire.IndexOf("\r\n", star + 3, StringComparison.Ordinal);
            return Int64.Parse(wire.Substring(star + 3, end - star - 3), System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Keys of a NOCONTENT search joined with commas.
        /// </summary>
        /// <param name="engine">Engine.</param>
        /// <param name="context">Context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="index">Index.</param>
        /// <param name="query">Query.</param>
        /// <returns>Keys, sorted, comma separated.</returns>
        internal static async Task<string> FindAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token, string index, string query)
        {
            string wire = await OkAsync(engine, context, token, "FT.SEARCH", index, query, "NOCONTENT", "LIMIT", "0", "10000", "DIALECT", "2").ConfigureAwait(false);
            List<string> keys = Keys(wire);
            keys.Sort(StringComparer.Ordinal);
            return String.Join(",", keys);
        }

        /// <summary>
        /// UTF-8 bytes.
        /// </summary>
        /// <param name="s">Text.</param>
        /// <returns>Bytes.</returns>
        internal static byte[] B(string s)
        {
            return Encoding.UTF8.GetBytes(s);
        }

        /// <summary>
        /// A FLOAT32 vector blob.
        /// </summary>
        /// <param name="values">Components.</param>
        /// <returns>Bytes.</returns>
        internal static byte[] Vec(params float[] values)
        {
            byte[] b = new byte[values.Length * 4];
            for (int i = 0; i < values.Length; i++) BitConverter.GetBytes(values[i]).CopyTo(b, i * 4);
            return b;
        }

        #endregion
    }
}

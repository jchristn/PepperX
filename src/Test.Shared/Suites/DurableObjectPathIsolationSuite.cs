namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using Touchstone.Core;

    /// <summary>
    /// E5.1: whether a whole-object write (the services behind REST, S3, WebSockets, and MCP) on one node can interleave
    /// with a <c>MULTI</c> batch on another. The batch reads a key, waits while the object write runs, then writes what it
    /// read plus a suffix. The outcome must be one that running the two in some order gives.
    /// </summary>
    public static class DurableObjectPathIsolationSuite
    {
        #region Private-Members

        private const string SuiteId = "DurableObjectPathIsolation";
        private const string Missing = "(missing)";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Race("PutOverwrite", "PUT over an existing object", "base", "ext", (n, ct) => PutAsync(n, "k", "ext", false, ct)),
                Race("PutNew", "PUT of a new object", null, "ext", (n, ct) => PutAsync(n, "k", "ext", false, ct)),
                Race("CreateNew", "PUT that may not overwrite, of a new object", null, "ext", (n, ct) => PutAsync(n, "k", "ext", true, ct)),
                Race("Delete", "DELETE", "base", Missing, (n, ct) => n.Stack2.Deletes.DeleteAsync(n.Container.Name, "k", ct)),

                DurableNodePair.Case(SuiteId, "E5.1-Tags", "Tag updates on one node lose no increment made by MULTI on the other", async (n, ct) =>
                {
                    const int increments = 60;
                    Expect(await n.RunAsync(0, ct, "SET", "counter", "0"));
                    using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        int tagged = 0;
                        Task tagging = Task.Run(async () =>
                        {
                            while (!stop.IsCancellationRequested)
                            {
                                UpdateMetadataRequest request = new UpdateMetadataRequest { Tags = new Dictionary<string, string> { ["n"] = tagged.ToString(CultureInfo.InvariantCulture) } };
                                await n.Stack2.Writes.UpdateMetadataAsync(n.Container.Name, "counter", request, ct).ConfigureAwait(false);
                                tagged++;
                            }
                        }, ct);
                        for (int i = 0; i < increments; i++)
                        {
                            await BatchAsync(n, "counter", value => (Int64.Parse(value, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture), null, ct).ConfigureAwait(false);
                        }
                        stop.Cancel();
                        await tagging.ConfigureAwait(false);
                        string? final = await n.GetAsync(0, 0, "counter", ct).ConfigureAwait(false);
                        Check.Equal(increments.ToString(CultureInfo.InvariantCulture), final ?? Missing, increments + " increments committed beside " + tagged + " tag updates; the counter");
                    }
                }),

                DurableNodePair.Case(SuiteId, "E5.1-Sweeper", "The expiry sweeper does not remove a key under a batch whose clock says it is alive", async (n, ct) =>
                {
                    Expect(await n.RunAsync(0, ct, "SET", "k", "base", "PX", "400"));
                    List<string> seen = new List<string>();
                    DataTypeCommand command = Command("k", async (engine, context, token) =>
                    {
                        seen.Add(await ReadAsync(engine, context, "k", token).ConfigureAwait(false));
                        await Task.Delay(600, token).ConfigureAwait(false);
                        await n.Stack2.Sweeper.RunOnceAsync(token).ConfigureAwait(false);
                        seen.Add(await ReadAsync(engine, context, "k", token).ConfigureAwait(false));
                    });
                    await ExecuteAsync(n, command, ct).ConfigureAwait(false);
                    Check.Equal("base,base", String.Join(",", seen), "two reads of one key in one batch");
                    await n.Stack2.Sweeper.RunOnceAsync(ct).ConfigureAwait(false);
                    Check.True(await n.Stack1.Db.Extents.ReadActiveRowAsync(n.Container.Id, "k", ct).ConfigureAwait(false) == null, "the next sweep removes the key");
                })
            };

            return new TestSuiteDescriptor(suiteId: SuiteId, displayName: "Durable: object writes against MULTI (E5.1)", cases: cases);
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// One race. <paramref name="before"/> is the value at the start (null for none) and
        /// <paramref name="written"/> what the key holds after the object write runs alone.
        /// </summary>
        private static TestCaseDescriptor Race(string name, string what, string? before, string written, Func<DurableNodePair, CancellationToken, Task> write)
        {
            return DurableNodePair.Case(SuiteId, "E5.1-" + name, what + " racing a read-modify-write in MULTI is serialized", async (n, ct) =>
            {
                if (before != null) Expect(await n.RunAsync(0, ct, "SET", "k", before));
                string start = before ?? Missing;
                Task? outside = null;
                bool inside = false;
                string read = await BatchAsync(n, "k", value => value + "+batch", async token =>
                {
                    outside = Task.Run(() => write(n, ct), ct);
                    Task first = await Task.WhenAny(outside, Task.Delay(1500, token)).ConfigureAwait(false);
                    inside = ReferenceEquals(first, outside) && outside.IsCompletedSuccessfully;
                }, ct).ConfigureAwait(false);

                bool refused = false;
                try
                {
                    await outside!.ConfigureAwait(false);
                }
                catch (ObjectAlreadyExistsException)
                {
                    refused = true;
                }

                string final = await n.GetAsync(0, 0, "k", ct).ConfigureAwait(false) ?? Missing;
                // The batch first: the object write then sees the batch's value (and is refused when it may not overwrite).
                bool batchFirst = read == start && final == (refused ? start + "+batch" : written);
                bool writeFirst = read == written && final == written + "+batch" && !refused;
                Check.True(batchFirst || writeFirst,
                    "LOST UPDATE: the batch read '" + read + "', the object write " + (inside ? "committed while the batch was open" : "committed after it") +
                    (refused ? " (refused)" : "") + ", and the key ends as '" + final + "', which neither order gives");
            });
        }

        private static async Task PutAsync(DurableNodePair n, string key, string value, bool noOverwrite, CancellationToken token)
        {
            using (MemoryStream body = new MemoryStream(Encoding.UTF8.GetBytes(value)))
            {
                await n.Stack2.Writes.WriteAsync(n.Container.Name, key, body, "text/plain", null, null, null, noOverwrite, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read a key, pause, and write a value made from what was read, in one MULTI batch on node 1. Returns what it read.
        /// </summary>
        private static async Task<string> BatchAsync(DurableNodePair n, string key, Func<string, string> next, Func<CancellationToken, Task>? pause, CancellationToken token)
        {
            string read = Missing;
            DataTypeCommand command = Command(key, async (engine, context, ct) =>
            {
                read = await ReadAsync(engine, context, key, ct).ConfigureAwait(false);
                if (pause != null) await pause(ct).ConfigureAwait(false);
                await DataTypeCommandParser.Parse(new string[] { "SET", key, next(read) }).ExecuteAsync(engine, context, ct).ConfigureAwait(false);
            });
            await ExecuteAsync(n, command, token).ConfigureAwait(false);
            return read;
        }

        private static async Task ExecuteAsync(DurableNodePair n, DataTypeCommand command, CancellationToken token)
        {
            DataTypeTransactionRequest request = new DataTypeTransactionRequest();
            request.Entries.Add(new DataTypeTransactionEntry(n.Context(), command));
            DataTypeTransactionResult result = await n.Engine1.TransactionExecuteAsync(n.Context(), request, token).ConfigureAwait(false);
            Check.True(result.Executed && !result.Replies[0].IsError, "the batch ran");
        }

        private static async Task<string> ReadAsync(IDataTypeEngine engine, DataTypeContext context, string key, CancellationToken token)
        {
            CommandReply reply = await DataTypeCommandParser.Parse(new string[] { "GET", key }).ExecuteAsync(engine, context, token).ConfigureAwait(false);
            return reply.IsNull ? Missing : Encoding.UTF8.GetString(reply.Bytes!);
        }

        /// <summary>
        /// A command that runs other commands, as a script does.
        /// </summary>
        private static DataTypeCommand Command(string key, Func<IDataTypeEngine, DataTypeContext, CancellationToken, Task> body)
        {
            DataTypeCommandSpec spec = DataTypeCommandParser.Parse(new string[] { "SET", "k", "v" }).Spec;
            return new DataTypeCommand<KeysRequest, OkResult>(spec, new KeysRequest { Keys = new List<string> { key } },
                async (engine, context, request, token) =>
                {
                    await body(engine, context, token).ConfigureAwait(false);
                    return new OkResult();
                },
                (request, result, protocol) => CommandReply.Ok);
        }

        private static void Expect(string wire)
        {
            Check.False(wire.StartsWith("-", StringComparison.Ordinal), "unexpected error reply: " + wire.TrimEnd());
        }

        #endregion
    }
}

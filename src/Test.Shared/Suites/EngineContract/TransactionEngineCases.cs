namespace Test.Shared.Suites.EngineContract
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// T-ENG case for <see cref="IDataTypeTransactionEngine"/>: the transaction hook runs parsed queues with
    /// watches, so it is called directly; the expected replies are Redis's <c>EXEC</c> semantics, written by hand.
    /// </summary>
    internal static class TransactionEngineCases
    {
        #region Public-Members

        /// <summary>Why the transaction case is engine-only.</summary>
        internal const string Reason = "TransactionExecuteAsync takes a parsed queue and engine watches, not a command; expectations follow Redis MULTI/EXEC/WATCH and are written by hand";

        #endregion

        #region Public-Methods

        internal static void Add(List<EngineCase> cases)
        {
            EngineCase tx = new EngineCase("T-ENG-139", "TransactionExecuteAsync", "runs every entry in order with runtime errors as replies in place, aborts on a changed watch, and spans databases", Reason);
            tx.TypedBody = RunAsync;
            cases.Add(tx);
        }

        #endregion

        #region Private-Methods

        private static async Task RunAsync(IDataTypeEngine e, DataTypeContext c, CancellationToken t)
        {
            string p = "teng:139:";
            string k = p + "k";

            DataTypeTransactionResult r1 = await Execute(e, c, t, null, Entry(c, "SET", k, "1"), Entry(c, "INCR", k), Entry(c, "LPUSH", k, "x"), Entry(c, "GET", k), Entry(c, "BLPOP", p + "empty", "0")).ConfigureAwait(false);
            Check.True(r1.Executed, "executed without watches");
            Check.Equal(5, r1.Replies.Count, "one reply per entry");
            Check.Equal("+OK\\r\\n", Wire(r1.Replies[0]), "SET");
            Check.Equal(":2\\r\\n", Wire(r1.Replies[1]), "INCR");
            Check.Equal("-WRONGTYPE Operation against a key holding the wrong kind of value\\r\\n", Wire(r1.Replies[2]), "a runtime error is a reply in place");
            Check.Equal("$1\\r\\n2\\r\\n", Wire(r1.Replies[3]), "later entries still run");
            Check.Equal("_\\r\\n", Wire(r1.Replies[4]), "a blocking command runs as its non-blocking try");

            KeyVersionResult before = await e.ValueVersionAsync(c, new KeyRequest { Key = k }, t).ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, "+OK\r\n", t, "SET", k, "9").ConfigureAwait(false);
            DataTypeTransactionResult r2 = await Execute(e, c, t, new DataTypeWatch(c.Container, k, before), Entry(c, "SET", k, "100")).ConfigureAwait(false);
            Check.False(r2.Executed, "a changed watch aborts");
            Check.Equal(0, r2.Replies.Count, "no replies when not executed");
            await EngineScript.ExpectAsync(e, c, "$1\r\n9\r\n", t, "GET", k).ConfigureAwait(false);

            KeyVersionResult current = await e.ValueVersionAsync(c, new KeyRequest { Key = k }, t).ConfigureAwait(false);
            DataTypeTransactionResult r3 = await Execute(e, c, t, new DataTypeWatch(c.Container, k, current), Entry(c, "SET", k, "100")).ConfigureAwait(false);
            Check.True(r3.Executed, "an unchanged watch executes");
            await EngineScript.ExpectAsync(e, c, "$3\r\n100\r\n", t, "GET", k).ConfigureAwait(false);

            string m = p + "m";
            KeyVersionResult missing = await e.ValueVersionAsync(c, new KeyRequest { Key = m }, t).ConfigureAwait(false);
            DataTypeTransactionResult r4 = await Execute(e, c, t, new DataTypeWatch(c.Container, m, missing), Entry(c, "INCR", k)).ConfigureAwait(false);
            Check.True(r4.Executed, "a watched key that stays missing executes");
            await EngineScript.ExpectAsync(e, c, "+OK\r\n", t, "SET", m, "now").ConfigureAwait(false);
            DataTypeTransactionResult r5 = await Execute(e, c, t, new DataTypeWatch(c.Container, m, missing), Entry(c, "INCR", k)).ConfigureAwait(false);
            Check.False(r5.Executed, "a watched key that was created aborts");
            await EngineScript.ExpectAsync(e, c, "$3\r\n101\r\n", t, "GET", k).ConfigureAwait(false);

            DataTypeContext db1 = c.Clone(ContractContainerResolver.Container(1));
            DataTypeTransactionResult r6 = await Execute(e, c, t, null, Entry(db1, "SET", p + "d", "one"), Entry(c, "SET", p + "d", "zero")).ConfigureAwait(false);
            Check.True(r6.Executed, "entries in two databases");
            await EngineScript.ExpectAsync(e, db1, "$3\r\none\r\n", t, "GET", p + "d").ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, "$4\r\nzero\r\n", t, "GET", p + "d").ConfigureAwait(false);
        }

        private static DataTypeTransactionEntry Entry(DataTypeContext context, params string[] args)
        {
            return new DataTypeTransactionEntry(context, DataTypeCommandParser.Parse(args));
        }

        private static Task<DataTypeTransactionResult> Execute(IDataTypeEngine e, DataTypeContext c, CancellationToken t, DataTypeWatch? watch, params DataTypeTransactionEntry[] entries)
        {
            DataTypeTransactionRequest request = new DataTypeTransactionRequest();
            request.Entries.AddRange(entries);
            if (watch != null) request.Watches.Add(watch);
            return e.TransactionExecuteAsync(c, request, t);
        }

        private static string Wire(CommandReply reply)
        {
            return CommandReplyWire.Escape(CommandReplyWire.Render(reply, ReplyProtocolEnum.Resp3));
        }

        #endregion
    }
}

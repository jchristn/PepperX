namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Scripting;
    using PepperX.Core.Scripting.Host;
    using PepperX.Core.Storage;
    using Touchstone.Core;

    /// <summary>
    /// E5: scripts in Durable mode, driven by C# delegates on two nodes. What a script writes is committed or undone as a
    /// whole, an abort cannot be caught, and scripts that lock keys in opposite orders lose no update.
    /// </summary>
    public static class DurableScriptSuite
    {
        #region Private-Members

        private const string SuiteId = "DurableScript";
        private const string Conflict = "ERR the script could not run because of conflicting transactions; retry";
        private const long ScriptLockId = 0x5065707065725853;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            AddAttempts(cases);
            AddErrors(cases);
            AddVisibility(cases);
            AddCost(cases);
            AddSpeed(cases);
            AddSweeps(cases);
            AddTrips(cases);
            AddPrepared(cases);
            AddDatabases(cases);
            AddMulti(cases);
            return new TestSuiteDescriptor(suiteId: SuiteId, displayName: "Durable: scripts (E5)", cases: cases);
        }

        #endregion

        #region Private-Methods-Attempts

        private static void AddAttempts(List<TestCaseDescriptor> cases)
        {
            cases.Add(DurableNodePair.Case(SuiteId, "E5.3-OppositeOrder", "Scripts taking undeclared keys in opposite orders on two nodes lose no update", async (n, ct) =>
            {
                const int rounds = 6;
                int retried = 0;
                for (int round = 0; round < rounds; round++)
                {
                    // Both hold their first key before either asks for its second, so the first attempts deadlock.
                    using (Barrier both = new Barrier(2))
                    {
                        Task<ScriptExecutionResult> forward = Task.Run(() => RunAsync(n, 0, ct, (s, t) => AddBothAsync(s, "a", "b", both, t)), ct);
                        Task<ScriptExecutionResult> backward = Task.Run(() => RunAsync(n, 1, ct, (s, t) => AddBothAsync(s, "b", "a", both, t)), ct);
                        retried += (await forward).Attempts + (await backward).Attempts - 2;
                    }
                }
                Check.Equal((rounds * 2).ToString(CultureInfo.InvariantCulture), await n.GetAsync(0, 0, "a", ct), "a after every script");
                Check.Equal((rounds * 2).ToString(CultureInfo.InvariantCulture), await n.GetAsync(1, 0, "b", ct), "b after every script");
                Check.True(retried >= rounds, "every round deadlocked once: " + retried + " retries");
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E5.3-Stress", "Many scripts over shuffled undeclared keys, beside MULTI and plain commands, lose no update", async (n, ct) =>
            {
                long[] expected = new long[4];
                int conflicts = 0;
                List<Task> workers = new List<Task>();
                for (int w = 0; w < 8; w++)
                {
                    int worker = w;
                    workers.Add(Task.Run(async () =>
                    {
                        Random random = new Random(worker);
                        for (int i = 0; i < 12; i++)
                        {
                            int x = random.Next(4);
                            int y = (x + 1 + random.Next(3)) % 4;
                            if (i % 4 == 3)
                            {
                                Ok(await n.RunAsync(worker, ct, "INCR", "k" + x).ConfigureAwait(false));
                                Interlocked.Increment(ref expected[x]);
                                continue;
                            }
                            try
                            {
                                await RunAsync(n, worker, ct, (s, t) => AddBothAsync(s, "k" + x, "k" + y, null, t)).ConfigureAwait(false);
                                Interlocked.Increment(ref expected[x]);
                                Interlocked.Increment(ref expected[y]);
                            }
                            catch (CommandException ex) when (ex.Message == Conflict)
                            {
                                Interlocked.Increment(ref conflicts);
                            }
                        }
                    }, ct));
                }
                await Task.WhenAll(workers);
                for (int k = 0; k < 4; k++)
                {
                    Check.Equal(expected[k].ToString(CultureInfo.InvariantCulture), await n.GetAsync(k, 0, "k" + k, ct), "k" + k + " holds every increment that was acknowledged (" + conflicts + " conflicts)");
                }
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E5.3-OtherKeysEachTime", "Scripts that find other keys on each attempt, as the workers of a job queue do, all succeed on two nodes", async (n, ct) =>
            {
                // A retry cannot lock up front what it has not seen, so only giving way keeps these scripts from deadlocking again.
                const int workers = 12;
                const int rounds = 10;
                int conflicts = 0;
                long calls = 0;
                await Task.WhenAll(Enumerable.Range(0, workers).Select(worker => Task.Run(async () =>
                {
                    Random random = new Random(worker);
                    for (int i = 0; i < rounds; i++)
                    {
                        try
                        {
                            await RunAsync(n, worker, ct, async (s, t) =>
                            {
                                int[] order = Enumerable.Range(0, 6).ToArray();
                                random.Shuffle(order);
                                for (int k = 0; k < 3; k++) await AddOneAsync(s, "k" + order[k], t);
                                return CommandReply.Ok;
                            }).ConfigureAwait(false);
                            Interlocked.Increment(ref calls);
                        }
                        catch (CommandException ex) when (ex.Message == Conflict)
                        {
                            Interlocked.Increment(ref conflicts);
                        }
                    }
                }, ct)));
                long sum = 0;
                for (int k = 0; k < 6; k++) sum += Int64.Parse(await n.GetAsync(k, 0, "k" + k, ct) ?? "0", CultureInfo.InvariantCulture);
                Check.Equal(calls * 3, sum, "increments");
                Check.Equal(0, conflicts, "scripts that ran out of attempts, of " + (workers * rounds));
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E5.3-RecordedLocks", "A retry holds every lock the attempt before it used, under a new clock", async (n, ct) =>
            {
                List<DateTime> clocks = new List<DateTime>();
                bool held = false;
                ScriptExecutionResult result = await RunAsync(n, 0, ct, async (s, t) =>
                {
                    clocks.Add(s.Context.NowUtc!.Value);
                    if (s.Attempt == 0)
                    {
                        await s.ExecuteAsync(Parse("SET", "undeclared", "lost"), t);
                        await Task.Delay(5, t);
                        await s.ExecuteAsync(Failing(() => new ConcurrentModificationException("injected")), t);
                    }
                    held = await GrantedAsync(n, KeyLockOrder.LockId(n.Container.Id, "undeclared"), t) == 1;
                    return await s.ExecuteAsync(Parse("EXISTS", "undeclared"), t);
                }, "declared");
                Check.True(held, "the undeclared key was locked before the second run named it");
                Check.Equal(2, result.Attempts, "attempts");
                Check.Equal(0L, result.Reply.Integer, "the first run left nothing");
                Check.True(clocks[1] > clocks[0], "the clock was read again");
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E5.3-Exhausted", "The last attempt takes the script lock, and running out of attempts answers the conflict error", async (n, ct) =>
            {
                List<long> scriptLocks = new List<long>();
                CommandException? thrown = null;
                try
                {
                    await RunAsync(n, 0, ct, async (s, t) =>
                    {
                        // In this script's own session: another run on the same database may hold it too.
                        scriptLocks.Add(Convert.ToInt64(await DurableTestHelper.ScalarAsync(n.Stack1.Db,
                            "SELECT count(*) FROM pg_locks s JOIN pg_locks k ON k.pid = s.pid WHERE s.locktype = 'advisory' AND s.granted AND ((s.classid::bigint << 32) | s.objid::bigint) = @p0 " +
                            "AND k.locktype = 'advisory' AND k.granted AND ((k.classid::bigint << 32) | k.objid::bigint) = @p1;",
                            t, ScriptLockId, KeyLockOrder.LockId(n.Container.Id, "declared")), CultureInfo.InvariantCulture));
                        await s.ExecuteAsync(Parse("SET", "k", "v"), t);
                        try
                        {
                            await s.ExecuteAsync(Failing(() => new ConcurrentModificationException("injected")), t);
                        }
                        catch (Exception)
                        {
                            // A script that swallows it must not commit.
                        }
                        return CommandReply.Ok;
                    }, "declared");
                }
                catch (CommandException ex)
                {
                    thrown = ex;
                }
                Check.Equal(Conflict, thrown?.Message ?? "(nothing)", "reply");
                Check.Equal("0,0,0,1", String.Join(",", scriptLocks), "who held the script lock");
                Check.Equal(null, await n.GetAsync(1, 0, "k", ct), "nothing was written");
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E5.3-MixedConflicts", "Lost locks do not use up a script's attempts after other conflicts, and all attempts together are limited", async (n, ct) =>
            {
                // L is a lost lock, C another conflict. Each stands for one attempt that fails.
                foreach (string plan in new string[] { "LLLC", "LLLCCC", "CCCL", "CLCLCLLLLLLLL", "LLLCCCC", "CCCC", "LLLLLLLLLLLCCC" })
                {
                    int runs = 0;
                    bool succeeds = plan.Count(c => c == 'C') < 4 && plan.Length < 14;
                    string outcome = "ok";
                    try
                    {
                        await RunAsync(n, 0, ct, async (s, t) =>
                        {
                            runs++;
                            await s.ExecuteAsync(Parse("SET", "k", plan), t);
                            if (s.Attempt >= plan.Length) return CommandReply.Ok;
                            throw s.Abort(plan[s.Attempt] == 'L' ? new PostgresException("injected", "ERROR", "ERROR", "40P01") : new ConcurrentModificationException("injected"));
                        });
                    }
                    catch (CommandException ex)
                    {
                        outcome = ex.Message;
                    }
                    Check.Equal(succeeds ? "ok" : Conflict, outcome, plan + " after " + runs + " runs");
                    Check.Equal(plan.Length + (succeeds ? 1 : 0), runs, plan + ", runs");
                }
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E5.3-LastAttempt", "A script under the script lock does not lose to a script, MSET, or MULTI that holds what it wants and waits for what it has", async (n, ct) =>
            {
                string[] keys = new string[] { "a", "b" }.OrderBy(k => KeyLockOrder.LockId(n.Container.Id, k)).ToArray();
                string low = keys[0];
                string high = keys[1];
                // PostgreSQL checks a waiting session for a deadlock once, after a second. After 1,400 ms the other one is not checked again.
                foreach (int waited in new int[] { 100, 1400 })
                foreach (string other in new string[] { "script", "MSET", "MULTI" })
                {
                    TaskCompletionSource lastHolds = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    Stopwatch clock = new Stopwatch();
                    Task<ScriptExecutionResult> last = RunAsync(n, 0, ct, async (s, t) =>
                    {
                        if (s.Attempt < 3) throw s.Abort(new ConcurrentModificationException("injected"));
                        await s.ExecuteAsync(Parse("INCR", high), t);
                        lastHolds.TrySetResult();
                        if (s.Attempt == 3)
                        {
                            await UntilAsync(async () => await n.WaitersAsync(KeyLockOrder.LockId(n.Container.Id, high), t) == 1, "the other one waits", t);
                            await Task.Delay(waited, t);
                            clock.Start();
                        }
                        await s.ExecuteAsync(Parse("INCR", low), t);
                        return CommandReply.Ok;
                    });
                    await lastHolds.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
                    Task against;
                    if (other == "script") against = RunAsync(n, 1, ct, (s, t) => AddBothAsync(s, low, high, null, t));
                    else if (other == "MSET") against = n.RunAsync(1, ct, "MSET", low, "1", high, "1");
                    else
                    {
                        DataTypeTransactionRequest batch = new DataTypeTransactionRequest();
                        batch.Entries.Add(new DataTypeTransactionEntry(n.Context(), Parse("SET", low, "1")));
                        batch.Entries.Add(new DataTypeTransactionEntry(n.Context(), Parse("SET", high, "1")));
                        against = n.Engine2.TransactionExecuteAsync(n.Context(), batch, ct);
                    }
                    string outcome = "ok";
                    try
                    {
                        await last;
                    }
                    catch (CommandException ex)
                    {
                        outcome = ex.Message;
                    }
                    clock.Stop();
                    Check.Equal("ok", outcome, "against " + other + " that has waited for " + waited + " ms");
                    Check.True(clock.Elapsed < TimeSpan.FromMilliseconds(800), "against " + other + ": it took " + clock.Elapsed.TotalMilliseconds + " ms more, as long as PostgreSQL needs to find a deadlock");
                    await against;
                }
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E5.3-ReleasedLock", "A lock released with a failed command's savepoint is taken again", async (n, ct) =>
            {
                foreach (string key in new string[] { "source", "linked", "third" }) Ok(await n.RunAsync(0, ct, "TS.CREATE", key));
                Ok(await n.RunAsync(0, ct, "TS.CREATERULE", "source", "linked", "AGGREGATION", "avg", "1000"));
                long id = KeyLockOrder.LockId(n.Container.Id, "linked");
                long between = 0;
                long after = 0;
                await RunAsync(n, 0, ct, async (s, t) =>
                {
                    // The command finds the linked key, and locks it, only once it runs, after its savepoint.
                    await ExpectErrorAsync(() => s.ExecuteAsync(Parse("TS.DELETERULE", "source", "third"), t), "");
                    between = await GrantedAsync(n, id, t);
                    await s.ExecuteAsync(Parse("EXISTS", "linked"), t);
                    after = await GrantedAsync(n, id, t);
                    return CommandReply.Ok;
                });
                Check.Equal(0L, between, "undoing the command released the lock");
                Check.Equal(1L, after, "the key a later command reads is locked");
            }));
        }

        #endregion

        #region Private-Methods-Errors

        private static Task<string> FoundAsync(DurableNodePair n, CancellationToken token)
        {
            // Not under the budget of the caller.
            using (ExecutionContext.SuppressFlow())
            {
                return Task.Run(() => n.RunAsync(1, token, "FT.SEARCH", "ix", "word", "LIMIT", "0", "0"), token);
            }
        }

        private static void AddErrors(List<TestCaseDescriptor> cases)
        {
            cases.Add(DurableNodePair.Case(SuiteId, "E5.4-CanceledIndex", "FT.CREATE that is cancelled leaves no index behind on any node", async (n, ct) =>
            {
                for (int i = 0; i < 300; i++) Ok(await n.RunAsync(0, ct, "HSET", "d" + i.ToString(CultureInfo.InvariantCulture), "t", "word " + new string('x', 2000)));
                int canceled = 0;
                for (int delay = 1; delay <= 40; delay += 3)
                {
                    using (CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        Task<string> create = n.RunAsync(0, cancel.Token, "FT.CREATE", "ix", "PREFIX", "1", "d", "SCHEMA", "t", "TEXT");
                        cancel.CancelAfter(delay);
                        try
                        {
                            await create.ConfigureAwait(false);
                            Ok(await n.RunAsync(0, ct, "FT.DROPINDEX", "ix"));
                        }
                        catch (Exception e) when (e is OperationCanceledException || e.InnerException is OperationCanceledException)
                        {
                            canceled++;
                        }
                    }
                    long left = Convert.ToInt64(await DurableTestHelper.ScalarAsync(n.Stack1.Db, "SELECT count(*) FROM search_indexes WHERE container_id = @p0;", ct, n.Container.Id), CultureInfo.InvariantCulture);
                    Check.Equal(0L, left, "stored indexes after a stop at " + delay.ToString(CultureInfo.InvariantCulture) + " ms");
                }
                Check.True(canceled > 0, "some were cancelled");
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E5.4-BackgroundLoad", "An index that a script loads in the background is not under the limits of the script", async (n, ct) =>
            {
                for (int i = 0; i < 600; i++) Ok(await n.RunAsync(0, ct, "JSON.SET", "d" + i.ToString(CultureInfo.InvariantCulture), "$", "{\"t\":\"word " + new string('x', 5000) + "\"}"));
                Ok(await n.RunAsync(0, ct, "FT.CREATE", "ix", "ON", "JSON", "PREFIX", "1", "d", "SCHEMA", "$.t", "AS", "t", "TEXT"));
                n.Engine(1).SearchOps.SynchronousBuildThreshold = 5;
                StoppingBudget budget = new StoppingBudget(100, null);
                budget.Enter();
                try
                {
                    Ok(await n.RunAsync(1, ct, "FT.SEARCH", "ix", "word", "LIMIT", "0", "0"));
                    Check.True(await TestWait.UntilAsync(async () => (await FoundAsync(n, ct)).Contains("\r\n:600\r\n", StringComparison.Ordinal), ct), "all documents are found: " + await FoundAsync(n, ct));
                    Check.True(budget.Places < 100, "the load counted toward the script, places " + budget.Places.ToString(CultureInfo.InvariantCulture));
                }
                finally
                {
                    budget.Leave();
                }
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E5.4-ScriptError", "A script error keeps earlier writes; a failed command keeps none of its own", async (n, ct) =>
            {
                Ok(await n.RunAsync(0, ct, "RPUSH", "list", "x"));
                int messages = 0;
                ScriptExecutionResult caught = await RunAsync(n, 0, ct, async (s, t) =>
                {
                    await s.ExecuteAsync(Parse("SET", "a", "1"), t);
                    await ExpectErrorAsync(() => s.ExecuteAsync(Parse("INCR", "list"), t), "WRONGTYPE");
                    await ExpectErrorAsync(() => s.ExecuteAsync(Parse("GET", "list"), t), "WRONGTYPE");
                    return await s.ExecuteAsync(Parse("SET", "b", "2"), t);
                });
                Check.True(!caught.RaisedError && !caught.Reply.IsError && caught.Commands == 4, "the script went on after two failed commands");
                ScriptExecutionResult raised = await RunAsync(n, 0, ct, async (s, t) =>
                {
                    await s.AfterCommitAsync(() =>
                    {
                        messages++;
                        return Task.CompletedTask;
                    });
                    await s.ExecuteAsync(Parse("SET", "a", "3"), t);
                    await s.ExecuteAsync(Parse("INCR", "list"), t);
                    return CommandReply.Ok;
                });
                Check.True(raised.RaisedError && raised.Reply.IsError, "the error is the reply");
                Check.Equal("3", await n.GetAsync(1, 0, "a", ct), "the write before the error");
                Check.Equal("2", await n.GetAsync(1, 0, "b", ct), "the write after a caught error");
                Check.Equal(1, messages, "messages sent");
                await AccountingAsync(n, ct);
                Check.Equal("*1\r\n$1\r\nx\r\n", await n.RunAsync(1, ct, "LRANGE", "list", "0", "-1"), "the list");
            }));

            string[] faults = new string[] { "Kill", "Limit", "Postgres", "Storage", "HostBug", "Commit" };
            foreach (string name in faults)
            {
                string fault = name;
                cases.Add(DurableNodePair.Case(SuiteId, "E5.4-NothingLeft-" + fault, "After a failure (" + fault + ") the body cannot catch, no write, event, message, file, or cached value is left", async (n, ct) =>
                {
                    Ok(await n.RunAsync(0, ct, "SET", "old", "before"));
                    Ok(await n.RunAsync(0, ct, "HSET", "hash", "f", "before"));
                    Ok(await n.RunAsync(0, ct, "SET", "fails", "soon"));
                    List<string> files = Files(n.Root);
                    long rows = await RowsAsync(n, ct);
                    int events = 0;
                    int messages = 0;
                    int survived = 0;
                    Exception? thrown = null;
                    Action<ObjectEvent> observer = _ => Interlocked.Increment(ref events);
                    using (CancellationTokenSource kill = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        n.Stack1.Events.AddObserver(observer);
                        if (fault == "Commit") n.Engine1.BeforeCommitHook = (connection, token) => throw new IOException("injected");
                        try
                        {
                            await RunAsync(n, 0, kill.Token, async (s, t) =>
                            {
                                await s.AfterCommitAsync(() =>
                                {
                                    messages++;
                                    return Task.CompletedTask;
                                });
                                await s.ExecuteAsync(Parse("SET", "old", "after"), t);
                                await s.ExecuteAsync(Parse("SET", "new", "after"), t);
                                // Writes the staged file and a file beside it at once.
                                await s.ExecuteAsync(Parse("EXPIRE", "new", "1000"), t);
                                await s.ExecuteAsync(Parse("HSET", "hash", "f", "after"), t);
                                await s.ExecuteAsync(Parse("RPUSH", "list", "after"), t);
                                // Changes a file beside a committed object, at the commit.
                                if (fault != "Commit") await s.ExecuteAsync(Parse("EXPIRE", "fails", "1000"), t);
                                try
                                {
                                    await FailAsync(n, s, fault, kill, t);
                                }
                                catch (Exception)
                                {
                                    // What a careless pcall would do.
                                }
                                for (int i = 0; i < 3 && fault != "Commit"; i++)
                                {
                                    try
                                    {
                                        await s.ExecuteAsync(Parse("SET", "new", "again"), CancellationToken.None);
                                        survived++;
                                    }
                                    catch (ScriptAbortedException)
                                    {
                                    }
                                }
                                return CommandReply.Ok;
                            });
                        }
                        catch (Exception ex)
                        {
                            thrown = ex;
                        }
                        finally
                        {
                            n.Engine1.BeforeCommitHook = null;
                            n.Stack1.Events.RemoveObserver(observer);
                        }
                    }
                    Check.True(thrown != null, "the script failed");
                    if (fault == "Kill") Check.True(thrown is OperationCanceledException, "a kill is a cancellation: " + thrown);
                    if (fault == "Limit") Check.Equal("ERR limit", thrown!.Message, "the host's reason");
                    if (fault == "Postgres") Check.True(thrown is Npgsql.NpgsqlException, "the PostgreSQL error as it was: " + thrown);
                    if (fault == "Storage" || fault == "Commit") Check.True(thrown is IOException, "the storage error as it was: " + thrown);
                    Check.Equal(0, survived, "commands that ran after the failure");
                    Check.Equal(0, events, "events");
                    Check.Equal(0, messages, "messages");
                    Check.Equal(String.Join("\n", files), String.Join("\n", Files(n.Root)), "files under the storage root");
                    Check.Equal(rows, await RowsAsync(n, ct), "extent rows in any state");
                    for (int node = 0; node < 2; node++)
                    {
                        Check.Equal("before", await n.GetAsync(node, 0, "old", ct), "the overwritten string on node " + node);
                        Check.Equal(null, await n.GetAsync(node, 0, "new", ct), "the new string on node " + node);
                        Check.Equal("$6\r\nbefore\r\n", await n.RunAsync(node, ct, "HGET", "hash", "f"), "the hash on node " + node);
                        Check.Equal(":-1\r\n", await n.RunAsync(node, ct, "TTL", "fails"), "the expiry on node " + node);
                    }
                }, true));
            }

            cases.Add(DurableNodePair.Case(SuiteId, "E5.4-KillWaiting", "A script waiting for a lock can be killed, and leaves the queue", async (n, ct) =>
            {
                TaskCompletionSource holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<ScriptExecutionResult> holder = RunAsync(n, 0, ct, async (s, t) =>
                {
                    await s.ExecuteAsync(Parse("SET", "k", "holder"), t);
                    holding.TrySetResult();
                    await release.Task.WaitAsync(TimeSpan.FromSeconds(30), t);
                    return CommandReply.Ok;
                });
                await holding.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
                try
                {
                    foreach (string declared in new string[] { "k", "other" })
                    {
                        using (CancellationTokenSource kill = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            Task<ScriptExecutionResult> waiting = RunAsync(n, 1, kill.Token, async (s, t) =>
                            {
                                await s.ExecuteAsync(Parse("SET", "mine", "x"), t);
                                return await s.ExecuteAsync(Parse("GET", "k"), t);
                            }, declared);
                            long id = KeyLockOrder.LockId(n.Container.Id, "k");
                            await UntilAsync(async () => await n.WaitersAsync(id, ct) == 1, "the script waits for the key", ct);
                            kill.Cancel();
                            await Check.ThrowsAsync<OperationCanceledException>(() => waiting, "the kill ends the wait");
                            await UntilAsync(async () => await n.WaitersAsync(id, ct) == 0, "no waiter is left", ct);
                        }
                    }
                }
                finally
                {
                    release.TrySetResult();
                }
                await holder;
                Check.Equal(null, await n.GetAsync(1, 0, "mine", ct), "the killed script's write");
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E5.4-Misuse", "Commands at once, or after the end, are refused", async (n, ct) =>
            {
                IScriptSession? kept = null;
                await Check.ThrowsAsync<InvalidOperationException>(() => RunAsync(n, 0, ct, async (s, t) =>
                {
                    Task<CommandReply> first = s.ExecuteAsync(Waiting(200), t);
                    try
                    {
                        await s.ExecuteAsync(Parse("SET", "k", "v"), t);
                    }
                    catch (ScriptAbortedException)
                    {
                    }
                    await first;
                    return CommandReply.Ok;
                }), "two commands at once");
                await RunAsync(n, 0, ct, (s, t) =>
                {
                    kept = s;
                    return Task.FromResult(CommandReply.Ok);
                });
                await Check.ThrowsAsync<InvalidOperationException>(() => kept!.ExecuteAsync(Parse("SET", "k", "v"), ct), "a command after the end");
                Check.Equal(null, await n.GetAsync(0, 0, "k", ct), "nothing was written");
            }));
        }

        private static async Task FailAsync(DurableNodePair n, IScriptSession s, string fault, CancellationTokenSource kill, CancellationToken token)
        {
            switch (fault)
            {
                case "Kill":
                    kill.Cancel();
                    await s.ExecuteAsync(Parse("GET", "old"), token);
                    break;
                case "Limit":
                    throw s.Abort(new CommandException("ERR limit"));
                case "Postgres":
                    // End the script's own session, found by a lock it holds.
                    await DurableTestHelper.ScalarAsync(n.Stack1.Db,
                        "SELECT pg_terminate_backend(pid) FROM pg_locks WHERE locktype = 'advisory' AND granted AND ((classid::bigint << 32) | objid::bigint) = @p0;",
                        CancellationToken.None, KeyLockOrder.LockId(n.Container.Id, "new"));
                    await s.ExecuteAsync(Parse("GET", "old"), token);
                    break;
                case "Storage":
                    await s.ExecuteAsync(Failing(() => new IOException("injected")), token);
                    break;
                case "HostBug":
                    await s.ExecuteAsync(Failing(() => new NullReferenceException("injected")), token);
                    break;
            }
        }

        #endregion

        #region Private-Methods-Visibility

        private static void AddVisibility(List<TestCaseDescriptor> cases)
        {
            cases.Add(DurableNodePair.Case(SuiteId, "E5.5-StagedReads", "A script reads its own writes; nobody else does until it commits", async (n, ct) =>
            {
                Ok(await n.RunAsync(0, ct, "SET", "k", "old"));
                StringBuilder seen = new StringBuilder();
                string outside = "";
                await RunAsync(n, 0, ct, async (s, t) =>
                {
                    foreach (string line in new string[] { "GET k", "SET k one", "GET k", "APPEND k two", "GET k", "STRLEN k", "DEL k", "GET k", "SET k three", "RENAME k r", "GET r", "EXISTS k r", "COPY r k", "GETRANGE k 0 1", "MGET k r k" })
                    {
                        CommandReply reply = await s.ExecuteAsync(Parse(line.Split(' ')), t);
                        if (!line.StartsWith("SET", StringComparison.Ordinal)) seen.Append(Text(reply)).Append(' ');
                    }
                    // The object path on both nodes, which fills the read caches, while the new value is staged.
                    outside = await ObjectAsync(n.Stack1, n, "k", t) + "," + await ObjectAsync(n.Stack2, n, "k", t) + "," + await ObjectAsync(n.Stack1, n, "r", t);
                    return CommandReply.Ok;
                });
                Check.Equal("old one 6 onetwo 6 1 (nil) OK three 1 1 th [three three three] ", seen.ToString(), "what the script read");
                Check.Equal("old,old,(missing)", outside, "what others read meanwhile");
                for (int node = 0; node < 2; node++)
                {
                    Check.Equal("three", await n.GetAsync(node, 0, "k", ct), "k through the engine of node " + node);
                    Check.Equal("three", await ObjectAsync(node == 0 ? n.Stack1 : n.Stack2, n, "k", ct), "k through the object path of node " + node);
                }
            }, true));

            cases.Add(DurableNodePair.Case(SuiteId, "E5.5-ObjectPut", "An object PUT on one node cannot come between a script's read and write on the other", async (n, ct) =>
            {
                Ok(await n.RunAsync(0, ct, "SET", "k", "base"));
                Task? put = null;
                bool inside = false;
                await RunAsync(n, 0, ct, async (s, t) =>
                {
                    string read = Text(await s.ExecuteAsync(Parse("GET", "k"), t));
                    put = Task.Run(async () =>
                    {
                        using (MemoryStream body = new MemoryStream(Encoding.UTF8.GetBytes("put")))
                        {
                            await n.Stack2.Writes.WriteAsync(n.Container.Name, "k", body, "text/plain", null, null, null, false, ct);
                        }
                    }, ct);
                    inside = ReferenceEquals(await Task.WhenAny(put, Task.Delay(700, t)), put);
                    return await s.ExecuteAsync(Parse("SET", "k", read + "+script"), t);
                });
                await put!;
                Check.False(inside, "the PUT finished while the script held the key");
                Check.Equal("put", await n.GetAsync(0, 0, "k", ct), "the PUT landed after the script");
            }));
        }

        #endregion

        #region Private-Methods-Cost

        private static void AddCost(List<TestCaseDescriptor> cases)
        {
            cases.Add(DurableNodePair.Case(SuiteId, "E5.6-RoundTrips", "Lock, savepoint, and first lookup share one round trip", async (n, ct) =>
            {
                Ok(await n.RunAsync(0, ct, "SET", "s", "v"));
                Ok(await n.RunAsync(0, ct, "HSET", "h", "f", "v"));
                string[] lines = new string[] { "GET s", "GET s", "HGET h f", "GET none", "GET h", "SET s w", "SET fresh w", "HSET h f w", "INCR n", "LPUSH l a" };
                StringBuilder trips = new StringBuilder();
                await RunAsync(n, 0, ct, async (s, t) =>
                {
                    await s.ExecuteAsync(Parse("SET", "first", "x"), t);
                    foreach (string line in lines)
                    {
                        using (StatementCounter counter = new StatementCounter())
                        {
                            try
                            {
                                await s.ExecuteAsync(Parse(line.Split(' ')), t);
                            }
                            catch (CommandException)
                            {
                            }
                            trips.Append(line).Append('=').Append(counter.Count).Append("; ");
                        }
                    }
                    return CommandReply.Ok;
                });
                // Before batching, in this order: 4, 3, 5, 4, 3, 6, 7, 6, 7, 9.
                Check.Equal("GET s=1; GET s=1; HGET h f=2; GET none=1; GET h=1; SET s w=4; SET fresh w=4; HSET h f w=4; INCR n=4; LPUSH l a=6; ", trips.ToString(), "round trips");
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E5.6-LazyExpiry", "A read that fails after expiring set members keeps the expiry and goes on", async (n, ct) =>
            {
                Ok(await n.RunAsync(0, ct, "SADDEX", "set", "PX", "30", "MEMBERS", "1", "gone"));
                Ok(await n.RunAsync(0, ct, "SADD", "set", "stays"));
                Ok(await n.RunAsync(0, ct, "SET", "string", "x"));
                await Task.Delay(80, ct);
                string members = "";
                await RunAsync(n, 0, ct, async (s, t) =>
                {
                    await ExpectErrorAsync(() => s.ExecuteAsync(Parse("SUNION", "set", "string"), t), "WRONGTYPE");
                    await s.ExecuteAsync(Parse("SADD", "set", "added"), t);
                    await ExpectErrorAsync(() => s.ExecuteAsync(Parse("INCR", "string"), t), "ERR value");
                    members = Text(await s.ExecuteAsync(Parse("SCARD", "set"), t));
                    return CommandReply.Ok;
                });
                Check.Equal("2", members, "members in the script");
                Check.Equal(":2\r\n", await n.RunAsync(1, ct, "SCARD", "set"), "members after it");
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E5.6-ManyWrites", "One script makes thousands of writes, to one key and to thousands", async (n, ct) =>
            {
                const int writes = 3000;
                Stopwatch clock = Stopwatch.StartNew();
                await RunAsync(n, 0, ct, async (s, t) =>
                {
                    for (int i = 0; i < writes; i++) await s.ExecuteAsync(Parse("INCR", "counter"), t);
                    return CommandReply.Ok;
                });
                long one = clock.ElapsedMilliseconds;
                clock.Restart();
                await RunAsync(n, 0, ct, async (s, t) =>
                {
                    for (int i = 0; i < writes; i++)
                    {
                        await s.ExecuteAsync(Parse("HSET", "h" + i, "f", "v"), t);
                        if (i % 10 == 0) await ExpectErrorAsync(() => s.ExecuteAsync(Parse("INCR", "h" + i), t), "WRONGTYPE");
                    }
                    return CommandReply.Ok;
                });
                long many = clock.ElapsedMilliseconds;
                clock.Restart();
                for (int i = 0; i < 200; i++) Ok(await n.RunAsync(1, ct, "HGET", "h" + i, "f"));
                Check.Equal(writes.ToString(CultureInfo.InvariantCulture), await n.GetAsync(1, 0, "counter", ct), "the counter");
                Check.Equal(":" + (writes + 1) + "\r\n", await n.RunAsync(1, ct, "DBSIZE"), "keys");
                await AccountingAsync(n, ct);
                Check.True(one < 60000 && many < 60000, writes + " writes took " + one + " ms on one key and " + many + " ms on as many keys");
                string? report = Environment.GetEnvironmentVariable("PEPPERX_SCRIPT_TIMES");
                if (!String.IsNullOrEmpty(report)) await File.WriteAllTextAsync(report, writes + " writes: one key " + one + " ms, distinct keys " + many + " ms, then 200 reads " + clock.ElapsedMilliseconds + " ms", ct);
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E5.6-LockTable", "A script that locks more keys than PostgreSQL has room for is undone with a clear error", async (n, ct) =>
            {
                long room = Convert.ToInt64(await DurableTestHelper.ScalarAsync(n.Stack1.Db,
                    "SELECT current_setting('max_locks_per_transaction')::bigint * (current_setting('max_connections')::bigint + current_setting('max_prepared_transactions')::bigint);", ct), CultureInfo.InvariantCulture);
                // A larger server would need more keys than a test should use.
                if (room > 60000) return;
                string[] args = new string[room * 3 + 1];
                args[0] = "EXISTS";
                for (int i = 1; i < args.Length; i++) args[i] = "key" + i.ToString(CultureInfo.InvariantCulture);
                CommandException? thrown = null;
                try
                {
                    await RunAsync(n, 0, ct, async (s, t) =>
                    {
                        await s.ExecuteAsync(Parse("SET", "k", "v"), t);
                        return await s.ExecuteAsync(Parse(args), t);
                    });
                }
                catch (CommandException ex)
                {
                    thrown = ex;
                }
                Check.True(thrown != null && thrown.Message.StartsWith("ERR the script locked more keys", StringComparison.Ordinal), "the error: " + thrown?.Message);
                Check.Equal(null, await n.GetAsync(0, 0, "k", ct), "nothing was written");
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E5.7-Cap", "Scripts never use more than their share of connections, and wait without one", async (n, ct) =>
            {
                Check.Equal(Math.Max(1, n.Stack1.Settings.Database.MaxPoolSize / 4), n.Engine1.ScriptSlots.Ceiling, "a quarter of the pool");
                Check.True(n.Engine1.ScriptSlots.Limit <= Environment.ProcessorCount, "one for each processor at most");
                ScriptSlots small = new ScriptSlots(16, 3 / 4);
                Check.Equal(1, small.Limit, "a small pool still runs one");
                n.Engine1.ScriptSlots.Limit = 1000;
                Check.Equal(n.Engine1.ScriptSlots.Ceiling, n.Engine1.ScriptSlots.Limit, "the limit is clamped");
                n.Engine1.ScriptSlots.Limit = 2;
                int running = 0;
                int most = 0;
                TaskCompletionSource release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                List<Task> scripts = new List<Task>();
                for (int i = 0; i < 10; i++)
                {
                    string key = "declared" + i;
                    scripts.Add(RunAsync(n, 0, ct, async (s, t) =>
                    {
                        int now = Interlocked.Increment(ref running);
                        lock (scripts) most = Math.Max(most, now);
                        await release.Task.WaitAsync(TimeSpan.FromSeconds(30), t);
                        Interlocked.Decrement(ref running);
                        return CommandReply.Ok;
                    }, key));
                }
                await UntilAsync(() => Task.FromResult(Volatile.Read(ref running) == 2), "two scripts run", ct);
                await Task.Delay(200, ct);
                long held = 0;
                for (int i = 0; i < 10; i++) held += await GrantedAsync(n, KeyLockOrder.LockId(n.Container.Id, "declared" + i), ct);
                using (CancellationTokenSource kill = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    Task<ScriptExecutionResult> queued = RunAsync(n, 0, kill.Token, (s, t) => Task.FromResult(CommandReply.Ok));
                    kill.Cancel();
                    await Check.ThrowsAsync<OperationCanceledException>(() => queued, "a script waiting for its turn can be killed");
                }
                Ok(await n.RunAsync(0, ct, "SET", "plain", "x"));
                release.TrySetResult();
                await Task.WhenAll(scripts);
                Check.Equal(2L, held, "declared keys locked while eight scripts waited");
                Check.Equal(2, most, "most scripts at once");
            }));
        }

        #endregion

        #region Private-Methods-Speed

        private static void AddSpeed(List<TestCaseDescriptor> cases)
        {
            cases.Add(DurableNodePair.Case(SuiteId, "E13-ExpiryRecords", "A script that changes the expiry of several values records each beside its file, and an undone one none", async (n, ct) =>
            {
                const int count = 6;
                List<string> keys = new List<string>();
                for (int i = 0; i < count; i++)
                {
                    keys.Add("e" + i.ToString(CultureInfo.InvariantCulture));
                    Ok(await n.RunAsync(0, ct, "SET", keys[i], "v"));
                }
                DateTime before = DateTime.UtcNow;
                await RunAsync(n, 0, ct, async (s, t) =>
                {
                    foreach (string key in keys) await s.ExecuteAsync(Parse("PEXPIRE", key, "600000"), t);
                    return CommandReply.Ok;
                });
                List<Extent> rows = new List<Extent>();
                foreach (string key in keys)
                {
                    Extent? row = await n.Stack1.Db.Extents.ReadActiveAsync(n.Container.Id, key, ct);
                    Check.NotNull(row, "row of " + key);
                    rows.Add(row!);
                    ExtentExpiryRecord? record = await n.Stack1.Storage.ReadExpiryRecordAsync(row!.StorageLocation, ct);
                    Check.NotNull(record, "the expiry of " + key + " is beside its file");
                    Check.Equal(row.Id, record!.ExtentId, "the record names its value");
                    Check.True(record.ExpiresUtc.HasValue && Math.Abs((record.ExpiresUtc.Value - before.AddMinutes(10)).TotalSeconds) < 60, "the record of " + key + " holds the new expiry");
                }

                try
                {
                    await RunAsync(n, 0, ct, async (s, t) =>
                    {
                        foreach (string key in keys) await s.ExecuteAsync(Parse("PERSIST", key), t);
                        await s.ExecuteAsync(Failing(() => new IOException("injected")), t);
                        return CommandReply.Ok;
                    });
                }
                catch (Exception)
                {
                    // Undone, as expected.
                }
                foreach (Extent row in rows)
                {
                    ExtentExpiryRecord? record = await n.Stack1.Storage.ReadExpiryRecordAsync(row.StorageLocation, ct);
                    Check.True(record != null && record.ExpiresUtc.HasValue, "an undone script leaves the record of " + row.Key);
                }
                Check.Equal(":1\r\n", await n.RunAsync(1, ct, "EXISTS", keys[0]), "the keys stay");
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E13-EarlyFiles", "A script's string is on disk before the script ends; one it replaces, and an undone script's, leave nothing", async (n, ct) =>
            {
                int before = ExtentFiles(n).Count;
                bool early = false;
                await RunAsync(n, 0, ct, async (s, t) =>
                {
                    await s.ExecuteAsync(Parse("SET", "early", "x"), t);
                    Stopwatch waited = Stopwatch.StartNew();
                    while (!early && waited.Elapsed < TimeSpan.FromSeconds(15))
                    {
                        early = ExtentFiles(n).Count > before;
                        if (!early) await Task.Delay(10, t);
                    }
                    await s.ExecuteAsync(Parse("SET", "a", "1"), t);
                    await s.ExecuteAsync(Parse("SET", "a", "2"), t);
                    await s.ExecuteAsync(Parse("SET", "b", "3"), t);
                    return CommandReply.Ok;
                });
                Check.True(early, "the file was written while the script went on");
                Check.Equal("x", await n.GetAsync(1, 0, "early", ct), "early");
                Check.Equal("2", await n.GetAsync(1, 0, "a", ct), "a");
                Check.Equal("3", await n.GetAsync(1, 0, "b", ct), "b");
                await UntilAsync(async () => await RowsAsync(n, "state = 'Deleting'", ct) == 0, "the replaced value of a is purged with the commit", ct);

                try
                {
                    await RunAsync(n, 0, ct, async (s, t) =>
                    {
                        await s.ExecuteAsync(Parse("SET", "r1", "x"), t);
                        await s.ExecuteAsync(Parse("SET", "r2", "y"), t);
                        await s.ExecuteAsync(Failing(() => new IOException("injected")), t);
                        return CommandReply.Ok;
                    });
                }
                catch (Exception)
                {
                    // Undone, as expected.
                }
                Check.Equal("(missing)", await ObjectAsync(n.Stack2, n, "r1", ct), "r1 undone");
                Check.Equal(0L, await RowsAsync(n, "state = 'Pending'", ct), "no intent stays");
                HashSet<string> rows = await RowIdsAsync(n, ct);
                foreach (string file in ExtentFiles(n)) Check.True(rows.Contains(file), "the file " + file + " has a row");
                Check.Equal(3, ExtentFiles(n).Count - before, "one file for each of early, a, and b");
            }));
        }

        private static void AddTrips(List<TestCaseDescriptor> cases)
        {
            cases.Add(DurableNodePair.Case(SuiteId, "E13-RoundTrips", "Commands that BullMQ's scripts use take few round trips", async (n, ct) =>
            {
                Ok(await n.RunAsync(0, ct, "SET", "counter", "41"));
                Ok(await n.RunAsync(0, ct, "SET", "text", "a"));
                Ok(await n.RunAsync(0, ct, "XADD", "events", "*", "f", "v"));
                string[] lines = new string[] { "INCR counter", "APPEND text b", "XADD events * event waiting" };
                StringBuilder trips = new StringBuilder();
                await RunAsync(n, 0, ct, async (s, t) =>
                {
                    await s.ExecuteAsync(Parse("SET", "first", "x"), t);
                    foreach (string line in lines)
                    {
                        using (StatementCounter counter = new StatementCounter())
                        {
                            await s.ExecuteAsync(Parse(line.Split(' ')), t);
                            trips.Append(line).Append('=').Append(counter.Count).Append("; ");
                        }
                    }
                    return CommandReply.Ok;
                });
                // Before 0.4.0's changes for BullMQ: INCR and APPEND 8 each (the old row's labels, tags, user metadata, and parts took
                // a round trip each), XADD 5 (the entry and the stream's counters took one each).
                Check.Equal("INCR counter=5; APPEND text b=5; XADD events * event waiting=4; ", trips.ToString(), "round trips");
                Check.Equal("42", await n.GetAsync(1, 0, "counter", ct), "counter");
                Check.Equal("ab", await n.GetAsync(1, 0, "text", ct), "text");
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E13-IntentBesideRetire", "A string write records its intent while the old value is retired, on another connection", async (n, ct) =>
            {
                Ok(await n.RunAsync(0, ct, "SET", "k", "0"));
                int overlapped = 0;
                await RunAsync(n, 0, ct, async (s, t) =>
                {
                    for (int i = 1; i <= 8; i++)
                    {
                        using (StatementCounter counter = new StatementCounter())
                        {
                            await s.ExecuteAsync(Parse("SET", "k", i.ToString(CultureInfo.InvariantCulture)), t);
                            if (counter.MaxInFlight >= 2) overlapped++;
                        }
                    }
                    return CommandReply.Ok;
                });
                Check.True(overlapped > 0, "the two round trips overlapped in " + overlapped + " of 8 writes");
                Check.Equal("8", await n.GetAsync(1, 0, "k", ct), "the last write");
                Check.Equal(0L, await RowsAsync(n, "state = 'Pending'", ct), "no intent stays");
            }));
        }

        private static void AddPrepared(List<TestCaseDescriptor> cases)
        {
            cases.Add(new TestCaseDescriptor(SuiteId, "E13-PreparedSettings", "Database.MaxAutoPrepare is 256 by default, clamped, and 0 prepares nothing", _ =>
            {
                PepperX.Core.Settings.DatabaseSettings settings = new PepperX.Core.Settings.DatabaseSettings();
                Check.Equal(256, settings.MaxAutoPrepare, "default");
                Check.True(settings.BuildConnectionString().Contains("Max Auto Prepare=256;", StringComparison.Ordinal), "in the connection string");
                Check.True(settings.BuildConnectionString().Contains("GSS Encryption Mode=Disable", StringComparison.Ordinal), "GSS stays off");
                settings.MaxAutoPrepare = 5000;
                Check.Equal(1000, settings.MaxAutoPrepare, "clamped above");
                settings.MaxAutoPrepare = -1;
                Check.Equal(0, settings.MaxAutoPrepare, "clamped below");
                Check.False(settings.BuildConnectionString().Contains("Auto Prepare", StringComparison.Ordinal), "0 prepares nothing");
                return Task.CompletedTask;
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E13-Prepared", "A statement used again on a node's connection is prepared there, so PostgreSQL does not plan it each time", async (n, ct) =>
            {
                Ok(await n.RunAsync(0, ct, "SET", "k", "v"));
                await using (NpgsqlConnection connection = await DurableTestHelper.Pg(n.Stack1.Db).DataSource.OpenConnectionAsync(ct))
                {
                    Check.Equal(1L, await PreparedAfterThreeAsync(connection, n.Container.Id, ct), "prepared on the node's connections");
                }
                PepperX.Core.Settings.DatabaseSettings none = TestEnvironment.SettingsFor(TestEnvironment.BaseDatabase);
                none.MaxAutoPrepare = 0;
                await using (NpgsqlConnection connection = new NpgsqlConnection(none.BuildConnectionString()))
                {
                    await connection.OpenAsync(ct);
                    Check.Equal(0L, await PreparedAfterThreeAsync(connection, n.Container.Id, ct), "nothing prepared with MaxAutoPrepare 0");
                }
            }));
        }

        private static async Task<long> PreparedAfterThreeAsync(NpgsqlConnection connection, string marker, CancellationToken token)
        {
            for (int i = 0; i < 3; i++)
            {
                await using (NpgsqlCommand read = new NpgsqlCommand("SELECT @m::text AS e13_prepared_probe;", connection))
                {
                    read.Parameters.AddWithValue("m", marker);
                    await read.ExecuteScalarAsync(token);
                }
            }
            await using (NpgsqlCommand count = new NpgsqlCommand("SELECT count(*) FROM pg_prepared_statements WHERE statement LIKE '%e13_prepared_probe%' AND statement NOT LIKE '%pg_prepared_statements%';", connection))
            {
                return Convert.ToInt64(await count.ExecuteScalarAsync(token), CultureInfo.InvariantCulture);
            }
        }

        private static void AddSweeps(List<TestCaseDescriptor> cases)
        {
            cases.Add(DurableNodePair.Case(SuiteId, "E13-DeletedAfterReply", "A script's reply does not wait until the values that it deleted are destroyed", async (n, ct) =>
            {
                Ok(await n.RunAsync(0, ct, "HSET", "h", "f", "v"));
                Ok(await n.RunAsync(0, ct, "SET", "s", "v"));
                Extent? hash = await n.Stack1.Db.Extents.ReadActiveAsync(n.Container.Id, "h", ct);
                Check.NotNull(hash, "the hash");
                Task<ScriptExecutionResult> script;
                // Destroying the row waits for this lock; marking it deleted does not.
                await using (NpgsqlConnection holder = await DurableTestHelper.Pg(n.Stack1.Db).DataSource.OpenConnectionAsync(ct))
                await using (NpgsqlTransaction tx = await holder.BeginTransactionAsync(ct))
                {
                    await using (NpgsqlCommand share = new NpgsqlCommand("SELECT 1 FROM extents WHERE id = @id FOR KEY SHARE;", holder, tx))
                    {
                        share.Parameters.AddWithValue("id", hash!.Id);
                        await share.ExecuteScalarAsync(ct);
                    }
                    script = RunAsync(n, 0, ct, async (s, t) =>
                    {
                        await s.ExecuteAsync(Parse("DEL", "h"), t);
                        return await s.ExecuteAsync(Parse("DEL", "s"), t);
                    }, "h", "s");
                    Task first = await Task.WhenAny(script, Task.Delay(TimeSpan.FromSeconds(15), ct));
                    Check.True(ReferenceEquals(first, script), "the reply came while the deleted hash could not be destroyed");
                    await tx.RollbackAsync(ct);
                }
                Check.Equal(1L, (await script).Reply.Integer, "the reply");
                Check.Equal(":0\r\n", await n.RunAsync(1, ct, "EXISTS", "h", "s"), "both are gone");
                await UntilAsync(async () => await RowsAsync(n, "state = 'Deleting'", ct) == 0, "the node destroys them afterwards", ct);
            }));
        }

        private static List<string> ExtentFiles(DurableNodePair n)
        {
            List<string> ids = new List<string>();
            string directory = Path.Combine(n.Root, n.Container.Id);
            if (!Directory.Exists(directory)) return ids;
            foreach (string path in Directory.GetFiles(directory, "*.pxe", SearchOption.AllDirectories)) ids.Add(Path.GetFileNameWithoutExtension(path));
            return ids;
        }

        private static async Task<long> RowsAsync(DurableNodePair n, string condition, CancellationToken token)
        {
            return Convert.ToInt64(await DurableTestHelper.ScalarAsync(n.Stack1.Db, "SELECT count(*) FROM extents WHERE container_id = @p0 AND " + condition + ";", token, n.Container.Id), CultureInfo.InvariantCulture);
        }

        private static async Task<HashSet<string>> RowIdsAsync(DurableNodePair n, CancellationToken token)
        {
            object? ids = await DurableTestHelper.ScalarAsync(n.Stack1.Db, "SELECT string_agg(id, ',') FROM extents WHERE container_id = @p0;", token, n.Container.Id);
            HashSet<string> set = new HashSet<string>(StringComparer.Ordinal);
            if (ids is string text) foreach (string id in text.Split(',')) set.Add(id);
            return set;
        }

        #endregion

        #region Private-Methods-Databases

        private static void AddDatabases(List<TestCaseDescriptor> cases)
        {
            cases.Add(DurableNodePair.Case(SuiteId, "E5.8-Select", "A script works in several databases, and an abort undoes them all", async (n, ct) =>
            {
                foreach (bool abort in new bool[] { true, false })
                {
                    Func<IScriptSession, CancellationToken, Task<CommandReply>> body = async (s, t) =>
                    {
                        await s.ExecuteAsync(Parse("SET", "here", "0"), t);
                        await s.ExecuteAsync(Parse("COPY", "here", "copied", "DB", "1"), t);
                        await s.ExecuteAsync(Parse("SET", "moves", "0"), t);
                        await s.ExecuteAsync(Parse("MOVE", "moves", "1"), t);
                        await ExpectErrorAsync(() => s.SelectAsync(7, t), "ERR DB index is out of range");
                        await s.SelectAsync(1, t);
                        await s.ExecuteAsync(Parse("SET", "there", "1"), t);
                        CommandReply reply = await s.ExecuteAsync(Parse("EXISTS", "copied", "moves", "here"), t);
                        if (abort) throw s.Abort(new TimeoutException("too slow"));
                        return reply;
                    };
                    if (abort) await Check.ThrowsAsync<TimeoutException>(() => RunAsync(n, 0, ct, body), "the abort");
                    else Check.Equal(2L, (await RunAsync(n, 0, ct, body)).Reply.Integer, "keys in database 1");
                    string state = await n.GetAsync(1, 0, "here", ct) + "," + await n.GetAsync(1, 1, "copied", ct) + "," + await n.GetAsync(1, 1, "moves", ct) + "," + await n.GetAsync(1, 1, "there", ct) + "," + await n.GetAsync(1, 0, "moves", ct);
                    Check.Equal(abort ? ",,,," : "0,0,0,1,", state, "both databases, abort " + abort);
                }
            }));

            cases.Add(DurableNodePair.Case(SuiteId, "E5.8-FlushAll", "FLUSHALL in a script empties every database at the commit, or none", async (n, ct) =>
            {
                for (int i = 0; i < 20; i++)
                {
                    Ok(await n.RunAsync(0, ct, "SET", "s" + i, "v" + i));
                    Ok(await n.RunAsync(0, ct, "COPY", "s" + i, "t" + i, "DB", "1"));
                }
                List<string> files = Files(n.Root);
                foreach (bool abort in new bool[] { true, false })
                {
                    Func<IScriptSession, CancellationToken, Task<CommandReply>> body = async (s, t) =>
                    {
                        await s.ExecuteAsync(Parse("FLUSHALL"), t);
                        Check.Equal(0L, (await s.ExecuteAsync(Parse("DBSIZE"), t)).Integer, "keys the script sees");
                        Check.Equal("v3", await ObjectAsync(n.Stack1, n, "s3", t), "what the object path reads, and caches, meanwhile");
                        await s.SelectAsync(1, t);
                        await s.ExecuteAsync(Parse("SET", "after", "1"), t);
                        if (abort) throw s.Abort(new TimeoutException("too slow"));
                        return CommandReply.Ok;
                    };
                    if (abort) await Check.ThrowsAsync<TimeoutException>(() => RunAsync(n, 0, ct, body), "the abort");
                    else await RunAsync(n, 0, ct, body);
                    Check.Equal(abort ? "v3,v3," : ",,1", await n.GetAsync(0, 0, "s3", ct) + "," + await n.GetAsync(1, 1, "t3", ct) + "," + await n.GetAsync(1, 1, "after", ct), "abort " + abort);
                    if (abort) Check.Equal(String.Join("\n", files), String.Join("\n", Files(n.Root)), "files after the abort");
                    else Check.Equal("(missing)", await ObjectAsync(n.Stack1, n, "s3", ct), "the object path after the commit");
                }
            }, true));

            cases.Add(DurableNodePair.Case(SuiteId, "E5.8-OppositeDatabases", "Scripts crossing two databases in opposite directions on two nodes lose no update", async (n, ct) =>
            {
                const int rounds = 4;
                int retried = 0;
                for (int round = 0; round < rounds; round++)
                {
                    using (Barrier both = new Barrier(2))
                    {
                        Task<ScriptExecutionResult>[] scripts = new Task<ScriptExecutionResult>[2];
                        for (int i = 0; i < 2; i++)
                        {
                            int first = i;
                            scripts[i] = Task.Run(() => RunAsync(n, first, ct, async (s, t) =>
                            {
                                await s.SelectAsync(first, t);
                                await AddOneAsync(s, "k", t);
                                if (s.Attempt == 0) both.SignalAndWait(TimeSpan.FromSeconds(10), t);
                                await s.SelectAsync(1 - first, t);
                                await AddOneAsync(s, "k", t);
                                return CommandReply.Ok;
                            }), ct);
                        }
                        foreach (Task<ScriptExecutionResult> script in scripts) retried += (await script).Attempts - 1;
                    }
                }
                Check.Equal("8", await n.GetAsync(0, 0, "k", ct), "database 0");
                Check.Equal("8", await n.GetAsync(1, 1, "k", ct), "database 1");
                Check.True(retried >= rounds, "every round deadlocked once: " + retried + " retries");
            }));
        }

        #endregion

        #region Private-Methods-Multi

        private static void AddMulti(List<TestCaseDescriptor> cases)
        {
            cases.Add(DurableNodePair.Case(SuiteId, "E5.2-InMulti", "A script queued in MULTI joins the batch; aborting it undoes the batch", async (n, ct) =>
            {
                foreach (string ending in new string[] { "return", "error", "abort" })
                {
                    string key = "k-" + ending;
                    DataTypeTransactionRequest batch = new DataTypeTransactionRequest();
                    batch.Entries.Add(new DataTypeTransactionEntry(n.Context(), Parse("SET", key, "batch")));
                    batch.Entries.Add(new DataTypeTransactionEntry(n.Context(), Running("queued", async (engine, context, token) =>
                    {
                        ScriptExecutionResult result = await engine.ScriptExecuteAsync(context, new ScriptExecutionRequest(async (s, t) =>
                        {
                            await s.ExecuteAsync(Parse("APPEND", key, "+script"), t);
                            if (ending == "error") throw new CommandException("ERR raised");
                            if (ending == "abort") throw s.Abort(new CommandException("ERR killed"));
                            return CommandReply.Ok;
                        }), token);
                        if (result.RaisedError) throw new CommandException("ERR raised");
                    })));
                    batch.Entries.Add(new DataTypeTransactionEntry(n.Context(), Parse("APPEND", key, "+last")));
                    if (ending == "abort")
                    {
                        await Check.ThrowsAsync<ScriptAbortedException>(() => n.Engine1.TransactionExecuteAsync(n.Context(), batch, ct), "the batch");
                        Check.Equal(null, await n.GetAsync(1, 0, key, ct), "the aborted batch");
                        continue;
                    }
                    DataTypeTransactionResult done = await n.Engine1.TransactionExecuteAsync(n.Context(), batch, ct);
                    Check.Equal(ending == "error", done.Replies[1].IsError, "the script's reply, " + ending);
                    Check.Equal("batch+script+last", await n.GetAsync(1, 0, key, ct), "the batch, " + ending);
                }
            }));
        }

        #endregion

        #region Private-Methods

        private static Task<ScriptExecutionResult> RunAsync(DurableNodePair n, int node, CancellationToken token, Func<IScriptSession, CancellationToken, Task<CommandReply>> body, params string[] declared)
        {
            List<DataTypeLockKey> keys = new List<DataTypeLockKey>();
            foreach (string key in declared) keys.Add(new DataTypeLockKey(n.Container.Id, key));
            return n.Engine(node).ScriptExecuteAsync(n.Context(), new ScriptExecutionRequest(new ScriptBody(body)) { Keys = keys }, token);
        }

        private static async Task<CommandReply> AddBothAsync(IScriptSession script, string first, string second, Barrier? both, CancellationToken token)
        {
            await AddOneAsync(script, first, token);
            if (both != null && script.Attempt == 0) both.SignalAndWait(TimeSpan.FromSeconds(10), token);
            await AddOneAsync(script, second, token);
            return CommandReply.Ok;
        }

        private static async Task AddOneAsync(IScriptSession script, string key, CancellationToken token)
        {
            CommandReply value = await script.ExecuteAsync(Parse("GET", key), token);
            long next = value.IsNull ? 1 : Int64.Parse(Text(value), CultureInfo.InvariantCulture) + 1;
            await script.ExecuteAsync(Parse("SET", key, next.ToString(CultureInfo.InvariantCulture)), token);
        }

        private static DataTypeCommand Parse(params string[] args)
        {
            return DataTypeCommandParser.Parse(args);
        }

        private static DataTypeCommand Failing(Func<Exception> error)
        {
            return Running("failing", (engine, context, token) => throw error());
        }

        private static DataTypeCommand Waiting(int milliseconds)
        {
            return Running("waiting", (engine, context, token) => Task.Delay(milliseconds, token));
        }

        private static DataTypeCommand Running(string key, Func<IDataTypeEngine, DataTypeContext, CancellationToken, Task> body)
        {
            DataTypeCommandSpec spec = Parse("SET", "k", "v").Spec;
            return new DataTypeCommand<KeysRequest, OkResult>(spec, new KeysRequest { Keys = new List<string> { key } },
                async (engine, context, request, token) =>
                {
                    await body(engine, context, token).ConfigureAwait(false);
                    return new OkResult();
                },
                (request, result, protocol) => CommandReply.Ok);
        }

        private static string Text(CommandReply reply)
        {
            if (reply.IsNull) return "(nil)";
            if (reply.Items != null)
            {
                List<string> items = new List<string>();
                foreach (CommandReply item in reply.Items) items.Add(Text(item));
                return "[" + String.Join(" ", items) + "]";
            }
            return reply.Bytes != null ? Encoding.UTF8.GetString(reply.Bytes) : reply.Integer.ToString(CultureInfo.InvariantCulture);
        }

        private static async Task<string> ObjectAsync(ServiceStack stack, DurableNodePair n, string key, CancellationToken token)
        {
            PepperX.Core.Services.ObjectReadHandle? handle = await stack.Reads.ReadAsync(n.Container.Name, key, null, null, token);
            if (handle == null) return "(missing)";
            await using (handle)
            using (MemoryStream copy = new MemoryStream())
            {
                await handle.Payload.CopyToAsync(copy, token);
                return Encoding.UTF8.GetString(copy.ToArray());
            }
        }

        private static async Task ExpectErrorAsync(Func<Task> action, string prefix)
        {
            string message = "(no error)";
            try
            {
                await action();
            }
            catch (CommandException ex)
            {
                message = ex.Message;
            }
            Check.True(message != "(no error)" && message.StartsWith(prefix, StringComparison.Ordinal), "expected '" + prefix + "', got '" + message + "'");
        }

        private static async Task UntilAsync(Func<Task<bool>> condition, string what, CancellationToken token)
        {
            Stopwatch clock = Stopwatch.StartNew();
            while (!await condition())
            {
                Check.True(clock.Elapsed < TimeSpan.FromSeconds(20), "timed out: " + what);
                await Task.Delay(20, token);
            }
        }

        private static async Task<long> GrantedAsync(DurableNodePair n, long lockId, CancellationToken token)
        {
            return Convert.ToInt64(await DurableTestHelper.ScalarAsync(n.Stack1.Db,
                "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND granted AND ((classid::bigint << 32) | objid::bigint) = @p0;", token, lockId), CultureInfo.InvariantCulture);
        }

        private static async Task<long> RowsAsync(DurableNodePair n, CancellationToken token)
        {
            return Convert.ToInt64(await DurableTestHelper.ScalarAsync(n.Stack1.Db, "SELECT count(*) FROM extents WHERE container_id = @p0;", token, n.Container.Id), CultureInfo.InvariantCulture);
        }

        private static async Task AccountingAsync(DurableNodePair n, CancellationToken token)
        {
            object? actual = await DurableTestHelper.ScalarAsync(n.Stack1.Db, "SELECT count(*) || '/' || COALESCE(sum(size_bytes), 0) FROM extents WHERE container_id = @p0 AND state = 'Active';", token, n.Container.Id);
            object? counted = await DurableTestHelper.ScalarAsync(n.Stack1.Db, "SELECT sum(object_count) || '/' || sum(total_bytes) FROM container_counters WHERE container_id = @p0;", token, n.Container.Id);
            Check.Equal(Convert.ToString(actual, CultureInfo.InvariantCulture), Convert.ToString(counted, CultureInfo.InvariantCulture), "objects/bytes counted for the container");
        }

        private static List<string> Files(string root)
        {
            List<string> files = new List<string>(Directory.GetFiles(root, "*", SearchOption.AllDirectories));
            files.Sort(StringComparer.Ordinal);
            return files;
        }

        private static void Ok(string wire)
        {
            Check.False(wire.StartsWith("-", StringComparison.Ordinal), "unexpected error reply: " + wire.TrimEnd());
        }

        #endregion
    }
}

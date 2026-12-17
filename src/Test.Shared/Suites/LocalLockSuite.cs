namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// T-LLOCK: the locks that make the clean-up of an object wait for reads in progress, in Memory mode and with
    /// <c>Cluster.DeleteCoordinationMode</c> <c>Local</c>.
    /// </summary>
    public static class LocalLockSuite
    {
        private const string Suite = "LocalLock";
        private const string Key = "container\nkey";
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-LLOCK-01", "Ten thousand waiting writers occupy no thread: the pool still runs other work, and all of them finish", async ct =>
            {
                using (LocalLockRegistry locks = new LocalLockRegistry())
                {
                    await locks.EnterReadAsync(Key, ct).ConfigureAwait(false);
                    List<Task> writers = new List<Task>();
                    for (int i = 0; i < 10000; i++)
                    {
                        writers.Add(Task.Run(async () =>
                        {
                            await locks.EnterWriteAsync(Key, ct).ConfigureAwait(false);
                            locks.ExitWrite(Key);
                        }, ct));
                    }

                    // What the reader still has to do needs a pool thread, queued behind the writers.
                    await Task.Run(() => locks.ExitRead(Key), ct).WaitAsync(_Wait, ct).ConfigureAwait(false);
                    await Task.WhenAll(writers).WaitAsync(_Wait, ct).ConfigureAwait(false);
                }
            }));

            cases.Add(Case("T-LLOCK-02", "A writer excludes everyone and a reader excludes writers, with callers that cancel while they wait", async ct =>
            {
                using (LocalLockRegistry locks = new LocalLockRegistry())
                {
                    int readers = 0;
                    int writers = 0;
                    int faults = 0;
                    int canceled = 0;
                    List<Task> tasks = new List<Task>();
                    for (int w = 0; w < 16; w++)
                    {
                        bool writer = w % 2 == 0;
                        bool cancels = w % 4 >= 2;
                        tasks.Add(Task.Run(async () =>
                        {
                            for (int i = 0; i < 2000; i++)
                            {
                                using (CancellationTokenSource leave = new CancellationTokenSource())
                                {
                                    Task wait = writer ? locks.EnterWriteAsync(Key, leave.Token) : locks.EnterReadAsync(Key, leave.Token);
                                    if (cancels) leave.Cancel();
                                    try
                                    {
                                        await wait.ConfigureAwait(false);
                                    }
                                    catch (OperationCanceledException)
                                    {
                                        Interlocked.Increment(ref canceled);
                                        continue;
                                    }
                                }

                                if (writer)
                                {
                                    if (Interlocked.Increment(ref writers) != 1 || Volatile.Read(ref readers) != 0) Interlocked.Increment(ref faults);
                                    await Task.Yield();
                                    Interlocked.Decrement(ref writers);
                                    locks.ExitWrite(Key);
                                }
                                else
                                {
                                    Interlocked.Increment(ref readers);
                                    if (Volatile.Read(ref writers) != 0) Interlocked.Increment(ref faults);
                                    await Task.Yield();
                                    Interlocked.Decrement(ref readers);
                                    locks.ExitRead(Key);
                                }
                            }
                        }, ct));
                    }

                    await Task.WhenAll(tasks).WaitAsync(_Wait, ct).ConfigureAwait(false);
                    Check.Equal(0, faults, "callers that met someone they exclude");
                    Check.True(canceled > 0, "some callers left while they waited");
                    Check.True(locks.TryEnterWrite(Key), "nobody holds the lock at the end");
                }
            }));

            cases.Add(Case("T-LLOCK-03", "A reader does not wait behind a waiting writer, and a canceled writer never holds the lock", async ct =>
            {
                using (LocalLockRegistry locks = new LocalLockRegistry())
                using (CancellationTokenSource leave = new CancellationTokenSource())
                {
                    await locks.EnterReadAsync(Key, ct).ConfigureAwait(false);
                    Task canceled = locks.EnterWriteAsync(Key, leave.Token);
                    Task writer = locks.EnterWriteAsync(Key, ct);
                    Task reader = locks.EnterReadAsync(Key, ct);
                    Check.True(reader.IsCompletedSuccessfully, "the second reader is inside at once");
                    Check.False(writer.IsCompleted, "the writer waits for the readers");

                    leave.Cancel();
                    await Check.ThrowsAsync<OperationCanceledException>(() => canceled.WaitAsync(_Wait, ct), "the canceled writer").ConfigureAwait(false);
                    locks.ExitRead(Key);
                    Check.False(writer.IsCompleted, "one reader is left");
                    locks.ExitRead(Key);
                    await writer.WaitAsync(_Wait, ct).ConfigureAwait(false);
                    Check.False(locks.TryEnterWrite(Key), "the writer holds the lock");
                    locks.ExitWrite(Key);
                    Check.True(locks.TryEnterWrite(Key), "the lock is free again");
                }
            }));

            return new TestSuiteDescriptor(Suite, "Local locks between object reads and clean-up (T-LLOCK)", cases);
        }

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, body);
        }
    }
}

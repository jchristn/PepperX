namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Scripting;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// T-MSI: Memory mode isolation for scripts (archive/EVAL_SUPPORT_PLAN.md E4). A holder of a container's write gate has the
    /// container to itself over every protocol.
    /// </summary>
    public static class MemoryScriptIsolationSuite
    {
        private const string Suite = "MemoryScriptIsolation";
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-MSI-01", "REST and S3 writes wait for the holder of the container's write gate", async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, true, true, false, false, null, ct).ConfigureAwait(false))
                using (Amazon.S3.AmazonS3Client s3 = MemoryProtocolCases.S3(server))
                {
                    string name = DbTest.NewContainerName();
                    HttpResponseMessage created = await server.Client.PutAsync("/v1.0/containers", MemoryProtocolCases.Json("{\"Name\":\"" + name + "\"}"), ct).ConfigureAwait(false);
                    Check.True(created.IsSuccessStatusCode, "container created");
                    MemoryStore store = server.Server.MemoryStore!;
                    MemoryContainer container = store.GetContainerByName(name)!;
                    string path = "/v1.0/containers/" + name + "/object?key=";
                    (await server.Client.PutAsync(path + "gone", new StringContent("x"), ct).ConfigureAwait(false)).EnsureSuccessStatusCode();

                    List<string> early = new List<string>();
                    Task rest;
                    Task s3Put;
                    Task delete;
                    await container.Gate.EnterWriteAsync(ct).ConfigureAwait(false);
                    try
                    {
                        rest = Task.Run(async () => (await server.Client.PutAsync(path + "rest", new StringContent("v"), ct).ConfigureAwait(false)).EnsureSuccessStatusCode(), ct);
                        s3Put = Task.Run(() => s3.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest { BucketName = name, Key = "s3", ContentBody = "v" }, ct), ct);
                        delete = Task.Run(async () => (await server.Client.DeleteAsync(path + "gone", ct).ConfigureAwait(false)).EnsureSuccessStatusCode(), ct);
                        await Task.WhenAny(Task.WhenAll(rest, s3Put, delete), Task.Delay(1500, ct)).ConfigureAwait(false);
                        if (container.TryGetEntry("rest", out MemoryEntry _)) early.Add("REST PUT committed");
                        if (container.TryGetEntry("s3", out MemoryEntry _)) early.Add("S3 PUT committed");
                        if (!container.TryGetEntry("gone", out MemoryEntry _)) early.Add("REST DELETE committed");
                    }
                    finally
                    {
                        container.Gate.ExitWrite();
                    }

                    await Task.WhenAll(rest, s3Put, delete).WaitAsync(_Wait, ct).ConfigureAwait(false);
                    Check.Equal(String.Empty, String.Join("; ", early), "nothing changes the container while its write gate is held");
                    Check.True(container.TryGetEntry("rest", out MemoryEntry _) && container.TryGetEntry("s3", out MemoryEntry _) && !container.TryGetEntry("gone", out MemoryEntry _), "every write applies after the gate opens");
                }
            }));

            cases.Add(Case("T-MSI-02", "Read-modify-write under the write gate and in scripts that hold their key, raced against REST and S3 compare-and-write: no lost update", async ct =>
            {
                using (ServiceStack stack = await ServiceStack.CreateMemoryAsync(null, null, ct).ConfigureAwait(false))
                {
                    Container model = await NewContainerAsync(stack, ct).ConfigureAwait(false);
                    MemoryContainer container = stack.MemoryStore!.GetContainer(model.Id)!;
                    MemoryDataTypeEngine view = ((MemoryDataTypeEngine)stack.DataTypes!).CreateTransactionView();
                    DataTypeContext context = ContextOf(model);
                    await WriteAsync(stack, model.Name, "n", "0", null, ct).ConfigureAwait(false);

                    const int perWorker = 1500;
                    ConcurrentQueue<string> failures = new ConcurrentQueue<string>();
                    List<Task> tasks = new List<Task>();
                    for (int w = 0; w < 2; w++)
                    {
                        tasks.Add(Task.Run(async () =>
                        {
                            ScriptExecutionRequest request = new ScriptExecutionRequest(async (s, t) =>
                            {
                                long value = Int64.Parse(EngineHarness.Text(await s.ExecuteAsync(DataTypeCommandParser.Parse(new string[] { "GET", "n" }), t).ConfigureAwait(false)), CultureInfo.InvariantCulture);
                                await Task.Yield();
                                return await s.ExecuteAsync(DataTypeCommandParser.Parse(new string[] { "SET", "n", (value + 1).ToString(CultureInfo.InvariantCulture) }), t).ConfigureAwait(false);
                            })
                            {
                                Keys = new DataTypeLockKey[] { new DataTypeLockKey(container.Id, "n") },
                                TouchesOnlyKeys = true
                            };
                            for (int i = 0; i < perWorker; i++)
                            {
                                ScriptExecutionResult done = await ((MemoryDataTypeEngine)stack.DataTypes!).ScriptExecuteAsync(context, request, ct).ConfigureAwait(false);
                                if (done.Reply.IsError) failures.Enqueue("script: " + EngineHarness.Text(done.Reply));
                            }
                        }, ct));
                        tasks.Add(Task.Run(async () =>
                        {
                            for (int i = 0; i < perWorker; i++)
                            {
                                await container.Gate.EnterWriteAsync(ct).ConfigureAwait(false);
                                try
                                {
                                    long value = Int64.Parse(EngineHarness.Text(await RunAsync(view, context, ct, "GET", "n").ConfigureAwait(false)), CultureInfo.InvariantCulture);
                                    await Task.Yield();
                                    await RunAsync(view, context, ct, "SET", "n", (value + 1).ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                                }
                                catch (Exception e) when (e is not OperationCanceledException)
                                {
                                    failures.Enqueue("holder: " + e.GetType().Name + ": " + e.Message);
                                }
                                finally
                                {
                                    container.Gate.ExitWrite();
                                }
                            }
                        }, ct));
                    }

                    for (int w = 0; w < 4; w++) tasks.Add(Task.Run(() => ObjectIncrementsAsync(stack, model, "n", perWorker, failures, ct), ct));
                    await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(120), ct).ConfigureAwait(false);
                    string final = EngineHarness.Text(await RunAsync(stack.DataTypes!, context, ct, "GET", "n").ConfigureAwait(false));
                    failures.TryPeek(out string? first);
                    Check.Equal((8 * perWorker) + " with 0 failed writes", final + " with " + failures.Count + " failed writes", "every increment counted (first failure: " + (first ?? "none") + ")");
                }
            }));

            return new TestSuiteDescriptor(Suite, "Memory mode isolation for scripts (T-MSI)", cases);
        }

        #region Helpers

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, body);
        }

        private static async Task<Container> NewContainerAsync(ServiceStack stack, CancellationToken token)
        {
            string name = DbTest.NewContainerName();
            stack.MemoryStore!.CreateContainer(new Container { Name = name });
            Container? created = await stack.Db.Containers.ReadByNameAsync(name, token).ConfigureAwait(false);
            return created!;
        }

        private static DataTypeContext ContextOf(Container container)
        {
            return new DataTypeContext(new DataTypeContainer(container.Id, container.Name, container.RespDatabaseIndex));
        }

        private static Task<CommandReply> RunAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token, params string[] args)
        {
            return DataTypeCommandParser.Parse(args).ExecuteAsync(engine, context, token);
        }

        private static async Task WriteAsync(ServiceStack stack, string container, string key, string value, ObjectWriteCondition? condition, CancellationToken token)
        {
            using (MemoryStream payload = new MemoryStream(Encoding.UTF8.GetBytes(value)))
            {
                await stack.Writes.WriteAsync(container, key, payload, "text/plain", null, null, null, false, token, condition: condition).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Increment a counter object the way a REST or S3 client does with If-Match: read, then write on condition that
        /// nothing changed, and start over on a conflict.
        /// </summary>
        private static async Task ObjectIncrementsAsync(ServiceStack stack, Container container, string key, int count, ConcurrentQueue<string> failures, CancellationToken token)
        {
            for (int i = 0; i < count; i++)
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    Extent? extent = await stack.Db.Extents.ReadActiveAsync(container.Id, key, token).ConfigureAwait(false);
                    if (extent == null) continue;
                    string text;
                    await using (ObjectReadHandle? handle = await stack.Reads.ReadAsync(container.Name, key, null, null, token).ConfigureAwait(false))
                    {
                        if (handle == null) continue;
                        using (StreamReader reader = new StreamReader(handle.Payload, Encoding.UTF8)) text = await reader.ReadToEndAsync(token).ConfigureAwait(false);
                    }

                    try
                    {
                        string next = (Int64.Parse(text, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
                        await WriteAsync(stack, container.Name, key, next, ObjectWriteCondition.Current(extent.Id, extent.Version), token).ConfigureAwait(false);
                        break;
                    }
                    catch (ConditionalWriteConflictException)
                    {
                        await Task.Yield();
                    }
                    catch (InvalidOperationException e)
                    {
                        failures.Enqueue("object write: " + e.GetType().Name + ": " + e.Message);
                        break;
                    }
                }
            }
        }

        #endregion
    }
}

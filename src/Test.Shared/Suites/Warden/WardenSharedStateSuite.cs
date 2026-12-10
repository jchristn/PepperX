namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.SharedState;
    using PepperX.Warden.Core.Telemetry;
    using Touchstone.Core;

    /// <summary>
    /// W14.4: the shared state store on a PepperX node over RESP. Counters with expiry in the reserved container,
    /// pub/sub between replicas, a rate limit shared by two replicas, and the per-replica fallback with a degraded
    /// readiness check when the node is unreachable.
    /// </summary>
    public static class WardenSharedStateSuite
    {
        private const string _SuiteId = "WardenSharedState";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden shared state",
                cases: new List<TestCaseDescriptor>
                {
                    NodeCase("Counters", "Counters increment, report their lifetime, expire, and live in the reserved container", CountersAsync),
                    NodeCase("PubSub", "A message published by one replica reaches another replica's subscription", PubSubAsync),
                    NodeCase("AuthzChannel", "An authorization version published by one replica reaches the other's channel", AuthzChannelAsync),
                    NodeCase("SharedLimit", "Failures recorded on one replica limit the same key on another", SharedLimitAsync),
                    new TestCaseDescriptor(_SuiteId, "Fallback", "Without a node, limits fall back to the replica and readiness reports degraded", _ => FallbackAsync())
                });
        }

        private static TestCaseDescriptor NodeCase(string id, string name, Func<RestTestServer, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(_SuiteId, id, name, async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, null, ct).ConfigureAwait(false))
                {
                    await body(server).ConfigureAwait(false);
                }
            }, skipReason: skip);
        }

        private static RespSharedStore Store(int port)
        {
            return new RespSharedStore("127.0.0.1", port, "wx-system-state", TimeSpan.FromSeconds(5));
        }

        private static async Task CountersAsync(RestTestServer server)
        {
            using (RespSharedStore store = Store(server.RespPort))
            {
                string key = "test:" + Guid.NewGuid().ToString("N");
                Check.Equal(1L, await store.IncrementAsync(key, TimeSpan.FromSeconds(30)).ConfigureAwait(false), "first increment");
                Check.Equal(2L, await store.IncrementAsync(key, TimeSpan.FromSeconds(30)).ConfigureAwait(false), "second increment");
                Check.Equal(3L, await store.IncrementAsync(key, TimeSpan.FromSeconds(30)).ConfigureAwait(false), "third increment");
                SharedCounter counter = await store.ReadCounterAsync(key).ConfigureAwait(false);
                Check.Equal(3L, counter.Count, "read count");
                Check.True(counter.TimeToLive != null && counter.TimeToLive.Value <= TimeSpan.FromSeconds(30) && counter.TimeToLive.Value > TimeSpan.FromSeconds(25), "lifetime set by the first increment");
                Check.True(store.Available, "available");

                using (RespPushClient raw = await RespPushClient.ConnectAsync(server.RespPort, CancellationToken.None).ConfigureAwait(false))
                {
                    Check.Equal("$-1\r\n", await raw.CommandAsync("GET", RespSharedStore.KeyPrefix + key).ConfigureAwait(false), "not visible in database 0");
                    await raw.CommandAsync("PEPPERX.SELECT", "wx-system-state").ConfigureAwait(false);
                    Check.Equal("$1\r\n3\r\n", await raw.CommandAsync("GET", RespSharedStore.KeyPrefix + key).ConfigureAwait(false), "stored in the reserved container");
                }

                string brief = "test:" + Guid.NewGuid().ToString("N");
                await store.IncrementAsync(brief, TimeSpan.FromMilliseconds(300)).ConfigureAwait(false);
                await Task.Delay(700).ConfigureAwait(false);
                Check.Equal(0L, (await store.ReadCounterAsync(brief).ConfigureAwait(false)).Count, "expired after its window");

                ReadinessCheckResult ready = await store.CheckAsync(CancellationToken.None).ConfigureAwait(false);
                Check.True(ready.Ready && !ready.Degraded, "readiness: reachable");
            }
        }

        private static async Task PubSubAsync(RestTestServer server)
        {
            using (RespSharedStore a = Store(server.RespPort))
            using (RespSharedStore b = Store(server.RespPort))
            {
                string channel = "wx.test." + Guid.NewGuid().ToString("N");
                TaskCompletionSource<string> received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (IDisposable subscription = b.Subscribe(channel, m => received.TrySetResult(m)))
                {
                    DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                    while (!received.Task.IsCompleted && DateTime.UtcNow < deadline)
                    {
                        await a.PublishAsync(channel, "tenant:ten_abc:7").ConfigureAwait(false);
                        await Task.WhenAny(received.Task, Task.Delay(200)).ConfigureAwait(false);
                    }

                    Check.True(received.Task.IsCompleted, "message received by the other replica");
                    Check.Equal("tenant:ten_abc:7", await received.Task.ConfigureAwait(false), "message body");
                }
            }
        }

        private static async Task AuthzChannelAsync(RestTestServer server)
        {
            using (RespSharedStore a = Store(server.RespPort))
            using (RespSharedStore b = Store(server.RespPort))
            {
                string channel = "wx.authz." + Guid.NewGuid().ToString("N");
                using (SharedStoreAuthzChannel sender = new SharedStoreAuthzChannel(a, channel))
                using (SharedStoreAuthzChannel receiver = new SharedStoreAuthzChannel(b, channel))
                {
                    TaskCompletionSource<AuthzVersionChangedEventArgs> got = new TaskCompletionSource<AuthzVersionChangedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
                    receiver.Received += (s, e) => got.TrySetResult(e);
                    DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                    while (!got.Task.IsCompleted && DateTime.UtcNow < deadline)
                    {
                        await sender.PublishAsync("ten_abc", 42).ConfigureAwait(false);
                        await Task.WhenAny(got.Task, Task.Delay(200)).ConfigureAwait(false);
                    }

                    Check.True(got.Task.IsCompleted, "version received");
                    AuthzVersionChangedEventArgs e2 = await got.Task.ConfigureAwait(false);
                    Check.Equal("ten_abc", e2.Scope, "scope");
                    Check.Equal(42L, e2.Version, "version");
                }
            }
        }

        private static async Task SharedLimitAsync(RestTestServer server)
        {
            using (RespSharedStore a = Store(server.RespPort))
            using (RespSharedStore b = Store(server.RespPort))
            {
                TimeSpan window = TimeSpan.FromSeconds(60);
                SharedRateLimiter limiterA = new SharedRateLimiter(a, 3, window, new InMemoryRateLimiter(3, window));
                SharedRateLimiter limiterB = new SharedRateLimiter(b, 3, window, new InMemoryRateLimiter(3, window));
                string key = "ip:10.9." + Environment.TickCount64 % 200 + "." + Guid.NewGuid().ToString("N").Substring(0, 6);
                Check.True(await limiterB.CheckAsync(key).ConfigureAwait(false) == null, "not limited at first");
                await limiterA.RecordFailureAsync(key).ConfigureAwait(false);
                await limiterA.RecordFailureAsync(key).ConfigureAwait(false);
                Check.True(await limiterB.CheckAsync(key).ConfigureAwait(false) == null, "two failures are under the limit");
                await limiterB.RecordFailureAsync(key).ConfigureAwait(false);
                TimeSpan? retry = await limiterA.CheckAsync(key).ConfigureAwait(false);
                Check.True(retry != null && retry.Value > TimeSpan.Zero && retry.Value <= window, "three failures across two replicas limit both");
                Check.True(await limiterB.CheckAsync(key).ConfigureAwait(false) != null, "limited on the other replica too");
            }
        }

        private static async Task FallbackAsync()
        {
            int closed = ClosedPort();
            using (WardenMetricCapture metrics = new WardenMetricCapture())
            using (RespSharedStore store = new RespSharedStore("127.0.0.1", closed, "wx-system-state", TimeSpan.FromSeconds(1)))
            {
                TimeSpan window = TimeSpan.FromSeconds(60);
                SharedRateLimiter limiter = new SharedRateLimiter(store, 2, window, new InMemoryRateLimiter(2, window));
                await limiter.RecordFailureAsync("ip:10.0.0.1").ConfigureAwait(false);
                Check.False(store.Available, "store reported unavailable");
                await limiter.RecordFailureAsync("ip:10.0.0.1").ConfigureAwait(false);
                Check.True(await limiter.CheckAsync("ip:10.0.0.1").ConfigureAwait(false) != null, "the fallback still limits");
                Check.True(await limiter.CheckAsync("ip:10.0.0.2").ConfigureAwait(false) == null, "other keys are not limited");

                ReadinessCheckResult ready = await store.CheckAsync(CancellationToken.None).ConfigureAwait(false);
                Check.True(ready.Ready, "still ready");
                Check.True(ready.Degraded, "reported degraded");

                bool threw = false;
                try
                {
                    await store.PublishAsync("wx.authz", "x").ConfigureAwait(false);
                }
                catch (SharedStoreException)
                {
                    threw = true;
                }

                Check.True(threw, "publish reports the store unreachable");
                Check.True(metrics.Sum(WardenTelemetry.SharedStateCallsTotal, "outcome=fallback") >= 4, "fallbacks counted");
                Check.True(metrics.Sum(WardenTelemetry.SharedStateCallsTotal, "operation=publish", "outcome=error") >= 1, "store errors counted by operation");
            }
        }

        private static int ClosedPort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }
    }
}

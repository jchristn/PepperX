namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using RedisResp;
    using S3ServerLibrary;
    using StackExchange.Redis;
    using Touchstone.Core;
    using Voltaic.Core;

    /// <summary>
    /// Verifies that the protocol libraries PepperX hosts (S3Server, RedisRespServer, Voltaic) emit metrics
    /// and spans under the names TelemetryModule subscribes to. A library renaming its meter or activity
    /// source would otherwise silently empty those panels, because Radiant subscribes by name.
    /// </summary>
    public static class LibraryTelemetrySuite
    {
        /// <summary>
        /// Build the library telemetry suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestSuiteDescriptor("LibraryTelemetry", "Library telemetry", new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("LibraryTelemetry", "Unavailable", "Library telemetry (database unavailable)", _ => Task.CompletedTask, skip: true, skipReason: "PostgreSQL test database unavailable")
                });
            }

            return new TestSuiteDescriptor(
                suiteId: "LibraryTelemetry",
                displayName: "Library telemetry",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("LibraryTelemetry", "S3Server", "S3Server emits on the subscribed meter and activity source", async ct =>
                    {
                        using (Capture capture = new Capture(S3ServerTelemetryNames.DefaultSourceName))
                        {
                            RestTestServer server = await SharedServer.GetAsync(ct);
                            AmazonS3Config config = new AmazonS3Config
                            {
                                ServiceURL = server.S3ServiceUrl,
                                ForcePathStyle = true,
                                UseHttp = true,
                                AuthenticationRegion = "us-west-1"
                            };
                            using (AmazonS3Client s3 = new AmazonS3Client(new BasicAWSCredentials("pepperx", "pepperx"), config))
                            {
                                await s3.ListBucketsAsync(ct);
                            }

                            await capture.WaitAsync(ct);
                            Check.True(capture.Measurements > 0, "S3Server meter recorded measurements");
                            Check.True(capture.Activities > 0, "S3Server activity source started spans");
                        }
                    }),

                    new TestCaseDescriptor("LibraryTelemetry", "RedisRespServer", "RedisRespServer emits on the subscribed meter and activity source", async ct =>
                    {
                        using (Capture capture = new Capture(RespTelemetry.MeterName, RespTelemetry.ActivitySourceName))
                        {
                            RestTestServer server = await SharedServer.GetAsync(ct);
                            ConfigurationOptions options = ConfigurationOptions.Parse("127.0.0.1:" + server.RespPort);
                            options.AbortOnConnectFail = false;
                            options.ConnectTimeout = 15000;
                            using (ConnectionMultiplexer redis = await ConnectionMultiplexer.ConnectAsync(options))
                            {
                                await redis.GetDatabase(0).PingAsync();
                            }

                            await capture.WaitAsync(ct);
                            Check.True(capture.Measurements > 0, "RedisRespServer meter recorded measurements");
                            Check.True(capture.Activities > 0, "RedisRespServer activity source started spans");
                        }
                    }),

                    new TestCaseDescriptor("LibraryTelemetry", "Voltaic", "Voltaic emits on the subscribed meter and activity source", async ct =>
                    {
                        using (Capture capture = new Capture(VoltaicTelemetryNames.MeterName, VoltaicTelemetryNames.ActivitySourceName))
                        {
                            RestTestServer server = await SharedServer.GetAsync(ct);
                            using (HttpClient http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + server.McpHttpPort), Timeout = TimeSpan.FromSeconds(30) })
                            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/mcp"))
                            {
                                string init = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-11-25\",\"capabilities\":{},\"clientInfo\":{\"name\":\"touchstone\",\"version\":\"1\"}}}";
                                request.Content = new StringContent(init, Encoding.UTF8, "application/json");
                                request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
                                using (HttpResponseMessage response = await http.SendAsync(request, ct))
                                {
                                    await response.Content.ReadAsStringAsync(ct);
                                }
                            }

                            await capture.WaitAsync(ct);
                            Check.True(capture.Measurements > 0, "Voltaic meter recorded measurements");
                            Check.True(capture.Activities > 0, "Voltaic activity source started spans");
                        }
                    })
                });
        }

        /// <summary>
        /// Counts measurements and started activities for one meter and activity source while alive.
        /// </summary>
        private sealed class Capture : IDisposable
        {
            private readonly string _MeterName;
            private readonly string _ActivitySourceName;
            private readonly MeterListener _Meters = new MeterListener();
            private readonly ActivityListener _Activities;
            private int _Measurements;
            private int _ActivityCount;

            public Capture(string name) : this(name, name)
            {
            }

            public Capture(string meterName, string activitySourceName)
            {
                _MeterName = meterName;
                _ActivitySourceName = activitySourceName;

                _Meters.InstrumentPublished = (instrument, listener) =>
                {
                    if (String.Equals(instrument.Meter.Name, _MeterName, StringComparison.Ordinal)) listener.EnableMeasurementEvents(instrument);
                };
                _Meters.SetMeasurementEventCallback<long>((_, _, _, _) => Interlocked.Increment(ref _Measurements));
                _Meters.SetMeasurementEventCallback<int>((_, _, _, _) => Interlocked.Increment(ref _Measurements));
                _Meters.SetMeasurementEventCallback<double>((_, _, _, _) => Interlocked.Increment(ref _Measurements));
                _Meters.Start();

                _Activities = new ActivityListener
                {
                    ShouldListenTo = source => String.Equals(source.Name, _ActivitySourceName, StringComparison.Ordinal),
                    Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                    ActivityStarted = activity => Interlocked.Increment(ref _ActivityCount)
                };
                ActivitySource.AddActivityListener(_Activities);
            }

            public int Measurements => Volatile.Read(ref _Measurements);

            public int Activities => Volatile.Read(ref _ActivityCount);

            public async Task WaitAsync(CancellationToken ct)
            {
                // Libraries may record a request's duration after the response is written, so give the
                // final measurement a moment to land rather than racing it.
                DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                while ((Measurements == 0 || Activities == 0) && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(50, ct).ConfigureAwait(false);
                }
            }

            public void Dispose()
            {
                _Meters.Dispose();
                _Activities.Dispose();
            }
        }
    }
}

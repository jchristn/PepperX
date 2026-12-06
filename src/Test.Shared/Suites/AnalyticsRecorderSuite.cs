namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Analytics;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// T-ANL-13 to T-ANL-22: the analytics recorder (series handles, status-class slots, stripes, containers,
    /// caps, the disabled path, allocation-free recording), plus the minute flusher and connection counters.
    /// Pure unit cases; no server or database.
    /// </summary>
    public static class AnalyticsRecorderSuite
    {
        #region Private-Members

        private const string SuiteId = "AnalyticsRecorder";
        private static readonly DateTime BaseMinute = new DateTime(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-ANL-13", "64 threads recording for 10 seconds give exact totals", () =>
            {
                AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                AnalyticsSeriesHandle[] series = new AnalyticsSeriesHandle[]
                {
                    recorder.GetSeries(AnalyticsProtocolEnum.Resp, "GET"),
                    recorder.GetSeries(AnalyticsProtocolEnum.Resp, "SET"),
                    recorder.GetSeries(AnalyticsProtocolEnum.Rest, "GET /v1.0/containers/{container}/object")
                };
                Expected[] expected = RunThreads(recorder, series, 64, TimeSpan.FromSeconds(10), null);
                AnalyticsMinuteRollup minute = new AnalyticsMinuteRollup(BaseMinute);
                recorder.DrainInto(minute);
                CheckExpected(minute, expected, series);
            }));

            cases.Add(Case("T-ANL-14", "Draining during recording loses no count", () =>
            {
                AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                AnalyticsSeriesHandle[] series = new AnalyticsSeriesHandle[]
                {
                    recorder.GetSeries(AnalyticsProtocolEnum.S3, "ObjectRead"),
                    recorder.GetSeries(AnalyticsProtocolEnum.Websocket, "Get")
                };
                List<AnalyticsMinuteRollup> drains = new List<AnalyticsMinuteRollup>();
                Expected[] expected = RunThreads(recorder, series, 16, TimeSpan.FromSeconds(3), drains);
                AnalyticsMinuteRollup last = new AnalyticsMinuteRollup(BaseMinute);
                recorder.DrainInto(last);
                drains.Add(last);
                Check.True(drains.Count > 10, "drained many times while recording (" + drains.Count + ")");

                AnalyticsMinuteRollup merged = new AnalyticsMinuteRollup(BaseMinute);
                foreach (AnalyticsMinuteRollup d in drains) merged.Merge(d);
                CheckExpected(merged, expected, series);
            }));

            cases.Add(Case("T-ANL-15", "Status class mapping for every protocol", () =>
            {
                Check.Equal(AnalyticsStatusClassEnum.Success, AnalyticsStatusClassMapper.FromHttpStatus(200), "200");
                Check.Equal(AnalyticsStatusClassEnum.Success, AnalyticsStatusClassMapper.FromHttpStatus(304), "304");
                Check.Equal(AnalyticsStatusClassEnum.ClientError, AnalyticsStatusClassMapper.FromHttpStatus(400), "400");
                Check.Equal(AnalyticsStatusClassEnum.ClientError, AnalyticsStatusClassMapper.FromHttpStatus(404), "404 on an object read");
                Check.Equal(AnalyticsStatusClassEnum.ClientError, AnalyticsStatusClassMapper.FromHttpStatus(499), "499");
                Check.Equal(AnalyticsStatusClassEnum.ServerError, AnalyticsStatusClassMapper.FromHttpStatus(500), "500");
                Check.Equal(AnalyticsStatusClassEnum.ServerError, AnalyticsStatusClassMapper.FromHttpStatus(503), "503 SlowDown");
                Check.Equal(AnalyticsStatusClassEnum.ServerError, AnalyticsStatusClassMapper.FromHttpStatus(507), "507");

                Check.Equal(AnalyticsStatusClassEnum.Success, AnalyticsStatusClassMapper.FromRespReply(false, null, false), "RESP reply or nil");
                Check.Equal(AnalyticsStatusClassEnum.ClientError, AnalyticsStatusClassMapper.FromRespReply(true, "WRONGTYPE", false), "RESP WRONGTYPE");
                Check.Equal(AnalyticsStatusClassEnum.ClientError, AnalyticsStatusClassMapper.FromRespReply(true, "ERR", false), "RESP ERR");
                Check.Equal(AnalyticsStatusClassEnum.ServerError, AnalyticsStatusClassMapper.FromRespReply(true, "OOM", false), "RESP OOM");
                Check.Equal(AnalyticsStatusClassEnum.ServerError, AnalyticsStatusClassMapper.FromRespReply(true, "ERR", true), "RESP unexpected exception");

                Check.Equal(AnalyticsStatusClassEnum.Success, AnalyticsStatusClassMapper.FromException(null), "WebSocket or MCP success");
                Check.Equal(AnalyticsStatusClassEnum.ClientError, AnalyticsStatusClassMapper.FromException(new PepperXException(ApiErrorEnum.NotFound, 404, "missing")), "mapped 404");
                Check.Equal(AnalyticsStatusClassEnum.ClientError, AnalyticsStatusClassMapper.FromException(new PepperXException(ApiErrorEnum.BadRequest, 400, "bad")), "mapped 400");
                Check.Equal(AnalyticsStatusClassEnum.ServerError, AnalyticsStatusClassMapper.FromException(new PepperXException(ApiErrorEnum.InternalError, 500, "boom")), "mapped 500");
                Check.Equal(AnalyticsStatusClassEnum.ServerError, AnalyticsStatusClassMapper.FromException(new InvalidOperationException("x")), "other exception");

                AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                AnalyticsProtocolEnum[] protocols = new AnalyticsProtocolEnum[]
                {
                    AnalyticsProtocolEnum.Rest, AnalyticsProtocolEnum.S3, AnalyticsProtocolEnum.Resp,
                    AnalyticsProtocolEnum.Websocket, AnalyticsProtocolEnum.McpHttp, AnalyticsProtocolEnum.McpTcp
                };
                foreach (AnalyticsProtocolEnum protocol in protocols)
                {
                    AnalyticsSeriesHandle h = recorder.GetSeries(protocol, "op");
                    recorder.Record(h, AnalyticsStatusClassEnum.Success, 0, 0, 0, 0, 0);
                    recorder.Record(h, AnalyticsStatusClassEnum.ClientError, 0, 0, 0, 0, 0);
                    recorder.Record(h, AnalyticsStatusClassEnum.ClientError, 0, 0, 0, 0, 0);
                    recorder.Record(h, AnalyticsStatusClassEnum.ServerError, 0, 0, 0, 0, 0);
                    recorder.Record(h, (AnalyticsStatusClassEnum)99, 0, 0, 0, 0, 0);
                }
                AnalyticsMinuteRollup minute = new AnalyticsMinuteRollup(BaseMinute);
                recorder.DrainInto(minute);
                foreach (AnalyticsProtocolEnum protocol in protocols)
                {
                    Check.Equal(1L, minute.GetOrAddSeries(protocol, "op", AnalyticsStatusClassEnum.Success).RequestCount, protocol + " success slot");
                    Check.Equal(2L, minute.GetOrAddSeries(protocol, "op", AnalyticsStatusClassEnum.ClientError).RequestCount, protocol + " client error slot");
                    Check.Equal(2L, minute.GetOrAddSeries(protocol, "op", AnalyticsStatusClassEnum.ServerError).RequestCount, protocol + " server error slot (out-of-range class included)");
                }
                Check.Throws<ArgumentOutOfRangeException>(() => recorder.GetSeries(AnalyticsProtocolEnum.All, "op"), "All is not a recordable protocol");
            }));

            cases.Add(Case("T-ANL-16", "Series cap sends new series to (other) and counts the overflow", () =>
            {
                AnalyticsSettings settings = new AnalyticsSettings();
                settings.MaxSeries = 100;
                AnalyticsRecorder recorder = new AnalyticsRecorder(settings);
                for (int i = 0; i < 100; i++) Check.False(recorder.GetSeries(AnalyticsProtocolEnum.Rest, "op" + i).IsOverflow, "series " + i + " under the cap");
                Check.Equal(100, recorder.SeriesCount, "series registered");

                AnalyticsSeriesHandle o1 = recorder.GetSeries(AnalyticsProtocolEnum.Rest, "late1");
                AnalyticsSeriesHandle o2 = recorder.GetSeries(AnalyticsProtocolEnum.Rest, "late2");
                AnalyticsSeriesHandle o3 = recorder.GetSeries(AnalyticsProtocolEnum.Resp, "late3");
                Check.True(o1.IsOverflow && o2.IsOverflow && o3.IsOverflow, "past the cap is overflow");
                Check.True(ReferenceEquals(o1, o2), "one (other) series per protocol");
                Check.False(ReferenceEquals(o1, o3), "separate (other) per protocol");
                Check.Equal(AnalyticsRecorder.OtherName, o1.Operation, "(other) name");
                Check.Equal(3L, recorder.OverflowedSeries, "overflow counted");
                Check.Equal(100, recorder.SeriesCount, "cap holds");
                Check.False(recorder.GetSeries(AnalyticsProtocolEnum.Rest, "op5").IsOverflow, "existing series still resolve after the cap");

                recorder.Record(o1, AnalyticsStatusClassEnum.Success, 0, 0, 0, 1, 2);
                recorder.Record(o2, AnalyticsStatusClassEnum.Success, 0, 0, 0, 1, 2);
                AnalyticsMinuteRollup minute = new AnalyticsMinuteRollup(BaseMinute);
                recorder.DrainInto(minute);
                Check.Equal(2L, minute.GetOrAddSeries(AnalyticsProtocolEnum.Rest, AnalyticsRecorder.OtherName, AnalyticsStatusClassEnum.Success).RequestCount, "overflow records land in (other)");

                recorder.MaxSeries = 200;
                Check.False(recorder.GetSeries(AnalyticsProtocolEnum.Rest, "late4").IsOverflow, "raising the cap admits new series");
            }));

            cases.Add(Case("T-ANL-17", "Container cap sends new containers to (other) and counts the overflow", () =>
            {
                AnalyticsSettings settings = new AnalyticsSettings();
                settings.MaxContainers = 10;
                AnalyticsRecorder recorder = new AnalyticsRecorder(settings);
                for (int i = 0; i < 10; i++)
                {
                    recorder.RecordContainer("ctr_" + i, AnalyticsProtocolEnum.Resp, AnalyticsStatusClassEnum.Success, 0, 0, 10, 20);
                }
                Check.Equal(10, recorder.ContainerCount, "containers registered");
                recorder.RecordContainer("ctr_late1", AnalyticsProtocolEnum.Resp, AnalyticsStatusClassEnum.ClientError, 0, 0, 1, 2);
                recorder.RecordContainer("ctr_late2", AnalyticsProtocolEnum.Resp, AnalyticsStatusClassEnum.ServerError, 0, 0, 1, 2);
                Check.Equal(2L, recorder.OverflowedContainers, "overflow counted");
                Check.True(recorder.GetContainer("ctr_late3", AnalyticsProtocolEnum.Resp).IsOverflow, "handle past the cap is overflow");
                Check.False(recorder.GetContainer("ctr_3", AnalyticsProtocolEnum.Resp).IsOverflow, "existing container resolves");

                AnalyticsMinuteRollup minute = new AnalyticsMinuteRollup(BaseMinute);
                recorder.DrainInto(minute);
                AnalyticsContainerRollup other = minute.GetOrAddContainer(AnalyticsRecorder.OtherName, AnalyticsProtocolEnum.Resp);
                Check.Equal(2L, other.RequestCount, "(other) requests");
                Check.Equal(2L, other.ErrorCount, "(other) errors");
                Check.Equal(2L, other.BytesIn, "(other) bytes in");
                AnalyticsContainerRollup first = minute.GetOrAddContainer("ctr_0", AnalyticsProtocolEnum.Resp);
                Check.Equal(1L, first.RequestCount, "container requests");
                Check.Equal(0L, first.ErrorCount, "container errors");
                Check.Equal(20L, first.BytesOut, "container bytes out");
                Check.Equal(1L, first.Total.Count, "container histogram");
            }));

            cases.Add(Case("T-ANL-18", "Disabled recording records nothing and allocates nothing", () =>
            {
                AnalyticsSettings settings = new AnalyticsSettings();
                settings.Enabled = false;
                AnalyticsRecorder recorder = new AnalyticsRecorder(settings);
                AnalyticsSeriesHandle get = recorder.GetSeries(AnalyticsProtocolEnum.Resp, "GET");
                AnalyticsContainerHandle container = recorder.GetContainer("ctr_a", AnalyticsProtocolEnum.Resp);
                long bytesBefore = recorder.EstimatedBytes;
                recorder.Record(get, AnalyticsStatusClassEnum.Success, 1, 2, 3, 4, 5);

                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000000; i++)
                {
                    recorder.Record(get, AnalyticsStatusClassEnum.Success, i, i + 10, i + 20, 30, 40);
                    recorder.RecordContainer(container, AnalyticsStatusClassEnum.Success, i, i + 20, 30, 40);
                    recorder.RecordContainer("ctr_a", AnalyticsProtocolEnum.Resp, AnalyticsStatusClassEnum.Success, i, i + 20, 30, 40);
                }
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Check.Equal(0L, allocated, "bytes allocated by 3,000,000 disabled records");
                Check.Equal(bytesBefore, recorder.EstimatedBytes, "no stripe allocated while disabled");

                AnalyticsMinuteRollup minute = new AnalyticsMinuteRollup(BaseMinute);
                Check.Equal(0L, recorder.DrainInto(minute), "nothing drained");
                Check.True(minute.IsEmpty, "minute empty");

                recorder.Enabled = true;
                recorder.Record(get, AnalyticsStatusClassEnum.Success, 0, 0, 0, 0, 0);
                Check.Equal(1L, recorder.DrainInto(minute), "recording resumes when enabled");
            }));

            cases.Add(Case("T-ANL-19", "Zero bytes allocated per RESP Record, measured with GC.GetAllocatedBytesForCurrentThread", () =>
            {
                AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                AnalyticsSeriesHandle get = recorder.GetSeries(AnalyticsProtocolEnum.Resp, "GET");
                AnalyticsSeriesHandle set = recorder.GetSeries(AnalyticsProtocolEnum.Resp, "SET");
                AnalyticsContainerHandle container = recorder.GetContainer("ctr_a", AnalyticsProtocolEnum.Resp);
                recorder.AllocateAllStripes(get);
                recorder.AllocateAllStripes(set);
                recorder.Record(get, AnalyticsStatusClassEnum.Success, 0, 1, 2, 3, 4);
                recorder.RecordContainer("ctr_a", AnalyticsProtocolEnum.Resp, AnalyticsStatusClassEnum.Success, 0, 1, 2, 3);
                AnalyticsSeriesHandle again = recorder.GetSeries(AnalyticsProtocolEnum.Resp, "GET");

                int iterations = 1000000;
                long before = GC.GetAllocatedBytesForCurrentThread();
                long started = Stopwatch.GetTimestamp();
                for (int i = 0; i < iterations; i++)
                {
                    long start = started + i;
                    recorder.Record((i & 1) == 0 ? get : set, (AnalyticsStatusClassEnum)(i % 3), start, start + 2000 + (i & 1023), start + 5000 + (i & 4095), 40 + (i & 63), (i & 7) == 0 ? 0 : 1000 + i);
                }
                long elapsed = Stopwatch.GetTimestamp() - started;
                for (int i = 0; i < iterations / 10; i++)
                {
                    recorder.RecordContainer(container, AnalyticsStatusClassEnum.Success, i, i + 3000, 40, 100);
                    recorder.RecordContainer("ctr_a", AnalyticsProtocolEnum.Resp, AnalyticsStatusClassEnum.ClientError, i, i + 3000, 40, 100);
                    again = recorder.GetSeries(AnalyticsProtocolEnum.Resp, "GET");
                }
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Check.Equal(0L, allocated, "bytes allocated by " + iterations + " records, container records, and series lookups");
                Check.True(ReferenceEquals(get, again), "lookup returns the registered handle");

                AnalyticsMinuteRollup minute = new AnalyticsMinuteRollup(BaseMinute);
                Check.Equal((long)iterations + 1, recorder.DrainInto(minute), "every record drained");
                double nanoseconds = elapsed * 1000000000.0 / Stopwatch.Frequency / iterations;
                Check.True(nanoseconds < 2000, "per-record cost sane (" + nanoseconds.ToString("F1") + " ns)");
            }));

            cases.Add(Case("T-ANL-20", "Unknown operations map to (unknown); names are kept as given and capped", () =>
            {
                AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                AnalyticsSeriesHandle unknown = recorder.GetSeries(AnalyticsProtocolEnum.Resp, null);
                Check.Equal(AnalyticsRecorder.UnknownOperation, unknown.Operation, "null operation");
                Check.True(ReferenceEquals(unknown, recorder.GetSeries(AnalyticsProtocolEnum.Resp, "")), "empty operation is the same (unknown) series");
                Check.True(ReferenceEquals(unknown, recorder.GetSeries(AnalyticsProtocolEnum.Resp, AnalyticsRecorder.UnknownOperation)), "named (unknown) is the same series");
                Check.False(unknown.IsOverflow, "(unknown) is a normal series");

                AnalyticsSeriesHandle config = recorder.GetSeries(AnalyticsProtocolEnum.Resp, "CONFIG|GET");
                Check.Equal("CONFIG|GET", config.Operation, "subcommand name as commandstats writes it");
                AnalyticsSeriesHandle route = recorder.GetSeries(AnalyticsProtocolEnum.Rest, "GET /v1.0/containers/{container}/object");
                Check.Equal("GET /v1.0/containers/{container}/object", route.Operation, "REST template kept as given");
                Check.False(ReferenceEquals(recorder.GetSeries(AnalyticsProtocolEnum.Rest, "GET"), recorder.GetSeries(AnalyticsProtocolEnum.Resp, "GET")), "same name on two protocols is two series");

                string longName = new string('x', 400);
                AnalyticsSeriesHandle capped = recorder.GetSeries(AnalyticsProtocolEnum.McpHttp, longName);
                Check.Equal(AnalyticsRecorder.MaxOperationLength, capped.Operation.Length, "long names capped at 160");
                Check.True(ReferenceEquals(capped, recorder.GetSeries(AnalyticsProtocolEnum.McpHttp, longName)), "the long name resolves to the capped series again");
            }));

            cases.Add(Case("T-ANL-21", "Stripes merge to the same result as one stripe", () =>
            {
                AnalyticsSettings one = new AnalyticsSettings();
                one.RecorderStripes = 1;
                AnalyticsSettings many = new AnalyticsSettings();
                many.RecorderStripes = 64;
                AnalyticsRecorder single = new AnalyticsRecorder(one);
                AnalyticsRecorder striped = new AnalyticsRecorder(many);
                Check.Equal(1, single.Stripes, "one stripe");
                Check.Equal(64, striped.Stripes, "64 stripes");
                AnalyticsSeriesHandle singleHandle = single.GetSeries(AnalyticsProtocolEnum.Resp, "HGET");
                AnalyticsSeriesHandle stripedHandle = striped.GetSeries(AnalyticsProtocolEnum.Resp, "HGET");

                Thread[] threads = new Thread[16];
                for (int t = 0; t < threads.Length; t++)
                {
                    int seed = t;
                    threads[t] = new Thread(() =>
                    {
                        Random random = new Random(2100 + seed);
                        for (int i = 0; i < 50000; i++)
                        {
                            long start = random.NextInt64(0, 1L << 40);
                            long ttfb = random.NextInt64(0, Stopwatch.Frequency);
                            long total = ttfb + random.NextInt64(0, Stopwatch.Frequency);
                            long bytesIn = random.NextInt64(0, 1L << 20);
                            long bytesOut = random.NextInt64(0, 1L << 30);
                            AnalyticsStatusClassEnum cls = (AnalyticsStatusClassEnum)random.Next(3);
                            single.Record(singleHandle, cls, start, start + ttfb, start + total, bytesIn, bytesOut);
                            striped.Record(stripedHandle, cls, start, start + ttfb, start + total, bytesIn, bytesOut);
                            if ((i & 15) == 0) Thread.Yield();
                        }
                    });
                }
                foreach (Thread t in threads) t.Start();
                foreach (Thread t in threads) t.Join();

                AnalyticsMinuteRollup a = new AnalyticsMinuteRollup(BaseMinute);
                AnalyticsMinuteRollup b = new AnalyticsMinuteRollup(BaseMinute);
                single.DrainInto(a);
                striped.DrainInto(b);
                for (int cls = 0; cls < 3; cls++)
                {
                    AnalyticsSeriesRollup ra = a.GetOrAddSeries(AnalyticsProtocolEnum.Resp, "HGET", (AnalyticsStatusClassEnum)cls);
                    AnalyticsSeriesRollup rb = b.GetOrAddSeries(AnalyticsProtocolEnum.Resp, "HGET", (AnalyticsStatusClassEnum)cls);
                    Check.Equal(ra.RequestCount, rb.RequestCount, "count, class " + cls);
                    Check.Equal(ra.BytesIn, rb.BytesIn, "bytes in, class " + cls);
                    Check.Equal(ra.BytesOut, rb.BytesOut, "bytes out, class " + cls);
                    Check.True(ra.Ttfb.ContentEquals(rb.Ttfb), "ttfb histogram, class " + cls);
                    Check.True(ra.Total.ContentEquals(rb.Total), "total histogram, class " + cls);
                    Check.True(ra.RequestSize.ContentEquals(rb.RequestSize), "request size histogram, class " + cls);
                    Check.True(ra.ResponseSize.ContentEquals(rb.ResponseSize), "response size histogram, class " + cls);
                }
                Check.Equal(800000L, a.RequestCount, "every record counted");
            }));

            cases.Add(Case("T-ANL-22", "A storm of MaxSeries series stays within the reported recorder bytes", () =>
            {
                AnalyticsSettings settings = new AnalyticsSettings();
                settings.MaxSeries = 2000;
                settings.RecorderStripes = 8;
                long before = GC.GetAllocatedBytesForCurrentThread();
                AnalyticsRecorder recorder = new AnalyticsRecorder(settings);
                AnalyticsProtocolEnum[] protocols = new AnalyticsProtocolEnum[]
                {
                    AnalyticsProtocolEnum.Rest, AnalyticsProtocolEnum.S3, AnalyticsProtocolEnum.Resp, AnalyticsProtocolEnum.Websocket
                };
                for (int i = 0; i < 2100; i++)
                {
                    AnalyticsSeriesHandle h = recorder.GetSeries(protocols[i % protocols.Length], "storm:operation:" + i.ToString("D6"));
                    for (int cls = 0; cls < 3; cls++) recorder.Record(h, (AnalyticsStatusClassEnum)cls, 0, 1000, 2000, 10, 20);
                }
                for (int i = 0; i < 600; i++)
                {
                    recorder.RecordContainer("ctr_storm_" + i.ToString("D6"), protocols[i % protocols.Length], AnalyticsStatusClassEnum.Success, 0, 1000, 1, 1);
                }
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                long reported = recorder.EstimatedBytes;
                GC.KeepAlive(recorder);

                Check.Equal(2000, recorder.SeriesCount, "series capped");
                Check.Equal(100L, recorder.OverflowedSeries, "overflow counted");
                // Everything the recorder holds was allocated on this thread, so the bytes allocated (which also
                // include the test's own operation strings and the garbage of grown arrays) bound what it retains.
                Check.True(allocated <= reported * 1.10 + 262144, "allocated " + allocated + " bytes within reported " + reported);
                Check.True(reported <= allocated * 1.10 + 262144, "reported " + reported + " bytes not above what was allocated " + allocated);
                long ceiling = 8192 + (2000L + protocols.Length) * 3 * settings.ResolveRecorderStripes() * 5100 + 4000000;
                Check.True(reported <= ceiling, "reported bytes under the theoretical ceiling");
            }));

            cases.Add(AsyncCase("Flusher-Rollover", "Flusher completes each minute once, in order, at the minute boundary", async ct =>
            {
                AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                CollectingConsumer consumer = new CollectingConsumer();
                AnalyticsSeriesHandle h = recorder.GetSeries(AnalyticsProtocolEnum.Resp, "GET");
                using (AnalyticsMinuteFlusher flusher = new AnalyticsMinuteFlusher(recorder, consumer, BaseMinute))
                {
                    for (int minute = 0; minute < 3; minute++)
                    {
                        for (int quarter = 1; quarter <= 4; quarter++)
                        {
                            for (int i = 0; i < minute + 1; i++) recorder.Record(h, AnalyticsStatusClassEnum.Success, 0, 0, 0, 0, 0);
                            await flusher.FlushAsync(BaseMinute.AddMinutes(minute).AddSeconds(quarter * 15).AddMilliseconds(40), ct).ConfigureAwait(false);
                        }
                        Check.Equal(minute + 1, consumer.Completed.Count, "minute " + minute + " completed at its boundary");
                    }

                    Check.Equal(BaseMinute, consumer.Completed[0].BucketUtc, "first minute");
                    Check.Equal(BaseMinute.AddMinutes(1), consumer.Completed[1].BucketUtc, "second minute");
                    Check.Equal(BaseMinute.AddMinutes(2), consumer.Completed[2].BucketUtc, "third minute");
                    for (int m = 0; m < 3; m++)
                    {
                        Check.True(consumer.Completed[m].IsComplete, "complete flag");
                        Check.Equal(4L * (m + 1), consumer.Completed[m].RequestCount, "records of minute " + m + " attributed to it");
                    }
                    Check.Equal(0, consumer.Open.Count, "open minute not published by default");

                    recorder.Record(h, AnalyticsStatusClassEnum.Success, 0, 0, 0, 0, 0);
                    await flusher.FlushAsync(BaseMinute.AddMinutes(3).AddSeconds(10), ct).ConfigureAwait(false);
                    AnalyticsMinuteRollup? open = await flusher.SnapshotOpenMinuteAsync(ct).ConfigureAwait(false);
                    Check.NotNull(open, "an open minute exists");
                    Check.Equal(1L, open!.RequestCount, "open snapshot");
                    Check.False(open.IsComplete, "open snapshot not complete");

                    await flusher.CompleteAsync(BaseMinute.AddMinutes(3).AddSeconds(20), ct).ConfigureAwait(false);
                    Check.Equal(4, consumer.Completed.Count, "shutdown completes the open minute");
                    Check.Equal(1L, consumer.Completed[3].RequestCount, "shutdown minute count");

                    await flusher.FlushAsync(BaseMinute.AddMinutes(3).AddSeconds(30), ct).ConfigureAwait(false);
                    await flusher.FlushAsync(BaseMinute.AddMinutes(4).AddSeconds(1), ct).ConfigureAwait(false);
                    Check.Equal(4, consumer.Completed.Count, "nothing completes before the next boundary");
                    await flusher.FlushAsync(BaseMinute.AddMinutes(5), ct).ConfigureAwait(false);
                    Check.Equal(5, consumer.Completed.Count, "the next minute completes at its boundary");
                    Check.Equal(BaseMinute.AddMinutes(4), consumer.Completed[4].BucketUtc, "a completed minute is never reopened");
                    for (int m = 1; m < consumer.Completed.Count; m++)
                    {
                        Check.True(consumer.Completed[m].BucketUtc > consumer.Completed[m - 1].BucketUtc, "minutes ascend and never repeat");
                    }
                }
            }));

            cases.Add(AsyncCase("Flusher-Attribution", "A late flush attributes its interval to the midpoint's minute", async ct =>
            {
                AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                CollectingConsumer consumer = new CollectingConsumer();
                AnalyticsSeriesHandle h = recorder.GetSeries(AnalyticsProtocolEnum.Rest, "GET /");
                using (AnalyticsMinuteFlusher flusher = new AnalyticsMinuteFlusher(recorder, consumer, BaseMinute.AddSeconds(45)))
                {
                    recorder.Record(h, AnalyticsStatusClassEnum.Success, 0, 0, 0, 0, 0);
                    await flusher.FlushAsync(BaseMinute.AddMinutes(1).AddSeconds(2), ct).ConfigureAwait(false);
                    Check.Equal(1, consumer.Completed.Count, "late boundary flush completes the minute");
                    Check.Equal(BaseMinute, consumer.Completed[0].BucketUtc, "records before the boundary stay in their minute");
                    Check.Equal(1L, consumer.Completed[0].RequestCount, "count");

                    recorder.Record(h, AnalyticsStatusClassEnum.Success, 0, 0, 0, 0, 0);
                    await flusher.FlushAsync(BaseMinute.AddMinutes(1).AddSeconds(15), ct).ConfigureAwait(false);
                    recorder.Record(h, AnalyticsStatusClassEnum.Success, 0, 0, 0, 0, 0);
                    await flusher.FlushAsync(BaseMinute.AddMinutes(1).AddSeconds(5), ct).ConfigureAwait(false);
                    await flusher.FlushAsync(BaseMinute.AddMinutes(2), ct).ConfigureAwait(false);
                    Check.Equal(2, consumer.Completed.Count, "a clock step backwards does not reopen a minute");
                    Check.Equal(2L, consumer.Completed[1].RequestCount, "records after a backwards step stay in the open minute");

                    Check.Equal(BaseMinute.AddSeconds(15), AnalyticsMinuteFlusher.GetNextFlushUtc(BaseMinute, 15), "next 15 s flush");
                    Check.Equal(BaseMinute.AddSeconds(30), AnalyticsMinuteFlusher.GetNextFlushUtc(BaseMinute.AddSeconds(15), 15), "on a boundary moves to the next");
                    Check.Equal(BaseMinute.AddMinutes(1), AnalyticsMinuteFlusher.GetNextFlushUtc(BaseMinute.AddSeconds(56), 7), "the minute boundary comes before the next 7 s step");
                    Check.Equal(BaseMinute.AddSeconds(7), AnalyticsMinuteFlusher.GetNextFlushUtc(BaseMinute.AddSeconds(1), 7), "7 s steps restart each minute");
                }
            }));

            cases.Add(AsyncCase("Flusher-Consumer", "Consumer failures keep completed minutes queued; open minutes publish on request", async ct =>
            {
                AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                CollectingConsumer consumer = new CollectingConsumer();
                AnalyticsSeriesHandle h = recorder.GetSeries(AnalyticsProtocolEnum.McpHttp, "pepperx_get");
                using (AnalyticsMinuteFlusher flusher = new AnalyticsMinuteFlusher(recorder, consumer, BaseMinute))
                {
                    flusher.MaxPendingMinutes = 2;
                    consumer.Fail = true;
                    for (int m = 1; m <= 4; m++)
                    {
                        recorder.Record(h, AnalyticsStatusClassEnum.Success, 0, 0, 0, 0, 0);
                        await Check.ThrowsAsync<InvalidOperationException>(() => flusher.FlushAsync(BaseMinute.AddMinutes(m), ct), "consumer failure surfaces").ConfigureAwait(false);
                    }
                    Check.Equal(2, flusher.PendingMinutes, "pending bounded");
                    Check.Equal(2L, flusher.DroppedMinutes, "oldest dropped and counted");

                    consumer.Fail = false;
                    flusher.PublishOpenMinute = true;
                    recorder.Record(h, AnalyticsStatusClassEnum.ClientError, 0, 0, 0, 0, 0);
                    await flusher.FlushAsync(BaseMinute.AddMinutes(4).AddSeconds(15), ct).ConfigureAwait(false);
                    Check.Equal(2, consumer.Completed.Count, "queued minutes delivered after recovery");
                    Check.Equal(BaseMinute.AddMinutes(2), consumer.Completed[0].BucketUtc, "oldest kept minute first");
                    Check.Equal(BaseMinute.AddMinutes(3), consumer.Completed[1].BucketUtc, "then the next");
                    Check.Equal(0, flusher.PendingMinutes, "queue drained");
                    Check.Equal(1, consumer.Open.Count, "open minute published");
                    Check.Equal(BaseMinute.AddMinutes(4), consumer.Open[0].BucketUtc, "open minute bucket");
                    Check.Equal(1L, consumer.Open[0].RequestCount, "open minute count");
                }
            }));

            cases.Add(Case("Cube-Rows", "Cube rows equal the sum of the detail rows", () =>
            {
                AnalyticsRecorder recorder = new AnalyticsRecorder(new AnalyticsSettings());
                Random random = new Random(77);
                AnalyticsProtocolEnum[] protocols = new AnalyticsProtocolEnum[] { AnalyticsProtocolEnum.Rest, AnalyticsProtocolEnum.Resp, AnalyticsProtocolEnum.S3 };
                for (int i = 0; i < 20000; i++)
                {
                    AnalyticsSeriesHandle h = recorder.GetSeries(protocols[random.Next(3)], "op" + random.Next(5));
                    long total = random.NextInt64(0, Stopwatch.Frequency);
                    recorder.Record(h, (AnalyticsStatusClassEnum)random.Next(3), 0, total / 2, total, random.Next(1000), random.Next(100000));
                }
                AnalyticsMinuteRollup minute = new AnalyticsMinuteRollup(BaseMinute);
                recorder.DrainInto(minute);
                List<AnalyticsSeriesRollup> cube = minute.BuildCubeRows();
                Check.Equal(12, cube.Count, "three protocols and All, three classes each");

                foreach (AnalyticsSeriesRollup row in cube)
                {
                    Check.Equal(String.Empty, row.Operation, "cube operation is empty");
                    AnalyticsSeriesRollup expected = new AnalyticsSeriesRollup(row.Protocol, String.Empty, row.StatusClass);
                    foreach (AnalyticsSeriesRollup detail in minute.Series)
                    {
                        if (detail.StatusClass != row.StatusClass) continue;
                        if (row.Protocol != AnalyticsProtocolEnum.All && detail.Protocol != row.Protocol) continue;
                        expected.Merge(detail);
                    }
                    Check.Equal(expected.RequestCount, row.RequestCount, row.Protocol + "/" + row.StatusClass + " count");
                    Check.Equal(expected.BytesIn, row.BytesIn, row.Protocol + "/" + row.StatusClass + " bytes in");
                    Check.True(expected.Total.ContentEquals(row.Total), row.Protocol + "/" + row.StatusClass + " total histogram");
                    Check.True(expected.ResponseSize.ContentEquals(row.ResponseSize), row.Protocol + "/" + row.StatusClass + " response size histogram");
                }
                Check.Equal(20000L, minute.RequestCount, "every record in the detail rows");
            }));

            cases.Add(Case("Connections", "Connection counters: current, exact peak, opens and closes per drain", () =>
            {
                AnalyticsSettings settings = new AnalyticsSettings();
                settings.Enabled = false;
                AnalyticsRecorder recorder = new AnalyticsRecorder(settings);
                for (int i = 0; i < 5; i++) recorder.ConnectionOpened(AnalyticsProtocolEnum.Resp);
                for (int i = 0; i < 3; i++) recorder.ConnectionClosed(AnalyticsProtocolEnum.Resp);
                recorder.ConnectionOpened(AnalyticsProtocolEnum.Websocket);
                Check.Equal(2L, recorder.GetConnectionCount(AnalyticsProtocolEnum.Resp), "current while disabled");

                AnalyticsConnectionSnapshot first = recorder.DrainConnections(AnalyticsProtocolEnum.Resp);
                Check.Equal(2L, first.Current, "current");
                Check.Equal(5L, first.Peak, "peak");
                Check.Equal(5L, first.Opened, "opened");
                Check.Equal(3L, first.Closed, "closed");

                AnalyticsConnectionSnapshot second = recorder.DrainConnections(AnalyticsProtocolEnum.Resp);
                Check.Equal(2L, second.Peak, "peak restarts at the current count");
                Check.Equal(0L, second.Opened, "opened reset");
                Check.Equal(1L, recorder.DrainConnections(AnalyticsProtocolEnum.Websocket).Current, "protocols are separate");

                Parallel.For(0, 64, _ =>
                {
                    for (int i = 0; i < 1000; i++)
                    {
                        recorder.ConnectionOpened(AnalyticsProtocolEnum.McpTcp);
                        recorder.ConnectionClosed(AnalyticsProtocolEnum.McpTcp);
                    }
                });
                AnalyticsConnectionSnapshot burst = recorder.DrainConnections(AnalyticsProtocolEnum.McpTcp);
                Check.Equal(0L, burst.Current, "balanced under concurrency");
                Check.Equal(64000L, burst.Opened, "opened under concurrency");
                Check.True(burst.Peak >= 1 && burst.Peak <= 64, "peak within thread count");
            }));

            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Analytics recorder and minute flusher (T-ANL-13 to 22)",
                cases: cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string description, Action body)
        {
            return new TestCaseDescriptor(SuiteId, id, description, _ =>
            {
                body();
                return Task.CompletedTask;
            });
        }

        private static TestCaseDescriptor AsyncCase(string id, string description, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, description, body);
        }

        private static Expected[] RunThreads(AnalyticsRecorder recorder, AnalyticsSeriesHandle[] series, int threadCount, TimeSpan duration, List<AnalyticsMinuteRollup>? drains)
        {
            Expected[] expected = new Expected[series.Length * 3];
            for (int i = 0; i < expected.Length; i++) expected[i] = new Expected();
            object merge = new object();
            Barrier barrier = new Barrier(threadCount + (drains != null ? 1 : 0));
            long stopAt = 0;
            Thread[] threads = new Thread[threadCount];
            for (int t = 0; t < threadCount; t++)
            {
                int seed = t;
                threads[t] = new Thread(() =>
                {
                    Expected[] local = new Expected[expected.Length];
                    for (int i = 0; i < local.Length; i++) local[i] = new Expected();
                    Random random = new Random(1300 + seed);
                    barrier.SignalAndWait();
                    long deadline = Volatile.Read(ref stopAt);
                    int n = 0;
                    while ((n & 255) != 0 || Stopwatch.GetTimestamp() < deadline)
                    {
                        int s = random.Next(series.Length);
                        int cls = random.Next(3);
                        long ttfb = random.NextInt64(0, Stopwatch.Frequency / 10);
                        long total = ttfb + random.NextInt64(0, Stopwatch.Frequency / 10);
                        long bytesIn = random.Next(0, 4096);
                        long bytesOut = random.Next(0, 1 << 20);
                        recorder.Record(series[s], (AnalyticsStatusClassEnum)cls, 1000, 1000 + ttfb, 1000 + total, bytesIn, bytesOut);
                        Expected e = local[s * 3 + cls];
                        e.Count++;
                        e.BytesIn += bytesIn;
                        e.BytesOut += bytesOut;
                        e.TtfbSum += AnalyticsRecorder.TicksToMicroseconds(ttfb);
                        e.TotalSum += AnalyticsRecorder.TicksToMicroseconds(total);
                        e.TotalMax = Math.Max(e.TotalMax, AnalyticsRecorder.TicksToMicroseconds(total));
                        n++;
                    }
                    lock (merge)
                    {
                        for (int i = 0; i < local.Length; i++)
                        {
                            expected[i].Count += local[i].Count;
                            expected[i].BytesIn += local[i].BytesIn;
                            expected[i].BytesOut += local[i].BytesOut;
                            expected[i].TtfbSum += local[i].TtfbSum;
                            expected[i].TotalSum += local[i].TotalSum;
                            expected[i].TotalMax = Math.Max(expected[i].TotalMax, local[i].TotalMax);
                        }
                    }
                });
            }

            Volatile.Write(ref stopAt, Stopwatch.GetTimestamp() + (long)(duration.TotalSeconds * Stopwatch.Frequency) + Stopwatch.Frequency / 2);
            foreach (Thread t in threads) t.Start();

            if (drains != null)
            {
                barrier.SignalAndWait();
                while (true)
                {
                    bool alive = false;
                    foreach (Thread t in threads) alive |= t.IsAlive;
                    AnalyticsMinuteRollup d = new AnalyticsMinuteRollup(BaseMinute);
                    recorder.DrainInto(d);
                    drains.Add(d);
                    if (!alive) break;
                    Thread.Sleep(5);
                }
            }

            foreach (Thread t in threads) t.Join();
            return expected;
        }

        private static void CheckExpected(AnalyticsMinuteRollup minute, Expected[] expected, AnalyticsSeriesHandle[] series)
        {
            long all = 0;
            for (int s = 0; s < series.Length; s++)
            {
                for (int cls = 0; cls < 3; cls++)
                {
                    Expected e = expected[s * 3 + cls];
                    AnalyticsSeriesRollup row = minute.GetOrAddSeries(series[s].Protocol, series[s].Operation, (AnalyticsStatusClassEnum)cls);
                    string label = series[s].Operation + "/" + (AnalyticsStatusClassEnum)cls;
                    Check.Equal(e.Count, row.RequestCount, label + " count");
                    Check.Equal(e.Count, row.Total.Count, label + " total histogram count");
                    Check.Equal(e.Count, row.Ttfb.Count, label + " ttfb histogram count");
                    Check.Equal(e.Count, row.RequestSize.Count, label + " request size histogram count");
                    Check.Equal(e.Count, row.ResponseSize.Count, label + " response size histogram count");
                    Check.Equal(e.BytesIn, row.BytesIn, label + " bytes in");
                    Check.Equal(e.BytesOut, row.BytesOut, label + " bytes out");
                    Check.Equal(e.BytesIn, row.RequestSize.Sum, label + " request size sum");
                    Check.Equal(e.TtfbSum, row.TtfbSumUs, label + " ttfb sum");
                    Check.Equal(e.TotalSum, row.TotalSumUs, label + " total sum");
                    Check.Equal(e.TotalMax, row.TotalMaxUs, label + " total max");
                    all += e.Count;
                }
            }
            Check.True(all > 0, "something recorded");
            Check.Equal(all, minute.RequestCount, "grand total");
        }

        #endregion

        #region Private-Classes

        private sealed class Expected
        {
            public long Count;
            public long BytesIn;
            public long BytesOut;
            public long TtfbSum;
            public long TotalSum;
            public long TotalMax;
        }

        private sealed class CollectingConsumer : IAnalyticsMinuteConsumer
        {
            public readonly List<AnalyticsMinuteRollup> Completed = new List<AnalyticsMinuteRollup>();
            public readonly List<AnalyticsMinuteRollup> Open = new List<AnalyticsMinuteRollup>();
            public bool Fail = false;

            public Task WriteMinuteAsync(AnalyticsMinuteRollup minute, CancellationToken token)
            {
                if (Fail) throw new InvalidOperationException("consumer unavailable");
                if (minute.IsComplete) Completed.Add(minute);
                else Open.Add(minute.Clone());
                return Task.CompletedTask;
            }
        }

        #endregion
    }
}

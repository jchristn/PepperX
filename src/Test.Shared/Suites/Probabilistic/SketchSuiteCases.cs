namespace Test.Shared.Suites.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Probabilistic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// Case builders shared by the five probabilistic suites.
    /// </summary>
    internal static class SketchSuiteCases
    {
        #region Internal-Members

        internal const string NeedsEngine = "Needs engine integration (M11B-03)";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// One case per captured script: the script replayed in Memory and Durable style, RESP2 and RESP3.
        /// </summary>
        internal static void AddVectorCases(List<TestCaseDescriptor> cases, string suite, string family, ref int number)
        {
            foreach (SketchVectors.VectorScript script in SketchVectors.ForFamily(family))
            {
                SketchVectors.VectorScript s = script;
                cases.Add(Case(suite, family, ref number, "Redis vectors " + s.Id + ": " + s.Name, async ct =>
                {
                    await SketchVectors.ReplayAsync(s, false, ReplyProtocolEnum.Resp2, ct).ConfigureAwait(false);
                    await SketchVectors.ReplayAsync(s, false, ReplyProtocolEnum.Resp3, ct).ConfigureAwait(false);
                    await SketchVectors.ReplayAsync(s, true, ReplyProtocolEnum.Resp2, ct).ConfigureAwait(false);
                    await SketchVectors.ReplayAsync(s, true, ReplyProtocolEnum.Resp3, ct).ConfigureAwait(false);
                }));
            }
        }

        /// <summary>
        /// Envelope and snapshot round trips of a sketch built by commands.
        /// </summary>
        internal static void AddEnvelopeCases(List<TestCaseDescriptor> cases, string suite, string family, ref int number, string[][] build)
        {
            cases.Add(Case(suite, family, ref number, "Envelope JSON round trip keeps the sketch and INFO fields", async ct =>
            {
                ProbabilisticSketch sketch = await BuildAsync(build, ct).ConfigureAwait(false);
                SketchEnvelope envelope = new SketchEnvelope(sketch);
                byte[] json = ValueEnvelopeWriter.Write(envelope);
                ValueEnvelope back = ValueEnvelopeReader.Read(json, 64L * 1024 * 1024);
                SketchEnvelope k = (SketchEnvelope)back;
                Check.Equal(sketch.ValueType, k.ValueType, "type");
                Check.True(sketch.GetImage().AsSpan().SequenceEqual(k.Sketch.GetImage()), "image");
                Check.Equal(sketch.GetParametersJson(), k.Sketch.GetParametersJson(), "parameters");
                Check.Equal(sketch.GetCountersJson(), k.Sketch.GetCountersJson(), "counters");
                Check.Equal(Fields(envelope), Fields(k), "INFO fields");
                Check.Equal(sketch.MemberCount, k.Count, "count");
                string text = System.Text.Encoding.UTF8.GetString(json);
                Check.True(text.Contains("\"Info\":{", StringComparison.Ordinal), "INFO object present");
                Check.True(text.StartsWith("{\"Type\":", StringComparison.Ordinal), "Type first");
            }));
            cases.Add(Case(suite, family, ref number, "Value snapshot round trip", async ct =>
            {
                ProbabilisticSketch sketch = await BuildAsync(build, ct).ConfigureAwait(false);
                byte[] snapshot = ValueSnapshotCodec.Encode(new SketchEnvelope(sketch));
                SketchEnvelope k = (SketchEnvelope)ValueSnapshotCodec.Decode(snapshot);
                Check.True(sketch.GetImage().AsSpan().SequenceEqual(k.Sketch.GetImage()), "image");
                Check.Equal(sketch.GetParametersJson(), k.Sketch.GetParametersJson(), "parameters");
                Check.Equal(sketch.GetCountersJson(), k.Sketch.GetCountersJson(), "counters");
                byte[] corrupt = (byte[])snapshot.Clone();
                Array.Resize(ref corrupt, corrupt.Length - 1);
                Check.Throws<PepperX.Core.Exceptions.ExtentCorruptException>(() => ValueSnapshotCodec.Decode(corrupt), "truncated snapshot rejected");
            }));
            cases.Add(Case(suite, family, ref number, "Durable pages and accounting", async ct =>
            {
                ProbabilisticSketch sketch = await BuildAsync(build, ct).ConfigureAwait(false);
                long pages = (sketch.ImageLength + sketch.Pages.PageSizeBytes - 1) / sketch.Pages.PageSizeBytes;
                Check.Equal(pages, sketch.PageCount, "page count");
                long total = 0;
                for (long p = 0; p < sketch.PageCount; p++) total += sketch.GetPage(p).Length;
                Check.Equal(sketch.ImageLength, total, "pages cover the image");
                Check.True(sketch.AllocatedBytes > 0, "allocated bytes");
                byte[] blob = SketchStorage.EncodeBlob(sketch);
                ProbabilisticSketch back = SketchStorage.DecodeBlob(sketch.ValueType, blob, null);
                Check.True(sketch.GetImage().AsSpan().SequenceEqual(back.GetImage()), "blob image");
                Check.Equal(sketch.AllocatedBytes, back.AllocatedBytes, "allocated bytes survive");
            }));
        }

        /// <summary>
        /// A write on a large sketch with 64 KiB pages: the Durable harness persists only the dirty pages, at most
        /// <paramref name="maxPages"/> of them, and the reloaded image still equals the live one.
        /// </summary>
        internal static void AddDirtyPageCase(List<TestCaseDescriptor> cases, string suite, string family, ref int number, string[] create, string[] write, int maxPages)
        {
            cases.Add(Case(suite, family, ref number, "Durable: one write persists only its dirty pages (64 KiB pages)", async ct =>
            {
                int saved = SketchPageTracker.DefaultPageSizeBytes;
                SketchPageTracker.DefaultPageSizeBytes = 65536;
                try
                {
                    SketchHarness harness = new SketchHarness(true);
                    await RunAsync(harness, new string[][] { create }, ct).ConfigureAwait(false);
                    ProbabilisticSketch? sketch = harness.Peek("k");
                    Check.NotNull(sketch, "created");
                    Check.True(sketch!.PageCount > maxPages * 2, "the sketch spans many pages (" + sketch.PageCount + ")");
                    long before = harness.PagesWritten;
                    List<string> replies = await RunAsync(harness, new string[][] { write }, ct).ConfigureAwait(false);
                    Check.False(replies[0].StartsWith("-", StringComparison.Ordinal), "write succeeded: " + replies[0]);
                    long written = harness.PagesWritten - before;
                    Check.True(written >= 1 && written <= maxPages, "pages written: " + written);
                }
                finally
                {
                    SketchPageTracker.DefaultPageSizeBytes = saved;
                }
            }));
        }

        internal static void AddSkips(List<TestCaseDescriptor> cases, string suite, string family, ref int number, string[] names)
        {
            foreach (string name in names)
            {
                string id = "T-" + family + "-" + (number++).ToString("D2");
                cases.Add(new TestCaseDescriptor(suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: NeedsEngine));
            }
        }

        internal static TestCaseDescriptor Case(string suite, string family, ref int number, string name, Func<CancellationToken, Task> body)
        {
            string id = "T-" + family + "-" + (number++).ToString("D2");
            return new TestCaseDescriptor(suite, id, id + ": " + name, body);
        }

        /// <summary>
        /// Run commands against a fresh Memory harness and return the sketch at key <c>k</c>.
        /// </summary>
        internal static async Task<ProbabilisticSketch> BuildAsync(string[][] commands, CancellationToken token)
        {
            SketchHarness harness = new SketchHarness(false);
            await RunAsync(harness, commands, token).ConfigureAwait(false);
            ProbabilisticSketch? sketch = harness.Peek("k");
            if (sketch == null) throw new InvalidOperationException("The commands did not create key k.");
            return sketch;
        }

        internal static async Task<List<string>> RunAsync(SketchHarness harness, string[][] commands, CancellationToken token)
        {
            ISketchTestEngine engine = SketchTestEngine.Create(harness);
            PepperX.Core.DataTypes.Engine.DataTypeContext context = new PepperX.Core.DataTypes.Engine.DataTypeContext(new PepperX.Core.DataTypes.Engine.DataTypeContainer("c", "c", 0));
            List<string> replies = new List<string>();
            foreach (string[] c in commands)
            {
                byte[][] args = new byte[c.Length][];
                for (int i = 0; i < c.Length; i++) args[i] = System.Text.Encoding.UTF8.GetBytes(c[i]);
                replies.Add(await SketchVectors.ExecuteAsync(harness, engine, context, args, token).ConfigureAwait(false));
            }
            return replies;
        }

        #endregion

        #region Private-Methods

        private static string Fields(SketchEnvelope e)
        {
            List<string> parts = new List<string>();
            foreach (SketchInfoField f in e.InfoFields()) parts.Add(f.Name + "=" + (f.IsNull ? "null" : f.IsDouble ? f.Double.ToString("R") : f.Integer.ToString()));
            return String.Join(",", parts);
        }

        #endregion
    }
}

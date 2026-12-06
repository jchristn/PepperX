namespace Test.Shared.Suites.Vectors
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.DataTypes.Vectors;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using Touchstone.Core;

    /// <summary>
    /// Helpers for T-VEC: running vector set commands through the parser, an in-test engine, and the reply mappers,
    /// and replaying commands captured from the reference Redis.
    /// </summary>
    internal static class VectorKit
    {
        internal const string Suite = "VectorSet";

        internal const string EngineSkip = "Needs engine integration (M11D-02)";

        /// <summary>
        /// A case that needs nothing external.
        /// </summary>
        internal static TestCaseDescriptor Fixed(string id, string name, Action body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ =>
            {
                body();
                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// An asynchronous case.
        /// </summary>
        internal static TestCaseDescriptor Async(string id, string name, Func<Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ => body());
        }

        /// <summary>
        /// A case skipped until the engines integrate vector sets.
        /// </summary>
        internal static TestCaseDescriptor Skipped(string id, string name)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: EngineSkip);
        }

        /// <summary>
        /// Arguments as the RESP layer passes them; <c>@f:</c> arguments become FP32 blobs.
        /// </summary>
        internal static CommandArguments Args(params string[] args)
        {
            List<ReadOnlyMemory<byte>> list = new List<ReadOnlyMemory<byte>>(args.Length);
            foreach (string a in args)
            {
                if (a.StartsWith("@f:", StringComparison.Ordinal))
                {
                    string[] parts = a.Substring(3).Split(',');
                    float[] values = new float[parts.Length];
                    for (int i = 0; i < parts.Length; i++) values[i] = Single.Parse(parts[i], CultureInfo.InvariantCulture);
                    list.Add(VectorQuantizer.ToFp32(values));
                }
                else
                {
                    list.Add(Encoding.UTF8.GetBytes(a));
                }
            }
            return new CommandArguments(list);
        }

        /// <summary>
        /// Run one command against an engine and render the reply as wire text (errors included).
        /// </summary>
        internal static async Task<string> RunAsync(VectorTestEngine engine, ReplyProtocolEnum protocol, params string[] args)
        {
            CommandReply reply = await ReplyAsync(engine, protocol, args).ConfigureAwait(false);
            return CommandReplyWire.Render(reply, protocol);
        }

        /// <summary>
        /// Run one command against an engine and return the reply.
        /// </summary>
        internal static async Task<CommandReply> ReplyAsync(VectorTestEngine engine, ReplyProtocolEnum protocol, params string[] args)
        {
            try
            {
                if (args.Length >= 3 && String.Equals(args[0], "SET", StringComparison.OrdinalIgnoreCase))
                {
                    engine.SetString(args[1], Encoding.UTF8.GetBytes(args[2]));
                    return CommandReply.Ok;
                }
                if (args.Length == 2 && String.Equals(args[0], "EXISTS", StringComparison.OrdinalIgnoreCase))
                {
                    return CommandReply.Int(engine.Exists(args[1]) ? 1 : 0);
                }
                DataTypeCommand? command;
                if (!VectorSetCommandParser.TryParse(Args(args), out command) || command == null)
                {
                    throw new InvalidOperationException("Not a vector set command: " + args[0]);
                }
                DataTypeContext context = new DataTypeContext(new DataTypeContainer("c-vec", "vec")) { ReplyProtocol = protocol };
                return await command.ExecuteAsync(VectorEngineProxy.Create(engine), context).ConfigureAwait(false);
            }
            catch (CommandException e)
            {
                return CommandReply.Error(e.Message);
            }
        }

        /// <summary>
        /// Run a command and return its reply text, failing on an error reply.
        /// </summary>
        internal static async Task<CommandReply> OkAsync(VectorTestEngine engine, params string[] args)
        {
            CommandReply reply = await ReplyAsync(engine, ReplyProtocolEnum.Resp3, args).ConfigureAwait(false);
            Check.False(reply.IsError, String.Join(" ", args) + " failed: " + reply.AsString());
            return reply;
        }

        /// <summary>
        /// Replay a captured case against a fresh engine for one protocol, comparing replies.
        /// </summary>
        internal static async Task ReplayAsync(VectorCaptureCase capture, ReplyProtocolEnum protocol)
        {
            VectorTestEngine engine = new VectorTestEngine { Seed = 1105 };
            bool tolerant = capture.Name.StartsWith("NOQUANT", StringComparison.Ordinal);
            int index = 0;
            foreach (VectorCaptureStep step in capture.Steps)
            {
                string actual = await RunAsync(engine, protocol, step.Args).ConfigureAwait(false);
                string expected = protocol == ReplyProtocolEnum.Resp2 ? step.Resp2 : step.Resp3;
                if (step.Mode == 2)
                {
                    actual = MaskInfo(actual);
                    expected = MaskInfo(expected);
                }
                if (step.Mode != 1 && !(tolerant && WithinOneUlp(expected, actual)))
                {
                    Check.Equal(CommandReplyWire.Escape(expected), CommandReplyWire.Escape(actual),
                        protocol + " step " + index + ": " + Describe(step.Args));
                }
                index++;
            }
        }

        /// <summary>
        /// Uniform random vector components in [-1, 1].
        /// </summary>
        internal static float[] RandomVector(Random rnd, int dim)
        {
            float[] v = new float[dim];
            for (int i = 0; i < dim; i++) v[i] = (float)(rnd.NextDouble() * 2 - 1);
            return v;
        }

        /// <summary>
        /// Element name bytes.
        /// </summary>
        internal static byte[] Name(string s)
        {
            return Encoding.UTF8.GetBytes(s);
        }

        /// <summary>
        /// Text of bytes.
        /// </summary>
        internal static string Text(byte[] b)
        {
            return Encoding.UTF8.GetString(b);
        }

        /// <summary>
        /// Fraction of the exact top-k found by the approximate search, averaged over queries.
        /// </summary>
        internal static double Recall(VectorSet set, List<float[]> queries, int k)
        {
            double sum = 0;
            foreach (float[] q in queries)
            {
                VectorSimilarityRequest approx = new VectorSimilarityRequest { Vector = q, Count = k };
                VectorSimilarityRequest exact = new VectorSimilarityRequest { Vector = q, Count = k, Truth = true };
                VectorSimilarityResult a = VectorSetOperations.Similarity(set, approx);
                VectorSimilarityResult t = VectorSetOperations.Similarity(set, exact);
                HashSet<string> truth = new HashSet<string>(StringComparer.Ordinal);
                foreach (VectorSimilarityItem item in t.Items) truth.Add(Text(item.Element));
                int hit = 0;
                foreach (VectorSimilarityItem item in a.Items)
                {
                    if (truth.Contains(Text(item.Element))) hit++;
                }
                sum += truth.Count == 0 ? 1 : (double)hit / truth.Count;
            }
            return sum / queries.Count;
        }

        /// <summary>
        /// Whether two replies are identical except for scores that differ by at most one float ulp of the distance
        /// (NOQUANT with AVX2: Redis 8.12.1's float kernel differs from the port in the last bit for a few vectors whose
        /// dimension leaves a remainder of 2 to 15 components after the 16-wide loop; order must still match).
        /// </summary>
        internal static bool WithinOneUlp(string expected, string actual)
        {
            string[] e = expected.Split("\r\n");
            string[] a = actual.Split("\r\n");
            if (e.Length != a.Length) return false;
            for (int i = 0; i < e.Length; i++)
            {
                if (e[i] == a[i]) continue;
                if (e[i].StartsWith("$", StringComparison.Ordinal) && a[i].StartsWith("$", StringComparison.Ordinal)) continue;
                string et = e[i].StartsWith(",", StringComparison.Ordinal) ? e[i].Substring(1) : e[i];
                string at = a[i].StartsWith(",", StringComparison.Ordinal) ? a[i].Substring(1) : a[i];
                double x;
                double y;
                if (!Double.TryParse(et, NumberStyles.Float, CultureInfo.InvariantCulture, out x)) return false;
                if (!Double.TryParse(at, NumberStyles.Float, CultureInfo.InvariantCulture, out y)) return false;
                if (Math.Abs(x - y) > 6e-8) return false;
            }
            return true;
        }

        private static string MaskInfo(string wire)
        {
            wire = Regex.Replace(wire, "(\\+max-level\\r\\n):-?\\d+", "$1:X");
            wire = Regex.Replace(wire, "(\\+vset-uid\\r\\n):-?\\d+", "$1:X");
            return wire;
        }

        private static string Describe(string[] args)
        {
            string text = String.Join(" ", args);
            return text.Length > 200 ? text.Substring(0, 200) + "..." : text;
        }
    }
}

namespace Test.Shared.Suites.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Reflection;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Probabilistic;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// The Redis 8.12.1 reply vectors in <c>Fixtures/Probabilistic/vectors.json</c>, captured once from the reference
    /// Redis (RESP2 and RESP3 wire replies for each step, including the <c>SCANDUMP</c> chunks), and a runner that
    /// replays a script against <see cref="SketchHarness"/> and compares every reply byte for byte.
    /// </summary>
    internal static class SketchVectors
    {
        #region Private-Members

        private static readonly Lazy<Dictionary<string, VectorScript>> _Scripts = new Lazy<Dictionary<string, VectorScript>>(Load);

        #endregion

        #region Internal-Methods

        internal static IEnumerable<VectorScript> ForFamily(string prefix)
        {
            List<VectorScript> list = new List<VectorScript>();
            foreach (VectorScript s in _Scripts.Value.Values)
            {
                if (s.Id.StartsWith(prefix + "-", StringComparison.Ordinal)) list.Add(s);
            }
            list.Sort((a, b) => String.CompareOrdinal(a.Id, b.Id));
            return list;
        }

        /// <summary>
        /// Replay a script in one mode and protocol; throws on the first differing reply.
        /// </summary>
        internal static async Task ReplayAsync(VectorScript script, bool durable, ReplyProtocolEnum protocol, CancellationToken token)
        {
            SketchHarness harness = new SketchHarness(durable);
            ISketchTestEngine engine = SketchTestEngine.Create(harness);
            DataTypeContext context = new DataTypeContext(new DataTypeContainer("c", "c", 0));
            context.ReplyProtocol = protocol;
            for (int i = 0; i < script.Steps.Count; i++)
            {
                VectorStep step = script.Steps[i];
                string expected = protocol == ReplyProtocolEnum.Resp3 ? step.Resp3 : step.Resp2;
                string actual = await ExecuteAsync(harness, engine, context, step.Args, token).ConfigureAwait(false);
                if (!String.Equals(expected, actual, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(script.Id + " step " + (i + 1) + " (" + (durable ? "Durable" : "Memory") + ", " + protocol + ") "
                        + Describe(step.Args) + ": expected " + CommandReplyWire.Escape(Trim(expected)) + " got " + CommandReplyWire.Escape(Trim(actual)));
                }
            }
        }

        internal static async Task<string> ExecuteAsync(SketchHarness harness, ISketchTestEngine engine, DataTypeContext context, byte[][] args, CancellationToken token)
        {
            string name = Encoding.ASCII.GetString(args[0]).ToUpperInvariant();
            if (name == "SET")
            {
                harness.SetOther(Encoding.UTF8.GetString(args[1]));
                return "+OK\r\n";
            }
            if (name == "DEL")
            {
                long n = 0;
                for (int i = 1; i < args.Length; i++) if (harness.Delete(Encoding.UTF8.GetString(args[i]))) n++;
                return ":" + n + "\r\n";
            }
            List<ReadOnlyMemory<byte>> list = new List<ReadOnlyMemory<byte>>();
            foreach (byte[] a in args) list.Add(a);
            try
            {
                DataTypeCommand command = ProbabilisticCommandParser.Parse(list);
                CommandReply reply = await command.ExecuteAsync(engine, context, token).ConfigureAwait(false);
                return CommandReplyWire.Render(reply, context.ReplyProtocol);
            }
            catch (CommandException e)
            {
                return "-" + e.Message + "\r\n";
            }
        }

        #endregion

        #region Private-Methods

        private static string Describe(byte[][] args)
        {
            StringBuilder sb = new StringBuilder();
            foreach (byte[] a in args)
            {
                if (sb.Length > 0) sb.Append(' ');
                string s = Encoding.Latin1.GetString(a);
                sb.Append(s.Length > 40 ? s.Substring(0, 40) + "..." : s);
            }
            return sb.ToString();
        }

        private static string Trim(string s)
        {
            return s.Length > 400 ? s.Substring(0, 400) + "..." : s;
        }

        private static Dictionary<string, VectorScript> Load()
        {
            Dictionary<string, VectorScript> map = new Dictionary<string, VectorScript>(StringComparer.Ordinal);
            using (Stream stream = Open("Fixtures/Probabilistic/vectors.json"))
            using (JsonDocument doc = JsonDocument.Parse(stream))
            {
                foreach (JsonElement s in doc.RootElement.GetProperty("scripts").EnumerateArray())
                {
                    VectorScript script = new VectorScript(s.GetProperty("id").GetString()!, s.GetProperty("name").GetString()!);
                    foreach (JsonElement st in s.GetProperty("steps").EnumerateArray())
                    {
                        List<byte[]> args = new List<byte[]>();
                        foreach (JsonElement a in st.GetProperty("args").EnumerateArray()) args.Add(Encoding.Latin1.GetBytes(a.GetString()!));
                        script.Steps.Add(new VectorStep(args.ToArray(), st.GetProperty("resp2").GetString()!, st.GetProperty("resp3").GetString()!));
                    }
                    map[script.Id] = script;
                }
            }
            return map;
        }

        private static Stream Open(string resource)
        {
            Assembly assembly = typeof(SketchVectors).Assembly;
            Stream? stream = assembly.GetManifestResourceStream(resource);
            if (stream != null) return stream;
            foreach (string name in assembly.GetManifestResourceNames())
            {
                if (String.Equals(name.Replace('\\', '/'), resource, StringComparison.Ordinal))
                {
                    Stream? found = assembly.GetManifestResourceStream(name);
                    if (found != null) return found;
                }
            }
            throw new FileNotFoundException("Fixture resource not found: " + resource);
        }

        #endregion

        #region Internal-Types

        internal sealed class VectorScript
        {
            internal string Id { get; }

            internal string Name { get; }

            internal List<VectorStep> Steps { get; } = new List<VectorStep>();

            internal VectorScript(string id, string name)
            {
                Id = id;
                Name = name;
            }
        }

        internal sealed class VectorStep
        {
            internal byte[][] Args { get; }

            internal string Resp2 { get; }

            internal string Resp3 { get; }

            internal VectorStep(byte[][] args, string resp2, string resp3)
            {
                Args = args;
                Resp2 = resp2;
                Resp3 = resp3;
            }
        }

        #endregion
    }
}

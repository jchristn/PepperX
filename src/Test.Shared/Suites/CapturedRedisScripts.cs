namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.RegularExpressions;
    using Test.Shared.Suites.Probabilistic;
    using Test.Shared.Suites.Vectors;

    /// <summary>
    /// Turns the command sequences captured from Redis 8.12.1 for the Redis 8 types (the JSON, probabilistic, time
    /// series, and vector set fixtures) into <see cref="RedisScript"/>s that <see cref="RedisParityRunner"/> sends
    /// live, over RESP, to the reference Redis and a PepperX target (T-RPS for M11A-03, M11B-04, M11C-03, and
    /// M11D-03). The captured replies are not used as the oracle; the running Redis is. They only choose how a step
    /// is compared: replies that hold wall-clock timestamps compare by type, memory sizes and HNSW internals are
    /// masked, and a multi-path <c>JSON.GET</c> compares by members.
    /// </summary>
    internal static class CapturedRedisScripts
    {
        #region Private-Members

        private const long NowThreshold = 1600000000000;
        private static readonly Regex _Integers = new Regex("(?<=[:,+\\n])-?[0-9]{13,}", RegexOptions.CultureInvariant);

        #endregion

        #region Internal-Methods

        /// <summary>
        /// One JSON fixture block (its RESP2 commands) as a script. Keys are found from the command shapes and
        /// prefixed.
        /// </summary>
        /// <param name="id">Block id.</param>
        /// <param name="block">Captured vectors of the block (both protocols; the RESP2 ones are used).</param>
        /// <returns>Script.</returns>
        internal static RedisScript Json(string id, List<JsonSuite.Vector> block)
        {
            RedisScript script = new RedisScript("T-JSN block " + id + " (" + block[0].Title + ")");
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonSuite.Vector v in block)
            {
                if (v.Protocol != 2) continue;
                foreach (int index in JsonKeyPositions(v.Args)) keys.Add(v.Args[index]);
            }
            foreach (JsonSuite.Vector v in block)
            {
                if (v.Protocol != 2) continue;
                string name = v.Args[0].ToUpperInvariant();
                List<byte[]> args = new List<byte[]>();
                for (int i = 0; i < v.Args.Length; i++)
                {
                    string a = v.Args[i];
                    if (i > 0 && keys.Contains(a) && IsJsonKeyPosition(v.Args, i, keys)) a = "{p}" + a;
                    args.Add(Encoding.UTF8.GetBytes(a));
                }
                RedisCompareModeEnum mode = RedisCompareModeEnum.Exact;
                if (JsonSuite.IsMultiPathGet(v.Args)) mode = RedisCompareModeEnum.JsonMembers;
                if (name == "MEMORY" || (name == "JSON.DEBUG" && v.Args.Length > 1 && v.Args[1].Equals("MEMORY", StringComparison.OrdinalIgnoreCase))) mode = RedisCompareModeEnum.Type;
                script.Add(new RedisScriptStep(args, mode, 0, 0, String.Join(" ", v.Args)));
            }
            return script;
        }

        /// <summary>
        /// One probabilistic fixture script as a parity script (keys carry the <c>px11b:</c> capture prefix).
        /// </summary>
        /// <param name="captured">Captured script.</param>
        /// <returns>Script.</returns>
        internal static RedisScript Sketch(SketchVectors.VectorScript captured)
        {
            RedisScript script = new RedisScript(captured.Id + " (" + captured.Name + ")");
            byte[] from = Encoding.ASCII.GetBytes("px11b:");
            foreach (SketchVectors.VectorStep step in captured.Steps)
            {
                List<byte[]> args = new List<byte[]>();
                foreach (byte[] a in step.Args) args.Add(Replace(a, from));
                script.Add(new RedisScriptStep(args, ModeFor(step.Resp2), 0, 0, Describe(step.Args)));
            }
            return script;
        }

        /// <summary>
        /// One time series fixture group as a parity script. The group runs in database 0, where it was captured
        /// (RedisTimeSeries 8.12.1 looks compaction keys up in database 0, so any other database changes
        /// <c>LATEST</c> and upserts into the past on a series with rules). Keys and the <c>pxtsr_g</c> labels
        /// carry the run's prefix, so label filters only ever see the run's own series.
        /// </summary>
        /// <param name="group">Captured group.</param>
        /// <returns>Script.</returns>
        internal static RedisScript TimeSeries(TimeSeriesReferenceSuite.VectorGroup group)
        {
            RedisScript script = new RedisScript(group.Id + " (" + group.Name + ")");
            script.Database = 0;
            byte[] from = Encoding.ASCII.GetBytes("pxtsr");
            foreach (TimeSeriesReferenceSuite.VectorCommand c in group.Commands)
            {
                List<byte[]> args = new List<byte[]>();
                foreach (string a in c.Args) args.Add(Replace(Encoding.UTF8.GetBytes(a), from));
                string name = c.Args[0].ToUpperInvariant();
                List<string>? masks = name == "TS.INFO" ? new List<string> { "memoryUsage" } : null;
                RedisScriptStep step = new RedisScriptStep(args, ModeFor(c.Resp2), 0, 0, String.Join(" ", c.Args), masks);
                // Recorded Durable deviation (M11C-02): samples are stored without chunks, so the chunk layout is
                // computed and differs from Redis after an upsert splits a chunk or a range delete.
                if (name == "TS.INFO") step.DurableMaskFields = new List<string> { "chunkCount", "Chunks" };
                script.Add(step);
            }
            return script;
        }

        /// <summary>
        /// One vector set capture as a parity script (keys carry the <c>m11d:</c> capture prefix). Steps captured as
        /// "run only" are sent but not compared; VINFO's random <c>max-level</c> and global <c>vset-uid</c> are
        /// masked.
        /// </summary>
        /// <param name="captured">Captured case.</param>
        /// <returns>Script.</returns>
        internal static RedisScript Vector(VectorCaptureCase captured)
        {
            RedisScript script = new RedisScript(captured.Name);
            byte[] from = Encoding.ASCII.GetBytes("m11d:");
            foreach (VectorCaptureStep step in captured.Steps)
            {
                List<byte[]> args = new List<byte[]>();
                PepperX.Core.DataTypes.Parsing.CommandArguments parsed = VectorKit.Args(step.Args);
                for (int i = 0; i < parsed.Count; i++) args.Add(Replace(parsed.Bytes(i), from));
                RedisCompareModeEnum mode = step.Mode == 1 ? RedisCompareModeEnum.Ignore : ModeFor(step.Resp2);
                if (mode == RedisCompareModeEnum.Exact && captured.Name.StartsWith("NOQUANT", StringComparison.Ordinal)) mode = RedisCompareModeEnum.WithinOneUlp;
                if (mode == RedisCompareModeEnum.Exact && TiedScores(step.Args, step.Resp2)) mode = RedisCompareModeEnum.UnorderedPairs;
                List<string>? masks = step.Mode == 2 ? new List<string> { "max-level", "vset-uid" } : null;
                script.Add(new RedisScriptStep(args, mode, 0, 0, String.Join(" ", step.Args), masks));
            }
            return script;
        }

        #endregion

        #region Private-Methods

        private static RedisCompareModeEnum ModeFor(string capturedReply)
        {
            // A reply holding a wall-clock timestamp (an automatic TS.ADD timestamp, for instance) compares by type.
            foreach (Match m in _Integers.Matches(capturedReply))
            {
                long value;
                if (Int64.TryParse(m.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value) && value >= NowThreshold) return RedisCompareModeEnum.Type;
            }
            return RedisCompareModeEnum.Exact;
        }

        private static bool TiedScores(string[] args, string resp2)
        {
            // Elements with equal VSIM scores come back in HNSW traversal order, which Redis does not fix; such
            // replies compare as element and score pairs in any order.
            if (args.Length == 0 || !args[0].Equals("VSIM", StringComparison.OrdinalIgnoreCase)) return false;
            bool scores = false;
            foreach (string a in args)
            {
                if (a.Equals("WITHATTRIBS", StringComparison.OrdinalIgnoreCase)) return false;
                if (a.Equals("WITHSCORES", StringComparison.OrdinalIgnoreCase)) scores = true;
            }
            if (!scores) return false;
            string[] lines = resp2.Split("\r\n");
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            // Lines: *n, then $len, element, $len, score for each pair.
            for (int i = 4; i < lines.Length; i += 4)
            {
                if (!seen.Add(lines[i])) return true;
            }
            return false;
        }

        private static List<int> JsonKeyPositions(string[] args)
        {
            List<int> positions = new List<int>();
            string name = args[0].ToUpperInvariant();
            if (name == "JSON.MGET")
            {
                for (int i = 1; i < args.Length - 1; i++) positions.Add(i);
            }
            else if (name == "JSON.MSET")
            {
                for (int i = 1; i < args.Length; i += 3) positions.Add(i);
            }
            else if (name == "DEL" || name == "EXISTS" || name == "UNLINK" || name == "TOUCH")
            {
                for (int i = 1; i < args.Length; i++) positions.Add(i);
            }
            else if (args.Length > 1 && name != "JSON.DEBUG")
            {
                positions.Add(1);
            }
            else if (name == "JSON.DEBUG" && args.Length > 2)
            {
                positions.Add(2);
            }
            return positions;
        }

        private static bool IsJsonKeyPosition(string[] args, int index, HashSet<string> keys)
        {
            foreach (int p in JsonKeyPositions(args))
            {
                if (p == index) return true;
            }
            return false;
        }

        private static byte[] Replace(byte[] source, byte[] find)
        {
            byte[] with = Encoding.ASCII.GetBytes("{p}");
            List<byte> output = new List<byte>(source.Length + 8);
            int i = 0;
            while (i < source.Length)
            {
                bool match = i + find.Length <= source.Length;
                for (int j = 0; match && j < find.Length; j++) match = source[i + j] == find[j];
                if (match)
                {
                    output.AddRange(with);
                    i += find.Length;
                }
                else
                {
                    output.Add(source[i]);
                    i++;
                }
            }
            return output.ToArray();
        }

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

        #endregion
    }
}

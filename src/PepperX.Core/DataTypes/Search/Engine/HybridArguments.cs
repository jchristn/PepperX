namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// The parsed arguments of <c>FT.HYBRID index SEARCH query [SCORER s] VSIM @field vector [KNN n K k ...]
    /// [RANGE n RADIUS r ...] [COMBINE RRF|LINEAR n ...] [LOAD n field ...] [LIMIT offset num] [PARAMS n k v ...]
    /// [DIALECT d] [TIMEOUT t]</c>.
    /// </summary>
    internal sealed class HybridArguments
    {
        #region Internal-Members

        /// <summary>Text query.</summary>
        internal string Query { get; set; } = "*";

        /// <summary>Text scorer.</summary>
        internal string? Scorer { get; set; } = null;

        /// <summary>Vector attribute.</summary>
        internal string VectorField { get; set; } = String.Empty;

        /// <summary>Vector parameter name (<c>$name</c>), or null for an inline blob.</summary>
        internal string? VectorParam { get; set; } = null;

        /// <summary>Inline vector blob.</summary>
        internal byte[]? VectorBlob { get; set; } = null;

        /// <summary>KNN K.</summary>
        internal int K { get; set; } = 10;

        /// <summary>RANGE radius.</summary>
        internal double? Radius { get; set; } = null;

        /// <summary>LINEAR fusion (else RRF).</summary>
        internal bool Linear { get; set; } = false;

        /// <summary>RRF constant.</summary>
        internal double Constant { get; set; } = 60;

        /// <summary>Fusion window.</summary>
        internal int Window { get; set; } = 20;

        /// <summary>LINEAR text weight.</summary>
        internal double Alpha { get; set; } = 0.3;

        /// <summary>LINEAR vector weight.</summary>
        internal double Beta { get; set; } = 0.7;

        /// <summary>Loaded fields, or null.</summary>
        internal List<string>? Load { get; set; } = null;

        /// <summary>Offset.</summary>
        internal long Offset { get; set; } = 0;

        /// <summary>Limit.</summary>
        internal long Limit { get; set; } = 10;

        /// <summary>Parameters.</summary>
        internal Dictionary<string, byte[]> Parameters { get; set; } = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Parse the arguments after the index name.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <returns>Parsed arguments.</returns>
        internal static HybridArguments Parse(List<byte[]> args)
        {
            HybridArguments h = new HybridArguments();
            bool sawSearch = false;
            bool sawVsim = false;
            int i = 0;
            while (i < args.Count)
            {
                string word = Text(args[i]).ToUpperInvariant();
                i++;
                switch (word)
                {
                    case "SEARCH":
                        h.Query = Text(Need(args, i++, "SEARCH"));
                        sawSearch = true;
                        while (i < args.Count && Is(args[i], "SCORER"))
                        {
                            h.Scorer = Text(Need(args, i + 1, "SCORER"));
                            i += 2;
                        }
                        break;
                    case "VSIM":
                        {
                            string field = Text(Need(args, i++, "VSIM"));
                            h.VectorField = field.StartsWith("@", StringComparison.Ordinal) ? field.Substring(1) : field;
                            byte[] vector = Need(args, i++, "VSIM");
                            if (vector.Length > 1 && vector[0] == (byte)'$') h.VectorParam = Text(vector).Substring(1);
                            else h.VectorBlob = vector;
                            sawVsim = true;
                            if (i < args.Count && (Is(args[i], "KNN") || Is(args[i], "RANGE")))
                            {
                                bool knn = Is(args[i], "KNN");
                                long n = Number(Need(args, i + 1, "KNN"));
                                int end = i + 2 + (int)n;
                                for (int j = i + 2; j + 1 < end && j + 1 < args.Count; j += 2)
                                {
                                    if (knn && Is(args[j], "K")) h.K = (int)Number(args[j + 1]);
                                    if (!knn && Is(args[j], "RADIUS")) h.Radius = Double.Parse(Text(args[j + 1]), CultureInfo.InvariantCulture);
                                }
                                i = end;
                            }
                            break;
                        }
                    case "COMBINE":
                        {
                            string method = Text(Need(args, i++, "COMBINE")).ToUpperInvariant();
                            h.Linear = method == "LINEAR";
                            if (i < args.Count && Int64.TryParse(Text(args[i]), NumberStyles.None, CultureInfo.InvariantCulture, out long n))
                            {
                                int end = i + 1 + (int)n;
                                for (int j = i + 1; j + 1 < end && j + 1 < args.Count; j += 2)
                                {
                                    string name = Text(args[j]).ToUpperInvariant();
                                    double v = Double.Parse(Text(args[j + 1]), CultureInfo.InvariantCulture);
                                    if (name == "CONSTANT") h.Constant = v;
                                    else if (name == "WINDOW") h.Window = (int)v;
                                    else if (name == "ALPHA") h.Alpha = v;
                                    else if (name == "BETA") h.Beta = v;
                                }
                                i = end;
                            }
                            break;
                        }
                    case "LOAD":
                        {
                            h.Load = new List<string>();
                            if (i < args.Count && Text(args[i]) == "*")
                            {
                                i++;
                                break;
                            }
                            long n = Number(Need(args, i++, "LOAD"));
                            for (long j = 0; j < n; j++)
                            {
                                string f = Text(Need(args, i++, "LOAD"));
                                h.Load.Add(f.StartsWith("@", StringComparison.Ordinal) ? f.Substring(1) : f);
                            }
                            break;
                        }
                    case "LIMIT":
                        h.Offset = Number(Need(args, i, "LIMIT"));
                        h.Limit = Number(Need(args, i + 1, "LIMIT"));
                        i += 2;
                        break;
                    case "PARAMS":
                        {
                            long n = Number(Need(args, i++, "PARAMS"));
                            for (long j = 0; j + 1 < n; j += 2)
                            {
                                string name = Text(Need(args, i++, "PARAMS"));
                                h.Parameters[name] = Need(args, i++, "PARAMS");
                            }
                            break;
                        }
                    case "DIALECT":
                    case "TIMEOUT":
                        i++;
                        break;
                    default:
                        throw new CommandException(SearchErrors.ArgUnrecognizedPrefix + "Unknown argument `" + Text(args[i - 1]) + "` in FT.HYBRID");
                }
            }
            if (!sawSearch) throw new CommandException(SearchErrors.ParseArgs("SEARCH argument is required"));
            if (!sawVsim) throw new CommandException(SearchErrors.ParseArgs("VSIM argument is required"));
            return h;
        }

        #endregion

        #region Private-Methods

        private static string Text(byte[] b)
        {
            return Encoding.UTF8.GetString(b);
        }

        private static bool Is(byte[] b, string word)
        {
            return String.Equals(Text(b), word, StringComparison.OrdinalIgnoreCase);
        }

        private static byte[] Need(List<byte[]> args, int index, string what)
        {
            if (index >= args.Count) throw new CommandException(SearchErrors.BadArguments(what, "Expected an argument, but none provided"));
            return args[index];
        }

        private static long Number(byte[] b)
        {
            long n;
            if (!Int64.TryParse(Text(b), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n) || n < 0)
            {
                throw new CommandException(SearchErrors.ParseArgs("Could not convert argument to expected type"));
            }
            return n;
        }

        #endregion
    }
}

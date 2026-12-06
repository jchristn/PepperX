namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>
    /// A GROUPBY reducer (<c>REDUCE name nargs args...</c>). Each group gets its own state from
    /// <see cref="CreateState"/>; rows are added with <see cref="Add"/>; <see cref="Finalize"/> gives the group's value.
    /// Use <see cref="Create"/> to build one from its REDUCE arguments.
    /// </summary>
    public abstract class SearchReducer
    {
        #region Public-Members

        /// <summary>
        /// Every reducer name Redis registers.
        /// </summary>
        public static IReadOnlyList<string> Names { get; } = new string[]
        {
            "COUNT", "SUM", "TOLIST", "MIN", "MAX", "AVG", "COUNT_DISTINCT", "COUNT_DISTINCTISH", "QUANTILE", "STDDEV", "FIRST_VALUE",
            "RANDOM_SAMPLE", "HLL", "HLL_SUM", "COLLECT"
        };

        /// <summary>
        /// Reducer name (upper case).
        /// </summary>
        public abstract string Name { get; }

        /// <summary>
        /// The property the reducer reads (without <c>@</c>), or null for COUNT.
        /// </summary>
        public string? Property { get; protected set; } = null;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build a reducer from its REDUCE arguments (the <c>nargs</c> arguments after the count).
        /// </summary>
        /// <param name="name">Name (case-insensitive).</param>
        /// <param name="args">Arguments.</param>
        /// <param name="error">Error text (with Redis's code prefix), or null.</param>
        /// <returns>Reducer, or null on error.</returns>
        public static SearchReducer? Create(string name, IReadOnlyList<string> args, out string? error)
        {
            if (name == null) throw new ArgumentNullException(nameof(name));
            if (args == null) throw new ArgumentNullException(nameof(args));
            error = null;
            int pos = 0;
            string? key;
            switch (name.ToUpperInvariant())
            {
                case "COUNT":
                    if (args.Count != 0)
                    {
                        error = "SEARCH_ATTR_BAD Count accepts 0 values only";
                        return null;
                    }
                    return new CountReducer();
                case "SUM":
                case "AVG":
                case "MIN":
                case "MAX":
                case "STDDEV":
                case "COUNT_DISTINCT":
                case "COUNT_DISTINCTISH":
                case "TOLIST":
                case "HLL":
                case "HLL_SUM":
                    {
                        // Redis does not reject extra arguments here (they only change the generated alias).
                        if (!GetKey(name, args, ref pos, out key, out error)) return null;
                        switch (name.ToUpperInvariant())
                        {
                            case "SUM": return new SumReducer(key!);
                            case "AVG": return new AvgReducer(key!);
                            case "MIN": return new MinReducer(key!);
                            case "MAX": return new MaxReducer(key!);
                            case "STDDEV": return new StdDevReducer(key!);
                            case "COUNT_DISTINCT": return new CountDistinctReducer(key!);
                            case "COUNT_DISTINCTISH": return new CountDistinctishReducer(key!, false);
                            case "HLL": return new CountDistinctishReducer(key!, true);
                            case "HLL_SUM": return new HllSumReducer(key!);
                            default: return new ToListReducer(key!);
                        }
                    }
                case "QUANTILE":
                    {
                        if (!GetKey(name, args, ref pos, out key, out error)) return null;
                        double pct;
                        if (pos >= args.Count || !Double.TryParse(args[pos], NumberStyles.Float, CultureInfo.InvariantCulture, out pct))
                        {
                            error = "SEARCH_PARSE_ARGS Bad arguments for " + name + ": " + (pos >= args.Count ? "Expected an argument, but none provided" : "Could not convert argument to expected type");
                            return null;
                        }
                        pos++;
                        if (!(pct >= 0 && pct <= 1.0))
                        {
                            error = "SEARCH_PARSE_ARGS Percentage must be between 0.0 and 1.0";
                            return null;
                        }
                        int resolution = 500;
                        if (pos < args.Count)
                        {
                            if (!Int32.TryParse(args[pos], NumberStyles.None, CultureInfo.InvariantCulture, out resolution))
                            {
                                error = "SEARCH_PARSE_ARGS Bad arguments for <resolution>: Could not convert argument to expected type";
                                return null;
                            }
                            pos++;
                            if (resolution < 1 || resolution > 1000)
                            {
                                error = "SEARCH_PARSE_ARGS Invalid resolution";
                                return null;
                            }
                        }
                        if (!EnsureConsumed(name, args, pos, out error)) return null;
                        return new QuantileReducer(key!, pct, resolution);
                    }
                case "FIRST_VALUE":
                    {
                        if (!GetKey(name, args, ref pos, out key, out error)) return null;
                        string? sortKey = null;
                        bool ascending = true;
                        if (pos < args.Count && String.Equals(args[pos], "BY", StringComparison.OrdinalIgnoreCase))
                        {
                            pos++;
                            if (!GetKey(name, args, ref pos, out sortKey, out error)) return null;
                            if (pos < args.Count && String.Equals(args[pos], "ASC", StringComparison.OrdinalIgnoreCase))
                            {
                                pos++;
                            }
                            else if (pos < args.Count && String.Equals(args[pos], "DESC", StringComparison.OrdinalIgnoreCase))
                            {
                                ascending = false;
                                pos++;
                            }
                        }
                        if (!EnsureConsumed(name, args, pos, out error)) return null;
                        return new FirstValueReducer(key!, sortKey, ascending);
                    }
                case "RANDOM_SAMPLE":
                    {
                        if (!GetKey(name, args, ref pos, out key, out error)) return null;
                        uint size;
                        if (pos >= args.Count || !UInt32.TryParse(args[pos], NumberStyles.None, CultureInfo.InvariantCulture, out size))
                        {
                            error = "SEARCH_PARSE_ARGS Bad arguments for <sample size>: " + (pos >= args.Count ? "Expected an argument, but none provided" : "Could not convert argument to expected type");
                            return null;
                        }
                        if (size > 1000)
                        {
                            error = "SEARCH_PARSE_ARGS Sample size too large";
                            return null;
                        }
                        return new RandomSampleReducer(key!, (int)size);
                    }
                case "COLLECT":
                    return CollectReducer.Parse(args, out error);
                default:
                    error = "SEARCH_REDUCER_NOT_FOUND No such reducer: " + name;
                    return null;
            }
        }

        /// <summary>
        /// The alias Redis gives a reducer without <c>AS</c>: <c>__generated_alias</c> plus the lower-cased name and
        /// arguments (comma-separated, leading <c>@</c> removed).
        /// </summary>
        /// <param name="name">Reducer name.</param>
        /// <param name="args">Arguments.</param>
        /// <returns>Alias.</returns>
        public static string GeneratedAlias(string name, IReadOnlyList<string> args)
        {
            List<string> parts = new List<string>();
            foreach (string a in args) parts.Add(a.TrimStart('@'));
            string s = "__generated_alias" + name + String.Join(",", parts);
            char[] chars = s.ToCharArray();
            for (int i = 0; i < chars.Length; i++) if (chars[i] >= 'A' && chars[i] <= 'Z') chars[i] = (char)(chars[i] | 0x20);
            return new string(chars);
        }

        /// <summary>
        /// A new per-group state.
        /// </summary>
        /// <returns>State.</returns>
        public abstract object CreateState();

        /// <summary>
        /// Add a row to a group.
        /// </summary>
        /// <param name="state">State.</param>
        /// <param name="row">Row.</param>
        public abstract void Add(object state, AggregateRow row);

        /// <summary>
        /// The group's value.
        /// </summary>
        /// <param name="state">State.</param>
        /// <returns>Value.</returns>
        public abstract SearchValue Finalize(object state);

        #endregion

        #region Protected-Methods

        /// <summary>
        /// The row's value for the reducer's property, or null when missing.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <returns>Value or null.</returns>
        protected SearchValue? Read(AggregateRow row)
        {
            return Property == null ? null : row.Get(Property);
        }

        #endregion

        #region Private-Methods

        private static bool GetKey(string name, IReadOnlyList<string> args, ref int pos, out string? key, out string? error)
        {
            key = null;
            error = null;
            if (pos >= args.Count)
            {
                error = "SEARCH_PARSE_ARGS Missing arguments for " + name;
                return false;
            }
            string s = args[pos++];
            key = s.StartsWith("@", StringComparison.Ordinal) ? s.Substring(1) : s;
            return true;
        }

        private static bool EnsureConsumed(string name, IReadOnlyList<string> args, int pos, out string? error)
        {
            error = null;
            if (pos < args.Count)
            {
                error = "SEARCH_PARSE_ARGS Unknown argument `" + args[pos] + "` for " + name;
                return false;
            }
            return true;
        }

        #endregion
    }
}

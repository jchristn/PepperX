namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses the RedisTimeSeries commands (<c>TS.CREATE</c>, <c>TS.ALTER</c>, <c>TS.ADD</c>, <c>TS.MADD</c>,
    /// <c>TS.INCRBY</c>, <c>TS.DECRBY</c>, <c>TS.DEL</c>, <c>TS.GET</c>, <c>TS.MGET</c>, <c>TS.INFO</c>,
    /// <c>TS.RANGE</c>, <c>TS.REVRANGE</c>, <c>TS.MRANGE</c>, <c>TS.MREVRANGE</c>, <c>TS.NRANGE</c>,
    /// <c>TS.NREVRANGE</c>, <c>TS.QUERYINDEX</c>, <c>TS.QUERYLABELS</c>, <c>TS.READ</c>, <c>TS.CREATERULE</c>,
    /// <c>TS.DELETERULE</c>) with Redis 8.12.1's arity and argument errors. Options are found the way the module
    /// finds them (the first argument equal to the token, ignoring case, anywhere in the command), so unknown
    /// arguments are ignored as in Redis. Errors Redis raises only after opening the key are carried in the
    /// request and raised by the engine in Redis's order. Not yet in the central
    /// <see cref="DataTypeCommandParser"/> table; use <see cref="TryParse"/>.
    /// </summary>
    public static class TimeSeriesCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = BuildSpecs();

        /// <summary>
        /// Maximum <c>FILTER_BY_TS</c> timestamps read.
        /// </summary>
        public const int MaxFilterTimestamps = 128;

        /// <summary>
        /// Maximum <c>SELECTED_LABELS</c> names.
        /// </summary>
        public const int MaxSelectedLabels = 50;

        /// <summary>
        /// Maximum aggregation types in one <c>AGGREGATION</c> list.
        /// </summary>
        public const int MaxAggregationTypes = 15;

        /// <summary>
        /// Smallest <c>CHUNK_SIZE</c>.
        /// </summary>
        public const long MinChunkSize = 48;

        /// <summary>
        /// Largest <c>CHUNK_SIZE</c>.
        /// </summary>
        public const long MaxChunkSize = 1048576;

        #endregion

        #region Private-Members

        private static readonly Dictionary<string, DataTypeCommandSpec> _ByName = BuildIndex();

        private static readonly string[] _QueryTokens = new string[]
        {
            "WITHLABELS", "AGGREGATION", "LIMIT", "GROUPBY", "REDUCE", "FILTER", "FILTER_BY_VALUE", "FILTER_BY_TS", "COUNT", "EXCLUDEEMPTY"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Find a time series command by name, ignoring case.
        /// </summary>
        /// <param name="name">Command name.</param>
        /// <param name="spec">Entry.</param>
        /// <returns>True when known.</returns>
        public static bool TryGetSpec(string name, out DataTypeCommandSpec? spec)
        {
            spec = null;
            if (String.IsNullOrEmpty(name)) return false;
            return _ByName.TryGetValue(name, out spec);
        }

        /// <summary>
        /// Parse a command when it is a time series command.
        /// </summary>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <param name="command">Parsed command.</param>
        /// <returns>False when the command is not a time series command.</returns>
        /// <exception cref="CommandException">Wrong arity or invalid arguments, with Redis's text.</exception>
        public static bool TryParse(CommandArguments args, out DataTypeCommand? command)
        {
            command = null;
            if (args == null) throw new ArgumentNullException(nameof(args));
            if (args.Count == 0) return false;
            DataTypeCommandSpec? spec;
            if (!TryGetSpec(args.Text(0), out spec) || spec == null) return false;
            if (!spec.AcceptsArgumentCount(args.Count)) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            command = spec.Parse(args);
            return true;
        }

        /// <summary>
        /// Parse a time series command given as text arguments.
        /// </summary>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <returns>The command.</returns>
        /// <exception cref="CommandException">Unknown command, wrong arity, or invalid arguments.</exception>
        public static DataTypeCommand Parse(params string[] args)
        {
            CommandArguments a = CommandArguments.FromStrings(args);
            DataTypeCommand? command;
            if (!TryParse(a, out command) || command == null)
            {
                List<string> rest = new List<string>();
                for (int i = 1; i < a.Count; i++) rest.Add(a.Text(i));
                throw new CommandException(RedisErrors.UnknownCommand(a.Count > 0 ? a.Text(0) : String.Empty, rest));
            }
            return command;
        }

        /// <summary>
        /// Parse the create options (<c>RETENTION</c>, <c>CHUNK_SIZE</c>, <c>ENCODING</c>, <c>DUPLICATE_POLICY</c>,
        /// <c>IGNORE</c>, <c>LABELS</c>) as RedisTimeSeries <c>parseCreateArgs</c> does; the first error is kept in
        /// <see cref="TimeSeriesCreateOptions.Error"/>.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="commandName">Command name for an arity error.</param>
        /// <returns>Options.</returns>
        public static TimeSeriesCreateOptions ParseCreateOptions(CommandArguments args, string commandName)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            TimeSeriesCreateOptions o = new TimeSeriesCreateOptions();
            int n = args.Count;

            int labels = ArgIndex(args, "LABELS", 0, n);
            if (labels >= 0)
            {
                o.Labels = new List<TimeSeriesLabel>();
                int count = Math.Max(0, (n - (labels + 1)) / 2);
                for (int i = 0; i < count; i++)
                {
                    string name = args.Text(labels + 1 + i * 2);
                    string value = args.Text(labels + 2 + i * 2);
                    string cValue = CString(value);
                    if (name.Length == 0 || args.Span(labels + 1 + i * 2).Length == 0 || args.Span(labels + 2 + i * 2).Length == 0 || cValue.IndexOfAny(new char[] { '(', ')', ',' }) >= 0)
                    {
                        o.Labels = null;
                        o.Error = TimeSeriesErrors.ParseLabels;
                        return o;
                    }
                    o.Labels.Add(new TimeSeriesLabel(name, value));
                }
            }

            int retention = ArgIndex(args, "RETENTION", 0, n);
            if (retention > 0)
            {
                long r;
                if (!LongAfter(args, retention, out r))
                {
                    o.Error = TimeSeriesErrors.ParseRetention;
                    return o;
                }
                if (r < 0)
                {
                    o.Error = TimeSeriesErrors.NegativeRetention;
                    return o;
                }
                o.RetentionMs = r;
            }

            int chunk = ArgIndex(args, "CHUNK_SIZE", 0, n);
            if (chunk >= 0)
            {
                long c;
                if (!LongAfter(args, chunk, out c))
                {
                    o.Error = TimeSeriesErrors.ParseChunkSize;
                    return o;
                }
                if (c < MinChunkSize || c > MaxChunkSize || c % 8 != 0)
                {
                    o.Error = TimeSeriesErrors.ChunkSizeRange;
                    return o;
                }
                o.ChunkSizeBytes = c;
            }

            int encoding = ArgIndex(args, "ENCODING", 0, n);
            if (encoding > 0)
            {
                if (encoding + 1 >= n)
                {
                    o.Error = RedisErrors.WrongArgumentCount(commandName);
                    return o;
                }
                if (args.Is(encoding + 1, "UNCOMPRESSED")) o.Uncompressed = true;
                else if (args.Is(encoding + 1, "COMPRESSED")) o.Uncompressed = false;
                else
                {
                    o.Error = TimeSeriesErrors.UnknownEncoding;
                    return o;
                }
            }
            else
            {
                if (ArgIndex(args, "UNCOMPRESSED", 0, n) > 0) o.Uncompressed = true;
                if (ArgIndex(args, "COMPRESSED", 0, n) > 0) o.Uncompressed = false;
            }

            string? policyError;
            TimeSeriesDuplicatePolicyEnum? policy = ParsePolicy(args, "DUPLICATE_POLICY", out policyError);
            if (policyError != null)
            {
                o.Error = policyError;
                return o;
            }
            o.DuplicatePolicy = policy;

            int ignore = ArgIndex(args, "IGNORE", 0, n);
            if (ignore > 0)
            {
                long maxTime;
                double maxValue;
                if (ignore + 2 >= n || !CommandArguments.TryParseLong(args.Span(ignore + 1), out maxTime) || !RedisDouble.TryParseStrict(args.Span(ignore + 2), out maxValue))
                {
                    o.Error = TimeSeriesErrors.ParseIgnore;
                    return o;
                }
                if (maxTime < 0 || maxValue < 0)
                {
                    o.Error = TimeSeriesErrors.NegativeIgnore;
                    return o;
                }
                o.HasIgnore = true;
                o.IgnoreMaxTimeDiff = maxTime;
                o.IgnoreMaxValDiff = maxValue;
            }
            return o;
        }

        /// <summary>
        /// Parse range arguments as RedisTimeSeries <c>parseRangeArguments</c> does: the two timestamps at
        /// <paramref name="startIndex"/>, then the options found in the arguments from there on.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="startIndex">Index of the start timestamp.</param>
        /// <param name="commandName">Command name for an arity error.</param>
        /// <param name="options">Options.</param>
        /// <returns>Null on success, else the error text.</returns>
        public static string? ParseRangeOptions(CommandArguments args, int startIndex, string commandName, out TimeSeriesRangeOptions options)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            options = new TimeSeriesRangeOptions();
            int n = args.Count;
            bool fromMin = false;
            bool toMax = false;
            if (args.Text(startIndex) == "-")
            {
                options.From = 0;
                fromMin = true;
            }
            else
            {
                long from;
                if (!ParseTimestamp(args, startIndex, out from)) return TimeSeriesErrors.WrongFromTimestamp;
                options.From = from;
            }
            if (args.Text(startIndex + 1) == "+")
            {
                options.To = Int64.MaxValue;
                toMax = true;
            }
            else
            {
                long to;
                if (!ParseTimestamp(args, startIndex + 1, out to)) return TimeSeriesErrors.WrongToTimestamp;
                options.To = to;
            }

            int s = startIndex;
            options.Latest = ArgIndex(args, "LATEST", s, n) > s;

            string? error = ParseCount(args, s, n, options);
            if (error != null) return error;

            List<TimeSeriesAggregationEnum> aggs;
            long bucket;
            int aggOffset;
            error = ParseAggregation(args, s, n, true, commandName, out aggs, out bucket, out aggOffset, options);
            if (error != null) return error;
            if (aggOffset > 0)
            {
                options.Aggregations = aggs;
                options.BucketDurationMs = bucket;
            }

            int align = ArgIndex(args, "ALIGN", s, n);
            if (align > s)
            {
                if (align + 1 >= n) return RedisErrors.WrongArgumentCount(commandName);
                long at;
                if (args.Is(align + 1, "START") || args.Text(align + 1) == "-") options.Alignment = TimeSeriesAlignmentEnum.Start;
                else if (args.Is(align + 1, "END") || args.Text(align + 1) == "+") options.Alignment = TimeSeriesAlignmentEnum.End;
                else if (ParseTimestamp(args, align + 1, out at))
                {
                    options.Alignment = TimeSeriesAlignmentEnum.Timestamp;
                    options.AlignTimestamp = at;
                }
                else return TimeSeriesErrors.UnknownAlign;
            }
            if (options.Alignment != TimeSeriesAlignmentEnum.Default)
            {
                if (options.Aggregations.Count == 0) return TimeSeriesErrors.AlignWithoutAggregation;
                if (options.Alignment == TimeSeriesAlignmentEnum.Start && fromMin) return TimeSeriesErrors.StartAlignmentNeedsStart;
                if (options.Alignment == TimeSeriesAlignmentEnum.End && toMax) return TimeSeriesErrors.EndAlignmentNeedsEnd;
            }

            int fbv = ArgIndex(args, "FILTER_BY_VALUE", s, n);
            if (fbv > s)
            {
                if (fbv + 2 >= n) return TimeSeriesErrors.FilterByValueMissing;
                double min;
                double max;
                if (!RedisDouble.TryParseStrict(args.Span(fbv + 1), out min)) return TimeSeriesErrors.ParseMin;
                if (!RedisDouble.TryParseStrict(args.Span(fbv + 2), out max)) return TimeSeriesErrors.ParseMax;
                options.FilterByValueMin = min;
                options.FilterByValueMax = max;
            }

            int fbt = ArgIndex(args, "FILTER_BY_TS", s, n);
            if (fbt > s)
            {
                if (fbt + 1 == n) return TimeSeriesErrors.FilterByTimestampMissing;
                List<long> list = new List<long>();
                int at = fbt;
                while (at + 1 < n && list.Count < MaxFilterTimestamps)
                {
                    long v;
                    if (!ParseTimestamp(args, at + 1, out v)) break;
                    list.Add(v);
                    at++;
                }
                if (list.Count == 0) return TimeSeriesErrors.FilterByTimestampMissing;
                list.Sort();
                List<long> unique = new List<long>(list.Count);
                foreach (long v in list)
                {
                    if (unique.Count == 0 || unique[unique.Count - 1] != v) unique.Add(v);
                }
                options.FilterByTimestamps = unique;
            }
            return null;
        }

        /// <summary>
        /// Parse an aggregation list (<c>avg,min,max</c>) as RedisTimeSeries <c>ParseAggSpec</c> does.
        /// </summary>
        /// <param name="spec">Spec.</param>
        /// <param name="types">Types.</param>
        /// <returns>Null on success, else the error text.</returns>
        public static string? ParseAggregationSpec(string spec, out List<TimeSeriesAggregationEnum> types)
        {
            types = new List<TimeSeriesAggregationEnum>();
            string[] parts = (spec ?? String.Empty).Split(',');
            foreach (string p in parts)
            {
                if (p.Length == 0) return TimeSeriesErrors.EmptyAggregationType;
                if (types.Count >= MaxAggregationTypes) return TimeSeriesErrors.TooManyAggregationTypes;
                TimeSeriesAggregationEnum t;
                if (!TimeSeriesAggregator.TryParse(p, out t)) return TimeSeriesErrors.UnknownAggregationType;
                types.Add(t);
            }
            return null;
        }

        #endregion

        #region Private-Methods

        private static List<DataTypeCommandSpec> BuildSpecs()
        {
            DataTypeFamilyEnum f = DataTypeFamilyEnum.TimeSeries;
            DataTypeCommandFlagsEnum w = DataTypeCommandFlagsEnum.Write;
            DataTypeCommandFlagsEnum r = DataTypeCommandFlagsEnum.ReadOnly;
            DataTypeCommandFlagsEnum oom = DataTypeCommandFlagsEnum.DenyOom;
            DataTypeCommandFlagsEnum fast = DataTypeCommandFlagsEnum.Fast;
            DataTypeCommandFlagsEnum wide = DataTypeCommandFlagsEnum.ContainerWide;
            return new List<DataTypeCommandSpec>
            {
                new DataTypeCommandSpec("TS.CREATE", -2, f, w | oom, ParseCreate),
                new DataTypeCommandSpec("TS.ALTER", -2, f, w | oom, ParseAlter),
                new DataTypeCommandSpec("TS.ADD", -4, f, w | oom, ParseAdd),
                new DataTypeCommandSpec("TS.MADD", -4, f, w | oom, ParseMAdd),
                new DataTypeCommandSpec("TS.INCRBY", -3, f, w | oom, ParseIncrBy),
                new DataTypeCommandSpec("TS.DECRBY", -3, f, w | oom, ParseIncrBy),
                new DataTypeCommandSpec("TS.DEL", 4, f, w, ParseDelete),
                new DataTypeCommandSpec("TS.GET", -2, f, r, ParseGet),
                new DataTypeCommandSpec("TS.INFO", -2, f, r, ParseInfo),
                new DataTypeCommandSpec("TS.RANGE", -4, f, r, ParseRange),
                new DataTypeCommandSpec("TS.REVRANGE", -4, f, r, ParseRange),
                new DataTypeCommandSpec("TS.MRANGE", -4, f, r | wide, ParseMultiRange),
                new DataTypeCommandSpec("TS.MREVRANGE", -4, f, r | wide, ParseMultiRange),
                new DataTypeCommandSpec("TS.MGET", -3, f, r | wide, ParseMGet),
                new DataTypeCommandSpec("TS.QUERYINDEX", -2, f, r | wide, ParseQueryIndex),
                new DataTypeCommandSpec("TS.QUERYLABELS", -2, f, r | wide, ParseQueryLabels),
                new DataTypeCommandSpec("TS.NRANGE", -5, f, r | DataTypeCommandFlagsEnum.MovableKeys, ParseNRange),
                new DataTypeCommandSpec("TS.NREVRANGE", -5, f, r | DataTypeCommandFlagsEnum.MovableKeys, ParseNRange),
                new DataTypeCommandSpec("TS.READ", -3, f, r, ParseRead),
                new DataTypeCommandSpec("TS.CREATERULE", -6, f, w | fast, ParseCreateRule),
                new DataTypeCommandSpec("TS.DELETERULE", 3, f, w, ParseDeleteRule)
            };
        }

        private static Dictionary<string, DataTypeCommandSpec> BuildIndex()
        {
            Dictionary<string, DataTypeCommandSpec> d = new Dictionary<string, DataTypeCommandSpec>(StringComparer.OrdinalIgnoreCase);
            foreach (DataTypeCommandSpec s in BuildSpecs()) d[s.Name] = s;
            return d;
        }

        private static ITimeSeriesEngine Engine(IDataTypeEngine engine)
        {
            ITimeSeriesEngine? ts = engine as ITimeSeriesEngine;
            if (ts == null) throw new CommandException("ERR time series commands are not available on this engine");
            return ts;
        }

        private static int ArgIndex(CommandArguments args, string token, int from, int to)
        {
            for (int i = Math.Max(0, from); i < to && i < args.Count; i++)
            {
                if (args.Is(i, token)) return i;
            }
            return -1;
        }

        private static bool LongAfter(CommandArguments args, int index, out long value)
        {
            value = 0;
            if (index + 1 >= args.Count) return false;
            return CommandArguments.TryParseLong(args.Span(index + 1), out value);
        }

        private static bool ParseTimestamp(CommandArguments args, int index, out long value)
        {
            if (!CommandArguments.TryParseLong(args.Span(index), out value)) return false;
            return value >= 0;
        }

        private static string CString(string s)
        {
            int nul = s.IndexOf('\0');
            return nul >= 0 ? s.Substring(0, nul) : s;
        }

        private static TimeSeriesDuplicatePolicyEnum? ParsePolicy(CommandArguments args, string token, out string? error)
        {
            error = null;
            int at = ArgIndex(args, token, 0, args.Count);
            if (at < 0) return null;
            if (at + 1 >= args.Count)
            {
                error = TimeSeriesErrors.ParseDuplicatePolicy;
                return null;
            }
            TimeSeriesDuplicatePolicyEnum p;
            if (!TimeSeriesDuplicateResolver.TryParse(args.Text(at + 1), out p))
            {
                error = TimeSeriesErrors.UnknownDuplicatePolicy;
                return null;
            }
            return p;
        }

        private static string? ParseCount(CommandArguments args, int s, int n, TimeSeriesRangeOptions options)
        {
            int offset = ArgIndex(args, "COUNT", s, n);
            if (offset <= s) return null;
            int reduce = ArgIndex(args, "REDUCE", s, n);
            int agg = ArgIndex(args, "AGGREGATION", s, n);
            if (agg > s && offset == agg + 1)
            {
                offset = ArgIndex(args, "COUNT", agg + 2, n);
                if (offset < 0) return null;
            }
            if (reduce > s && offset == reduce + 1)
            {
                offset = ArgIndex(args, "COUNT", reduce + 2, n);
                if (offset < 0) return null;
            }
            if (offset + 1 == n) return TimeSeriesErrors.CountMissing;
            long count;
            if (!CommandArguments.TryParseLong(args.Span(offset + 1), out count)) return TimeSeriesErrors.ParseCount;
            if (count < 1) return TimeSeriesErrors.InvalidCount;
            options.Count = count;
            return null;
        }

        private static string? ParseAggregation(CommandArguments args, int s, int n, bool withRangeFlags, string commandName, out List<TimeSeriesAggregationEnum> types, out long bucket, out int offset, TimeSeriesRangeOptions? options)
        {
            types = new List<TimeSeriesAggregationEnum>();
            bucket = 0;
            offset = ArgIndex(args, "AGGREGATION", s, n);
            if (offset <= s)
            {
                offset = -1;
                return null;
            }
            if (offset + 1 + 2 > n || !CommandArguments.TryParseLong(args.Span(offset + 2), out bucket)) return TimeSeriesErrors.ParseAggregation;
            string? error = ParseAggregationSpec(args.Text(offset + 1), out types);
            if (error != null) return error;
            if (bucket <= 0) return TimeSeriesErrors.BucketDurationPositive;
            if (!withRangeFlags || options == null) return null;

            int empty = ArgIndex(args, "EMPTY", s, n);
            if (empty > s)
            {
                if (empty != offset + 3 && empty != offset + 5) return TimeSeriesErrors.EmptyPosition;
                options.Empty = true;
            }
            int bts = ArgIndex(args, "BUCKETTIMESTAMP", s, n);
            if (bts > s)
            {
                if (bts != offset + 3 && bts != offset + 4) return TimeSeriesErrors.BucketTimestampPosition;
                if (bts + 1 >= n) return RedisErrors.WrongArgumentCount(commandName);
                string v = args.Text(bts + 1);
                if (args.Is(bts + 1, "START") || v == "-") options.BucketTimestamp = TimeSeriesBucketTimestampEnum.Start;
                else if (args.Is(bts + 1, "END") || v == "+") options.BucketTimestamp = TimeSeriesBucketTimestampEnum.End;
                else if (args.Is(bts + 1, "MID") || v == "~") options.BucketTimestamp = TimeSeriesBucketTimestampEnum.Mid;
                else return TimeSeriesErrors.UnknownBucketTimestamp;
            }
            return null;
        }

        private static DataTypeCommand ParseCreate(CommandArguments args, DataTypeCommandSpec spec)
        {
            TimeSeriesCreateRequest request = new TimeSeriesCreateRequest { Key = args.Key(1), Options = ParseCreateOptions(args, spec.Name) };
            if (request.Options.Error != null) throw new CommandException(request.Options.Error);
            return new DataTypeCommand<TimeSeriesCreateRequest, OkResult>(spec, request,
                (e, c, r, t) => Engine(e).TimeSeriesCreateAsync(c, r, t), TimeSeriesReplies.Ok);
        }

        private static DataTypeCommand ParseAlter(CommandArguments args, DataTypeCommandSpec spec)
        {
            TimeSeriesCreateRequest request = new TimeSeriesCreateRequest { Key = args.Key(1), Options = ParseCreateOptions(args, spec.Name) };
            if (request.Options.Error != null) throw new CommandException(request.Options.Error);
            return new DataTypeCommand<TimeSeriesCreateRequest, OkResult>(spec, request,
                (e, c, r, t) => Engine(e).TimeSeriesAlterAsync(c, r, t), TimeSeriesReplies.Ok);
        }

        private static DataTypeCommand ParseAdd(CommandArguments args, DataTypeCommandSpec spec)
        {
            TimeSeriesAddRequest request = new TimeSeriesAddRequest { Key = args.Key(1) };
            double value;
            if (!TimeSeriesDouble.TryParseValue(args.Span(3), out value)) throw new CommandException(TimeSeriesErrors.InvalidValue);
            request.Value = value;
            if (args.Text(2) != "*")
            {
                long ts;
                if (!CommandArguments.TryParseLong(args.Span(2), out ts)) throw new CommandException(TimeSeriesErrors.InvalidTimestamp);
                if (ts < 0) throw new CommandException(TimeSeriesErrors.NegativeTimestamp);
                request.Timestamp = ts;
            }
            request.Options = ParseCreateOptions(args, spec.Name);
            string? policyError;
            request.OnDuplicate = ParsePolicy(args, "ON_DUPLICATE", out policyError);
            request.OnDuplicateError = policyError;
            return new DataTypeCommand<TimeSeriesAddRequest, TimeSeriesTimestampResult>(spec, request,
                (e, c, r, t) => Engine(e).TimeSeriesAddAsync(c, r, t), TimeSeriesReplies.Timestamp);
        }

        private static DataTypeCommand ParseMAdd(CommandArguments args, DataTypeCommandSpec spec)
        {
            if ((args.Count - 1) % 3 != 0) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            TimeSeriesMAddRequest request = new TimeSeriesMAddRequest();
            for (int i = 1; i < args.Count; i += 3)
            {
                TimeSeriesMAddEntry entry = new TimeSeriesMAddEntry { Key = args.Key(i) };
                double value;
                long ts;
                if (!TimeSeriesDouble.TryParseValue(args.Span(i + 2), out value)) entry.Error = TimeSeriesErrors.InvalidValue;
                else if (args.Text(i + 1) == "*") entry.Value = value;
                else if (!CommandArguments.TryParseLong(args.Span(i + 1), out ts)) entry.Error = TimeSeriesErrors.InvalidTimestamp;
                else if (ts < 0) entry.Error = TimeSeriesErrors.NegativeTimestamp;
                else
                {
                    entry.Value = value;
                    entry.Timestamp = ts;
                }
                request.Entries.Add(entry);
            }
            return new DataTypeCommand<TimeSeriesMAddRequest, TimeSeriesMAddResult>(spec, request,
                (e, c, r, t) => Engine(e).TimeSeriesMAddAsync(c, r, t), TimeSeriesReplies.MAdd);
        }

        private static DataTypeCommand ParseIncrBy(CommandArguments args, DataTypeCommandSpec spec)
        {
            TimeSeriesIncrByRequest request = new TimeSeriesIncrByRequest
            {
                Key = args.Key(1),
                Decrement = String.Equals(spec.Name, "TS.DECRBY", StringComparison.Ordinal)
            };
            int n = args.Count;
            double delta;
            if (!RedisDouble.TryParseStrict(args.Span(2), out delta))
            {
                request.ArgumentError = TimeSeriesErrors.InvalidIncrement;
            }
            else
            {
                request.Delta = delta;
                int tsAt = ArgIndex(args, "TIMESTAMP", 3, n);
                int labelsAt = ArgIndex(args, "LABELS", 3, n);
                if (labelsAt > 2 && tsAt > labelsAt) tsAt = -1;
                if (tsAt != -1 && tsAt + 1 >= n)
                {
                    request.ArgumentError = RedisErrors.WrongArgumentCount(spec.Name);
                }
                else if (tsAt != -1 && args.Text(tsAt + 1) != "*")
                {
                    long ts;
                    if (!CommandArguments.TryParseLong(args.Span(tsAt + 1), out ts) || ts < 0) request.ArgumentError = TimeSeriesErrors.InvalidTimestamp;
                    else request.Timestamp = ts;
                }
            }
            request.Options = ParseCreateOptions(args, spec.Name);
            return new DataTypeCommand<TimeSeriesIncrByRequest, TimeSeriesTimestampResult>(spec, request,
                (e, c, r, t) => Engine(e).TimeSeriesIncrByAsync(c, r, t), TimeSeriesReplies.Timestamp);
        }

        private static DataTypeCommand ParseDelete(CommandArguments args, DataTypeCommandSpec spec)
        {
            TimeSeriesRangeOptions o;
            string? error = ParseRangeOptions(args, 2, spec.Name, out o);
            if (error != null) throw new CommandException(error);
            TimeSeriesDeleteRequest request = new TimeSeriesDeleteRequest { Key = args.Key(1), From = o.From, To = o.To };
            return new DataTypeCommand<TimeSeriesDeleteRequest, CountResult>(spec, request,
                (e, c, r, t) => Engine(e).TimeSeriesDeleteAsync(c, r, t), TimeSeriesReplies.Count);
        }

        private static DataTypeCommand ParseGet(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count > 3) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            TimeSeriesGetRequest request = new TimeSeriesGetRequest { Key = args.Key(1) };
            if (args.Count == 3)
            {
                request.Latest = ArgIndex(args, "LATEST", 0, args.Count) > 0;
                if (!request.Latest) request.ArgumentError = TimeSeriesErrors.WrongThirdArgument;
            }
            return new DataTypeCommand<TimeSeriesGetRequest, TimeSeriesGetResult>(spec, request,
                (e, c, r, t) => Engine(e).TimeSeriesGetAsync(c, r, t), TimeSeriesReplies.Get);
        }

        private static DataTypeCommand ParseInfo(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count > 3) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            TimeSeriesInfoRequest request = new TimeSeriesInfoRequest { Key = args.Key(1), Debug = ArgIndex(args, "DEBUG", 1, args.Count) >= 1 };
            return new DataTypeCommand<TimeSeriesInfoRequest, TimeSeriesInfoResult>(spec, request,
                (e, c, r, t) => Engine(e).TimeSeriesInfoAsync(c, r, t), TimeSeriesReplies.Info);
        }

        private static DataTypeCommand ParseRange(CommandArguments args, DataTypeCommandSpec spec)
        {
            TimeSeriesRangeRequest request = new TimeSeriesRangeRequest
            {
                Key = args.Key(1),
                Reverse = String.Equals(spec.Name, "TS.REVRANGE", StringComparison.Ordinal)
            };
            TimeSeriesRangeOptions o;
            request.ArgumentError = ParseRangeOptions(args, 2, spec.Name, out o);
            request.Options = o;
            return new DataTypeCommand<TimeSeriesRangeRequest, TimeSeriesRangeResult>(spec, request,
                (e, c, r, t) => Engine(e).TimeSeriesRangeAsync(c, r, t), TimeSeriesReplies.Range);
        }

        private static string? ParseLabelQuery(CommandArguments args, out bool withLabels, out List<string> selected)
        {
            int n = args.Count;
            selected = new List<string>();
            withLabels = ArgIndex(args, "WITHLABELS", 0, n) > 0;
            int limit = ArgIndex(args, "SELECTED_LABELS", 0, n);
            if (limit > 0 && withLabels) return TimeSeriesErrors.WithLabelsAndSelectedLabels;
            if (limit > 0)
            {
                for (int i = limit + 1; i < n; i++)
                {
                    bool token = false;
                    foreach (string q in _QueryTokens)
                    {
                        if (args.Is(i, q))
                        {
                            token = true;
                            break;
                        }
                    }
                    if (token) break;
                    if (selected.Count >= MaxSelectedLabels) return TimeSeriesErrors.SelectedLabelsTooMany;
                    selected.Add(args.Text(i));
                }
                if (selected.Count == 0) return TimeSeriesErrors.SelectedLabelsEmpty;
            }
            return null;
        }

        private static List<LabelFilter> ParseFilters(CommandArguments args, int first, int count)
        {
            List<string> expressions = new List<string>();
            for (int i = first; i < first + count; i++) expressions.Add(args.Text(i));
            List<LabelFilter> filters;
            string? error = LabelFilter.TryParseList(expressions, out filters);
            if (error != null) throw new CommandException(error);
            return filters;
        }

        private static DataTypeCommand ParseMultiRange(CommandArguments args, DataTypeCommandSpec spec)
        {
            int n = args.Count;
            TimeSeriesMultiRangeRequest request = new TimeSeriesMultiRangeRequest
            {
                Reverse = String.Equals(spec.Name, "TS.MREVRANGE", StringComparison.Ordinal)
            };
            TimeSeriesRangeOptions o;
            string? error = ParseRangeOptions(args, 1, spec.Name, out o);
            if (error != null) throw new CommandException(error);
            request.Options = o;
            int filter = ArgIndex(args, "FILTER", 0, n);
            if (filter == -1) throw new CommandException(TimeSeriesErrors.MissingFilter);
            bool withLabels;
            List<string> selected;
            error = ParseLabelQuery(args, out withLabels, out selected);
            if (error != null) throw new CommandException(error);
            request.WithLabels = withLabels;
            request.SelectedLabels = selected;
            int groupBy = ArgIndex(args, "GROUPBY", 0, n);
            if (groupBy > 0 && groupBy < filter) throw new CommandException(TimeSeriesErrors.GroupByBeforeFilter);
            int lastFilter = groupBy > 0 ? groupBy - 1 : n - 1;
            int queryCount = lastFilter - filter;
            if (queryCount == 0) throw new CommandException(TimeSeriesErrors.MissingFilterLabels);
            request.Filters = ParseFilters(args, filter + 1, queryCount);
            int exclude = ArgIndex(args, "EXCLUDEEMPTY", 0, n);
            request.ExcludeEmpty = exclude > 0 && !(groupBy > 0 && exclude == groupBy + 1);
            if (request.ExcludeEmpty && groupBy > 0) throw new CommandException(TimeSeriesErrors.ExcludeEmptyWithGroupBy);
            if (groupBy > 0)
            {
                if (groupBy + 1 >= n) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
                request.GroupByLabel = args.Text(groupBy + 1);
                int reduce = ArgIndex(args, "REDUCE", 0, n);
                if (reduce < 0 || n - groupBy != 4) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
                TimeSeriesAggregationEnum reducer;
                if (reduce + 1 >= n
                    || !TimeSeriesAggregator.TryParse(args.Text(reduce + 1), out reducer)
                    || reducer == TimeSeriesAggregationEnum.First
                    || reducer == TimeSeriesAggregationEnum.Last
                    || reducer == TimeSeriesAggregationEnum.Twa)
                {
                    throw new CommandException(TimeSeriesErrors.InvalidReducer);
                }
                request.Reducer = reducer;
                if (o.Aggregations.Count > 1) throw new CommandException(TimeSeriesErrors.GroupByMultipleAggregators);
            }
            return new DataTypeCommand<TimeSeriesMultiRangeRequest, TimeSeriesMultiResult>(spec, request,
                (e, c, r, t) => Engine(e).TimeSeriesMultiRangeAsync(c, r, t), TimeSeriesReplies.MultiRange);
        }

        private static DataTypeCommand ParseMGet(CommandArguments args, DataTypeCommandSpec spec)
        {
            int n = args.Count;
            TimeSeriesMGetRequest request = new TimeSeriesMGetRequest();
            request.Latest = ArgIndex(args, "LATEST", 0, n) > 0;
            int filter = ArgIndex(args, "FILTER", 0, n);
            if (filter == -1) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            bool withLabels;
            List<string> selected;
            string? error = ParseLabelQuery(args, out withLabels, out selected);
            if (error != null) throw new CommandException(error);
            request.WithLabels = withLabels;
            request.SelectedLabels = selected;
            request.Filters = ParseFilters(args, filter + 1, n - 1 - filter);
            return new DataTypeCommand<TimeSeriesMGetRequest, TimeSeriesMultiResult>(spec, request,
                (e, c, r, t) => Engine(e).TimeSeriesMGetAsync(c, r, t), TimeSeriesReplies.MGet);
        }

        private static DataTypeCommand ParseQueryIndex(CommandArguments args, DataTypeCommandSpec spec)
        {
            TimeSeriesQueryIndexRequest request = new TimeSeriesQueryIndexRequest { Filters = ParseFilters(args, 1, args.Count - 1) };
            return new DataTypeCommand<TimeSeriesQueryIndexRequest, TimeSeriesKeysResult>(spec, request,
                (e, c, r, t) => Engine(e).TimeSeriesQueryIndexAsync(c, r, t), TimeSeriesReplies.Names);
        }

        private static DataTypeCommand ParseQueryLabels(CommandArguments args, DataTypeCommandSpec spec)
        {
            int n = args.Count;
            TimeSeriesQueryLabelsRequest request = new TimeSeriesQueryLabelsRequest();
            if (args.Is(1, "LABELS")) request.Subtype = TimeSeriesQueryLabelsSubtypeEnum.Labels;
            else if (args.Is(1, "VALUES")) request.Subtype = TimeSeriesQueryLabelsSubtypeEnum.Values;
            else throw new CommandException(TimeSeriesErrors.QueryLabelsSubtype);
            int filterStart = 2;
            if (request.Subtype == TimeSeriesQueryLabelsSubtypeEnum.Values)
            {
                if (n < 3) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
                request.Label = args.Text(2);
                filterStart = 3;
            }
            if (n > filterStart)
            {
                if (!args.Is(filterStart, "FILTER")) throw new CommandException(TimeSeriesErrors.QueryLabelsExpectedFilter);
                int count = n - 1 - filterStart;
                if (count <= 0) throw new CommandException(TimeSeriesErrors.QueryLabelsEmptyFilter);
                request.Filters = ParseFilters(args, filterStart + 1, count);
            }
            return new DataTypeCommand<TimeSeriesQueryLabelsRequest, TimeSeriesKeysResult>(spec, request,
                (e, c, r, t) => Engine(e).TimeSeriesQueryLabelsAsync(c, r, t), TimeSeriesReplies.Names);
        }

        private static DataTypeCommand ParseNRange(CommandArguments args, DataTypeCommandSpec spec)
        {
            int n = args.Count;
            TimeSeriesNRangeRequest request = new TimeSeriesNRangeRequest
            {
                Reverse = String.Equals(spec.Name, "TS.NREVRANGE", StringComparison.Ordinal)
            };
            long numKeys;
            if (!CommandArguments.TryParseLong(args.Span(1), out numKeys) || numKeys <= 0) throw new CommandException(TimeSeriesErrors.NumKeysPositive);
            if (numKeys > (long)n - 4) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            int keys = (int)numKeys;
            for (int i = 0; i < keys; i++) request.Keys.Add(args.Key(2 + i));
            int rangeStart = 2 + keys;
            int aggAt = ArgIndex(args, "AGGREGATION", rangeStart, n);
            TimeSeriesRangeOptions o;
            string? error;
            if (keys > 1 && aggAt >= 0)
            {
                int firstAgg = aggAt + 1;
                for (int k = 0; k < keys; k++)
                {
                    long numeric;
                    if (firstAgg + k >= n || CommandArguments.TryParseLong(args.Span(firstAgg + k), out numeric))
                    {
                        throw new CommandException(TimeSeriesErrors.NRangeAggregationCount);
                    }
                    string spec1 = args.Text(firstAgg + k);
                    if (args.Span(firstAgg + k).Length == 0) throw new CommandException(TimeSeriesErrors.UnknownAggregationType);
                    List<TimeSeriesAggregationEnum> types;
                    error = ParseAggregationSpec(spec1, out types);
                    if (error != null) throw new CommandException(error);
                    request.KeyAggregations.Add(types);
                }
                TimeSeriesAggregationEnum extra;
                if (firstAgg + keys < n && TimeSeriesAggregator.TryParse(args.Text(firstAgg + keys), out extra))
                {
                    throw new CommandException(TimeSeriesErrors.NRangeAggregationCount);
                }
                List<ReadOnlyMemory<byte>> reduced = new List<ReadOnlyMemory<byte>>();
                for (int i = 0; i < n; i++)
                {
                    if (i > firstAgg && i < firstAgg + keys) continue;
                    reduced.Add(Encoding.UTF8.GetBytes(args.Text(i)));
                }
                error = ParseRangeOptions(new CommandArguments(reduced, null), rangeStart, spec.Name, out o);
                if (error != null) throw new CommandException(error);
            }
            else
            {
                error = ParseRangeOptions(args, rangeStart, spec.Name, out o);
                if (error != null) throw new CommandException(error);
                for (int k = 0; k < keys; k++) request.KeyAggregations.Add(new List<TimeSeriesAggregationEnum>(o.Aggregations));
            }
            request.Options = o;
            return new DataTypeCommand<TimeSeriesNRangeRequest, TimeSeriesRangeResult>(spec, request,
                (e, c, r, t) => Engine(e).TimeSeriesNRangeAsync(c, r, t), TimeSeriesReplies.NRange);
        }

        private static DataTypeCommand ParseRead(CommandArguments args, DataTypeCommandSpec spec)
        {
            int n = args.Count;
            int blockAt = ArgIndex(args, "BLOCK", 3, n);
            int maxAt = ArgIndex(args, "MAX_COUNT", 3, n);
            int expected = 3 + (blockAt >= 0 ? 3 : 0) + (maxAt >= 0 ? 2 : 0);
            if (n != expected) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            TimeSeriesReadRequest request = new TimeSeriesReadRequest { Key = args.Key(1) };
            long minCount = 1;
            long maxCount = -1;
            if (blockAt >= 0)
            {
                long ms;
                if (blockAt + 3 > n
                    || !CommandArguments.TryParseLong(args.Span(blockAt + 1), out ms)
                    || !CommandArguments.TryParseLong(args.Span(blockAt + 2), out minCount)
                    || ms < 0)
                {
                    throw new CommandException(TimeSeriesErrors.ReadBlockMilliseconds);
                }
                if (minCount <= 0) throw new CommandException(TimeSeriesErrors.ReadBlockMinCount);
                request.BlockMs = ms;
            }
            if (maxAt >= 0)
            {
                if (maxAt + 2 > n || !CommandArguments.TryParseLong(args.Span(maxAt + 1), out maxCount) || maxCount <= 0)
                {
                    throw new CommandException(TimeSeriesErrors.ReadMaxCount);
                }
                request.MaxCount = maxCount;
            }
            if (maxCount != -1 && minCount > maxCount) throw new CommandException(TimeSeriesErrors.ReadMinCountAboveMaxCount);
            request.MinCount = minCount;
            string cursor = args.Text(2);
            if (cursor == "-")
            {
                request.Cursor = 0;
            }
            else if (cursor == "+" || cursor == "$")
            {
                request.CursorSymbol = cursor[0];
            }
            else
            {
                long ts;
                if (!CommandArguments.TryParseLong(args.Span(2), out ts) || ts < 0) throw new CommandException(TimeSeriesErrors.ReadInvalidTimestamp);
                request.Cursor = ts;
            }
            DataTypeCommand<TimeSeriesReadRequest, TimeSeriesRangeResult> command = new DataTypeCommand<TimeSeriesReadRequest, TimeSeriesRangeResult>(spec, request,
                (e, c, r, t) => Engine(e).TimeSeriesReadAsync(c, r, t), TimeSeriesReplies.Read);
            if (request.BlockMs != null) command.BlockTimeoutSeconds = request.BlockMs.Value / 1000.0;
            return command;
        }

        private static DataTypeCommand ParseCreateRule(CommandArguments args, DataTypeCommandSpec spec)
        {
            int n = args.Count;
            if (n != 6 && n != 7) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            List<TimeSeriesAggregationEnum> types;
            long bucket;
            int offset;
            string? error = ParseAggregation(args, 0, n, false, spec.Name, out types, out bucket, out offset, null);
            if (error != null) throw new CommandException(error);
            if (offset <= 0) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            long align = 0;
            if (n == 7)
            {
                if (offset + 3 >= n || !ParseTimestamp(args, offset + 3, out align)) throw new CommandException(TimeSeriesErrors.ParseAlignTimestamp);
            }
            if (types.Count != 1) throw new CommandException(TimeSeriesErrors.CreateRuleOneAggregation);
            string source = args.Key(1);
            string destination = args.Key(2);
            if (args.Span(1).SequenceEqual(args.Span(2))) throw new CommandException(TimeSeriesErrors.SameSourceAndDestination);
            TimeSeriesCreateRuleRequest request = new TimeSeriesCreateRuleRequest
            {
                SourceKey = source,
                DestinationKey = destination,
                Aggregation = types[0],
                BucketDurationMs = bucket,
                AlignTimestamp = align
            };
            return new DataTypeCommand<TimeSeriesCreateRuleRequest, OkResult>(spec, request,
                (e, c, r, t) => Engine(e).TimeSeriesCreateRuleAsync(c, r, t), TimeSeriesReplies.Ok);
        }

        private static DataTypeCommand ParseDeleteRule(CommandArguments args, DataTypeCommandSpec spec)
        {
            TimeSeriesDeleteRuleRequest request = new TimeSeriesDeleteRuleRequest { SourceKey = args.Key(1), DestinationKey = args.Key(2) };
            return new DataTypeCommand<TimeSeriesDeleteRuleRequest, OkResult>(spec, request,
                (e, c, r, t) => Engine(e).TimeSeriesDeleteRuleAsync(c, r, t), TimeSeriesReplies.Ok);
        }

        #endregion
    }
}

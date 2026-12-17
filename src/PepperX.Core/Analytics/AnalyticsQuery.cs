namespace PepperX.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using PepperX.Core.Enums;

    /// <summary>
    /// The parameters of an analytics query (M25.6), parsed once from the REST query string, the WebSocket
    /// <c>Analytics</c> body, or the MCP <c>pepperx_analytics</c> arguments (names matched case-insensitively,
    /// multi-valued filters comma-joined). Invalid values throw <see cref="ArgumentException"/> naming the
    /// parameter, which every protocol maps to <c>400 BadRequest</c>.
    /// </summary>
    public sealed class AnalyticsQuery
    {
        #region Public-Members

        /// <summary>
        /// The view.
        /// </summary>
        public AnalyticsViewEnum View { get; set; } = AnalyticsViewEnum.Series;

        /// <summary>
        /// Preset range (<c>hour</c>, <c>day</c>, <c>week</c>, <c>month</c>), or null for an explicit window.
        /// </summary>
        public string? Range { get; set; } = null;

        /// <summary>
        /// Explicit window start.
        /// </summary>
        public DateTime? FromUtc { get; set; } = null;

        /// <summary>
        /// Explicit window end.
        /// </summary>
        public DateTime? ToUtc { get; set; } = null;

        /// <summary>
        /// Bucket width override.
        /// </summary>
        public int? BucketMinutes { get; set; } = null;

        /// <summary>
        /// Protocol filter; empty for every protocol.
        /// </summary>
        public HashSet<AnalyticsProtocolEnum> Protocols { get; } = new HashSet<AnalyticsProtocolEnum>();

        /// <summary>
        /// Operation filter (case-insensitive); empty for every operation.
        /// </summary>
        public HashSet<string> Operations { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Container name filter.
        /// </summary>
        public string? Container { get; set; } = null;

        /// <summary>
        /// Container names filter (<c>containers</c>, comma-separated): only these containers, any of them. Empty
        /// for no filter. At most <see cref="MaxContainers"/> names. Names that match no container are skipped, so
        /// a list of unknown names matches nothing. Combined with <see cref="Container"/>, both apply.
        /// </summary>
        public HashSet<string> Containers { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// True when <see cref="Container"/> or <see cref="Containers"/> restricts the query.
        /// </summary>
        public bool HasContainerFilter
        {
            get
            {
                return Container != null || Containers.Count > 0;
            }
        }

        /// <summary>
        /// Why the <see cref="Containers"/> filter cannot be combined with the rest of the query, or null when it can:
        /// container rollups are kept per protocol, so an <c>operation</c> filter, a status code, client, or error kind
        /// grouping, and <c>excludeStatus</c> cannot be narrowed by container. The query service checks this once the
        /// names are resolved: a list that matches no existing container answers empty whatever else is asked (a
        /// gateway scoping a tenant with no containers sends such a list), and any other list is refused with this
        /// message.
        /// </summary>
        /// <returns>The refusal message, or null.</returns>
        public string? ContainersConflict()
        {
            if (Containers.Count == 0) return null;
            if (Operations.Count > 0 && View != AnalyticsViewEnum.SlowRequests)
            {
                return "The 'containers' and 'operation' filters cannot be combined: container rollups are kept per protocol, not per operation.";
            }
            if (GroupBy.HasValue && (GroupBy.Value == AnalyticsGroupByEnum.StatusCode || GroupBy.Value == AnalyticsGroupByEnum.Client || GroupBy.Value == AnalyticsGroupByEnum.ErrorKind || GroupBy.Value == AnalyticsGroupByEnum.ScriptCommand))
            {
                return "The 'containers' filter cannot be combined with groupBy=" + GroupBy.Value + ": status code, client, and error kind counts are not kept per container.";
            }
            if (ExcludeStatus.Count > 0 && (View == AnalyticsViewEnum.Series || View == AnalyticsViewEnum.Breakdown || View == AnalyticsViewEnum.Histogram))
            {
                return "The 'containers' and 'excludeStatus' filters cannot be combined: status codes are not kept per container.";
            }
            return null;
        }

        /// <summary>
        /// The most names <see cref="Containers"/> may carry: 1000.
        /// </summary>
        public static int MaxContainers
        {
            get
            {
                return _MaxContainers;
            }
        }

        /// <summary>
        /// Node filter.
        /// </summary>
        public string? Node { get; set; } = null;

        /// <summary>
        /// Status class filter.
        /// </summary>
        public AnalyticsStatusClassEnum? StatusClass { get; set; } = null;

        /// <summary>
        /// Grouping.
        /// </summary>
        public AnalyticsGroupByEnum? GroupBy { get; set; } = null;

        /// <summary>
        /// Groups of a series before the rest merge into <c>(other)</c>: 1 to 50, default 8.
        /// </summary>
        public int Top { get; set; } = 8;

        /// <summary>
        /// Rows of breakdown, slow-requests, and top-keys; null for the view's default.
        /// </summary>
        public int? Limit { get; set; } = null;

        /// <summary>
        /// Latency measured by the series route.
        /// </summary>
        public AnalyticsLatencyEnum Latency { get; set; } = AnalyticsLatencyEnum.Total;

        /// <summary>
        /// Leave blocking RESP commands out of latency percentiles. Default true.
        /// </summary>
        public bool ExcludeBlocking { get; set; } = true;

        /// <summary>
        /// Status codes left out before aggregation (codes of 400 and up).
        /// </summary>
        public HashSet<int> ExcludeStatus { get; } = new HashSet<int>();

        /// <summary>
        /// Series metric.
        /// </summary>
        public AnalyticsMetricEnum Metric { get; set; } = AnalyticsMetricEnum.Requests;

        /// <summary>
        /// Histogram measure.
        /// </summary>
        public AnalyticsMeasureEnum Measure { get; set; } = AnalyticsMeasureEnum.Total;

        /// <summary>
        /// Breakdown order.
        /// </summary>
        public AnalyticsOrderByEnum OrderBy { get; set; } = AnalyticsOrderByEnum.Count;

        /// <summary>
        /// Gauges asked for.
        /// </summary>
        public List<AnalyticsGaugeEnum> Gauges { get; } = new List<AnalyticsGaugeEnum>();

        /// <summary>
        /// Uploads listed by the live view: 1 to 100, default 20.
        /// </summary>
        public int MaxUploads { get; set; } = 20;

        #endregion

        #region Private-Members

        private static readonly int _MaxContainers = 1000;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with defaults.
        /// </summary>
        public AnalyticsQuery()
        {
        }

        /// <summary>
        /// Parse the parameters of a view.
        /// </summary>
        /// <param name="view">View.</param>
        /// <param name="get">Parameter lookup by name, case-insensitive; null or empty when absent.</param>
        /// <returns>Parsed query.</returns>
        /// <exception cref="ArgumentException">A parameter is invalid; the message names it.</exception>
        public static AnalyticsQuery Parse(AnalyticsViewEnum view, Func<string, string?> get)
        {
            ArgumentNullException.ThrowIfNull(get);
            AnalyticsQuery q = new AnalyticsQuery { View = view };

            ParseContainers(q, Value(get, "containers"));

            if (view == AnalyticsViewEnum.Live)
            {
                string? maxUploads = Value(get, "maxUploads");
                if (maxUploads != null) q.MaxUploads = Math.Clamp(ParseInt(maxUploads, "maxUploads", 1, Int32.MaxValue), 1, 100);
                return q;
            }

            string? range = Value(get, "range");
            string? from = Value(get, "fromUtc");
            string? to = Value(get, "toUtc");
            if (range != null && (from != null || to != null)) throw new ArgumentException("Pass either 'range' or 'fromUtc' and 'toUtc', not both.");
            if (range != null)
            {
                string r = range.ToLowerInvariant();
                if (r != "hour" && r != "day" && r != "week" && r != "month") throw new ArgumentException("The 'range' parameter must be hour, day, week, or month.");
                q.Range = r;
            }
            else if (from != null || to != null)
            {
                if (from == null) throw new ArgumentException("The 'fromUtc' parameter is required with 'toUtc'.");
                q.FromUtc = ParseTime(from, "fromUtc");
                q.ToUtc = to != null ? ParseTime(to, "toUtc") : DateTime.UtcNow;
                if (q.ToUtc.Value <= q.FromUtc.Value) throw new ArgumentException("The 'toUtc' parameter must be later than 'fromUtc'.");
            }
            else
            {
                q.Range = "day";
            }

            string? bucket = Value(get, "bucketMinutes");
            if (bucket != null)
            {
                int minutes = ParseInt(bucket, "bucketMinutes", 1, 360);
                if (!AnalyticsTiers.IsTier(minutes)) throw new ArgumentException("The 'bucketMinutes' parameter must be 1, 15, 60, or 360.");
                q.BucketMinutes = minutes;
            }

            string? protocol = Value(get, "protocol");
            if (protocol != null)
            {
                foreach (string part in Split(protocol))
                {
                    AnalyticsProtocolEnum p = ParseEnum<AnalyticsProtocolEnum>(part, "protocol");
                    if (p != AnalyticsProtocolEnum.All) q.Protocols.Add(p);
                }
            }

            string? operation = Value(get, "operation");
            if (operation != null) foreach (string part in Split(operation)) q.Operations.Add(part);

            q.Container = Value(get, "container");
            q.Node = Value(get, "node");

            string? statusClass = Value(get, "statusClass");
            if (statusClass != null) q.StatusClass = ParseEnum<AnalyticsStatusClassEnum>(statusClass, "statusClass");

            string? groupBy = Value(get, "groupBy");
            if (groupBy != null) q.GroupBy = ParseEnum<AnalyticsGroupByEnum>(groupBy, "groupBy");

            string? top = Value(get, "top");
            if (top != null) q.Top = ParseInt(top, "top", 1, 50);

            string? limit = Value(get, "limit");
            if (limit != null) q.Limit = ParseInt(limit, "limit", 1, 1000);

            string? latency = Value(get, "latency");
            if (latency != null) q.Latency = ParseEnum<AnalyticsLatencyEnum>(latency, "latency");

            string? excludeBlocking = Value(get, "excludeBlocking");
            if (excludeBlocking != null) q.ExcludeBlocking = ParseBool(excludeBlocking, "excludeBlocking");

            string? excludeStatus = Value(get, "excludeStatus");
            if (excludeStatus != null)
            {
                foreach (string part in Split(excludeStatus)) q.ExcludeStatus.Add(ParseInt(part, "excludeStatus", 400, 599));
            }

            string? metric = Value(get, "metric");
            if (view == AnalyticsViewEnum.Gauges)
            {
                if (metric == null) throw new ArgumentException("The 'metric' parameter is required: one or more gauge names, comma-separated.");
                foreach (string part in Split(metric))
                {
                    AnalyticsGaugeEnum g = ParseEnum<AnalyticsGaugeEnum>(part, "metric");
                    if (!q.Gauges.Contains(g)) q.Gauges.Add(g);
                }
                if (q.Protocols.Count > 0 || protocol != null) throw new ArgumentException("The 'protocol' filter does not apply to gauges; use groupBy=protocol.");
                if (q.Operations.Count > 0) throw new ArgumentException("The 'operation' filter does not apply to gauges.");
                if (q.GroupBy.HasValue && q.GroupBy.Value != AnalyticsGroupByEnum.None && q.GroupBy.Value != AnalyticsGroupByEnum.Protocol
                    && q.GroupBy.Value != AnalyticsGroupByEnum.Container && q.GroupBy.Value != AnalyticsGroupByEnum.Node && q.GroupBy.Value != AnalyticsGroupByEnum.ValueType)
                {
                    throw new ArgumentException("The 'groupBy' parameter of gauges must be none, protocol, container, node, or valueType.");
                }
            }
            else if (metric != null)
            {
                q.Metric = ParseEnum<AnalyticsMetricEnum>(metric, "metric");
            }

            string? measure = Value(get, "measure");
            if (measure != null) q.Measure = ParseEnum<AnalyticsMeasureEnum>(measure, "measure");

            string? orderBy = Value(get, "orderBy");
            if (orderBy != null) q.OrderBy = ParseEnum<AnalyticsOrderByEnum>(orderBy, "orderBy");

            if (q.Container != null && q.Operations.Count > 0 && view != AnalyticsViewEnum.SlowRequests)
            {
                throw new ArgumentException("The 'container' and 'operation' filters cannot be combined: container rollups are kept per protocol, not per operation.");
            }
            if (q.GroupBy == AnalyticsGroupByEnum.ValueType && view != AnalyticsViewEnum.Gauges)
            {
                throw new ArgumentException("The 'groupBy' value valueType applies to gauges only.");
            }
            return q;
        }

        #endregion

        #region Private-Methods

        private static void ParseContainers(AnalyticsQuery q, string? value)
        {
            if (value == null) return;
            foreach (string part in Split(value)) q.Containers.Add(part);
            if (q.Containers.Count > _MaxContainers)
            {
                throw new ArgumentException("The 'containers' parameter accepts at most " + _MaxContainers + " container names; " + q.Containers.Count + " were given.");
            }
        }

        private static string? Value(Func<string, string?> get, string name)
        {
            string? value = get(name);
            if (value == null) return null;
            value = value.Trim();
            return value.Length == 0 ? null : value;
        }

        private static IEnumerable<string> Split(string value)
        {
            foreach (string part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) yield return part;
        }

        private static int ParseInt(string value, string name, int min, int max)
        {
            int parsed;
            if (!Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) || parsed < min || parsed > max)
            {
                throw new ArgumentException("The '" + name + "' parameter must be a whole number from " + min + " to " + max + ".");
            }
            return parsed;
        }

        private static bool ParseBool(string value, string name)
        {
            if (String.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1") return true;
            if (String.Equals(value, "false", StringComparison.OrdinalIgnoreCase) || value == "0") return false;
            throw new ArgumentException("The '" + name + "' parameter must be true or false.");
        }

        private static DateTime ParseTime(string value, string name)
        {
            DateTime parsed;
            if (!DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsed))
            {
                throw new ArgumentException("The '" + name + "' parameter must be an ISO 8601 time, for example 2026-12-06T10:00:00Z.");
            }
            return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
        }

        private static T ParseEnum<T>(string value, string name) where T : struct, Enum
        {
            T parsed;
            if (!Int32.TryParse(value, out _) && Enum.TryParse<T>(value, true, out parsed)) return parsed;
            throw new ArgumentException("The '" + name + "' parameter has an unknown value '" + value + "'; expected one of " + String.Join(", ", Enum.GetNames<T>()) + ".");
        }

        #endregion
    }
}

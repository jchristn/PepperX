namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// One analytics read: the view, the shared <see cref="AnalyticsQuery"/>, and the view's own parameters. The clients
    /// build one per call; it renders as a REST path with a query string or as the body of the WebSocket
    /// <c>Analytics</c> operation, with the same values in both.
    /// </summary>
    public class AnalyticsRequest
    {
        #region Public-Members

        /// <summary>The view.</summary>
        public AnalyticsViewEnum View { get; set; } = AnalyticsViewEnum.Series;

        /// <summary>The window and filters.</summary>
        public AnalyticsQuery Query
        {
            get
            {
                return _Query;
            }
            set
            {
                _Query = value ?? new AnalyticsQuery();
            }
        }

        /// <summary>Series: the metric.</summary>
        public AnalyticsMetricEnum? Metric { get; set; } = null;

        /// <summary>Gauges: the gauges to read.</summary>
        public List<AnalyticsGaugeEnum> Gauges
        {
            get
            {
                return _Gauges;
            }
            set
            {
                _Gauges = value ?? new List<AnalyticsGaugeEnum>();
            }
        }

        /// <summary>Histogram: the measure.</summary>
        public AnalyticsHistogramMeasureEnum? Measure { get; set; } = null;

        /// <summary>Breakdown: the row order.</summary>
        public AnalyticsOrderByEnum? OrderBy { get; set; } = null;

        /// <summary>Breakdown, slow requests, and top keys: the most rows to return.</summary>
        public int? Limit { get; set; } = null;

        /// <summary>Live: the most multipart uploads to list (server default 200).</summary>
        public int? MaxUploads { get; set; } = null;

        #endregion

        #region Private-Members

        private AnalyticsQuery _Query = new AnalyticsQuery();
        private List<AnalyticsGaugeEnum> _Gauges = new List<AnalyticsGaugeEnum>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a request for the series view with the server's defaults.
        /// </summary>
        public AnalyticsRequest()
        {
        }

        /// <summary>
        /// Instantiate a request for a view.
        /// </summary>
        /// <param name="view">The view.</param>
        /// <param name="query">The window and filters, or null for the server's defaults.</param>
        public AnalyticsRequest(AnalyticsViewEnum view, AnalyticsQuery? query = null)
        {
            View = view;
            Query = query ?? new AnalyticsQuery();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The REST route of the view, relative to the node's base URL, for example <c>/v1.0/admin/analytics/series</c>.
        /// </summary>
        /// <returns>The route.</returns>
        public string RoutePath()
        {
            switch (View)
            {
                case AnalyticsViewEnum.Series: return "/v1.0/admin/analytics/series";
                case AnalyticsViewEnum.Breakdown: return "/v1.0/admin/analytics/breakdown";
                case AnalyticsViewEnum.Histogram: return "/v1.0/admin/analytics/histogram";
                case AnalyticsViewEnum.Gauges: return "/v1.0/admin/analytics/gauges";
                case AnalyticsViewEnum.Live: return "/v1.0/admin/analytics/live";
                case AnalyticsViewEnum.SlowRequests: return "/v1.0/admin/analytics/slow-requests";
                case AnalyticsViewEnum.TopKeys: return "/v1.0/admin/analytics/top-keys";
                default: return "/v1.0/admin/analytics/catalog";
            }
        }

        /// <summary>
        /// The query parameters in REST form, in a fixed order, for example <c>[("metric","latency"),("range","day")]</c>.
        /// Values are not yet URL-encoded.
        /// </summary>
        /// <returns>Name and value pairs.</returns>
        public List<KeyValuePair<string, string>> ToParameters()
        {
            List<KeyValuePair<string, string>> result = new List<KeyValuePair<string, string>>();
            if (Metric.HasValue) Add(result, "metric", Camel(Metric.Value.ToString()));
            if (Gauges.Count > 0) Add(result, "metric", Join(Gauges));
            if (Measure.HasValue) Add(result, "measure", Camel(Measure.Value.ToString()));
            if (Query.Range.HasValue) Add(result, "range", Camel(Query.Range.Value.ToString()));
            if (Query.FromUtc.HasValue) Add(result, "fromUtc", TimestampHelper.Format(Query.FromUtc.Value));
            if (Query.ToUtc.HasValue) Add(result, "toUtc", TimestampHelper.Format(Query.ToUtc.Value));
            if (Query.BucketMinutes.HasValue) Add(result, "bucketMinutes", Query.BucketMinutes.Value.ToString(CultureInfo.InvariantCulture));
            if (Query.Protocols.Count > 0) Add(result, "protocol", Join(Query.Protocols));
            if (Query.Operations.Count > 0) Add(result, "operation", String.Join(",", Query.Operations));
            if (!String.IsNullOrEmpty(Query.Container)) Add(result, "container", Query.Container);
            if (!String.IsNullOrEmpty(Query.Node)) Add(result, "node", Query.Node);
            if (Query.StatusClass.HasValue) Add(result, "statusClass", Query.StatusClass.Value.ToString());
            if (Query.GroupBy.HasValue) Add(result, "groupBy", Camel(Query.GroupBy.Value.ToString()));
            if (Query.Top.HasValue) Add(result, "top", Query.Top.Value.ToString(CultureInfo.InvariantCulture));
            if (Query.Latency.HasValue) Add(result, "latency", Camel(Query.Latency.Value.ToString()));
            if (Query.ExcludeBlocking.HasValue) Add(result, "excludeBlocking", Query.ExcludeBlocking.Value ? "true" : "false");
            if (Query.ExcludeStatus.Count > 0) Add(result, "excludeStatus", String.Join(",", Query.ExcludeStatus.ConvertAll(code => code.ToString(CultureInfo.InvariantCulture))));
            if (OrderBy.HasValue) Add(result, "orderBy", Camel(OrderBy.Value.ToString()));
            if (Limit.HasValue) Add(result, "limit", Limit.Value.ToString(CultureInfo.InvariantCulture));
            if (MaxUploads.HasValue) Add(result, "maxUploads", MaxUploads.Value.ToString(CultureInfo.InvariantCulture));
            return result;
        }

        /// <summary>
        /// The URL-encoded query string, without the leading <c>?</c>; empty when no parameter is set.
        /// </summary>
        /// <returns>The query string.</returns>
        public string ToQueryString()
        {
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, string> parameter in ToParameters())
            {
                if (sb.Length > 0) sb.Append('&');
                sb.Append(parameter.Key).Append('=').Append(Uri.EscapeDataString(parameter.Value).Replace("%2C", ","));
            }
            return sb.ToString();
        }

        /// <summary>
        /// The REST path and query string, relative to the node's base URL.
        /// </summary>
        /// <returns>For example <c>/v1.0/admin/analytics/series?metric=requests&amp;range=hour</c>.</returns>
        public string ToRestPath()
        {
            string query = ToQueryString();
            return RoutePath() + (query.Length > 0 ? "?" + query : String.Empty);
        }

        /// <summary>
        /// The body of the WebSocket <c>Analytics</c> operation: <c>View</c> plus each set parameter under its
        /// PascalCase name, with the same values as the REST query string.
        /// </summary>
        /// <returns>The body.</returns>
        public Dictionary<string, object> ToWebsocketBody()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["View"] = View.ToString();
            foreach (KeyValuePair<string, string> parameter in ToParameters())
            {
                string name = Char.ToUpperInvariant(parameter.Key[0]) + parameter.Key.Substring(1);
                if (parameter.Key == "bucketMinutes" || parameter.Key == "top" || parameter.Key == "limit" || parameter.Key == "maxUploads")
                {
                    body[name] = Int32.Parse(parameter.Value, CultureInfo.InvariantCulture);
                }
                else if (parameter.Key == "excludeBlocking")
                {
                    body[name] = parameter.Value == "true";
                }
                else
                {
                    body[name] = parameter.Value;
                }
            }
            return body;
        }

        #endregion

        #region Private-Methods

        private static void Add(List<KeyValuePair<string, string>> list, string name, string value)
        {
            list.Add(new KeyValuePair<string, string>(name, value));
        }

        private static string Camel(string name)
        {
            return Char.ToLowerInvariant(name[0]) + name.Substring(1);
        }

        private static string Join<T>(List<T> values) where T : struct, Enum
        {
            List<string> names = new List<string>();
            foreach (T value in values) names.Add(value.ToString());
            return String.Join(",", names);
        }

        #endregion
    }
}

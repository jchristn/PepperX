namespace PepperX.Server.Api.Websockets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Analytics;
    using PepperX.Server.Analytics;

    /// <summary>
    /// Body of a <see cref="WsOperationEnum.Analytics"/> request (M25.7): the <see cref="View"/> and the query
    /// parameters of <c>GET /v1.0/admin/analytics/{view}</c> as fields with the same names (matched
    /// case-insensitively) and values. Every field is text, as in the query string: numbers and booleans are
    /// accepted as JSON numbers and booleans or as strings, and a multi-valued filter is a comma-joined string or
    /// an array (contract clarification 3). Fields the view does not use are ignored, as on REST.
    /// </summary>
    public class WsAnalyticsRequest
    {
        #region Public-Members

        /// <summary>
        /// View: <c>Series</c>, <c>Breakdown</c>, <c>Histogram</c>, <c>Gauges</c>, <c>Live</c>, <c>SlowRequests</c>, <c>TopKeys</c>, or <c>Catalog</c> (case-insensitive; <c>slow-requests</c> and <c>top-keys</c> are accepted). Required.
        /// </summary>
        public string? View { get; set; } = null;

        /// <summary>
        /// Range (<c>range</c>): <c>hour</c>, <c>day</c>, <c>week</c>, or <c>month</c>; not with <see cref="FromUtc"/> or <see cref="ToUtc"/>.
        /// </summary>
        public string? Range { get; set; } = null;

        /// <summary>
        /// Window start (<c>fromUtc</c>), ISO 8601.
        /// </summary>
        public string? FromUtc { get; set; } = null;

        /// <summary>
        /// Window end (<c>toUtc</c>), ISO 8601.
        /// </summary>
        public string? ToUtc { get; set; } = null;

        /// <summary>
        /// Bucket width in minutes (<c>bucketMinutes</c>).
        /// </summary>
        public string? BucketMinutes { get; set; } = null;

        /// <summary>
        /// Protocol filter (<c>protocol</c>), comma-joined for several.
        /// </summary>
        public string? Protocol { get; set; } = null;

        /// <summary>
        /// Operation filter (<c>operation</c>), comma-joined for several.
        /// </summary>
        public string? Operation { get; set; } = null;

        /// <summary>
        /// Container filter (<c>container</c>), comma-joined for several.
        /// </summary>
        public string? Container { get; set; } = null;

        /// <summary>
        /// Container names filter (<c>containers</c>), comma-joined or an array, at most 1000.
        /// </summary>
        public string? Containers { get; set; } = null;

        /// <summary>
        /// Node filter (<c>node</c>), comma-joined for several.
        /// </summary>
        public string? Node { get; set; } = null;

        /// <summary>
        /// Status class filter (<c>statusClass</c>), comma-joined for several.
        /// </summary>
        public string? StatusClass { get; set; } = null;

        /// <summary>
        /// Grouping (<c>groupBy</c>).
        /// </summary>
        public string? GroupBy { get; set; } = null;

        /// <summary>
        /// Groups per series, 1 to 50 (<c>top</c>).
        /// </summary>
        public string? Top { get; set; } = null;

        /// <summary>
        /// Latency measure of the series view (<c>latency</c>): <c>ttfb</c> or <c>total</c>.
        /// </summary>
        public string? Latency { get; set; } = null;

        /// <summary>
        /// Whether blocking commands are left out of latency (<c>excludeBlocking</c>).
        /// </summary>
        public string? ExcludeBlocking { get; set; } = null;

        /// <summary>
        /// Status codes left out before aggregation (<c>excludeStatus</c>), comma-joined.
        /// </summary>
        public string? ExcludeStatus { get; set; } = null;

        /// <summary>
        /// Series metric, or comma-joined gauge names (<c>metric</c>).
        /// </summary>
        public string? Metric { get; set; } = null;

        /// <summary>
        /// Histogram measure (<c>measure</c>): <c>ttfb</c>, <c>total</c>, <c>requestBytes</c>, or <c>responseBytes</c>.
        /// </summary>
        public string? Measure { get; set; } = null;

        /// <summary>
        /// Breakdown order (<c>orderBy</c>).
        /// </summary>
        public string? OrderBy { get; set; } = null;

        /// <summary>
        /// Rows of breakdown, slow-requests, and top-keys (<c>limit</c>).
        /// </summary>
        public string? Limit { get; set; } = null;

        /// <summary>
        /// Uploads listed by the live view, 1 to 100 (<c>maxUploads</c>).
        /// </summary>
        public string? MaxUploads { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WsAnalyticsRequest()
        {
        }

        /// <summary>
        /// Read a request body: a JSON object (a <c>JsonElement</c>, JSON text, or any serializable object), or null
        /// for an empty request. Field names are matched case-insensitively; numbers and booleans become their text
        /// and arrays are comma-joined.
        /// </summary>
        /// <param name="body">Body.</param>
        /// <returns>Request.</returns>
        /// <exception cref="ArgumentException">The body is not a JSON object.</exception>
        public static WsAnalyticsRequest FromBody(object? body)
        {
            WsAnalyticsRequest request = new WsAnalyticsRequest();
            foreach (KeyValuePair<string, string> property in AnalyticsArguments.ToMap(body))
            {
                switch (property.Key.ToLowerInvariant())
                {
                    case "view": request.View = property.Value; break;
                    case "range": request.Range = property.Value; break;
                    case "fromutc": request.FromUtc = property.Value; break;
                    case "toutc": request.ToUtc = property.Value; break;
                    case "bucketminutes": request.BucketMinutes = property.Value; break;
                    case "protocol": request.Protocol = property.Value; break;
                    case "operation": request.Operation = property.Value; break;
                    case "container": request.Container = property.Value; break;
                    case "containers": request.Containers = property.Value; break;
                    case "node": request.Node = property.Value; break;
                    case "statusclass": request.StatusClass = property.Value; break;
                    case "groupby": request.GroupBy = property.Value; break;
                    case "top": request.Top = property.Value; break;
                    case "latency": request.Latency = property.Value; break;
                    case "excludeblocking": request.ExcludeBlocking = property.Value; break;
                    case "excludestatus": request.ExcludeStatus = property.Value; break;
                    case "metric": request.Metric = property.Value; break;
                    case "measure": request.Measure = property.Value; break;
                    case "orderby": request.OrderBy = property.Value; break;
                    case "limit": request.Limit = property.Value; break;
                    case "maxuploads": request.MaxUploads = property.Value; break;
                }
            }
            return request;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the analytics query: the view parsed from <see cref="View"/>, then the fields parsed and checked
        /// exactly as the REST query parameters are.
        /// </summary>
        /// <returns>Query.</returns>
        /// <exception cref="ArgumentException">The view is missing or unknown, or a field is invalid.</exception>
        public AnalyticsQuery ToQuery()
        {
            return AnalyticsQuery.Parse(AnalyticsArguments.ParseView(View), Get);
        }

        #endregion

        #region Private-Methods

        private string? Get(string name)
        {
            switch (name)
            {
                case "range": return Range;
                case "fromUtc": return FromUtc;
                case "toUtc": return ToUtc;
                case "bucketMinutes": return BucketMinutes;
                case "protocol": return Protocol;
                case "operation": return Operation;
                case "container": return Container;
                case "containers": return Containers;
                case "node": return Node;
                case "statusClass": return StatusClass;
                case "groupBy": return GroupBy;
                case "top": return Top;
                case "latency": return Latency;
                case "excludeBlocking": return ExcludeBlocking;
                case "excludeStatus": return ExcludeStatus;
                case "metric": return Metric;
                case "measure": return Measure;
                case "orderBy": return OrderBy;
                case "limit": return Limit;
                case "maxUploads": return MaxUploads;
                default: return null;
            }
        }

        #endregion
    }
}

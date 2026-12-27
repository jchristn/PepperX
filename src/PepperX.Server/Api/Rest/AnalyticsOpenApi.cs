namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Responses;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// OpenAPI tag, schemas, and examples of the analytics routes (M25.6).
    /// </summary>
    public static class AnalyticsOpenApi
    {
        #region Public-Members

        /// <summary>
        /// Tag of the analytics routes.
        /// </summary>
        public const string Tag = "Analytics";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the tag and schemas.
        /// </summary>
        /// <param name="api">OpenAPI settings.</param>
        public static void Register(OpenApiSettings api)
        {
            ArgumentNullException.ThrowIfNull(api);
            api.Tags.Add(new OpenApiTag { Name = Tag, Description = "Request analytics from per-minute rollups of every protocol: series, breakdowns, histograms, gauges, live values, slow requests, top keys, and the catalog" });
            if (api.Schemas == null) api.Schemas = new Dictionary<string, OpenApiSchemaMetadata>();
            Dictionary<string, OpenApiSchemaMetadata> s = api.Schemas;

            object[] nodes = new object[] { new { NodeId = "node-a", Id = "node-a", Name = "pepperx-1", LastFlushUtc = "2026-12-06T10:59:00Z", IsAlive = true, Live = true } };

            AdminOpenApi.Add(s, typeof(AnalyticsSeriesResponse), "Series (GET /v1.0/admin/analytics/series).", new
            {
                Mode = "Durable", FromUtc = "2026-12-06T10:00:00Z", ToUtc = "2026-12-06T11:00:00Z", BucketSeconds = 60, BucketMinutes = 1, Resolution = "Minute", Nodes = nodes, Partial = false,
                Metric = "Requests", Latency = "Total", GroupBy = "Protocol",
                Totals = new { Count = 12840, ErrorRate = 0.012, PeakRequestsPerSecond = 9.1, PeakBucketStartUtc = "2026-12-06T10:42:00Z", BytesIn = 1048576, BytesOut = 52428800, TtfbP99Ms = 7.8, TotalP99Ms = 12.4 },
                Series = new object[]
                {
                    new { Name = "Rest", Value = "Rest", Protocol = "Rest", TotalMeasured = true, BytesMeasured = true, Points = new object[] { new { BucketStartUtc = "2026-12-06T10:59:00Z", Count = 214, SuccessCount = 210, ClientErrorCount = 4, ServerErrorCount = 0, ErrorRate = 0.0187, RequestsPerSecond = 3.5667, BytesIn = 20480, BytesOut = 880640, Open = true } } }
                }
            });
            AdminOpenApi.Add(s, typeof(AnalyticsBreakdownResponse), "Breakdown (GET /v1.0/admin/analytics/breakdown).", new
            {
                Mode = "Memory", FromUtc = "2026-12-05T11:00:00Z", ToUtc = "2026-12-06T11:00:00Z", BucketSeconds = 900, BucketMinutes = 15, Resolution = "QuarterHour", Nodes = nodes, Partial = false,
                GroupBy = "Operation", OrderBy = "Count", TotalCount = 50000,
                Rows = new object[]
                {
                    new { Value = "GET", Protocol = "Resp", Operation = "GET", Count = 30000, SharePercent = 60.0, ClientErrorCount = 0, ServerErrorCount = 0, ErrorRate = 0.0, BytesIn = 900000, BytesOut = 2400000, RequestBytesAverage = 30.0, RequestBytesP95 = 32, ResponseBytesAverage = 80.0, ResponseBytesP95 = 128, Ttfb = new { AverageMs = 0.04, P50Ms = 0.03, P95Ms = 0.08, P99Ms = 0.15, P999Ms = 0.9, MaxMs = 2.1 }, Total = new { AverageMs = 0.06, P50Ms = 0.05, P95Ms = 0.11, P99Ms = 0.2, P999Ms = 1.1, MaxMs = 2.4 }, TotalMeasured = true, BytesMeasured = true }
                }
            });
            AdminOpenApi.Add(s, typeof(AnalyticsHistogramResponse), "Histogram (GET /v1.0/admin/analytics/histogram).", new
            {
                Mode = "Memory", FromUtc = "2026-12-05T11:00:00Z", ToUtc = "2026-12-06T11:00:00Z", BucketSeconds = 900, BucketMinutes = 15, Resolution = "QuarterHour", Nodes = nodes, Partial = false,
                Measure = "Total", Unit = "ms", Count = 50000,
                Bins = new object[] { new { LowerBound = 0.048, UpperBound = 0.051, Count = 9120 }, new { LowerBound = 0.051, UpperBound = 0.064, Count = 0 }, new { LowerBound = 0.064, UpperBound = 0.068, Count = 3010 } }
            });
            AdminOpenApi.Add(s, typeof(AnalyticsGaugeResponse), "Gauges (GET /v1.0/admin/analytics/gauges).", new
            {
                Mode = "Durable", FromUtc = "2026-11-06T06:00:00Z", ToUtc = "2026-12-06T12:00:00Z", BucketSeconds = 21600, BucketMinutes = 360, Resolution = "SixHour", Nodes = nodes, Partial = false,
                Series = new object[] { new { Metric = "DiskFreeBytes", Dimension = "", NodeId = "node-a", Points = new object[] { new { BucketStartUtc = "2026-12-06T06:00:00Z", Last = 412316860416L, Min = 412300000000L, Max = 412400000000L, Average = 412350000000.0, Sum = 2474100000000L, SampleCount = 6 } } } },
                Projection = new { Metric = "DiskFreeBytes", GrowthBytesPerDay = 1073741824.0, ProjectedFullUtc = "2027-12-01T00:00:00Z", Confidence = 0.93 }
            });
            AdminOpenApi.Add(s, typeof(AnalyticsLiveResponse), "Live values (GET /v1.0/admin/analytics/live).", new
            {
                Mode = "Memory", Nodes = nodes, AsOfUtc = "2026-12-06T10:59:30Z",
                Connections = new object[] { new { Protocol = "Resp", NodeId = "node-a", Current = 12, PeakLastHour = 40 } },
                WebsocketSubscriptions = 3,
                RespClients = new object[] { new { Client = "redis-py", Connections = 10, CommandsPerSecond = 850.5 } },
                MultipartUploads = new object[] { new { UploadId = "mpu_0a1b", ContainerName = "photos", Key = "2026/12/raw.tif", InitiatedUtc = "2026-12-06T10:40:00Z", ExpiresUtc = "2026-12-13T10:40:00Z", PartCount = 4, StagedBytes = 20971520 } },
                MultipartUploadCount = 1,
                Capacity = new { DiskTotalBytes = (long?)null, DiskFreeBytes = (long?)null, DatabaseBytes = (long?)null, MemoryLimitBytes = 1073741824L, MemoryUsedBytes = 52428800L, LogicalBytes = 48230400L, ContainerCount = 2, ObjectCount = 1520 },
                RequestHistoryBytes = 2097152, AnalyticsBytes = 1048576
            });
            AdminOpenApi.Add(s, typeof(AnalyticsSlowRequestPage), "Slow requests (GET /v1.0/admin/analytics/slow-requests).", new
            {
                Mode = "Memory", FromUtc = "2026-12-05T11:00:00Z", ToUtc = "2026-12-06T11:00:00Z", BucketSeconds = 900, BucketMinutes = 15, Resolution = "QuarterHour", Nodes = nodes, Partial = false,
                ThresholdMs = 100,
                Entries = new object[] { new { Id = "slw_6f1c", NodeId = "node-a", CreatedUtc = "2026-12-06T10:58:12Z", Protocol = "S3", Operation = "ObjectRead", ContainerName = "photos", Key = "2026/12/raw.tif", StatusClass = "Success", StatusCode = 200, TtfbMs = 3.2, TotalMs = 412.7, BytesIn = 0, BytesOut = 52428800, Client = "10.0.0.7" } }
            });
            AdminOpenApi.Add(s, typeof(AnalyticsTopKeysResponse), "Top keys (GET /v1.0/admin/analytics/top-keys).", new
            {
                Mode = "Memory", FromUtc = "2026-12-05T11:00:00Z", ToUtc = "2026-12-06T11:00:00Z", BucketSeconds = 900, BucketMinutes = 15, Resolution = "QuarterHour", Nodes = nodes, Partial = false,
                Applicable = true, SampleRate = 100,
                Keys = new object[] { new { ContainerId = "ctr_01", ContainerName = "sessions", Key = "session:42", EstimatedCount = 12800, ErrorBound = 300 } }
            });
            AdminOpenApi.Add(s, typeof(AnalyticsCatalog), "Catalog (GET /v1.0/admin/analytics/catalog).", new
            {
                Mode = "Memory", FromUtc = "2026-12-05T11:00:00Z", ToUtc = "2026-12-06T11:00:00Z", BucketSeconds = 900, BucketMinutes = 15, Resolution = "QuarterHour", Nodes = nodes, Partial = false,
                Enabled = true, CaptureKeys = true,
                Protocols = new string[] { "Rest", "S3", "Resp", "Websocket", "McpHttp", "McpTcp", "Nfs", "Smb" },
                Operations = new object[] { new { Protocol = "Resp", Operation = "GET", Count = 30000, Blocking = false, CommandFamily = "@string" } },
                Containers = new object[] { new { Id = "ctr_01", Name = "sessions" } },
                Tiers = new object[] { new { BucketMinutes = 1, BucketSeconds = 60, Resolution = "Minute", RetentionHours = 26, OldestBucketUtc = "2026-12-05T09:00:00Z" } },
                StoredBytes = 1048576, MaxBytes = 67108864, SeriesCount = 42, Series = 42, OverflowedSeries = 0
            });
            AdminOpenApi.Add(s, typeof(AnalyticsResetResult), "Reset (DELETE /v1.0/admin/analytics?confirm=true).", new { DeletedRows = 1234 });
        }

        #endregion
    }
}

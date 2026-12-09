namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL over the analytics tables (M25-04). Common parameters: <c>@tier</c> tier minutes, <c>@bucket</c> bucket
    /// start, <c>@node</c> node id, <c>@from</c>/<c>@to</c> a half-open window of bucket starts. Bulk writes pass
    /// one array per column and insert with <c>unnest</c>.
    /// </summary>
    internal static class AnalyticsQueries
    {
        /// <summary>
        /// Delete a node's series rows of one bucket (before the bucket is written again).
        /// </summary>
        internal const string DeleteSeriesBucket = "DELETE FROM analytics_rollups WHERE tier = @tier AND bucket_utc = @bucket AND node_id = @node;";

        /// <summary>
        /// Delete a node's container rows of one bucket.
        /// </summary>
        internal const string DeleteContainersBucket = "DELETE FROM analytics_container_rollups WHERE tier = @tier AND bucket_utc = @bucket AND node_id = @node;";

        /// <summary>
        /// Delete a node's dimension rows of one bucket.
        /// </summary>
        internal const string DeleteDimensionsBucket = "DELETE FROM analytics_dimension_counts WHERE tier = @tier AND bucket_utc = @bucket AND node_id = @node;";

        /// <summary>
        /// Delete a node's top-key rows of one bucket.
        /// </summary>
        internal const string DeleteTopKeysBucket = "DELETE FROM analytics_top_keys WHERE tier = @tier AND bucket_utc = @bucket AND node_id = @node;";

        /// <summary>
        /// Insert series rows of one bucket from column arrays.
        /// </summary>
        internal const string InsertSeries =
            "INSERT INTO analytics_rollups (tier, bucket_utc, node_id, protocol, operation, status_class, request_count, bytes_in, bytes_out, ttfb_sum_us, total_sum_us, total_max_us, ttfb_histogram, total_histogram, request_size_histogram, response_size_histogram) " +
            "SELECT @tier, @bucket, @node, u.p, u.o, u.s, u.c, u.bi, u.bo, u.ts, u.su, u.mx, u.th, u.tt, u.rq, u.rs " +
            "FROM unnest(@p::smallint[], @o::varchar[], @s::smallint[], @c::bigint[], @bi::bigint[], @bo::bigint[], @ts::bigint[], @su::bigint[], @mx::bigint[], @th::bytea[], @tt::bytea[], @rq::bytea[], @rs::bytea[]) " +
            "AS u(p, o, s, c, bi, bo, ts, su, mx, th, tt, rq, rs);";

        /// <summary>
        /// Insert container rows of one bucket from column arrays.
        /// </summary>
        internal const string InsertContainers =
            "INSERT INTO analytics_container_rollups (tier, bucket_utc, node_id, container_id, protocol, request_count, error_count, server_error_count, bytes_in, bytes_out, total_sum_us, total_histogram) " +
            "SELECT @tier, @bucket, @node, u.ci, u.p, u.c, u.e, u.se, u.bi, u.bo, u.su, u.tt " +
            "FROM unnest(@ci::varchar[], @p::smallint[], @c::bigint[], @e::bigint[], @se::bigint[], @bi::bigint[], @bo::bigint[], @su::bigint[], @tt::bytea[]) AS u(ci, p, c, e, se, bi, bo, su, tt);";

        /// <summary>
        /// Insert dimension rows of one bucket from column arrays.
        /// </summary>
        internal const string InsertDimensions =
            "INSERT INTO analytics_dimension_counts (tier, bucket_utc, node_id, kind, protocol, value, count) " +
            "SELECT @tier, @bucket, @node, u.k, u.p, u.v, u.c FROM unnest(@k::smallint[], @p::smallint[], @v::varchar[], @c::bigint[]) AS u(k, p, v, c);";

        /// <summary>
        /// Insert top-key rows of one bucket from column arrays; <c>complete</c> marks a container whose sketch was
        /// neither full nor truncated, so reading it back charges no unseen-key minimum.
        /// </summary>
        internal const string InsertTopKeys =
            "INSERT INTO analytics_top_keys (tier, bucket_utc, node_id, container_id, object_key, count, error_bound, complete) " +
            "SELECT @tier, @bucket, @node, u.ci, u.k, u.c, u.e, u.f FROM unnest(@ci::varchar[], @k::bytea[], @c::bigint[], @e::bigint[], @f::boolean[]) AS u(ci, k, c, e, f) " +
            "ON CONFLICT DO NOTHING;";

        /// <summary>
        /// Upsert sample rows from column arrays (a later write of the same row replaces it).
        /// </summary>
        internal const string UpsertSamples =
            "INSERT INTO analytics_samples (tier, bucket_utc, scope_node_id, metric, dimension, value_last, value_min, value_max, value_sum, sample_count) " +
            "SELECT u.t, u.b, u.n, u.m, u.d, u.l, u.mi, u.ma, u.su, u.sc " +
            "FROM unnest(@t::smallint[], @b::timestamptz[], @n::varchar[], @m::smallint[], @d::varchar[], @l::bigint[], @mi::bigint[], @ma::bigint[], @su::bigint[], @sc::integer[]) AS u(t, b, n, m, d, l, mi, ma, su, sc) " +
            "ON CONFLICT (tier, bucket_utc, scope_node_id, metric, dimension) DO UPDATE SET value_last = EXCLUDED.value_last, value_min = EXCLUDED.value_min, " +
            "value_max = EXCLUDED.value_max, value_sum = EXCLUDED.value_sum, sample_count = EXCLUDED.sample_count;";

        /// <summary>
        /// Insert slow requests from column arrays.
        /// </summary>
        internal const string InsertSlowRequests =
            "INSERT INTO analytics_slow_requests (id, node_id, created_utc, protocol, operation, container_id, container_name, object_key, status_class, status_code, ttfb_us, total_us, bytes_in, bytes_out, client) " +
            "SELECT u.i, u.n, u.cu, u.p, u.o, u.ci, u.cn, u.k, u.sc, u.st, u.tf, u.tt, u.bi, u.bo, u.cl " +
            "FROM unnest(@i::varchar[], @n::varchar[], @cu::timestamptz[], @p::smallint[], @o::varchar[], @ci::varchar[], @cn::varchar[], @k::bytea[], @sc::smallint[], @st::integer[], @tf::bigint[], @tt::bigint[], @bi::bigint[], @bo::bigint[], @cl::varchar[]) " +
            "AS u(i, n, cu, p, o, ci, cn, k, sc, st, tf, tt, bi, bo, cl) ON CONFLICT (id) DO NOTHING;";

        /// <summary>
        /// Detail series rows (not cube rows) of a tier and window, optionally of one node.
        /// </summary>
        internal const string SelectSeries =
            "SELECT bucket_utc, node_id, protocol, operation, status_class, request_count, bytes_in, bytes_out, ttfb_histogram, total_histogram, request_size_histogram, response_size_histogram " +
            "FROM analytics_rollups WHERE tier = @tier AND bucket_utc >= @from AND bucket_utc < @to AND protocol <> 0 AND operation <> '' AND (@node::varchar IS NULL OR node_id = @node);";

        /// <summary>
        /// Container rows of a tier and window, optionally of one node and of some containers (<c>@cids</c>, null for all).
        /// </summary>
        internal const string SelectContainers =
            "SELECT bucket_utc, node_id, container_id, protocol, request_count, error_count, server_error_count, bytes_in, bytes_out, total_histogram " +
            "FROM analytics_container_rollups WHERE tier = @tier AND bucket_utc >= @from AND bucket_utc < @to AND (@node::varchar IS NULL OR node_id = @node) AND (@cids::varchar[] IS NULL OR container_id = ANY(@cids));";

        /// <summary>
        /// Dimension rows of a tier and window, optionally of one node.
        /// </summary>
        internal const string SelectDimensions =
            "SELECT bucket_utc, node_id, kind, protocol, value, count " +
            "FROM analytics_dimension_counts WHERE tier = @tier AND bucket_utc >= @from AND bucket_utc < @to AND (@node::varchar IS NULL OR node_id = @node);";

        /// <summary>
        /// Top-key rows of a tier and window, optionally of one node and of some containers (<c>@cids</c>, null for all).
        /// </summary>
        internal const string SelectTopKeys =
            "SELECT bucket_utc, node_id, container_id, object_key, count, error_bound, complete " +
            "FROM analytics_top_keys WHERE tier = @tier AND bucket_utc >= @from AND bucket_utc < @to AND (@node::varchar IS NULL OR node_id = @node) AND (@cids::varchar[] IS NULL OR container_id = ANY(@cids));";

        /// <summary>
        /// Sample rows of a tier and window, optionally of some metrics (<c>@metrics</c>, null for all), with the rows of the
        /// per-container gauges (<c>@cmetrics</c>) kept only for some containers (<c>@cids</c>, null for all).
        /// </summary>
        internal const string SelectSamples =
            "SELECT bucket_utc, scope_node_id, metric, dimension, value_last, value_min, value_max, value_sum, sample_count " +
            "FROM analytics_samples WHERE tier = @tier AND bucket_utc >= @from AND bucket_utc < @to AND (@metrics::smallint[] IS NULL OR metric = ANY(@metrics)) AND (@cids::varchar[] IS NULL OR NOT (metric = ANY(@cmetrics)) OR dimension = ANY(@cids));";

        /// <summary>
        /// Slow requests of a window, optionally of some containers (<c>@cids</c>, null for all), newest first.
        /// </summary>
        internal const string SelectSlowRequests =
            "SELECT id, node_id, created_utc, protocol, operation, container_id, container_name, object_key, status_class, status_code, ttfb_us, total_us, bytes_in, bytes_out, client " +
            "FROM analytics_slow_requests WHERE created_utc >= @from AND created_utc < @to AND (@cids::varchar[] IS NULL OR container_id = ANY(@cids)) ORDER BY created_utc DESC, id DESC LIMIT @limit;";

        /// <summary>
        /// Every node's latest flushed minute: the newest 1-minute all-protocol cube row, written on every flush.
        /// </summary>
        internal const string SelectFlushes = "SELECT node_id, max(bucket_utc) FROM analytics_rollups WHERE tier = 1 AND protocol = 0 GROUP BY node_id;";

        /// <summary>
        /// The oldest bucket per tier over rollups and samples.
        /// </summary>
        internal const string SelectOldest =
            "SELECT tier, min(bucket_utc) FROM (SELECT tier, min(bucket_utc) AS bucket_utc FROM analytics_rollups GROUP BY tier " +
            "UNION ALL SELECT tier, min(bucket_utc) FROM analytics_container_rollups GROUP BY tier " +
            "UNION ALL SELECT tier, min(bucket_utc) FROM analytics_samples GROUP BY tier) x GROUP BY tier;";

        /// <summary>
        /// Delete rollups and samples of a tier before <c>@cutoff</c>; returns the rows deleted.
        /// </summary>
        internal const string PruneTier =
            "WITH a AS (DELETE FROM analytics_rollups WHERE tier = @tier AND bucket_utc < @cutoff RETURNING 1), " +
            "b AS (DELETE FROM analytics_container_rollups WHERE tier = @tier AND bucket_utc < @cutoff RETURNING 1), " +
            "c AS (DELETE FROM analytics_dimension_counts WHERE tier = @tier AND bucket_utc < @cutoff RETURNING 1), " +
            "d AS (DELETE FROM analytics_top_keys WHERE tier = @tier AND bucket_utc < @cutoff RETURNING 1), " +
            "e AS (DELETE FROM analytics_samples WHERE tier = @tier AND bucket_utc < @cutoff RETURNING 1) " +
            "SELECT (SELECT count(*) FROM a) + (SELECT count(*) FROM b) + (SELECT count(*) FROM c) + (SELECT count(*) FROM d) + (SELECT count(*) FROM e);";

        /// <summary>
        /// Delete slow requests before <c>@cutoff</c>.
        /// </summary>
        internal const string PruneSlowRequests = "DELETE FROM analytics_slow_requests WHERE created_utc < @cutoff;";

        /// <summary>
        /// Delete every analytics row of every node; returns the rows deleted.
        /// </summary>
        internal const string Reset =
            "WITH a AS (DELETE FROM analytics_rollups RETURNING 1), b AS (DELETE FROM analytics_container_rollups RETURNING 1), " +
            "c AS (DELETE FROM analytics_dimension_counts RETURNING 1), d AS (DELETE FROM analytics_top_keys RETURNING 1), " +
            "e AS (DELETE FROM analytics_samples RETURNING 1), f AS (DELETE FROM analytics_slow_requests RETURNING 1) " +
            "SELECT (SELECT count(*) FROM a) + (SELECT count(*) FROM b) + (SELECT count(*) FROM c) + (SELECT count(*) FROM d) + (SELECT count(*) FROM e) + (SELECT count(*) FROM f);";

        /// <summary>
        /// Bytes on disk of the analytics tables with their indexes.
        /// </summary>
        internal const string SizeBytes =
            "SELECT COALESCE(sum(pg_total_relation_size(c.oid)), 0)::bigint FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace " +
            "WHERE c.relkind = 'r' AND n.nspname = current_schema() AND c.relname IN ('analytics_rollups', 'analytics_container_rollups', 'analytics_dimension_counts', 'analytics_top_keys', 'analytics_samples', 'analytics_slow_requests');";
    }
}

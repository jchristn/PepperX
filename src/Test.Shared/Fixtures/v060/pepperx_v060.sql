--
-- PostgreSQL database dump
--


-- Dumped from database version 17.12 (Debian 17.12-1.pgdg13+1)
-- Dumped by pg_dump version 17.12 (Debian 17.12-1.pgdg13+1)

SET statement_timeout = 0;
SET lock_timeout = 0;
SET idle_in_transaction_session_timeout = 0;
SET transaction_timeout = 0;
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;
SELECT pg_catalog.set_config('search_path', '', false);
SET check_function_bodies = false;
SET xmloption = content;
SET client_min_messages = warning;
SET row_security = off;

--
-- Name: pepperx_extents_gone(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.pepperx_extents_gone() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
                BEGIN
                    UPDATE extent_shards s SET state = 'Deleting', attempts = 0, next_attempt_utc = now(), last_update_utc = now()
                        FROM gone g WHERE s.extent_id = g.id AND g.state <> 'Pending' AND s.state <> 'Deleting';
                    DELETE FROM system_extents x USING gone g WHERE x.kind = 'ExpiryRecord' AND x.scope = g.id AND g.state <> 'Pending';
                    RETURN NULL;
                END;
                $$;


--
-- Name: pepperx_release_shards(character varying[]); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.pepperx_release_shards(ids character varying[]) RETURNS void
    LANGUAGE sql
    AS $$
                    UPDATE extent_shards SET state = 'Deleting', attempts = 0, next_attempt_utc = now(), last_update_utc = now() WHERE extent_id = ANY(ids) AND state <> 'Deleting';
                $$;


--
-- Name: pepperx_search_indexed(character varying); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.pepperx_search_indexed(c character varying) RETURNS boolean
    LANGUAGE plpgsql
    AS $$
                DECLARE
                    none text := COALESCE(current_setting('pepperx.search_none', true), '');
                BEGIN
                    IF strpos(none, ' ' || c || ' ') > 0 THEN
                        RETURN false;
                    END IF;
                    IF current_setting('transaction_isolation') <> 'read committed' THEN
                        RETURN true;
                    END IF;
                    PERFORM pg_advisory_xact_lock_shared(1349552211, hashtext(c));
                    IF EXISTS (SELECT 1 FROM search_indexes WHERE container_id = c) THEN
                        RETURN true;
                    END IF;
                    PERFORM set_config('pepperx.search_none', none || ' ' || c || ' ', true);
                    RETURN false;
                END;
                $$;


--
-- Name: pepperx_search_log(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.pepperx_search_log() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
                DECLARE
                    counted bigint := 0;
                    indexed boolean := false;
                BEGIN
                    -- Snapshot files, noncurrent versions, and deleted values have rows with the same key. Only the live row is indexed.
                    IF (TG_OP = 'INSERT' AND NEW.state <> 'Active') OR (TG_OP = 'UPDATE' AND OLD.state <> 'Active' AND NEW.state <> 'Active') THEN
                        RETURN NULL;
                    END IF;
                    -- A row that becomes live is a new value of the key: of a command, of a backup, or of an earlier version.
                    IF TG_OP = 'INSERT' THEN
                        indexed := true;
                    ELSIF TG_OP = 'UPDATE' THEN
                        indexed := OLD.state <> 'Active';
                    END IF;
                    IF TG_OP = 'INSERT' OR TG_OP = 'UPDATE' THEN
                        IF pepperx_search_indexed(NEW.container_id) THEN
                            -- A command that changes a live value bumps its version once; one that creates it inserts the row and
                            -- then bumps it. A change of the expiry alone (EXPIRE, PERSIST), the change that empties a hash, and a
                            -- change the session named quiet do not count, as in Redis.
                            IF TG_OP = 'UPDATE' AND NEW.state = 'Active' AND OLD.state = 'Active' AND NEW.version > OLD.version
                                AND OLD.object_key = NEW.object_key AND OLD.expires_utc IS NOT DISTINCT FROM NEW.expires_utc
                                AND (NEW.value_type <> 1 OR NEW.member_count > 0)
                                AND strpos(COALESCE(current_setting('pepperx.search_quiet', true), ''), ' ' || NEW.id || ':' || NEW.version || ' ') = 0 THEN
                                counted := 1;
                            END IF;
                            INSERT INTO search_changes (container_id, object_key, xid, changed_utc, writes, value_type, indexed_version)
                            VALUES (NEW.container_id, NEW.object_key, pg_current_xact_id(), now(), counted, NEW.value_type,
                                CASE WHEN indexed OR counted > 0 THEN
                                    COALESCE((SELECT c.version FROM search_catalog c WHERE c.container_id = NEW.container_id), 0) END)
                            ON CONFLICT (container_id, object_key) DO UPDATE SET xid = EXCLUDED.xid, changed_utc = EXCLUDED.changed_utc,
                                writes = search_changes.writes + EXCLUDED.writes, value_type = EXCLUDED.value_type,
                                indexed_version = CASE WHEN NEW.state <> 'Active' THEN NULL ELSE GREATEST(EXCLUDED.indexed_version, search_changes.indexed_version) END;
                        END IF;
                    END IF;
                    IF TG_OP = 'DELETE' OR (TG_OP = 'UPDATE' AND (OLD.object_key <> NEW.object_key OR OLD.container_id <> NEW.container_id)) THEN
                        IF pepperx_search_indexed(OLD.container_id) THEN
                            INSERT INTO search_changes (container_id, object_key, xid, changed_utc, writes, value_type)
                            VALUES (OLD.container_id, OLD.object_key, pg_current_xact_id(), now(), 0, OLD.value_type)
                            ON CONFLICT (container_id, object_key) DO UPDATE SET xid = EXCLUDED.xid, changed_utc = EXCLUDED.changed_utc,
                                indexed_version = CASE WHEN TG_OP = 'UPDATE' THEN NULL ELSE search_changes.indexed_version END;
                        END IF;
                    END IF;
                    RETURN NULL;
                END;
                $$;


--
-- Name: pepperx_system_extents_gone(); Type: FUNCTION; Schema: public; Owner: -
--

CREATE FUNCTION public.pepperx_system_extents_gone() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
                BEGIN
                    UPDATE extent_shards s SET state = 'Deleting', attempts = 0, next_attempt_utc = now(), last_update_utc = now()
                        FROM gone g WHERE s.extent_id = g.id AND s.state <> 'Deleting';
                    RETURN NULL;
                END;
                $$;


SET default_tablespace = '';

SET default_table_access_method = heap;

--
-- Name: analytics_container_rollups; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.analytics_container_rollups (
    tier smallint NOT NULL,
    bucket_utc timestamp with time zone NOT NULL,
    node_id character varying(64) NOT NULL,
    container_id character varying(64) NOT NULL,
    protocol smallint NOT NULL,
    request_count bigint NOT NULL,
    error_count bigint NOT NULL,
    server_error_count bigint DEFAULT 0 NOT NULL,
    bytes_in bigint NOT NULL,
    bytes_out bigint NOT NULL,
    total_sum_us bigint NOT NULL,
    total_histogram bytea NOT NULL
);


--
-- Name: analytics_dimension_counts; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.analytics_dimension_counts (
    tier smallint NOT NULL,
    bucket_utc timestamp with time zone NOT NULL,
    node_id character varying(64) NOT NULL,
    kind smallint NOT NULL,
    protocol smallint NOT NULL,
    value character varying(160) NOT NULL,
    count bigint NOT NULL
);


--
-- Name: analytics_rollups; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.analytics_rollups (
    tier smallint NOT NULL,
    bucket_utc timestamp with time zone NOT NULL,
    node_id character varying(64) NOT NULL,
    protocol smallint NOT NULL,
    operation character varying(160) NOT NULL,
    status_class smallint NOT NULL,
    request_count bigint NOT NULL,
    bytes_in bigint NOT NULL,
    bytes_out bigint NOT NULL,
    ttfb_sum_us bigint NOT NULL,
    total_sum_us bigint NOT NULL,
    total_max_us bigint NOT NULL,
    ttfb_histogram bytea NOT NULL,
    total_histogram bytea NOT NULL,
    request_size_histogram bytea NOT NULL,
    response_size_histogram bytea NOT NULL
);


--
-- Name: analytics_samples; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.analytics_samples (
    tier smallint NOT NULL,
    bucket_utc timestamp with time zone NOT NULL,
    scope_node_id character varying(64) NOT NULL,
    metric smallint NOT NULL,
    dimension character varying(160) DEFAULT ''::character varying NOT NULL,
    value_last bigint NOT NULL,
    value_min bigint NOT NULL,
    value_max bigint NOT NULL,
    value_sum bigint NOT NULL,
    sample_count integer NOT NULL
);


--
-- Name: analytics_slow_requests; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.analytics_slow_requests (
    id character varying(64) NOT NULL,
    node_id character varying(64) NOT NULL,
    created_utc timestamp with time zone NOT NULL,
    protocol smallint NOT NULL,
    operation character varying(160) NOT NULL,
    container_id character varying(64),
    container_name character varying(160),
    object_key bytea,
    status_class smallint NOT NULL,
    status_code integer NOT NULL,
    ttfb_us bigint NOT NULL,
    total_us bigint NOT NULL,
    bytes_in bigint NOT NULL,
    bytes_out bigint NOT NULL,
    client character varying(160)
);


--
-- Name: analytics_top_keys; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.analytics_top_keys (
    tier smallint NOT NULL,
    bucket_utc timestamp with time zone NOT NULL,
    node_id character varying(64) NOT NULL,
    container_id character varying(64) NOT NULL,
    object_key bytea NOT NULL,
    count bigint NOT NULL,
    error_bound bigint NOT NULL,
    complete boolean DEFAULT false NOT NULL
);


--
-- Name: backup_extents; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.backup_extents (
    backup_id character varying(64) NOT NULL,
    extent_id character varying(64) NOT NULL
);


--
-- Name: backups; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.backups (
    id character varying(64) NOT NULL,
    name character varying(255) NOT NULL,
    container_id character varying(64),
    container_name character varying(255),
    state character varying(16) NOT NULL,
    node_id character varying(64),
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    completed_utc timestamp with time zone,
    expires_utc timestamp with time zone,
    object_count bigint DEFAULT 0 NOT NULL,
    total_bytes bigint DEFAULT 0 NOT NULL,
    extent_count bigint DEFAULT 0 NOT NULL,
    planned_objects bigint DEFAULT 0 NOT NULL,
    processed_objects bigint DEFAULT 0 NOT NULL,
    export_location text,
    error text,
    last_update_utc timestamp with time zone DEFAULT now() NOT NULL,
    include_versions boolean DEFAULT false NOT NULL
);


--
-- Name: clones; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.clones (
    container_id character varying(64) NOT NULL,
    container_name character varying(255) NOT NULL,
    source_container_id character varying(64) NOT NULL,
    source_container_name character varying(255) NOT NULL,
    source_snapshot_id character varying(64) NOT NULL,
    source_snapshot_name character varying(255) NOT NULL,
    implicit_snapshot boolean DEFAULT false NOT NULL,
    keep_snapshot boolean DEFAULT false NOT NULL,
    state character varying(16) NOT NULL,
    total_objects bigint DEFAULT 0 NOT NULL,
    copied_objects bigint DEFAULT 0 NOT NULL,
    copied_bytes bigint DEFAULT 0 NOT NULL,
    failed_objects bigint DEFAULT 0 NOT NULL,
    error text,
    node_id character varying(64),
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    completed_utc timestamp with time zone,
    last_update_utc timestamp with time zone DEFAULT now() NOT NULL
);


--
-- Name: cluster_settings; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.cluster_settings (
    id smallint NOT NULL,
    revision bigint NOT NULL,
    settings jsonb NOT NULL,
    updated_utc timestamp with time zone NOT NULL,
    updated_by text NOT NULL,
    CONSTRAINT cluster_settings_id_check CHECK ((id = 1))
);


--
-- Name: container_counters; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.container_counters (
    container_id character varying(64) NOT NULL,
    slot smallint NOT NULL,
    object_count bigint DEFAULT 0 NOT NULL,
    total_bytes bigint DEFAULT 0 NOT NULL,
    noncurrent_version_count bigint DEFAULT 0 NOT NULL,
    noncurrent_bytes bigint DEFAULT 0 NOT NULL,
    delete_marker_count bigint DEFAULT 0 NOT NULL,
    last_update_utc timestamp with time zone DEFAULT now() NOT NULL
)
WITH (fillfactor='50');


--
-- Name: containers; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.containers (
    id character varying(64) NOT NULL,
    name character varying(255) NOT NULL,
    tags jsonb DEFAULT '{}'::jsonb NOT NULL,
    object_count bigint DEFAULT 0 NOT NULL,
    total_bytes bigint DEFAULT 0 NOT NULL,
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    last_update_utc timestamp with time zone DEFAULT now() NOT NULL,
    cache_enabled boolean DEFAULT false NOT NULL,
    cache_policy character varying(8) DEFAULT 'LRU'::character varying NOT NULL,
    cache_max_objects integer DEFAULT 1000 NOT NULL,
    cache_max_memory_bytes bigint DEFAULT 0 NOT NULL,
    cache_evict_count integer DEFAULT 10 NOT NULL,
    cache_max_object_bytes bigint DEFAULT 1048576 NOT NULL,
    resp_database_index integer,
    multipart_upload_expiry_days integer,
    default_ttl_seconds bigint,
    versioning_state character varying(16) DEFAULT 'Unversioned'::character varying NOT NULL,
    noncurrent_version_expiration_days integer,
    newer_noncurrent_versions integer,
    expired_object_delete_marker_cleanup boolean DEFAULT false NOT NULL,
    noncurrent_version_count bigint DEFAULT 0 NOT NULL,
    noncurrent_bytes bigint DEFAULT 0 NOT NULL,
    delete_marker_count bigint DEFAULT 0 NOT NULL,
    policy_id character varying(64),
    volatile_storage boolean DEFAULT false NOT NULL
);


--
-- Name: extent_labels; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.extent_labels (
    id bigint NOT NULL,
    extent_id character varying(64) NOT NULL,
    container_id character varying(64) NOT NULL,
    label character varying(512) NOT NULL
);


--
-- Name: extent_labels_id_seq; Type: SEQUENCE; Schema: public; Owner: -
--

CREATE SEQUENCE public.extent_labels_id_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1;


--
-- Name: extent_labels_id_seq; Type: SEQUENCE OWNED BY; Schema: public; Owner: -
--

ALTER SEQUENCE public.extent_labels_id_seq OWNED BY public.extent_labels.id;


--
-- Name: extent_parts; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.extent_parts (
    extent_id character varying(64) NOT NULL,
    part_number integer NOT NULL,
    size_bytes bigint NOT NULL,
    checksum character varying(128)
);


--
-- Name: extent_read_leases; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.extent_read_leases (
    id character varying(64) NOT NULL,
    extent_id character varying(64) NOT NULL,
    node_id character varying(64) NOT NULL,
    acquired_utc timestamp with time zone DEFAULT now() NOT NULL,
    expires_utc timestamp with time zone NOT NULL
);


--
-- Name: extent_shards; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.extent_shards (
    extent_id character varying(64) NOT NULL,
    shard_index integer NOT NULL,
    generation integer NOT NULL,
    state character varying(16) DEFAULT 'Pending'::character varying NOT NULL,
    storage_node_id character varying(64),
    volume_id character varying(64),
    policy_id character varying(64) NOT NULL,
    scheme character varying(16) NOT NULL,
    layout_version integer DEFAULT 1 NOT NULL,
    shard_count integer NOT NULL,
    data_shards integer DEFAULT 0 NOT NULL,
    parity_shards integer DEFAULT 0 NOT NULL,
    min_write_shards integer NOT NULL,
    chunk_bytes integer NOT NULL,
    extent_size_bytes bigint DEFAULT 0 NOT NULL,
    extent_sha256 bytea,
    size_bytes bigint DEFAULT 0 NOT NULL,
    body_sha256 bytea,
    attempts integer DEFAULT 0 NOT NULL,
    next_attempt_utc timestamp with time zone,
    last_error text,
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    last_update_utc timestamp with time zone DEFAULT now() NOT NULL
)
WITH (fillfactor='85', autovacuum_vacuum_scale_factor='0.05');


--
-- Name: extent_tags; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.extent_tags (
    id bigint NOT NULL,
    extent_id character varying(64) NOT NULL,
    container_id character varying(64) NOT NULL,
    tag_key character varying(512) NOT NULL,
    tag_value text NOT NULL
);


--
-- Name: extent_tags_id_seq; Type: SEQUENCE; Schema: public; Owner: -
--

CREATE SEQUENCE public.extent_tags_id_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1;


--
-- Name: extent_tags_id_seq; Type: SEQUENCE OWNED BY; Schema: public; Owner: -
--

ALTER SEQUENCE public.extent_tags_id_seq OWNED BY public.extent_tags.id;


--
-- Name: extent_user_metadata; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.extent_user_metadata (
    id bigint NOT NULL,
    extent_id character varying(64) NOT NULL,
    container_id character varying(64) NOT NULL,
    meta_key character varying(2048) NOT NULL,
    meta_value text NOT NULL
);


--
-- Name: extent_user_metadata_id_seq; Type: SEQUENCE; Schema: public; Owner: -
--

CREATE SEQUENCE public.extent_user_metadata_id_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1;


--
-- Name: extent_user_metadata_id_seq; Type: SEQUENCE OWNED BY; Schema: public; Owner: -
--

ALTER SEQUENCE public.extent_user_metadata_id_seq OWNED BY public.extent_user_metadata.id;


--
-- Name: extents; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.extents (
    id character varying(64) NOT NULL,
    container_id character varying(64) NOT NULL,
    object_key bytea NOT NULL,
    state character varying(16) NOT NULL,
    size_bytes bigint NOT NULL,
    sha256 character varying(64) NOT NULL,
    content_type character varying(255),
    storage_driver character varying(32) NOT NULL,
    storage_location text NOT NULL,
    has_metadata_object boolean DEFAULT false NOT NULL,
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    last_update_utc timestamp with time zone DEFAULT now() NOT NULL,
    md5 character varying(32),
    etag character varying(64),
    expires_utc timestamp with time zone,
    value_type smallint DEFAULT 0 NOT NULL,
    version bigint DEFAULT 0 NOT NULL,
    member_count bigint DEFAULT 0 NOT NULL,
    member_bytes bigint DEFAULT 0 NOT NULL,
    snapshot_utc timestamp with time zone,
    encoding_hint character varying(16),
    source_extent_id character varying(64),
    file_extent_id character varying(64),
    version_id character varying(64) DEFAULT 'null'::character varying NOT NULL,
    version_seq bigint NOT NULL,
    is_delete_marker boolean DEFAULT false NOT NULL,
    noncurrent_since_utc timestamp with time zone,
    content_disposition text,
    content_encoding text,
    content_language text,
    cache_control text,
    expires_header text,
    checksum_algorithm character varying(16),
    checksum_value character varying(128),
    checksum_type character varying(16)
);


--
-- Name: extents_version_seq; Type: SEQUENCE; Schema: public; Owner: -
--

CREATE SEQUENCE public.extents_version_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1;


--
-- Name: extents_version_seq; Type: SEQUENCE OWNED BY; Schema: public; Owner: -
--

ALTER SEQUENCE public.extents_version_seq OWNED BY public.extents.version_seq;


--
-- Name: function_epochs; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.function_epochs (
    scope character varying(128) NOT NULL,
    epoch bigint NOT NULL
);


--
-- Name: function_libraries; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.function_libraries (
    scope character varying(128) NOT NULL,
    name text NOT NULL,
    engine character varying(32) NOT NULL,
    functions text[] NOT NULL,
    code bytea NOT NULL,
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    updated_utc timestamp with time zone DEFAULT now() NOT NULL,
    size bigint DEFAULT 0 NOT NULL
);


--
-- Name: hash_fields; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.hash_fields (
    extent_id character varying(64) NOT NULL,
    field bytea NOT NULL,
    value bytea NOT NULL,
    expires_utc timestamp with time zone,
    ordinal bigint NOT NULL
);


--
-- Name: hash_fields_ordinal_seq; Type: SEQUENCE; Schema: public; Owner: -
--

CREATE SEQUENCE public.hash_fields_ordinal_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1;


--
-- Name: hash_fields_ordinal_seq; Type: SEQUENCE OWNED BY; Schema: public; Owner: -
--

ALTER SEQUENCE public.hash_fields_ordinal_seq OWNED BY public.hash_fields.ordinal;


--
-- Name: json_documents; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.json_documents (
    extent_id character varying(64) NOT NULL,
    document bytea NOT NULL
);


--
-- Name: list_items; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.list_items (
    extent_id character varying(64) NOT NULL,
    "position" bigint NOT NULL,
    value bytea NOT NULL
);


--
-- Name: multipart_parts; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.multipart_parts (
    id character varying(64) NOT NULL,
    upload_id character varying(64) NOT NULL,
    part_number integer NOT NULL,
    size_bytes bigint NOT NULL,
    md5 character varying(32) NOT NULL,
    sha256 character varying(64) NOT NULL,
    storage_location text NOT NULL,
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    checksum character varying(128)
);


--
-- Name: multipart_upload_user_metadata; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.multipart_upload_user_metadata (
    id bigint NOT NULL,
    upload_id character varying(64) NOT NULL,
    meta_key character varying(2048) NOT NULL,
    meta_value text NOT NULL
);


--
-- Name: multipart_upload_user_metadata_id_seq; Type: SEQUENCE; Schema: public; Owner: -
--

CREATE SEQUENCE public.multipart_upload_user_metadata_id_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1;


--
-- Name: multipart_upload_user_metadata_id_seq; Type: SEQUENCE OWNED BY; Schema: public; Owner: -
--

ALTER SEQUENCE public.multipart_upload_user_metadata_id_seq OWNED BY public.multipart_upload_user_metadata.id;


--
-- Name: multipart_uploads; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.multipart_uploads (
    id character varying(64) NOT NULL,
    container_id character varying(64) NOT NULL,
    object_key character varying(1024) NOT NULL,
    content_type character varying(255),
    tags jsonb DEFAULT '{}'::jsonb NOT NULL,
    initiated_utc timestamp with time zone DEFAULT now() NOT NULL,
    expires_utc timestamp with time zone NOT NULL,
    object_ttl_seconds bigint,
    object_expires_utc timestamp with time zone,
    object_no_expiry boolean DEFAULT false NOT NULL,
    content_disposition text,
    content_encoding text,
    content_language text,
    cache_control text,
    expires_header text,
    checksum_algorithm character varying(16),
    checksum_type character varying(16)
);


--
-- Name: nodes; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.nodes (
    id character varying(64) NOT NULL,
    hostname text,
    started_utc timestamp with time zone DEFAULT now() NOT NULL,
    last_heartbeat_utc timestamp with time zone DEFAULT now() NOT NULL,
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    version character varying(64) DEFAULT ''::character varying NOT NULL,
    runs_background_jobs boolean DEFAULT false NOT NULL,
    protocols text[] DEFAULT '{}'::text[] NOT NULL,
    in_process_storage_node_id character varying(64),
    storage_settings jsonb DEFAULT '{}'::jsonb NOT NULL,
    settings_status jsonb
);


--
-- Name: orphan_shards; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.orphan_shards (
    storage_node_id character varying(64) NOT NULL,
    volume_id character varying(64) NOT NULL,
    extent_id character varying(64) NOT NULL,
    shard_index integer NOT NULL,
    generation integer NOT NULL,
    size_bytes bigint NOT NULL,
    last_write_utc timestamp with time zone NOT NULL,
    found_utc timestamp with time zone DEFAULT now() NOT NULL
);


--
-- Name: protection_policies; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.protection_policies (
    id character varying(64) NOT NULL,
    name character varying(64) NOT NULL,
    scheme character varying(16) NOT NULL,
    copies integer,
    data_shards integer,
    parity_shards integer,
    min_write_shards integer NOT NULL,
    domain_level character varying(8) NOT NULL,
    chunk_bytes integer NOT NULL,
    small_object_replication_below_bytes bigint,
    is_default boolean DEFAULT false NOT NULL,
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    last_update_utc timestamp with time zone DEFAULT now() NOT NULL
);


--
-- Name: rebalance_moves; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.rebalance_moves (
    id character varying(64) NOT NULL,
    plan_id character varying(64) NOT NULL,
    extent_id character varying(64) NOT NULL,
    shard_index integer NOT NULL,
    generation integer NOT NULL,
    source_volume_id character varying(64) NOT NULL,
    destination_volume_id character varying(64) NOT NULL,
    size_bytes bigint NOT NULL,
    state character varying(16) DEFAULT 'Pending'::character varying NOT NULL,
    node_id character varying(64),
    claimed_until_utc timestamp with time zone,
    error text,
    error_code character varying(32),
    error_context text,
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    last_update_utc timestamp with time zone DEFAULT now() NOT NULL
);


--
-- Name: rebalance_plans; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.rebalance_plans (
    id character varying(64) NOT NULL,
    state character varying(16) DEFAULT 'Planning'::character varying NOT NULL,
    tolerance_percent integer NOT NULL,
    fill_before_min double precision DEFAULT 0 NOT NULL,
    fill_before_max double precision DEFAULT 0 NOT NULL,
    fill_after_min double precision DEFAULT 0 NOT NULL,
    fill_after_max double precision DEFAULT 0 NOT NULL,
    total_moves bigint DEFAULT 0 NOT NULL,
    completed_moves bigint DEFAULT 0 NOT NULL,
    failed_moves bigint DEFAULT 0 NOT NULL,
    total_bytes bigint DEFAULT 0 NOT NULL,
    completed_bytes bigint DEFAULT 0 NOT NULL,
    job_id character varying(64),
    error text,
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    started_utc timestamp with time zone,
    completed_utc timestamp with time zone,
    last_update_utc timestamp with time zone DEFAULT now() NOT NULL
);


--
-- Name: request_history; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.request_history (
    id character varying(64) NOT NULL,
    method character varying(16) NOT NULL,
    path text NOT NULL,
    url text NOT NULL,
    status_code integer NOT NULL,
    duration_ms double precision NOT NULL,
    source_ip character varying(64),
    request_headers jsonb DEFAULT '{}'::jsonb NOT NULL,
    request_body text,
    request_body_bytes bigint DEFAULT 0 NOT NULL,
    request_body_truncated boolean DEFAULT false NOT NULL,
    response_headers jsonb DEFAULT '{}'::jsonb NOT NULL,
    response_body text,
    response_body_bytes bigint DEFAULT 0 NOT NULL,
    response_body_truncated boolean DEFAULT false NOT NULL,
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    completed_utc timestamp with time zone
);


--
-- Name: schema_migrations; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.schema_migrations (
    version integer NOT NULL,
    description text NOT NULL,
    applied_utc timestamp with time zone DEFAULT now() NOT NULL
);


--
-- Name: scripts; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.scripts (
    scope character varying(128) NOT NULL,
    sha character varying(40) NOT NULL,
    body bytea NOT NULL,
    loaded boolean NOT NULL,
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    last_used_utc timestamp with time zone DEFAULT now() NOT NULL
);


--
-- Name: search_catalog; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.search_catalog (
    container_id character varying(64) NOT NULL,
    version bigint DEFAULT 0 NOT NULL
);


--
-- Name: search_changes; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.search_changes (
    container_id character varying(64) NOT NULL,
    object_key bytea NOT NULL,
    xid xid8 NOT NULL,
    changed_utc timestamp with time zone DEFAULT now() NOT NULL,
    writes bigint DEFAULT 0 NOT NULL,
    value_type smallint,
    indexed_version bigint
);


--
-- Name: search_dictionaries; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.search_dictionaries (
    container_id character varying(64) NOT NULL,
    dictionary character varying(512) NOT NULL,
    term text NOT NULL
);


--
-- Name: search_documents; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.search_documents (
    index_id character varying(64) NOT NULL,
    extent_id character varying(64) NOT NULL,
    document_length integer DEFAULT 0 NOT NULL,
    score double precision DEFAULT 1 NOT NULL,
    payload bytea
);


--
-- Name: search_geo; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.search_geo (
    index_id character varying(64) NOT NULL,
    field character varying(512) NOT NULL,
    extent_id character varying(64) NOT NULL,
    geohash bigint NOT NULL,
    longitude double precision NOT NULL,
    latitude double precision NOT NULL
);


--
-- Name: search_indexes; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.search_indexes (
    id character varying(64) NOT NULL,
    container_id character varying(64) NOT NULL,
    name character varying(512) NOT NULL,
    definition jsonb DEFAULT '{}'::jsonb NOT NULL,
    state character varying(16) DEFAULT 'Indexing'::character varying NOT NULL,
    aliases text[] DEFAULT '{}'::text[] NOT NULL,
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    last_update_utc timestamp with time zone DEFAULT now() NOT NULL,
    target smallint,
    prefixes bytea[],
    doc_base bigint,
    doc_pruned bigint DEFAULT 0 NOT NULL,
    skip_scan boolean DEFAULT false NOT NULL,
    created_version bigint
);


--
-- Name: search_numeric; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.search_numeric (
    index_id character varying(64) NOT NULL,
    field character varying(512) NOT NULL,
    extent_id character varying(64) NOT NULL,
    value double precision NOT NULL
);


--
-- Name: search_synonyms; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.search_synonyms (
    index_id character varying(64) NOT NULL,
    group_id character varying(512) NOT NULL,
    term text NOT NULL,
    ordinal bigint NOT NULL
);


--
-- Name: search_synonyms_ordinal_seq; Type: SEQUENCE; Schema: public; Owner: -
--

CREATE SEQUENCE public.search_synonyms_ordinal_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1;


--
-- Name: search_synonyms_ordinal_seq; Type: SEQUENCE OWNED BY; Schema: public; Owner: -
--

ALTER SEQUENCE public.search_synonyms_ordinal_seq OWNED BY public.search_synonyms.ordinal;


--
-- Name: search_tags; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.search_tags (
    index_id character varying(64) NOT NULL,
    field character varying(512) NOT NULL,
    tag text NOT NULL,
    extent_id character varying(64) NOT NULL
);


--
-- Name: search_terms; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.search_terms (
    index_id character varying(64) NOT NULL,
    field character varying(512) NOT NULL,
    term text NOT NULL,
    extent_id character varying(64) NOT NULL,
    frequency integer DEFAULT 1 NOT NULL,
    positions integer[] DEFAULT '{}'::integer[] NOT NULL
);


--
-- Name: search_vectors; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.search_vectors (
    index_id character varying(64) NOT NULL,
    field character varying(512) NOT NULL,
    extent_id character varying(64) NOT NULL,
    vector bytea NOT NULL
);


--
-- Name: set_members; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.set_members (
    extent_id character varying(64) NOT NULL,
    member bytea NOT NULL,
    expires_utc timestamp with time zone
);


--
-- Name: sketch_meta; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.sketch_meta (
    extent_id character varying(64) NOT NULL,
    kind smallint NOT NULL,
    parameters jsonb DEFAULT '{}'::jsonb NOT NULL,
    counters jsonb DEFAULT '{}'::jsonb NOT NULL,
    page_size_bytes integer DEFAULT 1048576 NOT NULL,
    total_bytes bigint DEFAULT 0 NOT NULL
);


--
-- Name: sketch_pages; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.sketch_pages (
    extent_id character varying(64) NOT NULL,
    page_number integer NOT NULL,
    page bytea NOT NULL
);


--
-- Name: snapshot_entries; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.snapshot_entries (
    snapshot_id character varying(64) NOT NULL,
    object_key bytea NOT NULL,
    version_seq bigint NOT NULL,
    state character varying(16) NOT NULL,
    value_type smallint NOT NULL,
    extent_id character varying(64),
    size_bytes bigint DEFAULT 0 NOT NULL,
    expires_utc timestamp with time zone,
    record jsonb NOT NULL
);


--
-- Name: snapshot_schedules; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.snapshot_schedules (
    id character varying(64) NOT NULL,
    container_id character varying(64) NOT NULL,
    container_name character varying(255) NOT NULL,
    name character varying(64) NOT NULL,
    cron character varying(128) NOT NULL,
    keep_last integer,
    keep_hourly integer,
    keep_daily integer,
    keep_weekly integer,
    enabled boolean DEFAULT true NOT NULL,
    next_run_utc timestamp with time zone,
    last_run_utc timestamp with time zone,
    last_snapshot_id character varying(64),
    last_error text,
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    last_update_utc timestamp with time zone DEFAULT now() NOT NULL
);


--
-- Name: snapshots; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.snapshots (
    id character varying(64) NOT NULL,
    container_id character varying(64) NOT NULL,
    container_name character varying(255) NOT NULL,
    name character varying(255) NOT NULL,
    description text,
    state character varying(16) NOT NULL,
    kind character varying(16) NOT NULL,
    node_id character varying(64),
    as_of_utc timestamp with time zone,
    completed_utc timestamp with time zone,
    expires_utc timestamp with time zone,
    object_count bigint DEFAULT 0 NOT NULL,
    version_count bigint DEFAULT 0 NOT NULL,
    total_bytes bigint DEFAULT 0 NOT NULL,
    exclusive_bytes bigint,
    exclusive_utc timestamp with time zone,
    schedule_id character varying(64),
    capture_stall_ms double precision DEFAULT 0 NOT NULL,
    manifest_location text,
    error text,
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    last_update_utc timestamp with time zone DEFAULT now() NOT NULL,
    search_catalog jsonb
);


--
-- Name: storage_jobs; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.storage_jobs (
    id character varying(64) NOT NULL,
    parent_job_id character varying(64),
    kind character varying(16) NOT NULL,
    reason character varying(24) NOT NULL,
    state character varying(16) DEFAULT 'Queued'::character varying NOT NULL,
    priority integer DEFAULT 100 NOT NULL,
    storage_node_id character varying(64),
    volume_id character varying(64),
    container_id character varying(64),
    container_name character varying(255),
    policy_id character varying(64),
    rebalance_plan_id character varying(64),
    extent_id character varying(64),
    older_than_utc timestamp with time zone,
    plan_after character varying(64),
    node_id character varying(64),
    claimed_until_utc timestamp with time zone,
    total_extents bigint DEFAULT 0 NOT NULL,
    completed_extents bigint DEFAULT 0 NOT NULL,
    failed_extents bigint DEFAULT 0 NOT NULL,
    total_bytes bigint DEFAULT 0 NOT NULL,
    completed_bytes bigint DEFAULT 0 NOT NULL,
    planned boolean DEFAULT false NOT NULL,
    attempts integer DEFAULT 0 NOT NULL,
    error text,
    error_code character varying(32),
    error_context text,
    next_attempt_utc timestamp with time zone DEFAULT now() NOT NULL,
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    started_utc timestamp with time zone,
    completed_utc timestamp with time zone,
    last_update_utc timestamp with time zone DEFAULT now() NOT NULL
);


--
-- Name: storage_node_observations; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.storage_node_observations (
    storage_node_id character varying(64) NOT NULL,
    controller_id character varying(64) NOT NULL,
    last_success_utc timestamp with time zone,
    last_error text,
    last_error_code character varying(32),
    first_observed_utc timestamp with time zone DEFAULT now() NOT NULL,
    observed_utc timestamp with time zone DEFAULT now() NOT NULL
);


--
-- Name: storage_nodes; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.storage_nodes (
    id character varying(64) NOT NULL,
    hostname text NOT NULL,
    address text NOT NULL,
    host_header text,
    is_in_process boolean DEFAULT false NOT NULL,
    backend character varying(16) NOT NULL,
    version character varying(64) DEFAULT ''::character varying NOT NULL,
    protocol_version character varying(16) DEFAULT ''::character varying NOT NULL,
    boot_id character varying(64) DEFAULT ''::character varying NOT NULL,
    checked_boot_id character varying(64) DEFAULT ''::character varying NOT NULL,
    checked_utc timestamp with time zone,
    zone character varying(64) NOT NULL,
    rack character varying(64) NOT NULL,
    host character varying(255) NOT NULL,
    admin_state character varying(16) DEFAULT 'Active'::character varying NOT NULL,
    health character varying(16) DEFAULT 'Healthy'::character varying NOT NULL,
    down_since_utc timestamp with time zone,
    repair_started_utc timestamp with time zone,
    cluster_key_match character varying(16) DEFAULT 'Current'::character varying NOT NULL,
    last_error text,
    last_error_code character varying(32),
    drain_job_id character varying(64),
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    last_update_utc timestamp with time zone DEFAULT now() NOT NULL
);


--
-- Name: storage_volumes; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.storage_volumes (
    id character varying(64) NOT NULL,
    storage_node_id character varying(64) NOT NULL,
    path text DEFAULT ''::text NOT NULL,
    state character varying(16) DEFAULT 'Active'::character varying NOT NULL,
    drained_by_errors boolean DEFAULT false NOT NULL,
    health character varying(16) DEFAULT 'Healthy'::character varying NOT NULL,
    last_error text,
    failed_since_utc timestamp with time zone,
    drain_job_id character varying(64),
    shard_count bigint DEFAULT 0 NOT NULL,
    total_bytes bigint DEFAULT 0 NOT NULL,
    used_bytes bigint DEFAULT 0 NOT NULL,
    free_bytes bigint DEFAULT 0 NOT NULL,
    reserved_bytes bigint DEFAULT 0 NOT NULL,
    error_count bigint DEFAULT 0 NOT NULL,
    accepted_errors bigint DEFAULT 0 NOT NULL,
    last_scrub_completed_utc timestamp with time zone,
    scrub_started_utc timestamp with time zone,
    scrub_bytes_verified bigint DEFAULT 0 NOT NULL,
    scrub_bytes_total bigint DEFAULT 0 NOT NULL,
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    last_update_utc timestamp with time zone DEFAULT now() NOT NULL
);


--
-- Name: stream_consumers; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.stream_consumers (
    extent_id character varying(64) NOT NULL,
    group_name bytea NOT NULL,
    name bytea NOT NULL,
    seen_utc timestamp with time zone DEFAULT now() NOT NULL,
    active_utc timestamp with time zone
);


--
-- Name: stream_entries; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.stream_entries (
    extent_id character varying(64) NOT NULL,
    id_ms bigint NOT NULL,
    id_seq bigint NOT NULL,
    fields bytea NOT NULL
);


--
-- Name: stream_groups; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.stream_groups (
    extent_id character varying(64) NOT NULL,
    name bytea NOT NULL,
    last_delivered_ms bigint NOT NULL,
    last_delivered_seq bigint NOT NULL,
    entries_read bigint
);


--
-- Name: stream_meta; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.stream_meta (
    extent_id character varying(64) NOT NULL,
    last_id_ms bigint NOT NULL,
    last_id_seq bigint NOT NULL,
    max_deleted_ms bigint NOT NULL,
    max_deleted_seq bigint NOT NULL,
    entries_added bigint DEFAULT 0 NOT NULL
);


--
-- Name: stream_pending; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.stream_pending (
    extent_id character varying(64) NOT NULL,
    group_name bytea NOT NULL,
    id_ms bigint NOT NULL,
    id_seq bigint NOT NULL,
    consumer bytea NOT NULL,
    delivered_unix_ms bigint NOT NULL,
    delivery_count bigint DEFAULT 1 NOT NULL
);


--
-- Name: system_extents_version_seq; Type: SEQUENCE; Schema: public; Owner: -
--

CREATE SEQUENCE public.system_extents_version_seq
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1;


--
-- Name: system_extents; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.system_extents (
    id character varying(64) NOT NULL,
    kind character varying(24) NOT NULL,
    scope character varying(255) NOT NULL,
    name character varying(255) DEFAULT ''::character varying NOT NULL,
    version bigint DEFAULT nextval('public.system_extents_version_seq'::regclass) NOT NULL,
    state character varying(16) DEFAULT 'Pending'::character varying NOT NULL,
    size_bytes bigint DEFAULT 0 NOT NULL,
    created_utc timestamp with time zone DEFAULT now() NOT NULL,
    last_update_utc timestamp with time zone DEFAULT now() NOT NULL
);


--
-- Name: ts_labels; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.ts_labels (
    extent_id character varying(64) NOT NULL,
    container_id character varying(64) NOT NULL,
    name text NOT NULL,
    value text NOT NULL,
    "position" integer DEFAULT 0 NOT NULL
);


--
-- Name: ts_meta; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.ts_meta (
    extent_id character varying(64) NOT NULL,
    retention_ms bigint DEFAULT 0 NOT NULL,
    chunk_size_bytes integer DEFAULT 4096 NOT NULL,
    duplicate_policy character varying(16),
    ignore_max_time_diff_ms bigint DEFAULT 0 NOT NULL,
    ignore_max_val_diff double precision DEFAULT 0 NOT NULL,
    encoding character varying(16) DEFAULT 'COMPRESSED'::character varying NOT NULL,
    total_samples bigint DEFAULT 0 NOT NULL,
    first_ts bigint,
    last_ts bigint
);


--
-- Name: ts_rules; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.ts_rules (
    source_extent_id character varying(64) NOT NULL,
    destination_key bytea NOT NULL,
    aggregator character varying(16) NOT NULL,
    bucket_duration_ms bigint NOT NULL,
    alignment_ms bigint DEFAULT 0 NOT NULL,
    state bytea,
    "position" integer DEFAULT 0 NOT NULL
);


--
-- Name: ts_samples; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.ts_samples (
    extent_id character varying(64) NOT NULL,
    ts bigint NOT NULL,
    value double precision NOT NULL
);


--
-- Name: vset_elements; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.vset_elements (
    extent_id character varying(64) NOT NULL,
    element bytea NOT NULL,
    vector bytea NOT NULL,
    attributes bytea
);


--
-- Name: vset_meta; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.vset_meta (
    extent_id character varying(64) NOT NULL,
    dimensions integer NOT NULL,
    reduced_dimensions integer,
    quantization character varying(8) DEFAULT 'Q8'::character varying NOT NULL,
    projection bytea,
    m integer DEFAULT 16 NOT NULL,
    ef_construction integer DEFAULT 200 NOT NULL
);


--
-- Name: zset_members; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.zset_members (
    extent_id character varying(64) NOT NULL,
    member bytea NOT NULL,
    score double precision NOT NULL
);


--
-- Name: extent_labels id; Type: DEFAULT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_labels ALTER COLUMN id SET DEFAULT nextval('public.extent_labels_id_seq'::regclass);


--
-- Name: extent_tags id; Type: DEFAULT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_tags ALTER COLUMN id SET DEFAULT nextval('public.extent_tags_id_seq'::regclass);


--
-- Name: extent_user_metadata id; Type: DEFAULT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_user_metadata ALTER COLUMN id SET DEFAULT nextval('public.extent_user_metadata_id_seq'::regclass);


--
-- Name: extents version_seq; Type: DEFAULT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extents ALTER COLUMN version_seq SET DEFAULT nextval('public.extents_version_seq'::regclass);


--
-- Name: hash_fields ordinal; Type: DEFAULT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.hash_fields ALTER COLUMN ordinal SET DEFAULT nextval('public.hash_fields_ordinal_seq'::regclass);


--
-- Name: multipart_upload_user_metadata id; Type: DEFAULT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.multipart_upload_user_metadata ALTER COLUMN id SET DEFAULT nextval('public.multipart_upload_user_metadata_id_seq'::regclass);


--
-- Name: search_synonyms ordinal; Type: DEFAULT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_synonyms ALTER COLUMN ordinal SET DEFAULT nextval('public.search_synonyms_ordinal_seq'::regclass);


--
-- Data for Name: analytics_container_rollups; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.analytics_container_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 'ctr_my36r0a1_oiQameZiAUg', 1, 16, 0, 0, 211, 10902, 147430, '\x0101e6ff08bd8c030d74010c01000205010e0102020001010101020201040103011c01');
INSERT INTO public.analytics_container_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 'ctr_my36r0a1_oiQameZiAUg', 2, 5, 0, 0, 6291723, 6292126, 120988, '\x01019cb107c0d403059501010b01040119010c01');
INSERT INTO public.analytics_container_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 'ctr_my36r0cc_wuwON5VjBqL', 3, 7, 0, 0, 350, 196, 84321, '\x0101e19205a0c20207890101090101010301080106011a01');
INSERT INTO public.analytics_container_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 'ctr_my36r0cc_wuwON5VjBqL', 1, 1, 0, 0, 0, 604, 1747, '\x0101d30dd30d017b01');
INSERT INTO public.analytics_container_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 'ctr_my36r0a1_oiQameZiAUg', 1, 16, 0, 0, 211, 10902, 147430, '\x0101e6ff08bd8c030d74010c01000205010e0102020001010101020201040103011c01');
INSERT INTO public.analytics_container_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 'ctr_my36r0a1_oiQameZiAUg', 2, 5, 0, 0, 6291723, 6292126, 120988, '\x01019cb107c0d403059501010b01040119010c01');
INSERT INTO public.analytics_container_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 'ctr_my36r0cc_wuwON5VjBqL', 3, 7, 0, 0, 350, 196, 84321, '\x0101e19205a0c20207890101090101010301080106011a01');
INSERT INTO public.analytics_container_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 'ctr_my36r0cc_wuwON5VjBqL', 1, 1, 0, 0, 0, 604, 1747, '\x0101d30dd30d017b01');
INSERT INTO public.analytics_container_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 'ctr_my36r0a1_oiQameZiAUg', 1, 16, 0, 0, 211, 10902, 147430, '\x0101e6ff08bd8c030d74010c01000205010e0102020001010101020201040103011c01');
INSERT INTO public.analytics_container_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 'ctr_my36r0a1_oiQameZiAUg', 2, 5, 0, 0, 6291723, 6292126, 120988, '\x01019cb107c0d403059501010b01040119010c01');
INSERT INTO public.analytics_container_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 'ctr_my36r0cc_wuwON5VjBqL', 3, 7, 0, 0, 350, 196, 84321, '\x0101e19205a0c20207890101090101010301080106011a01');
INSERT INTO public.analytics_container_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 'ctr_my36r0cc_wuwON5VjBqL', 1, 1, 0, 0, 0, 604, 1747, '\x0101d30dd30d017b01');
INSERT INTO public.analytics_container_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 'ctr_my36r0a1_oiQameZiAUg', 1, 16, 0, 0, 211, 10902, 147430, '\x0101e6ff08bd8c030d74010c01000205010e0102020001010101020201040103011c01');
INSERT INTO public.analytics_container_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 'ctr_my36r0a1_oiQameZiAUg', 2, 5, 0, 0, 6291723, 6292126, 120988, '\x01019cb107c0d403059501010b01040119010c01');
INSERT INTO public.analytics_container_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 'ctr_my36r0cc_wuwON5VjBqL', 3, 7, 0, 0, 350, 196, 84321, '\x0101e19205a0c20207890101090101010301080106011a01');
INSERT INTO public.analytics_container_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 'ctr_my36r0cc_wuwON5VjBqL', 1, 1, 0, 0, 0, 604, 1747, '\x0101d30dd30d017b01');


--
-- Data for Name: analytics_dimension_counts; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.analytics_dimension_counts VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 1, '200', 11);
INSERT INTO public.analytics_dimension_counts VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 1, 'curl', 22);
INSERT INTO public.analytics_dimension_counts VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 1, '201', 10);
INSERT INTO public.analytics_dimension_counts VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 1, '204', 1);
INSERT INTO public.analytics_dimension_counts VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 2, '200', 6);
INSERT INTO public.analytics_dimension_counts VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 2, 'aws-cli', 6);
INSERT INTO public.analytics_dimension_counts VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 3, 'unknown', 14);
INSERT INTO public.analytics_dimension_counts VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 1, '200', 11);
INSERT INTO public.analytics_dimension_counts VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 1, 'curl', 22);
INSERT INTO public.analytics_dimension_counts VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 1, '201', 10);
INSERT INTO public.analytics_dimension_counts VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 1, '204', 1);
INSERT INTO public.analytics_dimension_counts VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 2, '200', 6);
INSERT INTO public.analytics_dimension_counts VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 2, 'aws-cli', 6);
INSERT INTO public.analytics_dimension_counts VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 3, 'unknown', 14);
INSERT INTO public.analytics_dimension_counts VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 1, '200', 11);
INSERT INTO public.analytics_dimension_counts VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 1, 'curl', 22);
INSERT INTO public.analytics_dimension_counts VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 1, '201', 10);
INSERT INTO public.analytics_dimension_counts VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 1, '204', 1);
INSERT INTO public.analytics_dimension_counts VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 2, '200', 6);
INSERT INTO public.analytics_dimension_counts VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 2, 'aws-cli', 6);
INSERT INTO public.analytics_dimension_counts VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 3, 'unknown', 14);
INSERT INTO public.analytics_dimension_counts VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 1, '200', 11);
INSERT INTO public.analytics_dimension_counts VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 1, 'curl', 22);
INSERT INTO public.analytics_dimension_counts VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 1, '201', 10);
INSERT INTO public.analytics_dimension_counts VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 1, '204', 1);
INSERT INTO public.analytics_dimension_counts VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 2, '200', 6);
INSERT INTO public.analytics_dimension_counts VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 2, 'aws-cli', 6);
INSERT INTO public.analytics_dimension_counts VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 3, 'unknown', 14);


--
-- Data for Name: analytics_rollups; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'GET /', 0, 2, 0, 234, 10522, 13804, 13642, '\x01019a52ac51023b016801', '\x0101ec6bca6a0244016501', '\x01020000010002', '\x0102ea0175010702');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'PUT /v1.0/containers', 0, 2, 120, 1220, 68634, 69060, 60313, '\x01019a980497d40302a101012b01', '\x0101c49b0499d70302a101012b01', '\x010278480206010001', '\x0102c409e904010a02');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'PUT /v1.0/containers/{container}/versioning', 0, 1, 19, 19, 13399, 13841, 13841, '\x0101d768d76801aa0101', '\x0101916c916c01ab0101', '\x01021313010501', '\x01021313010501');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'PUT /v1.0/containers/{container}/object', 0, 7, 192, 2836, 100984, 101419, 50749, '\x0101f89406878b03069a010202010101020104012001', '\x0101ab9806bd8c03079a0101000101010101020104012001', '\x0102c001230205060001', '\x01029416bc03010907');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'DELETE /v1.0/containers/{container}/object', 0, 1, 0, 0, 7885, 7952, 7952, '\x0101cd3dcd3d019e0101', '\x0101903e903e019f0101', '\x01020000010001', '\x01020000010001');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'ListBuckets', 0, 1, 0, 414, 33847, 34303, 34303, '\x0101b78802b7880201c00101', '\x0101ff8b02ff8b0201c00101', '\x01020000010001', '\x01029e039e03010901');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'ObjectExists', 0, 1, 0, 6291456, 5464, 5566, 5566, '\x0101d82ad82a01950101', '\x0101be2bbe2b01950101', '\x01020000010001', '\x01028080800380808003011701');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'CreateMultipartUpload', 0, 1, 0, 250, 9063, 9099, 9099, '\x0101e746e74601a10101', '\x01018b478b4701a10101', '\x01020000010001', '\x0102fa01fa01010801');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'UploadPart', 0, 2, 6291456, 0, 46273, 46355, 34670, '\x0101c1e902c58e0202a601011901', '\x010193ea02ee8e0202a601011901', '\x0102808080038080c0020215010101', '\x01020000010002');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'CompleteMultipartUpload', 0, 1, 267, 420, 59928, 59968, 59968, '\x010198d40398d40301cd0101', '\x0101c0d403c0d40301cd0101', '\x01028b028b02010901', '\x0102a403a403010901');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'SELECT', 0, 7, 161, 35, 5686, 6414, 6075, '\x0101b62cfc2a051b010102020100027301', '\x01018e32bb2f0528010101020100036801', '\x0102a10117010507', '\x01022305010307');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'SET', 0, 1, 59, 5, 41164, 41248, 41248, '\x0101ccc102ccc10201c40101', '\x0101a0c202a0c20201c40101', '\x01023b3b010601', '\x01020505010301');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'HSET', 0, 1, 89, 4, 12896, 12924, 12924, '\x0101e064e06401a90101', '\x0101fc64fc6401a90101', '\x01025959010701', '\x01020404010301');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'RPUSH', 0, 1, 65, 4, 9674, 9709, 9709, '\x0101ca4bca4b01a20101', '\x0101ed4bed4b01a20101', '\x01024141010701', '\x01020404010301');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'GET', 0, 1, 36, 23, 5035, 5070, 5070, '\x0101ab27ab2701930101', '\x0101ce27ce2701930101', '\x01022424010601', '\x01021717010501');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'HGETALL', 0, 1, 32, 64, 5513, 5549, 5549, '\x0101892b892b01950101', '\x0101ad2bad2b01950101', '\x01022020010601', '\x01024040010701');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'LRANGE', 0, 1, 48, 37, 6486, 6515, 6515, '\x0101d632d63201990101', '\x0101f332f33201990101', '\x01023030010601', '\x01022525010601');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'KEYS', 0, 1, 21, 59, 3275, 3306, 3306, '\x0101cb19cb1901890101', '\x0101ea19ea1901890101', '\x01021515010501', '\x01023b3b010601');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'GET /v1.0/containers/{container}', 0, 2, 0, 1224, 2992, 3070, 1747, '\x0101b017a40d0274010501', '\x0101fe17d30d0274010601', '\x01020000010002', '\x0102c809ec04010a02');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'POST /v1.0/backups', 0, 1, 66, 449, 64554, 64607, 64607, '\x0101aaf803aaf80301cf0101', '\x0101dff803dff80301cf0101', '\x01024242010701', '\x0102c103c103010901');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'GET /v1.0/containers/{container}/object/metadata', 0, 5, 0, 3698, 16685, 16900, 6878, '\x0101ad82019b35058001010001000104011201', '\x0101848401de3504810101000205011101', '\x01020000010005', '\x0102f21c8307010a05');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'GET /v1.0/containers/{container}/versions', 0, 1, 0, 3729, 5954, 5995, 5995, '\x0101c22ec22e01970101', '\x0101eb2eeb2e01970101', '\x01020000010001', '\x0102911d911d010c01');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, '', 0, 22, 397, 13409, 291609, 296648, 64607, '\x010199e611aaf803143b013801050105010001000104010f010203020100010001010100010101020102011d0104010101', '\x0101c88d12dff8031344012f0106010501000205010e010202000101010102010100010401020100011c0104010101', '\x01028d034804000b040700020002', '\x0102e168911d06000104010102010800090101');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, '', 0, 42, 6292631, 6306180, 535913, 542674, 64607, '\x0101e9da20aaf803201b010102020100021901380105010501000100010401010109010103010101010003020100010001010200020101010100010101000115020301030104020101', '\x0101d28f21dff8031f280101010201000315012f010601050100020501000109010102010201010002000101010102010200020301000101010001000114020301030104020101', '\x0102978980038080c00207000e040f0006000401010b010101', '\x010284f38003808080030a0003020a0102000200030001000a000901010a01');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, '', 0, 6, 6291723, 6292540, 154575, 155291, 59968, '\x0101cfb70998d403059501010b01040119020c01', '\x01019bbd09c0d403059501010b01040119020c01', '\x01028b8280038080c00204000308010b010101', '\x0102bc88800380808003040002070100020d01');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, '', 0, 14, 511, 231, 89729, 90735, 41248, '\x010181bd05ccc1020b1b010102020100026701090101020301080106011a01', '\x0101efc405a0c2020c28010101020100035a010901010101010101080106011a01', '\x0102ff035903050800040002', '\x0102e7014004030a010100020001');
INSERT INTO public.analytics_rollups VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, '', 0, 0, 0, 0, 0, 0, 0, '\x0101000000', '\x0101000000', '\x0102000000', '\x0102000000');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'GET /', 0, 2, 0, 234, 10522, 13804, 13642, '\x01019a52ac51023b016801', '\x0101ec6bca6a0244016501', '\x01020000010002', '\x0102ea0175010702');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'PUT /v1.0/containers', 0, 2, 120, 1220, 68634, 69060, 60313, '\x01019a980497d40302a101012b01', '\x0101c49b0499d70302a101012b01', '\x010278480206010001', '\x0102c409e904010a02');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'PUT /v1.0/containers/{container}/versioning', 0, 1, 19, 19, 13399, 13841, 13841, '\x0101d768d76801aa0101', '\x0101916c916c01ab0101', '\x01021313010501', '\x01021313010501');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'PUT /v1.0/containers/{container}/object', 0, 7, 192, 2836, 100984, 101419, 50749, '\x0101f89406878b03069a010202010101020104012001', '\x0101ab9806bd8c03079a0101000101010101020104012001', '\x0102c001230205060001', '\x01029416bc03010907');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'DELETE /v1.0/containers/{container}/object', 0, 1, 0, 0, 7885, 7952, 7952, '\x0101cd3dcd3d019e0101', '\x0101903e903e019f0101', '\x01020000010001', '\x01020000010001');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'ListBuckets', 0, 1, 0, 414, 33847, 34303, 34303, '\x0101b78802b7880201c00101', '\x0101ff8b02ff8b0201c00101', '\x01020000010001', '\x01029e039e03010901');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'ObjectExists', 0, 1, 0, 6291456, 5464, 5566, 5566, '\x0101d82ad82a01950101', '\x0101be2bbe2b01950101', '\x01020000010001', '\x01028080800380808003011701');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'CreateMultipartUpload', 0, 1, 0, 250, 9063, 9099, 9099, '\x0101e746e74601a10101', '\x01018b478b4701a10101', '\x01020000010001', '\x0102fa01fa01010801');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'UploadPart', 0, 2, 6291456, 0, 46273, 46355, 34670, '\x0101c1e902c58e0202a601011901', '\x010193ea02ee8e0202a601011901', '\x0102808080038080c0020215010101', '\x01020000010002');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'CompleteMultipartUpload', 0, 1, 267, 420, 59928, 59968, 59968, '\x010198d40398d40301cd0101', '\x0101c0d403c0d40301cd0101', '\x01028b028b02010901', '\x0102a403a403010901');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'SELECT', 0, 7, 161, 35, 5686, 6414, 6075, '\x0101b62cfc2a051b010102020100027301', '\x01018e32bb2f0528010101020100036801', '\x0102a10117010507', '\x01022305010307');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'SET', 0, 1, 59, 5, 41164, 41248, 41248, '\x0101ccc102ccc10201c40101', '\x0101a0c202a0c20201c40101', '\x01023b3b010601', '\x01020505010301');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'HSET', 0, 1, 89, 4, 12896, 12924, 12924, '\x0101e064e06401a90101', '\x0101fc64fc6401a90101', '\x01025959010701', '\x01020404010301');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'RPUSH', 0, 1, 65, 4, 9674, 9709, 9709, '\x0101ca4bca4b01a20101', '\x0101ed4bed4b01a20101', '\x01024141010701', '\x01020404010301');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'GET', 0, 1, 36, 23, 5035, 5070, 5070, '\x0101ab27ab2701930101', '\x0101ce27ce2701930101', '\x01022424010601', '\x01021717010501');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'HGETALL', 0, 1, 32, 64, 5513, 5549, 5549, '\x0101892b892b01950101', '\x0101ad2bad2b01950101', '\x01022020010601', '\x01024040010701');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'LRANGE', 0, 1, 48, 37, 6486, 6515, 6515, '\x0101d632d63201990101', '\x0101f332f33201990101', '\x01023030010601', '\x01022525010601');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'KEYS', 0, 1, 21, 59, 3275, 3306, 3306, '\x0101cb19cb1901890101', '\x0101ea19ea1901890101', '\x01021515010501', '\x01023b3b010601');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'GET /v1.0/containers/{container}', 0, 2, 0, 1224, 2992, 3070, 1747, '\x0101b017a40d0274010501', '\x0101fe17d30d0274010601', '\x01020000010002', '\x0102c809ec04010a02');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'POST /v1.0/backups', 0, 1, 66, 449, 64554, 64607, 64607, '\x0101aaf803aaf80301cf0101', '\x0101dff803dff80301cf0101', '\x01024242010701', '\x0102c103c103010901');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'GET /v1.0/containers/{container}/object/metadata', 0, 5, 0, 3698, 16685, 16900, 6878, '\x0101ad82019b35058001010001000104011201', '\x0101848401de3504810101000205011101', '\x01020000010005', '\x0102f21c8307010a05');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'GET /v1.0/containers/{container}/versions', 0, 1, 0, 3729, 5954, 5995, 5995, '\x0101c22ec22e01970101', '\x0101eb2eeb2e01970101', '\x01020000010001', '\x0102911d911d010c01');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, '', 0, 22, 397, 13409, 291609, 296648, 64607, '\x010199e611aaf803143b013801050105010001000104010f010203020100010001010100010101020102011d0104010101', '\x0101c88d12dff8031344012f0106010501000205010e010202000101010102010100010401020100011c0104010101', '\x01028d034804000b040700020002', '\x0102e168911d06000104010102010800090101');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, '', 0, 42, 6292631, 6306180, 535913, 542674, 64607, '\x0101e9da20aaf803201b010102020100021901380105010501000100010401010109010103010101010003020100010001010200020101010100010101000115020301030104020101', '\x0101d28f21dff8031f280101010201000315012f010601050100020501000109010102010201010002000101010102010200020301000101010001000114020301030104020101', '\x0102978980038080c00207000e040f0006000401010b010101', '\x010284f38003808080030a0003020a0102000200030001000a000901010a01');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, '', 0, 6, 6291723, 6292540, 154575, 155291, 59968, '\x0101cfb70998d403059501010b01040119020c01', '\x01019bbd09c0d403059501010b01040119020c01', '\x01028b8280038080c00204000308010b010101', '\x0102bc88800380808003040002070100020d01');
INSERT INTO public.analytics_rollups VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, '', 0, 14, 511, 231, 89729, 90735, 41248, '\x010181bd05ccc1020b1b010102020100026701090101020301080106011a01', '\x0101efc405a0c2020c28010101020100035a010901010101010101080106011a01', '\x0102ff035903050800040002', '\x0102e7014004030a010100020001');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'GET /', 0, 2, 0, 234, 10522, 13804, 13642, '\x01019a52ac51023b016801', '\x0101ec6bca6a0244016501', '\x01020000010002', '\x0102ea0175010702');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'PUT /v1.0/containers', 0, 2, 120, 1220, 68634, 69060, 60313, '\x01019a980497d40302a101012b01', '\x0101c49b0499d70302a101012b01', '\x010278480206010001', '\x0102c409e904010a02');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'PUT /v1.0/containers/{container}/versioning', 0, 1, 19, 19, 13399, 13841, 13841, '\x0101d768d76801aa0101', '\x0101916c916c01ab0101', '\x01021313010501', '\x01021313010501');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'PUT /v1.0/containers/{container}/object', 0, 7, 192, 2836, 100984, 101419, 50749, '\x0101f89406878b03069a010202010101020104012001', '\x0101ab9806bd8c03079a0101000101010101020104012001', '\x0102c001230205060001', '\x01029416bc03010907');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'DELETE /v1.0/containers/{container}/object', 0, 1, 0, 0, 7885, 7952, 7952, '\x0101cd3dcd3d019e0101', '\x0101903e903e019f0101', '\x01020000010001', '\x01020000010001');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'ListBuckets', 0, 1, 0, 414, 33847, 34303, 34303, '\x0101b78802b7880201c00101', '\x0101ff8b02ff8b0201c00101', '\x01020000010001', '\x01029e039e03010901');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'ObjectExists', 0, 1, 0, 6291456, 5464, 5566, 5566, '\x0101d82ad82a01950101', '\x0101be2bbe2b01950101', '\x01020000010001', '\x01028080800380808003011701');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'CreateMultipartUpload', 0, 1, 0, 250, 9063, 9099, 9099, '\x0101e746e74601a10101', '\x01018b478b4701a10101', '\x01020000010001', '\x0102fa01fa01010801');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'UploadPart', 0, 2, 6291456, 0, 46273, 46355, 34670, '\x0101c1e902c58e0202a601011901', '\x010193ea02ee8e0202a601011901', '\x0102808080038080c0020215010101', '\x01020000010002');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'CompleteMultipartUpload', 0, 1, 267, 420, 59928, 59968, 59968, '\x010198d40398d40301cd0101', '\x0101c0d403c0d40301cd0101', '\x01028b028b02010901', '\x0102a403a403010901');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'SELECT', 0, 7, 161, 35, 5686, 6414, 6075, '\x0101b62cfc2a051b010102020100027301', '\x01018e32bb2f0528010101020100036801', '\x0102a10117010507', '\x01022305010307');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'SET', 0, 1, 59, 5, 41164, 41248, 41248, '\x0101ccc102ccc10201c40101', '\x0101a0c202a0c20201c40101', '\x01023b3b010601', '\x01020505010301');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'HSET', 0, 1, 89, 4, 12896, 12924, 12924, '\x0101e064e06401a90101', '\x0101fc64fc6401a90101', '\x01025959010701', '\x01020404010301');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'RPUSH', 0, 1, 65, 4, 9674, 9709, 9709, '\x0101ca4bca4b01a20101', '\x0101ed4bed4b01a20101', '\x01024141010701', '\x01020404010301');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'GET', 0, 1, 36, 23, 5035, 5070, 5070, '\x0101ab27ab2701930101', '\x0101ce27ce2701930101', '\x01022424010601', '\x01021717010501');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'HGETALL', 0, 1, 32, 64, 5513, 5549, 5549, '\x0101892b892b01950101', '\x0101ad2bad2b01950101', '\x01022020010601', '\x01024040010701');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'LRANGE', 0, 1, 48, 37, 6486, 6515, 6515, '\x0101d632d63201990101', '\x0101f332f33201990101', '\x01023030010601', '\x01022525010601');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'KEYS', 0, 1, 21, 59, 3275, 3306, 3306, '\x0101cb19cb1901890101', '\x0101ea19ea1901890101', '\x01021515010501', '\x01023b3b010601');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'GET /v1.0/containers/{container}', 0, 2, 0, 1224, 2992, 3070, 1747, '\x0101b017a40d0274010501', '\x0101fe17d30d0274010601', '\x01020000010002', '\x0102c809ec04010a02');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'POST /v1.0/backups', 0, 1, 66, 449, 64554, 64607, 64607, '\x0101aaf803aaf80301cf0101', '\x0101dff803dff80301cf0101', '\x01024242010701', '\x0102c103c103010901');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'GET /v1.0/containers/{container}/object/metadata', 0, 5, 0, 3698, 16685, 16900, 6878, '\x0101ad82019b35058001010001000104011201', '\x0101848401de3504810101000205011101', '\x01020000010005', '\x0102f21c8307010a05');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'GET /v1.0/containers/{container}/versions', 0, 1, 0, 3729, 5954, 5995, 5995, '\x0101c22ec22e01970101', '\x0101eb2eeb2e01970101', '\x01020000010001', '\x0102911d911d010c01');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, '', 0, 22, 397, 13409, 291609, 296648, 64607, '\x010199e611aaf803143b013801050105010001000104010f010203020100010001010100010101020102011d0104010101', '\x0101c88d12dff8031344012f0106010501000205010e010202000101010102010100010401020100011c0104010101', '\x01028d034804000b040700020002', '\x0102e168911d06000104010102010800090101');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, '', 0, 42, 6292631, 6306180, 535913, 542674, 64607, '\x0101e9da20aaf803201b010102020100021901380105010501000100010401010109010103010101010003020100010001010200020101010100010101000115020301030104020101', '\x0101d28f21dff8031f280101010201000315012f010601050100020501000109010102010201010002000101010102010200020301000101010001000114020301030104020101', '\x0102978980038080c00207000e040f0006000401010b010101', '\x010284f38003808080030a0003020a0102000200030001000a000901010a01');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, '', 0, 6, 6291723, 6292540, 154575, 155291, 59968, '\x0101cfb70998d403059501010b01040119020c01', '\x01019bbd09c0d403059501010b01040119020c01', '\x01028b8280038080c00204000308010b010101', '\x0102bc88800380808003040002070100020d01');
INSERT INTO public.analytics_rollups VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, '', 0, 14, 511, 231, 89729, 90735, 41248, '\x010181bd05ccc1020b1b010102020100026701090101020301080106011a01', '\x0101efc405a0c2020c28010101020100035a010901010101010101080106011a01', '\x0102ff035903050800040002', '\x0102e7014004030a010100020001');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'GET /', 0, 2, 0, 234, 10522, 13804, 13642, '\x01019a52ac51023b016801', '\x0101ec6bca6a0244016501', '\x01020000010002', '\x0102ea0175010702');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'PUT /v1.0/containers', 0, 2, 120, 1220, 68634, 69060, 60313, '\x01019a980497d40302a101012b01', '\x0101c49b0499d70302a101012b01', '\x010278480206010001', '\x0102c409e904010a02');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'PUT /v1.0/containers/{container}/versioning', 0, 1, 19, 19, 13399, 13841, 13841, '\x0101d768d76801aa0101', '\x0101916c916c01ab0101', '\x01021313010501', '\x01021313010501');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'PUT /v1.0/containers/{container}/object', 0, 7, 192, 2836, 100984, 101419, 50749, '\x0101f89406878b03069a010202010101020104012001', '\x0101ab9806bd8c03079a0101000101010101020104012001', '\x0102c001230205060001', '\x01029416bc03010907');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'DELETE /v1.0/containers/{container}/object', 0, 1, 0, 0, 7885, 7952, 7952, '\x0101cd3dcd3d019e0101', '\x0101903e903e019f0101', '\x01020000010001', '\x01020000010001');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'ListBuckets', 0, 1, 0, 414, 33847, 34303, 34303, '\x0101b78802b7880201c00101', '\x0101ff8b02ff8b0201c00101', '\x01020000010001', '\x01029e039e03010901');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'ObjectExists', 0, 1, 0, 6291456, 5464, 5566, 5566, '\x0101d82ad82a01950101', '\x0101be2bbe2b01950101', '\x01020000010001', '\x01028080800380808003011701');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'CreateMultipartUpload', 0, 1, 0, 250, 9063, 9099, 9099, '\x0101e746e74601a10101', '\x01018b478b4701a10101', '\x01020000010001', '\x0102fa01fa01010801');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'UploadPart', 0, 2, 6291456, 0, 46273, 46355, 34670, '\x0101c1e902c58e0202a601011901', '\x010193ea02ee8e0202a601011901', '\x0102808080038080c0020215010101', '\x01020000010002');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'CompleteMultipartUpload', 0, 1, 267, 420, 59928, 59968, 59968, '\x010198d40398d40301cd0101', '\x0101c0d403c0d40301cd0101', '\x01028b028b02010901', '\x0102a403a403010901');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'SELECT', 0, 7, 161, 35, 5686, 6414, 6075, '\x0101b62cfc2a051b010102020100027301', '\x01018e32bb2f0528010101020100036801', '\x0102a10117010507', '\x01022305010307');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'SET', 0, 1, 59, 5, 41164, 41248, 41248, '\x0101ccc102ccc10201c40101', '\x0101a0c202a0c20201c40101', '\x01023b3b010601', '\x01020505010301');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'HSET', 0, 1, 89, 4, 12896, 12924, 12924, '\x0101e064e06401a90101', '\x0101fc64fc6401a90101', '\x01025959010701', '\x01020404010301');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'RPUSH', 0, 1, 65, 4, 9674, 9709, 9709, '\x0101ca4bca4b01a20101', '\x0101ed4bed4b01a20101', '\x01024141010701', '\x01020404010301');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'GET', 0, 1, 36, 23, 5035, 5070, 5070, '\x0101ab27ab2701930101', '\x0101ce27ce2701930101', '\x01022424010601', '\x01021717010501');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'HGETALL', 0, 1, 32, 64, 5513, 5549, 5549, '\x0101892b892b01950101', '\x0101ad2bad2b01950101', '\x01022020010601', '\x01024040010701');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'LRANGE', 0, 1, 48, 37, 6486, 6515, 6515, '\x0101d632d63201990101', '\x0101f332f33201990101', '\x01023030010601', '\x01022525010601');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'KEYS', 0, 1, 21, 59, 3275, 3306, 3306, '\x0101cb19cb1901890101', '\x0101ea19ea1901890101', '\x01021515010501', '\x01023b3b010601');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'GET /v1.0/containers/{container}', 0, 2, 0, 1224, 2992, 3070, 1747, '\x0101b017a40d0274010501', '\x0101fe17d30d0274010601', '\x01020000010002', '\x0102c809ec04010a02');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'POST /v1.0/backups', 0, 1, 66, 449, 64554, 64607, 64607, '\x0101aaf803aaf80301cf0101', '\x0101dff803dff80301cf0101', '\x01024242010701', '\x0102c103c103010901');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'GET /v1.0/containers/{container}/object/metadata', 0, 5, 0, 3698, 16685, 16900, 6878, '\x0101ad82019b35058001010001000104011201', '\x0101848401de3504810101000205011101', '\x01020000010005', '\x0102f21c8307010a05');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'GET /v1.0/containers/{container}/versions', 0, 1, 0, 3729, 5954, 5995, 5995, '\x0101c22ec22e01970101', '\x0101eb2eeb2e01970101', '\x01020000010001', '\x0102911d911d010c01');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, '', 0, 22, 397, 13409, 291609, 296648, 64607, '\x010199e611aaf803143b013801050105010001000104010f010203020100010001010100010101020102011d0104010101', '\x0101c88d12dff8031344012f0106010501000205010e010202000101010102010100010401020100011c0104010101', '\x01028d034804000b040700020002', '\x0102e168911d06000104010102010800090101');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, '', 0, 42, 6292631, 6306180, 535913, 542674, 64607, '\x0101e9da20aaf803201b010102020100021901380105010501000100010401010109010103010101010003020100010001010200020101010100010101000115020301030104020101', '\x0101d28f21dff8031f280101010201000315012f010601050100020501000109010102010201010002000101010102010200020301000101010001000114020301030104020101', '\x0102978980038080c00207000e040f0006000401010b010101', '\x010284f38003808080030a0003020a0102000200030001000a000901010a01');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, '', 0, 6, 6291723, 6292540, 154575, 155291, 59968, '\x0101cfb70998d403059501010b01040119020c01', '\x01019bbd09c0d403059501010b01040119020c01', '\x01028b8280038080c00204000308010b010101', '\x0102bc88800380808003040002070100020d01');
INSERT INTO public.analytics_rollups VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, '', 0, 14, 511, 231, 89729, 90735, 41248, '\x010181bd05ccc1020b1b010102020100026701090101020301080106011a01', '\x0101efc405a0c2020c28010101020100035a010901010101010101080106011a01', '\x0102ff035903050800040002', '\x0102e7014004030a010100020001');


--
-- Data for Name: analytics_samples; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 'Resp', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'Resp', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'Resp', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'Resp', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 'Websocket', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'Websocket', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'Websocket', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'Websocket', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 4, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 7, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 8, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 9, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 10, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 31, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 32, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', '', 16, '', 3996276899840, 3996276899840, 3996276899840, 3996276899840, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', '', 17, '', 2138347319296, 2138347319296, 2138347319296, 2138347319296, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', '', 11, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', '', 12, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', '', 18, '', 10884787, 10884787, 10884787, 10884787, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:09:00+00', '', 5, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', '', 16, '', 3996276899840, 3996276899840, 3996276899840, 11988830699520, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', '', 18, '', 11575823, 10884787, 11581107, 34041717, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', '', 15, 'String', 6, 6, 6, 12, 2);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', '', 15, 'Hash', 1, 1, 1, 2, 2);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', '', 15, 'List', 1, 1, 1, 2, 2);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', '', 13, 'ctr_my36r0a1_oiQameZiAUg', 5, 5, 5, 10, 2);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', '', 14, 'ctr_my36r0a1_oiQameZiAUg', 6291566, 6291566, 6291566, 12583132, 2);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', '', 33, 'ctr_my36r0a1_oiQameZiAUg', 3, 3, 3, 6, 2);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', '', 34, 'ctr_my36r0a1_oiQameZiAUg', 82, 82, 82, 164, 2);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', '', 35, 'ctr_my36r0a1_oiQameZiAUg', 1, 1, 1, 2, 2);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', '', 13, 'ctr_my36r0cc_wuwON5VjBqL', 3, 3, 3, 6, 2);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', '', 14, 'ctr_my36r0cc_wuwON5VjBqL', 55, 55, 55, 110, 2);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', '', 5, '', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 'Resp', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'Resp', 0, 0, 1, 1, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'Resp', 0, 0, 7, 7, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'Resp', 0, 0, 7, 7, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 'Websocket', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'Websocket', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'Websocket', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'Websocket', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 4, '', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 7, '', 0, 0, 1, 1, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 8, '', 0, 0, 1, 1, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 9, '', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 10, '', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 31, '', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 32, '', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', '', 16, '', 3996276899840, 3996276899840, 3996276899840, 11988830699520, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', '', 17, '', 2139468566528, 2138347319296, 2139468566528, 6416813060096, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 28, 'ctr_my36r0cc_wuwON5VjBqL', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 29, 'ctr_my36r0cc_wuwON5VjBqL', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 30, 'ctr_my36r0cc_wuwON5VjBqL', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 28, 'ctr_my36r0a1_oiQameZiAUg', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 29, 'ctr_my36r0a1_oiQameZiAUg', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 30, 'ctr_my36r0a1_oiQameZiAUg', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', '', 11, '', 2, 0, 2, 4, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', '', 12, '', 8, 0, 8, 16, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', '', 18, '', 11575823, 10884787, 11581107, 34041717, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', '', 15, 'String', 6, 6, 6, 12, 2);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', '', 15, 'Hash', 1, 1, 1, 2, 2);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', '', 15, 'List', 1, 1, 1, 2, 2);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', '', 13, 'ctr_my36r0a1_oiQameZiAUg', 5, 5, 5, 10, 2);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', '', 14, 'ctr_my36r0a1_oiQameZiAUg', 6291566, 6291566, 6291566, 12583132, 2);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', '', 33, 'ctr_my36r0a1_oiQameZiAUg', 3, 3, 3, 6, 2);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', '', 34, 'ctr_my36r0a1_oiQameZiAUg', 82, 82, 82, 164, 2);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', '', 35, 'ctr_my36r0a1_oiQameZiAUg', 1, 1, 1, 2, 2);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', '', 13, 'ctr_my36r0cc_wuwON5VjBqL', 3, 3, 3, 6, 2);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 'Resp', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'Resp', 1, 1, 1, 1, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'Resp', 7, 7, 7, 7, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'Resp', 7, 7, 7, 7, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 'Websocket', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'Websocket', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'Websocket', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'Websocket', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 4, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 7, '', 1, 1, 1, 1, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 8, '', 1, 1, 1, 1, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 9, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 10, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 31, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 32, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', '', 16, '', 3996276899840, 3996276899840, 3996276899840, 3996276899840, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', '', 17, '', 2138997174272, 2138997174272, 2138997174272, 2138997174272, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 28, 'ctr_my36r0cc_wuwON5VjBqL', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 29, 'ctr_my36r0cc_wuwON5VjBqL', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 30, 'ctr_my36r0cc_wuwON5VjBqL', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 28, 'ctr_my36r0a1_oiQameZiAUg', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 29, 'ctr_my36r0a1_oiQameZiAUg', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 30, 'ctr_my36r0a1_oiQameZiAUg', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', '', 11, '', 2, 2, 2, 2, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', '', 12, '', 8, 8, 8, 8, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', '', 18, '', 11581107, 11581107, 11581107, 11581107, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', '', 15, 'String', 6, 6, 6, 6, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', '', 15, 'Hash', 1, 1, 1, 1, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', '', 15, 'List', 1, 1, 1, 1, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', '', 13, 'ctr_my36r0a1_oiQameZiAUg', 5, 5, 5, 5, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', '', 14, 'ctr_my36r0a1_oiQameZiAUg', 6291566, 6291566, 6291566, 6291566, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', '', 33, 'ctr_my36r0a1_oiQameZiAUg', 3, 3, 3, 3, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', '', 34, 'ctr_my36r0a1_oiQameZiAUg', 82, 82, 82, 82, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', '', 35, 'ctr_my36r0a1_oiQameZiAUg', 1, 1, 1, 1, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', '', 13, 'ctr_my36r0cc_wuwON5VjBqL', 3, 3, 3, 3, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', '', 14, 'ctr_my36r0cc_wuwON5VjBqL', 55, 55, 55, 55, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:10:00+00', '', 5, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 'Resp', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'Resp', 0, 0, 1, 1, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'Resp', 0, 0, 7, 7, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'Resp', 0, 0, 7, 7, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 'Websocket', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'Websocket', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'Websocket', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'Websocket', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 4, '', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 7, '', 0, 0, 1, 1, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 8, '', 0, 0, 1, 1, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', '', 11, '', 2, 0, 2, 4, 3);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 'Resp', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'Resp', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'Resp', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'Resp', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 'Websocket', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'Websocket', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'Websocket', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'Websocket', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 4, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 7, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 8, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 9, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 10, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 31, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 32, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', '', 16, '', 3996276899840, 3996276899840, 3996276899840, 3996276899840, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', '', 17, '', 2139468566528, 2139468566528, 2139468566528, 2139468566528, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 28, 'ctr_my36r0cc_wuwON5VjBqL', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 29, 'ctr_my36r0cc_wuwON5VjBqL', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 30, 'ctr_my36r0cc_wuwON5VjBqL', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 28, 'ctr_my36r0a1_oiQameZiAUg', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 29, 'ctr_my36r0a1_oiQameZiAUg', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 30, 'ctr_my36r0a1_oiQameZiAUg', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', '', 11, '', 2, 2, 2, 2, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', '', 12, '', 8, 8, 8, 8, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', '', 18, '', 11575823, 11575823, 11575823, 11575823, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', '', 15, 'String', 6, 6, 6, 6, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', '', 15, 'Hash', 1, 1, 1, 1, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', '', 15, 'List', 1, 1, 1, 1, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', '', 13, 'ctr_my36r0a1_oiQameZiAUg', 5, 5, 5, 5, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', '', 14, 'ctr_my36r0a1_oiQameZiAUg', 6291566, 6291566, 6291566, 6291566, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', '', 33, 'ctr_my36r0a1_oiQameZiAUg', 3, 3, 3, 3, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', '', 34, 'ctr_my36r0a1_oiQameZiAUg', 82, 82, 82, 82, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', '', 35, 'ctr_my36r0a1_oiQameZiAUg', 1, 1, 1, 1, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', '', 13, 'ctr_my36r0cc_wuwON5VjBqL', 3, 3, 3, 3, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', '', 14, 'ctr_my36r0cc_wuwON5VjBqL', 55, 55, 55, 55, 1);
INSERT INTO public.analytics_samples VALUES (1, '2026-12-25 16:11:00+00', '', 5, '', 0, 0, 0, 0, 1);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 9, '', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 10, '', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 31, '', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 32, '', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', '', 17, '', 2139468566528, 2138347319296, 2139468566528, 6416813060096, 3);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 28, 'ctr_my36r0cc_wuwON5VjBqL', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 29, 'ctr_my36r0cc_wuwON5VjBqL', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 30, 'ctr_my36r0cc_wuwON5VjBqL', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 28, 'ctr_my36r0a1_oiQameZiAUg', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 29, 'ctr_my36r0a1_oiQameZiAUg', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 30, 'ctr_my36r0a1_oiQameZiAUg', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (15, '2026-12-25 16:00:00+00', '', 12, '', 8, 0, 8, 16, 3);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', '', 14, 'ctr_my36r0cc_wuwON5VjBqL', 55, 55, 55, 110, 2);
INSERT INTO public.analytics_samples VALUES (60, '2026-12-25 16:00:00+00', '', 5, '', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 'Resp', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'Resp', 0, 0, 1, 1, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'Resp', 0, 0, 7, 7, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'Resp', 0, 0, 7, 7, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 0, 'Websocket', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 1, 'Websocket', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 2, 'Websocket', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 3, 'Websocket', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 4, '', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 7, '', 0, 0, 1, 1, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 8, '', 0, 0, 1, 1, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 9, '', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 10, '', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 31, '', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 32, '', 0, 0, 0, 0, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', '', 16, '', 3996276899840, 3996276899840, 3996276899840, 11988830699520, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', '', 17, '', 2139468566528, 2138347319296, 2139468566528, 6416813060096, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 28, 'ctr_my36r0cc_wuwON5VjBqL', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 29, 'ctr_my36r0cc_wuwON5VjBqL', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 30, 'ctr_my36r0cc_wuwON5VjBqL', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 28, 'ctr_my36r0a1_oiQameZiAUg', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 29, 'ctr_my36r0a1_oiQameZiAUg', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', 'nod_my36qwdi_kwkwrhHm9ek', 30, 'ctr_my36r0a1_oiQameZiAUg', 0, 0, 0, 0, 2);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', '', 11, '', 2, 0, 2, 4, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', '', 12, '', 8, 0, 8, 16, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', '', 18, '', 11575823, 10884787, 11581107, 34041717, 3);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', '', 15, 'String', 6, 6, 6, 12, 2);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', '', 15, 'Hash', 1, 1, 1, 2, 2);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', '', 15, 'List', 1, 1, 1, 2, 2);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', '', 13, 'ctr_my36r0a1_oiQameZiAUg', 5, 5, 5, 10, 2);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', '', 14, 'ctr_my36r0a1_oiQameZiAUg', 6291566, 6291566, 6291566, 12583132, 2);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', '', 33, 'ctr_my36r0a1_oiQameZiAUg', 3, 3, 3, 6, 2);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', '', 34, 'ctr_my36r0a1_oiQameZiAUg', 82, 82, 82, 164, 2);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', '', 35, 'ctr_my36r0a1_oiQameZiAUg', 1, 1, 1, 2, 2);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', '', 13, 'ctr_my36r0cc_wuwON5VjBqL', 3, 3, 3, 6, 2);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', '', 14, 'ctr_my36r0cc_wuwON5VjBqL', 55, 55, 55, 110, 2);
INSERT INTO public.analytics_samples VALUES (360, '2026-12-25 12:00:00+00', '', 5, '', 0, 0, 0, 0, 3);


--
-- Data for Name: analytics_slow_requests; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: analytics_top_keys; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: backup_extents; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.backup_extents VALUES ('bkp_my36rxxk_ncyBKhPgWeP', 'ext_my36rbgd_a7dP4u4q7hk');
INSERT INTO public.backup_extents VALUES ('bkp_my36rxxk_ncyBKhPgWeP', 'ext_my36rbhr_k0BR1UXhoqj');
INSERT INTO public.backup_extents VALUES ('bkp_my36rxxk_ncyBKhPgWeP', 'ext_my36rbia_fds6ZXWjKTR');
INSERT INTO public.backup_extents VALUES ('bkp_my36rxxk_ncyBKhPgWeP', 'ext_my36rbip_y0Fx9HwkEGN');
INSERT INTO public.backup_extents VALUES ('bkp_my36rxxk_ncyBKhPgWeP', 'ext_my36rbj6_NWBO33dietb');
INSERT INTO public.backup_extents VALUES ('bkp_my36rxxk_ncyBKhPgWeP', 'ext_my36rbjl_8KXr9NumabJ');
INSERT INTO public.backup_extents VALUES ('bkp_my36rxxk_ncyBKhPgWeP', 'ext_my36rbjy_Qe7Fg0inM7x');
INSERT INTO public.backup_extents VALUES ('bkp_my36rxxk_ncyBKhPgWeP', 'ext_my36rpb0_mtS1Ntwp3me');
INSERT INTO public.backup_extents VALUES ('bkp_my36rxxk_ncyBKhPgWeP', 'ext_my36rtc4_FxZqwCdgaNG');
INSERT INTO public.backup_extents VALUES ('bkp_my36rxxk_ncyBKhPgWeP', 'ext_my36rxnk_SpQHpRbreft');
INSERT INTO public.backup_extents VALUES ('bkp_my36rxxk_ncyBKhPgWeP', 'ext_my36rxyf_QYenASxlxc6');


--
-- Data for Name: backups; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.backups VALUES ('bkp_my36rxxk_ncyBKhPgWeP', 'legacy060-full', NULL, NULL, 'Completed', 'nod_my36qwdi_kwkwrhHm9ek', '2026-12-25 16:09:49.448111+00', '2026-12-25 16:09:49.509126+00', NULL, 12, 6291703, 11, 11, 12, 'backups/bkp_my36rxxk_ncyBKhPgWeP', NULL, '2026-12-25 16:09:49.509126+00', true);


--
-- Data for Name: clones; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: cluster_settings; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: container_counters; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.container_counters VALUES ('ctr_my36r0a1_oiQameZiAUg', 60, -1, -22, 1, 22, 1, '2026-12-25 16:09:20.463813+00');
INSERT INTO public.container_counters VALUES ('ctr_my36r0a1_oiQameZiAUg', 58, 6, 6291588, 2, 60, 0, '2026-12-25 16:09:38.300108+00');
INSERT INTO public.container_counters VALUES ('ctr_my36r0cc_wuwON5VjBqL', 60, 3, 55, 0, 0, 0, '2026-12-25 16:09:44.068659+00');


--
-- Data for Name: containers; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.containers VALUES ('ctr_my36r0a1_oiQameZiAUg', 'legacy060-docs', '{"origin": "v0.6.0", "purpose": "fixture"}', 0, 0, '2026-12-25 16:09:05.833633+00', '2026-12-25 16:09:05.900222+00', true, 'LRU', 1000, 268435456, 10, 1048576, NULL, NULL, NULL, 'Enabled', NULL, NULL, false, 0, 0, 0, NULL, false);
INSERT INTO public.containers VALUES ('ctr_my36r0cc_wuwON5VjBqL', 'legacy060-cache', '{}', 0, 0, '2026-12-25 16:09:05.916674+00', '2026-12-25 16:09:05.916674+00', true, 'LRU', 1000, 268435456, 10, 1048576, 3, NULL, NULL, 'Unversioned', NULL, NULL, false, 0, 0, 0, NULL, false);


--
-- Data for Name: extent_labels; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.extent_labels VALUES (1, 'ext_my36rbj6_NWBO33dietb', 'ctr_my36r0a1_oiQameZiAUg', 'config');
INSERT INTO public.extent_labels VALUES (2, 'ext_my36rbj6_NWBO33dietb', 'ctr_my36r0a1_oiQameZiAUg', 'production');


--
-- Data for Name: extent_parts; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.extent_parts VALUES ('ext_my36rpb0_mtS1Ntwp3me', 1, 5242880, NULL);
INSERT INTO public.extent_parts VALUES ('ext_my36rpb0_mtS1Ntwp3me', 2, 1048576, NULL);


--
-- Data for Name: extent_read_leases; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: extent_shards; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.extent_shards VALUES ('ext_my36r0by_FBBbCHJfGan', 0, 1, 'Durable', 'stn_my36qwjl_P0xe3mwj0Xj', 'vol_my36qwjm_K4CS33HkjJS', 'pol_default', 'Replication', 1, 1, 0, 0, 1, 1048576, 397, '\x9a5ba22e72d38cd924ba1b467c1271b7d77f0b65173f733422321b5c9bea842c', 397, '\x9a5ba22e72d38cd924ba1b467c1271b7d77f0b65173f733422321b5c9bea842c', 0, NULL, NULL, '2026-12-25 16:09:05.902588+00', '2026-12-25 16:09:05.90651+00');
INSERT INTO public.extent_shards VALUES ('ext_my36r0ce_2BGU0lngZzw', 0, 1, 'Durable', 'stn_my36qwjl_P0xe3mwj0Xj', 'vol_my36qwjm_K4CS33HkjJS', 'pol_default', 'Replication', 1, 1, 0, 0, 1, 1048576, 387, '\x6352f98e8998d36d6418d15d3bc04e4bd0b385992d3cb38aa193959844bb483f', 387, '\x6352f98e8998d36d6418d15d3bc04e4bd0b385992d3cb38aa193959844bb483f', 0, NULL, NULL, '2026-12-25 16:09:05.91865+00', '2026-12-25 16:09:05.922728+00');
INSERT INTO public.extent_shards VALUES ('ext_my36rbgd_a7dP4u4q7hk', 0, 1, 'Durable', 'stn_my36qwjl_P0xe3mwj0Xj', 'vol_my36qwjm_K4CS33HkjJS', 'pol_default', 'Replication', 1, 1, 0, 0, 1, 1048576, 30, '\x351d69a15788ba64210fd2c8d687967247d25031399469522cceacbac0b09f24', 30, '\x351d69a15788ba64210fd2c8d687967247d25031399469522cceacbac0b09f24', 0, NULL, NULL, '2026-12-25 16:09:20.334627+00', '2026-12-25 16:09:20.342331+00');
INSERT INTO public.extent_shards VALUES ('ext_my36rbhr_k0BR1UXhoqj', 0, 1, 'Durable', 'stn_my36qwjl_P0xe3mwj0Xj', 'vol_my36qwjm_K4CS33HkjJS', 'pol_default', 'Replication', 1, 1, 0, 0, 1, 1048576, 30, '\x99e4db339f87743724a66336a8d6db55f0447c28fc526a0538a21feb4a64502b', 30, '\x99e4db339f87743724a66336a8d6db55f0447c28fc526a0538a21feb4a64502b', 0, NULL, NULL, '2026-12-25 16:09:20.367976+00', '2026-12-25 16:09:20.372844+00');
INSERT INTO public.extent_shards VALUES ('ext_my36rbia_fds6ZXWjKTR', 0, 1, 'Durable', 'stn_my36qwjl_P0xe3mwj0Xj', 'vol_my36qwjm_K4CS33HkjJS', 'pol_default', 'Replication', 1, 1, 0, 0, 1, 1048576, 28, '\x7c3409386173011e68ecdd97187d809123576e238839994fa45a97f50df68560', 28, '\x7c3409386173011e68ecdd97187d809123576e238839994fa45a97f50df68560', 0, NULL, NULL, '2026-12-25 16:09:20.38644+00', '2026-12-25 16:09:20.39099+00');
INSERT INTO public.extent_shards VALUES ('ext_my36rbip_y0Fx9HwkEGN', 0, 1, 'Durable', 'stn_my36qwjl_P0xe3mwj0Xj', 'vol_my36qwjm_K4CS33HkjJS', 'pol_default', 'Replication', 1, 1, 0, 0, 1, 1048576, 21, '\x052058bae64c3a57da18056d6c95ce4e2c97ee294252646fd3c538e17e257a4e', 21, '\x052058bae64c3a57da18056d6c95ce4e2c97ee294252646fd3c538e17e257a4e', 0, NULL, NULL, '2026-12-25 16:09:20.401069+00', '2026-12-25 16:09:20.405967+00');
INSERT INTO public.extent_shards VALUES ('ext_my36rbj6_NWBO33dietb', 0, 1, 'Durable', 'stn_my36qwjl_P0xe3mwj0Xj', 'vol_my36qwjm_K4CS33HkjJS', 'pol_default', 'Replication', 1, 1, 0, 0, 1, 1048576, 35, '\x575e06c3bc852b54f80b8812ab5bdeb054050423fb736a0ec0c217a05126b3ee', 35, '\x575e06c3bc852b54f80b8812ab5bdeb054050423fb736a0ec0c217a05126b3ee', 0, NULL, NULL, '2026-12-25 16:09:20.41837+00', '2026-12-25 16:09:20.422948+00');
INSERT INTO public.extent_shards VALUES ('ext_my36rbjl_8KXr9NumabJ', 0, 1, 'Durable', 'stn_my36qwjl_P0xe3mwj0Xj', 'vol_my36qwjm_K4CS33HkjJS', 'pol_default', 'Replication', 1, 1, 0, 0, 1, 1048576, 26, '\x9819347ef8b45c8b3c22cd1b909843eca0877255e5bbb4f72bdf86b3f9e87d28', 26, '\x9819347ef8b45c8b3c22cd1b909843eca0877255e5bbb4f72bdf86b3f9e87d28', 0, NULL, NULL, '2026-12-25 16:09:20.433276+00', '2026-12-25 16:09:20.437654+00');
INSERT INTO public.extent_shards VALUES ('ext_my36rbjy_Qe7Fg0inM7x', 0, 1, 'Durable', 'stn_my36qwjl_P0xe3mwj0Xj', 'vol_my36qwjm_K4CS33HkjJS', 'pol_default', 'Replication', 1, 1, 0, 0, 1, 1048576, 22, '\xd5489d26d78337c4095583ad1204cb9ae4b6713e4f8a5809c19e18ebe83aaf66', 22, '\xd5489d26d78337c4095583ad1204cb9ae4b6713e4f8a5809c19e18ebe83aaf66', 0, NULL, NULL, '2026-12-25 16:09:20.446136+00', '2026-12-25 16:09:20.450731+00');
INSERT INTO public.extent_shards VALUES ('ext_my36rpb0_mtS1Ntwp3me', 0, 1, 'Durable', 'stn_my36qwjl_P0xe3mwj0Xj', 'vol_my36qwjm_K4CS33HkjJS', 'pol_default', 'Replication', 1, 1, 0, 0, 1, 1048576, 6291456, '\x106afac658937122dab4f509c208e412071b3fa205d068ba4f1921d044420995', 6291456, '\x106afac658937122dab4f509c208e412071b3fa205d068ba4f1921d044420995', 0, NULL, NULL, '2026-12-25 16:09:38.278125+00', '2026-12-25 16:09:38.299475+00');
INSERT INTO public.extent_shards VALUES ('ext_my36rtc4_FxZqwCdgaNG', 0, 1, 'Durable', 'stn_my36qwjl_P0xe3mwj0Xj', 'vol_my36qwjm_K4CS33HkjJS', 'pol_default', 'Replication', 1, 1, 0, 0, 1, 1048576, 16, '\xc5f06e89a49f7f2d2f59aeb732a6f9dc75271cd230a5ec8664227a33b67ba897', 16, '\xc5f06e89a49f7f2d2f59aeb732a6f9dc75271cd230a5ec8664227a33b67ba897', 0, NULL, NULL, '2026-12-25 16:09:43.494083+00', '2026-12-25 16:09:43.515928+00');
INSERT INTO public.extent_shards VALUES ('ext_my36rxnk_SpQHpRbreft', 0, 1, 'Durable', 'stn_my36qwjl_P0xe3mwj0Xj', 'vol_my36qwjm_K4CS33HkjJS', 'pol_default', 'Replication', 1, 1, 0, 0, 1, 1048576, 39, '\xddd6f50188d3ff61112092647fed39084be1f1312ae27f6ee4b34348decedb71', 39, '\xddd6f50188d3ff61112092647fed39084be1f1312ae27f6ee4b34348decedb71', 0, NULL, NULL, '2026-12-25 16:09:49.091039+00', '2026-12-25 16:09:49.10266+00');
INSERT INTO public.extent_shards VALUES ('ext_my36rxyf_QYenASxlxc6', 0, 1, 'Durable', 'stn_my36qwjl_P0xe3mwj0Xj', 'vol_my36qwjm_K4CS33HkjJS', 'pol_default', 'Replication', 1, 1, 0, 0, 1, 1048576, 24, '\xfd74df7f88fc9cd5cb303c9e62af868f7d0e92df980fdd784daf65ba3ed37bec', 24, '\xfd74df7f88fc9cd5cb303c9e62af868f7d0e92df980fdd784daf65ba3ed37bec', 0, NULL, NULL, '2026-12-25 16:09:49.479373+00', '2026-12-25 16:09:49.485362+00');
INSERT INTO public.extent_shards VALUES ('ext_my36rxz2_JE4TXradcNS', 0, 1, 'Durable', 'stn_my36qwjl_P0xe3mwj0Xj', 'vol_my36qwjm_K4CS33HkjJS', 'pol_default', 'Replication', 1, 1, 0, 0, 1, 1048576, 11033, '\x1265113bbb20765033991d253c397166d5d45f24607457f80a92302e36b7f150', 11033, '\x1265113bbb20765033991d253c397166d5d45f24607457f80a92302e36b7f150', 0, NULL, NULL, '2026-12-25 16:09:49.502686+00', '2026-12-25 16:09:49.50725+00');


--
-- Data for Name: extent_tags; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.extent_tags VALUES (1, 'ext_my36rbj6_NWBO33dietb', 'ctr_my36r0a1_oiQameZiAUg', 'env', 'prod');
INSERT INTO public.extent_tags VALUES (2, 'ext_my36rbj6_NWBO33dietb', 'ctr_my36r0a1_oiQameZiAUg', 'owner', 'platform');


--
-- Data for Name: extent_user_metadata; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.extent_user_metadata VALUES (1, 'ext_my36rbj6_NWBO33dietb', 'ctr_my36r0a1_oiQameZiAUg', 'author', 'fixture-bot');
INSERT INTO public.extent_user_metadata VALUES (2, 'ext_my36rbj6_NWBO33dietb', 'ctr_my36r0a1_oiQameZiAUg', 'mtime', '1766678400');
INSERT INTO public.extent_user_metadata VALUES (3, 'ext_my36rpb0_mtS1Ntwp3me', 'ctr_my36r0a1_oiQameZiAUg', 'source', 'multipart');
INSERT INTO public.extent_user_metadata VALUES (4, 'ext_my36rpb0_mtS1Ntwp3me', 'ctr_my36r0a1_oiQameZiAUg', 'parts', '2');


--
-- Data for Name: extents; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.extents VALUES ('ext_my36rbgd_a7dP4u4q7hk', 'ctr_my36r0a1_oiQameZiAUg', '\x7265706f7274732f323032362f71312e747874', 'Noncurrent', 30, '351d69a15788ba64210fd2c8d687967247d25031399469522cceacbac0b09f24', 'text/plain', 'Distributed', 'ctr_my36r0a1_oiQameZiAUg/ext_my36rbgd_a7dP4u4q7hk', false, '2026-12-25 16:09:20.31725+00', '2026-12-25 16:09:20.373382+00', 'cb3c2444fb22395d5660e6e0f9ddb5da', NULL, NULL, 0, 1, 0, 0, NULL, NULL, NULL, NULL, '00my36rbgd6w7ixenhqxms3t1o1fprbl', 2, false, '2026-12-25 16:09:20.373382+00', NULL, NULL, NULL, NULL, NULL, 'Crc64Nvme', 'wBcSKP0CO7o=', 'FullObject');
INSERT INTO public.extents VALUES ('ext_my36rbhr_k0BR1UXhoqj', 'ctr_my36r0a1_oiQameZiAUg', '\x7265706f7274732f323032362f71312e747874', 'Noncurrent', 30, '99e4db339f87743724a66336a8d6db55f0447c28fc526a0538a21feb4a64502b', 'text/plain', 'Distributed', 'ctr_my36r0a1_oiQameZiAUg/ext_my36rbhr_k0BR1UXhoqj', false, '2026-12-25 16:09:20.367463+00', '2026-12-25 16:09:20.39138+00', '4dfff4affb191335649606c75da04776', NULL, NULL, 0, 2, 0, 0, NULL, NULL, NULL, NULL, '00my36rbhr507ndc3on3pcuv24ecdyht', 4, false, '2026-12-25 16:09:20.39138+00', NULL, NULL, NULL, NULL, NULL, 'Crc64Nvme', 'fVXP/DFTyWo=', 'FullObject');
INSERT INTO public.extents VALUES ('ext_my36rbia_fds6ZXWjKTR', 'ctr_my36r0a1_oiQameZiAUg', '\x7265706f7274732f323032362f71312e747874', 'Active', 28, '7c3409386173011e68ecdd97187d809123576e238839994fa45a97f50df68560', 'text/plain', 'Distributed', 'ctr_my36r0a1_oiQameZiAUg/ext_my36rbia_fds6ZXWjKTR', false, '2026-12-25 16:09:20.38638+00', '2026-12-25 16:09:20.391776+00', 'f2eb789606e51fc566fdabd46fd5d525', NULL, NULL, 0, 3, 0, 0, NULL, NULL, NULL, NULL, '00my36rbiaacp5yyx801votcpagnxtjh', 6, false, NULL, NULL, NULL, NULL, NULL, NULL, 'Crc64Nvme', 'aCMUZv7BcuY=', 'FullObject');
INSERT INTO public.extents VALUES ('ext_my36rbip_y0Fx9HwkEGN', 'ctr_my36r0a1_oiQameZiAUg', '\x7265706f7274732f323032362f71322e747874', 'Active', 21, '052058bae64c3a57da18056d6c95ce4e2c97ee294252646fd3c538e17e257a4e', 'text/plain; charset=utf-8', 'Distributed', 'ctr_my36r0a1_oiQameZiAUg/ext_my36rbip_y0Fx9HwkEGN', false, '2026-12-25 16:09:20.401097+00', '2026-12-25 16:09:20.406746+00', '1be5c032ef1f711242793762b3f504ca', NULL, NULL, 0, 1, 0, 0, NULL, NULL, NULL, NULL, '00my36rbipd9sk0vl8x9j850b5r2jmoy', 8, false, NULL, NULL, NULL, NULL, NULL, NULL, 'Crc64Nvme', 'Szvi85mIOI4=', 'FullObject');
INSERT INTO public.extents VALUES ('ext_my36rbj6_NWBO33dietb', 'ctr_my36r0a1_oiQameZiAUg', '\x636f6e6669672f6170702e6a736f6e', 'Active', 35, '575e06c3bc852b54f80b8812ab5bdeb054050423fb736a0ec0c217a05126b3ee', 'application/json', 'Distributed', 'ctr_my36r0a1_oiQameZiAUg/ext_my36rbj6_NWBO33dietb', true, '2026-12-25 16:09:20.418387+00', '2026-12-25 16:09:20.423641+00', '39cfc3b0cf490c4c757538046f6b9456', NULL, NULL, 0, 1, 0, 0, NULL, NULL, NULL, NULL, '00my36rbj674xx00fgpydl6n0is8tmlw', 10, false, NULL, 'attachment; filename="app.json"', NULL, NULL, 'max-age=3600', NULL, 'Crc64Nvme', 'wtA2Bf1f5GE=', 'FullObject');
INSERT INTO public.extents VALUES ('ext_my36rbjl_8KXr9NumabJ', 'ctr_my36r0a1_oiQameZiAUg', '\x617263686976652f6b6565702d666f72657665722e747874', 'Active', 26, '9819347ef8b45c8b3c22cd1b909843eca0877255e5bbb4f72bdf86b3f9e87d28', 'text/plain', 'Distributed', 'ctr_my36r0a1_oiQameZiAUg/ext_my36rbjl_8KXr9NumabJ', false, '2026-12-25 16:09:20.433402+00', '2026-12-25 16:09:20.438323+00', 'a4544d748b6e64581ded76b3ff97c6c2', NULL, '2099-12-31 23:59:59+00', 0, 1, 0, 0, NULL, NULL, NULL, NULL, '00my36rbjl7k9m7vuxfszuk2dxkckf25', 12, false, NULL, NULL, NULL, NULL, NULL, NULL, 'Crc64Nvme', 'fXHCNRp++LQ=', 'FullObject');
INSERT INTO public.extents VALUES ('ext_my36rbjy_Qe7Fg0inM7x', 'ctr_my36r0a1_oiQameZiAUg', '\x6472616674732f6469736361726465642e747874', 'Noncurrent', 22, 'd5489d26d78337c4095583ad1204cb9ae4b6713e4f8a5809c19e18ebe83aaf66', 'text/plain', 'Distributed', 'ctr_my36r0a1_oiQameZiAUg/ext_my36rbjy_Qe7Fg0inM7x', false, '2026-12-25 16:09:20.44623+00', '2026-12-25 16:09:20.463813+00', '3e95a3d7f46a45d95f9a493880c79b85', NULL, NULL, 0, 1, 0, 0, NULL, NULL, NULL, NULL, '00my36rbjyyvn4xccq13grojaxjk1wo4', 14, false, '2026-12-25 16:09:20.463813+00', NULL, NULL, NULL, NULL, NULL, 'Crc64Nvme', 'egU3K0TmgC8=', 'FullObject');
INSERT INTO public.extents VALUES ('ext_my36rbkh_fBEMA4opKiH', 'ctr_my36r0a1_oiQameZiAUg', '\x6472616674732f6469736361726465642e747874', 'DeleteMarker', 0, '', NULL, 'Distributed', '', false, '2026-12-25 16:09:20.465329+00', '2026-12-25 16:09:20.465329+00', NULL, NULL, NULL, 0, 2, 0, 0, NULL, NULL, NULL, NULL, '00my36rbkh19k6mnhuqrylysgsx3yarq', 15, true, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL);
INSERT INTO public.extents VALUES ('ext_my36rpb0_mtS1Ntwp3me', 'ctr_my36r0a1_oiQameZiAUg', '\x6d656469612f626c6f622e62696e', 'Active', 6291456, '106afac658937122dab4f509c208e412071b3fa205d068ba4f1921d044420995', 'application/octet-stream', 'Distributed', 'ctr_my36r0a1_oiQameZiAUg/ext_my36rpb0_mtS1Ntwp3me', false, '2026-12-25 16:09:38.268213+00', '2026-12-25 16:09:38.30051+00', '89020f91a3463b8f9e87b8bc45190064', 'b7f87509e13976fc66b1bea55d3969a2-2', NULL, 0, 1, 0, 0, NULL, NULL, NULL, NULL, '00my36rpb0u343ebsj6xc2qfok7d8qf9', 17, false, NULL, NULL, NULL, NULL, NULL, NULL, 'Crc64Nvme', 'l8Bxb06AlhA=', 'FullObject');
INSERT INTO public.extents VALUES ('ext_my36rtc4_FxZqwCdgaNG', 'ctr_my36r0cc_wuwON5VjBqL', '\x73657373696f6e3a6772656574696e67', 'Active', 16, 'c5f06e89a49f7f2d2f59aeb732a6f9dc75271cd230a5ec8664227a33b67ba897', 'application/octet-stream', 'Distributed', 'ctr_my36r0cc_wuwON5VjBqL/ext_my36rtc4_FxZqwCdgaNG', false, '2026-12-25 16:09:43.492652+00', '2026-12-25 16:09:43.493275+00', '7eb216a95e19362076587fef9e4f3c1e', NULL, NULL, 0, 1, 0, 0, NULL, NULL, NULL, NULL, 'null', 19, false, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL);
INSERT INTO public.extents VALUES ('ext_my36rxnk_SpQHpRbreft', 'ctr_my36r0cc_wuwON5VjBqL', '\x757365723a31303031', 'Snapshot', 39, 'ddd6f50188d3ff61112092647fed39084be1f1312ae27f6ee4b34348decedb71', NULL, 'Distributed', 'ctr_my36r0cc_wuwON5VjBqL/ext_my36rxnk_SpQHpRbreft', false, '2026-12-25 16:09:49.088496+00', '2026-12-25 16:09:49.106595+00', '9f622c734d935180fca18e9d4bbb4087', NULL, NULL, 1, 2, 0, 0, NULL, NULL, 'ext_my36rtli_cJyUBWAlIjl', NULL, 'null', 22, false, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL);
INSERT INTO public.extents VALUES ('ext_my36rtli_cJyUBWAlIjl', 'ctr_my36r0cc_wuwON5VjBqL', '\x757365723a31303031', 'Active', 24, '', NULL, 'Distributed', 'ctr_my36r0cc_wuwON5VjBqL/ext_my36rxnk_SpQHpRbreft', false, '2026-12-25 16:09:43.830459+00', '2026-12-25 16:09:43.826174+00', NULL, NULL, NULL, 1, 2, 3, 24, '2026-12-25 16:09:49.106595+00', NULL, NULL, NULL, 'null', 20, false, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL);
INSERT INTO public.extents VALUES ('ext_my36rxyf_QYenASxlxc6', 'ctr_my36r0cc_wuwON5VjBqL', '\x71756575653a6a6f6273', 'Snapshot', 24, 'fd74df7f88fc9cd5cb303c9e62af868f7d0e92df980fdd784daf65ba3ed37bec', NULL, 'Distributed', 'ctr_my36r0cc_wuwON5VjBqL/ext_my36rxyf_QYenASxlxc6', false, '2026-12-25 16:09:49.478801+00', '2026-12-25 16:09:49.488858+00', '0db93c1b63113f03ac79f227823ce3fd', NULL, NULL, 2, 2, 0, 0, NULL, NULL, 'ext_my36rts7_LGaRaFXcsnv', NULL, 'null', 23, false, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL);
INSERT INTO public.extents VALUES ('ext_my36rts7_LGaRaFXcsnv', 'ctr_my36r0cc_wuwON5VjBqL', '\x71756575653a6a6f6273', 'Active', 15, '', NULL, 'Distributed', 'ctr_my36r0cc_wuwON5VjBqL/ext_my36rxyf_QYenASxlxc6', false, '2026-12-25 16:09:44.071251+00', '2026-12-25 16:09:44.068659+00', NULL, NULL, NULL, 2, 2, 3, 15, '2026-12-25 16:09:49.488858+00', NULL, NULL, NULL, 'null', 21, false, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL);


--
-- Data for Name: function_epochs; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: function_libraries; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: hash_fields; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.hash_fields VALUES ('ext_my36rtli_cJyUBWAlIjl', '\x6e616d65', '\x416461', NULL, 1);
INSERT INTO public.hash_fields VALUES ('ext_my36rtli_cJyUBWAlIjl', '\x726f6c65', '\x61646d696e', NULL, 2);
INSERT INTO public.hash_fields VALUES ('ext_my36rtli_cJyUBWAlIjl', '\x766973697473', '\x3432', NULL, 3);


--
-- Data for Name: json_documents; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: list_items; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.list_items VALUES ('ext_my36rts7_LGaRaFXcsnv', 0, '\x6a6f622d31');
INSERT INTO public.list_items VALUES ('ext_my36rts7_LGaRaFXcsnv', 1048576, '\x6a6f622d32');
INSERT INTO public.list_items VALUES ('ext_my36rts7_LGaRaFXcsnv', 2097152, '\x6a6f622d33');


--
-- Data for Name: multipart_parts; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: multipart_upload_user_metadata; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: multipart_uploads; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: nodes; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.nodes VALUES ('nod_my36qwdi_kwkwrhHm9ek', 'Joels-MacBook-Pro', '2026-12-25 16:09:01.052291+00', '2026-12-25 16:11:06.060132+00', '2026-12-25 16:09:01.052248+00', '0.6.0', true, '{REST,S3,RESP,WebSockets}', 'stn_my36qwjl_P0xe3mwj0Xj', '{"VolumeErrorLimit": 10, "RepairConcurrency": 4, "OrphanGraceSeconds": 86400, "RepairDelaySeconds": 600, "RepairBytesPerSecond": 104857600, "RebalanceTolerancePercent": 10, "StorageNodeDownAfterSeconds": 60, "StorageNodeSuspectAfterSeconds": 15}', '{"Error": null, "Revision": 0, "RestartRequired": []}');


--
-- Data for Name: orphan_shards; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: protection_policies; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.protection_policies VALUES ('pol_default', 'default', 'Replication', 1, NULL, NULL, 1, 'Host', 1048576, NULL, true, '2026-12-25 16:09:01.008545+00', '2026-12-25 16:09:01.008545+00');


--
-- Data for Name: rebalance_moves; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: rebalance_plans; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: request_history; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: schema_migrations; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.schema_migrations VALUES (1, 'Initial schema', '2026-12-25 16:09:00.857336+00');
INSERT INTO public.schema_migrations VALUES (2, 'Per-container cache settings', '2026-12-25 16:09:00.874383+00');
INSERT INTO public.schema_migrations VALUES (3, 'Per-container RESP database index', '2026-12-25 16:09:00.876625+00');
INSERT INTO public.schema_migrations VALUES (4, 'S3 multipart uploads', '2026-12-25 16:09:00.877597+00');
INSERT INTO public.schema_migrations VALUES (5, 'Per-container multipart upload expiry', '2026-12-25 16:09:00.880092+00');
INSERT INTO public.schema_migrations VALUES (6, 'Object expiry and per-container default TTL', '2026-12-25 16:09:00.880693+00');
INSERT INTO public.schema_migrations VALUES (7, 'Native data types', '2026-12-25 16:09:00.882225+00');
INSERT INTO public.schema_migrations VALUES (8, 'Object versioning', '2026-12-25 16:09:00.915224+00');
INSERT INTO public.schema_migrations VALUES (9, 'Object attributes', '2026-12-25 16:09:00.92046+00');
INSERT INTO public.schema_migrations VALUES (10, 'Container counter slots', '2026-12-25 16:09:00.925816+00');
INSERT INTO public.schema_migrations VALUES (11, 'Lua scripts', '2026-12-25 16:09:00.926799+00');
INSERT INTO public.schema_migrations VALUES (12, 'Function libraries', '2026-12-25 16:09:00.927881+00');
INSERT INTO public.schema_migrations VALUES (13, 'Function library sizes', '2026-12-25 16:09:00.929057+00');
INSERT INTO public.schema_migrations VALUES (14, 'Search changes logged at commit', '2026-12-25 16:09:00.929757+00');
INSERT INTO public.schema_migrations VALUES (15, 'Search changes: indexing writes, any isolation, flushes', '2026-12-25 16:09:00.934018+00');
INSERT INTO public.schema_migrations VALUES (16, 'Search changes: marks that survive a move to another cluster', '2026-12-25 16:09:00.937024+00');
INSERT INTO public.schema_migrations VALUES (17, 'Values whose last change missed their snapshot', '2026-12-25 16:09:00.940899+00');
INSERT INTO public.schema_migrations VALUES (18, 'Storage nodes, protection policies, and shards', '2026-12-25 16:09:00.941756+00');
INSERT INTO public.schema_migrations VALUES (19, 'Settings of the whole cluster', '2026-12-25 16:09:00.954205+00');
INSERT INTO public.schema_migrations VALUES (20, 'Container snapshots, schedules, and clones', '2026-12-25 16:09:00.955393+00');
INSERT INTO public.schema_migrations VALUES (21, 'Search catalog of a snapshot', '2026-12-25 16:09:00.96039+00');


--
-- Data for Name: scripts; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: search_catalog; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: search_changes; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: search_dictionaries; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: search_documents; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: search_geo; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: search_indexes; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: search_numeric; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: search_synonyms; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: search_tags; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: search_terms; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: search_vectors; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: set_members; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: sketch_meta; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: sketch_pages; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: snapshot_entries; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: snapshot_schedules; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: snapshots; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: storage_jobs; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: storage_node_observations; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.storage_node_observations VALUES ('stn_my36qwjl_P0xe3mwj0Xj', 'nod_my36qwdi_kwkwrhHm9ek', '2026-12-25 16:11:06.192265+00', NULL, NULL, '2026-12-25 16:09:01.022114+00', '2026-12-25 16:11:06.192265+00');


--
-- Data for Name: storage_nodes; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.storage_nodes VALUES ('stn_my36qwjl_P0xe3mwj0Xj', 'Joels-MacBook-Pro', 'in-process', NULL, true, 'Disk', '0.6.0', '1.0', '7692cd554788426497f107fd3f7cbc66', '7692cd554788426497f107fd3f7cbc66', '2026-12-25 16:09:01.084057+00', 'default', 'default', 'node', 'Active', 'Healthy', NULL, NULL, 'Current', NULL, NULL, NULL, '2026-12-25 16:09:01.022114+00', '2026-12-25 16:11:06.192265+00');


--
-- Data for Name: storage_volumes; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.storage_volumes VALUES ('vol_my36qwjm_K4CS33HkjJS', 'stn_my36qwjl_P0xe3mwj0Xj', '/private/tmp/claude-501/s/303439286982/scratchpad/run060/storage/volume', 'Active', false, 'Healthy', NULL, NULL, NULL, 14, 3996276899840, 6319888, 2139466850304, 0, 0, 0, NULL, NULL, 0, 6319888, '2026-12-25 16:09:01.022114+00', '2026-12-25 16:11:06.192265+00');


--
-- Data for Name: stream_consumers; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: stream_entries; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: stream_groups; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: stream_meta; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: stream_pending; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: system_extents; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.system_extents VALUES ('ext_my36r0by_FBBbCHJfGan', 'ContainerManifest', 'ctr_my36r0a1_oiQameZiAUg', '', 2, 'Active', 397, '2026-12-25 16:09:05.902001+00', '2026-12-25 16:09:05.907219+00');
INSERT INTO public.system_extents VALUES ('ext_my36r0ce_2BGU0lngZzw', 'ContainerManifest', 'ctr_my36r0cc_wuwON5VjBqL', '', 3, 'Active', 387, '2026-12-25 16:09:05.918005+00', '2026-12-25 16:09:05.923336+00');
INSERT INTO public.system_extents VALUES ('ext_my36rxz2_JE4TXradcNS', 'BackupExport', 'bkp_my36rxxk_ncyBKhPgWeP', '', 6, 'Active', 11033, '2026-12-25 16:09:49.502167+00', '2026-12-25 16:09:49.507683+00');


--
-- Data for Name: ts_labels; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: ts_meta; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: ts_rules; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: ts_samples; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: vset_elements; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: vset_meta; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: zset_members; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Name: extent_labels_id_seq; Type: SEQUENCE SET; Schema: public; Owner: -
--

SELECT pg_catalog.setval('public.extent_labels_id_seq', 2, true);


--
-- Name: extent_tags_id_seq; Type: SEQUENCE SET; Schema: public; Owner: -
--

SELECT pg_catalog.setval('public.extent_tags_id_seq', 2, true);


--
-- Name: extent_user_metadata_id_seq; Type: SEQUENCE SET; Schema: public; Owner: -
--

SELECT pg_catalog.setval('public.extent_user_metadata_id_seq', 4, true);


--
-- Name: extents_version_seq; Type: SEQUENCE SET; Schema: public; Owner: -
--

SELECT pg_catalog.setval('public.extents_version_seq', 23, true);


--
-- Name: hash_fields_ordinal_seq; Type: SEQUENCE SET; Schema: public; Owner: -
--

SELECT pg_catalog.setval('public.hash_fields_ordinal_seq', 3, true);


--
-- Name: multipart_upload_user_metadata_id_seq; Type: SEQUENCE SET; Schema: public; Owner: -
--

SELECT pg_catalog.setval('public.multipart_upload_user_metadata_id_seq', 2, true);


--
-- Name: search_synonyms_ordinal_seq; Type: SEQUENCE SET; Schema: public; Owner: -
--

SELECT pg_catalog.setval('public.search_synonyms_ordinal_seq', 1, false);


--
-- Name: system_extents_version_seq; Type: SEQUENCE SET; Schema: public; Owner: -
--

SELECT pg_catalog.setval('public.system_extents_version_seq', 6, true);


--
-- Name: analytics_container_rollups analytics_container_rollups_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.analytics_container_rollups
    ADD CONSTRAINT analytics_container_rollups_pkey PRIMARY KEY (tier, bucket_utc, node_id, container_id, protocol);


--
-- Name: analytics_dimension_counts analytics_dimension_counts_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.analytics_dimension_counts
    ADD CONSTRAINT analytics_dimension_counts_pkey PRIMARY KEY (tier, bucket_utc, node_id, kind, protocol, value);


--
-- Name: analytics_rollups analytics_rollups_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.analytics_rollups
    ADD CONSTRAINT analytics_rollups_pkey PRIMARY KEY (tier, bucket_utc, node_id, protocol, operation, status_class);


--
-- Name: analytics_samples analytics_samples_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.analytics_samples
    ADD CONSTRAINT analytics_samples_pkey PRIMARY KEY (tier, bucket_utc, scope_node_id, metric, dimension);


--
-- Name: analytics_slow_requests analytics_slow_requests_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.analytics_slow_requests
    ADD CONSTRAINT analytics_slow_requests_pkey PRIMARY KEY (id);


--
-- Name: analytics_top_keys analytics_top_keys_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.analytics_top_keys
    ADD CONSTRAINT analytics_top_keys_pkey PRIMARY KEY (tier, bucket_utc, node_id, container_id, object_key);


--
-- Name: backup_extents backup_extents_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.backup_extents
    ADD CONSTRAINT backup_extents_pkey PRIMARY KEY (backup_id, extent_id);


--
-- Name: backups backups_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.backups
    ADD CONSTRAINT backups_pkey PRIMARY KEY (id);


--
-- Name: clones clones_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.clones
    ADD CONSTRAINT clones_pkey PRIMARY KEY (container_id);


--
-- Name: cluster_settings cluster_settings_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.cluster_settings
    ADD CONSTRAINT cluster_settings_pkey PRIMARY KEY (id);


--
-- Name: container_counters container_counters_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.container_counters
    ADD CONSTRAINT container_counters_pkey PRIMARY KEY (container_id, slot);


--
-- Name: containers containers_name_key; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.containers
    ADD CONSTRAINT containers_name_key UNIQUE (name);


--
-- Name: containers containers_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.containers
    ADD CONSTRAINT containers_pkey PRIMARY KEY (id);


--
-- Name: extent_labels extent_labels_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_labels
    ADD CONSTRAINT extent_labels_pkey PRIMARY KEY (id);


--
-- Name: extent_parts extent_parts_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_parts
    ADD CONSTRAINT extent_parts_pkey PRIMARY KEY (extent_id, part_number);


--
-- Name: extent_read_leases extent_read_leases_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_read_leases
    ADD CONSTRAINT extent_read_leases_pkey PRIMARY KEY (id);


--
-- Name: extent_shards extent_shards_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_shards
    ADD CONSTRAINT extent_shards_pkey PRIMARY KEY (extent_id, shard_index, generation);


--
-- Name: extent_tags extent_tags_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_tags
    ADD CONSTRAINT extent_tags_pkey PRIMARY KEY (id);


--
-- Name: extent_user_metadata extent_user_metadata_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_user_metadata
    ADD CONSTRAINT extent_user_metadata_pkey PRIMARY KEY (id);


--
-- Name: extents extents_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extents
    ADD CONSTRAINT extents_pkey PRIMARY KEY (id);


--
-- Name: function_epochs function_epochs_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.function_epochs
    ADD CONSTRAINT function_epochs_pkey PRIMARY KEY (scope);


--
-- Name: function_libraries function_libraries_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.function_libraries
    ADD CONSTRAINT function_libraries_pkey PRIMARY KEY (scope, name);


--
-- Name: hash_fields hash_fields_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.hash_fields
    ADD CONSTRAINT hash_fields_pkey PRIMARY KEY (extent_id, field);


--
-- Name: json_documents json_documents_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.json_documents
    ADD CONSTRAINT json_documents_pkey PRIMARY KEY (extent_id);


--
-- Name: list_items list_items_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.list_items
    ADD CONSTRAINT list_items_pkey PRIMARY KEY (extent_id, "position");


--
-- Name: multipart_parts multipart_parts_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.multipart_parts
    ADD CONSTRAINT multipart_parts_pkey PRIMARY KEY (id);


--
-- Name: multipart_upload_user_metadata multipart_upload_user_metadata_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.multipart_upload_user_metadata
    ADD CONSTRAINT multipart_upload_user_metadata_pkey PRIMARY KEY (id);


--
-- Name: multipart_uploads multipart_uploads_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.multipart_uploads
    ADD CONSTRAINT multipart_uploads_pkey PRIMARY KEY (id);


--
-- Name: nodes nodes_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.nodes
    ADD CONSTRAINT nodes_pkey PRIMARY KEY (id);


--
-- Name: orphan_shards orphan_shards_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.orphan_shards
    ADD CONSTRAINT orphan_shards_pkey PRIMARY KEY (storage_node_id, extent_id, shard_index, generation);


--
-- Name: protection_policies protection_policies_name_key; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.protection_policies
    ADD CONSTRAINT protection_policies_name_key UNIQUE (name);


--
-- Name: protection_policies protection_policies_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.protection_policies
    ADD CONSTRAINT protection_policies_pkey PRIMARY KEY (id);


--
-- Name: rebalance_moves rebalance_moves_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.rebalance_moves
    ADD CONSTRAINT rebalance_moves_pkey PRIMARY KEY (id);


--
-- Name: rebalance_plans rebalance_plans_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.rebalance_plans
    ADD CONSTRAINT rebalance_plans_pkey PRIMARY KEY (id);


--
-- Name: request_history request_history_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.request_history
    ADD CONSTRAINT request_history_pkey PRIMARY KEY (id);


--
-- Name: schema_migrations schema_migrations_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.schema_migrations
    ADD CONSTRAINT schema_migrations_pkey PRIMARY KEY (version);


--
-- Name: scripts scripts_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.scripts
    ADD CONSTRAINT scripts_pkey PRIMARY KEY (scope, sha);


--
-- Name: search_catalog search_catalog_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_catalog
    ADD CONSTRAINT search_catalog_pkey PRIMARY KEY (container_id);


--
-- Name: search_changes search_changes_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_changes
    ADD CONSTRAINT search_changes_pkey PRIMARY KEY (container_id, object_key);


--
-- Name: search_dictionaries search_dictionaries_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_dictionaries
    ADD CONSTRAINT search_dictionaries_pkey PRIMARY KEY (container_id, dictionary, term);


--
-- Name: search_documents search_documents_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_documents
    ADD CONSTRAINT search_documents_pkey PRIMARY KEY (index_id, extent_id);


--
-- Name: search_indexes search_indexes_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_indexes
    ADD CONSTRAINT search_indexes_pkey PRIMARY KEY (id);


--
-- Name: search_synonyms search_synonyms_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_synonyms
    ADD CONSTRAINT search_synonyms_pkey PRIMARY KEY (index_id, group_id, term);


--
-- Name: search_tags search_tags_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_tags
    ADD CONSTRAINT search_tags_pkey PRIMARY KEY (index_id, field, tag, extent_id);


--
-- Name: search_terms search_terms_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_terms
    ADD CONSTRAINT search_terms_pkey PRIMARY KEY (index_id, field, term, extent_id);


--
-- Name: search_vectors search_vectors_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_vectors
    ADD CONSTRAINT search_vectors_pkey PRIMARY KEY (index_id, field, extent_id);


--
-- Name: set_members set_members_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.set_members
    ADD CONSTRAINT set_members_pkey PRIMARY KEY (extent_id, member);


--
-- Name: sketch_meta sketch_meta_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.sketch_meta
    ADD CONSTRAINT sketch_meta_pkey PRIMARY KEY (extent_id);


--
-- Name: sketch_pages sketch_pages_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.sketch_pages
    ADD CONSTRAINT sketch_pages_pkey PRIMARY KEY (extent_id, page_number);


--
-- Name: snapshot_entries snapshot_entries_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.snapshot_entries
    ADD CONSTRAINT snapshot_entries_pkey PRIMARY KEY (snapshot_id, object_key, version_seq);


--
-- Name: snapshot_schedules snapshot_schedules_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.snapshot_schedules
    ADD CONSTRAINT snapshot_schedules_pkey PRIMARY KEY (id);


--
-- Name: snapshots snapshots_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.snapshots
    ADD CONSTRAINT snapshots_pkey PRIMARY KEY (id);


--
-- Name: storage_jobs storage_jobs_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.storage_jobs
    ADD CONSTRAINT storage_jobs_pkey PRIMARY KEY (id);


--
-- Name: storage_node_observations storage_node_observations_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.storage_node_observations
    ADD CONSTRAINT storage_node_observations_pkey PRIMARY KEY (storage_node_id, controller_id);


--
-- Name: storage_nodes storage_nodes_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.storage_nodes
    ADD CONSTRAINT storage_nodes_pkey PRIMARY KEY (id);


--
-- Name: storage_volumes storage_volumes_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.storage_volumes
    ADD CONSTRAINT storage_volumes_pkey PRIMARY KEY (id);


--
-- Name: stream_consumers stream_consumers_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.stream_consumers
    ADD CONSTRAINT stream_consumers_pkey PRIMARY KEY (extent_id, group_name, name);


--
-- Name: stream_entries stream_entries_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.stream_entries
    ADD CONSTRAINT stream_entries_pkey PRIMARY KEY (extent_id, id_ms, id_seq);


--
-- Name: stream_groups stream_groups_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.stream_groups
    ADD CONSTRAINT stream_groups_pkey PRIMARY KEY (extent_id, name);


--
-- Name: stream_meta stream_meta_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.stream_meta
    ADD CONSTRAINT stream_meta_pkey PRIMARY KEY (extent_id);


--
-- Name: stream_pending stream_pending_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.stream_pending
    ADD CONSTRAINT stream_pending_pkey PRIMARY KEY (extent_id, group_name, id_ms, id_seq);


--
-- Name: system_extents system_extents_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.system_extents
    ADD CONSTRAINT system_extents_pkey PRIMARY KEY (id);


--
-- Name: ts_labels ts_labels_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.ts_labels
    ADD CONSTRAINT ts_labels_pkey PRIMARY KEY (extent_id, name);


--
-- Name: ts_meta ts_meta_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.ts_meta
    ADD CONSTRAINT ts_meta_pkey PRIMARY KEY (extent_id);


--
-- Name: ts_rules ts_rules_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.ts_rules
    ADD CONSTRAINT ts_rules_pkey PRIMARY KEY (source_extent_id, destination_key);


--
-- Name: ts_samples ts_samples_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.ts_samples
    ADD CONSTRAINT ts_samples_pkey PRIMARY KEY (extent_id, ts);


--
-- Name: vset_elements vset_elements_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.vset_elements
    ADD CONSTRAINT vset_elements_pkey PRIMARY KEY (extent_id, element);


--
-- Name: vset_meta vset_meta_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.vset_meta
    ADD CONSTRAINT vset_meta_pkey PRIMARY KEY (extent_id);


--
-- Name: zset_members zset_members_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.zset_members
    ADD CONSTRAINT zset_members_pkey PRIMARY KEY (extent_id, member);


--
-- Name: ix_analytics_slow_created; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_analytics_slow_created ON public.analytics_slow_requests USING btree (created_utc DESC);


--
-- Name: ix_backup_extents_extent; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_backup_extents_extent ON public.backup_extents USING btree (extent_id);


--
-- Name: ix_backups_created; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_backups_created ON public.backups USING btree (created_utc DESC, id DESC);


--
-- Name: ix_backups_expires; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_backups_expires ON public.backups USING btree (expires_utc) WHERE (expires_utc IS NOT NULL);


--
-- Name: ix_clones_copying; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_clones_copying ON public.clones USING btree (last_update_utc) WHERE ((state)::text = 'Copying'::text);


--
-- Name: ix_clones_source; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_clones_source ON public.clones USING btree (source_container_id, created_utc DESC);


--
-- Name: ix_extent_labels_extent; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extent_labels_extent ON public.extent_labels USING btree (extent_id);


--
-- Name: ix_extent_labels_lookup; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extent_labels_lookup ON public.extent_labels USING btree (container_id, label, extent_id);


--
-- Name: ix_extent_labels_lower; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extent_labels_lower ON public.extent_labels USING btree (container_id, lower((label)::text), extent_id);


--
-- Name: ix_extent_shards_node; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extent_shards_node ON public.extent_shards USING btree (storage_node_id, extent_id varchar_pattern_ops, shard_index, generation);


--
-- Name: ix_extent_shards_unsettled; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extent_shards_unsettled ON public.extent_shards USING btree (state, next_attempt_utc, last_update_utc) WHERE ((state)::text <> 'Durable'::text);


--
-- Name: ix_extent_tags_extent; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extent_tags_extent ON public.extent_tags USING btree (extent_id);


--
-- Name: ix_extent_tags_lookup; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extent_tags_lookup ON public.extent_tags USING btree (container_id, tag_key, tag_value, extent_id);


--
-- Name: ix_extent_tags_lower; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extent_tags_lower ON public.extent_tags USING btree (container_id, lower((tag_key)::text), lower(tag_value), extent_id);


--
-- Name: ix_extent_user_metadata_extent; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extent_user_metadata_extent ON public.extent_user_metadata USING btree (extent_id);


--
-- Name: ix_extents_active_expiry; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extents_active_expiry ON public.extents USING btree (expires_utc) WHERE (((state)::text = 'Active'::text) AND (expires_utc IS NOT NULL));


--
-- Name: ix_extents_container_state_created; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extents_container_state_created ON public.extents USING btree (container_id, state, created_utc DESC);


--
-- Name: ix_extents_container_state_key; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extents_container_state_key ON public.extents USING btree (container_id, state, object_key);


--
-- Name: ix_extents_file_extent; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extents_file_extent ON public.extents USING btree (file_extent_id) WHERE (file_extent_id IS NOT NULL);


--
-- Name: ix_extents_pending; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extents_pending ON public.extents USING btree (last_update_utc) WHERE ((state)::text = 'Pending'::text);


--
-- Name: ix_extents_retained; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extents_retained ON public.extents USING btree (id) WHERE ((state)::text = 'Retained'::text);


--
-- Name: ix_extents_scan; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extents_scan ON public.extents USING btree (container_id, (((hashtext(encode(object_key, 'hex'::text)))::bigint & '4294967295'::bigint)), object_key) WHERE ((state)::text = 'Active'::text);


--
-- Name: ix_extents_snapshot_stale; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extents_snapshot_stale ON public.extents USING btree (last_update_utc) WHERE (((state)::text = 'Active'::text) AND (value_type <> 0) AND ((snapshot_utc IS NULL) OR (snapshot_utc < last_update_utc)));


--
-- Name: ix_extents_source; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extents_source ON public.extents USING btree (source_extent_id) WHERE (source_extent_id IS NOT NULL);


--
-- Name: ix_extents_state; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extents_state ON public.extents USING btree (state);


--
-- Name: ix_extents_versions; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extents_versions ON public.extents USING btree (container_id, object_key, version_seq DESC);


--
-- Name: ix_hash_fields_expiry; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_hash_fields_expiry ON public.hash_fields USING btree (expires_utc) WHERE (expires_utc IS NOT NULL);


--
-- Name: ix_leases_extent_expires; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_leases_extent_expires ON public.extent_read_leases USING btree (extent_id, expires_utc);


--
-- Name: ix_leases_node; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_leases_node ON public.extent_read_leases USING btree (node_id);


--
-- Name: ix_mpu_container_key; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_mpu_container_key ON public.multipart_uploads USING btree (container_id, object_key);


--
-- Name: ix_mpu_expires; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_mpu_expires ON public.multipart_uploads USING btree (expires_utc);


--
-- Name: ix_multipart_upload_user_metadata_upload; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_multipart_upload_user_metadata_upload ON public.multipart_upload_user_metadata USING btree (upload_id);


--
-- Name: ix_nodes_heartbeat; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_nodes_heartbeat ON public.nodes USING btree (last_heartbeat_utc);


--
-- Name: ix_rebalance_moves_plan; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_rebalance_moves_plan ON public.rebalance_moves USING btree (plan_id, state, id);


--
-- Name: ix_reqhist_created; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_reqhist_created ON public.request_history USING btree (created_utc DESC);


--
-- Name: ix_reqhist_method; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_reqhist_method ON public.request_history USING btree (method);


--
-- Name: ix_reqhist_status; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_reqhist_status ON public.request_history USING btree (status_code);


--
-- Name: ix_scripts_last_used; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_scripts_last_used ON public.scripts USING btree (scope, last_used_utc) WHERE (NOT loaded);


--
-- Name: ix_search_changes_age; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_search_changes_age ON public.search_changes USING btree (changed_utc);


--
-- Name: ix_search_changes_xid; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_search_changes_xid ON public.search_changes USING btree (container_id, xid);


--
-- Name: ix_search_documents_extent; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_search_documents_extent ON public.search_documents USING btree (extent_id);


--
-- Name: ix_search_geo_extent; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_search_geo_extent ON public.search_geo USING btree (extent_id);


--
-- Name: ix_search_geo_hash; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_search_geo_hash ON public.search_geo USING btree (index_id, field, geohash);


--
-- Name: ix_search_numeric_extent; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_search_numeric_extent ON public.search_numeric USING btree (extent_id);


--
-- Name: ix_search_numeric_value; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_search_numeric_value ON public.search_numeric USING btree (index_id, field, value);


--
-- Name: ix_search_tags_extent; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_search_tags_extent ON public.search_tags USING btree (extent_id);


--
-- Name: ix_search_terms_extent; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_search_terms_extent ON public.search_terms USING btree (extent_id);


--
-- Name: ix_search_vectors_extent; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_search_vectors_extent ON public.search_vectors USING btree (extent_id);


--
-- Name: ix_set_members_expiring; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_set_members_expiring ON public.set_members USING btree (extent_id) WHERE (expires_utc IS NOT NULL);


--
-- Name: ix_set_members_expiry; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_set_members_expiry ON public.set_members USING btree (expires_utc) WHERE (expires_utc IS NOT NULL);


--
-- Name: ix_snapshot_entries_current; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_snapshot_entries_current ON public.snapshot_entries USING btree (snapshot_id, object_key) WHERE ((state)::text = 'Active'::text);


--
-- Name: ix_snapshot_entries_extent; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_snapshot_entries_extent ON public.snapshot_entries USING btree (extent_id) WHERE (extent_id IS NOT NULL);


--
-- Name: ix_snapshot_schedules_due; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_snapshot_schedules_due ON public.snapshot_schedules USING btree (next_run_utc) WHERE enabled;


--
-- Name: ix_snapshots_capturing; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_snapshots_capturing ON public.snapshots USING btree (container_id) WHERE ((state)::text = 'Capturing'::text);


--
-- Name: ix_snapshots_container; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_snapshots_container ON public.snapshots USING btree (container_id, id DESC);


--
-- Name: ix_snapshots_expires; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_snapshots_expires ON public.snapshots USING btree (expires_utc) WHERE (expires_utc IS NOT NULL);


--
-- Name: ix_storage_jobs_created; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_storage_jobs_created ON public.storage_jobs USING btree (created_utc DESC, id DESC) WHERE (parent_job_id IS NULL);


--
-- Name: ix_storage_jobs_parent; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_storage_jobs_parent ON public.storage_jobs USING btree (parent_job_id, state);


--
-- Name: ix_storage_jobs_work; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_storage_jobs_work ON public.storage_jobs USING btree (priority, created_utc) WHERE ((extent_id IS NOT NULL) AND ((state)::text = ANY ((ARRAY['Queued'::character varying, 'Running'::character varying])::text[])));


--
-- Name: ix_storage_volumes_node; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_storage_volumes_node ON public.storage_volumes USING btree (storage_node_id);


--
-- Name: ix_stream_pending_consumer; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_stream_pending_consumer ON public.stream_pending USING btree (extent_id, group_name, consumer, id_ms, id_seq);


--
-- Name: ix_system_extents_name; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_system_extents_name ON public.system_extents USING btree (kind, scope, name, version DESC);


--
-- Name: ix_system_extents_pending; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_system_extents_pending ON public.system_extents USING btree (last_update_utc) WHERE ((state)::text = 'Pending'::text);


--
-- Name: ix_ts_labels_lookup; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_ts_labels_lookup ON public.ts_labels USING btree (container_id, name, value, extent_id);


--
-- Name: ix_ts_rules_destination; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_ts_rules_destination ON public.ts_rules USING btree (destination_key);


--
-- Name: ix_zset_order; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_zset_order ON public.zset_members USING btree (extent_id, score, member);


--
-- Name: ux_containers_resp_db_index; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_containers_resp_db_index ON public.containers USING btree (resp_database_index) WHERE (resp_database_index IS NOT NULL);


--
-- Name: ux_extents_active_key; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_extents_active_key ON public.extents USING btree (container_id, object_key) WHERE ((state)::text = 'Active'::text);


--
-- Name: ux_mpp_upload_part; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_mpp_upload_part ON public.multipart_parts USING btree (upload_id, part_number);


--
-- Name: ux_protection_policies_default; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_protection_policies_default ON public.protection_policies USING btree (is_default) WHERE is_default;


--
-- Name: ux_rebalance_plans_active; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_rebalance_plans_active ON public.rebalance_plans USING btree ((true)) WHERE ((state)::text = ANY ((ARRAY['Running'::character varying, 'Paused'::character varying])::text[]));


--
-- Name: ux_search_indexes_name; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_search_indexes_name ON public.search_indexes USING btree (container_id, name);


--
-- Name: ux_snapshot_schedules_container_name; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_snapshot_schedules_container_name ON public.snapshot_schedules USING btree (container_id, name);


--
-- Name: ux_snapshots_container_name; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_snapshots_container_name ON public.snapshots USING btree (container_id, name);


--
-- Name: ux_storage_jobs_extent; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_storage_jobs_extent ON public.storage_jobs USING btree (extent_id) WHERE ((extent_id IS NOT NULL) AND ((state)::text = ANY ((ARRAY['Queued'::character varying, 'Running'::character varying])::text[])));


--
-- Name: ux_storage_jobs_purpose; Type: INDEX; Schema: public; Owner: -
--

CREATE UNIQUE INDEX ux_storage_jobs_purpose ON public.storage_jobs USING btree (kind, reason, COALESCE(storage_node_id, ''::character varying), COALESCE(volume_id, ''::character varying), COALESCE(container_id, ''::character varying), COALESCE(policy_id, ''::character varying), COALESCE(rebalance_plan_id, ''::character varying)) WHERE ((parent_job_id IS NULL) AND ((state)::text = ANY ((ARRAY['Queued'::character varying, 'Running'::character varying])::text[])));


--
-- Name: extents trg_extents_gone; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER trg_extents_gone AFTER DELETE ON public.extents REFERENCING OLD TABLE AS gone FOR EACH STATEMENT EXECUTE FUNCTION public.pepperx_extents_gone();


--
-- Name: extents trg_extents_search_commit_delete; Type: TRIGGER; Schema: public; Owner: -
--

CREATE CONSTRAINT TRIGGER trg_extents_search_commit_delete AFTER DELETE ON public.extents DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (((old.value_type = ANY (ARRAY[1, 6])) AND (strpos(COALESCE(current_setting('pepperx.search_none'::text, true), ''::text), ((' '::text || (old.container_id)::text) || ' '::text)) = 0))) EXECUTE FUNCTION public.pepperx_search_log();


--
-- Name: extents trg_extents_search_commit_insert; Type: TRIGGER; Schema: public; Owner: -
--

CREATE CONSTRAINT TRIGGER trg_extents_search_commit_insert AFTER INSERT ON public.extents DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (((new.value_type = ANY (ARRAY[1, 6])) AND (strpos(COALESCE(current_setting('pepperx.search_none'::text, true), ''::text), ((' '::text || (new.container_id)::text) || ' '::text)) = 0))) EXECUTE FUNCTION public.pepperx_search_log();


--
-- Name: extents trg_extents_search_commit_update; Type: TRIGGER; Schema: public; Owner: -
--

CREATE CONSTRAINT TRIGGER trg_extents_search_commit_update AFTER UPDATE OF state, version, object_key, container_id, expires_utc, value_type ON public.extents DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN ((((old.value_type = ANY (ARRAY[1, 6])) OR (new.value_type = ANY (ARRAY[1, 6]))) AND ((strpos(COALESCE(current_setting('pepperx.search_none'::text, true), ''::text), ((' '::text || (new.container_id)::text) || ' '::text)) = 0) OR (strpos(COALESCE(current_setting('pepperx.search_none'::text, true), ''::text), ((' '::text || (old.container_id)::text) || ' '::text)) = 0)))) EXECUTE FUNCTION public.pepperx_search_log();


--
-- Name: system_extents trg_system_extents_gone; Type: TRIGGER; Schema: public; Owner: -
--

CREATE TRIGGER trg_system_extents_gone AFTER DELETE ON public.system_extents REFERENCING OLD TABLE AS gone FOR EACH STATEMENT EXECUTE FUNCTION public.pepperx_system_extents_gone();


--
-- Name: backup_extents backup_extents_backup_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.backup_extents
    ADD CONSTRAINT backup_extents_backup_id_fkey FOREIGN KEY (backup_id) REFERENCES public.backups(id) ON DELETE CASCADE;


--
-- Name: backup_extents backup_extents_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.backup_extents
    ADD CONSTRAINT backup_extents_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE RESTRICT;


--
-- Name: container_counters container_counters_container_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.container_counters
    ADD CONSTRAINT container_counters_container_id_fkey FOREIGN KEY (container_id) REFERENCES public.containers(id) ON DELETE CASCADE;


--
-- Name: containers containers_policy_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.containers
    ADD CONSTRAINT containers_policy_id_fkey FOREIGN KEY (policy_id) REFERENCES public.protection_policies(id);


--
-- Name: extent_labels extent_labels_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_labels
    ADD CONSTRAINT extent_labels_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: extent_parts extent_parts_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_parts
    ADD CONSTRAINT extent_parts_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: extent_tags extent_tags_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_tags
    ADD CONSTRAINT extent_tags_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: extent_user_metadata extent_user_metadata_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_user_metadata
    ADD CONSTRAINT extent_user_metadata_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: extents extents_file_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extents
    ADD CONSTRAINT extents_file_extent_id_fkey FOREIGN KEY (file_extent_id) REFERENCES public.extents(id) ON DELETE RESTRICT;


--
-- Name: hash_fields hash_fields_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.hash_fields
    ADD CONSTRAINT hash_fields_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: json_documents json_documents_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.json_documents
    ADD CONSTRAINT json_documents_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: list_items list_items_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.list_items
    ADD CONSTRAINT list_items_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: multipart_parts multipart_parts_upload_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.multipart_parts
    ADD CONSTRAINT multipart_parts_upload_id_fkey FOREIGN KEY (upload_id) REFERENCES public.multipart_uploads(id) ON DELETE CASCADE;


--
-- Name: multipart_upload_user_metadata multipart_upload_user_metadata_upload_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.multipart_upload_user_metadata
    ADD CONSTRAINT multipart_upload_user_metadata_upload_id_fkey FOREIGN KEY (upload_id) REFERENCES public.multipart_uploads(id) ON DELETE CASCADE;


--
-- Name: multipart_uploads multipart_uploads_container_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.multipart_uploads
    ADD CONSTRAINT multipart_uploads_container_id_fkey FOREIGN KEY (container_id) REFERENCES public.containers(id);


--
-- Name: orphan_shards orphan_shards_storage_node_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.orphan_shards
    ADD CONSTRAINT orphan_shards_storage_node_id_fkey FOREIGN KEY (storage_node_id) REFERENCES public.storage_nodes(id) ON DELETE CASCADE;


--
-- Name: rebalance_moves rebalance_moves_plan_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.rebalance_moves
    ADD CONSTRAINT rebalance_moves_plan_id_fkey FOREIGN KEY (plan_id) REFERENCES public.rebalance_plans(id) ON DELETE CASCADE;


--
-- Name: search_dictionaries search_dictionaries_container_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_dictionaries
    ADD CONSTRAINT search_dictionaries_container_id_fkey FOREIGN KEY (container_id) REFERENCES public.containers(id) ON DELETE CASCADE;


--
-- Name: search_documents search_documents_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_documents
    ADD CONSTRAINT search_documents_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: search_documents search_documents_index_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_documents
    ADD CONSTRAINT search_documents_index_id_fkey FOREIGN KEY (index_id) REFERENCES public.search_indexes(id) ON DELETE CASCADE;


--
-- Name: search_geo search_geo_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_geo
    ADD CONSTRAINT search_geo_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: search_geo search_geo_index_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_geo
    ADD CONSTRAINT search_geo_index_id_fkey FOREIGN KEY (index_id) REFERENCES public.search_indexes(id) ON DELETE CASCADE;


--
-- Name: search_indexes search_indexes_container_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_indexes
    ADD CONSTRAINT search_indexes_container_id_fkey FOREIGN KEY (container_id) REFERENCES public.containers(id) ON DELETE CASCADE;


--
-- Name: search_numeric search_numeric_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_numeric
    ADD CONSTRAINT search_numeric_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: search_numeric search_numeric_index_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_numeric
    ADD CONSTRAINT search_numeric_index_id_fkey FOREIGN KEY (index_id) REFERENCES public.search_indexes(id) ON DELETE CASCADE;


--
-- Name: search_synonyms search_synonyms_index_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_synonyms
    ADD CONSTRAINT search_synonyms_index_id_fkey FOREIGN KEY (index_id) REFERENCES public.search_indexes(id) ON DELETE CASCADE;


--
-- Name: search_tags search_tags_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_tags
    ADD CONSTRAINT search_tags_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: search_tags search_tags_index_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_tags
    ADD CONSTRAINT search_tags_index_id_fkey FOREIGN KEY (index_id) REFERENCES public.search_indexes(id) ON DELETE CASCADE;


--
-- Name: search_terms search_terms_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_terms
    ADD CONSTRAINT search_terms_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: search_terms search_terms_index_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_terms
    ADD CONSTRAINT search_terms_index_id_fkey FOREIGN KEY (index_id) REFERENCES public.search_indexes(id) ON DELETE CASCADE;


--
-- Name: search_vectors search_vectors_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_vectors
    ADD CONSTRAINT search_vectors_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: search_vectors search_vectors_index_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.search_vectors
    ADD CONSTRAINT search_vectors_index_id_fkey FOREIGN KEY (index_id) REFERENCES public.search_indexes(id) ON DELETE CASCADE;


--
-- Name: set_members set_members_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.set_members
    ADD CONSTRAINT set_members_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: sketch_meta sketch_meta_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.sketch_meta
    ADD CONSTRAINT sketch_meta_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: sketch_pages sketch_pages_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.sketch_pages
    ADD CONSTRAINT sketch_pages_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: snapshot_entries snapshot_entries_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.snapshot_entries
    ADD CONSTRAINT snapshot_entries_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE RESTRICT;


--
-- Name: snapshot_entries snapshot_entries_snapshot_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.snapshot_entries
    ADD CONSTRAINT snapshot_entries_snapshot_id_fkey FOREIGN KEY (snapshot_id) REFERENCES public.snapshots(id) ON DELETE CASCADE;


--
-- Name: storage_jobs storage_jobs_parent_job_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.storage_jobs
    ADD CONSTRAINT storage_jobs_parent_job_id_fkey FOREIGN KEY (parent_job_id) REFERENCES public.storage_jobs(id) ON DELETE CASCADE;


--
-- Name: storage_node_observations storage_node_observations_storage_node_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.storage_node_observations
    ADD CONSTRAINT storage_node_observations_storage_node_id_fkey FOREIGN KEY (storage_node_id) REFERENCES public.storage_nodes(id) ON DELETE CASCADE;


--
-- Name: storage_volumes storage_volumes_storage_node_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.storage_volumes
    ADD CONSTRAINT storage_volumes_storage_node_id_fkey FOREIGN KEY (storage_node_id) REFERENCES public.storage_nodes(id);


--
-- Name: stream_consumers stream_consumers_extent_id_group_name_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.stream_consumers
    ADD CONSTRAINT stream_consumers_extent_id_group_name_fkey FOREIGN KEY (extent_id, group_name) REFERENCES public.stream_groups(extent_id, name) ON DELETE CASCADE;


--
-- Name: stream_entries stream_entries_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.stream_entries
    ADD CONSTRAINT stream_entries_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: stream_groups stream_groups_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.stream_groups
    ADD CONSTRAINT stream_groups_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: stream_meta stream_meta_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.stream_meta
    ADD CONSTRAINT stream_meta_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: stream_pending stream_pending_extent_id_group_name_consumer_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.stream_pending
    ADD CONSTRAINT stream_pending_extent_id_group_name_consumer_fkey FOREIGN KEY (extent_id, group_name, consumer) REFERENCES public.stream_consumers(extent_id, group_name, name) ON DELETE CASCADE;


--
-- Name: ts_labels ts_labels_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.ts_labels
    ADD CONSTRAINT ts_labels_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: ts_meta ts_meta_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.ts_meta
    ADD CONSTRAINT ts_meta_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: ts_rules ts_rules_source_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.ts_rules
    ADD CONSTRAINT ts_rules_source_extent_id_fkey FOREIGN KEY (source_extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: ts_samples ts_samples_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.ts_samples
    ADD CONSTRAINT ts_samples_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: vset_elements vset_elements_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.vset_elements
    ADD CONSTRAINT vset_elements_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: vset_meta vset_meta_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.vset_meta
    ADD CONSTRAINT vset_meta_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: zset_members zset_members_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.zset_members
    ADD CONSTRAINT zset_members_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- PostgreSQL database dump complete
--



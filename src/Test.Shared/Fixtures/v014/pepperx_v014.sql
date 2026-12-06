--
-- PostgreSQL database dump
--


-- Dumped from database version 17.11 (Debian 17.11-1.pgdg13+2)
-- Dumped by pg_dump version 17.11 (Debian 17.11-1.pgdg13+2)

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

SET default_tablespace = '';

SET default_table_access_method = heap;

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
    default_ttl_seconds bigint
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
-- Name: extents; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.extents (
    id character varying(64) NOT NULL,
    container_id character varying(64) NOT NULL,
    object_key character varying(1024) NOT NULL,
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
    expires_utc timestamp with time zone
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
    created_utc timestamp with time zone DEFAULT now() NOT NULL
);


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
    object_no_expiry boolean DEFAULT false NOT NULL
);


--
-- Name: nodes; Type: TABLE; Schema: public; Owner: -
--

CREATE TABLE public.nodes (
    id character varying(64) NOT NULL,
    hostname text,
    started_utc timestamp with time zone DEFAULT now() NOT NULL,
    last_heartbeat_utc timestamp with time zone DEFAULT now() NOT NULL,
    created_utc timestamp with time zone DEFAULT now() NOT NULL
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
-- Name: extent_labels id; Type: DEFAULT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_labels ALTER COLUMN id SET DEFAULT nextval('public.extent_labels_id_seq'::regclass);


--
-- Name: extent_tags id; Type: DEFAULT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_tags ALTER COLUMN id SET DEFAULT nextval('public.extent_tags_id_seq'::regclass);


--
-- Data for Name: containers; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.containers VALUES ('ctr_mxbf8npg_630xflsgrT1', 'legacy-cache', '{}', 2, 7, '2026-12-06 05:49:13.348743+00', '2026-12-06 05:49:13.486597+00', true, 'LRU', 1000, 0, 10, 1048576, 3, NULL, NULL);
INSERT INTO public.containers VALUES ('ctr_mxbf8noz_8ugQMpbo01q', 'legacy-docs', '{"env": "prod", "team": "platform"}', 4, 2136, '2026-12-06 05:49:13.331247+00', '2026-12-06 05:49:20.370896+00', true, 'LRU', 1000, 268435456, 10, 1048576, NULL, NULL, NULL);


--
-- Data for Name: extent_labels; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.extent_labels VALUES (3, 'ext_mxbf8nqv_2p2I4OlqkKQ', 'ctr_mxbf8noz_8ugQMpbo01q', 'report');
INSERT INTO public.extent_labels VALUES (4, 'ext_mxbf8ns4_H56KCDIhIQQ', 'ctr_mxbf8noz_8ugQMpbo01q', 'report');
INSERT INTO public.extent_labels VALUES (5, 'ext_mxbf8ns4_H56KCDIhIQQ', 'ctr_mxbf8noz_8ugQMpbo01q', 'quarterly');
INSERT INTO public.extent_labels VALUES (6, 'ext_mxbf8ns4_H56KCDIhIQQ', 'ctr_mxbf8noz_8ugQMpbo01q', 'revised');


--
-- Data for Name: extent_read_leases; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: extent_tags; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.extent_tags VALUES (3, 'ext_mxbf8nqv_2p2I4OlqkKQ', 'ctr_mxbf8noz_8ugQMpbo01q', 'owner', 'bob');
INSERT INTO public.extent_tags VALUES (4, 'ext_mxbf8nqv_2p2I4OlqkKQ', 'ctr_mxbf8noz_8ugQMpbo01q', 'year', '2026');
INSERT INTO public.extent_tags VALUES (5, 'ext_mxbf8ns4_H56KCDIhIQQ', 'ctr_mxbf8noz_8ugQMpbo01q', 'owner', 'alice');
INSERT INTO public.extent_tags VALUES (6, 'ext_mxbf8ns4_H56KCDIhIQQ', 'ctr_mxbf8noz_8ugQMpbo01q', 'year', '2026');


--
-- Data for Name: extents; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.extents VALUES ('ext_mxbf8nqv_2p2I4OlqkKQ', 'ctr_mxbf8noz_8ugQMpbo01q', 'reports/2026/q2.txt', 'Active', 38, 'b8f7129866b1d3a8af1590e48ad5f02ec5b739b20da2eab36317be0acbf27271', 'text/plain', 'Disk', 'ctr_mxbf8noz_8ugQMpbo01q/mx/ext_mxbf8nqv_2p2I4OlqkKQ.pxe', false, '2026-12-06 05:49:13.399234+00', '2026-12-06 05:49:13.403476+00', '45544c02d23a787b690b028bb2d094fe', NULL, NULL);
INSERT INTO public.extents VALUES ('ext_mxbf8nrq_HNhhJnimfRG', 'ctr_mxbf8noz_8ugQMpbo01q', 'temp/session-1', 'Active', 20, 'acf0fdf1512e29ae388bd50eb67d0589dc81285b2ec457d25cf3d26a835350d1', 'text/plain', 'Disk', 'ctr_mxbf8noz_8ugQMpbo01q/mx/ext_mxbf8nrq_HNhhJnimfRG.pxe', false, '2026-12-06 05:49:13.430441+00', '2026-12-06 05:49:13.435473+00', '11c849f43e392f68f4cd2a2be4460bc8', NULL, '2036-12-03 05:49:13.42968+00');
INSERT INTO public.extents VALUES ('ext_mxbf8ns4_H56KCDIhIQQ', 'ctr_mxbf8noz_8ugQMpbo01q', 'reports/2026/q1.txt', 'Active', 30, '09379abd4160ae842cf75d64e4dba1ea2dc1447b8201c371b9b21e745d5309d9', 'text/plain', 'Disk', 'ctr_mxbf8noz_8ugQMpbo01q/mx/ext_mxbf8ns4_H56KCDIhIQQ.pxe', false, '2026-12-06 05:49:13.444868+00', '2026-12-06 05:49:13.449471+00', '7b671a3a637dcf2790ff473c957452df', NULL, NULL);
INSERT INTO public.extents VALUES ('ext_mxbf8nt0_rCSBtdLpSIp', 'ctr_mxbf8npg_630xflsgrT1', 'counter', 'Active', 2, '73475cb40a568e8da8a045ced110137e159f890ac4da883b6b17dc651b3a8049', 'application/octet-stream', 'Disk', 'ctr_mxbf8npg_630xflsgrT1/mx/ext_mxbf8nt0_rCSBtdLpSIp.pxe', false, '2026-12-06 05:49:13.47624+00', '2026-12-06 05:49:13.480582+00', 'a1d0c6e83f027327d8461063f4ac58a6', NULL, NULL);
INSERT INTO public.extents VALUES ('ext_mxbf8nt7_XnKP2KxeEKH', 'ctr_mxbf8npg_630xflsgrT1', 'resp:key', 'Active', 5, '2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824', 'application/octet-stream', 'Disk', 'ctr_mxbf8npg_630xflsgrT1/mx/ext_mxbf8nt7_XnKP2KxeEKH.pxe', false, '2026-12-06 05:49:13.483278+00', '2026-12-06 05:49:13.487302+00', '5d41402abc4b2a76b9719d911017c592', NULL, NULL);
INSERT INTO public.extents VALUES ('ext_mxbf8t3i_5GyQmybl2lL', 'ctr_mxbf8noz_8ugQMpbo01q', 'images/logo.bin', 'Active', 2048, 'f84f968cac825a5fb188ce8ca7af6d8449fec188fdb36ba2a34c2658403373d7', 'application/octet-stream', 'Disk', 'ctr_mxbf8noz_8ugQMpbo01q/mx/ext_mxbf8t3i_5GyQmybl2lL.pxe', false, '2026-12-06 05:49:20.334451+00', '2026-12-06 05:49:20.34159+00', 'ba7e1f61fb4c099e24ea59e53fab2293', NULL, NULL);


--
-- Data for Name: multipart_parts; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: multipart_uploads; Type: TABLE DATA; Schema: public; Owner: -
--



--
-- Data for Name: nodes; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.nodes VALUES ('node_fixture', 'Joels-MacBook-Pro', '2026-12-06 05:48:58.197027+00', '2026-12-06 05:49:28.204765+00', '2026-12-06 05:48:58.196049+00');


--
-- Data for Name: request_history; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.request_history VALUES ('req_mxbf8dj3_SPgsZXCdLuG', 'GET', '/', '/', 200, 8.38, '127.0.0.1', '{"Host": "localhost:18600", "Accept": "*/*", "User-Agent": "curl/8.7.1"}', NULL, 0, false, '{}', '{"Name":"PepperX","Version":"0.1.4","StartTimeUtc":"2026-12-06T05:48:58.078578Z","UptimeMs":2075.226}', 101, false, '2026-12-06 05:49:00.150853+00', '2026-12-06 05:49:00.159238+00');
INSERT INTO public.request_history VALUES ('req_mxbf8np9_fV8kqb1feK6', 'PUT', '/v1.0/containers', '/v1.0/containers', 201, 15.81, '127.0.0.1', '{"Host": "localhost:18600", "Accept": "*/*", "User-Agent": "curl/8.7.1", "Content-Type": "application/json", "Content-Length": "87"}', '{"Name":"legacy-docs","Tags":{"team":"platform","env":"prod"},"DefaultTtlSeconds":null}', 87, false, '{}', '{"Id":"ctr_mxbf8noz_8ugQMpbo01q","Name":"legacy-docs","Tags":{"team":"platform","env":"prod"},"ObjectCount":0,"TotalBytes":0,"CreatedUtc":"2026-12-06T05:49:13.331247Z","LastUpdateUtc":"2026-12-06T05:49:13.331248Z","Cache":{"Enabled":true,"Policy":"LRU","MaxObjects":1000,"MaxMemoryBytes":268435456,"EvictCount":10,"MaxCacheableObjectBytes":1048576,"MaxObjectsCeiling":10000000}}', 378, false, '2026-12-06 05:49:13.325352+00', '2026-12-06 05:49:13.341161+00');
INSERT INTO public.request_history VALUES ('req_mxbf8npi_7wYwuhtet3N', 'PUT', '/v1.0/containers', '/v1.0/containers', 201, 2.25, '127.0.0.1', '{"Host": "localhost:18600", "Accept": "*/*", "User-Agent": "curl/8.7.1", "Content-Type": "application/json", "Content-Length": "70"}', '{"Name":"legacy-cache","Cache":{"Enabled":true},"RespDatabaseIndex":3}', 70, false, '{}', '{"Id":"ctr_mxbf8npg_630xflsgrT1","Name":"legacy-cache","Tags":{},"ObjectCount":0,"TotalBytes":0,"CreatedUtc":"2026-12-06T05:49:13.348743Z","LastUpdateUtc":"2026-12-06T05:49:13.348743Z","RespDatabaseIndex":3,"Cache":{"Enabled":true,"Policy":"LRU","MaxObjects":1000,"MaxMemoryBytes":0,"EvictCount":10,"MaxCacheableObjectBytes":1048576,"MaxObjectsCeiling":10000000}}', 363, false, '2026-12-06 05:49:13.348184+00', '2026-12-06 05:49:13.350436+00');
INSERT INTO public.request_history VALUES ('req_mxbf8nqo_smsLilVpdzK', 'PUT', '/v1.0/containers/legacy-docs/object', '/v1.0/containers/legacy-docs/object?key=reports/2026/q1.txt', 201, 32.7, '127.0.0.1', '{"Host": "localhost:18600", "Accept": "*/*", "User-Agent": "curl/8.7.1", "Content-Type": "text/plain", "Content-Length": "20", "x-pepperx-tags": "owner=alice&year=2026", "x-pepperx-labels": "report,quarterly", "x-pepperx-object": "eyJwaXBlbGluZSI6ImluZ2VzdCIsIm4iOjF9"}', NULL, 0, false, '{}', NULL, 0, false, '2026-12-06 05:49:13.359446+00', '2026-12-06 05:49:13.392151+00');
INSERT INTO public.request_history VALUES ('req_mxbf8nr2_jwFI4n4lx2P', 'PUT', '/v1.0/containers/legacy-docs/object', '/v1.0/containers/legacy-docs/object?key=reports/2026/q2.txt', 201, 7.62, '127.0.0.1', '{"Host": "localhost:18600", "Accept": "*/*", "User-Agent": "curl/8.7.1", "Content-Type": "text/plain", "Content-Length": "38", "x-pepperx-tags": "owner=bob&year=2026", "x-pepperx-labels": "report"}', NULL, 0, false, '{}', NULL, 0, false, '2026-12-06 05:49:13.398584+00', '2026-12-06 05:49:13.4062+00');
INSERT INTO public.request_history VALUES ('req_mxbf8nri_eoeFsrckaCV', 'PUT', '/v1.0/containers/legacy-docs/object', '/v1.0/containers/legacy-docs/object?key=images/logo.bin', 201, 8.85, '127.0.0.1', '{"Host": "localhost:18600", "Accept": "*/*", "User-Agent": "curl/8.7.1", "Content-Type": "application/octet-stream", "Content-Length": "100944"}', NULL, 0, false, '{}', NULL, 0, false, '2026-12-06 05:49:13.413605+00', '2026-12-06 05:49:13.422459+00');
INSERT INTO public.request_history VALUES ('req_mxbf8nrx_S78Ar2deOmm', 'PUT', '/v1.0/containers/legacy-docs/object', '/v1.0/containers/legacy-docs/object?key=temp/session-1', 201, 8.12, '127.0.0.1', '{"Host": "localhost:18600", "Accept": "*/*", "User-Agent": "curl/8.7.1", "Content-Type": "text/plain", "Content-Length": "20", "x-pepperx-ttl-seconds": "315360000"}', NULL, 0, false, '{}', NULL, 0, false, '2026-12-06 05:49:13.429523+00', '2026-12-06 05:49:13.437644+00');
INSERT INTO public.request_history VALUES ('req_mxbf8nse_1NmTXVectsB', 'PUT', '/v1.0/containers/legacy-docs/object', '/v1.0/containers/legacy-docs/object?key=reports/2026/q1.txt', 201, 10.21, '127.0.0.1', '{"Host": "localhost:18600", "Accept": "*/*", "User-Agent": "curl/8.7.1", "Content-Type": "text/plain", "Content-Length": "30", "x-pepperx-tags": "owner=alice&year=2026", "x-pepperx-labels": "report,quarterly,revised"}', NULL, 0, false, '{}', NULL, 0, false, '2026-12-06 05:49:13.444195+00', '2026-12-06 05:49:13.454403+00');
INSERT INTO public.request_history VALUES ('req_mxbf8t3u_APHci87kmy4', 'PUT', '/v1.0/containers/legacy-docs/object', '/v1.0/containers/legacy-docs/object?key=images/logo.bin', 201, 13.42, '127.0.0.1', '{"Host": "localhost:18600", "Accept": "*/*", "User-Agent": "curl/8.7.1", "Content-Type": "application/octet-stream", "Content-Length": "2048"}', NULL, 0, false, '{}', NULL, 0, false, '2026-12-06 05:49:20.332785+00', '2026-12-06 05:49:20.346207+00');
INSERT INTO public.request_history VALUES ('req_mxbf8t49_OsdB4fim3MM', 'PUT', '/v1.0/containers/legacy-docs/object', '/v1.0/containers/legacy-docs/object?key=to-delete', 201, 7.21, '127.0.0.1', '{"Host": "localhost:18600", "Accept": "*/*", "User-Agent": "curl/8.7.1", "Content-Type": "application/x-www-form-urlencoded", "Content-Length": "1"}', NULL, 0, false, '{}', NULL, 0, false, '2026-12-06 05:49:20.354199+00', '2026-12-06 05:49:20.361408+00');
INSERT INTO public.request_history VALUES ('req_mxbf8t4n_i49WhcdfGlY', 'DELETE', '/v1.0/containers/legacy-docs/object', '/v1.0/containers/legacy-docs/object?key=to-delete', 204, 7.16, '127.0.0.1', '{"Host": "localhost:18600", "Accept": "*/*", "User-Agent": "curl/8.7.1"}', NULL, 0, false, '{}', NULL, 0, false, '2026-12-06 05:49:20.367843+00', '2026-12-06 05:49:20.375003+00');


--
-- Data for Name: schema_migrations; Type: TABLE DATA; Schema: public; Owner: -
--

INSERT INTO public.schema_migrations VALUES (1, 'Initial schema', '2026-12-06 05:48:58.157534+00');
INSERT INTO public.schema_migrations VALUES (2, 'Per-container cache settings', '2026-12-06 05:48:58.183386+00');
INSERT INTO public.schema_migrations VALUES (3, 'Per-container RESP database index', '2026-12-06 05:48:58.185558+00');
INSERT INTO public.schema_migrations VALUES (4, 'S3 multipart uploads', '2026-12-06 05:48:58.186539+00');
INSERT INTO public.schema_migrations VALUES (5, 'Per-container multipart upload expiry', '2026-12-06 05:48:58.189097+00');
INSERT INTO public.schema_migrations VALUES (6, 'Object expiry and per-container default TTL', '2026-12-06 05:48:58.189751+00');


--
-- Name: extent_labels_id_seq; Type: SEQUENCE SET; Schema: public; Owner: -
--

SELECT pg_catalog.setval('public.extent_labels_id_seq', 6, true);


--
-- Name: extent_tags_id_seq; Type: SEQUENCE SET; Schema: public; Owner: -
--

SELECT pg_catalog.setval('public.extent_tags_id_seq', 6, true);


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
-- Name: extent_read_leases extent_read_leases_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_read_leases
    ADD CONSTRAINT extent_read_leases_pkey PRIMARY KEY (id);


--
-- Name: extent_tags extent_tags_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_tags
    ADD CONSTRAINT extent_tags_pkey PRIMARY KEY (id);


--
-- Name: extents extents_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extents
    ADD CONSTRAINT extents_pkey PRIMARY KEY (id);


--
-- Name: multipart_parts multipart_parts_pkey; Type: CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.multipart_parts
    ADD CONSTRAINT multipart_parts_pkey PRIMARY KEY (id);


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

CREATE INDEX ix_extents_container_state_key ON public.extents USING btree (container_id, state, object_key text_pattern_ops);


--
-- Name: ix_extents_state; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_extents_state ON public.extents USING btree (state);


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
-- Name: ix_nodes_heartbeat; Type: INDEX; Schema: public; Owner: -
--

CREATE INDEX ix_nodes_heartbeat ON public.nodes USING btree (last_heartbeat_utc);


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
-- Name: extent_labels extent_labels_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_labels
    ADD CONSTRAINT extent_labels_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: extent_tags extent_tags_extent_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extent_tags
    ADD CONSTRAINT extent_tags_extent_id_fkey FOREIGN KEY (extent_id) REFERENCES public.extents(id) ON DELETE CASCADE;


--
-- Name: extents extents_container_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.extents
    ADD CONSTRAINT extents_container_id_fkey FOREIGN KEY (container_id) REFERENCES public.containers(id);


--
-- Name: multipart_parts multipart_parts_upload_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.multipart_parts
    ADD CONSTRAINT multipart_parts_upload_id_fkey FOREIGN KEY (upload_id) REFERENCES public.multipart_uploads(id) ON DELETE CASCADE;


--
-- Name: multipart_uploads multipart_uploads_container_id_fkey; Type: FK CONSTRAINT; Schema: public; Owner: -
--

ALTER TABLE ONLY public.multipart_uploads
    ADD CONSTRAINT multipart_uploads_container_id_fkey FOREIGN KEY (container_id) REFERENCES public.containers(id);


--
-- PostgreSQL database dump complete
--



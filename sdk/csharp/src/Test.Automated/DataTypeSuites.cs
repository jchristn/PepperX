namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using Touchstone.Core;

    /// <summary>
    /// Test suites for the v0.2.0 data-type surface: unit tests over recorded wire fixtures (no node needed), and
    /// live tests of typed values, the command interface, transactions, backups, and server mode over REST and
    /// WebSockets. Live suites run against whichever mode the node at <c>PEPPERX_URL</c> is in; run them once
    /// against a Durable node and once against a Memory node.
    /// </summary>
    public static class DataTypeSuites
    {
        #region Private-Members

        private static ServerModeEnum? _Mode;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Unit tests that need no node: model parsing from recorded JSON, reply helpers, and error mapping.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor("SdkUnit", "SDK: models and helpers (no node)", new List<TestCaseDescriptor>
            {
                Unit("CoreEnvelopes", "Hash, list, set, sorted set, stream, and JSON envelopes parse from recorded JSON", () =>
                {
                    HashValue hash = (HashValue)ValueEnvelope.Parse("{\"Type\":\"Hash\",\"Encoding\":\"Utf8\",\"Count\":2,\"Value\":{\"name\":\"Ada\",\"visits\":\"42\"},\"FieldExpiresUtc\":{\"visits\":\"2026-12-06T00:00:00.000Z\"}}");
                    SdkSuites.AssertEqual(2L, hash.Count, "hash count");
                    SdkSuites.AssertEqual("Ada", hash.Fields["name"], "hash field");
                    SdkSuites.AssertEqual(new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc), hash.FieldExpiresUtc["visits"], "hash field expiry");

                    ListValue list = (ListValue)ValueEnvelope.Parse("{\"Type\":\"List\",\"Encoding\":\"Utf8\",\"Count\":3,\"Value\":[\"job-1\",\"job-2\",\"job-1\"]}");
                    SdkSuites.AssertEqual(3, list.Items.Count, "list items with duplicates");

                    SetValue set = (SetValue)ValueEnvelope.Parse("{\"Type\":\"Set\",\"Encoding\":\"Base64\",\"Count\":2,\"Value\":[\"YQ==\",\"/w==\"]}");
                    SdkSuites.AssertEqual("Base64", set.Encoding, "set encoding");
                    SdkSuites.AssertEqual("/w==", set.Members[1], "set member stays base64");

                    SortedSetValue zset = (SortedSetValue)ValueEnvelope.Parse("{\"Type\":\"SortedSet\",\"Encoding\":\"Utf8\",\"Count\":3,\"Value\":[{\"Member\":\"low\",\"Score\":\"-inf\"},{\"Member\":\"grace\",\"Score\":99.5},{\"Member\":\"ada\",\"Score\":120}]}");
                    SdkSuites.Assert(Double.IsNegativeInfinity(zset.Entries[0].Score), "-inf score");
                    SdkSuites.AssertEqual(99.5, zset.Entries[1].Score, "score");

                    StreamValue stream = (StreamValue)ValueEnvelope.Parse("{\"Type\":\"Stream\",\"Encoding\":\"Utf8\",\"Count\":1,\"LastId\":\"1-0\",\"Value\":[{\"Id\":\"1-0\",\"Fields\":[\"job\",\"1\",\"job\",\"2\"]}],\"Groups\":[{\"Name\":\"g\",\"LastDeliveredId\":\"1-0\",\"EntriesRead\":1,\"Consumers\":[\"w1\"],\"Pending\":1}]}");
                    SdkSuites.AssertEqual("1-0", stream.LastId, "stream last id");
                    SdkSuites.AssertEqual(4, stream.Entries[0].Fields.Count, "flat fields keep repeats");
                    SdkSuites.AssertEqual("2", stream.Entries[0].FieldMap()["job"], "field map last wins");
                    SdkSuites.AssertEqual("w1", stream.Groups[0].Consumers[0], "group consumer");
                    SdkSuites.AssertEqual(1L, stream.Groups[0].Pending, "group pending");

                    JsonDocumentValue json = (JsonDocumentValue)ValueEnvelope.Parse("{\"Type\":\"Json\",\"Value\":{\"name\":\"Ada\",\"langs\":[\"en\",\"fr\"],\"age\":36}}");
                    SdkSuites.AssertEqual(36, json.Document!["age"]!.GetValue<int>(), "json document");
                    return Task.CompletedTask;
                }),

                Unit("Redis8Envelopes", "Sketch, time series, and vector set envelopes parse from recorded JSON", () =>
                {
                    BloomFilterValue bloom = (BloomFilterValue)ValueEnvelope.Parse("{\"Type\":\"BloomFilter\",\"Encoding\":\"Base64\",\"Count\":1,\"Parameters\":{\"Options\":5,\"Growth\":2},\"Counters\":{\"Size\":1},\"Info\":{\"Capacity\":100,\"Size\":240,\"Number of filters\":1,\"Number of items inserted\":1,\"Expansion rate\":2},\"Header\":\"AQ==\",\"Value\":\"AAAA\"}");
                    SdkSuites.AssertEqual(100L, bloom.Capacity, "bloom capacity");
                    SdkSuites.AssertEqual(1L, bloom.ItemsInserted, "bloom items");
                    SdkSuites.AssertEqual("AAAA", bloom.Data, "bloom data");
                    SdkSuites.Assert(bloom.ToJsonString().Contains("\"Header\":\"AQ==\""), "sketch writes back as read");

                    CuckooFilterValue cuckoo = (CuckooFilterValue)ValueEnvelope.Parse("{\"Type\":\"CuckooFilter\",\"Encoding\":\"Base64\",\"Count\":1,\"Parameters\":{\"NumBuckets\":512,\"BucketSize\":2,\"MaxIterations\":20,\"Expansion\":1},\"Counters\":{\"NumItems\":1,\"NumDeletes\":0,\"NumFilters\":1},\"Info\":{\"Size\":1080},\"Header\":\"AQ==\",\"Value\":\"AA==\"}");
                    SdkSuites.AssertEqual(1L, cuckoo.ItemsInserted, "cuckoo items");
                    SdkSuites.AssertEqual(2L, cuckoo.BucketSize, "cuckoo bucket size");

                    CountMinSketchValue cms = (CountMinSketchValue)ValueEnvelope.Parse("{\"Type\":\"CountMinSketch\",\"Encoding\":\"Base64\",\"Count\":0,\"Parameters\":{\"Width\":10,\"Depth\":3,\"CellSize\":4},\"Counters\":{\"Count\":0},\"Info\":{\"width\":10},\"Value\":\"AA==\"}");
                    SdkSuites.AssertEqual(10L, cms.Width, "cms width");
                    SdkSuites.AssertEqual(3L, cms.Depth, "cms depth");

                    TopKValue topk = (TopKValue)ValueEnvelope.Parse("{\"Type\":\"TopK\",\"Encoding\":\"Base64\",\"Count\":0,\"Parameters\":{\"K\":3,\"Width\":8,\"Depth\":7,\"Decay\":0.9},\"Counters\":{\"HeapBytes\":36},\"Info\":{\"k\":3},\"Value\":\"AA==\"}");
                    SdkSuites.AssertEqual(3L, topk.K, "topk k");
                    SdkSuites.AssertEqual(0.9, topk.Decay, "topk decay");

                    TDigestValue tdigest = (TDigestValue)ValueEnvelope.Parse("{\"Type\":\"TDigest\",\"Encoding\":\"Base64\",\"Count\":0,\"Parameters\":{\"Compression\":100,\"Capacity\":610},\"Counters\":{\"Min\":1.7976931348623157E+308},\"Info\":{\"Compression\":100},\"Value\":\"AA==\"}");
                    SdkSuites.AssertEqual(100.0, tdigest.Compression, "tdigest compression");

                    TimeSeriesValue ts = (TimeSeriesValue)ValueEnvelope.Parse("{\"Type\":\"TimeSeries\",\"Retention\":60000,\"ChunkSize\":4096,\"ChunkEncoding\":\"Compressed\",\"DuplicatePolicy\":null,\"IgnoreMaxTimeDiff\":0,\"IgnoreMaxValDiff\":0,\"Labels\":{\"sensor\":\"t1\"},\"SourceKey\":null,\"Rules\":[{\"DestinationKey\":\"t2\",\"Aggregation\":\"AVG\",\"BucketDuration\":60000,\"AlignTimestamp\":0,\"State\":\"AQ==\"}],\"Count\":2,\"Value\":[[1000,21.5],[2000,21.7]]}");
                    SdkSuites.AssertEqual(60000L, ts.Retention, "ts retention");
                    SdkSuites.AssertEqual("t1", ts.Labels["sensor"], "ts label");
                    SdkSuites.AssertEqual("t2", ts.Rules[0].DestinationKey, "ts rule");
                    SdkSuites.AssertEqual(2000L, ts.Samples[1].Timestamp, "ts sample timestamp");
                    SdkSuites.AssertEqual(21.7, ts.Samples[1].Value, "ts sample value");

                    VectorSetValue vectors = (VectorSetValue)ValueEnvelope.Parse("{\"Type\":\"VectorSet\",\"Encoding\":\"Utf8\",\"Count\":2,\"Dimensions\":3,\"Quantization\":\"Q8\",\"M\":16,\"Value\":[{\"Element\":\"a\",\"Vector\":[1,0,0],\"Attributes\":{\"year\":1999}},{\"Element\":\"b\",\"Vector\":[0,1,0]}]}");
                    SdkSuites.AssertEqual(3, vectors.Dimensions, "vector dimensions");
                    SdkSuites.AssertEqual(16, vectors.M, "vector m");
                    SdkSuites.AssertEqual(1999, vectors.Elements[0].Attributes!["year"]!.GetValue<int>(), "vector attributes");
                    SdkSuites.Assert(vectors.Elements[1].Attributes == null, "no attributes");
                    return Task.CompletedTask;
                }),

                Unit("EnvelopeRoundTrip", "Envelopes built in code serialize to the wire shape and parse back", () =>
                {
                    SortedSetValue zset = new SortedSetValue(new Dictionary<string, double> { { "top", Double.PositiveInfinity }, { "ada", 120 } });
                    string text = zset.ToJsonString();
                    SdkSuites.Assert(text.Contains("\"Score\":\"inf\""), "infinity travels as a string");
                    SortedSetValue back = (SortedSetValue)ValueEnvelope.Parse(text);
                    SdkSuites.Assert(Double.IsPositiveInfinity(back.Entries[0].Score), "infinity round-trips");

                    StreamValue stream = new StreamValue();
                    stream.Entries.Add(new StreamEntry("1-0", new List<string> { "a", "1" }));
                    stream.Groups.Add(new StreamGroup("g", "1-0"));
                    StreamValue streamBack = (StreamValue)ValueEnvelope.Parse(stream.ToJsonString());
                    SdkSuites.AssertEqual("g", streamBack.Groups[0].Name, "group round-trips");

                    TimeSeriesValue ts = new TimeSeriesValue { Retention = 5000 };
                    ts.Labels["k"] = "v";
                    ts.Samples.Add(new TimeSeriesSample(10, 1.5));
                    TimeSeriesValue tsBack = (TimeSeriesValue)ValueEnvelope.Parse(ts.ToJsonString());
                    SdkSuites.AssertEqual(1.5, tsBack.Samples[0].Value, "sample round-trips");

                    VectorSetValue vs = new VectorSetValue { Dimensions = 2, Quantization = "NOQUANT" };
                    vs.Elements.Add(new VectorElement("x", new float[] { 0.5f, -0.25f }, JsonNode.Parse("{\"tag\":\"a\"}")));
                    VectorSetValue vsBack = (VectorSetValue)ValueEnvelope.Parse(vs.ToJsonString());
                    SdkSuites.AssertEqual(-0.25f, vsBack.Elements[0].Vector[1], "vector round-trips");

                    JsonDocumentValue doc = JsonDocumentValue.From(new Dictionary<string, object> { { "n", 1 } });
                    SdkSuites.Assert(doc.ToJsonString().Contains("\"Value\":{\"n\":1}"), "json document embeds the value");

                    HashValue hash = new HashValue(new Dictionary<string, string> { { "f", "v" } });
                    SdkSuites.AssertEqual("{\"Type\":\"Hash\",\"Value\":{\"f\":\"v\"}}", hash.ToJsonString(), "hash wire shape");
                    return Task.CompletedTask;
                }),

                Unit("CommandReplyHelpers", "CommandReply maps integers, doubles, infinities, base64, maps, pairs, and errors", () =>
                {
                    SdkSuites.AssertEqual(43L, Reply("{\"Reply\":43}").AsInteger(), "integer");
                    SdkSuites.AssertEqual(5L, Reply("{\"Reply\":\"5\"}").AsInteger(), "numeric string as integer");
                    SdkSuites.Assert(Double.IsPositiveInfinity(Reply("{\"Reply\":\"inf\"}").AsDouble()), "inf");
                    SdkSuites.Assert(Double.IsNaN(Reply("{\"Reply\":\"nan\"}").AsDouble()), "nan");
                    SdkSuites.Assert(Reply("{\"Reply\":null}").IsNull, "nil");
                    SdkSuites.Assert(Reply("{\"Reply\":null}").AsString() == null, "nil string");
                    SdkSuites.Assert(Reply("{\"Reply\":true}").AsBoolean(), "boolean");
                    SdkSuites.Assert(Reply("{\"Reply\":1}").AsBoolean(), "integer boolean");

                    CommandReply binary = Reply("{\"Reply\":[\"/w==\",\"YQ==\"],\"ReplyEncoding\":\"Base64\"}");
                    SdkSuites.AssertEqual(0xFF, (int)binary.AsArray()[0].AsBytes()![0], "base64 bytes");
                    SdkSuites.AssertEqual("a", binary.AsArray()[1].AsString(), "base64 decoded text");

                    Dictionary<string, CommandReply> obj = Reply("{\"Reply\":{\"name\":\"Ada\",\"visits\":\"42\"}}").AsMap();
                    SdkSuites.AssertEqual("Ada", obj["name"].AsString(), "map from object");
                    Dictionary<string, CommandReply> pairs = Reply("{\"Reply\":[[\"grace\",99.5],[\"ada\",120]]}").AsMap();
                    SdkSuites.AssertEqual(120.0, pairs["ada"].AsDouble(), "map from pairs");
                    Dictionary<string, CommandReply> flat = Reply("{\"Reply\":[\"a\",\"1\",\"b\",\"2\"]}").AsMap();
                    SdkSuites.AssertEqual(2L, flat["b"].AsInteger(), "map from flat array");

                    TransactionResult tx = TransactionResult.FromResponse(Parse("{\"Executed\":true,\"Replies\":[5,{\"Error\":\"WRONGTYPE Operation against a key holding the wrong kind of value\"},\"5\"]}"));
                    SdkSuites.Assert(tx.Executed, "executed");
                    SdkSuites.Assert(tx.Replies![1].IsError, "error in place");
                    SdkSuites.Assert(tx.Replies[1].ErrorMessage!.StartsWith("WRONGTYPE", StringComparison.Ordinal), "error text");
                    SdkSuites.Assert(!tx.Replies[0].IsError, "non-error item");
                    TransactionResult aborted = TransactionResult.FromResponse(Parse("{\"Executed\":false,\"Replies\":null}"));
                    SdkSuites.Assert(!aborted.Executed && aborted.Replies == null, "aborted");
                    return Task.CompletedTask;
                }),

                Unit("ErrorFactory", "Error codes map to typed exceptions; JSON paths are extracted", () =>
                {
                    SdkSuites.Assert(PepperXException.Create(ApiErrorEnum.InsufficientStorage, 507, "m") is InsufficientStorageException, "507");
                    SdkSuites.Assert(PepperXException.Create(ApiErrorEnum.NotSupportedInMode, 409, "m") is NotSupportedInModeException, "mode");
                    SdkSuites.Assert(PepperXException.Create(ApiErrorEnum.DataLossConfirmationRequired, 409, "m") is DataLossConfirmationRequiredException, "data loss");
                    SdkSuites.Assert(PepperXException.Create(ApiErrorEnum.CommandNotAllowed, 400, "m") is CommandNotAllowedException, "not allowed");
                    SdkSuites.AssertEqual(typeof(PepperXException), PepperXException.Create(ApiErrorEnum.NotFound, 404, "m").GetType(), "base type");

                    InvalidValueEnvelopeException envelope = (InvalidValueEnvelopeException)PepperXException.Create(ApiErrorEnum.InvalidValueEnvelope, 400, "Score must be a number, or the string \"inf\" or \"-inf\". (at $.Value[0].Score)");
                    SdkSuites.AssertEqual("$.Value[0].Score", envelope.JsonPath, "json path");
                    SdkSuites.Assert(InvalidValueEnvelopeException.ParsePath("no path here") == null, "no path");

                    CommandErrorException command = (CommandErrorException)PepperXException.Create(ApiErrorEnum.CommandError, 400, "WRONGTYPE Operation against a key holding the wrong kind of value");
                    SdkSuites.AssertEqual("WRONGTYPE", command.ErrorCode, "redis error code");
                    return Task.CompletedTask;
                }),

                Unit("WireModels", "Backups, statistics, events, and unknown enum values deserialize", () =>
                {
                    JsonSerializerOptions options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                    options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());

                    Backup backup = JsonSerializer.Deserialize<Backup>("{\"Id\":\"bkp_1\",\"Name\":\"b1\",\"Scope\":\"Container\",\"ContainerName\":\"c\",\"State\":\"Completed\",\"CreatedUtc\":\"2026-12-06T11:12:13.376097Z\",\"ObjectCount\":3,\"Progress\":100}", options)!;
                    SdkSuites.AssertEqual(BackupStateEnum.Completed, backup.State, "backup state");
                    SdkSuites.AssertEqual(100.0, backup.Progress, "backup progress");

                    StatisticsResponse stats = JsonSerializer.Deserialize<StatisticsResponse>("{\"Mode\":\"Memory\",\"Memory\":{\"MaxMemoryBytes\":1000,\"UsedBytes\":445,\"BytesByType\":{\"String\":250},\"EvictionPolicy\":\"noeviction\",\"Keys\":3},\"Backups\":{\"Applicable\":false},\"ContainerCount\":1}", options)!;
                    SdkSuites.AssertEqual(ServerModeEnum.Memory, stats.Mode, "mode");
                    SdkSuites.AssertEqual(250L, stats.Memory!.BytesByType["String"], "bytes by type");
                    SdkSuites.Assert(!stats.Backups!.Applicable, "backups not applicable");

                    TopKeysResponse top = TopKeysResponse.Parse(Parse("{\"Keys\":[{\"Container\":\"c\",\"Key\":\"k\",\"ValueType\":\"Hash\",\"SizeBytes\":10,\"MemberCount\":2}]}"));
                    SdkSuites.AssertEqual("c", top.Keys[0].ContainerName, "top key container");
                    SdkSuites.AssertEqual(10L, top.Keys[0].Bytes, "top key bytes");
                    SdkSuites.AssertEqual(ValueTypeEnum.Hash, top.Keys[0].ValueType, "top key type");
                    SdkSuites.AssertEqual(1, TopKeysResponse.Parse(Parse("[{\"Key\":\"k\",\"Bytes\":1}]")).Keys.Count, "bare array");
                    return Task.CompletedTask;
                }),

                Unit("SettingsModels", "Settings blocks, AppliedLive, RestartRequired, snapshots, and memory usage deserialize; updates send only set fields", () =>
                {
                    JsonSerializerOptions options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
                    options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());

                    ServerSettings settings = JsonSerializer.Deserialize<ServerSettings>("{\"Protocols\":[{\"Name\":\"REST\",\"Enabled\":true,\"Hostname\":\"*\",\"Port\":8000,\"Scheme\":\"http\"}],\"Mode\":\"Memory\",\"Memory\":{\"EvictionPolicy\":\"allkeys-lru\",\"LockStripes\":1024},\"StructuredValues\":{\"MaxRenderMembers\":500},\"RespDataTypes\":{\"NotifyKeyspaceEvents\":\"KEA\"},\"AppliedLive\":[\"Storage.Memory.EvictionPolicy\"],\"RestartRequired\":[\"Storage.Memory.LockStripes\"],\"Warnings\":[]}", options)!;
                    SdkSuites.AssertEqual(ServerModeEnum.Memory, settings.Mode, "mode");
                    SdkSuites.AssertEqual(8000, settings.Protocols[0].Port, "protocol port");
                    SdkSuites.AssertEqual("allkeys-lru", settings.Memory.EvictionPolicy, "memory block");
                    SdkSuites.AssertEqual(500, settings.StructuredValues.MaxRenderMembers, "structured block");
                    SdkSuites.AssertEqual("KEA", settings.RespDataTypes.NotifyKeyspaceEvents, "resp block");
                    SdkSuites.AssertEqual("Storage.Memory.EvictionPolicy", settings.AppliedLive[0], "applied live");
                    SdkSuites.AssertEqual("Storage.Memory.LockStripes", settings.RestartRequired[0], "restart required");

                    string update = JsonSerializer.Serialize(new SettingsUpdateRequest { Mode = ServerModeEnum.Durable, RespStreamNodeMaxEntries = 0 }, options);
                    SdkSuites.AssertEqual("{\"Mode\":\"Durable\",\"RespStreamNodeMaxEntries\":0}", update, "only set fields");
                    SdkSuites.AssertEqual("{}", JsonSerializer.Serialize(new MemoryUpdateRequest(), options), "empty memory update");

                    StatisticsResponse stats = JsonSerializer.Deserialize<StatisticsResponse>("{\"KeysByType\":{\"Hash\":2},\"Snapshots\":{\"Applicable\":false,\"LagSeconds\":0.5}}", options)!;
                    SdkSuites.AssertEqual(2L, stats.KeysByType["Hash"], "keys by type");
                    SdkSuites.Assert(!stats.Snapshots!.Applicable && stats.Snapshots.LagSeconds == 0.5, "snapshots");
                    MemoryStatistics memory = JsonSerializer.Deserialize<MemoryStatistics>("{\"Containers\":[{\"Name\":\"c\",\"Keys\":3,\"AccountedBytes\":9,\"KeysByType\":{\"Hash\":3}}],\"LockStripes\":64}", options)!;
                    SdkSuites.AssertEqual(9L, memory.Containers[0].AccountedBytes, "container usage");
                    SdkSuites.AssertEqual(64, memory.LockStripes, "lock stripes");
                    return Task.CompletedTask;
                }),

                Unit("SearchIndexInfo", "FT.INFO parses from a map (PepperX, RESP3) and a flat array (RESP2), with flat or map attributes", () =>
                {
                    // PepperX over /command and the REST index route: a map, attributes as flat arrays, doubles as text.
                    SearchIndexInfo map = SearchIndexInfo.Parse(Reply("{\"Reply\":{\"index_name\":\"idx\",\"index_options\":[],\"index_definition\":{\"key_type\":\"HASH\",\"prefixes\":[\"doc:\",\"other:\"],\"default_score\":\"1\",\"indexes_all\":\"false\"},"
                        + "\"attributes\":[[\"identifier\",\"name\",\"attribute\",\"name\",\"type\",\"TEXT\",\"WEIGHT\",\"2\",\"NOSTEM\",\"SORTABLE\"],[\"identifier\",\"city\",\"attribute\",\"city\",\"type\",\"TAG\",\"SEPARATOR\",\";\",\"CASESENSITIVE\"],"
                        + "[\"identifier\",\"n\",\"attribute\",\"n\",\"type\",\"NUMERIC\",\"SORTABLE\"],[\"identifier\",\"v\",\"attribute\",\"v\",\"type\",\"VECTOR\",\"algorithm\",\"FLAT\",\"data_type\",\"FLOAT32\",\"dim\",2,\"distance_metric\",\"COSINE\"]],"
                        + "\"num_docs\":3,\"max_doc_id\":4,\"num_terms\":7,\"num_records\":12,\"hash_indexing_failures\":1,\"total_indexing_time\":\"0.7619\",\"indexing\":1,\"percent_indexed\":\"0.5\",\"number_of_uses\":9,\"total_index_memory_sz_mb\":\"0.25\",\"gc_stats\":{\"bytes_collected\":\"0\"}}}"));
                    SdkSuites.AssertEqual("idx", map.IndexName, "index name");
                    SdkSuites.AssertEqual("HASH", map.KeyType, "key type");
                    SdkSuites.AssertEqual(2, map.Prefixes.Count, "prefixes");
                    SdkSuites.AssertEqual(1.0, map.DefaultScore, "default score");
                    SdkSuites.AssertEqual(4, map.Attributes.Count, "attributes");
                    SearchIndexAttribute name = map.Attributes[0];
                    SdkSuites.Assert(name.Identifier == "name" && name.Attribute == "name" && name.Type == "TEXT", "text attribute");
                    SdkSuites.AssertEqual("2", name.Option("WEIGHT"), "weight");
                    SdkSuites.Assert(name.HasFlag("NOSTEM") && name.Sortable && name.Flags.Count == 2, "text flags");
                    SdkSuites.Assert(map.Attribute("city")!.HasFlag("CASESENSITIVE") && map.Attribute("city")!.Option("SEPARATOR") == ";", "tag attribute");
                    SdkSuites.Assert(map.Attribute("n")!.Sortable && map.Attribute("n")!.Options.Count == 0, "numeric attribute");
                    SdkSuites.Assert(map.Attribute("v")!.Option("dim") == "2" && map.Attribute("v")!.Option("distance_metric") == "COSINE" && map.Attribute("v")!.Flags.Count == 0, "vector attribute");
                    SdkSuites.Assert(map.NumDocs == 3 && map.MaxDocId == 4 && map.NumTerms == 7 && map.NumRecords == 12, "counts");
                    SdkSuites.Assert(map.Indexing && map.PercentIndexed == 0.5 && map.HashIndexingFailures == 1 && map.NumberOfUses == 9, "progress");
                    SdkSuites.AssertEqual(0.7619, map.TotalIndexingTimeMs, "indexing time");
                    SdkSuites.AssertEqual(0.25, map.TotalIndexMemoryMb, "memory");
                    SdkSuites.Assert(map.Fields.ContainsKey("gc_stats"), "raw fields kept");

                    // Redis over RESP2: a flat array; numbers as text; flags after the keyed options.
                    SearchIndexInfo flat = SearchIndexInfo.Parse(Reply("{\"Reply\":[\"index_name\",\"idx\",\"index_options\",[\"NOOFFSETS\"],\"index_definition\",[\"key_type\",\"JSON\",\"prefixes\",[\"\"],\"filter\",\"@n>1\",\"default_language\",\"german\",\"default_score\",\"0.5\"],"
                        + "\"attributes\",[[\"identifier\",\"$.title\",\"attribute\",\"title\",\"type\",\"TEXT\",\"WEIGHT\",\"1\",\"SORTABLE\",\"NOSTEM\"],[\"identifier\",\"$.n\",\"attribute\",\"n\",\"type\",\"NUMERIC\",\"SORTABLE\",\"UNF\"]],"
                        + "\"num_docs\",\"5\",\"indexing\",\"0\",\"percent_indexed\",\"1\"]}"));
                    SdkSuites.Assert(flat.IndexName == "idx" && flat.KeyType == "JSON" && flat.IndexOptions[0] == "NOOFFSETS", "flat header");
                    SdkSuites.Assert(flat.Prefixes.Count == 1 && flat.Prefixes[0] == String.Empty, "every key");
                    SdkSuites.Assert(flat.Filter == "@n>1" && flat.DefaultLanguage == "german" && flat.DefaultScore == 0.5, "flat definition");
                    SdkSuites.Assert(flat.Attribute("$.title")!.Attribute == "title" && flat.Attribute("title")!.HasFlag("SORTABLE") && flat.Attribute("title")!.HasFlag("NOSTEM"), "flat text flags");
                    SdkSuites.Assert(flat.Attribute("n")!.HasFlag("UNF") && flat.Attribute("n")!.Sortable, "flat numeric flags");
                    SdkSuites.Assert(flat.NumDocs == 5 && !flat.Indexing && flat.PercentIndexed == 1.0, "flat statistics");

                    // Redis over RESP3: attributes as maps with a flags array, doubles as numbers.
                    SearchIndexInfo resp3 = SearchIndexInfo.Parse(Parse("{\"index_name\":\"idx\",\"index_definition\":{\"key_type\":\"HASH\",\"prefixes\":[\"doc:\"],\"default_score\":1},"
                        + "\"attributes\":[{\"identifier\":\"name\",\"attribute\":\"name\",\"type\":\"TEXT\",\"WEIGHT\":2,\"flags\":[\"SORTABLE\",\"NOSTEM\"]},{\"identifier\":\"v\",\"attribute\":\"v\",\"type\":\"VECTOR\",\"dim\":2,\"flags\":[]}],"
                        + "\"num_docs\":1,\"indexing\":0,\"percent_indexed\":1.0}"));
                    SdkSuites.Assert(resp3.Attributes[0].Sortable && resp3.Attributes[0].HasFlag("NOSTEM") && resp3.Attributes[0].Option("WEIGHT") == "2", "map attribute");
                    SdkSuites.Assert(resp3.Attributes[1].Option("dim") == "2" && resp3.Attributes[1].Flags.Count == 0, "map attribute without flags");
                    SdkSuites.Assert(resp3.NumDocs == 1 && resp3.PercentIndexed == 1.0, "map statistics");
                    return Task.CompletedTask;
                }),

                Unit("MemoryApplicable","Memory statistics and top keys carry Applicable; a Durable reply parses with Applicable false", () =>
                {
                    JsonSerializerOptions options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                    MemoryStatistics durable = JsonSerializer.Deserialize<MemoryStatistics>("{\"Applicable\":false,\"Mode\":\"Durable\",\"MaxMemoryBytes\":0,\"UsedBytes\":0,\"BytesByType\":{}}", options)!;
                    SdkSuites.Assert(!durable.Applicable, "durable memory not applicable");
                    SdkSuites.AssertEqual("Durable", durable.Mode, "durable memory mode");
                    MemoryStatistics memory = JsonSerializer.Deserialize<MemoryStatistics>("{\"Applicable\":true,\"Mode\":\"Memory\",\"MaxMemoryBytes\":1048576,\"UsedBytes\":4200}", options)!;
                    SdkSuites.Assert(memory.Applicable, "memory applicable");
                    SdkSuites.AssertEqual(1048576L, memory.MaxMemoryBytes, "max memory");
                    SdkSuites.Assert(JsonSerializer.Deserialize<MemoryStatistics>("{\"UsedBytes\":1}", options)!.Applicable, "applicable defaults to true");

                    TopKeysResponse none = TopKeysResponse.Parse(Parse("{\"Applicable\":false,\"Mode\":\"Durable\",\"KeysScanned\":0,\"Keys\":[]}"));
                    SdkSuites.Assert(!none.Applicable && none.Keys.Count == 0, "durable top keys not applicable");
                    SdkSuites.AssertEqual("Durable", none.Mode, "durable top keys mode");

                    TopKeysResponse top = TopKeysResponse.Parse(Parse("{\"Applicable\":true,\"Mode\":\"Memory\",\"KeysScanned\":7,\"Keys\":[{\"Container\":\"c\",\"Key\":\"big\",\"ValueType\":\"Hash\",\"AccountedBytes\":4300,\"MemberCount\":1,\"ExpiresUtc\":\"2026-12-06T10:00:00Z\",\"IdleSeconds\":3}]}"));
                    SdkSuites.Assert(top.Applicable, "memory top keys applicable");
                    SdkSuites.AssertEqual(7L, top.KeysScanned, "keys scanned");
                    SdkSuites.AssertEqual(4300L, top.Keys[0].Bytes, "accounted bytes");
                    SdkSuites.AssertEqual(3L, top.Keys[0].IdleSeconds, "idle seconds");
                    SdkSuites.AssertEqual(new DateTime(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc), top.Keys[0].ExpiresUtc!.Value.ToUniversalTime(), "expires");
                    return Task.CompletedTask;
                })
            });
        }

        /// <summary>
        /// Live data-type tests over REST.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor RestDataTypeSuite()
        {
            const string S = "SdkRestDataTypes";
            return new TestSuiteDescriptor(S, "SDK: REST data types, commands, transactions, backups", new List<TestCaseDescriptor>
            {
                SdkSuites.AdminCase(S, "HealthMode", "Health and statistics report the same mode", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        HealthInfo health = await client.HealthInfoAsync(ct);
                        AssertEqualText("Healthy", health.Status, "status");
                        StatisticsResponse stats = await client.StatisticsAsync(ct);
                        SdkSuites.AssertEqual(health.Mode, stats.Mode, "health and stats agree");
                        SdkSuites.AssertEqual(health.Mode, await client.ServerModeAsync(ct), "server mode");
                        SdkSuites.AssertEqual(health.Mode == ServerModeEnum.Memory, stats.Memory != null, "memory section only in Memory mode");
                    }
                }),

                SdkSuites.Case(S, "CoreTypesRoundTrip", "Write and read back a hash, list, set, sorted set, stream, and JSON document", async ct =>
                {
                    await WithContainerAsync(async (client, c) =>
                    {
                        HashValue hash = new HashValue(new Dictionary<string, string> { { "name", "Ada" }, { "visits", "42" } });
                        ObjectWriteResponse w = await client.WriteValueAsync(c, "h", hash, new WriteObjectRequest { Labels = new List<string> { "typed" } }, ct);
                        SdkSuites.AssertEqual(ValueTypeEnum.Hash, w.ValueType, "write type");
                        SdkSuites.AssertEqual(2L, w.MemberCount, "write members");
                        HashValue? h = await client.ReadValueAsync<HashValue>(c, "h", null, null, ct);
                        SdkSuites.AssertEqual("42", h!.Fields["visits"], "hash field");

                        await client.WriteValueAsync(c, "l", new ListValue(new[] { "a", "b", "a" }), null, ct);
                        SdkSuites.AssertEqual(3, (await client.ReadValueAsync<ListValue>(c, "l", null, null, ct))!.Items.Count, "list");

                        await client.WriteValueAsync(c, "s", new SetValue(new[] { "red", "blue" }), null, ct);
                        SdkSuites.AssertEqual("blue", (await client.ReadValueAsync<SetValue>(c, "s", null, null, ct))!.Members[0], "set order by bytes");

                        await client.WriteValueAsync(c, "z", new SortedSetValue(new Dictionary<string, double> { { "ada", 120 }, { "grace", 99.5 }, { "top", Double.PositiveInfinity } }), null, ct);
                        SortedSetValue z = (await client.ReadValueAsync<SortedSetValue>(c, "z", null, null, ct))!;
                        SdkSuites.AssertEqual("grace", z.Entries[0].Member, "sorted by score");
                        SdkSuites.Assert(Double.IsPositiveInfinity(z.Entries[2].Score), "infinity round-trips");

                        StreamValue stream = new StreamValue();
                        stream.Entries.Add(new StreamEntry("1-0", new[] { "temp", "21.5" }));
                        stream.Entries.Add(new StreamEntry("2-0", new[] { "temp", "21.7" }));
                        stream.Groups.Add(new StreamGroup("workers", "1-0"));
                        await client.WriteValueAsync(c, "x", stream, null, ct);
                        StreamValue x = (await client.ReadValueAsync<StreamValue>(c, "x", null, null, ct))!;
                        SdkSuites.AssertEqual("2-0", x.LastId, "stream last id");
                        SdkSuites.AssertEqual("1-0", x.Groups[0].LastDeliveredId, "group restored");

                        await client.WriteValueAsync(c, "j", JsonDocumentValue.From(new Dictionary<string, object> { { "name", "Ada" }, { "age", 36 } }), null, ct);
                        JsonDocumentValue j = (await client.ReadValueAsync<JsonDocumentValue>(c, "j", null, null, ct))!;
                        SdkSuites.AssertEqual(36, j.Document!["age"]!.GetValue<int>(), "json");

                        ObjectMetadata meta = (await client.ReadObjectMetadataAsync(c, "h", ct))!;
                        SdkSuites.AssertEqual(ValueTypeEnum.Hash, meta.ValueType, "metadata type");
                        SdkSuites.Assert(meta.Version > 0, "metadata version");
                        SdkSuites.AssertEqual(2L, meta.MemberCount, "metadata members");
                        SdkSuites.AssertEqual("typed", meta.Labels[0], "labels on a structured write");

                        ObjectReadResult raw = (await client.ReadObjectAsync(c, "h", ct))!;
                        SdkSuites.AssertEqual(ValueTypeEnum.Hash, raw.ValueType, "raw read reports the type");
                    }, ct);
                }),

                SdkSuites.Case(S, "PagingAndBase64", "Member paging, the page helper, and base64 members", async ct =>
                {
                    await WithContainerAsync(async (client, c) =>
                    {
                        Dictionary<string, string> fields = new Dictionary<string, string>();
                        for (int i = 0; i < 25; i++) fields["f" + i.ToString("D2")] = "v" + i;
                        await client.HashSetAsync(c, "big", fields, ct);

                        ValueReadResult page = (await client.ReadValueAsync(c, "big", 5, 10, ct))!;
                        SdkSuites.AssertEqual(25L, page.MemberCount, "total count");
                        SdkSuites.AssertEqual(10, page.As<HashValue>().Fields.Count, "page size");
                        SdkSuites.Assert(page.As<HashValue>().Fields.ContainsKey("f05"), "page offset");

                        HashSet<string> seen = new HashSet<string>();
                        int pages = 0;
                        await foreach (ValueReadResult p in client.ReadValuePagesAsync(c, "big", 7, ct))
                        {
                            pages++;
                            foreach (string f in p.As<HashValue>().Fields.Keys) seen.Add(f);
                        }
                        SdkSuites.AssertEqual(4, pages, "pages");
                        SdkSuites.AssertEqual(25, seen.Count, "every member once");

                        await client.WriteValueAsync(c, "bin", new SetValue(new[] { "/w==", "YQ==" }) { Encoding = "Base64" }, null, ct);
                        SetValue bin = (await client.ReadValueAsync<SetValue>(c, "bin", null, null, ct))!;
                        SdkSuites.AssertEqual("Base64", bin.Encoding, "binary set reads as base64");
                        SdkSuites.AssertEqual("YQ==", bin.Members[0], "member byte order");

                        ValueReadResult str = (await client.ReadValueAsync(c, "missing-string", null, null, ct)) ?? new ValueReadResult();
                        SdkSuites.Assert(str.Value == null, "missing key");
                        await client.WriteObjectAsync(c, "str", Encoding.UTF8.GetBytes("hello"), null, ct);
                        ValueReadResult s = (await client.ReadValueAsync(c, "str", null, null, ct))!;
                        SdkSuites.AssertEqual(ValueTypeEnum.String, s.ValueType, "string type");
                        SdkSuites.AssertEqual("hello", Encoding.UTF8.GetString(s.Data!), "string bytes");
                    }, ct);
                }),

                SdkSuites.Case(S, "Redis8TypedReads", "Bloom, Cuckoo, Count-min, Top-K, t-digest, time series, and vector set read as typed envelopes", async ct =>
                {
                    await WithContainerAsync(async (client, c) =>
                    {
                        await client.BloomReserveAsync(c, "bf", 0.01, 1000, ct);
                        await client.BloomAddAsync(c, "bf", "x", ct);
                        BloomFilterValue bf = (await client.ReadValueAsync<BloomFilterValue>(c, "bf", null, null, ct))!;
                        SdkSuites.AssertEqual(1000L, bf.Capacity, "bloom capacity");
                        SdkSuites.Assert(!String.IsNullOrEmpty(bf.Data), "bloom data");

                        await client.ExecuteCommandAsync(c, "cf", "CF.ADD", "x");
                        SdkSuites.AssertEqual(1L, (await client.ReadValueAsync<CuckooFilterValue>(c, "cf", null, null, ct))!.ItemsInserted, "cuckoo items");

                        await client.ExecuteCommandAsync(c, "cms", "CMS.INITBYDIM", 10, 3);
                        SdkSuites.AssertEqual(10L, (await client.ReadValueAsync<CountMinSketchValue>(c, "cms", null, null, ct))!.Width, "cms width");

                        await client.ExecuteCommandAsync(c, "tk", "TOPK.RESERVE", 3);
                        SdkSuites.AssertEqual(3L, (await client.ReadValueAsync<TopKValue>(c, "tk", null, null, ct))!.K, "topk k");

                        await client.ExecuteCommandAsync(c, "td", "TDIGEST.CREATE");
                        SdkSuites.AssertEqual(100.0, (await client.ReadValueAsync<TDigestValue>(c, "td", null, null, ct))!.Compression, "tdigest compression");

                        await client.TimeSeriesCreateAsync(c, "ts", 60000, new Dictionary<string, string> { { "sensor", "t1" } }, ct);
                        await client.TimeSeriesAddAsync(c, "ts", 21.5, 1000, ct);
                        TimeSeriesValue ts = (await client.ReadValueAsync<TimeSeriesValue>(c, "ts", null, null, ct))!;
                        SdkSuites.AssertEqual("t1", ts.Labels["sensor"], "ts labels");
                        SdkSuites.AssertEqual(1000L, ts.Samples[0].Timestamp, "ts sample");

                        await client.VectorAddAsync(c, "v", "doc:1", new float[] { 1, 0, 0 }, new Dictionary<string, object> { { "year", 1999 } }, ct);
                        VectorSetValue v = (await client.ReadValueAsync<VectorSetValue>(c, "v", null, null, ct))!;
                        SdkSuites.AssertEqual(3, v.Dimensions, "vector dimensions");
                        SdkSuites.AssertEqual(1999, v.Elements[0].Attributes!["year"]!.GetValue<int>(), "vector attributes");
                    }, ct);
                }),

                SdkSuites.Case(S, "Redis8TypedWrites", "A sketch writes back as read; time series and vector sets write from typed envelopes", async ct =>
                {
                    await WithContainerAsync(async (client, c) =>
                    {
                        await client.BloomAddAsync(c, "bf", "seen", ct);
                        BloomFilterValue bf = (await client.ReadValueAsync<BloomFilterValue>(c, "bf", null, null, ct))!;
                        await client.WriteValueAsync(c, "bf-copy", bf, null, ct);
                        SdkSuites.Assert(await client.BloomExistsAsync(c, "bf-copy", "seen", ct), "copied filter holds the item");

                        TimeSeriesValue ts = new TimeSeriesValue { Retention = 0, DuplicatePolicy = "LAST" };
                        ts.Labels["room"] = "lab";
                        ts.Samples.Add(new TimeSeriesSample(1000, 1.5));
                        ts.Samples.Add(new TimeSeriesSample(2000, 2.5));
                        await client.WriteValueAsync(c, "ts", ts, null, ct);
                        List<TimeSeriesSample> samples = await client.TimeSeriesRangeAsync(c, "ts", null, null, null, null, ct);
                        SdkSuites.AssertEqual(2, samples.Count, "samples written");
                        SdkSuites.AssertEqual(2.5, samples[1].Value, "sample value");

                        VectorSetValue vs = new VectorSetValue { Dimensions = 2, Quantization = "NOQUANT" };
                        vs.Elements.Add(new VectorElement("east", new float[] { 1, 0 }));
                        vs.Elements.Add(new VectorElement("north", new float[] { 0, 1 }));
                        await client.WriteValueAsync(c, "vs", vs, null, ct);
                        List<VectorMatch> matches = await client.VectorSimilarAsync(c, "vs", new float[] { 0.9f, 0.1f }, 2, ct);
                        SdkSuites.AssertEqual("east", matches[0].Element, "closest element");
                    }, ct);
                }),

                SdkSuites.Case(S, "ReplaceAcrossTypes", "A string becomes a hash and back, as SET replaces any value", async ct =>
                {
                    await WithContainerAsync(async (client, c) =>
                    {
                        await client.WriteObjectAsync(c, "k", Encoding.UTF8.GetBytes("text"), null, ct);
                        ObjectWriteResponse w = await client.WriteValueAsync(c, "k", new HashValue(new Dictionary<string, string> { { "f", "v" } }), null, ct);
                        SdkSuites.Assert(w.Replaced, "replaced the string");
                        SdkSuites.AssertEqual("hash", await client.KeyTypeAsync(c, "k", ct), "now a hash");
                        await client.WriteObjectAsync(c, "k", Encoding.UTF8.GetBytes("again"), null, ct);
                        SdkSuites.AssertEqual("string", await client.KeyTypeAsync(c, "k", ct), "back to a string");

                        ObjectWriteResponse empty = await client.WriteValueAsync(c, "k", new SetValue(), null, ct);
                        SdkSuites.Assert(empty.Deleted, "an empty envelope deletes the key");
                        SdkSuites.Assert(!await client.ObjectExistsAsync(c, "k", ct), "key gone");
                    }, ct);
                }),

                SdkSuites.Case(S, "EnvelopeErrors", "Malformed envelopes raise InvalidValueEnvelopeException with the JSON path", async ct =>
                {
                    await WithContainerAsync(async (client, c) =>
                    {
                        try
                        {
                            await client.WriteValueAsync(c, "z", new SortedSetValue(new Dictionary<string, double> { { "a", Double.NaN } }), null, ct);
                            throw new Exception("Assertion failed: NaN score accepted");
                        }
                        catch (InvalidValueEnvelopeException ex)
                        {
                            SdkSuites.AssertEqual("$.Value[0].Score", ex.JsonPath, "score path");
                            SdkSuites.AssertEqual(400, ex.StatusCode, "status");
                        }

                        StreamValue stream = new StreamValue();
                        stream.Entries.Add(new StreamEntry("2-0", new[] { "a", "1" }));
                        stream.Entries.Add(new StreamEntry("1-0", new[] { "a", "2" }));
                        try
                        {
                            await client.WriteValueAsync(c, "x", stream, null, ct);
                            throw new Exception("Assertion failed: decreasing ids accepted");
                        }
                        catch (InvalidValueEnvelopeException ex)
                        {
                            SdkSuites.Assert(ex.JsonPath != null && ex.JsonPath.StartsWith("$.Value[1]", StringComparison.Ordinal), "stream id path: " + ex.JsonPath);
                        }
                    }, ct);
                }),

                SdkSuites.Case(S, "FamilyWrappers", "Wrappers for strings, hashes, lists, sets, sorted sets, streams, JSON, Bloom, time series, and vectors", async ct =>
                {
                    await WithContainerAsync((client, c) => FamilyWrappersAsync(client, c, ct), ct);
                }),

                SdkSuites.Case(S, "ReplyKinds", "Command replies: nil, double, infinity, base64, map, boolean, and enumeration by type", async ct =>
                {
                    await WithContainerAsync(async (client, c) =>
                    {
                        SdkSuites.Assert((await client.ExecuteCommandAsync(c, "h", "HGET", "missing")).IsNull, "nil");
                        SdkSuites.Assert(Double.IsPositiveInfinity((await client.ExecuteCommandAsync(c, "z", "ZINCRBY", "inf", "m")).AsDouble()), "infinity");
                        SdkSuites.AssertEqual(1.5, (await client.ExecuteCommandAsync(c, "f", "INCRBYFLOAT", 1.5)).AsDouble(), "double as text");

                        CommandRequest set = new CommandRequest("bin", "SET", "/w==") { ArgumentEncoding = "Base64" };
                        await client.ExecuteCommandAsync(c, set, ct);
                        CommandReply get = await client.ExecuteCommandAsync(c, "bin", "GET");
                        SdkSuites.AssertEqual("Base64", get.ReplyEncoding, "binary reply is base64");
                        SdkSuites.AssertEqual(0xFF, (int)get.AsBytes()![0], "binary bytes");

                        await client.HashSetAsync(c, "h", new Dictionary<string, string> { { "a", "1" } }, ct);
                        SdkSuites.AssertEqual("1", (await client.ExecuteCommandAsync(c, "h", "HGETALL")).AsMap()["a"].AsString(), "map");
                        SdkSuites.Assert((await client.ExecuteCommandAsync(c, "bf", "BF.ADD", "x")).AsBoolean(), "boolean");

                        EnumerationResult<ObjectMetadata> hashes = await client.EnumerateObjectsAsync(c, new EnumerationQuery { ValueTypes = new List<ValueTypeEnum> { ValueTypeEnum.Hash } }, ct);
                        SdkSuites.AssertEqual(1, hashes.Objects.Count, "value type filter");
                        SdkSuites.AssertEqual("h", hashes.Objects[0].Key, "the hash");
                    }, ct);
                }),

                SdkSuites.Case(S, "CommandErrors", "Redis errors and refused commands raise typed exceptions", async ct =>
                {
                    await WithContainerAsync(async (client, c) =>
                    {
                        await client.HashSetAsync(c, "h", new Dictionary<string, string> { { "a", "1" } }, ct);
                        try
                        {
                            await client.ListPushAsync(c, "h", new[] { "x" }, false, ct);
                            throw new Exception("Assertion failed: WRONGTYPE not raised");
                        }
                        catch (CommandErrorException ex)
                        {
                            AssertEqualText("WRONGTYPE Operation against a key holding the wrong kind of value", ex.RedisMessage, "redis text verbatim");
                            AssertEqualText("WRONGTYPE", ex.ErrorCode, "code");
                        }

                        try
                        {
                            await client.ExecuteCommandAsync(c, "l", "BLPOP", 0);
                            throw new Exception("Assertion failed: BLPOP allowed");
                        }
                        catch (CommandNotAllowedException ex)
                        {
                            SdkSuites.AssertEqual(400, ex.StatusCode, "status");
                        }
                    }, ct);
                }),

                SdkSuites.Case(S, "Transactions", "Transactions commit, abort on a changed watched key, and return runtime errors in place", async ct =>
                {
                    await WithContainerAsync((client, c) => TransactionsAsync(client, c, ct), ct);
                }),

                SdkSuites.Case(S, "Backups", "Backups: lifecycle in Durable mode, NotSupportedInMode in Memory mode", async ct =>
                {
                    await WithContainerAsync(async (client, c) =>
                    {
                        await client.HashSetAsync(c, "h", new Dictionary<string, string> { { "a", "1" } }, ct);
                        await client.WriteObjectAsync(c, "s", Encoding.UTF8.GetBytes("text"), null, ct);

                        if (Mode() == ServerModeEnum.Memory)
                        {
                            await ExpectAsync<NotSupportedInModeException>(() => client.CreateBackupAsync(new BackupCreateRequest { Container = c }, false, ct), "create");
                            await ExpectAsync<NotSupportedInModeException>(() => client.ListBackupsAsync(10, null, null, ct), "list");
                            return;
                        }

                        Backup backup = await client.CreateBackupAsync(new BackupCreateRequest { Name = "sdk", Container = c }, false, ct);
                        SdkSuites.AssertEqual(BackupStateEnum.Completed, backup.State, "completed");
                        SdkSuites.AssertEqual(2L, backup.ObjectCount, "objects");
                        SdkSuites.AssertEqual("Container", backup.Scope, "scope");

                        Backup? read = await client.ReadBackupAsync(backup.Id, ct);
                        SdkSuites.AssertEqual(backup.Id, read!.Id, "read");
                        EnumerationResult<Backup> list = await client.ListBackupsAsync(100, null, c, ct);
                        SdkSuites.Assert(list.Objects.Exists(b => b.Id == backup.Id), "listed");

                        string target = c + "r";
                        try
                        {
                            BackupRestoreResult restored = await client.RestoreBackupAsync(backup.Id, new BackupRestoreRequest { TargetContainer = target }, ct);
                            SdkSuites.AssertEqual(2L, restored.ObjectsRestored, "restored objects");
                            SdkSuites.AssertEqual("1", await client.HashGetAsync(target, "h", "a", ct), "restored hash");
                        }
                        finally
                        {
                            try { await client.DeleteContainerAsync(target, true, ct); } catch (PepperXException) { }
                        }

                        SdkSuites.Assert(await client.DeleteBackupAsync(backup.Id, ct), "deleted");
                        SdkSuites.Assert(await client.ReadBackupAsync(backup.Id, ct) == null, "gone");
                        SdkSuites.Assert(!await client.DeleteBackupAsync(backup.Id, ct), "second delete is false");
                    }, ct);
                }),

                SdkSuites.AdminCase(S, "RestartConfirmation", "Memory mode refuses a restart without confirmation (never restarts the node)", async ct =>
                {
                    if (Mode() != ServerModeEnum.Memory) return;
                    using (PepperXRestClient client = Rest())
                    {
                        await ExpectAsync<DataLossConfirmationRequiredException>(() => client.RestartAsync(false, ct), "restart");
                    }
                }),

                SdkSuites.AdminCase(S, "MemoryStatistics", "Memory statistics and top keys in Memory mode; Applicable false in Durable mode", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        if (Mode() == ServerModeEnum.Durable)
                        {
                            MemoryStatistics none = await client.MemoryStatisticsAsync(ct);
                            SdkSuites.Assert(!none.Applicable, "memory stats not applicable");
                            SdkSuites.AssertEqual("Durable", none.Mode, "memory stats mode");
                            TopKeysResponse noKeys = await client.TopKeysAsync(10, null, null, ct);
                            SdkSuites.Assert(!noKeys.Applicable && noKeys.Keys.Count == 0, "top keys not applicable");
                            await ExpectAsync<NotSupportedInModeException>(() => client.UpdateMemoryAsync(new MemoryUpdateRequest { EvictionSampleSize = 5 }, ct), "memory update in Durable mode");
                            StatisticsResponse durableStats = await client.StatisticsAsync(ct);
                            SdkSuites.Assert(durableStats.Snapshots != null && durableStats.Snapshots.Applicable, "snapshots applicable in Durable mode");
                            return;
                        }

                        string c = SdkSuites.NewContainerName();
                        try
                        {
                            await client.HashSetAsync(c, "big", new Dictionary<string, string> { { "a", new string('x', 4096) } }, ct);
                            MemoryStatistics memory = await client.MemoryStatisticsAsync(ct);
                            SdkSuites.Assert(memory.Applicable, "memory stats applicable");
                            SdkSuites.Assert(memory.MaxMemoryBytes > 0 && memory.UsedBytes > 0, "memory reported");
                            TopKeysResponse top = await client.TopKeysAsync(5, c, null, ct);
                            SdkSuites.Assert(top.Applicable, "top keys applicable");
                            SdkSuites.Assert(top.Keys.Exists(k => k.Key == "big" && k.Bytes >= 4096), "largest key listed with its bytes");
                            SdkSuites.Assert(top.Keys.Exists(k => k.Key == "big" && k.ContainerName == c && k.ValueType == ValueTypeEnum.Hash && k.MemberCount == 1), "entry fields");
                            SdkSuites.AssertEqual(0, (await client.TopKeysAsync(5, c, ValueTypeEnum.List, ct)).Keys.Count, "value type filter");
                            SdkSuites.Assert(memory.KeysByType.ContainsKey("Hash") && memory.LockStripes > 0 && memory.EvictionSampleSize > 0, "new memory fields");
                            SdkSuites.Assert(memory.Containers.Exists(u => u.Name == c && u.Keys == 1 && u.AccountedBytes > 0), "per-container usage");
                            StatisticsResponse stats = await client.StatisticsAsync(ct);
                            SdkSuites.Assert(stats.KeysByType.ContainsKey("Hash"), "stats keys by type");
                            SdkSuites.Assert(stats.Snapshots != null && !stats.Snapshots.Applicable, "snapshots not applicable in Memory mode");
                        }
                        finally
                        {
                            await client.DeleteContainerAsync(c, true, ct);
                        }
                    }
                }),

                SdkSuites.AdminCase(S, "MemoryUpdate", "A live memory policy change in Memory mode, restored afterwards", async ct =>
                {
                    if (Mode() != ServerModeEnum.Memory) return;
                    using (PepperXRestClient client = Rest())
                    {
                        MemoryStatistics before = await client.MemoryStatisticsAsync(ct);
                        try
                        {
                            MemoryStatistics after = await client.UpdateMemoryAsync(new MemoryUpdateRequest { EvictionPolicy = "allkeys-lru", EvictionSampleSize = 7 }, ct);
                            SdkSuites.AssertEqual("allkeys-lru", after.EvictionPolicy, "policy applied live");
                            SdkSuites.AssertEqual(7, after.EvictionSampleSize, "sample size applied live");
                            await ExpectAsync<PepperXException>(() => client.UpdateMemoryAsync(new MemoryUpdateRequest { EvictionSampleSize = 1000 }, ct), "out of range");
                        }
                        finally
                        {
                            await client.UpdateMemoryAsync(new MemoryUpdateRequest { EvictionPolicy = before.EvictionPolicy, EvictionSampleSize = before.EvictionSampleSize }, ct);
                        }
                    }
                }),

                SdkSuites.AdminCase(S, "Settings", "Settings blocks, AppliedLive, RestartRequired, and the mode-switch warning", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        ServerSettings settings = await client.ReadSettingsAsync(ct);
                        SdkSuites.AssertEqual(Mode(), settings.Mode, "mode");
                        SdkSuites.Assert(settings.Protocols.Exists(p => p.Name == "REST" && p.Port > 0), "protocols");
                        SdkSuites.Assert(settings.Memory.LockStripes > 0 && !String.IsNullOrEmpty(settings.Memory.EvictionPolicy), "Memory block");
                        SdkSuites.Assert(settings.StructuredValues.MaxRenderMembers > 0 && settings.StructuredValues.MaxStructuredWriteBytes > 0, "StructuredValues block");
                        SdkSuites.Assert(settings.RespDataTypes.MaxTransactionCommands > 0, "RespDataTypes block");
                        SdkSuites.AssertEqual(0, settings.AppliedLive.Count + settings.RestartRequired.Count + settings.Warnings.Count, "a read lists no changes");

                        int render = settings.StructuredValues.MaxRenderMembers;
                        int stripes = settings.Memory.LockStripes;
                        try
                        {
                            ServerSettings updated = await client.UpdateSettingsAsync(new SettingsUpdateRequest { MaxRenderMembers = render, MemoryLockStripes = stripes }, ct);
                            SdkSuites.Assert(updated.AppliedLive.Contains("Storage.MaxRenderMembers"), "applied live: " + String.Join(",", updated.AppliedLive));
                            SdkSuites.Assert(updated.RestartRequired.Contains("Storage.Memory.LockStripes"), "restart required: " + String.Join(",", updated.RestartRequired));
                            SdkSuites.AssertEqual(0, updated.Warnings.Count, "no warning without a mode switch");

                            ServerModeEnum other = Mode() == ServerModeEnum.Memory ? ServerModeEnum.Durable : ServerModeEnum.Memory;
                            ServerSettings switched = await client.UpdateSettingsAsync(new SettingsUpdateRequest { Mode = other }, ct);
                            SdkSuites.AssertEqual(other, switched.Mode, "next-start mode");
                            SdkSuites.Assert(switched.RestartRequired.Contains("Mode"), "mode waits for a restart");
                            SdkSuites.AssertEqual(1, switched.Warnings.Count, "data-loss warning");
                        }
                        finally
                        {
                            ServerSettings back = await client.UpdateSettingsAsync(new SettingsUpdateRequest { Mode = Mode() }, ct);
                            SdkSuites.AssertEqual(Mode(), back.Mode, "mode restored");
                            SdkSuites.AssertEqual(0, back.Warnings.Count, "no warning when the file returns to the running mode");
                        }

                        await ExpectAsync<PepperXException>(() => client.UpdateSettingsAsync(new SettingsUpdateRequest { MemoryEvictionPolicy = "sometimes" }, ct), "bad policy refused");
                    }
                }),

                SdkSuites.Case(S, "SearchWrappers", "Search index wrappers (FT.CREATE, FT.SEARCH, FT.AGGREGATE, FT._LIST, FT.INFO)", async ct =>
                {
                    await WithContainerAsync(async (client, c) =>
                    {
                        await client.HashSetAsync(c, "doc:1", new Dictionary<string, string> { { "name", "Ada" }, { "city", "London" } }, ct);
                        await client.ExecuteCommandAsync(c, null, "FT.CREATE", "idx", "ON", "HASH", "PREFIX", 1, "doc:", "SCHEMA", "name", "TEXT", "NOSTEM", "SORTABLE", "city", "TAG", "SEPARATOR", ";");
                        SdkSuites.Assert((await client.ListIndexesAsync(c, ct)).Contains("idx"), "index listed");
                        SdkSuites.Assert(!(await client.IndexInfoAsync(c, "idx", ct)).IsNull, "index info");

                        SearchIndexInfo info = await client.SearchIndexInfoAsync(c, "idx", ct);
                        SdkSuites.AssertEqual("idx", info.IndexName, "typed index name");
                        SdkSuites.AssertEqual("HASH", info.KeyType, "typed key type");
                        SdkSuites.AssertEqual("doc:", info.Prefixes[0], "typed prefix");
                        SdkSuites.AssertEqual(2, info.Attributes.Count, "typed attributes");
                        SdkSuites.Assert(info.Attribute("name")!.HasFlag("NOSTEM") && info.Attribute("name")!.Sortable, "value-less flags");
                        SdkSuites.AssertEqual(";", info.Attribute("city")!.Option("SEPARATOR"), "tag separator");
                        SdkSuites.Assert(info.NumDocs >= 0 && info.PercentIndexed >= 0, "statistics");

                        SearchIndexInfo? rest = await client.ReadIndexInfoAsync(c, "idx", ct);
                        SdkSuites.Assert(rest != null && rest.IndexName == "idx" && rest.Attributes.Count == 2, "REST index route");
                        SdkSuites.Assert(await client.ReadIndexInfoAsync(c, "missing", ct) == null, "missing index is null");
                        await ExpectAsync<CommandErrorException>(() => client.SearchIndexInfoAsync(c, "missing", ct), "missing index over FT.INFO");
                        await client.SearchIndexAsync(c, "idx", "@name:Ada");
                        await client.AggregateIndexAsync(c, "idx", "*", "GROUPBY", 1, "@city");
                    }, ct);
                })
            });
        }

        /// <summary>
        /// Live data-type tests over WebSockets.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor WebsocketDataTypeSuite()
        {
            const string S = "SdkWebsocketDataTypes";
            return new TestSuiteDescriptor(S, "SDK: WebSocket data types, commands, transactions, backups, events", new List<TestCaseDescriptor>
            {
                SdkSuites.Case(S, "ValuesAndMode", "Typed values with paging, string reads, and mode over WebSockets", async ct =>
                {
                    await WithWebsocketAsync(async (ws, c) =>
                    {
                        if (SdkSuites.NodeAdminSkipReason == null)
                        {
                            // The node's own health fields; PepperX.Warden answers health itself.
                            HealthInfo health = await ws.HealthInfoAsync(ct);
                            SdkSuites.AssertEqual(Mode(), health.Mode, "mode");
                        }

                        Dictionary<string, string> fields = new Dictionary<string, string>();
                        for (int i = 0; i < 12; i++) fields["f" + i.ToString("D2")] = "v" + i;
                        ObjectWriteResponse w = await ws.WriteValueAsync(c, "h", new HashValue(fields), null, ct);
                        SdkSuites.AssertEqual(12L, w.MemberCount, "written");

                        ValueReadResult page = (await ws.ReadValueAsync(c, "h", 2, 5, ct))!;
                        SdkSuites.AssertEqual(12L, page.MemberCount, "total");
                        SdkSuites.AssertEqual(5, page.As<HashValue>().Fields.Count, "page");
                        SdkSuites.Assert(page.Version > 0, "version");

                        int total = 0;
                        await foreach (ValueReadResult p in ws.ReadValuePagesAsync(c, "h", 5, ct)) total += p.As<HashValue>().Fields.Count;
                        SdkSuites.AssertEqual(12, total, "paged");

                        await ws.WriteObjectAsync(c, "s", Encoding.UTF8.GetBytes("hi"), null, ct);
                        ValueReadResult s = (await ws.ReadValueAsync(c, "s", null, null, ct))!;
                        SdkSuites.AssertEqual("hi", Encoding.UTF8.GetString(s.Data!), "string");
                        SdkSuites.Assert(await ws.ReadValueAsync(c, "missing", null, null, ct) == null, "missing");
                    }, ct);
                }),

                SdkSuites.Case(S, "CommandsAndTransactions", "Commands, wrappers, errors, and transactions over WebSockets", async ct =>
                {
                    await WithWebsocketAsync(async (ws, c) =>
                    {
                        await FamilyWrappersAsync(ws, c, ct);
                        await TransactionsAsync(ws, c + "t", ct);
                        await ExpectAsync<CommandNotAllowedException>(() => ws.ExecuteCommandAsync(c, new CommandRequest("l", "BLPOP", 0), ct), "blocking");
                        await ExpectAsync<CommandErrorException>(() => ws.ListPushAsync(c, "lb", new[] { "x" }, false, ct).ContinueWith(t => ws.HashGetAsync(c, "lb", "f", ct)).Unwrap(), "wrongtype");
                    }, ct, extraContainer: true);
                }),

                SdkSuites.Case(S, "ModifiedEvents", "A command that changes a value in place raises a Modified event with its type and command", async ct =>
                {
                    await WithWebsocketAsync(async (ws, c) =>
                    {
                        List<ObjectEventNotification> received = new List<ObjectEventNotification>();
                        object gate = new object();
                        ws.NotificationReceived += (sender, n) => { lock (gate) received.Add(n); };

                        await ws.HashSetAsync(c, "h", new Dictionary<string, string> { { "a", "1" } }, ct);
                        await ws.SubscribeAsync(new ObjectEventFilter { Containers = new List<string> { c } }, ct);
                        await ws.HashSetAsync(c, "h", new Dictionary<string, string> { { "b", "2" } }, ct);
                        await SdkSuites.WaitUntilAsync(() => { lock (gate) return received.Exists(n => n.Event.EventType == ObjectEventTypeEnum.Modified); }, TimeSpan.FromSeconds(10), "a Modified event", ct);

                        ObjectEventNotification modified;
                        lock (gate) modified = received.Find(n => n.Event.EventType == ObjectEventTypeEnum.Modified)!;
                        SdkSuites.AssertEqual(ValueTypeEnum.Hash, modified.Event.ValueType, "event value type");
                        AssertEqualText("hset", modified.Event.Command?.ToLowerInvariant(), "event command");
                        SdkSuites.AssertEqual("h", modified.Event.Key, "event key");
                        await ws.UnsubscribeAsync(null, ct);
                    }, ct);
                }),

                SdkSuites.Case(S, "Backups", "Backups over WebSockets: lifecycle in Durable mode, NotSupportedInMode in Memory mode", async ct =>
                {
                    await WithWebsocketAsync(async (ws, c) =>
                    {
                        await ws.HashSetAsync(c, "h", new Dictionary<string, string> { { "a", "1" } }, ct);
                        if (Mode() == ServerModeEnum.Memory)
                        {
                            await ExpectAsync<NotSupportedInModeException>(() => ws.CreateBackupAsync(new BackupCreateRequest { Container = c }, ct), "create");
                            return;
                        }

                        Backup backup = await ws.CreateBackupAsync(new BackupCreateRequest { Container = c }, ct);
                        SdkSuites.AssertEqual(BackupStateEnum.Completed, backup.State, "completed");
                        SdkSuites.AssertEqual(backup.Id, (await ws.ReadBackupAsync(backup.Id, ct))!.Id, "read");
                        SdkSuites.Assert((await ws.ListBackupsAsync(100, null, c, ct)).Objects.Exists(b => b.Id == backup.Id), "listed");
                        string target = c + "r";
                        try
                        {
                            BackupRestoreResult restored = await ws.RestoreBackupAsync(backup.Id, new BackupRestoreRequest { TargetContainer = target }, ct);
                            SdkSuites.AssertEqual(1L, restored.ObjectsRestored, "restored");
                        }
                        finally
                        {
                            using (PepperXRestClient rest = Rest())
                            {
                                try { await rest.DeleteContainerAsync(target, true, ct); } catch (PepperXException) { }
                            }
                        }
                        SdkSuites.Assert(await ws.DeleteBackupAsync(backup.Id, ct), "deleted");
                        SdkSuites.Assert(await ws.ReadBackupAsync(backup.Id, ct) == null, "gone");
                    }, ct);
                }),

                SdkSuites.AdminCase(S, "MemoryOperation", "The Memory operation in Memory mode; Applicable false in Durable mode", async ct =>
                {
                    await using (PepperXWebsocketClient ws = SdkSuites.Websocket())
                    {
                        await ws.ConnectAsync(ct);
                        MemoryStatistics memory = await ws.MemoryStatisticsAsync(ct);
                        if (Mode() == ServerModeEnum.Durable)
                        {
                            SdkSuites.Assert(!memory.Applicable, "memory not applicable");
                            return;
                        }
                        SdkSuites.Assert(memory.Applicable, "memory applicable");
                        SdkSuites.Assert(memory.MaxMemoryBytes > 0, "memory reported");
                    }
                }),

                SdkSuites.AdminCase(S, "MemoryTopKeysAndUpdate", "MemoryTopKeys and MemoryUpdate over WebSockets in both modes", async ct =>
                {
                    await WithWebsocketAsync(async (ws, c) =>
                    {
                        await ws.HashSetAsync(c, "big", new Dictionary<string, string> { { "a", new string('x', 2048) } }, ct);
                        TopKeysResponse top = await ws.TopKeysAsync(5, c, ValueTypeEnum.Hash, ct);
                        if (Mode() == ServerModeEnum.Durable)
                        {
                            SdkSuites.Assert(!top.Applicable && top.Keys.Count == 0, "top keys not applicable");
                            await ExpectAsync<NotSupportedInModeException>(() => ws.UpdateMemoryAsync(new MemoryUpdateRequest { EvictionSampleSize = 5 }, ct), "memory update refused");
                            return;
                        }

                        SdkSuites.Assert(top.Applicable && top.Keys.Exists(k => k.Key == "big" && k.Bytes >= 2048), "top keys");
                        SdkSuites.AssertEqual(0, (await ws.TopKeysAsync(5, c, ValueTypeEnum.Stream, ct)).Keys.Count, "value type filter");
                        MemoryStatistics before = await ws.MemoryStatisticsAsync(ct);
                        try
                        {
                            MemoryStatistics after = await ws.UpdateMemoryAsync(new MemoryUpdateRequest { ActiveExpirySampleSize = 25 }, ct);
                            SdkSuites.AssertEqual(25, after.ActiveExpirySampleSize, "applied live");
                        }
                        finally
                        {
                            await ws.UpdateMemoryAsync(new MemoryUpdateRequest { ActiveExpirySampleSize = before.ActiveExpirySampleSize }, ct);
                        }
                    }, ct);
                })
            });
        }

        #endregion

        #region Private-Methods

        private static async Task FamilyWrappersAsync(IPepperXCommandClient client, string c, CancellationToken ct)
        {
            SdkSuites.AssertEqual(5L, await client.IncrementAsync(c, "counter", 5, ct), "INCRBY");

            SdkSuites.AssertEqual(2L, await client.HashSetAsync(c, "session", new Dictionary<string, string> { { "user", "ada" }, { "visits", "1" } }, ct), "HSET");
            SdkSuites.AssertEqual(3L, await client.HashIncrementByAsync(c, "session", "visits", 2, ct), "HINCRBY");
            SdkSuites.AssertEqual("ada", await client.HashGetAsync(c, "session", "user", ct), "HGET");
            SdkSuites.AssertEqual(2, (await client.HashGetAllAsync(c, "session", ct)).Count, "HGETALL");
            SdkSuites.AssertEqual(1L, await client.HashDeleteAsync(c, "session", new[] { "user" }, ct), "HDEL");

            SdkSuites.AssertEqual(3L, await client.ListPushAsync(c, "jobs", new[] { "j1", "j2", "j3" }, false, ct), "RPUSH");
            SdkSuites.AssertEqual("j1", await client.ListPopAsync(c, "jobs", true, ct), "LPOP");
            SdkSuites.AssertEqual(2, (await client.ListRangeAsync(c, "jobs", 0, -1, ct)).Count, "LRANGE");
            SdkSuites.AssertEqual(2L, await client.ListLengthAsync(c, "jobs", ct), "LLEN");

            SdkSuites.AssertEqual(2L, await client.SetAddAsync(c, "tags", new[] { "red", "blue" }, ct), "SADD");
            SdkSuites.Assert(await client.SetIsMemberAsync(c, "tags", "red", ct), "SISMEMBER");
            SdkSuites.AssertEqual(1L, await client.SetRemoveAsync(c, "tags", new[] { "red" }, ct), "SREM");
            SdkSuites.AssertEqual("blue", (await client.SetMembersAsync(c, "tags", ct))[0], "SMEMBERS");

            await client.SortedSetAddAsync(c, "board", new Dictionary<string, double> { { "ada", 120 }, { "grace", 99.5 }, { "alan", 80 } }, ct);
            SdkSuites.AssertEqual(130.0, await client.SortedSetIncrementByAsync(c, "board", "ada", 10, ct), "ZINCRBY");
            List<SortedSetEntry> top = await client.SortedSetRangeAsync(c, "board", 0, 1, true, ct);
            SdkSuites.AssertEqual("ada", top[0].Member, "ZRANGE REV");
            SdkSuites.AssertEqual(130.0, top[0].Score, "score");
            SdkSuites.AssertEqual(99.5, await client.SortedSetScoreAsync(c, "board", "grace", ct), "ZSCORE");
            SdkSuites.AssertEqual(0L, await client.SortedSetRankAsync(c, "board", "ada", true, ct), "ZREVRANK");
            SdkSuites.Assert(await client.SortedSetScoreAsync(c, "board", "nobody", ct) == null, "missing score");

            string id = await client.StreamAddAsync(c, "events", new Dictionary<string, string> { { "type", "login" } }, "*", ct);
            SdkSuites.Assert(id.Contains('-'), "XADD id");
            await client.StreamCreateGroupAsync(c, "events", "workers", "0", true, ct);
            List<StreamEntry> delivered = await client.StreamReadGroupAsync(c, "events", "workers", "w1", 10, ">", ct);
            SdkSuites.AssertEqual(1, delivered.Count, "XREADGROUP");
            SdkSuites.AssertEqual("login", delivered[0].FieldMap()["type"], "entry fields");
            SdkSuites.AssertEqual(1L, await client.StreamAckAsync(c, "events", "workers", new[] { id }, ct), "XACK");
            SdkSuites.AssertEqual(0, (await client.StreamReadGroupAsync(c, "events", "workers", "w1", 10, ">", ct)).Count, "nothing new");
            SdkSuites.AssertEqual(1, (await client.StreamRangeAsync(c, "events", "-", "+", null, ct)).Count, "XRANGE");
            SdkSuites.AssertEqual(1L, await client.StreamLengthAsync(c, "events", ct), "XLEN");

            SdkSuites.Assert(await client.JsonSetAsync(c, "doc", new Dictionary<string, object> { { "name", "Ada" }, { "langs", new[] { "en" } } }, "$", ct), "JSON.SET");
            SdkSuites.AssertEqual("Ada", (await client.JsonGetAsync(c, "doc", null, ct))!["name"]!.GetValue<string>(), "JSON.GET");
            SdkSuites.AssertEqual("en", (await client.JsonGetAsync(c, "doc", "$.langs[0]", ct))![0]!.GetValue<string>(), "JSON.GET path");

            await client.BloomReserveAsync(c, "seen", 0.01, 1000, ct);
            SdkSuites.Assert(await client.BloomAddAsync(c, "seen", "x", ct), "BF.ADD");
            SdkSuites.Assert(await client.BloomExistsAsync(c, "seen", "x", ct), "BF.EXISTS");
            SdkSuites.Assert(!await client.BloomExistsAsync(c, "seen", "never-added", ct), "BF.EXISTS absent");

            await client.TimeSeriesCreateAsync(c, "temp", null, new Dictionary<string, string> { { "room", "lab" } }, ct);
            SdkSuites.AssertEqual(60000L, await client.TimeSeriesAddAsync(c, "temp", 20, 60000, ct), "TS.ADD");
            await client.TimeSeriesAddAsync(c, "temp", 22, 90000, ct);
            List<TimeSeriesSample> avg = await client.TimeSeriesRangeAsync(c, "temp", null, null, "avg", 60000, ct);
            SdkSuites.AssertEqual(1, avg.Count, "TS.RANGE AGGREGATION");
            SdkSuites.AssertEqual(21.0, avg[0].Value, "average");

            SdkSuites.Assert(await client.VectorAddAsync(c, "vec", "a", new float[] { 1, 0, 0 }, null, ct), "VADD");
            await client.VectorAddAsync(c, "vec", "b", new float[] { 0, 1, 0 }, null, ct);
            List<VectorMatch> byVector = await client.VectorSimilarAsync(c, "vec", new float[] { 1, 0.1f, 0 }, 2, ct);
            SdkSuites.AssertEqual("a", byVector[0].Element, "VSIM VALUES");
            List<VectorMatch> byElement = await client.VectorSimilarAsync(c, "vec", "a", 2, ct);
            SdkSuites.AssertEqual("a", byElement[0].Element, "VSIM ELE");
        }

        private static async Task TransactionsAsync(IPepperXCommandClient client, string c, CancellationToken ct)
        {
            await client.ExecuteCommandAsync(c, new CommandRequest("stock", "SET", 10), ct);
            ValueReadResult stock = (await client.ReadValueAsync(c, "stock", null, null, ct))!;

            TransactionRequest transfer = new TransactionRequest()
                .WatchKey("stock", stock.Version)
                .Add("stock", "DECRBY", 1)
                .Add("orders", "RPUSH", "order-1");
            TransactionResult committed = await client.ExecuteTransactionAsync(c, transfer, ct);
            SdkSuites.Assert(committed.Executed, "committed");
            SdkSuites.AssertEqual(9L, committed.Replies![0].AsInteger(), "DECRBY reply");
            SdkSuites.AssertEqual(1L, committed.Replies[1].AsInteger(), "RPUSH reply");

            TransactionResult aborted = await client.ExecuteTransactionAsync(c, transfer, ct);
            SdkSuites.Assert(!aborted.Executed, "stale version aborts");
            SdkSuites.Assert(aborted.Replies == null, "no replies");

            TransactionResult fresh = await client.ExecuteTransactionAsync(c, new TransactionRequest().WatchKey("never-existed", 0).Add("never-existed", "SET", "x"), ct);
            SdkSuites.Assert(fresh.Executed, "version 0 watches a missing key");

            TransactionResult mixed = await client.ExecuteTransactionAsync(c, new TransactionRequest()
                .Add("n", "INCRBY", 5)
                .Add("n", "LPUSH", "x")
                .Add("n", "GET"), ct);
            SdkSuites.Assert(mixed.Executed, "runs");
            SdkSuites.Assert(mixed.Replies![1].IsError, "runtime error in place");
            SdkSuites.AssertEqual("5", mixed.Replies[2].AsString(), "later commands still ran");

            await ExpectAsync<CommandErrorException>(() => client.ExecuteTransactionAsync(c, new TransactionRequest().Add("n", "INCR", 1, 2), ct), "EXECABORT");
        }

        private static TestCaseDescriptor Unit(string caseId, string displayName, Func<Task> body)
        {
            return new TestCaseDescriptor("SdkUnit", caseId, displayName, _ => body());
        }

        private static ServerModeEnum Mode()
        {
            if (_Mode.HasValue) return _Mode.Value;
            using (PepperXRestClient client = Rest())
            {
                _Mode = client.ServerModeAsync(CancellationToken.None).GetAwaiter().GetResult();
            }
            return _Mode.Value;
        }

        private static PepperXRestClient Rest()
        {
            return SdkSuites.Rest(TimeSpan.FromSeconds(60));
        }

        private static async Task WithContainerAsync(Func<PepperXRestClient, string, Task> body, CancellationToken ct)
        {
            using (PepperXRestClient client = Rest())
            {
                string container = SdkSuites.NewContainerName();
                await client.CreateContainerAsync(container, null, ct);
                try
                {
                    await body(client, container);
                }
                finally
                {
                    await client.DeleteContainerAsync(container, true, ct);
                }
            }
        }

        private static async Task WithWebsocketAsync(Func<PepperXWebsocketClient, string, Task> body, CancellationToken ct, bool extraContainer = false)
        {
            using (PepperXRestClient rest = Rest())
            {
                string container = SdkSuites.NewContainerName();
                await rest.CreateContainerAsync(container, null, ct);
                try
                {
                    await using (PepperXWebsocketClient ws = SdkSuites.Websocket())
                    {
                        await ws.ConnectAsync(ct);
                        await body(ws, container);
                    }
                }
                finally
                {
                    await rest.DeleteContainerAsync(container, true, ct);
                    if (extraContainer)
                    {
                        try { await rest.DeleteContainerAsync(container + "t", true, ct); } catch (PepperXException) { }
                    }
                }
            }
        }

        private static async Task ExpectAsync<TException>(Func<Task> action, string what) where TException : Exception
        {
            try
            {
                await action();
            }
            catch (TException)
            {
                return;
            }
            catch (Exception ex)
            {
                throw new Exception("Assertion failed: " + what + " raised " + ex.GetType().Name + " (" + ex.Message + "), expected " + typeof(TException).Name);
            }
            throw new Exception("Assertion failed: " + what + " did not raise " + typeof(TException).Name);
        }

        private static void AssertEqualText(string expected, string? actual, string message)
        {
            SdkSuites.AssertEqual(expected, actual ?? String.Empty, message);
        }

        private static CommandReply Reply(string json)
        {
            return CommandReply.FromResponse(Parse(json));
        }

        private static JsonElement Parse(string json)
        {
            using (JsonDocument doc = JsonDocument.Parse(json))
            {
                return doc.RootElement.Clone();
            }
        }

        #endregion
    }
}

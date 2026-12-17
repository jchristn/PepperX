"""Unit tests for the PepperX Python SDK models. These need no node.

The JSON fixtures are recorded from a live v0.2.0 node.
"""

from __future__ import annotations

import base64
import json
import math

import httpx
import pytest

from pepperx import (
    ApiError,
    Backup,
    BackupCreateRequest,
    BackupRestoreRequest,
    BackupRestoreResult,
    BackupState,
    BloomFilterValue,
    CommandError,
    CommandNotAllowedError,
    CommandReply,
    CommandRequest,
    CountMinSketchValue,
    CuckooFilterValue,
    DataLossConfirmationRequiredError,
    EnumerationQuery,
    HashValue,
    HealthInfo,
    InsufficientStorageError,
    InvalidValueEnvelopeError,
    JsonValue,
    ListValue,
    MemoryStatistics,
    MemoryUpdateRequest,
    NotSupportedInModeError,
    ObjectEvent,
    ObjectEventFilter,
    ObjectEventType,
    ObjectMetadata,
    ObjectWriteResult,
    PepperXClient,
    PepperXError,
    SearchIndexInfo,
    ServerMode,
    ServerSettings,
    SettingsUpdateRequest,
    SetValue,
    SortedSetEntry,
    SortedSetValue,
    Statistics,
    StreamValue,
    TDigestValue,
    TimeSeriesValue,
    TopKeysResponse,
    TopKValue,
    TransactionRequest,
    TransactionResult,
    TransactionWatch,
    ValueEnvelope,
    ValueType,
    VectorSetValue,
    __version__,
    create_error,
)

FIXTURES = {
    "Hash": '{"Type":"Hash","Encoding":"Utf8","Count":1,"Value":{"f":"v"},'
    '"FieldExpiresUtc":{"f":"2026-12-06T11:17:30.658Z"}}',
    "List": '{"Type":"List","Encoding":"Utf8","Count":3,"Value":["job-1","job-2","job-3"]}',
    "Set": '{"Type":"Set","Encoding":"Base64","Count":2,"Value":["YQ==","/w=="]}',
    "SortedSet": '{"Type":"SortedSet","Encoding":"Utf8","Count":3,"Value":[{"Member":"low","Score":"-inf"},'
    '{"Member":"grace","Score":99.5},{"Member":"ada","Score":120}]}',
    "Stream": '{"Type":"Stream","Encoding":"Utf8","Count":1,"LastId":"1796555750319-0",'
    '"Value":[{"Id":"1796555750319-0",'
    '"Fields":["job","1"]}],"Groups":[{"Name":"g","LastDeliveredId":"1796555750319-0","EntriesRead":1,'
    '"Consumers":["w1"],"Pending":1}]}',
    "Json": '{"Type":"Json","Value":{"name":"Ada","langs":["en","fr"],"age":36}}',
    "BloomFilter": '{"Type":"BloomFilter","Encoding":"Base64","Count":1,"Parameters":{"Options":5,"Growth":2},'
    '"Counters":{"Size":1,"Links":[{"Bytes":144,"Bits":1152}]},"Info":{"Capacity":100,"Size":240,'
    '"Number of filters":1,"Number of items inserted":1,"Expansion rate":2},"Header":"AQAAAA==","Value":"AAAA"}',
    "CuckooFilter": '{"Type":"CuckooFilter","Encoding":"Base64","Count":1,"Parameters":{"NumBuckets":512,'
    '"BucketSize":2,"MaxIterations":20,"Expansion":1},"Counters":{"NumItems":1,"NumDeletes":0,"NumFilters":1},'
    '"Info":{"Size":1080},"Header":"AQAAAA==","Value":"AAAA"}',
    "CountMinSketch": '{"Type":"CountMinSketch","Encoding":"Base64","Count":0,"Parameters":{"Width":10,"Depth":3,'
    '"CellSize":4},"Counters":{"Count":0},"Info":{"width":10,"depth":3,"count":0},"Value":"AAAA"}',
    "TopK": '{"Type":"TopK","Encoding":"Base64","Count":0,"Parameters":{"K":3,"Width":8,"Depth":7,"Decay":0.9},'
    '"Counters":{"HeapBytes":36},"Info":{"k":3},"Value":"AAAA"}',
    "TDigest": '{"Type":"TDigest","Encoding":"Base64","Count":0,"Parameters":{"Compression":100,"Capacity":610},'
    '"Counters":{"Min":1.7976931348623157E+308},"Info":{"Compression":100},"Value":"AAAA"}',
    "TimeSeries": '{"Type":"TimeSeries","Retention":60000,"ChunkSize":4096,"ChunkEncoding":"Compressed",'
    '"DuplicatePolicy":null,"IgnoreMaxTimeDiff":0,"IgnoreMaxValDiff":0,"Labels":{"sensor":"t1"},"SourceKey":null,'
    '"Rules":[{"DestinationKey":"t2","Aggregation":"AVG","BucketDuration":60000,"AlignTimestamp":0,"State":"AA=="}],'
    '"Count":1,"Value":[[1796555750454,21.5]]}',
    "VectorSet": '{"Type":"VectorSet","Encoding":"Utf8","Count":2,"Dimensions":3,"Quantization":"Q8","M":16,'
    '"Value":[{"Element":"a","Vector":[1,0,0],"Attributes":{"year":1999}},{"Element":"b","Vector":[0,1,0]}]}',
}

CLASSES = {
    "Hash": HashValue,
    "List": ListValue,
    "Set": SetValue,
    "SortedSet": SortedSetValue,
    "Stream": StreamValue,
    "Json": JsonValue,
    "BloomFilter": BloomFilterValue,
    "CuckooFilter": CuckooFilterValue,
    "CountMinSketch": CountMinSketchValue,
    "TopK": TopKValue,
    "TDigest": TDigestValue,
    "TimeSeries": TimeSeriesValue,
    "VectorSet": VectorSetValue,
}


def test_version() -> None:
    """The package reports version 0.3.0."""
    assert __version__ == "0.3.0"


@pytest.mark.parametrize("type_name", sorted(FIXTURES))
def test_envelope_parses_to_typed_class(type_name: str) -> None:
    """Every envelope type parses into its typed subclass and serializes back with the same type."""
    envelope = ValueEnvelope.parse(FIXTURES[type_name])
    assert isinstance(envelope, CLASSES[type_name])
    assert envelope.type == ValueType(type_name)
    wire = envelope.to_wire()
    assert wire["Type"] == type_name
    again = ValueEnvelope.parse(json.dumps(wire))
    assert type(again) is type(envelope)


def test_core_envelope_fields() -> None:
    """Core envelopes expose typed members."""
    hash_value = ValueEnvelope.parse(FIXTURES["Hash"])
    assert isinstance(hash_value, HashValue)
    assert hash_value.fields == {"f": "v"}
    assert hash_value.field_expires_utc["f"].year == 2026
    assert "FieldExpiresUtc" in hash_value.to_wire()

    set_value = ValueEnvelope.parse(FIXTURES["Set"])
    assert isinstance(set_value, SetValue)
    assert set_value.is_base64
    assert [set_value.to_bytes(m) for m in set_value.members] == [b"a", b"\xff"]

    zset = ValueEnvelope.parse(FIXTURES["SortedSet"])
    assert isinstance(zset, SortedSetValue)
    assert zset.entries[0] == SortedSetEntry("low", -math.inf)
    assert zset.entries[2].score == 120
    assert zset.to_wire()["Value"][0]["Score"] == "-inf"

    stream = ValueEnvelope.parse(FIXTURES["Stream"])
    assert isinstance(stream, StreamValue)
    assert stream.last_id == "1796555750319-0"
    assert stream.entries[0].field_map() == {"job": "1"}
    assert stream.groups[0].consumers == ["w1"] and stream.groups[0].pending == 1
    assert stream.to_wire()["Groups"][0] == {"Name": "g", "LastDeliveredId": "1796555750319-0", "EntriesRead": 1}

    doc = ValueEnvelope.parse(FIXTURES["Json"])
    assert isinstance(doc, JsonValue)
    assert doc.document["langs"] == ["en", "fr"]


def test_redis8_envelope_fields() -> None:
    """Time series, vector sets, and sketches expose their settings."""
    series = ValueEnvelope.parse(FIXTURES["TimeSeries"])
    assert isinstance(series, TimeSeriesValue)
    assert series.retention == 60000 and series.labels == {"sensor": "t1"}
    assert series.rules[0].destination_key == "t2" and series.rules[0].state == "AA=="
    assert series.samples[0].timestamp == 1796555750454 and series.samples[0].value == 21.5
    wire = series.to_wire()
    assert wire["Value"] == [[1796555750454, 21.5]] and "DuplicatePolicy" not in wire

    vectors = ValueEnvelope.parse(FIXTURES["VectorSet"])
    assert isinstance(vectors, VectorSetValue)
    assert vectors.dimensions == 3 and vectors.quantization == "Q8"
    assert vectors.elements[0].attributes == {"year": 1999} and vectors.elements[1].attributes is None
    assert "Attributes" not in vectors.to_wire()["Value"][1]

    bloom = ValueEnvelope.parse(FIXTURES["BloomFilter"])
    assert isinstance(bloom, BloomFilterValue)
    assert bloom.capacity == 100 and bloom.items_inserted == 1 and bloom.header == "AQAAAA=="
    assert bloom.to_wire() == json.loads(FIXTURES["BloomFilter"])

    cuckoo = ValueEnvelope.parse(FIXTURES["CuckooFilter"])
    assert isinstance(cuckoo, CuckooFilterValue) and cuckoo.items_inserted == 1
    cms = ValueEnvelope.parse(FIXTURES["CountMinSketch"])
    assert isinstance(cms, CountMinSketchValue) and cms.width == 10 and cms.depth == 3
    topk = ValueEnvelope.parse(FIXTURES["TopK"])
    assert isinstance(topk, TopKValue) and topk.k == 3 and topk.decay == 0.9
    tdigest = ValueEnvelope.parse(FIXTURES["TDigest"])
    assert isinstance(tdigest, TDigestValue) and tdigest.compression == 100


def test_envelope_built_from_scratch() -> None:
    """Envelopes built in code produce the wire shape the server accepts."""
    assert ListValue(items=["a", "b"]).to_wire() == {"Type": "List", "Value": ["a", "b"]}
    assert HashValue(fields={"a": "1"}).to_wire() == {"Type": "Hash", "Value": {"a": "1"}}
    zset = SortedSetValue(entries=[SortedSetEntry("top", math.inf), SortedSetEntry("x", 1.5)])
    assert zset.to_wire()["Value"] == [{"Member": "top", "Score": "inf"}, {"Member": "x", "Score": 1.5}]
    assert SetValue(encoding="Base64", members=["/w=="]).to_wire()["Encoding"] == "Base64"


def test_unknown_envelope_type() -> None:
    """An unknown envelope type is rejected."""
    with pytest.raises(ValueError):
        ValueEnvelope.parse('{"Type":"Nope","Value":[]}')


def test_command_reply_helpers() -> None:
    """Reply helpers convert every reply kind."""
    assert CommandReply(43).as_integer() == 43
    assert CommandReply("42").as_integer() == 42
    assert CommandReply(None).is_null and CommandReply(None).as_string() is None
    assert CommandReply("inf").as_double() == math.inf
    assert CommandReply("-inf").as_double() == -math.inf
    assert math.isnan(CommandReply("nan").as_double() or 0.0)
    assert CommandReply(99.5).as_double() == 99.5
    assert CommandReply(True).as_boolean() is True and CommandReply(0).as_boolean() is False
    assert CommandReply(1).as_string() == "1"
    encoded = CommandReply(["/w==", "YQ=="], "Base64")
    assert [item.as_bytes() for item in encoded.as_array()] == [b"\xff", b"a"]
    assert encoded.as_array()[1].as_string() == "a"
    assert {k: v.as_string() for k, v in CommandReply({"name": "Ada"}).as_map().items()} == {"name": "Ada"}
    pairs = CommandReply([["grace", 99.5], ["ada", 120]]).as_map()
    assert pairs["ada"].as_double() == 120
    flat = CommandReply(["a", "1", "b", "2"]).as_map()
    assert flat["b"].as_integer() == 2
    keyed = CommandReply({"YQ==": "Yg=="}, "Base64").as_map()
    assert keyed["a"].as_string() == "b"
    error = CommandReply({"Error": "WRONGTYPE Operation against a key holding the wrong kind of value"})
    assert error.is_error and (error.error_message or "").startswith("WRONGTYPE")
    assert not CommandReply({"Error": "x", "Other": 1}).is_error


def test_command_and_transaction_wire() -> None:
    """Command and transaction requests serialize to the server's shape; results parse."""
    request = CommandRequest("HINCRBY", ["visits", 1], key="k")
    assert request.to_wire() == {"Command": "HINCRBY", "Arguments": ["visits", 1], "Key": "k"}
    assert CommandRequest("SET", ["/w=="], argument_encoding="Base64").to_wire()["ArgumentEncoding"] == "Base64"
    transaction = TransactionRequest(commands=[request], watch=[TransactionWatch("k", 17)])
    assert transaction.to_wire()["Watch"] == [{"Key": "k", "Version": 17}]

    committed = TransactionResult.from_wire(json.loads('{"Executed":true,"Replies":[5,{"Error":"WRONGTYPE x"},"5"]}'))
    assert committed.executed and committed.replies is not None
    assert committed.replies[0].as_integer() == 5 and committed.replies[1].is_error
    aborted = TransactionResult.from_wire({"Executed": False, "Replies": None})
    assert not aborted.executed and aborted.replies is None


@pytest.mark.parametrize(
    "error_type, cls",
    [
        (ApiError.INSUFFICIENT_STORAGE, InsufficientStorageError),
        (ApiError.NOT_SUPPORTED_IN_MODE, NotSupportedInModeError),
        (ApiError.DATA_LOSS_CONFIRMATION_REQUIRED, DataLossConfirmationRequiredError),
        (ApiError.INVALID_VALUE_ENVELOPE, InvalidValueEnvelopeError),
        (ApiError.COMMAND_ERROR, CommandError),
        (ApiError.COMMAND_NOT_ALLOWED, CommandNotAllowedError),
        (ApiError.NOT_FOUND, PepperXError),
    ],
)
def test_error_factory(error_type: ApiError, cls: type) -> None:
    """The factory picks the subclass for each classification, and every subclass is a PepperXError."""
    error = create_error(error_type, 400, "message")
    assert type(error) is cls
    assert isinstance(error, PepperXError)


def test_error_details() -> None:
    """Envelope errors carry the JSON path; command errors carry the Redis text."""
    message = 'Score must be a number, or the string "inf" or "-inf". (at $.Value[0].Score)'
    error = create_error(ApiError.INVALID_VALUE_ENVELOPE, 400, message)
    assert isinstance(error, InvalidValueEnvelopeError) and error.json_path == "$.Value[0].Score"
    assert InvalidValueEnvelopeError(ApiError.INVALID_VALUE_ENVELOPE, 400, "no path").json_path is None
    redis = create_error(ApiError.COMMAND_ERROR, 400, "WRONGTYPE Operation against a key")
    assert isinstance(redis, CommandError) and redis.redis_message == "WRONGTYPE Operation against a key"
    assert ApiError.parse("SomethingNew") == ApiError.INTERNAL_ERROR


def test_rest_error_mapping() -> None:
    """The REST client raises the typed subclass from a recorded 409 and 507 body."""

    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1.0/admin/restart":
            message = "Repeat with ?confirmDataLoss=true"
            body = {"Error": "DataLossConfirmationRequired", "Message": message, "StatusCode": 409}
            return httpx.Response(409, json=body)
        if request.url.path == "/v1.0/backups":
            return httpx.Response(409, json={"Error": "NotSupportedInMode", "Message": "Memory", "StatusCode": 409})
        return httpx.Response(507, json={"Error": "InsufficientStorage", "Message": "OOM", "StatusCode": 507})

    client = PepperXClient("http://test")
    client._http = httpx.Client(base_url="http://test", transport=httpx.MockTransport(handler))
    with pytest.raises(DataLossConfirmationRequiredError) as restart:
        client.restart()
    assert restart.value.status_code == 409
    with pytest.raises(NotSupportedInModeError):
        client.create_backup()
    with pytest.raises(InsufficientStorageError) as oom:
        client.execute_command("c", "k", "SET", "v")
    assert oom.value.status_code == 507
    client.close()


def test_metadata_and_results_parse() -> None:
    """Metadata, write results, events, statistics, and health carry the v0.2.0 fields."""
    metadata = ObjectMetadata.from_wire(
        json.loads(
            '{"Key":"h","ExtentId":"ext_1","ContainerId":"ctr_1","ContainerName":"probe","SizeBytes":15,"Sha256":"",'
            '"Labels":[],"Tags":{},"HasMetadataObject":false,"ValueType":"Hash","Version":2,"MemberCount":2,'
            '"MemberBytes":15,"EncodingHint":"geo","CreatedUtc":"2026-12-06T11:11:53.789890Z"}'
        )
    )
    assert metadata.value_type == ValueType.HASH and metadata.version == 2
    assert metadata.member_count == 2 and metadata.member_bytes == 15 and metadata.encoding_hint == "geo"

    written = ObjectWriteResult.from_wire({"ValueType": "Set", "Version": 0, "MemberCount": 0, "Deleted": True})
    assert written.value_type == ValueType.SET and written.deleted

    event = ObjectEvent.from_wire(
        {"EventType": "Modified", "ValueType": "Hash", "Command": "hset", "Version": 2, "Key": "h"}
    )
    assert event.event_type == ObjectEventType.MODIFIED and event.command == "hset" and event.version == 2
    assert ObjectEvent.from_wire({"EventType": "SomethingNew"}).event_type == "SomethingNew"

    stats = Statistics.from_wire(
        {
            "Mode": "Memory",
            "Memory": {"MaxMemoryBytes": 100, "UsedBytes": 10, "BytesByType": {"String": 10}, "EvictionPolicy": "lru"},
            "Backups": {"Applicable": False},
        }
    )
    assert stats.mode == ServerMode.MEMORY
    assert isinstance(stats.memory, MemoryStatistics) and stats.memory.bytes_by_type == {"String": 10}
    assert stats.backups is not None and not stats.backups.applicable

    health = HealthInfo.from_wire({"Status": "Healthy", "Product": "PepperX", "Version": "0.3.0", "Mode": "Durable"})
    assert health.mode == ServerMode.DURABLE

    top = TopKeysResponse.from_wire({"Keys": [{"Container": "c", "Key": "k", "ValueType": "List", "SizeBytes": 9}]})
    assert top.keys[0].container_name == "c" and top.keys[0].bytes == 9 and top.keys[0].value_type == ValueType.LIST
    assert TopKeysResponse.from_wire([{"ContainerName": "c", "Key": "k", "Bytes": 3}]).keys[0].bytes == 3

    assert EnumerationQuery(value_types=[ValueType.HASH]).to_wire()["ValueTypes"] == ["Hash"]
    assert ObjectEventFilter(value_types=[ValueType.STREAM]).to_wire() == {"ValueTypes": ["Stream"]}


def test_backup_models() -> None:
    """Backup records, requests, and restore results round-trip."""
    backup = Backup.from_wire(
        json.loads(
            '{"Id":"bkp_1","Name":"b1","Scope":"Container","ContainerId":"ctr_1","ContainerName":"probe2",'
            '"State":"Completed","NodeId":"nod_1","CreatedUtc":"2026-12-06T11:12:13.376097Z",'
            '"CompletedUtc":"2026-12-06T11:12:13.405271Z","ObjectCount":3,"TotalBytes":11,"ExtentCount":3,'
            '"PlannedObjects":3,"ProcessedObjects":3,"Progress":100,"ExportLocation":".backups/bkp_1.json",'
            '"LastUpdateUtc":"2026-12-06T11:12:13.405271Z"}'
        )
    )
    assert backup.state == BackupState.COMPLETED and backup.progress == 100 and backup.scope == "Container"
    assert BackupCreateRequest(name="n", container="c").to_wire() == {"Name": "n", "Container": "c"}
    assert BackupRestoreRequest(target_container="t").to_wire() == {"ClearTarget": False, "TargetContainer": "t"}
    restored = BackupRestoreResult.from_wire({"BackupId": "bkp_1", "ObjectsRestored": 3, "Containers": ["t"]})
    assert restored.objects_restored == 3 and restored.containers == ["t"]


def test_base64_helper() -> None:
    """Base64 envelopes decode their strings to bytes."""
    envelope = ListValue(encoding="Base64", items=[base64.b64encode(b"\x00\x01").decode()])
    assert envelope.to_bytes(envelope.items[0]) == b"\x00\x01"


def test_memory_routes_report_applicable() -> None:
    """A Durable node answers the memory routes with 200 and Applicable false; a Memory node with data."""
    state = {"durable": True}

    def handler(request: httpx.Request) -> httpx.Response:
        durable = state["durable"]
        if request.url.path == "/v1.0/admin/memory":
            if durable:
                return httpx.Response(200, json={"Applicable": False, "Mode": "Durable", "MaxMemoryBytes": 0})
            body = {"Applicable": True, "Mode": "Memory", "MaxMemoryBytes": 1048576, "UsedBytes": 4200}
            return httpx.Response(200, json=body)
        if request.url.path == "/v1.0/admin/memory/top-keys":
            if durable:
                return httpx.Response(200, json={"Applicable": False, "Mode": "Durable", "KeysScanned": 0, "Keys": []})
            key = {
                "Container": "c",
                "Key": "big",
                "ValueType": "Hash",
                "AccountedBytes": 4300,
                "MemberCount": 1,
                "ExpiresUtc": "2026-12-06T10:00:00Z",
                "IdleSeconds": 3,
            }
            return httpx.Response(200, json={"Applicable": True, "Mode": "Memory", "KeysScanned": 7, "Keys": [key]})
        return httpx.Response(404, json={"Error": "NotFound", "Message": "no route", "StatusCode": 404})

    client = PepperXClient("http://test")
    client._http = httpx.Client(base_url="http://test", transport=httpx.MockTransport(handler))
    stats = client.memory_statistics()
    assert not stats.applicable and stats.mode == "Durable" and stats.max_memory_bytes == 0
    top = client.top_keys(count=10)
    assert not top.applicable and top.keys == [] and top.mode == "Durable"

    state["durable"] = False
    stats = client.memory_statistics()
    assert stats.applicable and stats.max_memory_bytes == 1048576
    top = client.top_keys(count=10)
    assert top.applicable and top.keys_scanned == 7
    entry = top.keys[0]
    assert entry.bytes == 4300 and entry.idle_seconds == 3 and entry.value_type == ValueType.HASH
    assert entry.expires_utc is not None and entry.expires_utc.hour == 10
    client.close()

    assert MemoryStatistics.from_wire({"UsedBytes": 1}).applicable
    assert TopKeysResponse.from_wire([]).applicable


# FT.INFO as PepperX sends it over /command and the REST index route: a map, attributes as flat
# arrays with value-less flags, doubles as text.
FT_INFO_MAP = {
    "index_name": "idx",
    "index_options": [],
    "index_definition": {
        "key_type": "HASH", "prefixes": ["doc:", "other:"], "default_score": "1", "indexes_all": "false"
    },
    "attributes": [
        ["identifier", "name", "attribute", "name", "type", "TEXT", "WEIGHT", "2", "NOSTEM", "SORTABLE"],
        ["identifier", "city", "attribute", "city", "type", "TAG", "SEPARATOR", ";", "CASESENSITIVE"],
        ["identifier", "n", "attribute", "n", "type", "NUMERIC", "SORTABLE"],
        ["identifier", "v", "attribute", "v", "type", "VECTOR", "algorithm", "FLAT", "data_type", "FLOAT32", "dim", 2,
         "distance_metric", "COSINE"],
    ],
    "num_docs": 3,
    "max_doc_id": 4,
    "num_terms": 7,
    "num_records": 12,
    "hash_indexing_failures": 1,
    "total_indexing_time": "0.7619",
    "indexing": 1,
    "percent_indexed": "0.5",
    "number_of_uses": 9,
    "total_index_memory_sz_mb": "0.25",
    "gc_stats": {"bytes_collected": "0"},
}  # fmt: skip


def test_search_index_info_from_map() -> None:
    """FT.INFO parses from the map PepperX sends, with flat attributes and text numbers."""
    info = SearchIndexInfo.from_reply(CommandReply.from_wire({"Reply": FT_INFO_MAP}))
    assert (info.index_name, info.key_type, info.default_score) == ("idx", "HASH", 1.0)
    assert info.prefixes == ["doc:", "other:"]
    assert len(info.attributes) == 4
    name = info.attributes[0]
    assert (name.identifier, name.attribute, name.type) == ("name", "name", "TEXT")
    assert name.option("weight") == "2" and name.flags == ["NOSTEM", "SORTABLE"] and name.sortable
    city = info.attribute("city")
    assert city is not None and city.has_flag("casesensitive") and city.option("SEPARATOR") == ";"
    numeric = info.attribute("n")
    assert numeric is not None and numeric.sortable and numeric.options == {}
    vector = info.attribute("v")
    assert vector is not None and vector.option("dim") == "2" and vector.option("distance_metric") == "COSINE"
    assert vector.flags == []
    assert (info.num_docs, info.max_doc_id, info.num_terms, info.num_records) == (3, 4, 7, 12)
    assert info.indexing and info.percent_indexed == 0.5 and info.hash_indexing_failures == 1
    assert info.total_indexing_time_ms == 0.7619 and info.total_index_memory_mb == 0.25 and info.number_of_uses == 9
    assert "gc_stats" in info.fields
    assert SearchIndexInfo.from_reply(FT_INFO_MAP).index_name == "idx"  # the REST route's body


def test_search_index_info_from_resp2_and_resp3_shapes() -> None:
    """FT.INFO parses from Redis's RESP2 flat array and RESP3 attribute maps."""
    flat = SearchIndexInfo.from_reply(
        CommandReply(
            [
                "index_name", "idx", "index_options", ["NOOFFSETS"],
                "index_definition", ["key_type", "JSON", "prefixes", [""], "filter", "@n>1",
                                     "default_language", "german", "default_score", "0.5"],
                "attributes", [
                    ["identifier", "$.title", "attribute", "title", "type", "TEXT",
                     "WEIGHT", "1", "SORTABLE", "NOSTEM"],
                    ["identifier", "$.n", "attribute", "n", "type", "NUMERIC", "SORTABLE", "UNF"],
                ],
                "num_docs", "5", "indexing", "0", "percent_indexed", "1",
            ]
        )
    )  # fmt: skip
    assert (flat.index_name, flat.key_type, flat.index_options, flat.prefixes) == ("idx", "JSON", ["NOOFFSETS"], [""])
    assert (flat.filter, flat.default_language, flat.default_score) == ("@n>1", "german", 0.5)
    title = flat.attribute("$.title")
    assert title is not None and title.attribute == "title" and title.has_flag("SORTABLE") and title.has_flag("NOSTEM")
    numeric = flat.attribute("n")
    assert numeric is not None and numeric.flags == ["SORTABLE", "UNF"]
    assert flat.num_docs == 5 and not flat.indexing and flat.percent_indexed == 1.0

    resp3 = SearchIndexInfo.from_reply(
        {
            "index_name": "idx",
            "index_definition": {"key_type": "HASH", "prefixes": ["doc:"], "default_score": 1},
            "attributes": [
                {
                    "identifier": "name",
                    "attribute": "name",
                    "type": "TEXT",
                    "WEIGHT": 2,
                    "flags": ["SORTABLE", "NOSTEM"],
                },
                {"identifier": "v", "attribute": "v", "type": "VECTOR", "dim": 2, "flags": []},
            ],
            "num_docs": 1,
            "indexing": 0,
            "percent_indexed": 1.0,
        }
    )
    assert resp3.attributes[0].sortable and resp3.attributes[0].has_flag("NOSTEM")
    assert resp3.attributes[0].option("WEIGHT") == "2"
    assert resp3.attributes[1].option("dim") == "2" and resp3.attributes[1].flags == []
    assert resp3.num_docs == 1 and resp3.percent_indexed == 1.0


def test_read_index_info_route() -> None:
    """The REST index route parses to SearchIndexInfo; 404 is None."""

    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1.0/containers/c/indexes/idx":
            return httpx.Response(200, json=FT_INFO_MAP)
        return httpx.Response(404, json={"Error": "NotFound", "Message": "Index 'x' was not found.", "StatusCode": 404})

    client = PepperXClient("http://test")
    client._http = httpx.Client(base_url="http://test", transport=httpx.MockTransport(handler))
    info = client.read_index_info("c", "idx")
    assert info is not None and info.index_name == "idx" and len(info.attributes) == 4
    assert client.read_index_info("c", "missing") is None
    client.close()


def test_settings_models() -> None:
    """Settings blocks parse from the wire and an update sends only the fields that are set."""
    settings = ServerSettings.from_wire(
        {
            "Protocols": [{"Name": "REST", "Enabled": True, "Hostname": "*", "Port": 8000, "Scheme": "http"}],
            "Mode": "Memory",
            "Memory": {"MaxMemoryBytes": 0, "EvictionPolicy": "allkeys-lru", "LockStripes": 1024},
            "StructuredValues": {"MaxRenderMembers": 500, "VectorExactScanThreshold": 7},
            "RespDataTypes": {"NotifyKeyspaceEvents": "KEA", "StreamNodeMaxEntries": 0},
            "AppliedLive": ["Storage.Memory.EvictionPolicy"],
            "RestartRequired": ["Storage.Memory.LockStripes"],
            "Warnings": [],
        }
    )
    assert settings.mode == ServerMode.MEMORY and settings.protocols[0].port == 8000
    assert settings.memory.eviction_policy == "allkeys-lru" and settings.memory.lock_stripes == 1024
    assert settings.structured_values.max_render_members == 500
    assert settings.resp_data_types.notify_keyspace_events == "KEA"
    assert settings.applied_live == ["Storage.Memory.EvictionPolicy"]
    assert settings.restart_required == ["Storage.Memory.LockStripes"]
    assert ServerSettings.from_wire({}).memory.eviction_policy == "noeviction"

    update = SettingsUpdateRequest(
        mode=ServerMode.DURABLE, memory_eviction_policy="allkeys-lfu", resp_stream_node_max_entries=0
    )
    expected = {"Mode": "Durable", "MemoryEvictionPolicy": "allkeys-lfu", "RespStreamNodeMaxEntries": 0}
    assert update.to_wire() == expected
    assert SettingsUpdateRequest().to_wire() == {}
    assert MemoryUpdateRequest(max_memory_bytes=0).to_wire() == {"MaxMemoryBytes": 0}

    stats = Statistics.from_wire({"KeysByType": {"Hash": 2}, "Snapshots": {"Applicable": False, "LagSeconds": 0.5}})
    assert stats.keys_by_type == {"Hash": 2}
    assert stats.snapshots is not None and not stats.snapshots.applicable and stats.snapshots.lag_seconds == 0.5
    usage = [{"Name": "c", "Keys": 3, "AccountedBytes": 9}]
    memory = MemoryStatistics.from_wire({"Containers": usage, "LockStripes": 64})
    assert memory.containers[0].name == "c" and memory.containers[0].accounted_bytes == 9 and memory.lock_stripes == 64

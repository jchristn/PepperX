"""Convenience wrappers for the common operations of each data type.

Every wrapper is a thin call to the command interface. They are shared by every client through
:class:`DataTypeCommands`: on :class:`~pepperx.PepperXClient` a wrapper returns its result, and on
the asynchronous clients it returns an awaitable of the same result. The documented return type is
the result after awaiting.
"""

from __future__ import annotations

import base64
import hashlib
import json
from collections.abc import Sequence
from typing import Any, Callable, TypeVar

from .keys import KeyLike, key_text, key_to_bytes
from .values import (
    Argument,
    CommandReply,
    CommandRequest,
    SearchIndexInfo,
    StreamEntry,
    TimeSeriesSample,
    VectorMatch,
    _entries_from_pairs,
    _flatten_fields,
    _stream_entries,
)

T = TypeVar("T")


def script_sha1(script: str | bytes) -> str:
    """The name ``EVALSHA`` knows a script by: the SHA-1 of its source in lowercase hexadecimal."""
    return hashlib.sha1(script.encode("utf-8") if isinstance(script, str) else script).hexdigest()


def _script_arguments(keys: Sequence[KeyLike], arguments: Sequence[Argument]) -> list[Argument]:
    names: list[Argument] = [key if isinstance(key, str) else bytes(key) for key in keys]
    return [len(names), *names, *arguments]


def _none(reply: CommandReply) -> None:
    return None


def _int(reply: CommandReply) -> int:
    return reply.as_integer() or 0


def _opt_int(reply: CommandReply) -> int | None:
    return reply.as_integer()


def _bool(reply: CommandReply) -> bool:
    return bool(reply.as_boolean())


def _str(reply: CommandReply) -> str | None:
    return reply.as_string()


def _strs(reply: CommandReply) -> list[str]:
    return reply.as_string_list()


def _double(reply: CommandReply) -> float:
    return reply.as_double() or 0.0


def _opt_double(reply: CommandReply) -> float | None:
    return reply.as_double()


def _map(reply: CommandReply) -> dict[str, str]:
    return {k: v.as_string() or "" for k, v in reply.as_map().items()}


def _json(reply: CommandReply) -> Any:
    text = reply.as_string()
    return None if text is None else json.loads(text)


def _samples(reply: CommandReply) -> list[TimeSeriesSample]:
    result: list[TimeSeriesSample] = []
    for item in reply.as_array():
        pair = item.as_array()
        if len(pair) == 2:
            result.append(TimeSeriesSample(timestamp=pair[0].as_integer() or 0, value=pair[1].as_double() or 0.0))
    return result


def _matches(reply: CommandReply) -> list[VectorMatch]:
    return [VectorMatch(element=k, score=v.as_double() or 0.0) for k, v in reply.as_map().items()]


def _stream_for_key(streams: dict[str, CommandReply], key: KeyLike) -> CommandReply | None:
    """Find one stream's entries in an ``XREAD``/``XREADGROUP`` map reply, whose names are text or,
    in a base64 reply, base64 text."""
    text = key_text(key)
    if text is not None and text in streams:
        return streams[text]
    encoded = base64.b64encode(key_to_bytes(key)).decode("ascii")
    if encoded in streams:
        return streams[encoded]
    if len(streams) == 1:
        return next(iter(streams.values()))
    return None


class DataTypeCommands:
    """Mixin with one method per common data-type operation, each a single command."""

    def _run(self, container: str, request: CommandRequest, convert: Callable[[CommandReply], T]) -> Any:
        """Execute ``request`` and convert its reply; implemented by each client."""
        raise NotImplementedError

    def _run_script(self, container: str, by_sha: CommandRequest, by_source: CommandRequest) -> Any:
        raise NotImplementedError

    def _cmd(
        self,
        container: str,
        key: KeyLike | None,
        command: str,
        arguments: Sequence[Argument],
        convert: Callable[[CommandReply], T],
    ) -> Any:
        return self._run(container, CommandRequest(command=command, arguments=list(arguments), key=key), convert)

    # ------------------------------------------------------------------ strings and keys

    def increment(self, container: str, key: KeyLike, by: int = 1) -> Any:
        """``INCRBY``: add ``by`` to an integer string and return the new value (int)."""
        return self._cmd(container, key, "INCRBY", [by], _int)

    def key_type(self, container: str, key: KeyLike) -> Any:
        """``TYPE``: the Redis type name of the key, ``none`` when missing (str)."""
        return self._cmd(container, key, "TYPE", [], lambda r: r.as_string() or "none")

    # ------------------------------------------------------------------------- hashes

    def hash_set(self, container: str, key: KeyLike, fields: dict[str, Argument]) -> Any:
        """``HSET``: set fields and return how many were new (int)."""
        return self._cmd(container, key, "HSET", _flatten_fields(fields), _int)

    def hash_get(self, container: str, key: KeyLike, field: str) -> Any:
        """``HGET``: a field's value, or None (Optional[str])."""
        return self._cmd(container, key, "HGET", [field], _str)

    def hash_get_all(self, container: str, key: KeyLike) -> Any:
        """``HGETALL``: every field and value (Dict[str, str])."""
        return self._cmd(container, key, "HGETALL", [], _map)

    def hash_delete(self, container: str, key: KeyLike, *fields: str) -> Any:
        """``HDEL``: delete fields and return how many existed (int)."""
        return self._cmd(container, key, "HDEL", list(fields), _int)

    def hash_increment_by(self, container: str, key: KeyLike, field: str, by: int = 1) -> Any:
        """``HINCRBY``: add to an integer field and return the new value (int)."""
        return self._cmd(container, key, "HINCRBY", [field, by], _int)

    # -------------------------------------------------------------------------- lists

    def list_push(self, container: str, key: KeyLike, values: Sequence[Argument], left: bool = False) -> Any:
        """``RPUSH`` (or ``LPUSH`` with ``left``): append values and return the new length (int)."""
        return self._cmd(container, key, "LPUSH" if left else "RPUSH", list(values), _int)

    def list_pop(self, container: str, key: KeyLike, left: bool = True) -> Any:
        """``LPOP`` (or ``RPOP``): remove and return one item, or None (Optional[str])."""
        return self._cmd(container, key, "LPOP" if left else "RPOP", [], _str)

    def list_range(self, container: str, key: KeyLike, start: int = 0, stop: int = -1) -> Any:
        """``LRANGE``: items from ``start`` to ``stop`` inclusive (List[str])."""
        return self._cmd(container, key, "LRANGE", [start, stop], _strs)

    def list_length(self, container: str, key: KeyLike) -> Any:
        """``LLEN``: the list length (int)."""
        return self._cmd(container, key, "LLEN", [], _int)

    # --------------------------------------------------------------------------- sets

    def set_add(self, container: str, key: KeyLike, members: Sequence[Argument]) -> Any:
        """``SADD``: add members and return how many were new (int)."""
        return self._cmd(container, key, "SADD", list(members), _int)

    def set_remove(self, container: str, key: KeyLike, members: Sequence[Argument]) -> Any:
        """``SREM``: remove members and return how many existed (int)."""
        return self._cmd(container, key, "SREM", list(members), _int)

    def set_members(self, container: str, key: KeyLike) -> Any:
        """``SMEMBERS``: every member (List[str])."""
        return self._cmd(container, key, "SMEMBERS", [], _strs)

    def set_is_member(self, container: str, key: KeyLike, member: Argument) -> Any:
        """``SISMEMBER``: whether ``member`` is in the set (bool)."""
        return self._cmd(container, key, "SISMEMBER", [member], _bool)

    # -------------------------------------------------------------------- sorted sets

    def sorted_set_add(self, container: str, key: KeyLike, members: dict[str, float]) -> Any:
        """``ZADD``: add or update members with scores and return how many were new (int)."""
        arguments: list[Argument] = []
        for member, score in members.items():
            arguments.append(score)
            arguments.append(member)
        return self._cmd(container, key, "ZADD", arguments, _int)

    def sorted_set_increment_by(self, container: str, key: KeyLike, member: str, by: float) -> Any:
        """``ZINCRBY``: add to a member's score and return the new score (float)."""
        return self._cmd(container, key, "ZINCRBY", [by, member], _double)

    def sorted_set_score(self, container: str, key: KeyLike, member: str) -> Any:
        """``ZSCORE``: a member's score, or None (Optional[float])."""
        return self._cmd(container, key, "ZSCORE", [member], _opt_double)

    def sorted_set_range(
        self, container: str, key: KeyLike, start: int = 0, stop: int = -1, descending: bool = False
    ) -> Any:
        """``ZRANGE ... WITHSCORES``: members and scores by rank (List[SortedSetEntry])."""
        arguments: list[Argument] = [start, stop]
        if descending:
            arguments.append("REV")
        arguments.append("WITHSCORES")
        return self._cmd(container, key, "ZRANGE", arguments, _entries_from_pairs)

    def sorted_set_rank(self, container: str, key: KeyLike, member: str, descending: bool = False) -> Any:
        """``ZRANK`` (or ``ZREVRANK``): a member's rank, or None (Optional[int])."""
        return self._cmd(container, key, "ZREVRANK" if descending else "ZRANK", [member], _opt_int)

    # ------------------------------------------------------------------------ streams

    def stream_add(
        self,
        container: str,
        key: KeyLike,
        fields: dict[str, Argument] | Sequence[Argument],
        id: str = "*",
    ) -> Any:
        """``XADD``: append an entry and return its id (str)."""
        return self._cmd(container, key, "XADD", [id, *_flatten_fields(fields)], lambda r: r.as_string() or "")

    def stream_range(
        self, container: str, key: KeyLike, start: str = "-", end: str = "+", count: int | None = None
    ) -> Any:
        """``XRANGE``: entries between two ids (List[StreamEntry])."""
        arguments: list[Argument] = [start, end]
        if count is not None:
            arguments += ["COUNT", count]
        return self._cmd(container, key, "XRANGE", arguments, _stream_entries)

    def stream_length(self, container: str, key: KeyLike) -> Any:
        """``XLEN``: the number of entries (int)."""
        return self._cmd(container, key, "XLEN", [], _int)

    def stream_create_group(
        self, container: str, key: KeyLike, group: str, id: str = "$", mk_stream: bool = True
    ) -> Any:
        """``XGROUP CREATE``: create a consumer group starting after ``id`` (None)."""
        arguments: list[Argument] = ["CREATE", group, id]
        if mk_stream:
            arguments.append("MKSTREAM")
        return self._cmd(container, key, "XGROUP", arguments, _none)

    def stream_read_group(
        self, container: str, key: KeyLike, group: str, consumer: str, count: int = 10, id: str = ">"
    ) -> Any:
        """``XREADGROUP``: read entries for a consumer; ``>`` reads new ones (List[StreamEntry])."""
        stream_key: Argument = key if isinstance(key, str) else key_to_bytes(key)
        arguments: list[Argument] = ["GROUP", group, consumer, "COUNT", count, "STREAMS", stream_key, id]

        def convert(reply: CommandReply) -> list[StreamEntry]:
            if reply.is_null:
                return []
            streams = reply.as_map()
            entries = _stream_for_key(streams, key)
            return _stream_entries(entries) if entries is not None else []

        return self._cmd(container, None, "XREADGROUP", arguments, convert)

    def stream_ack(self, container: str, key: KeyLike, group: str, *ids: str) -> Any:
        """``XACK``: acknowledge entries and return how many were pending (int)."""
        return self._cmd(container, key, "XACK", [group, *ids], _int)

    # --------------------------------------------------------------------------- JSON

    def json_set(self, container: str, key: KeyLike, value: Any, path: str = "$") -> Any:
        """``JSON.SET``: set the document (or the part at ``path``) to ``value`` (bool)."""
        return self._cmd(container, key, "JSON.SET", [path, json.dumps(value)], lambda r: r.as_string() == "OK")

    def json_get(self, container: str, key: KeyLike, path: str | None = None) -> Any:
        """``JSON.GET``: the document, or with a ``$`` path the array of matches, or None (Any)."""
        return self._cmd(container, key, "JSON.GET", [path] if path else [], _json)

    # -------------------------------------------------------------------------- Bloom

    def bloom_reserve(self, container: str, key: KeyLike, error_rate: float, capacity: int) -> Any:
        """``BF.RESERVE``: create a Bloom filter with an error rate and capacity (None)."""
        return self._cmd(container, key, "BF.RESERVE", [error_rate, capacity], _none)

    def bloom_add(self, container: str, key: KeyLike, item: Argument) -> Any:
        """``BF.ADD``: add an item; True when it was not already present (bool)."""
        return self._cmd(container, key, "BF.ADD", [item], _bool)

    def bloom_exists(self, container: str, key: KeyLike, item: Argument) -> Any:
        """``BF.EXISTS``: whether the item may have been added (bool)."""
        return self._cmd(container, key, "BF.EXISTS", [item], _bool)

    # -------------------------------------------------------------------- time series

    def time_series_create(
        self,
        container: str,
        key: KeyLike,
        retention_ms: int | None = None,
        labels: dict[str, str] | None = None,
    ) -> Any:
        """``TS.CREATE``: create a series with optional retention and labels (None)."""
        arguments: list[Argument] = []
        if retention_ms is not None:
            arguments += ["RETENTION", retention_ms]
        if labels:
            arguments.append("LABELS")
            arguments += _flatten_fields(dict(labels))
        return self._cmd(container, key, "TS.CREATE", arguments, _none)

    def time_series_add(self, container: str, key: KeyLike, value: float, timestamp: int | str = "*") -> Any:
        """``TS.ADD``: add a sample (``*`` is now) and return its timestamp in ms (int)."""
        return self._cmd(container, key, "TS.ADD", [timestamp, value], _int)

    def time_series_range(
        self,
        container: str,
        key: KeyLike,
        from_timestamp: int | str = "-",
        to_timestamp: int | str = "+",
        aggregation: str | None = None,
        bucket_ms: int | None = None,
    ) -> Any:
        """``TS.RANGE``: samples between two timestamps, optionally aggregated (List[TimeSeriesSample])."""
        arguments: list[Argument] = [from_timestamp, to_timestamp]
        if aggregation:
            arguments += ["AGGREGATION", aggregation, bucket_ms if bucket_ms is not None else 1000]
        return self._cmd(container, key, "TS.RANGE", arguments, _samples)

    # ------------------------------------------------------------------------ vectors

    def vector_add(
        self,
        container: str,
        key: KeyLike,
        element: str,
        vector: Sequence[float],
        attributes: Any | None = None,
    ) -> Any:
        """``VADD``: add or update an element with its vector and JSON attributes (bool: added)."""
        arguments: list[Argument] = ["VALUES", len(vector), *[float(v) for v in vector], element]
        if attributes is not None:
            arguments += ["SETATTR", json.dumps(attributes)]
        return self._cmd(container, key, "VADD", arguments, _bool)

    def vector_similar(self, container: str, key: KeyLike, query: Sequence[float] | str, count: int = 10) -> Any:
        """``VSIM``: the elements most similar to a vector or to an element (List[VectorMatch])."""
        arguments: list[Argument]
        if isinstance(query, str):
            arguments = ["ELE", query]
        else:
            arguments = ["VALUES", len(query), *[float(v) for v in query]]
        arguments += ["WITHSCORES", "COUNT", count]
        return self._cmd(container, key, "VSIM", arguments, _matches)

    # ------------------------------------------------------------------------ scripts

    def eval(
        self,
        container: str,
        script: str | bytes,
        keys: Sequence[KeyLike] = (),
        arguments: Sequence[Argument] = (),
        read_only: bool = False,
    ) -> Any:
        """Run a Lua script (CommandReply). The client sends the SHA-1 of the source (``EVALSHA``) and sends the source
        itself (``EVAL``) only when the node answers ``NOSCRIPT``, so a script that runs often is sent once per node.

        A script reaches only this container. Raises :class:`~pepperx.CommandError` when the script fails or exceeds a
        limit, and :class:`~pepperx.CommandNotAllowedError` unless the node's setting
        ``Resp.Scripting.AllowOnCommandInterface`` is on.
        """
        suffix = "_RO" if read_only else ""
        rest = _script_arguments(keys, arguments)
        return self._run_script(
            container,
            CommandRequest(command="EVALSHA" + suffix, arguments=[script_sha1(script), *rest]),
            CommandRequest(command="EVAL" + suffix, arguments=[script, *rest]),
        )

    def evalsha(
        self,
        container: str,
        sha1: str,
        keys: Sequence[KeyLike] = (),
        arguments: Sequence[Argument] = (),
        read_only: bool = False,
    ) -> Any:
        """``EVALSHA``: run a script that the node already knows (CommandReply); see :func:`~pepperx.script_sha1`. An
        unknown script raises :class:`~pepperx.CommandError` with ``is_no_script``."""
        command = "EVALSHA_RO" if read_only else "EVALSHA"
        return self._cmd(container, None, command, [sha1, *_script_arguments(keys, arguments)], lambda r: r)

    def fcall(
        self,
        container: str,
        function: str,
        keys: Sequence[KeyLike] = (),
        arguments: Sequence[Argument] = (),
        read_only: bool = False,
    ) -> Any:
        """``FCALL``: call a function of a library, which is loaded over RESP with ``FUNCTION LOAD`` (CommandReply)."""
        command = "FCALL_RO" if read_only else "FCALL"
        return self._cmd(container, None, command, [function, *_script_arguments(keys, arguments)], lambda r: r)

    # ------------------------------------------------------------------------- search

    def search_index(self, container: str, index: str, query: str, *arguments: Argument) -> Any:
        """``FT.SEARCH``: run a Query Engine search (CommandReply)."""
        return self._cmd(container, None, "FT.SEARCH", [index, query, *arguments], lambda r: r)

    def aggregate_index(self, container: str, index: str, query: str, *arguments: Argument) -> Any:
        """``FT.AGGREGATE``: run a Query Engine aggregation (CommandReply)."""
        return self._cmd(container, None, "FT.AGGREGATE", [index, query, *arguments], lambda r: r)

    def list_indexes(self, container: str) -> Any:
        """``FT._LIST``: the search index names (List[str])."""
        return self._cmd(container, None, "FT._LIST", [], _strs)

    def index_info(self, container: str, index: str) -> Any:
        """``FT.INFO``: an index's definition and statistics (CommandReply); see
        :meth:`search_index_info` for a typed report."""
        return self._cmd(container, None, "FT.INFO", [index], lambda r: r)

    def search_index_info(self, container: str, index: str) -> Any:
        """``FT.INFO``: an index's definition and statistics (SearchIndexInfo). A missing index
        raises :class:`~pepperx.CommandError` (``SEARCH_INDEX_NOT_FOUND``)."""
        return self._cmd(container, None, "FT.INFO", [index], SearchIndexInfo.from_reply)

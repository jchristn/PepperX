"""Keys as byte strings: binary keys and the empty key.

A PepperX key is an arbitrary byte string, as in Redis, and ``""`` is a valid key. Every method that
takes a key accepts ``str`` or ``bytes`` (``bytearray`` and ``memoryview`` too):

- A ``str`` is the key's UTF-8 text. A ``str`` holding lone surrogates U+DC80..U+DCFF (Python's
  ``surrogateescape`` form, which ``bytes.decode("utf-8", "surrogateescape")`` produces) stands for
  the escaped bytes, the same mapping the server uses internally.
- ``bytes`` that are valid UTF-8 travel as text (``Key`` / ``?key=``); any other bytes travel as
  base64 (``KeyBase64`` / ``?keyBase64=``).
- ``""`` (or ``b""``) is the empty key. ``None`` means "no key" on the command interface.

Responses follow the server's convention: an object that carries a key has ``Key`` (text) and, for a
key that is not valid UTF-8, ``Key`` null plus ``KeyBase64``. The models expose this as ``key``
(``None`` for a non-text key) and ``key_bytes`` (always the exact bytes).
"""

from __future__ import annotations

import base64
import binascii
from collections.abc import Mapping
from typing import Any, Union
from urllib.parse import quote

KeyLike = Union[str, bytes, bytearray, memoryview]
"""A key: UTF-8 text (``str``) or raw bytes."""

EMPTY_KEY_MESSAGE = "Keys must be file paths, so the empty key is refused on every protocol."
"""The message the REST, S3, WebSocket, and MCP object operations return for the empty key: keys must be
file paths (F15), so the empty key is refused on every protocol."""


def key_to_bytes(key: KeyLike) -> bytes:
    """The exact bytes of a key.

    A ``str`` encodes as UTF-8, with lone surrogates U+DC80..U+DCFF mapped back to single bytes
    (``surrogateescape``). Raises ``TypeError`` for any other type and ``ValueError`` for a ``str``
    holding a surrogate outside that range.
    """
    if isinstance(key, str):
        try:
            return key.encode("utf-8", "surrogateescape")
        except UnicodeEncodeError as exc:
            raise ValueError("A key string may not contain a lone surrogate outside U+DC80..U+DCFF.") from exc
    if isinstance(key, (bytes, bytearray, memoryview)):
        return bytes(key)
    raise TypeError(f"A key is str or bytes, not {type(key).__name__}.")


def key_text(key: KeyLike) -> str | None:
    """The key as text when its bytes are valid UTF-8, otherwise None."""
    if isinstance(key, str):
        try:
            key.encode("utf-8")
            return key
        except UnicodeEncodeError:
            pass
    try:
        return key_to_bytes(key).decode("utf-8")
    except UnicodeDecodeError:
        return None


def is_text_key(key: KeyLike) -> bool:
    """True when the key's bytes are valid UTF-8 (so it travels as ``Key``, not ``KeyBase64``)."""
    return key_text(key) is not None


def key_to_base64(key: KeyLike) -> str:
    """Standard base64 of the key's bytes, with padding."""
    return base64.b64encode(key_to_bytes(key)).decode("ascii")


def key_from_base64(text: str) -> bytes:
    """Decode a ``KeyBase64`` value (standard or URL-safe alphabet, padding optional)."""
    cleaned = text.strip().replace("-", "+").replace("_", "/")
    cleaned += "=" * (-len(cleaned) % 4)
    try:
        return base64.b64decode(cleaned, validate=True)
    except (binascii.Error, ValueError) as exc:
        raise ValueError(f"Not valid base64: {text!r}") from exc


def key_fields(key: KeyLike | None, name: str = "Key") -> dict[str, str]:
    """The JSON fields that carry a key: ``{name: text}`` or ``{name + "Base64": base64}``.

    ``None`` gives no fields (a keyless command); ``""`` gives ``{name: ""}`` (the empty key).
    """
    if key is None:
        return {}
    text = key_text(key)
    if text is not None:
        return {name: text}
    return {name + "Base64": key_to_base64(key)}


def key_query(key: KeyLike) -> str:
    """The query parameter that addresses a key: ``key=<percent-encoded text>`` or
    ``keyBase64=<percent-encoded standard base64>``."""
    text = key_text(key)
    if text is not None:
        return "key=" + quote(text, safe="")
    return "keyBase64=" + quote(key_to_base64(key), safe="")


def key_from_wire(
    data: Mapping[str, Any], name: str = "Key", default: str | None = ""
) -> tuple[str | None, bytes | None]:
    """Read a key from a JSON object: returns ``(text, key_bytes)``.

    ``KeyBase64`` (``name + "Base64"``) wins when present for ``key_bytes``; ``text`` is then None, or
    ``data[name]`` when that is a string as well (both may be present when they name the same bytes,
    M24.6 clarification 3). Otherwise ``text`` is ``data[name]`` and ``key_bytes`` its UTF-8; when
    neither field is present ``text`` is ``default`` and ``key_bytes`` is None.
    """
    encoded = data.get(name + "Base64")
    if isinstance(encoded, str):
        text = data.get(name)
        return (text if isinstance(text, str) else None), key_from_base64(encoded)
    if name in data:
        text = data.get(name)
        if text is None:
            return None, None
        return text, str(text).encode("utf-8")
    return default, None


def format_key(key: KeyLike | None) -> str:
    """A display form: text keys as they are, ``""`` for the empty key, and other keys in redis-cli
    quoted form, for example ``"\\xff\\x00abc"``."""
    if key is None:
        return "(nil)"
    raw = key_to_bytes(key)
    if len(raw) == 0:
        return '""'
    text = key_text(raw)
    if text is not None and text.isprintable():
        return text
    out = ['"']
    for b in raw:
        if b == 0x22:
            out.append('\\"')
        elif b == 0x5C:
            out.append("\\\\")
        elif b == 0x0A:
            out.append("\\n")
        elif b == 0x0D:
            out.append("\\r")
        elif b == 0x09:
            out.append("\\t")
        elif 0x20 <= b < 0x7F:
            out.append(chr(b))
        else:
            out.append(f"\\x{b:02x}")
    out.append('"')
    return "".join(out)

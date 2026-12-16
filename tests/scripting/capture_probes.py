#!/usr/bin/env python3
"""Run every line of probes.txt on a reference Redis and write probes.<processor>.json.

Usage:
    python3 tests/scripting/capture_probes.py --host 127.0.0.1 --port 6379 [--check]

Each probe is a Lua function body. A wrapper runs it through pcall and returns every result as text, so that the
conversion to a Redis reply does not hide differences. Use a disposable server. With --check nothing is written, and
the exit code is 1 when the server's answers differ from the stored ones. Standard library only.
"""

import argparse
import json
import pathlib
import sys

from compile_corpus import Connection

FIXTURES = pathlib.Path(__file__).resolve().parents[2] / "src" / "Test.Shared" / "Fixtures" / "scripting"
WRAPPER = (
    "local function s(v) local t = type(v) if t == 'string' then return 's:' .. v"
    " elseif t == 'number' then return 'n:' .. string.format('%.17g', v)"
    " elseif t == 'boolean' or t == 'nil' then return tostring(v) else return t end end"
    " local function p(...) return {n = select('#', ...), ...} end"
    " local r = p(pcall(function() PROBE end))"
    " local o = {} for i = 1, r.n do if i > 12 then o[i] = '...' break end o[i] = s(r[i]) end return o"
)


def read_probes():
    """Return the probes. A line that ends in a backslash continues on the next one, newline included."""
    probes, pending = [], ""
    for line in (FIXTURES / "probes.txt").read_text(encoding="utf-8").split("\n"):
        if not pending and (not line.strip() or line.startswith("#")):
            continue
        pending += line
        if line.endswith("\\"):
            pending += "\n"
            continue
        probes.append(pending)
        pending = ""
    return probes


def read_reply(reader):
    """Read one reply. Return a list of strings, or a string that starts with '-' for an error."""
    line = reader.readline()
    kind, rest = line[:1], line[1:-2]
    if kind == b"-":
        return "-" + rest.decode("latin-1")
    if kind == b"*":
        return [read_reply(reader) for _ in range(int(rest))]
    if kind == b"$":
        return None if rest == b"-1" else reader.read(int(rest) + 2)[:-2].decode("latin-1")
    return kind.decode() + rest.decode("latin-1")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=6379)
    parser.add_argument("--check", action="store_true")
    options = parser.parse_args()

    connection = Connection(options.host, options.port)
    results = []
    for probe in read_probes():
        script = WRAPPER.replace("PROBE", probe).encode("utf-8")
        data = b"*3\r\n$4\r\nEVAL\r\n$%d\r\n%s\r\n$1\r\n0\r\n" % (len(script), script)
        connection.socket.sendall(data)
        try:
            reply = read_reply(connection.reader)
        except (TimeoutError, ValueError, IndexError) as error:
            raise SystemExit("no reply to: %s (%s)" % (probe, error))
        results.append({"probe": probe, "reply": reply})

    connection.socket.sendall(b"*2\r\n$4\r\nINFO\r\n$6\r\nserver\r\n")
    machine = "arm64" if "aarch64" in read_reply(connection.reader) else "x86-64"
    text = json.dumps({"wrapper": WRAPPER, "results": results}, indent=1) + "\n"
    target = FIXTURES / ("probes.%s.json" % machine)
    if not options.check:
        target.write_text(text, encoding="utf-8")
        print("%d probes captured" % len(results))
        return 0
    stored = json.loads(target.read_text(encoding="utf-8"))["results"]
    changed = [new["probe"] for old, new in zip(stored, results) if old != new]
    for probe in changed:
        print("differs: " + probe)
    print("%d probes, %d differ" % (len(results), len(changed)))
    return 1 if changed or len(stored) != len(results) else 0


if __name__ == "__main__":
    sys.exit(main())

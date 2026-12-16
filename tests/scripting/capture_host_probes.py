#!/usr/bin/env python3
"""Run every script of host-probes.txt on a reference Redis and write host-probes.json.

Usage:
    python3 tests/scripting/capture_host_probes.py --host 127.0.0.1 --port 6379 [--check]

Each script runs under RESP2 and RESP3 in a freshly filled database. The raw reply is stored, one character for each
byte. This DELETES EVERYTHING on the server, so use a disposable one. With --check nothing is written, and the exit
code is 1 when the server's answers differ from the stored ones. Standard library only.
"""

import argparse
import json
import pathlib
import sys

from compile_corpus import Connection

FIXTURES = pathlib.Path(__file__).resolve().parents[2] / "src" / "Test.Shared" / "Fixtures" / "scripting"
SETUP = [
    ["FLUSHALL"],
    ["SET", "s", "v"],
    ["SET", "n", "10"],
    ["RPUSH", "l", "a", "b", "c"],
    ["HSET", "h", "f", "1", "g", "2"],
    ["SADD", "one", "m"],
    ["ZADD", "z", "1.5", "a", "2", "b"],
]
KEYS, ARGUMENTS = ["k1", "k2"], ["a1", "a2"]


def read_probes():
    """Return the scripts. A comment starts with '# ', so that shebang lines are scripts."""
    probes, pending = [], ""
    for line in (FIXTURES / "host-probes.txt").read_text(encoding="utf-8").split("\n"):
        if not pending and (not line.strip() or line.startswith("# ")):
            continue
        pending += line
        if line.endswith("\\"):
            pending = pending[:-1] + "\n"
            continue
        if pending.startswith(("#", " #", "EVAL_RO:", "OOM:")):
            pending = pending.replace("\\r", "\r").replace("\\n", "\n")
        probes.append(pending)
        pending = ""
    return probes


def encode(arguments):
    """Return the arguments as a RESP request."""
    data = b"*%d\r\n" % len(arguments)
    for argument in arguments:
        value = argument.encode("utf-8")
        data += b"$%d\r\n%s\r\n" % (len(value), value)
    return data


def read_raw(reader):
    """Read one reply and return its bytes."""
    line = reader.readline()
    kind, rest = line[:1], line[1:-2]
    if not line:
        raise EOFError("connection closed")
    if kind in b"$=" and rest != b"-1":
        return line + reader.read(int(rest) + 2)
    if kind in b"*~>" and rest != b"-1":
        return line + b"".join(read_raw(reader) for _ in range(int(rest)))
    if kind == b"%":
        return line + b"".join(read_raw(reader) for _ in range(2 * int(rest)))
    return line


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=6379)
    parser.add_argument("--check", action="store_true")
    options = parser.parse_args()

    connections = {}
    for protocol in (2, 3):
        connections[protocol] = Connection(options.host, options.port)
        connections[protocol].socket.sendall(encode(["HELLO", str(protocol)]))
        read_raw(connections[protocol].reader)

    results = []
    for probe in read_probes():
        result = {"script": probe}
        for protocol, connection in connections.items():
            for command in SETUP:
                connection.socket.sendall(encode(command))
                read_raw(connection.reader)
            command, script = "EVAL", probe
            if probe.startswith("EVAL_RO:"):
                command, script = "EVAL_RO", probe[8:]
            over_limit = probe.startswith("OOM:")
            if over_limit:
                script = probe[4:]
                connection.socket.sendall(encode(["CONFIG", "SET", "maxmemory", "1"]))
                read_raw(connection.reader)
            connection.socket.sendall(encode([command, script, str(len(KEYS))] + KEYS + ARGUMENTS))
            try:
                result["resp%d" % protocol] = read_raw(connection.reader).decode("latin-1")
            except (TimeoutError, EOFError) as error:
                raise SystemExit("no reply to: %s (%s)" % (probe, error))
            if over_limit:
                connection.socket.sendall(encode(["CONFIG", "SET", "maxmemory", "0"]))
                read_raw(connection.reader)
        results.append(result)

    text = json.dumps({"setup": SETUP, "keys": KEYS, "arguments": ARGUMENTS, "results": results}, indent=1) + "\n"
    target = FIXTURES / "host-probes.json"
    if not options.check:
        target.write_text(text, encoding="utf-8")
        print("%d scripts captured" % len(results))
        return 0
    stored = json.loads(target.read_text(encoding="utf-8"))["results"]
    changed = [new["script"] for old, new in zip(stored, results) if old != new]
    for script in changed:
        print("differs: " + script)
    print("%d scripts, %d differ" % (len(results), len(changed)))
    return 1 if changed or len(stored) != len(results) else 0


if __name__ == "__main__":
    sys.exit(main())

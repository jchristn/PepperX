#!/usr/bin/env python3
"""Run every line of library-probes.txt on a reference Redis and write library-probes.json.

Usage:
    python3 tests/scripting/capture_library_vectors.py --host 127.0.0.1 --port 6379 [--check]

Each probe is a Lua function body that uses cjson, cmsgpack, struct, or bit. The wrapper of capture_probes.py runs it
through pcall and returns every result as text. SCRIPT FLUSH SYNC runs before each probe, because a script can change
the cjson options for the scripts after it. Use a disposable server.

Some answers depend on the server's processor, because C leaves the conversion of large doubles to integers undefined.
Those probes follow the line "# @processor-dependent". PepperX gives the answers of x86-64, so the file records the
processor, and LuaLibrarySuite compares these probes only with a capture from x86-64.

With --check nothing is written, and the exit code is 1 when the server's answers differ from the stored ones. On
another processor than that of the capture, the processor-dependent probes are not checked. Standard library only.
"""

import argparse
import json
import sys

from capture_probes import FIXTURES, WRAPPER, read_reply
from compile_corpus import Connection

TARGET = FIXTURES / "library-probes.json"


def read_probes():
    """Return pairs of a probe and whether its answer depends on the processor."""
    probes, dependent = [], False
    for line in (FIXTURES / "library-probes.txt").read_text(encoding="utf-8").split("\n"):
        if line.startswith("#"):
            dependent = dependent or line.strip() == "# @processor-dependent"
        elif line.strip():
            probes.append((line, dependent))
    return probes


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=6379)
    parser.add_argument("--check", action="store_true")
    options = parser.parse_args()

    connection = Connection(options.host, options.port)
    results = []
    for probe, dependent in read_probes():
        ok, reply = connection.command(b"SCRIPT", b"FLUSH", b"SYNC")
        if not ok:
            raise SystemExit("SCRIPT FLUSH failed: " + reply.decode("latin-1"))
        script = WRAPPER.replace("PROBE", probe).encode("utf-8")
        connection.socket.sendall(b"*3\r\n$4\r\nEVAL\r\n$%d\r\n%s\r\n$1\r\n0\r\n" % (len(script), script))
        try:
            reply = read_reply(connection.reader)
        except (TimeoutError, ValueError, IndexError) as error:
            raise SystemExit("no reply to: %s (%s)" % (probe, error))
        result = {"probe": probe, "reply": reply}
        if dependent:
            result["processorDependent"] = True
        results.append(result)

    ok, information = connection.command(b"INFO", b"server")
    processor = "arm64" if b"aarch64" in information else "x86-64"
    if not options.check:
        document = {"processor": processor, "wrapper": WRAPPER, "results": results}
        TARGET.write_text(json.dumps(document, indent=1) + "\n", encoding="utf-8")
        print("%d probes captured on %s" % (len(results), processor))
        return 0

    document = json.loads(TARGET.read_text(encoding="utf-8"))
    stored, same = document["results"], document["processor"] == processor
    changed = [new["probe"] for old, new in zip(stored, results)
               if old != new and (same or not new.get("processorDependent"))]
    for probe in changed:
        print("differs: " + probe)
    print("%d probes, %d differ" % (len(results), len(changed)))
    return 1 if changed or len(stored) != len(results) else 0


if __name__ == "__main__":
    sys.exit(main())

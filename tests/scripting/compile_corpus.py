#!/usr/bin/env python3
"""Compile every corpus script on a reference Redis with SCRIPT LOAD, and report failures.

Usage:
    python3 tests/scripting/compile_corpus.py --host 127.0.0.1 --port 6379 [--cache DIR]

Scripts are compiled, not run. The returned SHA1 is compared with the hash of the file, which proves that the server
received the stored bytes. Each script stays in the server's script cache, so use a disposable server. The exit code is
1 when a script fails. Standard library only.
"""

import argparse
import hashlib
import pathlib
import socket
import sys

CORPUS = pathlib.Path(__file__).resolve().parents[2] / "src" / "Test.Shared" / "Fixtures" / "scripting" / "corpus"


class Connection:
    def __init__(self, host, port):
        self.socket = socket.create_connection((host, port), timeout=30)
        self.reader = self.socket.makefile("rb")

    def command(self, *arguments):
        """Send one command. Return (True, reply) for a status or bulk reply and (False, message) for an error."""
        data = [b"*%d\r\n" % len(arguments)]
        for argument in arguments:
            data.append(b"$%d\r\n%s\r\n" % (len(argument), argument))
        self.socket.sendall(b"".join(data))
        line = self.reader.readline()
        if not line.endswith(b"\r\n"):
            raise ConnectionError("the server closed the connection")
        kind, rest = line[:1], line[1:-2]
        if kind == b"$":
            return True, self.reader.read(int(rest) + 2)[:-2]
        if kind in b"+-":
            return kind == b"+", rest
        raise ConnectionError("unexpected reply: %r" % line)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=6379)
    parser.add_argument("--cache", type=pathlib.Path, help="also compile the scripts that fetch_corpus.py put here")
    options = parser.parse_args()

    connection = Connection(options.host, options.port)
    ok, information = connection.command(b"INFO", b"server")
    if not ok:
        print("INFO failed: " + information.decode("utf-8", "replace"))
        return 1
    version = [line for line in information.decode().splitlines() if line.startswith("redis_version:")]
    print(version[0] if version else "redis_version: unknown")

    total = failed = 0
    for root in filter(None, (CORPUS, options.cache)):
        for directory in sorted(path for path in root.iterdir() if path.is_dir()):
            scripts = sorted(directory.glob("*.lua"))
            if not scripts:
                continue
            bad = 0
            for path in scripts:
                text = path.read_bytes()
                ok, reply = connection.command(b"SCRIPT", b"LOAD", text)
                if not ok or reply.decode() != hashlib.sha1(text).hexdigest():
                    bad += 1
                    print("FAIL %s/%s: %s" % (directory.name, path.name, reply.decode("utf-8", "replace")))
            total += len(scripts)
            failed += bad
            print("%-24s %3d compiled, %d failed" % (directory.name, len(scripts) - bad, bad))
    print("total: %d scripts, %d failed" % (total, failed))
    return 1 if failed or not total else 0


if __name__ == "__main__":
    sys.exit(main())

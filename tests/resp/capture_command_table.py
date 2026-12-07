#!/usr/bin/env python3
"""Capture COMMAND INFO and COMMAND DOCS from the pinned reference Redis as raw RESP3 wire bytes.

PepperX's RespCommandTable embeds these two files and answers COMMAND, COMMAND INFO, and COMMAND DOCS
from them for every command it implements, so the replies match Redis byte for byte.

Usage: python3 tests/resp/capture_command_table.py [host] [port]
Writes src/PepperX.Server/Api/Resp/Metadata/command-info.resp3 and command-docs.resp3.
"""
import os
import socket
import sys

HOST = sys.argv[1] if len(sys.argv) > 1 else "127.0.0.1"
PORT = int(sys.argv[2]) if len(sys.argv) > 2 else 6391
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "src", "PepperX.Server", "Api", "Resp", "Metadata")


class Conn:
    def __init__(self):
        self.sock = socket.create_connection((HOST, PORT), timeout=30)
        self.buf = b""

    def send(self, *args):
        out = b"*%d\r\n" % len(args)
        for a in args:
            if isinstance(a, str):
                a = a.encode()
            out += b"$%d\r\n%s\r\n" % (len(a), a)
        self.sock.sendall(out)

    def _fill(self):
        chunk = self.sock.recv(1 << 20)
        if not chunk:
            raise IOError("closed")
        self.buf += chunk

    def _line(self, pos):
        while True:
            i = self.buf.find(b"\r\n", pos)
            if i >= 0:
                return i
            self._fill()

    def _need(self, end):
        while len(self.buf) < end:
            self._fill()

    def _skip(self, pos):
        """Return the end position of the reply starting at pos."""
        eol = self._line(pos)
        t = self.buf[pos:pos + 1]
        body = self.buf[pos + 1:eol]
        nxt = eol + 2
        if t in (b"$", b"=", b"!"):
            n = int(body)
            if n < 0:
                return nxt
            self._need(nxt + n + 2)
            return nxt + n + 2
        if t in (b"*", b"~", b">"):
            n = int(body)
            for _ in range(max(n, 0)):
                nxt = self._skip(nxt)
            return nxt
        if t in (b"%", b"|"):
            n = int(body)
            for _ in range(n * 2):
                nxt = self._skip(nxt)
            return nxt
        return nxt

    def reply(self):
        end = self._skip(0)
        raw = self.buf[:end]
        self.buf = self.buf[end:]
        return raw


def main():
    c = Conn()
    c.send("HELLO", "3")
    c.reply()
    os.makedirs(OUT, exist_ok=True)
    c.send("COMMAND", "INFO")
    info = c.reply()
    c.send("COMMAND", "DOCS")
    docs = c.reply()
    with open(os.path.join(OUT, "command-info.resp3"), "wb") as f:
        f.write(info)
    with open(os.path.join(OUT, "command-docs.resp3"), "wb") as f:
        f.write(docs)
    print("info %d bytes, docs %d bytes" % (len(info), len(docs)))


if __name__ == "__main__":
    main()

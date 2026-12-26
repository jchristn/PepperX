"""The clients the walkthroughs use besides NFS: HTTP (REST, S3, MCP), WebSocket, RESP, and SMB."""

import base64
import http.client
import json
import os
import socket
import struct
import urllib.parse
import uuid


class Http:
    def __init__(self, host, port):
        self.host, self.port = host, port

    def send(self, method, path, body=None, headers=None, ok=(200, 201, 202, 204, 206)):
        """Returns (status, headers, body)."""
        connection = http.client.HTTPConnection(self.host, self.port, timeout=120)
        try:
            headers = dict(headers or {})
            if isinstance(body, (dict, list)):
                body = json.dumps(body)
                headers.setdefault("Content-Type", "application/json")
            connection.request(method, path, body, headers)
            answer = connection.getresponse()
            data = answer.read()
        finally:
            connection.close()
        if ok and answer.status not in ok:
            raise AssertionError("%s %s: HTTP %d %s" % (method, path, answer.status, data[:400]))
        return answer.status, {k.lower(): v for k, v in answer.getheaders()}, data

    def json(self, method, path, body=None, **more):
        data = self.send(method, path, body, **more)[2]
        return json.loads(data) if data else None


def quote(text):
    return urllib.parse.quote(text, safe="")


class Mcp:
    def __init__(self, host, port):
        self.http, self.session, self.number = Http(host, port), {}, 0
        headers = self.call("initialize", {"protocolVersion": "2025-03-26", "capabilities": {}, "clientInfo": {"name": "px-layout", "version": "1"}})[0]
        if "mcp-session-id" in headers:
            self.session = {"Mcp-Session-Id": headers["mcp-session-id"]}

    def call(self, method, params):
        self.number += 1
        headers = {"Accept": "application/json, text/event-stream", **self.session}
        _, back, data = self.http.send("POST", "/mcp", {"jsonrpc": "2.0", "id": self.number, "method": method, "params": params}, headers)
        text = data.decode()
        if text.startswith(("event:", "data:")):
            text = next(line[5:] for line in text.splitlines() if line.startswith("data:"))
        answer = json.loads(text)
        if "error" in answer or answer.get("result", {}).get("isError"):
            raise AssertionError("MCP %s: %s" % (method, text[:400]))
        return back, answer["result"]

    def tool(self, tool, **arguments):
        return self.call("tools/call", {"name": tool, "arguments": arguments})[1]


def websocket(host, port, path, message):
    """One request over a new WebSocket connection; returns the answer."""
    from websockets.sync.client import connect
    with connect("ws://%s:%d%s" % (host, port, path), max_size=None) as ws:
        ws.send(json.dumps(message))
        answer = json.loads(ws.recv(timeout=60))
    if not answer.get("Success", True) or answer.get("Error"):
        raise AssertionError("WebSocket: %s" % json.dumps(answer)[:400])
    return answer


class Resp:
    def __init__(self, host, port, database):
        self.file = socket.create_connection((host, port), 60).makefile("rwb")
        self.run("SELECT", database)

    def run(self, *arguments):
        parts = [a if isinstance(a, bytes) else str(a).encode() for a in arguments]
        self.file.write(b"*%d\r\n" % len(parts) + b"".join(b"$%d\r\n%s\r\n" % (len(p), p) for p in parts))
        self.file.flush()
        return self.reply()

    def reply(self):
        line = self.file.readline().rstrip(b"\r\n")
        kind, rest = line[:1], line[1:]
        if kind == b"-":
            raise AssertionError("RESP: %s" % rest.decode())
        if kind == b":":
            return int(rest)
        if kind == b"$":
            if int(rest) < 0:
                return None
            data = self.file.read(int(rest) + 2)[:-2]
            return data
        if kind == b"*":
            return [self.reply() for _ in range(int(rest))]
        return rest


class Smb:
    """An SMB 3.1.1 session on one share, with the calls a check needs."""

    RESUME_KEY, COPYCHUNK = 0x00140078, 0x001440F2

    def __init__(self, host, port, share, user, password):
        from smbprotocol.connection import Connection
        from smbprotocol.session import Session
        from smbprotocol.tree import TreeConnect
        self.connection = Connection(uuid.uuid4(), host, port)
        self.connection.connect()
        self.session = Session(self.connection, user, password, require_encryption=True, auth_protocol="ntlm")
        self.session.connect()
        self.tree = TreeConnect(self.session, r"\\%s\%s" % (host, share))
        self.tree.connect()

    def open(self, name, create=False, write_through=False, folder=False):
        from smbprotocol.open import CreateDisposition, CreateOptions, FileAttributes, FilePipePrinterAccessMask as Mask, ImpersonationLevel, Open, ShareAccess
        handle = Open(self.tree, name)
        options = CreateOptions.FILE_DIRECTORY_FILE if folder else CreateOptions.FILE_NON_DIRECTORY_FILE
        if write_through:
            options |= CreateOptions.FILE_WRITE_THROUGH
        handle.create(ImpersonationLevel.Impersonation, Mask.GENERIC_READ if folder else Mask.GENERIC_READ | Mask.GENERIC_WRITE | Mask.DELETE,
                      FileAttributes.FILE_ATTRIBUTE_DIRECTORY if folder else FileAttributes.FILE_ATTRIBUTE_NORMAL,
                      ShareAccess.FILE_SHARE_READ | ShareAccess.FILE_SHARE_WRITE | ShareAccess.FILE_SHARE_DELETE,
                      CreateDisposition.FILE_CREATE if create else CreateDisposition.FILE_OPEN, options)
        return handle

    def names(self, folder):
        from smbprotocol.file_info import FileInformationClass
        handle = self.open(folder, folder=True)
        try:
            found = handle.query_directory("*", FileInformationClass.FILE_ID_BOTH_DIRECTORY_INFORMATION)
            result = {}
            for entry in found:
                name = entry["file_name"].get_value().decode("utf-16-le")
                if name not in (".", ".."):
                    result[name] = {"size": entry["end_of_file"].get_value(), "id": entry["file_id"].get_value()}
            return result
        finally:
            handle.close()

    def ioctl(self, handle, code, data, room=0):
        from smbprotocol.ioctl import IOCTLFlags, SMB2IOCTLRequest, SMB2IOCTLResponse
        request = SMB2IOCTLRequest()
        request["ctl_code"] = code
        request["file_id"] = handle.file_id
        request["max_output_response"] = room
        request["flags"] = IOCTLFlags.SMB2_0_IOCTL_IS_FSCTL
        request["buffer"] = data
        sent = self.connection.send(request, self.session.session_id, self.tree.tree_connect_id)
        answer = SMB2IOCTLResponse()
        answer.unpack(self.connection.receive(sent)["data"].get_value())
        return answer["buffer"].get_value()

    def copy(self, source, target, length):
        key = self.ioctl(source, self.RESUME_KEY, b"", 32)[:24]
        self.ioctl(target, self.COPYCHUNK, key + struct.pack("<II", 1, 0) + struct.pack("<QQII", 0, 0, length, 0), 12)

    def close(self):
        self.connection.disconnect(True)


def b64(data):
    return base64.b64encode(data).decode()


def random_bytes(n):
    return os.urandom(n)

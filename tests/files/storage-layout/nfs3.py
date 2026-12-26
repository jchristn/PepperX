"""A small NFS version 3 client over TCP (RFC 1813), so that a check decides the stability of every WRITE and when COMMIT is sent."""

import os
import socket
import struct

UNSTABLE, DATA_SYNC, FILE_SYNC = 0, 1, 2
MOUNT, NFS = 100005, 100003


class Nfs3Error(Exception):
    pass


class Reader:
    def __init__(self, data):
        self.data, self.at = data, 0

    def u32(self):
        self.at += 4
        return struct.unpack_from(">I", self.data, self.at - 4)[0]

    def u64(self):
        self.at += 8
        return struct.unpack_from(">Q", self.data, self.at - 8)[0]

    def fixed(self, n):
        self.at += n
        return self.data[self.at - n:self.at]

    def opaque(self):
        n = self.u32()
        value = self.fixed(n)
        self.at += -n % 4
        return value

    def attributes(self):
        """fattr3: the fields the checks use."""
        kind, mode, links, uid, gid = (self.u32() for _ in range(5))
        size, _used = self.u64(), self.u64()
        self.fixed(16)
        fileid = self.u64()
        self.fixed(24)
        return {"type": kind, "mode": mode, "nlink": links, "uid": uid, "gid": gid, "size": size, "fileid": fileid}

    def post_op(self):
        return self.attributes() if self.u32() else None

    def wcc(self):
        if self.u32():
            self.fixed(24)
        return self.post_op()


def opaque(data):
    return struct.pack(">I", len(data)) + data + b"\0" * (-len(data) % 4)


class Channel:
    def __init__(self, host, port, program):
        self.program, self.xid = program, struct.unpack(">I", os.urandom(4))[0]
        self.socket = socket.create_connection((host, port), 30)

    def call(self, procedure, body):
        self.xid = (self.xid + 1) & 0xFFFFFFFF
        credential = struct.pack(">I", 0) + opaque(b"px-layout") + struct.pack(">III", 0, 0, 0)
        message = struct.pack(">IIIIII", self.xid, 0, 2, self.program, 3, procedure) + struct.pack(">I", 1) + opaque(credential) + struct.pack(">II", 0, 0) + body
        self.socket.sendall(struct.pack(">I", 0x80000000 | len(message)) + message)
        answer, last = b"", False
        while not last:
            head = struct.unpack(">I", self.exactly(4))[0]
            last = bool(head & 0x80000000)
            answer += self.exactly(head & 0x7FFFFFFF)
        r = Reader(answer)
        if r.u32() != self.xid or r.u32() != 1 or r.u32() != 0:
            raise Nfs3Error("the call was not accepted")
        r.u32()
        r.opaque()
        status = r.u32()
        if status:
            raise Nfs3Error("RPC accept status %d" % status)
        return r

    def exactly(self, n):
        data = b""
        while len(data) < n:
            part = self.socket.recv(n - len(data))
            if not part:
                raise Nfs3Error("the server closed the connection")
            data += part
        return data


class Nfs3:
    def __init__(self, host, port, mount_port, path):
        mount = Channel(host, mount_port, MOUNT)
        r = mount.call(1, opaque(path.encode()))
        status = r.u32()
        if status:
            raise Nfs3Error("MNT %s: status %d" % (path, status))
        self.root = r.opaque()
        mount.socket.close()
        self.channel = Channel(host, port, NFS)

    def run(self, name, procedure, body):
        r = self.channel.call(procedure, body)
        status = r.u32()
        if status:
            raise Nfs3Error("%s: status %d" % (name, status))
        return r

    def lookup(self, folder, name):
        return self.run("LOOKUP", 3, opaque(folder) + opaque(name.encode())).opaque()

    def create(self, folder, name):
        # UNCHECKED, mode 0644, nothing else set
        r = self.run("CREATE", 8, opaque(folder) + opaque(name.encode()) + struct.pack(">I", 0) + struct.pack(">IIIIIII", 1, 0o644, 0, 0, 0, 0, 0))
        r.u32()
        return r.opaque()

    def mkdir(self, folder, name):
        r = self.run("MKDIR", 9, opaque(folder) + opaque(name.encode()) + struct.pack(">IIIIIII", 1, 0o755, 0, 0, 0, 0, 0))
        r.u32()
        return r.opaque()

    def write(self, handle, offset, data, stable):
        """Returns (bytes written, how they were committed, write verifier)."""
        r = self.run("WRITE", 7, opaque(handle) + struct.pack(">QII", offset, len(data), stable) + opaque(data))
        r.wcc()
        return r.u32(), r.u32(), r.fixed(8)

    def commit(self, handle):
        r = self.run("COMMIT", 21, opaque(handle) + struct.pack(">QI", 0, 0))
        r.wcc()
        return r.fixed(8)

    def read(self, handle, offset, count):
        r = self.run("READ", 6, opaque(handle) + struct.pack(">QI", offset, count))
        r.post_op()
        r.u32()
        r.u32()
        return r.opaque()

    def truncate(self, handle, size):
        self.run("SETATTR", 2, opaque(handle) + struct.pack(">IIIIQIII", 0, 0, 0, 1, size, 0, 0, 0))

    def rename(self, folder, name, to_folder, to_name):
        self.run("RENAME", 14, opaque(folder) + opaque(name.encode()) + opaque(to_folder) + opaque(to_name.encode()))

    def link(self, handle, folder, name):
        self.run("LINK", 15, opaque(handle) + opaque(folder) + opaque(name.encode()))

    def remove(self, folder, name):
        self.run("REMOVE", 12, opaque(folder) + opaque(name.encode()))

    def readdirplus(self, folder):
        """One pass over a folder: {name: attributes}, without . and .."""
        found, cookie, verifier = {}, 0, b"\0" * 8
        while True:
            r = self.run("READDIRPLUS", 17, opaque(folder) + struct.pack(">Q", cookie) + verifier + struct.pack(">II", 8192, 65536))
            r.post_op()
            verifier = r.fixed(8)
            while r.u32():
                r.u64()
                name = r.opaque().decode()
                cookie = r.u64()
                attributes = r.post_op()
                if r.u32():
                    r.opaque()
                if name not in (".", ".."):
                    found[name] = attributes
            if r.u32():
                return found

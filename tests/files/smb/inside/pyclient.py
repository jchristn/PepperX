#!/usr/bin/env python3
"""
python part: the Python smbprotocol client against the share, once for each dialect: signing, encryption, files, folders,
a listing, rename, share modes, byte-range locks, and delete on close. Appends the rows common.sh describes to RESULTS.

Usage: pyclient.py RESULTS     Environment: SMB_HOST, SMB_PORT, SMB_SHARE, SMB_CREDFILE.
"""

import os
import sys
import uuid

from smbprotocol.connection import Connection, Dialects
from smbprotocol.exceptions import SMBResponseException
from smbprotocol.file_info import FileDispositionInformation, FileInformationClass, FileRenameInformation, FileStandardInformation
from smbprotocol.open import (CreateDisposition, CreateOptions, DirectoryAccessMask, FileAttributes, FilePipePrinterAccessMask, ImpersonationLevel,
                              Open, ShareAccess, SMB2LockElement, LockFlags, SMB2LockRequest, SMB2LockResponse, SMB2QueryInfoRequest,
                              SMB2QueryInfoResponse, SMB2SetInfoRequest)
from smbprotocol.session import Session
from smbprotocol.tree import TreeConnect

DIALECTS = (("2.0.2", Dialects.SMB_2_0_2), ("2.1", Dialects.SMB_2_1_0), ("3.0", Dialects.SMB_3_0_0), ("3.0.2", Dialects.SMB_3_0_2), ("3.1.1", Dialects.SMB_3_1_1))
SHARING_VIOLATION = 0xC0000043
LOCK_NOT_GRANTED = 0xC0000055
FILE_LOCK_CONFLICT = 0xC0000054
NAME_NOT_FOUND = 0xC0000034
READ_WRITE_DELETE = FilePipePrinterAccessMask.GENERIC_READ | FilePipePrinterAccessMask.GENERIC_WRITE | FilePipePrinterAccessMask.DELETE
SHARE_ALL = ShareAccess.FILE_SHARE_READ | ShareAccess.FILE_SHARE_WRITE | ShareAccess.FILE_SHARE_DELETE


def refused(status, action):
    try:
        action()
    except SMBResponseException as failure:
        if failure.status != status:
            raise AssertionError("status 0x%08X, expected 0x%08X" % (failure.status, status))
        return
    raise AssertionError("succeeded; status 0x%08X was expected" % status)


class Client:
    def __init__(self, dialect, user, password, encrypt):
        self.connection = Connection(uuid.uuid4(), os.environ["SMB_HOST"], int(os.environ["SMB_PORT"]), require_signing=True)
        self.connection.connect(dialect)
        self.session = Session(self.connection, user, password, require_encryption=encrypt, auth_protocol="ntlm")
        self.session.connect()
        self.tree = TreeConnect(self.session, r"\\%s\%s" % (os.environ["SMB_HOST"], os.environ["SMB_SHARE"]))
        self.tree.connect(require_secure_negotiate=dialect >= Dialects.SMB_3_0_0)

    def open(self, name, disposition=CreateDisposition.FILE_OPEN, access=READ_WRITE_DELETE, share=SHARE_ALL, options=CreateOptions.FILE_NON_DIRECTORY_FILE):
        handle = Open(self.tree, name)
        handle.create(ImpersonationLevel.Impersonation, access, FileAttributes.FILE_ATTRIBUTE_NORMAL, share, disposition, options)
        return handle

    def folder(self, name, disposition=CreateDisposition.FILE_OPEN):
        handle = Open(self.tree, name)
        handle.create(ImpersonationLevel.Impersonation, DirectoryAccessMask.GENERIC_READ | DirectoryAccessMask.DELETE, FileAttributes.FILE_ATTRIBUTE_DIRECTORY,
                      SHARE_ALL, disposition, CreateOptions.FILE_DIRECTORY_FILE)
        return handle

    def call(self, request, answer=None):
        sent = self.connection.send(request, self.session.session_id, self.tree.tree_connect_id)
        response = self.connection.receive(sent)
        if answer is not None:
            answer.unpack(response["data"].get_value())
        return answer

    def set_info(self, handle, info):
        request = SMB2SetInfoRequest()
        request["info_type"] = info.INFO_TYPE
        request["file_info_class"] = info.INFO_CLASS
        request["file_id"] = handle.file_id
        request["buffer"] = info
        self.call(request)

    def size(self, handle):
        request = SMB2QueryInfoRequest()
        request["info_type"] = FileStandardInformation.INFO_TYPE
        request["file_info_class"] = FileStandardInformation.INFO_CLASS
        request["file_id"] = handle.file_id
        request["output_buffer_length"] = 1024
        return self.call(request, SMB2QueryInfoResponse()).parse_buffer(FileStandardInformation)["end_of_file"].get_value()

    def lock(self, handle, offset, length, flags):
        element = SMB2LockElement()
        element["offset"] = offset
        element["length"] = length
        element["flags"] = flags
        request = SMB2LockRequest()
        request["file_id"] = handle.file_id
        request["locks"] = [element]
        self.call(request, SMB2LockResponse())

    def close(self):
        self.connection.disconnect(True)


def main():
    out = open(sys.argv[1], "w", encoding="utf-8")
    fields = dict(line.rstrip("\n").split("=", 1) for line in open(os.environ["SMB_CREDFILE"], encoding="utf-8"))
    user, password = "%s\\%s" % (fields["domain"], fields["username"]), fields["password"]

    def check(name, action):
        try:
            action()
            outcome, detail = "success", ""
        except Exception as failure:  # any error of the client is a result
            outcome, detail = "failure", ("%s: %s" % (type(failure).__name__, failure)).replace("\t", " ").replace("\n", " ")[:300]
        out.write("%s\t%s\t%s\n" % (name, outcome, detail))
        print("  %-60s %s %s" % (name, outcome, detail), flush=True)
        return outcome == "success"

    def same(got, want):
        if got != want:
            raise AssertionError("the bytes differ (%d read, %d expected)" % (len(got), len(want)))

    def equal(got, want):
        if got != want:
            raise AssertionError("%r, expected %r" % (got, want))

    for label, dialect in DIALECTS:
        prefix = "python.%s" % label
        encrypt = dialect >= Dialects.SMB_3_0_0
        clients = []
        if not check(prefix + (".connect-encrypted" if encrypt else ".connect-signed"), lambda: clients.extend(Client(dialect, user, password, encrypt) for _ in range(2))):
            for name in ("files", "locks", "share-modes"):
                out.write("%s.%s\tskip\tthe client could not connect\n" % (prefix, name))
            continue
        one, two = clients
        folder = "py-%s" % uuid.uuid4().hex[:8]
        path = folder + "\\data.bin"
        chunk = min(one.connection.max_write_size, one.connection.max_read_size, 65536)
        data = os.urandom(chunk * 3 + 17)
        parts = [(at, data[at:at + chunk]) for at in range(0, len(data), chunk)]
        check(prefix + ".mkdir", lambda: one.folder(folder, CreateDisposition.FILE_CREATE).close())

        def write():
            handle = one.open(path, CreateDisposition.FILE_CREATE)
            for at, part in parts:
                handle.write(part, at)
            handle.flush()
            handle.close()

        def read():
            handle = two.open(path)
            equal(two.size(handle), len(data))
            same(b"".join(handle.read(at, len(part)) for at, part in parts), data)
            handle.close()

        def names(want):
            handle = one.folder(folder)
            found = [e["file_name"].get_value().decode("utf-16-le") for e in handle.query_directory("*", FileInformationClass.FILE_NAMES_INFORMATION)]
            handle.close()
            equal(sorted(n for n in found if n not in (".", "..")), want)

        def rename():
            handle = one.open(path)
            info = FileRenameInformation()
            info["replace_if_exists"] = False
            info["file_name"] = folder + "\\renamed.bin"
            one.set_info(handle, info)
            handle.close()

        def share_modes():
            alone = one.open(path, share=0)
            refused(SHARING_VIOLATION, lambda: two.open(path))
            alone.close()
            two.open(path).close()

        def locks():
            held, other = one.open(path), two.open(path)
            now = LockFlags.SMB2_LOCKFLAG_FAIL_IMMEDIATELY
            one.lock(held, 0, 100, LockFlags.SMB2_LOCKFLAG_EXCLUSIVE_LOCK | now)
            refused(LOCK_NOT_GRANTED, lambda: two.lock(other, 50, 10, LockFlags.SMB2_LOCKFLAG_SHARED_LOCK | now))
            refused(FILE_LOCK_CONFLICT, lambda: other.write(b"x", 10))
            two.lock(other, 100, 10, LockFlags.SMB2_LOCKFLAG_EXCLUSIVE_LOCK | now)
            one.lock(held, 0, 100, LockFlags.SMB2_LOCKFLAG_UNLOCK)
            two.lock(other, 0, 100, LockFlags.SMB2_LOCKFLAG_EXCLUSIVE_LOCK | now)
            held.close()
            other.close()

        def delete():
            handle = one.open(folder + "\\renamed.bin")
            info = FileDispositionInformation()
            info["delete_pending"] = True
            one.set_info(handle, info)
            handle.close()
            refused(NAME_NOT_FOUND, lambda: two.open(folder + "\\renamed.bin"))

        check(prefix + ".write-flush", write)
        check(prefix + ".read-by-another-client", read)
        check(prefix + ".list", lambda: names(["data.bin"]))
        check(prefix + ".share-modes", share_modes)
        check(prefix + ".locks", locks)
        check(prefix + ".rename", rename)
        check(prefix + ".list-after-rename", lambda: names(["renamed.bin"]))
        check(prefix + ".delete", delete)
        for client in clients:
            try:
                client.close()
            except Exception as failure:
                print("  closing: %s" % failure)


if __name__ == "__main__":
    main()

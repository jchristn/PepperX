#!/usr/bin/env python3
"""List the previous versions of a file on a mount.cifs mount, one @GMT- time per line, newest first.

Asks the kernel client for them (the CIFS_ENUMERATE_SNAPSHOTS ioctl), which sends FSCTL_SRV_ENUMERATE_SNAPSHOTS to the
server: first for the size alone, as Windows does, then for the list.

Usage: versions.py FILE
"""
import fcntl
import os
import struct
import sys

CIFS_ENUMERATE_SNAPSHOTS = 0x800CCF06  # _IOR(0xCF, 6, struct smb_snapshot_array)


def ask(handle, count, size):
    """One request (count 0 asks for the size alone) with room for size bytes of names: (snapshots, returned, bytes needed, names)."""
    buffer = bytearray(12 + size)
    struct.pack_into("<III", buffer, 0, count, 0, size)
    fcntl.ioctl(handle, CIFS_ENUMERATE_SNAPSHOTS, buffer, True)
    total, returned, needed = struct.unpack_from("<III", buffer, 0)
    return total, returned, needed, bytes(buffer[12:])


def main():
    if len(sys.argv) != 2:
        sys.exit("usage: versions.py FILE")
    handle = os.open(sys.argv[1], os.O_RDONLY)
    try:
        total, returned, needed, _ = ask(handle, 0, 0)
        if total == 0:
            return
        if returned != 0:
            sys.exit(f"the size request returned {returned} names")
        total, returned, needed, names = ask(handle, total, needed + 16)
        found = [n for n in names[:needed].decode("utf-16-le").split("\0") if n]
        if len(found) != returned or returned != total:
            sys.exit(f"{total} snapshots, {returned} returned, {len(found)} names")
        print("\n".join(found))
    finally:
        os.close(handle)


if __name__ == "__main__":
    main()

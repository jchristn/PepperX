#!/usr/bin/env python3
"""
The lock holder and the competitor of the failover harness. Both write one JSON line per event to --log, with the time
before (t0) and after (t1) the call. All containers share one clock.

  locker.py hold    --file F --log L --stop S   lock F exclusively, then write 64-byte records in a loop until S exists.
                    Each record is sent to the server at once without a commit (sync_file_range), and every tenth write
                    is followed by fsync. An error ends the loop: a client that lost its lock must not go on writing.
  locker.py compete --file F --log L --stop S   try to take the same lock twice a second until granted, then hold it
                    until S exists.
"""

import argparse
import ctypes
import errno
import fcntl
import json
import os
import time

RECORD = 64
LOCK_BYTES = 1 << 30
SYNC_NOW = 1 | 2 | 4  # SYNC_FILE_RANGE_WAIT_BEFORE | WRITE | WAIT_AFTER
libc = ctypes.CDLL(None, use_errno=True)
libc.sync_file_range.argtypes = [ctypes.c_int, ctypes.c_int64, ctypes.c_int64, ctypes.c_uint]


def send(fd, offset, length):
    if libc.sync_file_range(fd, offset, length, SYNC_NOW) != 0:
        code = ctypes.get_errno()
        raise OSError(code, os.strerror(code))


def record(number):
    return (("record %010d " % number).ljust(RECORD - 1, ".") + "\n").encode()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("role", choices=("hold", "compete"))
    parser.add_argument("--file", required=True)
    parser.add_argument("--log", required=True)
    parser.add_argument("--stop", required=True)
    args = parser.parse_args()
    out = open(args.log, "w", buffering=1)

    def step(event, action, **fields):
        t0 = time.time()
        error = None
        try:
            action()
        except OSError as failure:
            error = errno.errorcode.get(failure.errno, str(failure.errno))
        out.write(json.dumps(dict(event=event, t0=round(t0, 3), t1=round(time.time(), 3), error=error, **fields)) + "\n")
        return error

    if args.role == "hold":
        fd = os.open(args.file, os.O_RDWR | os.O_CREAT, 0o666)
        if step("lock", lambda: fcntl.lockf(fd, fcntl.LOCK_EX, LOCK_BYTES, 0)):
            return
        number = 0
        while not os.path.exists(args.stop):
            def write():
                os.pwrite(fd, record(number), number * RECORD)
                send(fd, number * RECORD, RECORD)
            if step("write", write, n=number):
                return
            number += 1
            if number % 10 == 0 and step("fsync", lambda: os.fsync(fd), n=number):
                return
            time.sleep(0.05)
        if step("fsync", lambda: os.fsync(fd), n=number):
            return
        step("unlock", lambda: fcntl.lockf(fd, fcntl.LOCK_UN, LOCK_BYTES, 0))
        step("close", lambda: os.close(fd))
        return

    fd = os.open(args.file, os.O_RDWR)
    while not os.path.exists(args.stop):
        if step("try", lambda: fcntl.lockf(fd, fcntl.LOCK_EX | fcntl.LOCK_NB, LOCK_BYTES, 0)) is None:
            while not os.path.exists(args.stop):
                time.sleep(0.2)
            step("unlock", lambda: fcntl.lockf(fd, fcntl.LOCK_UN, LOCK_BYTES, 0))
            break
        time.sleep(0.5)


if __name__ == "__main__":
    main()

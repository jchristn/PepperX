#!/usr/bin/env python3
"""redis-py's Lock and Script helpers against PepperX. Both are built on Lua scripts.

    python3 tests/redis-py/locks.py --port 6379 --db 12

Through PepperX.Warden, set PEPPERX_RESP_USER and PEPPERX_RESP_PASSWORD. Keys have a fresh random prefix and are deleted.
"""

import argparse
import os
import sys
import threading
import uuid

import redis
from redis.exceptions import LockError, NoScriptError

parser = argparse.ArgumentParser()
parser.add_argument("--host", default="127.0.0.1")
parser.add_argument("--port", type=int, default=6379)
parser.add_argument("--db", type=int, default=0)
args = parser.parse_args()
prefix = "py" + uuid.uuid4().hex[:8] + ":"


def connect(protocol):
    return redis.Redis(
        host=args.host, port=args.port, db=args.db, protocol=protocol,
        username=os.environ.get("PEPPERX_RESP_USER"), password=os.environ.get("PEPPERX_RESP_PASSWORD"),
    )


def lock_cycle(r):
    lock = r.lock(prefix + "l", timeout=5)
    assert lock.acquire(blocking=False)
    assert not r.lock(prefix + "l", timeout=5).acquire(blocking=False)
    lock.extend(10)
    assert r.pttl(prefix + "l") > 10000
    lock.reacquire()
    assert r.pttl(prefix + "l") <= 5000
    lock.release()
    assert not r.exists(prefix + "l")


def stolen_lock(r):
    lock = r.lock(prefix + "s", timeout=5)
    lock.acquire()
    r.set(prefix + "s", "someone else")
    try:
        lock.release()
    except LockError:
        assert r.get(prefix + "s") == b"someone else"
        return
    raise AssertionError("released another owner's lock")


def contention(r):
    key = prefix + "n"
    r.set(key, 0)

    def work():
        for _ in range(10):
            with r.lock(prefix + "g", timeout=20, sleep=0.005):
                r.set(key, int(r.get(key)) + 1)

    threads = [threading.Thread(target=work) for _ in range(8)]
    for t in threads:
        t.start()
    for t in threads:
        t.join()
    assert r.get(key) == b"80", r.get(key)


def scripts(r):
    add = r.register_script("return redis.call('incrby', KEYS[1], ARGV[1])")
    r.script_flush()
    assert add(keys=[prefix + "c"], args=[5]) == 5, "NOSCRIPT then SCRIPT LOAD"
    pipe = r.pipeline(transaction=True)
    add(keys=[prefix + "c"], args=[1], client=pipe)
    add(keys=[prefix + "c"], args=[1], client=pipe)
    assert pipe.execute() == [6, 7]
    assert r.script_exists(add.sha, "0" * 40) == [True, False]
    try:
        r.evalsha("0" * 40, 0)
    except NoScriptError:
        return
    raise AssertionError("expected NOSCRIPT")


failed = 0
count = 0
for protocol in (2, 3):
    client = connect(protocol)
    for check in (lock_cycle, stolen_lock, contention, scripts):
        count += 1
        try:
            check(client)
            print("  PASS  RESP%d %s" % (protocol, check.__name__))
        except Exception as e:  # every failure is reported
            failed += 1
            print("  FAIL  RESP%d %s: %r" % (protocol, check.__name__, e))
        for key in client.scan_iter(prefix + "*"):
            client.delete(key)
print("%d passed, %d failed" % (count - failed, failed))
sys.exit(1 if failed else 0)

#!/usr/bin/env python3
"""redis-py's Lock and Script helpers against PepperX. Both are built on Lua scripts.

    python3 tests/redis-py/locks.py --port 6379 --db 12

With --peer host:port, the other owner of each lock and half of the workers connect there: the other node of a Durable
cluster. Without it, everything uses one address.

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
parser.add_argument("--peer", help="host:port of a second node")
args = parser.parse_args()
peer_host, _, peer_port = (args.peer or "%s:%d" % (args.host, args.port)).rpartition(":")
prefix = "py" + uuid.uuid4().hex[:8] + ":"


def connect(protocol, host, port):
    return redis.Redis(
        host=host, port=port, db=args.db, protocol=protocol,
        username=os.environ.get("PEPPERX_RESP_USER"), password=os.environ.get("PEPPERX_RESP_PASSWORD"),
    )


def lock_cycle(r, other):
    lock = r.lock(prefix + "l", timeout=5)
    assert lock.acquire(blocking=False)
    assert not other.lock(prefix + "l", timeout=5).acquire(blocking=False)
    lock.extend(10)
    assert other.pttl(prefix + "l") > 10000
    lock.reacquire()
    assert other.pttl(prefix + "l") <= 5000
    lock.release()
    assert not other.exists(prefix + "l")
    with other.lock(prefix + "l", timeout=5):
        assert lock.locked()


def stolen_lock(r, other):
    lock = r.lock(prefix + "s", timeout=5)
    lock.acquire()
    other.set(prefix + "s", "someone else")
    try:
        lock.release()
    except LockError:
        assert r.get(prefix + "s") == b"someone else"
        return
    raise AssertionError("released another owner's lock")


def contention(r, other):
    key = prefix + "n"
    r.set(key, 0)
    errors = []

    def work(c):
        try:
            for _ in range(10):
                with c.lock(prefix + "g", timeout=20, sleep=0.005):
                    c.set(key, int(c.get(key)) + 1)
        except Exception as e:  # a thread's own traceback would not fail the check
            errors.append(e)

    threads = [threading.Thread(target=work, args=(c,)) for c in (r, other) * 4]
    for t in threads:
        t.start()
    for t in threads:
        t.join()
    assert not errors, errors
    assert r.get(key) == b"80", r.get(key)


def scripts(r, other):
    add = r.register_script("return redis.call('incrby', KEYS[1], ARGV[1])")
    r.script_flush()
    assert add(keys=[prefix + "c"], args=[5]) == 5, "NOSCRIPT then SCRIPT LOAD"
    assert other.evalsha(add.sha, 1, prefix + "c", 0) == 5, "known on the other connection"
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
    client = connect(protocol, args.host, args.port)
    other = connect(protocol, peer_host, int(peer_port))
    for check in (lock_cycle, stolen_lock, contention, scripts):
        count += 1
        try:
            check(client, other)
            print("  PASS  RESP%d %s" % (protocol, check.__name__))
        except Exception as e:  # every failure is reported
            failed += 1
            print("  FAIL  RESP%d %s: %r" % (protocol, check.__name__, e))
        for key in client.scan_iter(prefix + "*"):
            client.delete(key)
print("%d passed, %d failed" % (count - failed, failed))
sys.exit(1 if failed else 0)

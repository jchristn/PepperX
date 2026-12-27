"""An administrator releases what the kernel client holds (archive/FILE_PROTOCOLS_PLAN.md FP16.6): lists it over REST, releases it, and checks
that nothing of the file is held any more and what the program that has the file open sees: nothing over NFSv3, EIO over NFSv4.

Usage: hold_release.py REST_URL CONTAINER MOUNT VERSION. Prints PASS and FAIL lines."""
import errno
import fcntl
import json
import os
import sys
import urllib.request

rest, container, mount, version = sys.argv[1:5]
v3 = version == "3"


def check(ok, what, detail=""):
    print(("PASS " if ok else "FAIL ") + version + " " + what + ("" if ok or not detail else " (" + str(detail) + ")"), flush=True)


def call(path, body):
    request = urllib.request.Request(rest + "/v1.0/admin/files/holds" + path, json.dumps(body).encode(), {"Content-Type": "application/json"})
    with urllib.request.urlopen(request, timeout=30) as answer:
        return json.load(answer)


def held(name):
    return [h for h in call("/enumerate", {"Containers": [container], "MaxResults": 1000})["Objects"] if h.get("Path") == name]


def result(action):
    try:
        action()
        return "ok"
    except OSError as error:
        return errno.errorcode.get(error.errno, str(error.errno))


for kind in ("Lock",) if v3 else ("Lock", "Open"):
    name = "hold-" + version + "-" + kind.lower()
    path = os.path.join(mount, name)
    with open(path, "wb") as file:
        file.write(b"0123456789")
    fd = os.open(path, os.O_RDWR)
    fcntl.lockf(fd, fcntl.LOCK_EX | fcntl.LOCK_NB, 10, 0)
    found = [h for h in held(name) if h["Kind"] == kind]
    check(len(found) == 1 and found[0]["Protocol"] == "Nfs", "release of the " + kind + ": listed", found)
    if found:
        answer = call("/release", {"Id": found[0]["Id"], "Reason": "linux-nfs harness"})
        check(answer["Released"] == 1, "release of the " + kind + ": released", answer)
        left = [h["Kind"] for h in held(name)]
        check("Lock" not in left and (kind == "Lock" or not left), "release of the " + kind + ": no longer held", left)
        os.posix_fadvise(fd, 0, 0, os.POSIX_FADV_DONTNEED)
        wrote = result(lambda: (os.pwrite(fd, b"X", 0), os.fsync(fd)))
        check(wrote == ("ok" if v3 else "EIO"), "release of the " + kind + ": a write under it is " + ("not noticed" if v3 else "EIO"), wrote)
    result(lambda: fcntl.lockf(fd, fcntl.LOCK_UN, 10, 0))
    result(lambda: os.close(fd))

    def anew():
        again = os.open(path, os.O_RDWR)
        fcntl.lockf(again, fcntl.LOCK_EX | fcntl.LOCK_NB, 10, 0)
        os.pwrite(again, b"Y", 0)
        os.fsync(again)
        os.close(again)

    after = result(anew)
    check(after == "ok", "release of the " + kind + ": opened, locked, and written anew", after)
    os.unlink(path)

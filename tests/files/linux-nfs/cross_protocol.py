#!/usr/bin/env python3
"""
cross_protocol.py S3_URL BUCKET MOUNT_DIR LABEL - cross-protocol checks between a Linux kernel NFS mount and the
PepperX S3 listener (anonymous, path style), in both directions:

  nfs-to-s3-commit  write through the mount with fsync (COMMIT), read the key over S3, compare
  nfs-to-s3-close   write through the mount and close (no fsync), read the key over S3, compare
  nfs-overwrite     overwrite in place through the mount, read over S3, compare
  s3-to-nfs-new     PUT a new key over S3, open and read it through the mount, compare
  s3-to-nfs-replace PUT over a file the mount has read before, reopen through the mount, compare (close-to-open)
  s3-delete-nfs     DELETE over S3, the name is gone from the mount

Prints one "PASS name" or "FAIL name: reason" line each; exits 0 when all pass. Python 3 standard library only.
"""

import os
import sys
import time
import urllib.request
import urllib.error


def s3(method, url, data=None):
    req = urllib.request.Request(url, data=data, method=method)
    try:
        with urllib.request.urlopen(req, timeout=30) as r:
            return r.status, r.read()
    except urllib.error.HTTPError as e:
        return e.code, e.read()


def main():
    base, bucket, mount, label = sys.argv[1].rstrip("/"), sys.argv[2], sys.argv[3], sys.argv[4]
    folder = "xp-" + label.replace(".", "")
    os.makedirs(os.path.join(mount, folder), exist_ok=True)
    results = []

    def check(name, ok, why=""):
        results.append(ok)
        print(("PASS " if ok else "FAIL ") + label + " " + name + ("" if ok else ": " + why), flush=True)

    def key(name):
        return folder + "/" + name

    def url(name):
        return base + "/" + bucket + "/" + key(name)

    data = os.urandom(300000)
    path = os.path.join(mount, folder, "commit.bin")
    with open(path, "wb") as f:
        f.write(data)
        f.flush()
        os.fsync(f.fileno())
        status, body = s3("GET", url("commit.bin"))
    check("nfs-to-s3-commit", status == 200 and body == data, "HTTP %d, %d bytes" % (status, len(body)))

    data = os.urandom(70000)
    with open(os.path.join(mount, folder, "close.bin"), "wb") as f:
        f.write(data)
    status, body = s3("GET", url("close.bin"))
    check("nfs-to-s3-close", status == 200 and body == data, "HTTP %d, %d bytes" % (status, len(body)))

    with open(os.path.join(mount, folder, "close.bin"), "r+b") as f:
        f.seek(1000)
        f.write(b"PEPPERX")
    expect = data[:1000] + b"PEPPERX" + data[1007:]
    status, body = s3("GET", url("close.bin"))
    check("nfs-overwrite", status == 200 and body == expect, "HTTP %d, %d bytes" % (status, len(body)))

    data = os.urandom(50000)
    status, _ = s3("PUT", url("from-s3.bin"), data)
    got = b""
    if status == 200:
        with open(os.path.join(mount, folder, "from-s3.bin"), "rb") as f:
            got = f.read()
    check("s3-to-nfs-new", status == 200 and got == data, "PUT HTTP %d, read %d bytes" % (status, len(got)))

    # Same size, different bytes: only the change attribute (or mtime) tells the client the file changed.
    time.sleep(1.1)
    replaced = os.urandom(50000)
    status, _ = s3("PUT", url("from-s3.bin"), replaced)
    got = b""
    if status == 200:
        with open(os.path.join(mount, folder, "from-s3.bin"), "rb") as f:
            got = f.read()
    check("s3-to-nfs-replace", status == 200 and got == replaced, "PUT HTTP %d, read %s" % (status, "old bytes" if got == data else "%d bytes" % len(got)))

    status, _ = s3("DELETE", url("from-s3.bin"))
    gone = False
    deadline = time.time() + 5
    while time.time() < deadline:
        if not os.path.exists(os.path.join(mount, folder, "from-s3.bin")):
            gone = True
            break
        time.sleep(0.25)
    check("s3-delete-nfs", status in (200, 204) and gone, "DELETE HTTP %d, still visible after 5 s" % status)

    sys.exit(0 if all(results) else 1)


if __name__ == "__main__":
    main()

#!/usr/bin/env python3
"""Shared fixtures for the S3 client conformance matrix (S3_IMPROVEMENTS_PLAN.md S26).

Two fixtures are expensive to build, so s3_conformance_matrix.py builds each once per target and every client script
reads the same one:

- a large object (3 GiB by default) that each client downloads with one GetObject and checks by SHA-256 (S02);
- more buckets than one ListBuckets page used to hold (1,005 by default, under one prefix), which each client lists
  its own way: in one call, as rclone, s3cmd, and mc do, or paged with max-buckets, as the AWS CLI and the SDKs can
  (S04).

Usage (with boto3 installed, see BOTO3_VERSION in tests/clients.env):

    python3 -I tests/s3-conformance/s3_fixtures.py large --endpoint URL --bucket B --key K --size BYTES
    python3 -I tests/s3-conformance/s3_fixtures.py buckets --endpoint URL --prefix P --count N
    python3 -I tests/s3-conformance/s3_fixtures.py cleanup --endpoint URL [--bucket B] [--prefix P]

The large object is written by boto3's upload_fileobj at its default settings (multipart, a CRC checksum per part), or
with --single-put by one put_object, from a generated stream, so nothing of that size touches the disk. Each MiB is a random block with its index written
into its first eight bytes, so no two parts are alike. "large" and "buckets" print one JSON line with what they made.

Keys come from PEPPERX_S3_ACCESS_KEY and PEPPERX_S3_SECRET_KEY (default pepperx and pepperx). Exits 0 on success,
1 on a failure, 2 on bad arguments, and 3 when boto3 is not installed.
"""

import argparse
import concurrent.futures
import hashlib
import json
import os
import sys

try:
    import boto3
    from boto3.s3.transfer import TransferConfig
    from botocore.config import Config
except ImportError:
    print("SKIP: boto3 is not installed", file=sys.stderr)
    sys.exit(3)

MIB = 1024 * 1024


class GeneratedStream:
    """A seekable, read-only stream of `size` bytes: MiB n is one random block with n in its first eight bytes."""

    def __init__(self, size, block=None):
        self.size = size
        self.position = 0
        self.block = bytearray(block if block is not None else os.urandom(MIB))

    def read(self, count=-1):
        if count is None or count < 0:
            count = self.size - self.position
        count = max(0, min(count, self.size - self.position))
        out = bytearray()
        while len(out) < count:
            index, offset = divmod(self.position, MIB)
            self.block[0:8] = index.to_bytes(8, "big")
            take = min(MIB - offset, count - len(out))
            out += self.block[offset:offset + take]
            self.position += take
        return bytes(out)

    def seek(self, offset, whence=0):
        base = {0: 0, 1: self.position, 2: self.size}[whence]
        self.position = max(0, min(self.size, base + offset))
        return self.position

    def tell(self):
        return self.position

    def readable(self):
        return True

    def seekable(self):
        return True

    def sha256(self):
        """The SHA-256 of the whole content, computed from a copy so the stream's position is left alone."""
        copy = GeneratedStream(self.size, self.block)
        digest = hashlib.sha256()
        while True:
            chunk = copy.read(8 * MIB)
            if not chunk:
                return digest.hexdigest()
            digest.update(chunk)

    def __len__(self):
        return self.size


def client(args):
    return boto3.client(
        "s3",
        endpoint_url=args.endpoint,
        aws_access_key_id=os.environ.get("PEPPERX_S3_ACCESS_KEY") or "pepperx",
        aws_secret_access_key=os.environ.get("PEPPERX_S3_SECRET_KEY") or "pepperx",
        config=Config(region_name=args.region, s3={"addressing_style": "path"},
                      retries={"max_attempts": 3, "mode": "standard"}, max_pool_connections=32,
                      read_timeout=300),
    )


def large(args):
    s3 = client(args)
    s3.create_bucket(Bucket=args.bucket)
    stream = GeneratedStream(args.size)
    sha256 = stream.sha256()
    if args.single_put:
        # One PutObject of the whole object, for trying a single large request by hand (the matrix does not use it).
        # Over plain HTTP boto3 signs the payload's SHA-256, which S3Server (through 8.3.3) verifies by buffering the
        # whole body in one array, so a body over about 2 GiB is refused by an authenticated node with 400
        # EntityTooLarge (it was a silent 500 before; see the L4 Log). Over HTTPS boto3 sends UNSIGNED-PAYLOAD and the
        # object is stored.
        s3.put_object(Bucket=args.bucket, Key=args.key, Body=stream, ContentLength=args.size)
    else:
        config = TransferConfig(multipart_threshold=64 * MIB, multipart_chunksize=64 * MIB, max_concurrency=8)
        s3.upload_fileobj(stream, args.bucket, args.key, Config=config)
    head = s3.head_object(Bucket=args.bucket, Key=args.key)
    if head["ContentLength"] != args.size:
        raise RuntimeError("HeadObject reports %d bytes, expected %d" % (head["ContentLength"], args.size))
    print(json.dumps({"bucket": args.bucket, "key": args.key, "size": args.size, "sha256": sha256}))


def buckets(args):
    s3 = client(args)
    names = ["%s%04d" % (args.prefix, i) for i in range(args.count)]
    with concurrent.futures.ThreadPoolExecutor(max_workers=16) as pool:
        list(pool.map(lambda name: s3.create_bucket(Bucket=name), names))
    print(json.dumps({"prefix": args.prefix, "count": len(names)}))


def empty_and_delete(s3, bucket):
    try:
        for page in s3.get_paginator("list_object_versions").paginate(Bucket=bucket):
            for v in page.get("Versions", []) + page.get("DeleteMarkers", []):
                s3.delete_object(Bucket=bucket, Key=v["Key"], VersionId=v["VersionId"])
        for page in s3.get_paginator("list_multipart_uploads").paginate(Bucket=bucket):
            for u in page.get("Uploads", []):
                s3.abort_multipart_upload(Bucket=bucket, Key=u["Key"], UploadId=u["UploadId"])
        s3.delete_bucket(Bucket=bucket)
    except s3.exceptions.NoSuchBucket:
        pass


def cleanup(args):
    s3 = client(args)
    targets = []
    if args.bucket:
        targets.append(args.bucket)
    if args.prefix:
        token = None
        while True:
            page = s3.list_buckets(Prefix=args.prefix, MaxBuckets=1000, **({"ContinuationToken": token} if token else {}))
            targets.extend(b["Name"] for b in page.get("Buckets", []))
            token = page.get("ContinuationToken")
            if not token:
                break
    with concurrent.futures.ThreadPoolExecutor(max_workers=16) as pool:
        list(pool.map(lambda name: empty_and_delete(s3, name), targets))
    print(json.dumps({"deleted": len(targets)}))


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("command", choices=["large", "buckets", "cleanup"])
    parser.add_argument("--endpoint", required=True, help="S3 endpoint")
    parser.add_argument("--region", default="us-west-1")
    parser.add_argument("--bucket", help="large: the bucket to create; cleanup: a bucket to empty and delete")
    parser.add_argument("--key", default="large.bin", help="large: the object key (default large.bin)")
    parser.add_argument("--size", type=int, default=3 * 1024 * MIB, help="large: bytes (default 3 GiB)")
    parser.add_argument("--single-put", action="store_true", help="large: one PutObject instead of a multipart upload")
    parser.add_argument("--prefix", help="buckets: the name prefix; cleanup: delete every bucket with it")
    parser.add_argument("--count", type=int, default=1005, help="buckets: how many (default 1005)")
    args = parser.parse_args()
    args.endpoint = args.endpoint.rstrip("/")
    if args.command == "large" and (not args.bucket or args.size < 1):
        parser.error("large needs --bucket and a positive --size")
    if args.command == "buckets" and (not args.prefix or args.count < 1):
        parser.error("buckets needs --prefix and a positive --count")
    try:
        {"large": large, "buckets": buckets, "cleanup": cleanup}[args.command](args)
    except Exception as e:  # noqa: BLE001 - one line for the caller's log
        print("%s failed: %s: %s" % (args.command, type(e).__name__, e), file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())

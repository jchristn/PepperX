#!/usr/bin/env python3
"""boto3 upload modes check for PepperX (S3_IMPROVEMENTS_PLAN.md S05).

boto3 at its default settings sends a CRC checksum with every upload. Over plain HTTP it signs the payload and sends
the checksum in a header; over HTTPS it streams the body as aws-chunked with the checksum in a trailer
(x-amz-content-sha256 STREAMING-UNSIGNED-PAYLOAD-TRAILER). This script uploads with put_object and with
upload_fileobj (multipart), reads each object back byte for byte, and records the x-amz-content-sha256 values boto3
sent. With --expect-trailer it also requires that a trailer mode was used, which is how the HTTPS leg (through Warden)
proves it exercised trailers.

Usage:
  python3 -I tests/boto3/s3_trailers.py --endpoint https://127.0.0.1:9000 --expect-trailer

Virtual-hosted addressing (S17), with a base domain of s3.localhost and no DNS for it:
  python3 -I tests/boto3/s3_trailers.py --endpoint https://s3.localhost:9000 --addressing virtual --resolve-loopback

Keys come from PEPPERX_S3_ACCESS_KEY and PEPPERX_S3_SECRET_KEY (default pepperx and pepperx). A private CA for the
endpoint's certificate goes in AWS_CA_BUNDLE. Exits 0 when every check passes, 1 on a failure, 2 on bad arguments,
and 3 when boto3 is not installed.
"""

import argparse
import io
import os
import socket
import sys
import urllib.parse
import uuid

try:
    import boto3
    from boto3.s3.transfer import TransferConfig
    from botocore.config import Config
except ImportError as e:
    print("SKIP: boto3 is not installed (" + str(e) + ")")
    sys.exit(3)


def resolve_loopback(base):
    """Send the base host and every name under it ({bucket}.{base}) to 127.0.0.1, for virtual-hosted tests."""
    real = socket.getaddrinfo
    base = (base or "").lower()

    def getaddrinfo(host, *rest, **kwargs):
        name = host.decode() if isinstance(host, bytes) else (host or "")
        if base and (name.lower() == base or name.lower().endswith("." + base)):
            host = "127.0.0.1"
        return real(host, *rest, **kwargs)

    socket.getaddrinfo = getaddrinfo


def main():
    parser = argparse.ArgumentParser(description="boto3 upload modes check for PepperX (S05)")
    parser.add_argument("--endpoint", default="http://127.0.0.1:8001")
    parser.add_argument("--region", default="us-west-1")
    parser.add_argument("--expect-trailer", action="store_true", help="require a STREAMING-...-TRAILER upload")
    parser.add_argument("--addressing", choices=["path", "virtual"], default="path", help="S3 addressing style (S17)")
    parser.add_argument("--resolve-loopback", action="store_true",
                        help="resolve the endpoint's host and every name under it to 127.0.0.1")
    args = parser.parse_args()
    if args.resolve_loopback:
        resolve_loopback(urllib.parse.urlsplit(args.endpoint).hostname)

    s3 = boto3.client(
        "s3",
        endpoint_url=args.endpoint,
        region_name=args.region,
        aws_access_key_id=os.environ.get("PEPPERX_S3_ACCESS_KEY", "pepperx"),
        aws_secret_access_key=os.environ.get("PEPPERX_S3_SECRET_KEY", "pepperx"),
        config=Config(s3={"addressing_style": args.addressing}, retries={"max_attempts": 1}),
    )

    modes = []

    def record(request, **kwargs):
        value = request.headers.get("x-amz-content-sha256")
        if value is not None:
            modes.append(value.decode() if isinstance(value, bytes) else value)

    s3.meta.events.register("before-send.s3.*", record)

    passed = 0
    failed = 0
    bucket = "b3tr" + uuid.uuid4().hex[:12]

    def check(label, fn):
        nonlocal passed, failed
        try:
            fn()
            passed += 1
            print("[PASS] " + label)
        except Exception as e:  # noqa: BLE001 - report every failure the same way
            failed += 1
            print("[FAIL] " + label)
            print("       " + str(e).splitlines()[0] if str(e) else "       " + type(e).__name__)

    small = os.urandom(1024 * 1024 + 3)
    big = os.urandom(12 * 1024 * 1024 + 5)

    def put_object():
        put = s3.put_object(Bucket=bucket, Key="small.bin", Body=small)
        sent = [k for k in ("ChecksumCRC32", "ChecksumCRC32C", "ChecksumCRC64NVME", "ChecksumSHA1", "ChecksumSHA256") if put.get(k)]
        if not sent:
            raise AssertionError("no checksum in the PutObject response (S10)")
        reply = s3.get_object(Bucket=bucket, Key="small.bin", ChecksumMode="ENABLED")
        got = reply["Body"].read()
        if got != small:
            raise AssertionError("bytes differ: " + str(len(got)) + " read, " + str(len(small)) + " sent")
        if reply.get(sent[0]) != put.get(sent[0]):
            raise AssertionError(sent[0] + " on GetObject " + str(reply.get(sent[0])) + " differs from PutObject's " + str(put.get(sent[0])))

    def upload_fileobj():
        s3.upload_fileobj(io.BytesIO(big), bucket, "big.bin", Config=TransferConfig(multipart_threshold=8 * 1024 * 1024, multipart_chunksize=5 * 1024 * 1024))
        got = s3.get_object(Bucket=bucket, Key="big.bin")["Body"].read()
        if got != big:
            raise AssertionError("bytes differ: " + str(len(got)) + " read, " + str(len(big)) + " sent")

    def trailer_used():
        if not any(m.startswith("STREAMING-") and m.endswith("-TRAILER") for m in modes):
            raise AssertionError("no trailer mode was sent: " + ", ".join(sorted(set(modes))))

    try:
        s3.create_bucket(Bucket=bucket)
        check("put_object at defaults round trip, its checksum returned by PutObject and validated on GetObject (S10)", put_object)
        check("upload_fileobj at defaults (12 MiB, multipart) round trip", upload_fileobj)
        if args.expect_trailer:
            check("a STREAMING-...-TRAILER mode was sent", trailer_used)
    finally:
        try:
            for key in ("small.bin", "big.bin"):
                s3.delete_object(Bucket=bucket, Key=key)
            s3.delete_bucket(Bucket=bucket)
        except Exception as e:  # noqa: BLE001 - cleanup is best effort
            print("cleanup: " + str(e))

    print("x-amz-content-sha256 sent: " + ", ".join(sorted(set(m if m.startswith("STREAMING-") or m == "UNSIGNED-PAYLOAD" else "<hex digest>" for m in modes))))
    print(str(passed) + " passed, " + str(failed) + " failed")
    return 0 if failed == 0 else 1


if __name__ == "__main__":
    sys.exit(main())

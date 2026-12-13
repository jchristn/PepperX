#!/usr/bin/env python3
"""boto3 multipart checksums check for PepperX (S3_IMPROVEMENTS_PLAN.md S11).

upload_file uploads a large file in parts at boto3's default checksum settings and with each ChecksumAlgorithm boto3
can compute (CRC32, SHA1, and SHA256 always; CRC32C and CRC64NVME when awscrt is installed); download_file and
get_object with ChecksumMode ENABLED read it back (botocore validates a full-object checksum and skips a composite
one, which ends in -N), part 2 is read with PartNumber and its checksum compared with the part's own, and the
low-level create_multipart_upload with ChecksumType FULL_OBJECT gets a CRC32 combined from the parts that equals the
CRC32 of the whole file (computed here with zlib).

Usage:
  python3 -I tests/boto3/s3_multipart_checksums.py --endpoint http://127.0.0.1:8001 [--size-mib 200]

Keys come from PEPPERX_S3_ACCESS_KEY and PEPPERX_S3_SECRET_KEY (default pepperx and pepperx). A private CA for the
endpoint's certificate goes in AWS_CA_BUNDLE. Exits 0 when every check passes, 1 on a failure, 2 on bad arguments,
and 3 when boto3 is not installed.
"""

import argparse
import base64
import hashlib
import os
import sys
import tempfile
import uuid
import zlib

try:
    import boto3
    from boto3.s3.transfer import TransferConfig
    from botocore.config import Config
except ImportError as e:
    print("SKIP: boto3 is not installed (" + str(e) + ")")
    sys.exit(3)

try:
    import awscrt  # noqa: F401  (botocore computes CRC32C and CRC64NVME with it)
    HAVE_CRT = True
except ImportError:
    HAVE_CRT = False

RESULTS = {"passed": 0, "failed": 0}


def check(name, ok, detail=""):
    if ok:
        RESULTS["passed"] += 1
        print("PASS " + name)
    else:
        RESULTS["failed"] += 1
        print("FAIL " + name + (": " + str(detail) if detail else ""))


def crc32_b64(data):
    return base64.b64encode(zlib.crc32(data).to_bytes(4, "big")).decode()


def checksum_of(response):
    for name in ("ChecksumCRC32", "ChecksumCRC32C", "ChecksumCRC64NVME", "ChecksumSHA1", "ChecksumSHA256"):
        if response.get(name):
            return name, response[name]
    return None, None


def main():
    parser = argparse.ArgumentParser(description="boto3 multipart checksums check for PepperX (S11)")
    parser.add_argument("--endpoint", default="http://127.0.0.1:8001")
    parser.add_argument("--region", default="us-west-1")
    parser.add_argument("--size-mib", type=int, default=200)
    args = parser.parse_args()
    if args.size_mib < 11:
        print("--size-mib must be at least 11 (three parts)")
        return 2

    s3 = boto3.client(
        "s3",
        endpoint_url=args.endpoint,
        region_name=args.region,
        aws_access_key_id=os.environ.get("PEPPERX_S3_ACCESS_KEY", "pepperx"),
        aws_secret_access_key=os.environ.get("PEPPERX_S3_SECRET_KEY", "pepperx"),
        config=Config(s3={"addressing_style": "path"}, retries={"max_attempts": 1}),
    )

    bucket = "s11py" + uuid.uuid4().hex[:12]
    size = args.size_mib * 1024 * 1024
    part_size = max(8 * 1024 * 1024, -(-size // 20))
    data = os.urandom(size)
    digest = hashlib.sha256(data).hexdigest()
    transfer = TransferConfig(multipart_threshold=part_size, multipart_chunksize=part_size)
    work = tempfile.mkdtemp(prefix="pepperx-s11-")
    source = os.path.join(work, "up.bin")
    with open(source, "wb") as f:
        f.write(data)
    keys = []

    algorithms = [None, "CRC32", "SHA1", "SHA256"] + (["CRC32C", "CRC64NVME"] if HAVE_CRT else [])
    if not HAVE_CRT:
        print("NOTE: awscrt is not installed, so CRC32C and CRC64NVME uploads are not checked")
    try:
        s3.create_bucket(Bucket=bucket)
        for algorithm in algorithms:
            label = algorithm or "default"
            key = "upload-" + label.lower()
            keys.append(key)
            try:
                extra = {"ChecksumAlgorithm": algorithm} if algorithm else None
                s3.upload_file(source, bucket, key, ExtraArgs=extra, Config=transfer)
                head = s3.head_object(Bucket=bucket, Key=key, ChecksumMode="ENABLED")
                name, value = checksum_of(head)
                check(label + ": upload_file stores a checksum", name is not None, head)
                if algorithm:
                    check(label + ": of the forced algorithm", name == "Checksum" + algorithm, name)
                check(label + ": with its type", head.get("ChecksumType") in ("COMPOSITE", "FULL_OBJECT"), head.get("ChecksumType"))
                out = os.path.join(work, key + ".out")
                s3.download_file(bucket, key, out, Config=transfer)
                with open(out, "rb") as f:
                    check(label + ": download_file returns the bytes", hashlib.sha256(f.read()).hexdigest() == digest)
                get = s3.get_object(Bucket=bucket, Key=key, ChecksumMode="ENABLED")
                check(label + ": get_object (validated) returns the bytes", hashlib.sha256(get["Body"].read()).hexdigest() == digest)
                part = s3.get_object(Bucket=bucket, Key=key, PartNumber=2, ChecksumMode="ENABLED")
                body = part["Body"].read()
                check(label + ": part 2 is the second part", body == data[part_size:part_size + len(body)] and len(body) > 0)
                part_name, part_value = checksum_of(part)
                check(label + ": part 2 reports its own checksum", part_name == name and part_value and "-" not in part_value, part_value)
                if part_name == "ChecksumCRC32":
                    check(label + ": part 2's CRC32 is the part's", part_value == crc32_b64(body), part_value)
            except Exception as e:  # noqa: BLE001  (report and go on)
                check(label + ": upload and download", False, type(e).__name__ + ": " + str(e))

        # Low level: a FULL_OBJECT CRC32 upload gets the CRC32 of the whole object, combined from the parts.
        key = "full-crc32"
        keys.append(key)
        try:
            created = s3.create_multipart_upload(Bucket=bucket, Key=key, ChecksumAlgorithm="CRC32", ChecksumType="FULL_OBJECT")
            check("FULL_OBJECT: create_multipart_upload returns the algorithm and type",
                  created.get("ChecksumAlgorithm") == "CRC32" and created.get("ChecksumType") == "FULL_OBJECT", created)
            cuts = [0, 5 * 1024 * 1024, 10 * 1024 * 1024 + 7, 11 * 1024 * 1024]
            parts = []
            for i in range(3):
                piece = data[cuts[i]:cuts[i + 1]]
                up = s3.upload_part(Bucket=bucket, Key=key, UploadId=created["UploadId"], PartNumber=i + 1, Body=piece, ChecksumAlgorithm="CRC32")
                check("FULL_OBJECT: upload_part %d returns its CRC32" % (i + 1), up.get("ChecksumCRC32") == crc32_b64(piece), up.get("ChecksumCRC32"))
                parts.append({"PartNumber": i + 1, "ETag": up["ETag"], "ChecksumCRC32": up["ChecksumCRC32"]})
            done = s3.complete_multipart_upload(Bucket=bucket, Key=key, UploadId=created["UploadId"], MultipartUpload={"Parts": parts})
            whole = crc32_b64(data[:cuts[3]])
            check("FULL_OBJECT: the combined CRC32 is the whole object's", done.get("ChecksumCRC32") == whole and done.get("ChecksumType") == "FULL_OBJECT",
                  str(done.get("ChecksumCRC32")) + " != " + whole)
            get = s3.get_object(Bucket=bucket, Key=key, ChecksumMode="ENABLED")
            check("FULL_OBJECT: get_object validates it", get["Body"].read() == data[:cuts[3]] and get.get("ChecksumCRC32") == whole)
        except Exception as e:  # noqa: BLE001
            check("FULL_OBJECT", False, type(e).__name__ + ": " + str(e))
    finally:
        for key in keys:
            try:
                s3.delete_object(Bucket=bucket, Key=key)
            except Exception:  # noqa: BLE001
                pass
        try:
            s3.delete_bucket(Bucket=bucket)
        except Exception:  # noqa: BLE001
            pass
        for name in os.listdir(work):
            os.remove(os.path.join(work, name))
        os.rmdir(work)

    print("%d passed, %d failed" % (RESULTS["passed"], RESULTS["failed"]))
    return 0 if RESULTS["failed"] == 0 else 1


if __name__ == "__main__":
    sys.exit(main())

#!/usr/bin/env python3
"""boto3 S3 conformance check for PepperX (S3_IMPROVEMENTS_PLAN.md S01.3).

Drives the S3 listener with boto3 at its default settings, which is what consumers run: since boto3 1.36 the client
sends a CRC checksum with every upload (in a header, or as a trailer over an aws-chunked body) and validates a
checksum on download when the server returns one. Nothing here turns those defaults off.

Two kinds of check:

- PASS checks are behavior PepperX supports today. A failure is a regression.
- GAP checks record today's behavior for a gap in S3_IMPROVEMENTS_PLAN.md (the item ID is printed). They pass while
  today's behavior holds. When an item changes the behavior, its check fails with "behavior changed", and the item
  flips the check into a PASS check for the new behavior.

Usage (the version is pinned as BOTO3_VERSION in tests/clients.env):

    python3 -m venv .venv && .venv/bin/pip install boto3==<BOTO3_VERSION>
    .venv/bin/python tests/boto3/s3_conformance.py --endpoint http://127.0.0.1:8001

Virtual-hosted addressing (S17), against a node with S3.BaseDomains ["s3.localhost"]:

    .venv/bin/python tests/boto3/s3_conformance.py --endpoint http://s3.localhost:8001 --addressing virtual --resolve-loopback

Through PepperX.Warden, which refuses Signature Version 2 (D7), --warden expects boto3's default (SigV2) presigned URL
to be refused with 403 and presigns the response-* check with SigV4 instead.

The shared fixtures of tests/s3-conformance/s3_conformance_matrix.py (S26), when given:

    --large-object BUCKET/KEY --large-size BYTES --large-sha256 HEX
        read the object with one get_object, streaming, and compare its length and SHA-256 (3 GiB in the matrix, S02)
    --bucket-fixture PREFIX --bucket-fixture-count N
        list_buckets without MaxBuckets returns all N buckets under the prefix, and the list_buckets paginator with
        MaxBuckets 100 returns them too, in order (S04)

Keys come from the environment, never the command line: PEPPERX_S3_ACCESS_KEY and PEPPERX_S3_SECRET_KEY (default
pepperx and pepperx). Every bucket starts with a random prefix and is deleted at the end. Exits 0 when every check
passes, 1 on a failure, 2 on bad arguments, and 3 when boto3 is not installed.
"""

import argparse
import base64
import hashlib
import os
import socket
import sys
import traceback
import urllib.error
import urllib.parse
import urllib.request
import uuid

try:
    import boto3
    import botocore
    from boto3.s3.transfer import TransferConfig
    from botocore.config import Config
    from botocore.exceptions import ClientError
except ImportError as exc:  # pragma: no cover
    print("SKIP: boto3 is not installed: python3 -m pip install boto3 (" + str(exc) + ")", file=sys.stderr)
    sys.exit(3)


class Mismatch(Exception):
    """A response differed from the expected value."""


def eq(label, actual, expected):
    if actual != expected:
        raise Mismatch("%s: expected %r, got %r" % (label, expected, actual))


def truthy(label, value):
    if not value:
        raise Mismatch("%s: expected a true value, got %r" % (label, value))


def error_of(fn):
    """Run fn and return (status, code) of the ClientError it raises, or None when it succeeds."""
    try:
        fn()
    except ClientError as e:
        return (e.response.get("ResponseMetadata", {}).get("HTTPStatusCode"), e.response.get("Error", {}).get("Code"))
    return None


class Run:
    def __init__(self, args):
        self.args = args
        self.passed = 0
        self.failed = 0
        self.failures = []
        self.buckets = []
        config = Config(region_name=args.region, s3={"addressing_style": args.addressing}, retries={"max_attempts": 1})
        self.s3 = boto3.client(
            "s3",
            endpoint_url=args.endpoint,
            aws_access_key_id=os.environ.get("PEPPERX_S3_ACCESS_KEY") or "pepperx",
            aws_secret_access_key=os.environ.get("PEPPERX_S3_SECRET_KEY") or "pepperx",
            config=config,
        )
        self.authenticated = self.unsigned_status(args.endpoint + "/") == 403

    def v4(self):
        """A client that presigns with Signature Version 4."""
        return boto3.client("s3", endpoint_url=self.args.endpoint,
                            aws_access_key_id=os.environ.get("PEPPERX_S3_ACCESS_KEY") or "pepperx",
                            aws_secret_access_key=os.environ.get("PEPPERX_S3_SECRET_KEY") or "pepperx",
                            config=Config(region_name=self.args.region, signature_version="s3v4", s3={"addressing_style": self.args.addressing}))

    @staticmethod
    def unsigned_status(url):
        try:
            with urllib.request.urlopen(url, timeout=30) as response:
                return response.status
        except urllib.error.HTTPError as e:
            return e.code

    def check(self, label, fn):
        try:
            fn()
            self.passed += 1
            print("[PASS] " + label)
        except Exception as e:  # noqa: BLE001 - every failure is reported
            self.failed += 1
            self.failures.append(label)
            print("[FAIL] " + label)
            print("       " + str(e).splitlines()[0] if str(e) else "       " + type(e).__name__)
            if self.args.verbose:
                traceback.print_exc()

    def gap(self, item, label, fn):
        """A check of today's behavior for a gap that item will change."""
        try:
            fn()
            self.passed += 1
            print("[PASS] [GAP %s] %s" % (item, label))
        except Exception as e:  # noqa: BLE001
            self.failed += 1
            self.failures.append("%s (%s)" % (label, item))
            print("[FAIL] [GAP %s] %s: behavior changed; %s should flip this check" % (item, label, item))
            print("       " + (str(e).splitlines()[0] if str(e) else type(e).__name__))

    def bucket(self):
        name = "boto" + uuid.uuid4().hex[:12]
        self.s3.create_bucket(Bucket=name)
        self.buckets.append(name)
        return name

    def cleanup(self):
        for bucket in self.buckets:
            try:
                versions = self.s3.list_object_versions(Bucket=bucket)
                for v in versions.get("Versions", []) + versions.get("DeleteMarkers", []):
                    self.s3.delete_object(Bucket=bucket, Key=v["Key"], VersionId=v["VersionId"])
                for upload in self.s3.list_multipart_uploads(Bucket=bucket).get("Uploads", []):
                    self.s3.abort_multipart_upload(Bucket=bucket, Key=upload["Key"], UploadId=upload["UploadId"])
                self.s3.delete_bucket(Bucket=bucket)
            except Exception:  # cleanup is best effort
                pass

    # ------------------------------------------------------------------------------------------------------------

    def run(self):
        s3 = self.s3
        print("boto3 %s, botocore %s, against %s (%s)" % (boto3.__version__, botocore.__version__, self.args.endpoint,
                                                         "authenticated" if self.authenticated else "anonymous"))
        bucket = self.bucket()
        body = b"hello pepperx over boto3\n"
        md5 = '"' + hashlib.md5(body).hexdigest() + '"'
        state = {}

        self.check("ListBuckets lists the bucket", lambda: truthy("listed", bucket in [b["Name"] for b in s3.list_buckets()["Buckets"]]))
        self.check("HeadBucket", lambda: s3.head_bucket(Bucket=bucket))

        def put_default():
            state["put"] = s3.put_object(Bucket=bucket, Key="hello.txt", Body=body, ContentType="text/x-pepperx")
            eq("ETag", state["put"]["ETag"], md5)
        self.check("PutObject at default checksum settings returns the MD5 ETag", put_default)

        def get_default():
            got = s3.get_object(Bucket=bucket, Key="hello.txt")
            eq("body", got["Body"].read(), body)
            eq("ContentType", got["ContentType"], "text/x-pepperx")
        self.check("GetObject at default checksum validation returns the bytes", get_default)

        self.check("HeadObject ETag and length", lambda: eq("head", (s3.head_object(Bucket=bucket, Key="hello.txt")["ETag"], s3.head_object(Bucket=bucket, Key="hello.txt")["ContentLength"]), (md5, len(body))))

        def ranged():
            got = s3.get_object(Bucket=bucket, Key="hello.txt", Range="bytes=0-4")
            eq("ranged body", got["Body"].read(), b"hello")
            eq("ContentRange", got["ContentRange"], "bytes 0-4/%d" % len(body))
        self.check("GetObject with Range", ranged)

        def copy():
            s3.copy_object(Bucket=bucket, Key="copy.txt", CopySource={"Bucket": bucket, "Key": "hello.txt"})
            eq("copy body", s3.get_object(Bucket=bucket, Key="copy.txt")["Body"].read(), body)
        self.check("CopyObject", copy)

        def listing():
            s3.put_object(Bucket=bucket, Key="dir/a.txt", Body=b"a")
            s3.put_object(Bucket=bucket, Key="dir/sub/b.txt", Body=b"b")
            page = s3.list_objects_v2(Bucket=bucket, Prefix="dir/", Delimiter="/")
            eq("keys", [o["Key"] for o in page.get("Contents", [])], ["dir/a.txt"])
            eq("prefixes", [p["Prefix"] for p in page.get("CommonPrefixes", [])], ["dir/sub/"])
        self.check("ListObjectsV2 with prefix and delimiter", listing)

        def tagging():
            s3.put_object_tagging(Bucket=bucket, Key="hello.txt", Tagging={"TagSet": [{"Key": "env", "Value": "prod"}]})
            eq("tags", s3.get_object_tagging(Bucket=bucket, Key="hello.txt")["TagSet"], [{"Key": "env", "Value": "prod"}])
        self.check("PutObjectTagging and GetObjectTagging", tagging)

        def delete_objects():
            out = s3.delete_objects(Bucket=bucket, Delete={"Objects": [{"Key": "dir/a.txt"}, {"Key": "dir/sub/b.txt"}]})
            eq("deleted", sorted(d["Key"] for d in out.get("Deleted", [])), ["dir/a.txt", "dir/sub/b.txt"])
        self.check("DeleteObjects", delete_objects)

        def versioning():
            eq("unversioned status", s3.get_bucket_versioning(Bucket=bucket).get("Status"), None)
            versions = s3.list_object_versions(Bucket=bucket, Prefix="hello.txt")["Versions"]
            eq("null version", [v["VersionId"] for v in versions], ["null"])
        self.check("GetBucketVersioning and ListObjectVersions on an unversioned bucket", versioning)

        def versioned():
            vb = self.bucket()
            s3.put_bucket_versioning(Bucket=vb, VersioningConfiguration={"Status": "Enabled"})
            v1 = s3.put_object(Bucket=vb, Key="k", Body=b"one")["VersionId"]
            s3.put_object(Bucket=vb, Key="k", Body=b"two")
            eq("old version", s3.get_object(Bucket=vb, Key="k", VersionId=v1)["Body"].read(), b"one")
        self.check("Versioning: two versions and a read of the first", versioned)

        big = os.urandom(20 * 1024 * 1024)
        path = os.path.join(self.args.work, "big-%s.bin" % uuid.uuid4().hex[:8])
        with open(path, "wb") as f:
            f.write(big)

        def multipart_explicit():
            init = s3.create_multipart_upload(Bucket=bucket, Key="mp.bin")
            parts = []
            for n, offset in enumerate(range(0, len(big), 8 * 1024 * 1024), start=1):
                part = s3.upload_part(Bucket=bucket, Key="mp.bin", UploadId=init["UploadId"], PartNumber=n, Body=big[offset:offset + 8 * 1024 * 1024])
                parts.append({"PartNumber": n, "ETag": part["ETag"]})
            done = s3.complete_multipart_upload(Bucket=bucket, Key="mp.bin", UploadId=init["UploadId"], MultipartUpload={"Parts": parts})
            truthy("multipart ETag ends -3", done["ETag"].endswith('-3"'))
            eq("bytes", s3.get_object(Bucket=bucket, Key="mp.bin")["Body"].read(), big)
        self.check("Multipart upload (create, three upload_part calls, complete) round trip", multipart_explicit)

        def upload_file():
            s3.upload_file(path, bucket, "big.bin")
            out = path + ".out"
            s3.download_file(bucket, "big.bin", out)
            with open(out, "rb") as f:
                eq("bytes", f.read() == big, True)
        # Over plain HTTP botocore signs the payload hash of every part and sends the checksum in a header, so this
        # works with authentication on. (The AWS CLI's "s3 cp" streams with STREAMING-UNSIGNED-PAYLOAD-TRAILER
        # instead, which an authenticated node accepts since S05; see tests/AwsCliTest.)
        self.check("upload_file and download_file at defaults (20 MiB, multipart)", upload_file)

        # --- gaps -----------------------------------------------------------------------------------------------
        def delete_missing():
            for attempt in (1, 2):
                got = s3.delete_object(Bucket=bucket, Key="missing")
                eq("status, attempt %d" % attempt, got["ResponseMetadata"]["HTTPStatusCode"], 204)
        self.check("DeleteObject of a missing key is 204, twice in a row (S03)", delete_missing)

        def conditional_read():
            stale = '"0123456789abcdef0123456789abcdef"'
            eq("GetObject IfNoneMatch", (error_of(lambda: s3.get_object(Bucket=bucket, Key="hello.txt", IfNoneMatch=md5)) or (None,))[0], 304)
            eq("HeadObject IfNoneMatch", (error_of(lambda: s3.head_object(Bucket=bucket, Key="hello.txt", IfNoneMatch=md5)) or (None,))[0], 304)
            eq("GetObject IfMatch stale", error_of(lambda: s3.get_object(Bucket=bucket, Key="hello.txt", IfMatch=stale)), (412, "PreconditionFailed"))
            eq("HeadObject IfMatch stale", (error_of(lambda: s3.head_object(Bucket=bucket, Key="hello.txt", IfMatch=stale)) or (None,))[0], 412)
            eq("body when IfMatch holds", s3.get_object(Bucket=bucket, Key="hello.txt", IfMatch=md5)["Body"].read(), body)
        self.check("S12: GetObject and HeadObject with a matching IfNoneMatch are 304, with a stale IfMatch 412 PreconditionFailed", conditional_read)

        def conditional_write():
            stale = '"0123456789abcdef0123456789abcdef"'
            eq("PutObject IfNoneMatch * on an existing key", error_of(lambda: s3.put_object(Bucket=bucket, Key="hello.txt", Body=b"overwritten", IfNoneMatch="*")), (412, "PreconditionFailed"))
            eq("the key is unchanged", s3.get_object(Bucket=bucket, Key="hello.txt")["Body"].read(), body)
            eq("PutObject IfMatch stale", error_of(lambda: s3.put_object(Bucket=bucket, Key="hello.txt", Body=b"overwritten", IfMatch=stale)), (412, "PreconditionFailed"))
            eq("PutObject IfMatch on a missing key", (error_of(lambda: s3.put_object(Bucket=bucket, Key="cas-missing.txt", Body=b"x", IfMatch=md5)) or (None,))[0], 404)
            # A compare-and-swap loop: read the counter and its ETag, write the next value only if the ETag still holds.
            s3.put_object(Bucket=bucket, Key="cas.txt", Body=b"0", IfNoneMatch="*")
            etag = None
            for _ in range(5):
                current = s3.get_object(Bucket=bucket, Key="cas.txt")
                etag = current["ETag"]
                s3.put_object(Bucket=bucket, Key="cas.txt", Body=str(int(current["Body"].read()) + 1).encode("ascii"), IfMatch=etag)
            eq("the counter after five swaps", s3.get_object(Bucket=bucket, Key="cas.txt")["Body"].read(), b"5")
            eq("a swap with a stale ETag", error_of(lambda: s3.put_object(Bucket=bucket, Key="cas.txt", Body=b"x", IfMatch=etag)), (412, "PreconditionFailed"))
            s3.delete_object(Bucket=bucket, Key="cas.txt")
        self.check("S13: PutObject IfNoneMatch * on an existing key and a stale IfMatch are 412, IfMatch on a missing key 404, and an IfMatch compare-and-swap loop loses no update", conditional_write)

        def user_metadata():
            s3.put_object(Bucket=bucket, Key="meta.txt", Body=b"m", Metadata={"color": "blue"}, ContentDisposition="attachment")
            head = s3.head_object(Bucket=bucket, Key="meta.txt")
            eq("metadata", head["Metadata"], {"color": "blue", "pepperx-value-type": "String"})
            eq("ContentDisposition", head.get("ContentDisposition"), "attachment")
            url = (self.v4() if self.args.warden else s3).generate_presigned_url("get_object", ExpiresIn=300, Params={
                "Bucket": bucket, "Key": "meta.txt", "ResponseContentDisposition": 'attachment; filename="m.txt"'})
            with urllib.request.urlopen(url) as reply:
                eq("presigned response-content-disposition", reply.headers.get("Content-Disposition"), 'attachment; filename="m.txt"')
        self.check("S08: x-amz-meta-* and Content-Disposition are stored and returned; a presigned response-content-disposition applies", user_metadata)

        def checksums():
            body = b"checksum me"
            sha = base64.b64encode(hashlib.sha256(body).digest()).decode("ascii")
            put = s3.put_object(Bucket=bucket, Key="ck.txt", Body=body, ChecksumAlgorithm="SHA256")
            eq("ChecksumSHA256 in the PutObject response", put.get("ChecksumSHA256"), sha)
            head = s3.head_object(Bucket=bucket, Key="ck.txt", ChecksumMode="ENABLED")
            eq("ChecksumSHA256 on HeadObject", head.get("ChecksumSHA256"), sha)
            eq("ChecksumType on HeadObject", head.get("ChecksumType"), "FULL_OBJECT")
            got = s3.get_object(Bucket=bucket, Key="ck.txt", ChecksumMode="ENABLED")
            eq("GetObject bytes (validated by botocore)", got["Body"].read(), body)
            eq("ChecksumSHA256 on GetObject", got.get("ChecksumSHA256"), sha)
            default = s3.put_object(Bucket=bucket, Key="default.txt", Body=body)
            truthy("a CRC checksum at boto3's defaults", any(default.get(k) for k in ("ChecksumCRC32", "ChecksumCRC64NVME")))
            eq("a wrong checksum", error_of(lambda: s3.put_object(Bucket=bucket, Key="wrong.txt", Body=body, ChecksumCRC32="AAAAAA==")), (400, "BadDigest"))
        self.check("a SHA256 checksum is verified, stored, and returned, and a wrong CRC32 is BadDigest (S10)", checksums)

        def presign_v2():
            # boto3 presigns with Signature Version 2 query parameters for a custom endpoint by default.
            url = s3.generate_presigned_url("get_object", Params={"Bucket": bucket, "Key": "hello.txt"}, ExpiresIn=300)
            truthy("a SigV2 URL", "AWSAccessKeyId=" in url)
            eq("status", self.unsigned_status(url), 403 if self.args.warden else 200)
        self.check("a default (SigV2) presigned GET is %s" % ("refused with 403 through Warden (D7)" if self.args.warden else "served"), presign_v2)

        def presign_v4():
            url = self.v4().generate_presigned_url("get_object", Params={"Bucket": bucket, "Key": "hello.txt"}, ExpiresIn=300)
            eq("status", self.unsigned_status(url), 200)
            if self.authenticated:
                i = url.index("X-Amz-Signature=") + len("X-Amz-Signature=")
                tampered = url[:i] + ("1" if url[i] == "0" else "0") + url[i + 1:]
                eq("tampered status", self.unsigned_status(tampered), 403)
        self.check("a SigV4 presigned GET is served%s (S18)" % (", and a tampered one refused with 403" if self.authenticated else ""), presign_v4)

        def acl():
            # S16: a bucket with ACLs disabled (Object Ownership BucketOwnerEnforced), as Amazon S3 answers for one.
            got = s3.get_bucket_acl(Bucket=bucket)
            eq("one grant", len(got["Grants"]), 1)
            eq("FULL_CONTROL to the owner", (got["Grants"][0]["Permission"], got["Grants"][0]["Grantee"].get("ID")), ("FULL_CONTROL", got["Owner"]["ID"]))
            eq("ownership", s3.get_bucket_ownership_controls(Bucket=bucket)["OwnershipControls"]["Rules"][0]["ObjectOwnership"], "BucketOwnerEnforced")
            s3.put_object(Bucket=bucket, Key="private.txt", Body=b"x", ACL="bucket-owner-full-control")
            s3.put_bucket_acl(Bucket=bucket, ACL="private")
            eq("public-read", error_of(lambda: s3.put_object(Bucket=bucket, Key="public.txt", Body=b"x", ACL="public-read")), (400, "AccessControlListNotSupported"))
        self.check("GetBucketAcl is the owner with FULL_CONTROL, ownership BucketOwnerEnforced, and a public-read PutObject is AccessControlListNotSupported (S16)", acl)

        def list_buckets_paging():
            # S04: two buckets under a fresh prefix, paged one at a time.
            pfx = "boto" + uuid.uuid4().hex[:8]
            for suffix in ("a", "b"):
                s3.create_bucket(Bucket=pfx + suffix)
                self.buckets.append(pfx + suffix)
            first = s3.list_buckets(MaxBuckets=1, Prefix=pfx)
            eq("first page", [b["Name"] for b in first["Buckets"]], [pfx + "a"])
            eq("Prefix echoed", first.get("Prefix"), pfx)
            eq("BucketRegion", first["Buckets"][0].get("BucketRegion"), self.args.region)
            truthy("a ContinuationToken", first.get("ContinuationToken"))
            second = s3.list_buckets(MaxBuckets=1, Prefix=pfx, ContinuationToken=first["ContinuationToken"])
            eq("second page", [b["Name"] for b in second["Buckets"]], [pfx + "b"])
            eq("no token on the last page", second.get("ContinuationToken"), None)
        self.check("ListBuckets pages with MaxBuckets and a ContinuationToken, filters by Prefix, and reports BucketRegion (S04)", list_buckets_paging)

        def part_number():
            # mp.bin is three parts of 8, 8, and 4 MiB (multipart_explicit above).
            chunk = 8 * 1024 * 1024
            head = s3.head_object(Bucket=bucket, Key="mp.bin", PartNumber=1)
            eq("PartsCount", head.get("PartsCount"), 3)
            eq("ContentLength is the part's", head["ContentLength"], chunk)
            eq("ContentRange", head.get("ContentRange"), "bytes 0-%d/%d" % (chunk - 1, len(big)))
            got = b"".join(s3.get_object(Bucket=bucket, Key="mp.bin", PartNumber=n)["Body"].read() for n in (1, 2, 3))
            eq("the parts reassemble the object", got == big, True)
            eq("PartNumber=4", error_of(lambda: s3.get_object(Bucket=bucket, Key="mp.bin", PartNumber=4)), (416, "InvalidPartNumber"))
            single = s3.head_object(Bucket=bucket, Key="hello.txt", PartNumber=1)
            eq("a single-part object has no PartsCount", single.get("PartsCount"), None)
        self.check("S14: HeadObject and GetObject with PartNumber read each part (PartsCount, ContentRange), reassembled byte for byte; PartNumber=4 of 3 is 416 InvalidPartNumber", part_number)

        def sse():
            eq("aws:kms", error_of(lambda: s3.put_object(Bucket=bucket, Key="sse.txt", Body=b"x", ServerSideEncryption="aws:kms")), (501, "NotImplemented"))
            eq("GLACIER", error_of(lambda: s3.put_object(Bucket=bucket, Key="sse.txt", Body=b"x", StorageClass="GLACIER")), (400, "InvalidStorageClass"))
            eq("object lock", error_of(lambda: s3.put_object(Bucket=bucket, Key="sse.txt", Body=b"x", ObjectLockLegalHoldStatus="ON")), (501, "NotImplemented"))
            eq("wrong expected bucket owner", error_of(lambda: s3.put_object(Bucket=bucket, Key="sse.txt", Body=b"x", ExpectedBucketOwner="111122223333")), (403, "AccessDenied"))
            eq("nothing stored", error_of(lambda: s3.head_object(Bucket=bucket, Key="sse.txt"))[0], 404)
            put = s3.put_object(Bucket=bucket, Key="sse.txt", Body=b"x", StorageClass="STANDARD")
            eq("ServerSideEncryption echoed", put.get("ServerSideEncryption"), None)
            eq("StorageClass reported", s3.head_object(Bucket=bucket, Key="sse.txt").get("StorageClass"), "STANDARD")
        self.check("S15: aws:kms, GLACIER, object lock, and a wrong expected bucket owner are refused; STANDARD is accepted", sse)

        if self.args.bucket_fixture:
            def bucket_fixture():
                prefix, count = self.args.bucket_fixture, self.args.bucket_fixture_count
                expected = ["%s%04d" % (prefix, i) for i in range(count)]
                everything = s3.list_buckets()
                eq("no ContinuationToken without MaxBuckets", everything.get("ContinuationToken"), None)
                eq("list_buckets without MaxBuckets", sorted(b["Name"] for b in everything["Buckets"] if b["Name"].startswith(prefix)), expected)
                paged, pages = [], 0
                for page in s3.get_paginator("list_buckets").paginate(Prefix=prefix, PaginationConfig={"PageSize": 100}):
                    pages += 1
                    paged += [b["Name"] for b in page.get("Buckets", [])]
                eq("the paginator with MaxBuckets 100", paged, expected)
                eq("pages", pages, (count + 99) // 100)
            self.check("S26/S04: list_buckets returns all %d fixture buckets in one call, and the paginator (MaxBuckets 100) pages through them" % self.args.bucket_fixture_count, bucket_fixture)

        if self.args.large_object:
            def large_object():
                fixture_bucket, _, fixture_key = self.args.large_object.partition("/")
                got = s3.get_object(Bucket=fixture_bucket, Key=fixture_key)
                eq("ContentLength", got["ContentLength"], self.args.large_size)
                digest, total = hashlib.sha256(), 0
                for chunk in got["Body"].iter_chunks(chunk_size=8 * 1024 * 1024):
                    digest.update(chunk)
                    total += len(chunk)
                eq("bytes read", total, self.args.large_size)
                eq("SHA-256", digest.hexdigest(), self.args.large_sha256)
            self.check("S26/S02: get_object of the %.1f GiB fixture streams it in one request with the right SHA-256" % (self.args.large_size / 1073741824.0), large_object)

        os.remove(path)
        if os.path.exists(path + ".out"):
            os.remove(path + ".out")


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
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--endpoint", default="http://127.0.0.1:8001", help="S3 endpoint (default http://127.0.0.1:8001)")
    parser.add_argument("--region", default="us-west-1", help="Region (default us-west-1)")
    parser.add_argument("--work", default=None, help="Directory for temporary files (default: the system temp directory)")
    parser.add_argument("--verbose", action="store_true", help="Print a traceback for each failure")
    parser.add_argument("--addressing", choices=["path", "virtual"], default="path",
                        help="S3 addressing style (default path). virtual (S17) needs a node with S3.BaseDomains set to "
                             "the endpoint's host, and DNS for *.<that host>")
    parser.add_argument("--resolve-loopback", action="store_true",
                        help="Resolve the endpoint's host and every name under it to 127.0.0.1 (a test resolver for "
                             "--addressing virtual without DNS)")
    parser.add_argument("--warden", action="store_true", help="the endpoint is PepperX.Warden, which refuses SigV2 (D7)")
    parser.add_argument("--large-object", help="BUCKET/KEY of the large-object fixture to download (S26)")
    parser.add_argument("--large-size", type=int, help="its length in bytes")
    parser.add_argument("--large-sha256", help="its SHA-256, hex")
    parser.add_argument("--bucket-fixture", help="prefix of the fixture buckets to list (S26)")
    parser.add_argument("--bucket-fixture-count", type=int, default=0, help="how many fixture buckets there are")
    args = parser.parse_args()
    if args.large_object and (not args.large_size or not args.large_sha256 or "/" not in args.large_object):
        parser.error("--large-object needs BUCKET/KEY, --large-size, and --large-sha256")
    if args.bucket_fixture and args.bucket_fixture_count < 1:
        parser.error("--bucket-fixture needs --bucket-fixture-count")
    args.endpoint = args.endpoint.rstrip("/")
    if args.resolve_loopback:
        resolve_loopback(urllib.parse.urlsplit(args.endpoint).hostname)
    if args.work is None:
        import tempfile
        args.work = tempfile.gettempdir()

    run = Run(args)
    try:
        run.run()
    finally:
        run.cleanup()
    print()
    print("%d passed, %d failed" % (run.passed, run.failed))
    for failure in run.failures:
        print("  - " + failure)
    return 0 if run.failed == 0 else 1


if __name__ == "__main__":
    sys.exit(main())

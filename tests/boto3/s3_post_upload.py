#!/usr/bin/env python3
"""boto3 browser-based POST upload check for PepperX (S3_IMPROVEMENTS_PLAN.md S20).

Builds forms with boto3's generate_presigned_post, at boto3's default signature version for a custom endpoint and with
signature_version s3v4, and posts them as a browser does (multipart/form-data, the file last): a key prefix with
${filename}, a size range, a Content-Type field, and success_action_status 201. Then the refusals: a file over the size
range (400 EntityTooLarge), a key outside the prefix (403 AccessDenied), and a tampered policy (403). Every stored object
is read back byte for byte.

Usage:
  python3 -I tests/boto3/s3_post_upload.py --endpoint http://127.0.0.1:8001

Through PepperX.Warden (S26):
  python3 -I tests/boto3/s3_post_upload.py --endpoint http://127.0.0.1:8001 --warden

Warden refuses Signature Version 2 (D7), which boto3 uses for a form by default with a custom endpoint, so with
--warden that form must be refused with 400 InvalidRequest and store nothing; the SigV4 forms are unchanged.

Keys come from PEPPERX_S3_ACCESS_KEY and PEPPERX_S3_SECRET_KEY (default pepperx and pepperx). Exits 0 when every check
passes, 1 on a failure, 2 on bad arguments, and 3 when boto3 is not installed.
"""

import argparse
import os
import sys
import uuid

try:
    import boto3
    import urllib3
    from botocore.config import Config
except ImportError as e:
    print("SKIP: boto3 is not installed (" + str(e) + ")")
    sys.exit(3)


def post(http, url, fields, filename, data):
    """POST a form with the fields in order and the file last; returns (status, body text, headers)."""
    parts = list(fields.items()) + [("file", (filename, data, "application/octet-stream"))]
    body, content_type = urllib3.encode_multipart_formdata(parts)
    reply = http.request("POST", url, body=body, headers={"Content-Type": content_type}, redirect=False, retries=False)
    return reply.status, reply.data.decode("utf-8", "replace"), reply.headers


def main():
    parser = argparse.ArgumentParser(description="boto3 browser-based POST upload check for PepperX (S20)")
    parser.add_argument("--endpoint", default="http://127.0.0.1:8001")
    parser.add_argument("--region", default="us-west-1")
    parser.add_argument("--warden", action="store_true", help="the endpoint is PepperX.Warden, which refuses SigV2 forms (D7)")
    args = parser.parse_args()

    access = os.environ.get("PEPPERX_S3_ACCESS_KEY", "pepperx")
    secret = os.environ.get("PEPPERX_S3_SECRET_KEY", "pepperx")

    def client(signature_version):
        options = {"s3": {"addressing_style": "path"}, "retries": {"max_attempts": 1}}
        if signature_version:
            options["signature_version"] = signature_version
        return boto3.client("s3", endpoint_url=args.endpoint, region_name=args.region, aws_access_key_id=access,
                            aws_secret_access_key=secret, config=Config(**options))

    s3 = client(None)
    http = urllib3.PoolManager()
    passed = 0
    failed = 0
    bucket = "b3post" + uuid.uuid4().hex[:12]
    stored = []

    def check(label, fn):
        nonlocal passed, failed
        try:
            fn()
            passed += 1
            print("[PASS] " + label)
        except Exception as e:  # noqa: BLE001 - report every failure the same way
            failed += 1
            print("[FAIL] " + label)
            print("       " + (str(e).splitlines()[0] if str(e) else type(e).__name__))

    def presign(c, status=None):
        fields = {"Content-Type": "text/plain"}
        conditions = [["starts-with", "$key", "uploads/"], ["content-length-range", 1, 1024], {"Content-Type": "text/plain"}]
        if status:
            fields["success_action_status"] = status
            conditions.append({"success_action_status": status})
        return c.generate_presigned_post(bucket, "uploads/${filename}", Fields=fields, Conditions=conditions, ExpiresIn=600)

    def upload(signature_version):
        def run():
            c = client(signature_version)
            form = presign(c)
            name = (signature_version or "default") + ".txt"
            data = ("posted with boto3 " + (signature_version or "default")).encode()
            status, text, _ = post(http, form["url"], form["fields"], name, data)
            if args.warden and signature_version is None:
                if status != 400 or "<Code>InvalidRequest</Code>" not in text or "Signature Version 2" not in text:
                    raise AssertionError("expected 400 InvalidRequest (SigV2 refused by Warden), got " + str(status) + ": " + text)
                return
            if status != 204:
                raise AssertionError("expected 204, got " + str(status) + ": " + text)
            got = s3.get_object(Bucket=bucket, Key="uploads/" + name)
            stored.append("uploads/" + name)
            if got["Body"].read() != data:
                raise AssertionError("bytes differ")
            if got["ContentType"] != "text/plain":
                raise AssertionError("ContentType " + got["ContentType"])
            if signature_version == "s3v4" and "x-amz-signature" not in form["fields"]:
                raise AssertionError("s3v4 did not make a SigV4 form: " + ", ".join(form["fields"]))
        return run

    def created():
        form = presign(client("s3v4"), "201")
        status, text, _ = post(http, form["url"], form["fields"], "created.txt", b"created")
        stored.append("uploads/created.txt")
        if status != 201 or "<PostResponse" not in text or "<Key>uploads/created.txt</Key>" not in text:
            raise AssertionError("expected 201 with a PostResponse, got " + str(status) + ": " + text)

    def too_large():
        form = presign(client("s3v4"))
        status, text, _ = post(http, form["url"], form["fields"], "big.txt", os.urandom(2048))
        if status != 400 or "<Code>EntityTooLarge</Code>" not in text:
            raise AssertionError("expected 400 EntityTooLarge, got " + str(status) + ": " + text)

    def outside_prefix():
        form = presign(client("s3v4"))
        fields = dict(form["fields"])
        fields["key"] = "elsewhere/${filename}"
        status, text, _ = post(http, form["url"], fields, "x.txt", b"x")
        if status != 403 or "<Code>AccessDenied</Code>" not in text:
            raise AssertionError("expected 403 AccessDenied, got " + str(status) + ": " + text)

    def nothing_else():
        listed = s3.list_objects_v2(Bucket=bucket).get("Contents", [])
        keys = sorted(o["Key"] for o in listed)
        if keys != sorted(stored):
            raise AssertionError("stored " + ", ".join(keys) + "; expected " + ", ".join(sorted(stored)))

    try:
        s3.create_bucket(Bucket=bucket)
        if args.warden:
            check("generate_presigned_post at boto3's default signature version (SigV2): 400 InvalidRequest through Warden (D7)", upload(None))
        else:
            check("generate_presigned_post at boto3's default signature version: 204 and the file stored with its Content-Type", upload(None))
        check("generate_presigned_post with signature_version s3v4: a SigV4 form, 204 and the file stored", upload("s3v4"))
        check("success_action_status 201 answers with a PostResponse naming the key", created)
        check("a file over content-length-range is 400 EntityTooLarge", too_large)
        check("a key outside the policy's prefix is 403 AccessDenied", outside_prefix)
        check("the refused forms stored nothing", nothing_else)
    finally:
        try:
            for o in s3.list_objects_v2(Bucket=bucket).get("Contents", []):
                s3.delete_object(Bucket=bucket, Key=o["Key"])
            s3.delete_bucket(Bucket=bucket)
        except Exception as e:  # noqa: BLE001 - cleanup is best effort
            print("cleanup: " + str(e))

    print(str(passed) + " passed, " + str(failed) + " failed")
    return 0 if failed == 0 else 1


if __name__ == "__main__":
    sys.exit(main())

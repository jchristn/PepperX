"""Using PepperX's S3 surface from Python with boto3.

PepperX speaks S3 on its own port (8001 by default), and PepperX.Warden fronts it with real SigV4 credentials. This
walkthrough creates a bucket, writes an object with user metadata, content headers, and a SHA-256 checksum, uses
conditional writes as a lock and as compare-and-swap, revalidates with a conditional read, fetches a presigned URL,
optionally reads the S3-written object back through the PepperX REST client (one namespace), and cleans up.

boto3 is not a dependency of the SDK; install it with ``pip install boto3`` (it is in the ``dev`` extra). Point the
example at a node or at Warden's S3 port:

    PEPPERX_S3_URL=http://127.0.0.1:8001 python examples/s3.py

Environment: ``PEPPERX_S3_URL``, ``PEPPERX_S3_ACCESS_KEY`` and ``PEPPERX_S3_SECRET_KEY`` (default
``PEPPERX_ACCESS_KEY`` and ``PEPPERX_SECRET_KEY``, else a placeholder an anonymous node accepts),
``PEPPERX_S3_REGION`` (default ``us-west-1``), ``PEPPERX_S3_ADDRESSING`` (``path``, the default, or ``virtual``).
Set ``PEPPERX_URL`` (and ``PEPPERX_TENANT`` through Warden) to also read the object back over REST.
"""

from __future__ import annotations

import os
import uuid
from typing import Any, Callable

import boto3
import httpx
from botocore.config import Config
from botocore.exceptions import ClientError

from pepperx import PepperXClient

DEFAULT_ENDPOINT = "http://127.0.0.1:8001"
DEFAULT_REGION = "us-west-1"
PLACEHOLDER_KEY = "pepperx"


def s3_client(
    endpoint: str,
    access_key: str = PLACEHOLDER_KEY,
    secret_key: str = PLACEHOLDER_KEY,
    region: str = DEFAULT_REGION,
    addressing: str = "path",
) -> Any:
    """A boto3 S3 client for PepperX.

    Path-style addressing (``http://host:port/bucket/key``) works everywhere. Virtual-hosted addressing
    (``http://bucket.s3.example.com/key``) needs the endpoint's host to be a configured base domain: the node's
    ``S3.BaseDomains`` or Warden's ``dataPlane.s3Protocol.baseDomains``. ``signature_version="s3v4"`` matters for
    presigned URLs: without it boto3 presigns with SigV2, which Warden refuses.
    """
    return boto3.client(
        "s3",
        endpoint_url=endpoint,
        region_name=region,
        aws_access_key_id=access_key,
        aws_secret_access_key=secret_key,
        config=Config(signature_version="s3v4", s3={"addressing_style": addressing}),
    )


def status_of(error: ClientError) -> int:
    """The HTTP status of a boto3 error."""
    return int(error.response.get("ResponseMetadata", {}).get("HTTPStatusCode", 0))


def run(
    endpoint: str = DEFAULT_ENDPOINT,
    access_key: str = PLACEHOLDER_KEY,
    secret_key: str = PLACEHOLDER_KEY,
    region: str = DEFAULT_REGION,
    addressing: str = "path",
    rest_client: PepperXClient | None = None,
    out: Callable[[str], None] = print,
) -> dict[str, Any]:
    """Run the walkthrough and return what it saw (the test suite checks it)."""
    s3 = s3_client(endpoint, access_key, secret_key, region, addressing)
    bucket = "pys3" + uuid.uuid4().hex[:16]
    seen: dict[str, Any] = {"bucket": bucket}

    out(f"> Create bucket {bucket} ({addressing}-style, {endpoint})")
    s3.create_bucket(Bucket=bucket)
    try:
        out("> PutObject with user metadata, content headers, and a SHA-256 checksum")
        put = s3.put_object(
            Bucket=bucket,
            Key="report.txt",
            Body=b"quarterly numbers",
            ContentType="text/plain",
            ContentDisposition='attachment; filename="report.txt"',
            CacheControl="max-age=3600",
            Metadata={"owner": "ada", "mtime": "1765530000"},
            ChecksumAlgorithm="SHA256",
        )
        out(f"  ETag {put['ETag']}, ChecksumSHA256 {put.get('ChecksumSHA256')}")

        head = s3.head_object(Bucket=bucket, Key="report.txt")
        out(f"  HeadObject: Metadata {head['Metadata']}, {head.get('ContentDisposition')}, {head.get('CacheControl')}")
        seen["metadata"] = head["Metadata"]
        seen["content_disposition"] = head.get("ContentDisposition")
        seen["cache_control"] = head.get("CacheControl")

        # With ChecksumMode enabled, boto3 checks the body against the stored checksum and raises on a mismatch.
        got = s3.get_object(Bucket=bucket, Key="report.txt", ChecksumMode="ENABLED")
        body = got["Body"].read()
        out(f"  GetObject: {body!r}, checksum validated: ChecksumSHA256 {got.get('ChecksumSHA256')}")
        seen["body"] = body
        seen["checksum_sha256"] = got.get("ChecksumSHA256")

        out("> Conditional writes as a lock: IfNoneMatch='*' creates only")
        lock = s3.put_object(Bucket=bucket, Key="lock", Body=b"owner-1", IfNoneMatch="*")
        # No ChecksumAlgorithm here: current boto3 sends a CRC32 by default, and PepperX verifies and stores it.
        seen["default_checksum"] = sorted(k for k in lock if k.startswith("Checksum") and k != "ChecksumType")
        out(f"  first PutObject took the lock (default checksum: {', '.join(seen['default_checksum']) or 'none'})")
        try:
            s3.put_object(Bucket=bucket, Key="lock", Body=b"owner-2", IfNoneMatch="*")
            seen["lock_status"] = 200
        except ClientError as error:
            seen["lock_status"] = status_of(error)
            out(f"  second PutObject refused: {status_of(error)} {error.response['Error']['Code']}")

        out("> Compare and swap: IfMatch with the current ETag")
        etag = s3.head_object(Bucket=bucket, Key="lock")["ETag"]
        s3.put_object(Bucket=bucket, Key="lock", Body=b"owner-1, renewed", IfMatch=etag)
        out(f"  PutObject IfMatch {etag} succeeded")
        try:
            s3.put_object(Bucket=bucket, Key="lock", Body=b"stale writer", IfMatch=etag)
            seen["swap_status"] = 200
        except ClientError as error:
            seen["swap_status"] = status_of(error)
            out(f"  the same (now stale) ETag again: {status_of(error)} {error.response['Error']['Code']}")

        out("> Conditional read: GetObject IfNoneMatch with the current ETag")
        try:
            s3.get_object(Bucket=bucket, Key="report.txt", IfNoneMatch=put["ETag"])
            seen["revalidate_status"] = 200
        except ClientError as error:
            # boto3 surfaces 304 as an error; it means "not modified": keep using the cached copy.
            seen["revalidate_status"] = status_of(error)
            out(f"  {status_of(error)}: not modified, the cached copy is current")

        out("> Presigned GET URL (SigV4), fetched with a plain HTTP client")
        url = s3.generate_presigned_url("get_object", Params={"Bucket": bucket, "Key": "report.txt"}, ExpiresIn=300)
        fetched = httpx.get(url)
        out(f"  {fetched.status_code} {fetched.content!r}")
        seen["presigned_status"] = fetched.status_code
        seen["presigned_body"] = fetched.content

        if rest_client is not None:
            out("> The same object through the PepperX REST client (one namespace)")
            meta = rest_client.read_object_metadata(bucket, "report.txt")
            if meta is not None:
                out(f"  UserMetadata {meta.user_metadata}, ContentDisposition {meta.content_disposition}")
                algorithm = getattr(meta.checksum_algorithm, "value", meta.checksum_algorithm)
                kind = getattr(meta.checksum_type, "value", meta.checksum_type)
                out(f"  checksum {algorithm} {meta.checksum_value} ({kind})")
                seen["rest_metadata"] = meta
        else:
            out("> No PepperX REST client configured; skipping the REST read")
    finally:
        out(f"> Clean up {bucket}")
        for key in ("report.txt", "lock"):
            s3.delete_object(Bucket=bucket, Key=key)
        s3.delete_bucket(Bucket=bucket)
    return seen


def main() -> None:
    """Run against the endpoint the environment names."""
    access_key = os.environ.get("PEPPERX_S3_ACCESS_KEY") or os.environ.get("PEPPERX_ACCESS_KEY") or PLACEHOLDER_KEY
    secret_key = os.environ.get("PEPPERX_S3_SECRET_KEY") or os.environ.get("PEPPERX_SECRET_KEY") or PLACEHOLDER_KEY
    rest_url = os.environ.get("PEPPERX_URL")
    rest: PepperXClient | None = None
    if rest_url:
        auth: dict[str, Any] | None = None
        if access_key != PLACEHOLDER_KEY:
            auth = {"access_key": access_key, "secret_key": secret_key, "tenant_id": os.environ.get("PEPPERX_TENANT")}
        rest = PepperXClient(rest_url, auth=auth)
    try:
        run(
            endpoint=os.environ.get("PEPPERX_S3_URL", DEFAULT_ENDPOINT),
            access_key=access_key,
            secret_key=secret_key,
            region=os.environ.get("PEPPERX_S3_REGION", DEFAULT_REGION),
            addressing=os.environ.get("PEPPERX_S3_ADDRESSING", "path"),
            rest_client=rest,
        )
    finally:
        if rest is not None:
            rest.close()


if __name__ == "__main__":
    main()

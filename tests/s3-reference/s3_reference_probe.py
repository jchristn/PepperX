#!/usr/bin/env python3
"""Amazon S3 reference probes (S3_IMPROVEMENTS_PLAN.md S01.4).

Where the Amazon S3 API Reference is ambiguous, PepperX follows what real Amazon S3 does. This script sends the same
raw, signed requests to real Amazon S3 and to a PepperX node, normalizes the answers (bucket names, keys, ETags,
version IDs, and hosts become placeholders), and compares them. The answers Amazon S3 gave are recorded in
aws-observed.json next to this file; known, documented differences are in accepted-differences.json.

The live modes (--aws) are opt-in and never run by the matrix: they need credentials only a maintainer has. The offline mode
(--pepperx-endpoint alone, compared with the recorded answers) is the gate of the S3 client conformance matrix
(tests/S3ConformanceMatrix.sh, S3_IMPROVEMENTS_PLAN.md S26), which runs it against a node it starts, with every
AWS_* variable removed from its environment.

Modes:

    # Probe a PepperX node and compare with the recorded Amazon S3 answers (no AWS access needed):
    python3 tests/s3-reference/s3_reference_probe.py --pepperx-endpoint http://127.0.0.1:8001

    # Probe Amazon S3 and PepperX live and compare them (both sets of variables below):
    python3 tests/s3-reference/s3_reference_probe.py --aws --pepperx-endpoint http://127.0.0.1:8001

    # Probe Amazon S3 only and re-record aws-observed.json:
    python3 tests/s3-reference/s3_reference_probe.py --aws --record

Amazon S3 (read from the environment only, never the command line, never printed):
    AWS_ACCESS_KEY_ID, AWS_SECRET_ACCESS_KEY, optional AWS_SESSION_TOKEN, AWS_DEFAULT_REGION (default us-east-1),
    S3_REFERENCE_BUCKET (an existing bucket; only objects under a fresh prefix pepperx-s01-<random>/ are created and
    deleted in it, and its configuration is never changed). Probes that need versioning or a bucket with ACLs
    disabled create temporary buckets named pepperx-s01-<random>-v and -o in the region and delete them, with every
    version and delete marker, at the end.

PepperX:
    --pepperx-endpoint (or PEPPERX_S3_ENDPOINT), keys in PEPPERX_S3_ACCESS_KEY and PEPPERX_S3_SECRET_KEY (default
    pepperx and pepperx), region PEPPERX_S3_REGION (default us-west-1). For the virtual-hosted probes the node needs
    S3.BaseDomains to include s3.localhost (PEPPERX_S3_BASE_DOMAIN to change it); the script connects to the endpoint's
    address and sends the virtual-hosted Host header, so no DNS entry is needed. The node should require signatures
    (S3.AllowAnonymous false) so both sides authenticate the same way.

Exit codes: 0 every probe matches (or differs only as accepted-differences.json allows), 1 a mismatch or a probe
error, 2 bad arguments, 3 skipped (the variables for the requested target are not set).
"""

import argparse
import base64
import datetime
import hashlib
import hmac
import http.client
import json
import os
import re
import secrets
import ssl
import sys
import time
import urllib.parse
import xml.etree.ElementTree as ET
import zlib

HERE = os.path.dirname(os.path.abspath(__file__))
OBSERVED_FILE = os.path.join(HERE, "aws-observed.json")
ACCEPTED_FILE = os.path.join(HERE, "accepted-differences.json")
EMPTY_SHA256 = hashlib.sha256(b"").hexdigest()


# ----------------------------------------------------------------------------------------------------------------------
# Signing and transport
# ----------------------------------------------------------------------------------------------------------------------


def _hmac(key, msg):
    return hmac.new(key, msg.encode("utf-8"), hashlib.sha256).digest()


def _tls_context():
    """The default trust store; python.org builds on macOS ship none, so fall back to the system bundle."""
    ctx = ssl.create_default_context(cafile=os.environ.get("SSL_CERT_FILE") or None)
    if ctx.cert_store_stats().get("x509_ca", 0) == 0:
        for bundle in ("/etc/ssl/cert.pem", "/etc/ssl/certs/ca-certificates.crt"):
            if os.path.exists(bundle):
                ctx.load_verify_locations(cafile=bundle)
                break
    return ctx


def _quote(value, safe="-_.~"):
    return urllib.parse.quote(value, safe=safe)


class Response(object):
    def __init__(self, status, headers, body):
        self.status = status
        self.headers = {k.lower(): v for k, v in headers}
        self.body = body

    def header(self, name):
        return self.headers.get(name.lower())

    def error(self):
        """(Code, element dict) of an S3 error body, or (None, {})."""
        if not self.body:
            return None, {}
        try:
            root = ET.fromstring(self.body)
        except ET.ParseError:
            return None, {}
        fields = {}
        for child in root:
            fields[child.tag.split("}")[-1]] = child.text or ""
        return fields.get("Code"), fields


class Target(object):
    """One S3 endpoint with a credential."""

    def __init__(self, name, endpoint, access_key, secret_key, region, session_token=None, base_domain=None):
        parsed = urllib.parse.urlparse(endpoint)
        self.name = name
        self.scheme = parsed.scheme
        self.host = parsed.netloc  # host[:port] as sent in Host
        self.connect_host = parsed.hostname
        self.port = parsed.port
        self.access_key = access_key
        self.secret_key = secret_key
        self.region = region
        self.session_token = session_token
        # Virtual-hosted base, e.g. s3.us-west-1.amazonaws.com or s3.localhost:8001.
        self.base_domain = base_domain

    def _sign(self, method, host, path, query, headers, payload_hash):
        now = datetime.datetime.now(datetime.timezone.utc)
        amz_date = now.strftime("%Y%m%dT%H%M%SZ")
        date = amz_date[:8]
        headers["host"] = host
        headers["x-amz-date"] = amz_date
        headers["x-amz-content-sha256"] = payload_hash
        if self.session_token:
            headers["x-amz-security-token"] = self.session_token
        signed = sorted(k.lower() for k in headers.keys())
        canon_headers = "".join("%s:%s\n" % (k, " ".join(str(headers[k]).split())) for k in signed)
        canon_query = "&".join(
            "%s=%s" % (_quote(k), _quote(v)) for k, v in sorted((k, v if v is not None else "") for k, v in query)
        )
        canon = "\n".join([method, _quote(path, safe="/-_.~"), canon_query, canon_headers, ";".join(signed), payload_hash])
        scope = "%s/%s/s3/aws4_request" % (date, self.region)
        to_sign = "\n".join(["AWS4-HMAC-SHA256", amz_date, scope, hashlib.sha256(canon.encode()).hexdigest()])
        key = _hmac(_hmac(_hmac(_hmac(("AWS4" + self.secret_key).encode(), date), self.region), "s3"), "aws4_request")
        signature = hmac.new(key, to_sign.encode(), hashlib.sha256).hexdigest()
        headers["authorization"] = "AWS4-HMAC-SHA256 Credential=%s/%s, SignedHeaders=%s, Signature=%s" % (
            self.access_key, scope, ";".join(signed), signature)

    def presign_v4(self, method, bucket, key, expires=300, service="s3", scope_date=None, amz_date=None):
        """Query parameters of a Signature Version 4 presigned URL (path-style). service and scope_date let a probe
        build a credential scope that names another service or day; the signature is computed over that scope."""
        now = datetime.datetime.now(datetime.timezone.utc)
        amz_date = amz_date or now.strftime("%Y%m%dT%H%M%SZ")
        date = scope_date or amz_date[:8]
        scope = "%s/%s/%s/aws4_request" % (date, self.region, service)
        query = [("X-Amz-Algorithm", "AWS4-HMAC-SHA256"), ("X-Amz-Credential", "%s/%s" % (self.access_key, scope)),
                 ("X-Amz-Date", amz_date), ("X-Amz-Expires", str(expires)), ("X-Amz-SignedHeaders", "host")]
        if self.session_token:
            query.append(("X-Amz-Security-Token", self.session_token))
        path = "/" + bucket + ("/" + key if key else "")
        canon_query = "&".join("%s=%s" % (_quote(k), _quote(v)) for k, v in sorted(query))
        canon = "\n".join([method, _quote(path, safe="/-_.~"), canon_query, "host:%s\n" % self.host, "host",
                           "UNSIGNED-PAYLOAD"])
        to_sign = "\n".join(["AWS4-HMAC-SHA256", amz_date, scope, hashlib.sha256(canon.encode()).hexdigest()])
        skey = _hmac(_hmac(_hmac(_hmac(("AWS4" + self.secret_key).encode(), date), self.region), service),
                     "aws4_request")
        query.append(("X-Amz-Signature", hmac.new(skey, to_sign.encode(), hashlib.sha256).hexdigest()))
        return query

    def presign_v2(self, method, bucket, key, expires_epoch):
        """Query parameters of a Signature Version 2 presigned URL (path-style)."""
        path = _quote("/" + bucket + "/" + key, safe="/-_.~")
        to_sign = "%s\n\n\n%d\n%s" % (method, expires_epoch, path)
        sig = base64.b64encode(hmac.new(self.secret_key.encode(), to_sign.encode(), hashlib.sha1).digest()).decode()
        return [("AWSAccessKeyId", self.access_key), ("Expires", str(expires_epoch)), ("Signature", sig)]

    def post_policy(self, conditions, expires_in=3600, amz_date=None, credential=None, scope_date=None,
                    service="s3", include_policy=True):
        """Form fields of a Signature Version 4 browser POST (what boto3's generate_presigned_post builds): the
        x-amz-* fields are added to the policy's conditions, the policy is base64, and the signature is
        hex(HMAC(signing key, base64 policy)). credential, amz_date, and scope_date override the form values (the
        signing key always uses scope_date or the real date) so a probe can send a malformed or mismatched one."""
        now = datetime.datetime.now(datetime.timezone.utc)
        amz_date = amz_date or now.strftime("%Y%m%dT%H%M%SZ")
        date = scope_date or now.strftime("%Y%m%d")
        credential = credential or "%s/%s/%s/%s/aws4_request" % (self.access_key, date, self.region, service)
        fields = [("x-amz-algorithm", "AWS4-HMAC-SHA256"), ("x-amz-credential", credential), ("x-amz-date", amz_date)]
        if self.session_token:
            fields.append(("x-amz-security-token", self.session_token))
        expiration = (now + datetime.timedelta(seconds=expires_in)).strftime("%Y-%m-%dT%H:%M:%S.000Z")
        policy = {"expiration": expiration, "conditions": list(conditions) + [{k: v} for k, v in fields]}
        policy_b64 = base64.b64encode(json.dumps(policy).encode()).decode()
        skey = _hmac(_hmac(_hmac(_hmac(("AWS4" + self.secret_key).encode(), date), self.region), service),
                     "aws4_request")
        if include_policy:
            fields.append(("policy", policy_b64))
        fields.append(("x-amz-signature", hmac.new(skey, policy_b64.encode(), hashlib.sha256).hexdigest()))
        return fields

    def request(self, method, bucket, key="", query=None, headers=None, body=b"", virtual=False, host_override=None,
                payload_hash=None, sign=True):
        query = list(query or [])
        headers = {k.lower(): v for k, v in (headers or {}).items()}
        if virtual:
            host = host_override or ("%s.%s" % (bucket, self.base_domain))
            path = "/" + key
        else:
            host = host_override or self.host
            path = "/" + bucket + ("/" + key if key else "") if bucket else "/"
        if payload_hash is None:
            payload_hash = hashlib.sha256(body).hexdigest()
        if sign:
            self._sign(method, host, path, query, headers, payload_hash)
        else:
            headers["host"] = host
        qs = "&".join(_quote(k) + ("=" + _quote(v) if v is not None else "") for k, v in query)
        url = _quote(path, safe="/-_.~") + ("?" + qs if qs else "")
        if self.scheme == "https":
            ctx = _tls_context()
            # Virtual-hosted requests to Amazon S3 connect to the bucket's own name (its certificate covers it);
            # an overridden Host connects to the regional name.
            connect = host if (virtual and not host_override and self.name == "aws") else self.connect_host
            conn = http.client.HTTPSConnection(connect, self.port or 443, context=ctx, timeout=60)
        else:
            conn = http.client.HTTPConnection(self.connect_host, self.port or 80, timeout=60)
        if body or method in ("PUT", "POST"):
            headers["content-length"] = str(len(body))
        try:
            conn.request(method, url, body=body if body else None, headers=headers)
            resp = conn.getresponse()
            data = resp.read()
            return Response(resp.status, resp.getheaders(), data)
        finally:
            conn.close()


# ----------------------------------------------------------------------------------------------------------------------
# Helpers for the probes
# ----------------------------------------------------------------------------------------------------------------------


class Probe(object):
    """Normalizes values a probe records: names and IDs that differ between runs become placeholders."""

    def __init__(self, target, ctx):
        self.t = target
        self.ctx = ctx
        self.subst = []

    def alias(self, value, placeholder):
        if value:
            self.subst.append((value, placeholder))

    def norm(self, value):
        if value is None:
            return None
        if isinstance(value, bool) or isinstance(value, int):
            return value
        out = str(value)
        for old, new in sorted(self.subst, key=lambda p: -len(p[0])):
            out = out.replace(old, new)
        return out


def b64(raw):
    return base64.b64encode(raw).decode()


def crc32_b64(data):
    return b64((zlib.crc32(data) & 0xFFFFFFFF).to_bytes(4, "big"))


def md5_b64(data):
    return b64(hashlib.md5(data).digest())


def _crc64nvme_table():
    poly = 0x9A6C9329AC4BC9B5
    table = []
    for i in range(256):
        c = i
        for _ in range(8):
            c = (c >> 1) ^ poly if c & 1 else c >> 1
        table.append(c)
    return table


_CRC64NVME = _crc64nvme_table()


def crc64nvme_b64(data):
    c = 0xFFFFFFFFFFFFFFFF
    table = _CRC64NVME
    for byte in data:
        c = table[(c ^ byte) & 0xFF] ^ (c >> 8)
    return b64((c ^ 0xFFFFFFFFFFFFFFFF).to_bytes(8, "big"))


def sha256_b64(data):
    return b64(hashlib.sha256(data).digest())


def composite_crc32_b64(parts, suffix=True):
    """Amazon S3's COMPOSITE CRC32: CRC32 of the concatenated binary part CRC32s, then -N."""
    joined = b"".join((zlib.crc32(d) & 0xFFFFFFFF).to_bytes(4, "big") for d in parts)
    return crc32_b64(joined) + ("-%d" % len(parts) if suffix else "")


def put(t, bucket, key, data, headers=None, **kw):
    return t.request("PUT", bucket, key, headers=headers, body=data, **kw)


def must(resp, status, what):
    if resp.status != status:
        code, fields = resp.error()
        raise RuntimeError("%s: expected %d, got %d %s %s" % (what, status, resp.status, code, fields.get("Message")))
    return resp


def summary(p, resp, extra_headers=(), error_fields=()):
    code, fields = resp.error()
    out = {"status": resp.status}
    if resp.status >= 300 and resp.status != 304:
        out["code"] = code
    for name in error_fields:
        out[name] = p.norm(fields.get(name))
    for h in extra_headers:
        out[h] = p.norm(resp.header(h))
    return out


def multipart(t, bucket, key, parts, create_headers=None, complete_headers=None, checksum=None, virtual=False):
    """Create, upload, and complete; returns the completion response."""
    r = must(t.request("POST", bucket, key, query=[("uploads", "")], headers=create_headers, virtual=virtual),
             200, "CreateMultipartUpload")
    upload_id = ET.fromstring(r.body).find("{*}UploadId").text
    entries = []
    for i, data in enumerate(parts, start=1):
        headers = {}
        if checksum == "CRC32":
            headers["x-amz-checksum-crc32"] = crc32_b64(data)
        r = must(t.request("PUT", bucket, key, query=[("partNumber", str(i)), ("uploadId", upload_id)],
                           headers=headers, body=data, virtual=virtual), 200, "UploadPart")
        part = "<Part><PartNumber>%d</PartNumber><ETag>%s</ETag>" % (i, r.header("etag"))
        if checksum == "CRC32":
            part += "<ChecksumCRC32>%s</ChecksumCRC32>" % headers["x-amz-checksum-crc32"]
        entries.append(part + "</Part>")
    doc = ("<CompleteMultipartUpload>%s</CompleteMultipartUpload>" % "".join(entries)).encode()
    resp = t.request("POST", bucket, key, query=[("uploadId", upload_id)], headers=complete_headers, body=doc,
                     virtual=virtual)
    if resp.status != 200 or b"<Error>" in resp.body:
        t.request("DELETE", bucket, key, query=[("uploadId", upload_id)], virtual=virtual)
    return resp


def version_of(resp):
    return resp.header("x-amz-version-id")


# ----------------------------------------------------------------------------------------------------------------------
# Probes. Each takes (Probe, names) and returns a dict of normalized observations.
# ----------------------------------------------------------------------------------------------------------------------

PROBES = []


def probe(pid, item, question):
    def wrap(fn):
        PROBES.append((pid, item, question, fn))
        return fn
    return wrap


@probe("DEL-1", "S03", "DeleteObject?versionId=null of a missing key in an unversioned bucket")
def _(p, n):
    return summary(p, p.t.request("DELETE", n.ref, n.k("del1-missing"), query=[("versionId", "null")]),
                   extra_headers=("x-amz-delete-marker", "x-amz-version-id"))


@probe("DEL-2", "S03", "DeleteObject?versionId=null of an existing key in an unversioned bucket (and is it gone)")
def _(p, n):
    t = p.t
    key = n.k("del2")
    must(put(t, n.ref, key, b"x"), 200, "put")
    r = t.request("DELETE", n.ref, key, query=[("versionId", "null")])
    out = summary(p, r, extra_headers=("x-amz-delete-marker", "x-amz-version-id"))
    out["after_get_status"] = t.request("GET", n.ref, key).status
    return out


@probe("DEL-3", "S03", "DeleteObject of an existing key in an unversioned bucket with a well-formed versionId it "
                       "does not have (another object's version)")
def _(p, n):
    t = p.t
    key = n.k("del3")
    must(put(t, n.ref, key, b"x"), 200, "put")
    r = t.request("DELETE", n.ref, key, query=[("versionId", n.foreign_version)])
    out = summary(p, r, extra_headers=("x-amz-delete-marker", "x-amz-version-id"), error_fields=("Message",))
    out["after_get_status"] = t.request("GET", n.ref, key).status
    t.request("DELETE", n.ref, key)
    return out


@probe("DEL-4", "S03", "DeleteObject of an existing key in a versioned bucket with a well-formed versionId it does "
                       "not have")
def _(p, n):
    t = p.t
    key = n.k("del4")
    must(put(t, n.ver, key, b"x"), 200, "put")
    r = t.request("DELETE", n.ver, key, query=[("versionId", n.foreign_version)])
    out = summary(p, r, extra_headers=("x-amz-delete-marker", "x-amz-version-id"), error_fields=("Message",))
    out["after_get_status"] = t.request("GET", n.ver, key).status
    return out


@probe("DEL-5", "S03", "DeleteObject of a missing key in a versioned bucket with a well-formed versionId")
def _(p, n):
    r = p.t.request("DELETE", n.ver, n.k("del5-missing"), query=[("versionId", n.foreign_version)])
    return summary(p, r, extra_headers=("x-amz-delete-marker", "x-amz-version-id"), error_fields=("Message",))


@probe("DEL-6", "S03", "DeleteObject in a versioned bucket with a malformed versionId")
def _(p, n):
    t = p.t
    key = n.k("del6")
    must(put(t, n.ver, key, b"x"), 200, "put")
    r = t.request("DELETE", n.ver, key, query=[("versionId", "not-a-version-id")])
    return summary(p, r, error_fields=("Message", "ArgumentName"))


@probe("DEL-7", "S03", "DeleteObject?versionId=null of a key in a versioned bucket that has no null version")
def _(p, n):
    t = p.t
    key = n.k("del7")
    must(put(t, n.ver, key, b"x"), 200, "put")
    r = t.request("DELETE", n.ver, key, query=[("versionId", "null")])
    out = summary(p, r, extra_headers=("x-amz-delete-marker", "x-amz-version-id"))
    out["after_get_status"] = t.request("GET", n.ver, key).status
    return out


@probe("DEL-8", "S03", "GetObject with a well-formed versionId the key does not have (reference)")
def _(p, n):
    t = p.t
    key = n.k("del8")
    must(put(t, n.ver, key, b"x"), 200, "put")
    return summary(p, t.request("GET", n.ver, key, query=[("versionId", n.foreign_version)]))


@probe("DEL-9", "S03", "GetObject in a versioned bucket with a malformed versionId (reference)")
def _(p, n):
    t = p.t
    key = n.k("del9")
    must(put(t, n.ver, key, b"x"), 200, "put")
    return summary(p, t.request("GET", n.ver, key, query=[("versionId", "not-a-version-id")]),
                   error_fields=("Message", "ArgumentName"))


@probe("DEL-10", "S03", "DeleteObject in an unversioned bucket with a malformed versionId")
def _(p, n):
    t = p.t
    key = n.k("del10")
    must(put(t, n.ref, key, b"x"), 200, "put")
    r = t.request("DELETE", n.ref, key, query=[("versionId", "not-a-version-id")])
    out = summary(p, r, error_fields=("Message", "ArgumentName"))
    out["after_get_status"] = t.request("GET", n.ref, key).status
    return out


@probe("CHK-1", "S10", "PutObject with no checksum: returned checksum headers")
def _(p, n):
    r = must(put(p.t, n.ref, n.k("chk1"), b"hello"), 200, "put")
    return {"status": r.status,
            "x-amz-checksum-crc64nvme": r.header("x-amz-checksum-crc64nvme") is not None,
            "x-amz-checksum-crc32": r.header("x-amz-checksum-crc32") is not None,
            "x-amz-checksum-type": r.header("x-amz-checksum-type")}


@probe("CHK-2", "S10", "HeadObject with x-amz-checksum-mode ENABLED of an object put with no checksum")
def _(p, n):
    key = n.k("chk2")
    must(put(p.t, n.ref, key, b"hello"), 200, "put")
    r = p.t.request("HEAD", n.ref, key, headers={"x-amz-checksum-mode": "ENABLED"})
    return {"status": r.status,
            "x-amz-checksum-crc64nvme": r.header("x-amz-checksum-crc64nvme"),
            "x-amz-checksum-type": r.header("x-amz-checksum-type")}


@probe("CHK-3", "S10", "PutObject with x-amz-sdk-checksum-algorithm CRC32 and no checksum value")
def _(p, n):
    key = n.k("chk3")
    r = put(p.t, n.ref, key, b"hello", headers={"x-amz-sdk-checksum-algorithm": "CRC32"})
    out = summary(p, r, error_fields=("Message",))
    out["x-amz-checksum-crc32"] = r.header("x-amz-checksum-crc32") is not None
    out["x-amz-checksum-crc64nvme"] = r.header("x-amz-checksum-crc64nvme") is not None
    return out


@probe("CHK-4", "S10", "aws-chunked STREAMING-UNSIGNED-PAYLOAD-TRAILER with x-amz-trailer naming a CRC32 the body "
                       "does not carry")
def _(p, n):
    key = n.k("chk4")
    data = b"hello world"
    body = ("%x\r\n" % len(data)).encode() + data + b"\r\n0\r\n\r\n"
    r = p.t.request("PUT", n.ref, key, body=body, payload_hash="STREAMING-UNSIGNED-PAYLOAD-TRAILER",
                    headers={"content-encoding": "aws-chunked", "x-amz-decoded-content-length": str(len(data)),
                             "x-amz-trailer": "x-amz-checksum-crc32"})
    out = summary(p, r, error_fields=("Message",))
    out["after_get_status"] = p.t.request("HEAD", n.ref, key).status
    return out


@probe("CHK-5", "S10", "CopyObject of a multipart source with a composite CRC32 (no checksum header on the copy)")
def _(p, n):
    t = p.t
    src, dst = n.k("chk5-src"), n.k("chk5-dst")
    parts = [b"a" * (5 * 1024 * 1024), b"b" * 1024]
    must(multipart(t, n.ref, src, parts, create_headers={"x-amz-checksum-algorithm": "CRC32"}, checksum="CRC32"),
         200, "multipart")
    hs = t.request("HEAD", n.ref, src, headers={"x-amz-checksum-mode": "ENABLED"})
    r = must(t.request("PUT", n.ref, dst, headers={"x-amz-copy-source": "/%s/%s" % (n.ref, src)}), 200, "copy")
    hd = t.request("HEAD", n.ref, dst, headers={"x-amz-checksum-mode": "ENABLED"})
    copy_result = ET.fromstring(r.body)
    algos = [c.tag.split("}")[-1] for c in copy_result if c.tag.split("}")[-1].startswith("Checksum")]
    return {"source_type": hs.header("x-amz-checksum-type"),
            "source_crc32_has_part_suffix": (hs.header("x-amz-checksum-crc32") or "").endswith("-2"),
            "copy_result_checksum_elements": sorted(algos),
            "copy_type": hd.header("x-amz-checksum-type"),
            "copy_crc32": hd.header("x-amz-checksum-crc32") is not None,
            "copy_crc32_equals_whole_object_crc32": hd.header("x-amz-checksum-crc32") == crc32_b64(b"".join(parts)),
            "copy_crc64nvme": hd.header("x-amz-checksum-crc64nvme") is not None}


@probe("CHK-6", "S10", "GetObject with Range and x-amz-checksum-mode ENABLED: is the whole-object checksum returned")
def _(p, n):
    key = n.k("chk6")
    must(put(p.t, n.ref, key, b"hello world"), 200, "put")
    r = p.t.request("GET", n.ref, key, headers={"range": "bytes=0-4", "x-amz-checksum-mode": "ENABLED"})
    whole = p.t.request("GET", n.ref, key, headers={"x-amz-checksum-mode": "ENABLED"})
    return {"status": r.status,
            "range_checksum_headers": sorted(h for h in r.headers if h.startswith("x-amz-checksum-")),
            "whole_checksum_headers": sorted(h for h in whole.headers if h.startswith("x-amz-checksum-"))}


def _cond_object(p, n, key):
    r = must(put(p.t, n.ref, key, b"conditional"), 200, "put")
    return r.header("etag")


@probe("CND-1", "S12", "GetObject If-Modified-Since one day in the future")
def _(p, n):
    key = n.k("cnd1")
    _cond_object(p, n, key)
    future = (datetime.datetime.now(datetime.timezone.utc) + datetime.timedelta(days=1)).strftime(
        "%a, %d %b %Y %H:%M:%S GMT")
    return summary(p, p.t.request("GET", n.ref, key, headers={"if-modified-since": future}))


@probe("CND-2", "S12", "GetObject If-Match with the ETag unquoted")
def _(p, n):
    key = n.k("cnd2")
    etag = _cond_object(p, n, key)
    return summary(p, p.t.request("GET", n.ref, key, headers={"if-match": etag.strip('"')}))


@probe("CND-3", "S12", "GetObject If-Match with a W/ weak ETag")
def _(p, n):
    key = n.k("cnd3")
    etag = _cond_object(p, n, key)
    return summary(p, p.t.request("GET", n.ref, key, headers={"if-match": "W/" + etag}))


@probe("CND-4", "S12", "GetObject If-None-Match with the ETag unquoted")
def _(p, n):
    key = n.k("cnd4")
    etag = _cond_object(p, n, key)
    return summary(p, p.t.request("GET", n.ref, key, headers={"if-none-match": etag.strip('"')}))


@probe("CND-5", "S12", "GetObject If-None-Match with a W/ weak ETag")
def _(p, n):
    key = n.k("cnd5")
    etag = _cond_object(p, n, key)
    return summary(p, p.t.request("GET", n.ref, key, headers={"if-none-match": "W/" + etag}))


@probe("CND-6", "S12", "GetObject If-Match with a wrong ETag: the 412 body")
def _(p, n):
    key = n.k("cnd6")
    _cond_object(p, n, key)
    r = p.t.request("GET", n.ref, key, headers={"if-match": '"0123456789abcdef0123456789abcdef"'})
    return summary(p, r, error_fields=("Message", "Condition"))


@probe("CND-7", "S12", "GetObject If-Unmodified-Since in the past: the 412 body")
def _(p, n):
    key = n.k("cnd7")
    _cond_object(p, n, key)
    r = p.t.request("GET", n.ref, key, headers={"if-unmodified-since": "Mon, 01 Jan 2001 00:00:00 GMT"})
    return summary(p, r, error_fields=("Condition",))


@probe("CND-8", "S12", "GetObject If-None-Match on a versioned object: headers on the 304")
def _(p, n):
    t = p.t
    key = n.k("cnd8")
    r = must(put(t, n.ver, key, b"v"), 200, "put")
    r = t.request("GET", n.ver, key, headers={"if-none-match": r.header("etag")})
    return {"status": r.status,
            "x-amz-version-id": r.header("x-amz-version-id") is not None,
            "etag": r.header("etag") is not None,
            "last-modified": r.header("last-modified") is not None,
            "content-length": r.header("content-length"),
            "content-type": r.header("content-type") is not None}


@probe("CND-9", "S12", "PutObjectTagging: does Last-Modified change")
def _(p, n):
    t = p.t
    key = n.k("cnd9")
    must(put(t, n.ref, key, b"tags"), 200, "put")
    before = t.request("HEAD", n.ref, key)
    time.sleep(2.1)
    doc = b"<Tagging><TagSet><Tag><Key>a</Key><Value>b</Value></Tag></TagSet></Tagging>"
    must(t.request("PUT", n.ref, key, query=[("tagging", "")], body=doc, headers={"content-md5": md5_b64(doc)}),
         200, "tagging")
    after = t.request("HEAD", n.ref, key)
    return {"last_modified_unchanged": before.header("last-modified") == after.header("last-modified"),
            "etag_unchanged": before.header("etag") == after.header("etag")}


@probe("CND-10", "S12", "CopyObject with x-amz-copy-source-if-modified-since one day in the future")
def _(p, n):
    t = p.t
    src, dst = n.k("cnd10-src"), n.k("cnd10-dst")
    must(put(t, n.ref, src, b"src"), 200, "put")
    future = (datetime.datetime.now(datetime.timezone.utc) + datetime.timedelta(days=1)).strftime(
        "%a, %d %b %Y %H:%M:%S GMT")
    r = t.request("PUT", n.ref, dst, headers={"x-amz-copy-source": "/%s/%s" % (n.ref, src),
                                              "x-amz-copy-source-if-modified-since": future})
    return summary(p, r)


@probe("CW-1", "S13", "PutObject If-None-Match * on an existing key")
def _(p, n):
    key = n.k("cw1")
    must(put(p.t, n.ref, key, b"one"), 200, "put")
    return summary(p, put(p.t, n.ref, key, b"two", headers={"if-none-match": "*"}), error_fields=("Condition",))


@probe("CW-2", "S13", "PutObject If-Match with a wrong ETag on an existing key")
def _(p, n):
    key = n.k("cw2")
    must(put(p.t, n.ref, key, b"one"), 200, "put")
    return summary(p, put(p.t, n.ref, key, b"two", headers={"if-match": '"0123456789abcdef0123456789abcdef"'}),
                   error_fields=("Condition",))


@probe("CW-3", "S13", "PutObject If-Match on a missing key")
def _(p, n):
    return summary(p, put(p.t, n.ref, n.k("cw3-missing"), b"x",
                          headers={"if-match": '"0123456789abcdef0123456789abcdef"'}))


@probe("CW-4", "S13", "DeleteObject If-Match with a wrong ETag (general purpose bucket)")
def _(p, n):
    t = p.t
    key = n.k("cw4")
    must(put(t, n.ref, key, b"one"), 200, "put")
    r = t.request("DELETE", n.ref, key, headers={"if-match": '"0123456789abcdef0123456789abcdef"'})
    out = summary(p, r, error_fields=("Condition",))
    out["after_get_status"] = t.request("GET", n.ref, key).status
    return out


@probe("CW-5", "S13", "DeleteObject If-Match on a missing key")
def _(p, n):
    r = p.t.request("DELETE", n.ref, n.k("cw5-missing"), headers={"if-match": '"0123456789abcdef0123456789abcdef"'})
    return summary(p, r)


@probe("CW-6", "S13", "CopyObject with If-None-Match * on an existing destination")
def _(p, n):
    t = p.t
    src, dst = n.k("cw6-src"), n.k("cw6-dst")
    must(put(t, n.ref, src, b"src"), 200, "put")
    must(put(t, n.ref, dst, b"dst"), 200, "put")
    r = t.request("PUT", n.ref, dst, headers={"x-amz-copy-source": "/%s/%s" % (n.ref, src), "if-none-match": "*"})
    out = summary(p, r, error_fields=("Condition",))
    out["destination_unchanged"] = t.request("GET", n.ref, dst).body == b"dst"
    return out


@probe("CW-7", "S13", "CompleteMultipartUpload with If-None-Match * on an existing key")
def _(p, n):
    t = p.t
    key = n.k("cw7")
    must(put(t, n.ref, key, b"existing"), 200, "put")
    r = multipart(t, n.ref, key, [b"part"], complete_headers={"if-none-match": "*"})
    return summary(p, r, error_fields=("Condition",))


@probe("VH-1", "S17", "CompleteMultipartUpload Location, path-style request")
def _(p, n):
    key = n.k("vh1")
    r = must(multipart(p.t, n.ref, key, [b"part"]), 200, "multipart")
    return {"Location": p.norm(ET.fromstring(r.body).find("{*}Location").text)}


@probe("VH-2", "S17", "CompleteMultipartUpload Location, virtual-hosted request")
def _(p, n):
    key = n.k("vh2")
    r = must(multipart(p.t, n.ref, key, [b"part"], virtual=True), 200, "multipart")
    return {"Location": p.norm(ET.fromstring(r.body).find("{*}Location").text)}


@probe("VH-3", "S17", "GetObject of a missing key, path-style: error Resource")
def _(p, n):
    r = p.t.request("GET", n.ref, n.k("vh3-missing"))
    return summary(p, r, error_fields=("Resource", "Key"))


@probe("VH-4", "S17", "GetObject of a missing key, virtual-hosted: error Resource")
def _(p, n):
    r = p.t.request("GET", n.ref, n.k("vh4-missing"), virtual=True)
    return summary(p, r, error_fields=("Resource", "Key"))


@probe("VH-5", "S17", "A host two labels under the base domain names a dotted bucket")
def _(p, n):
    bucket = n.tag + ".x"
    host = "%s.%s" % (bucket, p.t.base_domain)
    r = p.t.request("GET", bucket, "key", virtual=True, host_override=host)
    return summary(p, r, error_fields=("BucketName",))


@probe("MD5-1", "S09", "PutObject with a Content-MD5 that is not base64")
def _(p, n):
    return summary(p, put(p.t, n.ref, n.k("md51"), b"x", headers={"content-md5": "not base64!"}))


@probe("MD5-2", "S09", "PutObject with a Content-MD5 that is base64 of 15 bytes")
def _(p, n):
    return summary(p, put(p.t, n.ref, n.k("md52"), b"x", headers={"content-md5": b64(b"\x01" * 15)}))


@probe("MD5-3", "S09", "PutObject with a wrong Content-MD5")
def _(p, n):
    return summary(p, put(p.t, n.ref, n.k("md53"), b"x", headers={"content-md5": md5_b64(b"y")}))


@probe("ACL-1", "S16", "PutObject x-amz-acl with an undefined canned ACL (ACLs disabled)")
def _(p, n):
    return summary(p, put(p.t, n.own, n.k("acl1"), b"x", headers={"x-amz-acl": "everyone"}))


@probe("ACL-2", "S16", "PutObject x-amz-acl public-read (ACLs disabled)")
def _(p, n):
    return summary(p, put(p.t, n.own, n.k("acl2"), b"x", headers={"x-amz-acl": "public-read"}))


@probe("ACL-3", "S16", "GetObjectAcl with a well-formed versionId the key does not have")
def _(p, n):
    t = p.t
    key = n.k("acl3")
    must(put(t, n.ver, key, b"x"), 200, "put")
    return summary(p, t.request("GET", n.ver, key, query=[("acl", ""), ("versionId", n.foreign_version)]))


@probe("ACL-4", "S16", "GetObjectAcl of a delete marker version")
def _(p, n):
    t = p.t
    key = n.k("acl4")
    must(put(t, n.ver, key, b"x"), 200, "put")
    marker = version_of(must(t.request("DELETE", n.ver, key), 204, "delete"))
    p.alias(marker, "<marker-version>")
    return summary(p, t.request("GET", n.ver, key, query=[("acl", ""), ("versionId", marker)]),
                   extra_headers=("x-amz-delete-marker",))


def _owner_id(p, bucket):
    """The bucket owner's canonical ID (aliased to <owner-id> in what the probe records)."""
    r = must(p.t.request("GET", bucket, query=[("acl", "")]), 200, "GetBucketAcl")
    owner = ET.fromstring(r.body).findtext("{*}Owner/{*}ID")
    p.alias(owner, "<owner-id>")
    return owner


def _grantee_tag(p, resp):
    """The opening tag of the first Grantee element, as sent (namespace declarations and the type attribute)."""
    m = re.search(rb"<Grantee\b[^>]*>", resp.body or b"")
    return m.group(0).decode() if m else None  # no names or IDs in it; norm would rewrite "http://" on a node


@probe("ACL-5", "S16", "PutBucketAcl with no x-amz-acl, no grant header, and no body (ACLs disabled)")
def _(p, n):
    return summary(p, p.t.request("PUT", n.own, query=[("acl", "")]), error_fields=("Message",))


@probe("ACL-6", "S16", "PutObjectAcl with no x-amz-acl, no grant header, and no body (ACLs disabled)")
def _(p, n):
    key = n.k("acl6")
    must(put(p.t, n.own, key, b"x"), 200, "put")
    return summary(p, p.t.request("PUT", n.own, key, query=[("acl", "")]), error_fields=("Message",))


@probe("ACL-7", "S16", "PutBucketAcl with x-amz-acl private and an x-amz-grant-full-control header for the owner "
                       "(ACLs disabled)")
def _(p, n):
    owner = _owner_id(p, n.own)
    headers = {"x-amz-acl": "private", "x-amz-grant-full-control": 'id="%s"' % owner}
    return summary(p, p.t.request("PUT", n.own, query=[("acl", "")], headers=headers), error_fields=("Message",))


@probe("ACL-8", "S16", "PutObjectAcl with x-amz-acl private and an x-amz-grant-full-control header for the owner "
                       "(ACLs disabled)")
def _(p, n):
    owner = _owner_id(p, n.own)
    key = n.k("acl8")
    must(put(p.t, n.own, key, b"x"), 200, "put")
    headers = {"x-amz-acl": "private", "x-amz-grant-full-control": 'id="%s"' % owner}
    return summary(p, p.t.request("PUT", n.own, key, query=[("acl", "")], headers=headers), error_fields=("Message",))


@probe("ACL-9", "S16", "GetBucketAcl (ACLs disabled): how the owner's grantee is written")
def _(p, n):
    _owner_id(p, n.own)
    r = p.t.request("GET", n.own, query=[("acl", "")])
    out = summary(p, r)
    out["grantee_tag"] = _grantee_tag(p, r)
    out["grants"] = len(ET.fromstring(r.body).findall("{*}AccessControlList/{*}Grant")) if r.status == 200 else None
    return out


@probe("ACL-10", "S16", "GetObjectAcl (ACLs disabled): how the owner's grantee is written")
def _(p, n):
    _owner_id(p, n.own)
    key = n.k("acl10")
    must(put(p.t, n.own, key, b"x"), 200, "put")
    r = p.t.request("GET", n.own, key, query=[("acl", "")])
    out = summary(p, r)
    out["grantee_tag"] = _grantee_tag(p, r)
    return out


_ABORT_ACTION = "<AbortIncompleteMultipartUpload><DaysAfterInitiation>7</DaysAfterInitiation></AbortIncompleteMultipartUpload>"
_NONCURRENT_ACTION = "<NoncurrentVersionExpiration><NoncurrentDays>30</NoncurrentDays></NoncurrentVersionExpiration>"


def _put_lifecycle(p, bucket, rules):
    doc = ("<LifecycleConfiguration>%s</LifecycleConfiguration>" % rules).encode()
    return p.t.request("PUT", bucket, query=[("lifecycle", "")], body=doc, headers={"content-md5": md5_b64(doc)})


@probe("LC-1", "S16", "PutBucketLifecycleConfiguration with one whole-bucket AbortIncompleteMultipartUpload rule: "
                      "status and x-amz-transition-default-minimum-object-size")
def _(p, n):
    rule = "<Rule><ID>abort</ID><Filter><Prefix></Prefix></Filter><Status>Enabled</Status>%s</Rule>" % _ABORT_ACTION
    r = _put_lifecycle(p, n.own, rule)
    out = summary(p, r, extra_headers=("x-amz-transition-default-minimum-object-size",), error_fields=("Message",))
    p.t.request("DELETE", n.own, query=[("lifecycle", "")])
    return out


@probe("LC-2", "S16", "PutBucketLifecycleConfiguration with a rule that has both Filter and Prefix")
def _(p, n):
    rule = ("<Rule><ID>both</ID><Prefix></Prefix><Filter><Prefix></Prefix></Filter><Status>Enabled</Status>%s</Rule>"
            % _ABORT_ACTION)
    return summary(p, _put_lifecycle(p, n.own, rule), error_fields=("Message",))


@probe("LC-3", "S16", "PutBucketLifecycleConfiguration with a rule that has neither Filter nor Prefix")
def _(p, n):
    rule = "<Rule><ID>neither</ID><Status>Enabled</Status>%s</Rule>" % _ABORT_ACTION
    return summary(p, _put_lifecycle(p, n.own, rule), error_fields=("Message",))


@probe("LC-4", "S16", "PutBucketLifecycleConfiguration with two rules sharing an ID")
def _(p, n):
    rules = ("<Rule><ID>dup</ID><Filter><Prefix></Prefix></Filter><Status>Enabled</Status>%s</Rule>"
             "<Rule><ID>dup</ID><Filter><Prefix></Prefix></Filter><Status>Enabled</Status>%s</Rule>"
             % (_ABORT_ACTION, _NONCURRENT_ACTION))
    return summary(p, _put_lifecycle(p, n.own, rules), error_fields=("Message",))


@probe("LC-5", "S16", "PutBucketLifecycleConfiguration with two rules sharing an ID, one of them a Transition: which "
                      "check answers first")
def _(p, n):
    rules = ("<Rule><ID>dup</ID><Filter><Prefix></Prefix></Filter><Status>Enabled</Status>%s</Rule>"
             "<Rule><ID>dup</ID><Filter><Prefix></Prefix></Filter><Status>Enabled</Status>"
             "<Transition><Days>30</Days><StorageClass>STANDARD_IA</StorageClass></Transition></Rule>" % _ABORT_ACTION)
    return summary(p, _put_lifecycle(p, n.own, rules), error_fields=("Message",))


@probe("VER-1", "S16", "PutBucketVersioning with an unknown Status value")
def _(p, n):
    doc = b"<VersioningConfiguration><Status>Bogus</Status></VersioningConfiguration>"
    r = p.t.request("PUT", n.ver, query=[("versioning", "")], body=doc, headers={"content-md5": md5_b64(doc)})
    return summary(p, r, error_fields=("Message",))


@probe("VER-2", "S16", "PutBucketVersioning with an empty VersioningConfiguration (no Status) on a versioned bucket")
def _(p, n):
    doc = b"<VersioningConfiguration></VersioningConfiguration>"
    r = p.t.request("PUT", n.ver, query=[("versioning", "")], body=doc, headers={"content-md5": md5_b64(doc)})
    out = summary(p, r, error_fields=("Message",))
    after = p.t.request("GET", n.ver, query=[("versioning", "")])
    out["after_status"] = ET.fromstring(after.body).findtext("{*}Status") if after.status == 200 else None
    return out


@probe("LF-1", "S10", "aws-chunked STREAMING-UNSIGNED-PAYLOAD-TRAILER whose trailer line ends in a bare LF, as mc cp "
                      "--checksum sends it")
def _(p, n):
    key = n.k("lf1")
    data = b"hello world"
    body = (("%x\r\n" % len(data)).encode() + data + b"\r\n0\r\nx-amz-checksum-crc32:" + crc32_b64(data).encode()
            + b"\n\r\n\r\n")
    r = p.t.request("PUT", n.ref, key, body=body, payload_hash="STREAMING-UNSIGNED-PAYLOAD-TRAILER",
                    headers={"content-encoding": "aws-chunked", "x-amz-decoded-content-length": str(len(data)),
                             "x-amz-trailer": "x-amz-checksum-crc32"})
    out = summary(p, r, error_fields=("Message",))
    head = p.t.request("HEAD", n.ref, key, headers={"x-amz-checksum-mode": "ENABLED"})
    out["after_head_status"] = head.status
    out["after_crc32_matches"] = head.header("x-amz-checksum-crc32") == crc32_b64(data) if head.status == 200 else None
    return out


def list_buckets(t, query):
    """ListBuckets with the given query; returns (Response, parsed dict or None)."""
    r = t.request("GET", "", query=query)
    if r.status != 200:
        return r, None
    root = ET.fromstring(r.body)
    buckets = [(b.findtext("{*}Name"), b.findtext("{*}BucketRegion")) for b in root.iter() if b.tag.endswith("}Bucket")]
    return r, {"buckets": buckets, "prefix": root.findtext("{*}Prefix"),
               "token": root.findtext("{*}ContinuationToken")}


def regions_summary(listing):
    """Whether any bucket and every bucket (of a non-empty list) carries BucketRegion."""
    regions = [region for _, region in listing["buckets"]]
    return {"any_bucket_region": any(r is not None for r in regions),
            "every_bucket_region": bool(regions) and all(r is not None for r in regions)}


def other_region(t):
    """A valid AWS region that is not the target's (the observation used eu-west-3 at us-west-1)."""
    return "eu-west-3" if t.region != "eu-west-3" else "us-west-1"


@probe("LB-1", "S04", "ListBuckets with no parameters: is BucketRegion returned")
def _(p, n):
    r, listing = list_buckets(p.t, [])
    out = {"status": r.status}
    if listing is not None:
        out["any_bucket_region"] = regions_summary(listing)["any_bucket_region"]
    return out


@probe("LB-2", "S04", "ListBuckets with prefix only: BucketRegion on every bucket, Prefix echoed")
def _(p, n):
    r, listing = list_buckets(p.t, [("prefix", n.tag)])
    out = {"status": r.status}
    if listing is not None:
        out["every_bucket_region"] = regions_summary(listing)["every_bucket_region"]
        out["prefix_echoed"] = listing["prefix"] == n.tag
    return out


@probe("LB-3", "S04", "ListBuckets with max-buckets only: BucketRegion on every bucket")
def _(p, n):
    r, listing = list_buckets(p.t, [("max-buckets", "1")])
    out = {"status": r.status}
    if listing is not None:
        out["every_bucket_region"] = regions_summary(listing)["every_bucket_region"]
    return out


@probe("LB-4", "S04", "ListBuckets with bucket-region equal to the endpoint's region: lists the matching buckets, "
                      "each with BucketRegion")
def _(p, n):
    r, listing = list_buckets(p.t, [("bucket-region", p.t.region)])
    out = {"status": r.status}
    if listing is not None:
        out["every_bucket_region"] = regions_summary(listing)["every_bucket_region"]
        out["lists_probe_buckets"] = n.ver in [name for name, _ in listing["buckets"]]
    return out


@probe("LB-5", "S04", "ListBuckets with a continuation-token and no max-buckets: the rest of the list")
def _(p, n):
    t = p.t
    full = list_buckets(t, [])[1]
    first = list_buckets(t, [("max-buckets", "1")])[1]
    if full is None or first is None or not first["token"]:
        raise RuntimeError("ListBuckets max-buckets=1 gave no continuation token (needs two or more buckets)")
    r, rest = list_buckets(t, [("continuation-token", first["token"])])
    out = {"status": r.status}
    if rest is not None:
        names = [name for name, _ in full["buckets"]]
        out["rest_of_list"] = [name for name, _ in rest["buckets"]] == names[1:]
        out["every_bucket_region"] = regions_summary(rest)["every_bucket_region"]
    return out


@probe("LB-6", "S04", "ListBuckets with bucket-region naming a valid region other than the endpoint's")
def _(p, n):
    r, _ = list_buckets(p.t, [("bucket-region", other_region(p.t))])
    return summary(p, r, error_fields=("Message",))


@probe("LB-7", "S04", "ListBuckets with bucket-region not-a-region")
def _(p, n):
    r, _ = list_buckets(p.t, [("bucket-region", "not-a-region")])
    return summary(p, r, error_fields=("Message",))


@probe("LB-8", "S04", "ListBuckets with max-buckets 10001")
def _(p, n):
    r, _ = list_buckets(p.t, [("max-buckets", "10001")])
    return summary(p, r, error_fields=("Message",))


@probe("LB-9", "S04", "ListBuckets with a garbage continuation-token")
def _(p, n):
    r, _ = list_buckets(p.t, [("continuation-token", "not-a-token!")])
    return summary(p, r, error_fields=("Message",))


# Presigned URLs (S3Server 8.2.1 adoption: S18 and the S01.4 note in L4's Log).


def _presign_object(p, n, name):
    key = n.k(name)
    must(put(p.t, n.ref, key, b"presigned"), 200, "put")
    return key


@probe("PRE-1", "S18", "SigV4 presigned GetObject whose credential scope names another service (ec2)")
def _(p, n):
    key = _presign_object(p, n, "pre1")
    r = p.t.request("GET", n.ref, key, query=p.t.presign_v4("GET", n.ref, key, service="ec2"), sign=False)
    return summary(p, r, error_fields=("Message",))


@probe("PRE-2", "S18", "SigV4 presigned GetObject whose credential scope date is the day before X-Amz-Date")
def _(p, n):
    key = _presign_object(p, n, "pre2")
    now = datetime.datetime.now(datetime.timezone.utc)
    yesterday = (now - datetime.timedelta(days=1)).strftime("%Y%m%d")
    query = p.t.presign_v4("GET", n.ref, key, scope_date=yesterday, amz_date=now.strftime("%Y%m%dT%H%M%SZ"))
    p.alias(yesterday, "<scope-date>")
    p.alias(now.strftime("%Y%m%d"), "<x-amz-date-day>")
    return summary(p, p.t.request("GET", n.ref, key, query=query, sign=False), error_fields=("Message",))


@probe("PRE-3", "S18", "SigV4 presigned GetObject with X-Amz-Expires=0")
def _(p, n):
    key = _presign_object(p, n, "pre3")
    r = p.t.request("GET", n.ref, key, query=p.t.presign_v4("GET", n.ref, key, expires=0), sign=False)
    return summary(p, r, error_fields=("Message",))


@probe("PRE-4", "S18", "SigV4 presigned GetObject that also carries a (valid) SigV4 Authorization header")
def _(p, n):
    key = _presign_object(p, n, "pre4")
    r = p.t.request("GET", n.ref, key, query=p.t.presign_v4("GET", n.ref, key))
    return summary(p, r, error_fields=("Message",))


@probe("PRE-5", "S18", "SigV2 presigned GetObject that also carries a (valid) SigV4 Authorization header")
def _(p, n):
    key = _presign_object(p, n, "pre5")
    r = p.t.request("GET", n.ref, key, query=p.t.presign_v2("GET", n.ref, key, int(time.time()) + 300))
    return summary(p, r, error_fields=("Message",))


@probe("PRE-6", "S18", "SigV2 presigned GetObject that expired a minute ago")
def _(p, n):
    key = _presign_object(p, n, "pre6")
    r = p.t.request("GET", n.ref, key, query=p.t.presign_v2("GET", n.ref, key, int(time.time()) - 60), sign=False)
    return summary(p, r, error_fields=("Message",))


@probe("PRE-7", "S18", "SigV4 presigned GetObject that expired (signed two hours ago for 60 seconds), reference")
def _(p, n):
    key = _presign_object(p, n, "pre7")
    then = (datetime.datetime.now(datetime.timezone.utc) - datetime.timedelta(hours=2)).strftime("%Y%m%dT%H%M%SZ")
    r = p.t.request("GET", n.ref, key, query=p.t.presign_v4("GET", n.ref, key, expires=60, amz_date=then),
                    sign=False)
    return summary(p, r, error_fields=("Message",))


@probe("CHK-7", "S10", "aws-chunked STREAMING-UNSIGNED-PAYLOAD-TRAILER with x-amz-trailer naming CRC32 and the body "
                       "carrying a CRC32C trailer instead")
def _(p, n):
    key = n.k("chk7")
    data = b"hello world"
    crc32c = "yZRlqg=="  # CRC32C of "hello world"
    body = (("%x\r\n" % len(data)).encode() + data + b"\r\n0\r\nx-amz-checksum-crc32c:" + crc32c.encode()
            + b"\r\n\r\n")
    r = p.t.request("PUT", n.ref, key, body=body, payload_hash="STREAMING-UNSIGNED-PAYLOAD-TRAILER",
                    headers={"content-encoding": "aws-chunked", "x-amz-decoded-content-length": str(len(data)),
                             "x-amz-trailer": "x-amz-checksum-crc32"})
    out = summary(p, r, error_fields=("Message",))
    out["after_get_status"] = p.t.request("HEAD", n.ref, key).status
    return out


@probe("CHK-8", "S10", "PutObject with a wrong x-amz-checksum-crc32: the BadDigest message")
def _(p, n):
    r = put(p.t, n.ref, n.k("chk8"), b"hello", headers={"x-amz-checksum-crc32": crc32_b64(b"other")})
    return summary(p, r, error_fields=("Message",))


# Multipart checksums (S11).


class Upload(object):
    """One multipart upload driven step by step; abort() is safe to call after a completion."""

    def __init__(self, t, bucket, key, create_headers=None):
        self.t, self.bucket, self.key = t, bucket, key
        r = must(t.request("POST", bucket, key, query=[("uploads", "")], headers=create_headers), 200,
                 "CreateMultipartUpload")
        self.upload_id = ET.fromstring(r.body).find("{*}UploadId").text
        self.create = r

    def part(self, number, data, headers=None):
        return self.t.request("PUT", self.bucket, self.key,
                              query=[("partNumber", str(number)), ("uploadId", self.upload_id)],
                              headers=headers, body=data)

    def complete(self, parts, headers=None):
        """parts: list of (number, etag, {ChecksumXXX: value})."""
        entries = []
        for number, etag, checksums in parts:
            entries.append("<Part><PartNumber>%d</PartNumber><ETag>%s</ETag>%s</Part>" % (
                number, etag, "".join("<%s>%s</%s>" % (k, v, k) for k, v in (checksums or {}).items())))
        doc = ("<CompleteMultipartUpload>%s</CompleteMultipartUpload>" % "".join(entries)).encode()
        return self.t.request("POST", self.bucket, self.key, query=[("uploadId", self.upload_id)], headers=headers,
                              body=doc)

    def abort(self):
        self.t.request("DELETE", self.bucket, self.key, query=[("uploadId", self.upload_id)])


def completion(p, r):
    """Status, error code and message, and the checksum elements of a CompleteMultipartUpload answer (Amazon S3 can
    answer 200 with an <Error> body)."""
    out = {"status": r.status}
    code, fields = r.error()
    if code:
        out["code"] = code
        out["Message"] = p.norm(fields.get("Message"))
    elif r.status == 200:
        root = ET.fromstring(r.body)
        out["result_checksum_elements"] = sorted(c.tag.split("}")[-1] for c in root
                                                 if c.tag.split("}")[-1].startswith("Checksum"))
    return out


def checksum_headers(r):
    return sorted(h for h in r.headers if h.startswith("x-amz-checksum-"))


@probe("MPC-1", "S11", "CompleteMultipartUpload of a CRC32 (COMPOSITE) upload that omits a part's checksum")
def _(p, n):
    data = b"mpc1 part"
    up = Upload(p.t, n.ref, n.k("mpc1"), {"x-amz-checksum-algorithm": "CRC32"})
    try:
        r = must(up.part(1, data, {"x-amz-checksum-crc32": crc32_b64(data)}), 200, "UploadPart")
        return completion(p, up.complete([(1, r.header("etag"), None)]))
    finally:
        up.abort()


@probe("MPC-2", "S11", "CompleteMultipartUpload of a COMPOSITE CRC32 upload with x-amz-checksum-type FULL_OBJECT")
def _(p, n):
    data = b"mpc2 part"
    up = Upload(p.t, n.ref, n.k("mpc2"), {"x-amz-checksum-algorithm": "CRC32"})
    try:
        r = must(up.part(1, data, {"x-amz-checksum-crc32": crc32_b64(data)}), 200, "UploadPart")
        return completion(p, up.complete([(1, r.header("etag"), {"ChecksumCRC32": crc32_b64(data)})],
                                         {"x-amz-checksum-type": "FULL_OBJECT"}))
    finally:
        up.abort()


@probe("MPC-3", "S11", "UploadPart with a SHA256 checksum to an upload created with CRC32")
def _(p, n):
    data = b"mpc3 part"
    up = Upload(p.t, n.ref, n.k("mpc3"), {"x-amz-checksum-algorithm": "CRC32"})
    try:
        return summary(p, up.part(1, data, {"x-amz-checksum-sha256": sha256_b64(data)}), error_fields=("Message",))
    finally:
        up.abort()


@probe("MPC-4", "S11", "Multipart upload naming no algorithm, parts with no checksum: the object's checksum")
def _(p, n):
    key = n.k("mpc4")
    parts = [b"a" * (5 * 1024 * 1024), b"mpc4 tail"]
    up = Upload(p.t, n.ref, key)
    try:
        create_alg = up.create.header("x-amz-checksum-algorithm")
        etags = [must(up.part(i, d), 200, "UploadPart").header("etag") for i, d in enumerate(parts, start=1)]
        out = completion(p, up.complete([(i, e, None) for i, e in enumerate(etags, start=1)]))
    finally:
        up.abort()
    h = p.t.request("HEAD", n.ref, key, headers={"x-amz-checksum-mode": "ENABLED"})
    out["create_checksum_algorithm"] = create_alg
    out["head_checksum_headers"] = checksum_headers(h)
    out["head_checksum_type"] = h.header("x-amz-checksum-type")
    out["crc64nvme_equals_whole_object"] = h.header("x-amz-checksum-crc64nvme") == crc64nvme_b64(b"".join(parts))
    return out


@probe("MPC-5", "S11", "Multipart upload naming no algorithm, a part sent with a CRC32 checksum: ListParts, a "
                       "Complete listing ChecksumCRC32, then a Complete listing none")
def _(p, n):
    key = n.k("mpc5")
    data = b"mpc5 part"
    up = Upload(p.t, n.ref, key)
    try:
        r = up.part(1, data, {"x-amz-checksum-crc32": crc32_b64(data)})
        out = {"part_status": r.status, "part_checksum_headers": checksum_headers(r)}
        etag = r.header("etag")
        lp = p.t.request("GET", n.ref, key, query=[("uploadId", up.upload_id)])
        root = ET.fromstring(lp.body)
        out["list_parts_top_checksum_elements"] = sorted(c.tag.split("}")[-1] for c in root
                                                         if c.tag.split("}")[-1].startswith("Checksum"))
        out["list_parts_part_checksum_elements"] = sorted(c.tag.split("}")[-1] for part in root.findall("{*}Part")
                                                          for c in part if c.tag.split("}")[-1].startswith("Checksum"))
        listed = completion(p, up.complete([(1, etag, {"ChecksumCRC32": crc32_b64(data)})]))
        out.update({"listed_" + k: v for k, v in listed.items()})
        nvme = completion(p, up.complete([(1, etag, {"ChecksumCRC64NVME": crc64nvme_b64(data)})]))
        out.update({"listed_crc64nvme_" + k: v for k, v in nvme.items()})
        bare = completion(p, up.complete([(1, etag, None)]))
        out.update({"unlisted_" + k: v for k, v in bare.items()})
    finally:
        up.abort()
    h = p.t.request("HEAD", n.ref, key, headers={"x-amz-checksum-mode": "ENABLED"})
    out["head_checksum_headers"] = checksum_headers(h)
    out["head_checksum_type"] = h.header("x-amz-checksum-type")
    out["head_crc64nvme_equals_object"] = h.header("x-amz-checksum-crc64nvme") == crc64nvme_b64(data)
    return out


@probe("MPC-6", "S11", "GetObject partNumber=1 with checksum mode of a COMPOSITE and of a FULL_OBJECT CRC32 upload")
def _(p, n):
    out = {}
    parts = [b"c" * (5 * 1024 * 1024), b"mpc6 tail"]
    for label, ctype in (("composite", "COMPOSITE"), ("full_object", "FULL_OBJECT")):
        key = n.k("mpc6-" + label)
        up = Upload(p.t, n.ref, key, {"x-amz-checksum-algorithm": "CRC32", "x-amz-checksum-type": ctype})
        try:
            entries = []
            for i, d in enumerate(parts, start=1):
                r = must(up.part(i, d, {"x-amz-checksum-crc32": crc32_b64(d)}), 200, "UploadPart")
                entries.append((i, r.header("etag"), {"ChecksumCRC32": crc32_b64(d)}))
            must(up.complete(entries), 200, "Complete")
        finally:
            up.abort()
        r = p.t.request("GET", n.ref, key, query=[("partNumber", "1")], headers={"x-amz-checksum-mode": "ENABLED"})
        out[label + "_status"] = r.status
        out[label + "_type"] = r.header("x-amz-checksum-type")
        crc = r.header("x-amz-checksum-crc32")
        out[label + "_crc32"] = ("part" if crc == crc32_b64(parts[0]) else
                                 "object" if crc in (composite_crc32_b64(parts), crc32_b64(b"".join(parts)))
                                 else crc)
    return out


@probe("MPC-7", "S11", "CompleteMultipartUpload with a wrong whole-object x-amz-checksum-crc32 header (FULL_OBJECT "
                       "and COMPOSITE uploads)")
def _(p, n):
    out = {}
    data = b"mpc7 part"
    wrong = crc32_b64(b"something else")
    for label, ctype, value in (("full_object", "FULL_OBJECT", wrong), ("composite", "COMPOSITE", wrong + "-1")):
        up = Upload(p.t, n.ref, n.k("mpc7-" + label),
                    {"x-amz-checksum-algorithm": "CRC32", "x-amz-checksum-type": ctype})
        try:
            r = must(up.part(1, data, {"x-amz-checksum-crc32": crc32_b64(data)}), 200, "UploadPart")
            c = completion(p, up.complete([(1, r.header("etag"), {"ChecksumCRC32": crc32_b64(data)})],
                                          {"x-amz-checksum-crc32": value}))
            out.update({label + "_" + k: v for k, v in c.items()})
        finally:
            up.abort()
    return out


@probe("MPC-8", "S11", "CompleteMultipartUpload of a COMPOSITE CRC32 upload with the right x-amz-checksum-crc32 "
                       "header, without and with -N")
def _(p, n):
    out = {}
    data = b"mpc8 part"
    for label, suffix in (("without_suffix", False), ("with_suffix", True)):
        up = Upload(p.t, n.ref, n.k("mpc8-" + label), {"x-amz-checksum-algorithm": "CRC32"})
        try:
            r = must(up.part(1, data, {"x-amz-checksum-crc32": crc32_b64(data)}), 200, "UploadPart")
            c = completion(p, up.complete([(1, r.header("etag"), {"ChecksumCRC32": crc32_b64(data)})],
                                          {"x-amz-checksum-crc32": composite_crc32_b64([data], suffix)}))
            out.update({label + "_" + k: v for k, v in c.items()})
        finally:
            up.abort()
    return out


# Browser POST uploads (S20). The forms are what boto3's generate_presigned_post builds (Target.post_policy).


def post_form(t, bucket, fields, data=b"post body", filename="a.txt", file_content_type="text/plain"):
    boundary = "----pepperxprobe" + secrets.token_hex(8)
    out = []
    for name, value in fields:
        out.append(("--%s\r\nContent-Disposition: form-data; name=\"%s\"\r\n\r\n%s\r\n" % (boundary, name, value))
                   .encode())
    head = "--%s\r\nContent-Disposition: form-data; name=\"file\"; filename=\"%s\"\r\n" % (boundary, filename)
    if file_content_type:
        head += "Content-Type: %s\r\n" % file_content_type
    out.append((head + "\r\n").encode() + data + b"\r\n")
    out.append(("--%s--\r\n" % boundary).encode())
    return t.request("POST", bucket, body=b"".join(out),
                     headers={"content-type": "multipart/form-data; boundary=%s" % boundary}, sign=False)


def post_summary(p, r, error_fields=("Message",)):
    return summary(p, r, error_fields=error_fields if r.status >= 300 else ())


@probe("POST-1", "S20", "POST policy eq $key naming the literal ${filename} form value: conditions before or after "
                        "the substitution")
def _(p, n):
    out = {}
    for label, expected in (("literal", n.k("post1/${filename}")), ("substituted", n.k("post1/a.txt"))):
        conditions = [{"bucket": n.ref}, ["eq", "$key", expected]]
        r = post_form(p.t, n.ref, [("key", n.k("post1/${filename}"))] + p.t.post_policy(conditions))
        out[label + "_status"] = r.status
        out[label + "_code"] = r.error()[0] if r.status >= 300 else None
        out[label + "_Message"] = p.norm(r.error()[1].get("Message")) if r.status >= 300 else None
    out["stored_key_substituted"] = p.t.request("HEAD", n.ref, n.k("post1/a.txt")).status == 200
    return out


@probe("POST-2", "S20", "POST with a malformed x-amz-credential (no scope)")
def _(p, n):
    conditions = [{"bucket": n.ref}, ["starts-with", "$key", n.prefix]]
    fields = p.t.post_policy(conditions, credential="not-a-credential")
    return post_summary(p, post_form(p.t, n.ref, [("key", n.k("post2"))] + fields))


@probe("POST-3", "S20", "POST whose x-amz-date is a day after the credential scope date (signed with the scope)")
def _(p, n):
    conditions = [{"bucket": n.ref}, ["starts-with", "$key", n.prefix]]
    now = datetime.datetime.now(datetime.timezone.utc)
    yesterday = (now - datetime.timedelta(days=1)).strftime("%Y%m%d")
    fields = p.t.post_policy(conditions, scope_date=yesterday, amz_date=now.strftime("%Y%m%dT%H%M%SZ"))
    return post_summary(p, post_form(p.t, n.ref, [("key", n.k("post3"))] + fields))


@probe("POST-4", "S20", "POST whose credential scope names another service (ec2), signed with that scope")
def _(p, n):
    conditions = [{"bucket": n.ref}, ["starts-with", "$key", n.prefix]]
    fields = p.t.post_policy(conditions, service="ec2")
    return post_summary(p, post_form(p.t, n.ref, [("key", n.k("post4"))] + fields))


@probe("POST-5", "S20", "POST with no Content-Type field: the stored Content-Type, file part with and without one")
def _(p, n):
    out = {}
    for label, part_type in (("part_without", None), ("part_text_plain", "text/plain")):
        key = n.k("post5-" + label)
        conditions = [{"bucket": n.ref}, ["starts-with", "$key", n.prefix]]
        r = post_form(p.t, n.ref, [("key", key)] + p.t.post_policy(conditions), file_content_type=part_type)
        out[label + "_status"] = r.status
        out[label + "_content_type"] = p.t.request("HEAD", n.ref, key).header("content-type")
    return out


@probe("POST-6", "S20", "POST with the signature fields but no policy field")
def _(p, n):
    conditions = [{"bucket": n.ref}, ["starts-with", "$key", n.prefix]]
    fields = p.t.post_policy(conditions, include_policy=False)
    return post_summary(p, post_form(p.t, n.ref, [("key", n.k("post6"))] + fields))


@probe("POST-7", "S20", "POST success_action_status 200, 201, 204, and 404 (invalid): status and body")
def _(p, n):
    out = {}
    for value in ("200", "201", "204", "404"):
        key = n.k("post7-" + value)
        conditions = [{"bucket": n.ref}, ["starts-with", "$key", n.prefix], {"success_action_status": value}]
        r = post_form(p.t, n.ref, [("key", key), ("success_action_status", value)] + p.t.post_policy(conditions))
        out[value + "_status"] = r.status
        out[value + "_location_header"] = r.header("location") is not None
        out[value + "_etag_header"] = r.header("etag") is not None
        if r.body:
            root = ET.fromstring(r.body)
            out[value + "_body"] = [root.tag.split("}")[-1]] + [c.tag.split("}")[-1] for c in root]
        else:
            out[value + "_body"] = None
    return out


@probe("POST-8", "S20", "POST success_action_redirect: status and Location")
def _(p, n):
    key = n.k("post8")
    redirect = "https://example.com/done?x=1"
    conditions = [{"bucket": n.ref}, ["starts-with", "$key", n.prefix], {"success_action_redirect": redirect}]
    r = post_form(p.t, n.ref, [("key", key), ("success_action_redirect", redirect)] + p.t.post_policy(conditions))
    location = r.header("location") or ""
    location = re.sub(r"etag=[^&]*", "etag=<etag>", location).replace(redirect, "<redirect>")
    p.alias(_quote(key, safe=""), "<key>")
    p.alias(_quote(key, safe="/"), "<key>")
    return {"status": r.status, "Location": p.norm(location), "body_empty": not r.body}


@probe("POST-9", "S20", "POST content-length-range [10, 20]: a 30-byte and a 5-byte file")
def _(p, n):
    out = {}
    for label, size in (("large", 30), ("small", 5)):
        conditions = [{"bucket": n.ref}, ["starts-with", "$key", n.prefix], ["content-length-range", 10, 20]]
        r = post_form(p.t, n.ref, [("key", n.k("post9-" + label))] + p.t.post_policy(conditions), data=b"x" * size)
        s = post_summary(p, r, error_fields=("Message", "MaxSizeAllowed", "MinSizeAllowed", "ProposedSize"))
        out.update({label + "_" + k: v for k, v in s.items()})
    return out


@probe("POST-10", "S20", "POST policy with an unknown condition operator")
def _(p, n):
    conditions = [{"bucket": n.ref}, ["starts-with", "$key", n.prefix], ["sounds-like", "$key", "x"]]
    return post_summary(p, post_form(p.t, n.ref, [("key", n.k("post10"))] + p.t.post_policy(conditions)))


@probe("POST-11", "S20", "POST policy with one object condition holding two properties, the second not matching")
def _(p, n):
    key = n.k("post11")
    conditions = [{"bucket": n.ref, "x-amz-meta-probe": "expected"}, ["starts-with", "$key", n.prefix]]
    r = post_form(p.t, n.ref, [("key", key), ("x-amz-meta-probe", "different")] + p.t.post_policy(conditions))
    out = post_summary(p, r)
    out["stored"] = p.t.request("HEAD", n.ref, key).status == 200
    return out


# ----------------------------------------------------------------------------------------------------------------------
# Setup, run, cleanup
# ----------------------------------------------------------------------------------------------------------------------


class Names(object):
    def __init__(self, tag, ref, prefix, ver, own):
        self.tag = tag
        self.ref = ref
        self.prefix = prefix
        self.ver = ver
        self.own = own
        self.foreign_version = None

    def k(self, name):
        return self.prefix + name


def create_bucket(t, bucket):
    body = b""
    if t.name == "aws" and t.region != "us-east-1":
        body = ("<CreateBucketConfiguration><LocationConstraint>%s</LocationConstraint></CreateBucketConfiguration>"
                % t.region).encode()
    must(t.request("PUT", bucket, body=body), 200, "CreateBucket " + bucket)


def enable_versioning(t, bucket):
    doc = b"<VersioningConfiguration><Status>Enabled</Status></VersioningConfiguration>"
    must(t.request("PUT", bucket, query=[("versioning", "")], body=doc, headers={"content-md5": md5_b64(doc)}),
         200, "PutBucketVersioning")


def list_all_versions(t, bucket, prefix):
    out = []
    key_marker, version_marker = None, None
    while True:
        q = [("versions", ""), ("prefix", prefix)]
        if key_marker:
            q += [("key-marker", key_marker), ("version-id-marker", version_marker)]
        r = t.request("GET", bucket, query=q)
        if r.status != 200:
            return out
        root = ET.fromstring(r.body)
        for el in list(root.findall("{*}Version")) + list(root.findall("{*}DeleteMarker")):
            out.append((el.find("{*}Key").text, el.find("{*}VersionId").text))
        if (root.findtext("{*}IsTruncated") or "false") != "true":
            return out
        key_marker = root.findtext("{*}NextKeyMarker")
        version_marker = root.findtext("{*}NextVersionIdMarker")


def abort_uploads(t, bucket, prefix):
    r = t.request("GET", bucket, query=[("uploads", ""), ("prefix", prefix)])
    if r.status != 200:
        return
    for up in ET.fromstring(r.body).findall("{*}Upload"):
        t.request("DELETE", bucket, up.find("{*}Key").text, query=[("uploadId", up.find("{*}UploadId").text)])


def empty_prefix(t, bucket, prefix):
    """Delete every object version and delete marker under prefix (nothing outside it)."""
    abort_uploads(t, bucket, prefix)
    for _ in range(3):
        entries = [(k, v) for k, v in list_all_versions(t, bucket, prefix) if k.startswith(prefix)]
        if not entries:
            return
        for key, vid in entries:
            t.request("DELETE", bucket, key, query=[("versionId", vid)])


def run_target(t, ref_bucket, only):
    tag = "pepperx-s01-" + secrets.token_hex(4)
    prefix = tag + "/"
    created = []
    if ref_bucket is None:
        ref_bucket = tag + "-u"
        create_bucket(t, ref_bucket)
        created.append(ref_bucket)
    names = Names(tag, ref_bucket, prefix, tag + "-v", tag + "-o")
    results = {}
    try:
        create_bucket(t, names.ver)
        created.append(names.ver)
        enable_versioning(t, names.ver)
        create_bucket(t, names.own)
        created.append(names.own)
        # A well-formed version ID that belongs to another object.
        r = must(put(t, names.ver, names.k("foreign"), b"foreign"), 200, "put foreign")
        names.foreign_version = version_of(r)
        for pid, item, question, fn in PROBES:
            if only and pid not in only:
                continue
            p = Probe(t, names)
            for bucket in (names.ver, names.own, ref_bucket):
                p.alias(bucket, "<bucket>")
            p.alias(names.foreign_version, "<foreign-version>")
            p.alias(prefix, "<prefix>/")
            if t.base_domain:
                p.alias(t.base_domain, "<s3-host>")
            p.alias(t.host, "<s3-host>")
            p.alias(tag, "<tag>")
            p.alias(t.scheme + "://", "<scheme>://")
            p.alias(t.access_key, "<access-key>")  # never recorded, even inside an error message
            try:
                results[pid] = fn(p, names)
            except Exception as exc:  # recorded, reported as a failure
                results[pid] = {"probe_error": str(exc)}
    finally:
        empty_prefix(t, ref_bucket, prefix)
        for bucket in created:
            if bucket != ref_bucket:
                empty_prefix(t, bucket, "")
                t.request("DELETE", bucket)
        if ref_bucket in created:
            empty_prefix(t, ref_bucket, "")
            t.request("DELETE", ref_bucket)
        # Check the cleanup: nothing left under the prefix, no temporary bucket left.
        left = len(list_all_versions(t, ref_bucket, prefix)) if ref_bucket not in created else 0
        r = t.request("GET", ref_bucket, query=[("uploads", ""), ("prefix", prefix)]) if not left else None
        if r is not None and r.status == 200:
            left += len(ET.fromstring(r.body).findall("{*}Upload"))
        buckets_left = [b for b in created if t.request("HEAD", b).status != 404]
        print("cleanup (%s): %s/ has %d entries left; temporary buckets left: %s" % (
            t.name, tag, left, ", ".join(buckets_left) or "none"), file=sys.stderr)
    return results


def compare(expected, actual, accepted):
    """Returns (rows, failures); a row is (id, state, detail)."""
    rows = []
    failures = 0
    for pid, item, question, _ in PROBES:
        if pid not in expected and pid not in actual:
            continue
        exp, act = expected.get(pid), actual.get(pid)
        if act is None:
            rows.append((pid, "NOT RUN", ""))
            continue
        if "probe_error" in act:
            rows.append((pid, "ERROR", act["probe_error"]))
            failures += 1
            continue
        if exp is None:
            rows.append((pid, "NO REFERENCE", json.dumps(act, sort_keys=True)))
            continue
        diffs = {k: (exp.get(k), act.get(k)) for k in sorted(set(exp) | set(act)) if exp.get(k) != act.get(k)}
        if not diffs:
            rows.append((pid, "MATCH", ""))
            continue
        allowed = accepted.get(pid)
        if allowed and all(k in allowed.get("fields", []) for k in diffs):
            rows.append((pid, "ACCEPTED", "%s (%s)" % (allowed.get("reason", ""), allowed.get("item", ""))))
            continue
        failures += 1
        rows.append((pid, "MISMATCH", "; ".join("%s: aws %r, pepperx %r" % (k, a, b) for k, (a, b) in diffs.items())))
    return rows, failures


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--aws", action="store_true", help="probe Amazon S3 (needs the AWS variables)")
    ap.add_argument("--record", action="store_true", help="write the Amazon S3 answers to aws-observed.json")
    ap.add_argument("--pepperx-endpoint", default=os.environ.get("PEPPERX_S3_ENDPOINT"))
    ap.add_argument("--only", default="", help="comma-separated probe IDs")
    ap.add_argument("--json", help="write the raw results of this run to a file")
    try:
        args = ap.parse_args()
    except SystemExit:
        sys.exit(2)
    only = set(x.strip() for x in args.only.split(",") if x.strip())
    if args.record and not args.aws:
        print("--record needs --aws", file=sys.stderr)
        sys.exit(2)

    aws_results = None
    if args.aws:
        needed = ["AWS_ACCESS_KEY_ID", "AWS_SECRET_ACCESS_KEY", "S3_REFERENCE_BUCKET"]
        missing = [v for v in needed if not os.environ.get(v)]
        if missing:
            print("SKIP: Amazon S3 probes need " + ", ".join(missing))
            sys.exit(3)
        region = os.environ.get("AWS_DEFAULT_REGION") or os.environ.get("AWS_REGION") or "us-east-1"
        aws = Target("aws", "https://s3.%s.amazonaws.com" % region, os.environ["AWS_ACCESS_KEY_ID"],
                     os.environ["AWS_SECRET_ACCESS_KEY"], region, os.environ.get("AWS_SESSION_TOKEN"),
                     base_domain="s3.%s.amazonaws.com" % region)
        aws_results = run_target(aws, os.environ["S3_REFERENCE_BUCKET"], only)
        if args.record:
            # Probes not run this time (--only) keep their recorded answers.
            recorded = {}
            if os.path.exists(OBSERVED_FILE):
                with open(OBSERVED_FILE) as f:
                    recorded = json.load(f).get("probes", {})
            recorded.update({pid: dict(aws_results[pid], item=item, question=q)
                             for pid, item, q, _ in PROBES if pid in aws_results})
            data = {"recorded_utc": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
                    "region": region,
                    "probes": recorded}
            with open(OBSERVED_FILE, "w") as f:
                json.dump(data, f, indent=2, sort_keys=True)
                f.write("\n")
            print("recorded %d Amazon S3 answers in %s" % (len(aws_results), OBSERVED_FILE))

    if not args.pepperx_endpoint:
        if aws_results is None:
            print("SKIP: give --pepperx-endpoint (or PEPPERX_S3_ENDPOINT), and/or --aws")
            sys.exit(3)
        for pid in sorted(aws_results):
            print("%-6s %s" % (pid, json.dumps(aws_results[pid], sort_keys=True)))
        sys.exit(1 if any("probe_error" in v for v in aws_results.values()) else 0)

    parsed = urllib.parse.urlparse(args.pepperx_endpoint)
    base = os.environ.get("PEPPERX_S3_BASE_DOMAIN", "s3.localhost")
    if parsed.port:
        base = "%s:%d" % (base, parsed.port)
    px = Target("pepperx", args.pepperx_endpoint, os.environ.get("PEPPERX_S3_ACCESS_KEY", "pepperx"),
                os.environ.get("PEPPERX_S3_SECRET_KEY", "pepperx"), os.environ.get("PEPPERX_S3_REGION", "us-west-1"),
                base_domain=base)
    px_results = run_target(px, None, only)

    if aws_results is not None:
        expected = aws_results
    else:
        with open(OBSERVED_FILE) as f:
            expected = {k: {kk: vv for kk, vv in v.items() if kk not in ("item", "question", "observed")}
                        for k, v in json.load(f)["probes"].items()}
    with open(ACCEPTED_FILE) as f:
        accepted = json.load(f)["differences"]
    if args.json:
        with open(args.json, "w") as f:
            json.dump({"aws": aws_results, "expected": expected, "pepperx": px_results}, f, indent=2, sort_keys=True)
    rows, failures = compare(expected, px_results, accepted)
    for pid, state, detail in rows:
        print("%-6s %-12s %s" % (pid, state, detail))
    print("%d probes, %d failing" % (len(rows), failures))
    sys.exit(1 if failures else 0)


if __name__ == "__main__":
    main()

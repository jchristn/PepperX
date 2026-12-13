"""The S3 example (``examples/s3.py``, boto3) against a node's S3 port.

Runs against ``PEPPERX_S3_URL`` (default ``http://127.0.0.1:8001``) and skips when nothing answers there, the endpoint
refuses the configured credentials, or boto3 is not installed. When the REST live tests can run too (``PEPPERX_URL``,
see ``live.py``), the example also reads the S3-written object through the REST client. The run through PepperX.Warden
is in ``test_warden_live.py``.
"""

from __future__ import annotations

import pytest
from live import (
    S3_ACCESS_KEY,
    S3_ADDRESSING,
    S3_REGION,
    S3_SECRET_KEY,
    S3_URL,
    check_s3_example_result,
    live_client,
    live_skip_reason,
    load_s3_example,
    s3_skip_reason,
)

requires_s3 = pytest.mark.skipif(s3_skip_reason() is not None, reason=s3_skip_reason() or "")


@requires_s3
def test_live_s3_example() -> None:
    example = load_s3_example()
    lines: list[str] = []
    if live_skip_reason() is None:
        with live_client() as rest:
            seen = example.run(S3_URL, S3_ACCESS_KEY, S3_SECRET_KEY, S3_REGION, S3_ADDRESSING, rest, lines.append)
        check_s3_example_result(seen, with_rest=True)
    else:
        seen = example.run(S3_URL, S3_ACCESS_KEY, S3_SECRET_KEY, S3_REGION, S3_ADDRESSING, None, lines.append)
        check_s3_example_result(seen, with_rest=False)
    assert any("Clean up" in line for line in lines)

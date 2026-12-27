"""The NFS settings, from the fixture that every SDK runs (``sdk/fixtures/settings/nfs-settings.json``)."""

from __future__ import annotations

import json
import re
from dataclasses import fields
from pathlib import Path
from typing import Any

from pepperx import ServerSettings, SettingsUpdateRequest

FIXTURE = json.loads(
    (Path(__file__).resolve().parents[2] / "fixtures" / "settings" / "nfs-settings.json").read_text(encoding="utf-8")
)


def snake(name: str) -> str:
    return re.sub(r"(?<!^)(?=[A-Z])", "_", name).lower()


def check(expected: dict[str, Any], actual: Any, path: str) -> None:
    assert {f.name for f in fields(actual)} == {snake(name) for name in expected}, path
    for name, value in expected.items():
        found = getattr(actual, snake(name))
        if isinstance(value, dict):
            check(value, found, f"{path}.{name}")
        else:
            assert found == value, f"{path}.{name}"


def test_nfs_settings_are_read() -> None:
    settings = ServerSettings.from_wire(FIXTURE["Settings"])
    entry = next(p for p in settings.protocols if p.name == "NFS")
    assert (entry.scheme, entry.port, entry.enabled) == ("nfs", 12049, True)
    check(FIXTURE["Settings"]["Nfs"], settings.nfs, "Nfs")


def test_a_server_without_the_nfs_block_reads_as_the_defaults() -> None:
    nfs = ServerSettings.from_wire({}).nfs
    assert (nfs.enabled, nfs.port, nfs.rpc_bind_port, nfs.enable_v3) == (False, 2049, 111, True)
    assert nfs.tls.pem_certificate_file is None
    assert (nfs.proxy_protocol.trusted_proxies, nfs.proxy_protocol.header_timeout_ms) == ([], 5000)


def test_nfs_settings_update_sends_only_the_fields_that_are_set() -> None:
    update = SettingsUpdateRequest(**{snake(name): value for name, value in FIXTURE["SettingsUpdate"].items()})
    assert update.to_wire() == FIXTURE["SettingsUpdate"]
    assert SettingsUpdateRequest(nfs_rpc_bind_port=0).to_wire() == {"NfsRpcBindPort": 0}
    assert SettingsUpdateRequest(files_enforce_mode_bits=False).to_wire() == {"FilesEnforceModeBits": False}
    assert SettingsUpdateRequest(files_max_link_count=1000, files_max_symlink_depth=8).to_wire() == {
        "FilesMaxLinkCount": 1000,
        "FilesMaxSymlinkDepth": 8,
    }

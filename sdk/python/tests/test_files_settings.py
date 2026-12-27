"""The Files settings, from the fixture that every SDK runs (``sdk/fixtures/settings/files-settings.json``)."""

from __future__ import annotations

import json
import re
from dataclasses import asdict
from pathlib import Path

from pepperx import ServerSettings, SettingsUpdateRequest

FIXTURE = json.loads(
    (Path(__file__).resolve().parents[2] / "fixtures" / "settings" / "files-settings.json").read_text(encoding="utf-8")
)


def snake(name: str) -> str:
    return re.sub(r"(?<!^)(?=[A-Z])", "_", name).lower()


def test_files_settings_are_read() -> None:
    files = ServerSettings.from_wire(FIXTURE["Settings"]).files
    assert asdict(files) == {snake(name): value for name, value in FIXTURE["Settings"]["Files"].items()}


def test_a_server_without_the_files_block_reads_as_the_defaults() -> None:
    files = ServerSettings.from_wire({}).files
    assert (files.piece_bytes, files.default_file_mode, files.default_directory_mode, files.enforce_mode_bits) == (4194304, 0o644, 0o755, True)


def test_files_settings_update_sends_only_the_fields_that_are_set() -> None:
    update = SettingsUpdateRequest(**{snake(name): value for name, value in FIXTURE["SettingsUpdate"].items()})
    assert update.to_wire() == FIXTURE["SettingsUpdate"]
    assert SettingsUpdateRequest(files_inline_max_bytes=0).to_wire() == {"FilesInlineMaxBytes": 0}

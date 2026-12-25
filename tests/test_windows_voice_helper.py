"""Offline regression tests for windows-gui/local_voice_setup.py."""

from __future__ import annotations

import json
import pathlib
import subprocess
import sys

HELPER = pathlib.Path(__file__).resolve().parent.parent / "windows-gui" / "local_voice_setup.py"


def test_status_reports_expected_keys_offline() -> None:
    proc = subprocess.run(
        [sys.executable, "-I", "-B", str(HELPER), "status"],
        capture_output=True,
        text=True,
        timeout=30,
        check=False,
    )
    assert proc.returncode == 0, proc.stderr or proc.stdout
    data = json.loads(proc.stdout.strip().splitlines()[-1])
    for key in (
        "parakeet_runtime",
        "parakeet_model",
        "piper_ready",
        "piper_voice",
        "piper_revision",
        "parakeet_revision",
    ):
        assert key in data, f"missing key {key} in {data!r}"
    assert isinstance(data["parakeet_runtime"], bool)
    assert isinstance(data["parakeet_model"], bool)
    assert isinstance(data["piper_ready"], bool)
    assert len(data["piper_revision"]) == 40
    assert len(data["parakeet_revision"]) == 40


def test_piper_and_parakeet_manifest_integrity_pinned() -> None:
    source = HELPER.read_text(encoding="utf-8")
    assert "6f75de497640247e030d7607ac2a5fe335b6f8e9" in source
    assert "5efe09e69902187827af646e1a6e9d269dee769f9877d17b16b1b46eeaaf019f" in source
    assert "efe19c417bed055f2d69908248c6ba650fa135bc868b0e6abb3da181dab690a0" in source
    assert "download_verified(" in source

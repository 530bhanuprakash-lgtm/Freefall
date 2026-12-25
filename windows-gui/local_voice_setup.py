"""Self-contained optional local voice runtime manager for Freefall Windows.

Uses ONLY Python stdlib (no pip, no PowerShell, no dev tools required).
Downloads exact PyPI win_amd64/py3-none-any wheels, verifies SHA-256 digests
from PyPI metadata, and unpacks them into an app-managed directory:
  %LOCALAPPDATA%\\Freefall\\local-stt\\site-packages   (Parakeet ONNX runtime)
  %LOCALAPPDATA%\\Freefall\\piper\\site-packages       (Piper neural TTS runtime)
  %LOCALAPPDATA%\\Freefall\\piper\\voices              (Piper ONNX voice model)

Commands:
  status
  install-parakeet-runtime
  install-parakeet-model
  remove-parakeet-model
  install-piper
  transcribe <wav_path>
  speak <text> <out_wav_path> [length_scale]
"""

from __future__ import annotations

import hashlib
import json
import os
import shutil
import sys
import urllib.request
import wave
import zipfile
from pathlib import Path

BASE = Path(os.environ.get("LOCALAPPDATA") or Path.home() / "AppData" / "Local") / "Freefall"
STT_SITE = BASE / "local-stt" / "site-packages"
PIPER_SITE = BASE / "piper" / "site-packages"
PIPER_VOICES = BASE / "piper" / "voices"
PARAKEET_DIR = BASE / "models" / "parakeet-tdt-0.6b-v3-int8"

PARAKEET_REPO = "istupakov/parakeet-tdt-0.6b-v3-onnx"
PARAKEET_REV = "676e7dfc730a954fba4463b3c03611ab513fa273"
PARAKEET_FILES = {
    "config.json": ("config.json", "7bca5613d27a6afbd685bc7fed04a216e75370c5e62db1d14dbd97bbdc8b29cd"),
    "vocab.txt": ("vocab.txt", "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
    "decoder_joint-model.int8.onnx": (
        "decoder_joint-model.int8.onnx",
        "eea7483ee3d1a30375daedc8ed83e3960c91b098812127a0d99d1c8977667a70",
    ),
    "encoder-model.int8.onnx": (
        "encoder-model.int8.onnx",
        "6139d2fa7e1b086097b277c7149725edbab89cc7c7ae64b23c741be4055aff09",
    ),
}

PIPER_VOICE_NAME = "en_US-lessac-medium"
PIPER_VOICE_BASE_URL = "https://huggingface.co/rhasspy/piper-voices/resolve/main/en/en_US/lessac/medium/"

# Exact pinned packages for Python 3.13 win_amd64 (matching pyproject.toml local-stt extra).
PARAKEET_WHEELS = [
    ("onnx-asr", "0.13.0"),
    ("onnxruntime", "1.23.2"),
    ("numpy", "2.5.5"),
    ("flatbuffers", "26.12.11"),
    ("protobuf", "7.37.0"),
    ("sympy", "1.14.0"),
    ("mpmath", "1.3.0"),
    ("coloredlogs", "15.0.1"),
    ("humanfriendly", "10.1"),
    ("packaging", "26.4"),
]

# Exact pinned Piper TTS wheel + runtime dep (onnxruntime is shared from STT_SITE when present).
PIPER_WHEELS = [
    ("piper-tts", "1.9.2"),
    ("onnxruntime", "1.23.2"),
    ("numpy", "2.5.5"),
    ("flatbuffers", "26.12.11"),
    ("protobuf", "7.37.0"),
    ("sympy", "1.14.0"),
    ("mpmath", "1.3.0"),
    ("coloredlogs", "15.0.1"),
    ("humanfriendly", "10.1"),
    ("packaging", "26.4"),
]


def log(msg: str) -> None:
    print(msg, flush=True)


def add_site(path: Path) -> None:
    s = str(path)
    if path.is_dir() and s not in sys.path:
        sys.path.insert(0, s)


def pick_wheel(pkg: str, ver: str) -> dict:
    url = f"https://pypi.org/pypi/{pkg}/{ver}/json"
    with urllib.request.urlopen(url, timeout=30) as resp:
        data = json.loads(resp.read().decode("utf-8"))
    urls = data.get("urls", [])
    py_tag = f"cp{sys.version_info.major}{sys.version_info.minor}"
    candidates = [
        u
        for u in urls
        if u["filename"].endswith(".whl")
        and (
            (py_tag in u["filename"] and "win_amd64" in u["filename"])
            or ("abi3-win_amd64" in u["filename"])
            or u["filename"].endswith("py3-none-any.whl")
        )
    ]
    if not candidates:
        raise RuntimeError(f"No compatible Windows x64 wheel found for {pkg}=={ver} ({py_tag})")
    # Prefer exact cpXY wheel over abi3/any
    candidates.sort(key=lambda u: 0 if py_tag in u["filename"] else (1 if "abi3" in u["filename"] else 2))
    return candidates[0]


def download_verified(url: str, dest: Path, expected_sha256: str | None = None, label: str = "") -> None:
    dest.parent.mkdir(parents=True, exist_ok=True)
    tmp = dest.with_suffix(dest.suffix + ".part")
    h = hashlib.sha256()
    with urllib.request.urlopen(url, timeout=120) as resp, open(tmp, "wb") as out:
        total = int(resp.headers.get("Content-Length") or 0)
        done = 0
        last_pct = -1
        while True:
            chunk = resp.read(1 << 18)
            if not chunk:
                break
            out.write(chunk)
            h.update(chunk)
            done += len(chunk)
            if total > 0:
                pct = int(done * 100 / total)
                if pct >= last_pct + 10 or pct == 100:
                    last_pct = pct
                    log(f"progress {label} {pct}%")
    actual = h.hexdigest().lower()
    if expected_sha256 and actual != expected_sha256.lower():
        tmp.unlink(missing_ok=True)
        raise RuntimeError(f"SHA-256 mismatch for {label}: got {actual}, expected {expected_sha256}")
    tmp.replace(dest)


def install_wheels(specs: list[tuple[str, str]], target: Path) -> None:
    target.mkdir(parents=True, exist_ok=True)
    cache = target.parent / "wheel-cache"
    cache.mkdir(parents=True, exist_ok=True)
    for pkg, ver in specs:
        marker = target / f".installed_{pkg.replace('-', '_')}_{ver}"
        if marker.exists():
            log(f"skip {pkg}=={ver} (already installed)")
            continue
        meta = pick_wheel(pkg, ver)
        whl_path = cache / meta["filename"]
        sha = (meta.get("digests") or {}).get("sha256")
        if not whl_path.exists():
            log(f"downloading {meta['filename']}")
            download_verified(meta["url"], whl_path, sha, label=pkg)
        log(f"unpacking {meta['filename']}")
        with zipfile.ZipFile(whl_path, "r") as zf:
            zf.extractall(target)
        marker.write_text(sha or "ok", encoding="utf-8")
        try:
            whl_path.unlink(missing_ok=True)
        except Exception:
            pass
    try:
        shutil.rmtree(cache, ignore_errors=True)
    except Exception:
        pass


def check_parakeet_runtime() -> bool:
    add_site(STT_SITE)
    try:
        import numpy  # noqa: F401
        import onnx_asr  # noqa: F401
        import onnxruntime  # noqa: F401

        return True
    except Exception:
        return False


def check_piper_runtime() -> bool:
    add_site(STT_SITE)
    add_site(PIPER_SITE)
    try:
        try:
            import piper_tts  # noqa: F401
        except ImportError:
            import piper  # noqa: F401
        onnx = PIPER_VOICES / f"{PIPER_VOICE_NAME}.onnx"
        cfg = PIPER_VOICES / f"{PIPER_VOICE_NAME}.onnx.json"
        return onnx.is_file() and cfg.is_file()
    except Exception:
        return False


def parakeet_model_ready() -> bool:
    return all((PARAKEET_DIR / name).is_file() for name in PARAKEET_FILES)


def cmd_status() -> int:
    pk_rt = check_parakeet_runtime()
    pk_model = pk_rt and parakeet_model_ready()
    pp_ok = check_piper_runtime()
    log(
        json.dumps(
            {
                "parakeet_runtime": pk_rt,
                "parakeet_model": pk_model,
                "piper_ready": pp_ok,
                "piper_voice": PIPER_VOICE_NAME,
            }
        )
    )
    return 0


def cmd_install_parakeet_runtime() -> int:
    install_wheels(PARAKEET_WHEELS, STT_SITE)
    if not check_parakeet_runtime():
        raise RuntimeError("Parakeet ONNX runtime unpacked, but import check failed.")
    log("ready parakeet-runtime")
    return 0


def cmd_install_parakeet_model() -> int:
    if not check_parakeet_runtime():
        cmd_install_parakeet_runtime()
    PARAKEET_DIR.mkdir(parents=True, exist_ok=True)
    for local_name, (repo_name, expected_sha) in PARAKEET_FILES.items():
        dest = PARAKEET_DIR / local_name
        if dest.is_file():
            h = hashlib.sha256(dest.read_bytes()).hexdigest().lower()
            if h == expected_sha:
                log(f"skip {local_name} (SHA-256 verified)")
                continue
        url = f"https://huggingface.co/{PARAKEET_REPO}/resolve/{PARAKEET_REV}/{repo_name}"
        log(f"downloading {local_name}")
        download_verified(url, dest, expected_sha, label=local_name)
    if not parakeet_model_ready():
        raise RuntimeError("Parakeet model files incomplete after download.")
    log("ready parakeet-model")
    return 0


def cmd_remove_parakeet_model() -> int:
    shutil.rmtree(PARAKEET_DIR, ignore_errors=True)
    log("removed parakeet-model")
    return 0


def cmd_install_piper() -> int:
    install_wheels(PIPER_WHEELS, PIPER_SITE)
    PIPER_VOICES.mkdir(parents=True, exist_ok=True)
    for ext in (".onnx", ".onnx.json"):
        name = f"{PIPER_VOICE_NAME}{ext}"
        dest = PIPER_VOICES / name
        if not dest.is_file():
            log(f"downloading {name}")
            download_verified(PIPER_VOICE_BASE_URL + name, dest, None, label=name)
    if not check_piper_runtime():
        raise RuntimeError("Piper TTS installed, but import/model check failed.")
    log("ready piper")
    return 0


def cmd_transcribe(wav_path: str) -> int:
    add_site(STT_SITE)
    if not parakeet_model_ready():
        raise RuntimeError("Parakeet model not installed. Click 'Parakeet Model' in Settings.")
    import numpy as np
    import onnx_asr

    with wave.open(wav_path, "rb") as w:
        rate = w.getframerate()
        raw = w.readframes(w.getnframes())
    pcm = np.frombuffer(raw, dtype=np.int16).astype(np.float32) / 32768.0
    if rate != 16000 and len(pcm) > 0:
        n_out = int(len(pcm) * 16000 / rate)
        pcm = np.interp(np.linspace(0, len(pcm) - 1, n_out), np.arange(len(pcm)), pcm).astype(np.float32)
    model = onnx_asr.load_model("nemo-conformer-tdt", path=str(PARAKEET_DIR), quantization="int8")
    text = model.recognize(pcm, sample_rate=16000)
    log(str(text).strip())
    return 0


def cmd_speak(text: str, out_wav: str, length_scale: float = 1.0) -> int:
    add_site(STT_SITE)
    add_site(PIPER_SITE)
    try:
        from piper_tts import PiperVoice
        from piper_tts.config import SynthesisConfig
    except ImportError:
        from piper import PiperVoice
        from piper.config import SynthesisConfig
    model_path = PIPER_VOICES / f"{PIPER_VOICE_NAME}.onnx"
    cfg_path = PIPER_VOICES / f"{PIPER_VOICE_NAME}.onnx.json"
    if not model_path.is_file() or not cfg_path.is_file():
        raise RuntimeError("Piper voice model not installed.")
    voice = PiperVoice.load(str(model_path), config_path=str(cfg_path))
    syn_cfg = SynthesisConfig(length_scale=length_scale)
    with wave.open(out_wav, "wb") as wav_file:
        voice.synthesize_wav(text, wav_file, syn_config=syn_cfg)
    log(f"ready wav {out_wav}")
    return 0


def main(argv: list[str]) -> int:
    if len(argv) < 2:
        log(
            "usage: local_voice_setup.py status|install-parakeet-runtime|install-parakeet-model|remove-parakeet-model|install-piper|transcribe|speak"
        )
        return 2
    cmd = argv[1]
    try:
        if cmd == "status":
            return cmd_status()
        if cmd == "install-parakeet-runtime":
            return cmd_install_parakeet_runtime()
        if cmd == "install-parakeet-model":
            return cmd_install_parakeet_model()
        if cmd == "remove-parakeet-model":
            return cmd_remove_parakeet_model()
        if cmd == "install-piper":
            return cmd_install_piper()
        if cmd == "transcribe" and len(argv) >= 3:
            return cmd_transcribe(argv[2])
        if cmd == "speak" and len(argv) >= 4:
            scale = float(argv[4]) if len(argv) >= 5 else 1.0
            return cmd_speak(argv[2], argv[3], scale)
        raise RuntimeError(f"Unknown command or missing args: {cmd}")
    except Exception as exc:
        log(f"error: {exc}")
        return 1


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))

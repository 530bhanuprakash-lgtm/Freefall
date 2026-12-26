"""Self-contained optional local voice runtime manager for Freefall Windows.

Uses ONLY Python stdlib (no pip, no PowerShell, no dev tools required).
Downloads exact PyPI win_amd64/py3-none-any wheels, verifies trusted SHA-256
digests, extracts safely (blocking path traversal), and unpacks them into
app-managed directories:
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
  speak <text> <out_wav_path> [length_scale] [volume_pct]
  serve   (persistent JSON-lines worker: ping | transcribe | speak | quit)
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

MAX_WAV_BYTES = 25 * 1024 * 1024
MAX_WAV_SECONDS = 120.0
SILENCE_RMS_THRESHOLD = 1e-4

PARAKEET_REPO = "istupakov/parakeet-tdt-0.6b-v3-onnx"
PARAKEET_REV = "676e7dfc730a954fba4463b3c03611ab513fa273"
PARAKEET_FILES = {
    "config.json": (
        "config.json",
        131,
        "7bca5613d27a6afbd685bc7fed04a216e75370c5e62db1d14dbd97bbdc8b29cd",
    ),
    "vocab.txt": (
        "vocab.txt",
        93939,
        "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d",
    ),
    "decoder_joint-model.int8.onnx": (
        "decoder_joint-model.int8.onnx",
        18202004,
        "eea7483ee3d1a30375daedc8ed83e3960c91b098812127a0d99d1c8977667a70",
    ),
    "encoder-model.int8.onnx": (
        "encoder-model.int8.onnx",
        652183999,
        "6139d2fa7e1b086097b277c7149725edbab89cc7c7ae64b23c741be4055aff09",
    ),
}

PIPER_VOICE_NAME = "en_US-lessac-medium"
PIPER_REPO = "rhasspy/piper-voices"
PIPER_REV = "6f75de497640247e030d7607ac2a5fe335b6f8e9"
PIPER_VOICE_BASE_URL = f"https://huggingface.co/{PIPER_REPO}/resolve/{PIPER_REV}/en/en_US/lessac/medium/"
PIPER_VOICE_FILES = {
    f"{PIPER_VOICE_NAME}.onnx": (
        63201294,
        "5efe09e69902187827af646e1a6e9d269dee769f9877d17b16b1b46eeaaf019f",
    ),
    f"{PIPER_VOICE_NAME}.onnx.json": (
        4885,
        "efe19c417bed055f2d69908248c6ba650fa135bc868b0e6abb3da181dab690a0",
    ),
}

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

# Exact pinned Piper TTS wheel + runtime deps.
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


def file_sha256(path: Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest().lower()


def verify_existing(path: Path, expected_sha256: str, expected_size: int | None = None) -> bool:
    if not path.is_file():
        return False
    if expected_size is not None and path.stat().st_size != expected_size:
        return False
    return file_sha256(path) == expected_sha256.lower()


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
    candidates.sort(key=lambda u: 0 if py_tag in u["filename"] else (1 if "abi3" in u["filename"] else 2))
    selected = candidates[0]
    sha = (selected.get("digests") or {}).get("sha256")
    if not sha or len(sha) != 64:
        raise RuntimeError(f"Missing trusted SHA-256 digest in PyPI metadata for {pkg}=={ver}")
    return selected


def download_verified(
    url: str,
    dest: Path,
    expected_sha256: str,
    expected_size: int | None = None,
    label: str = "",
) -> None:
    if not expected_sha256 or len(expected_sha256) != 64:
        raise RuntimeError(f"Refusing unverified download for {label or dest.name}: missing expected SHA-256")
    if not url.startswith("https://"):
        raise RuntimeError(f"Refusing non-HTTPS download URL for {label or dest.name}")
    dest.parent.mkdir(parents=True, exist_ok=True)
    tmp = dest.with_suffix(dest.suffix + ".part")
    h = hashlib.sha256()
    try:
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
        if expected_size is not None and tmp.stat().st_size != expected_size:
            raise RuntimeError(f"Size mismatch for {label}: got {tmp.stat().st_size}, expected {expected_size}")
        if actual != expected_sha256.lower():
            raise RuntimeError(f"SHA-256 mismatch for {label}: got {actual}, expected {expected_sha256}")
        tmp.replace(dest)
    except Exception:
        tmp.unlink(missing_ok=True)
        raise


def safe_extract_zip(zip_path: Path, target: Path) -> None:
    root = target.resolve()
    with zipfile.ZipFile(zip_path, "r") as zf:
        for info in zf.infolist():
            name = info.filename
            # Reject symlinks, absolute paths, drive letters, and parent traversals.
            if (info.external_attr >> 16) & 0o170000 == 0o120000:
                raise RuntimeError(f"Refusing symlink entry in wheel: {name}")
            if name.startswith(("/", "\\")) or ":" in name.split("/", 1)[0]:
                raise RuntimeError(f"Refusing absolute path in wheel: {name}")
            dest = (root / name).resolve()
            if dest != root and root not in dest.parents:
                raise RuntimeError(f"Refusing path traversal entry in wheel: {name}")
        for info in zf.infolist():
            dest = (root / info.filename).resolve()
            if info.is_dir():
                dest.mkdir(parents=True, exist_ok=True)
            else:
                dest.parent.mkdir(parents=True, exist_ok=True)
                with zf.open(info, "r") as src, open(dest, "wb") as out:
                    shutil.copyfileobj(src, out)


def load_manifest(manifest_path: Path) -> dict:
    if manifest_path.is_file():
        try:
            return json.loads(manifest_path.read_text(encoding="utf-8"))
        except Exception:
            return {}
    return {}


def save_manifest(manifest_path: Path, data: dict) -> None:
    manifest_path.parent.mkdir(parents=True, exist_ok=True)
    tmp = manifest_path.with_suffix(".json.part")
    tmp.write_text(json.dumps(data, indent=2, sort_keys=True), encoding="utf-8")
    tmp.replace(manifest_path)


def install_wheels(specs: list[tuple[str, str]], target: Path) -> None:
    target.mkdir(parents=True, exist_ok=True)
    cache = target.parent / "wheel-cache"
    cache.mkdir(parents=True, exist_ok=True)
    manifest_path = target.parent / "manifest.json"
    manifest = load_manifest(manifest_path)
    installed = manifest.setdefault("wheels", {})
    try:
        for pkg, ver in specs:
            key = f"{pkg}=={ver}"
            marker = target / f".installed_{pkg.replace('-', '_')}_{ver}"
            if marker.exists() and key in installed:
                log(f"skip {key} (already installed and recorded)")
                continue
            meta = pick_wheel(pkg, ver)
            whl_path = cache / meta["filename"]
            sha = meta["digests"]["sha256"].lower()
            size = meta.get("size")
            if verify_existing(whl_path, sha, size):
                log(f"reuse {meta['filename']} (SHA-256 verified)")
            else:
                whl_path.unlink(missing_ok=True)
                log(f"downloading {meta['filename']}")
                download_verified(meta["url"], whl_path, sha, expected_size=size, label=pkg)
            log(f"unpacking {meta['filename']}")
            safe_extract_zip(whl_path, target)
            marker.write_text(sha, encoding="utf-8")
            installed[key] = {"filename": meta["filename"], "sha256": sha}
            save_manifest(manifest_path, manifest)
            whl_path.unlink(missing_ok=True)
    finally:
        shutil.rmtree(cache, ignore_errors=True)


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
        for name, (size, _sha) in PIPER_VOICE_FILES.items():
            p = PIPER_VOICES / name
            if not p.is_file() or p.stat().st_size != size:
                return False
        return True
    except Exception:
        return False


def parakeet_model_ready() -> bool:
    return all(
        (PARAKEET_DIR / name).is_file() and (PARAKEET_DIR / name).stat().st_size == size
        for name, (_repo_name, size, _sha) in PARAKEET_FILES.items()
    )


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
                "piper_revision": PIPER_REV,
                "parakeet_revision": PARAKEET_REV,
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
    for local_name, (repo_name, expected_size, expected_sha) in PARAKEET_FILES.items():
        dest = PARAKEET_DIR / local_name
        if verify_existing(dest, expected_sha, expected_size):
            log(f"skip {local_name} (SHA-256 verified)")
            continue
        url = f"https://huggingface.co/{PARAKEET_REPO}/resolve/{PARAKEET_REV}/{repo_name}"
        log(f"downloading {local_name}")
        download_verified(url, dest, expected_sha, expected_size=expected_size, label=local_name)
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
    for name, (expected_size, expected_sha) in PIPER_VOICE_FILES.items():
        dest = PIPER_VOICES / name
        if verify_existing(dest, expected_sha, expected_size):
            log(f"skip {name} (SHA-256 verified)")
            continue
        log(f"downloading {name}")
        download_verified(
            PIPER_VOICE_BASE_URL + name,
            dest,
            expected_sha,
            expected_size=expected_size,
            label=name,
        )
    if not check_piper_runtime():
        raise RuntimeError("Piper TTS installed, but import/model check failed.")
    log("ready piper")
    return 0


def load_wav_16k_mono(wav_path: str):
    import numpy as np

    p = Path(wav_path)
    if not p.is_file():
        raise RuntimeError(f"Audio file not found: {wav_path}")
    size = p.stat().st_size
    if size == 0:
        raise RuntimeError("Recording is empty (0 bytes).")
    if size > MAX_WAV_BYTES:
        raise RuntimeError(f"Recording too large ({size} bytes; max {MAX_WAV_BYTES} bytes).")
    with wave.open(str(p), "rb") as w:
        channels = w.getnchannels()
        width = w.getsampwidth()
        rate = w.getframerate()
        nframes = w.getnframes()
        if channels not in (1, 2):
            raise RuntimeError(f"Unsupported channel count: {channels} (expected mono or stereo).")
        if width not in (1, 2, 4):
            raise RuntimeError(f"Unsupported sample width: {width} bytes.")
        if rate <= 0:
            raise RuntimeError(f"Invalid sample rate: {rate}.")
        duration = nframes / float(rate)
        if duration <= 0.05:
            raise RuntimeError("Recording is too short.")
        if duration > MAX_WAV_SECONDS:
            raise RuntimeError(f"Recording too long ({duration:.1f}s; max {MAX_WAV_SECONDS:.0f}s).")
        raw = w.readframes(nframes)
    if width == 1:
        pcm = (np.frombuffer(raw, dtype=np.uint8).astype(np.float32) - 128.0) / 128.0
    elif width == 2:
        pcm = np.frombuffer(raw, dtype=np.int16).astype(np.float32) / 32768.0
    else:
        pcm = np.frombuffer(raw, dtype=np.int32).astype(np.float32) / 2147483648.0
    if channels == 2:
        pcm = pcm.reshape(-1, 2).mean(axis=1)
    if len(pcm) == 0:
        raise RuntimeError("Recording contains no audio samples.")
    rms = float(np.sqrt(np.mean(pcm * pcm)))
    if rms < SILENCE_RMS_THRESHOLD:
        raise RuntimeError("Recording is silent (no speech detected).")
    if rate != 16000:
        n_out = max(1, int(len(pcm) * 16000 / rate))
        pcm = np.interp(np.linspace(0, len(pcm) - 1, n_out), np.arange(len(pcm)), pcm).astype(np.float32)
    return pcm


def scale_wav_volume(wav_path: str, volume_pct: int) -> None:
    if volume_pct >= 100:
        return
    factor = max(0.0, min(1.0, volume_pct / 100.0))
    import numpy as np

    with wave.open(wav_path, "rb") as w:
        params = w.getparams()
        raw = w.readframes(params.nframes)
    if params.sampwidth == 2:
        samples = np.frombuffer(raw, dtype=np.int16).astype(np.float32) * factor
        out = np.clip(samples, -32768, 32767).astype(np.int16).tobytes()
    else:
        return
    tmp = wav_path + ".vol.part"
    with wave.open(tmp, "wb") as w:
        w.setparams(params)
        w.writeframes(out)
    Path(tmp).replace(wav_path)


def _load_parakeet():
    add_site(STT_SITE)
    if not parakeet_model_ready():
        raise RuntimeError("Parakeet model not installed. Click 'Parakeet Model' in Settings.")
    import onnx_asr

    return onnx_asr.load_model("nemo-conformer-tdt", path=str(PARAKEET_DIR), quantization="int8")


def _load_piper():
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
    return PiperVoice.load(str(model_path), config_path=str(cfg_path)), SynthesisConfig


def cmd_transcribe(wav_path: str) -> int:
    model = _load_parakeet()
    pcm = load_wav_16k_mono(wav_path)
    text = model.recognize(pcm, sample_rate=16000)
    log(str(text).strip())
    return 0


def cmd_speak(text: str, out_wav: str, length_scale: float = 1.0, volume_pct: int = 100) -> int:
    voice, synthesis_config_cls = _load_piper()
    syn_cfg = synthesis_config_cls(length_scale=length_scale)
    with wave.open(out_wav, "wb") as wav_file:
        voice.synthesize_wav(text, wav_file, syn_config=syn_cfg)
    if volume_pct < 100:
        scale_wav_volume(out_wav, volume_pct)
    log(f"ready wav {out_wav}")
    return 0


def cmd_serve() -> int:
    """Persistent JSON-lines worker: loads Parakeet/Piper once and reuses them."""
    parakeet_model = None
    piper_bundle = None
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        req_id = None
        try:
            req = json.loads(line)
            if not isinstance(req, dict):
                log(json.dumps({"id": None, "ok": False, "error": "request must be a JSON object"}))
                continue
            req_id = req.get("id")
            cmd = req.get("cmd")
            if cmd == "ping":
                log(json.dumps({"id": req_id, "ok": True}))
            elif cmd == "quit":
                log(json.dumps({"id": req_id, "ok": True}))
                return 0
            elif cmd == "transcribe":
                if parakeet_model is None:
                    parakeet_model = _load_parakeet()
                pcm = load_wav_16k_mono(req["wav"])
                text = str(parakeet_model.recognize(pcm, sample_rate=16000)).strip()
                log(json.dumps({"id": req_id, "ok": True, "text": text}))
            elif cmd == "speak":
                if piper_bundle is None:
                    piper_bundle = _load_piper()
                voice, synthesis_config_cls = piper_bundle
                syn_cfg = synthesis_config_cls(length_scale=float(req.get("length_scale", 1.0)))
                out_wav = req["out"]
                with wave.open(out_wav, "wb") as wav_file:
                    voice.synthesize_wav(req["text"], wav_file, syn_config=syn_cfg)
                vol = int(req.get("volume", 100))
                if vol < 100:
                    scale_wav_volume(out_wav, vol)
                log(json.dumps({"id": req_id, "ok": True, "out": out_wav}))
            else:
                log(json.dumps({"id": req_id, "ok": False, "error": f"unknown command: {cmd}"}))
        except Exception as exc:
            log(json.dumps({"id": req_id, "ok": False, "error": str(exc)}))
    return 0


async def probe_provider() -> int:
    import asyncio

    from freefall.providers import get_provider
    from freefall.providers.base import Message, ProviderError

    try:
        provider = get_provider(os.environ["FREEFALL_TEST_MODEL"])
        async with asyncio.timeout(30):
            parts = [part async for part in provider.stream([Message("user", "Reply only with OK.")], max_tokens=256)]
        if "".join(parts).strip().upper().rstrip(".") != "OK":
            log("Unexpected text response. Connection not verified.")
            return 1
        log("Authenticated text response verified. Screenshots and tools not tested.")
        return 0
    except ProviderError as exc:
        if exc.status in (401, 403):
            log("Authentication or access denied. Check the API key and model access.")
        elif exc.status == 429:
            log("Rate limited. Check quota or retry later.")
        else:
            log(f"Provider request failed (status {exc.status}). Check model availability and connectivity.")
    except TimeoutError:
        log("Connection timed out.")
    except Exception:
        log("Provider configuration or connection failed.")
    return 1


def main(argv: list[str]) -> int:
    if len(argv) < 2:
        log(
            "usage: local_voice_setup.py status|install-parakeet-runtime|install-parakeet-model|"
            "remove-parakeet-model|install-piper|transcribe|speak|serve"
        )
        return 2
    cmd = argv[1]
    try:
        if cmd == "test-provider":
            import asyncio

            return asyncio.run(probe_provider())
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
            vol = int(argv[5]) if len(argv) >= 6 else 100
            return cmd_speak(argv[2], argv[3], scale, vol)
        if cmd == "serve":
            return cmd_serve()
        raise RuntimeError(f"Unknown command or missing args: {cmd}")
    except Exception as exc:
        log(f"error: {exc}")
        return 1


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))

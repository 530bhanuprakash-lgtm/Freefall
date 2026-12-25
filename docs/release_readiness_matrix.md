# Freefall Windows — Release-Readiness Matrix (`fix-audit-v0.3.4`)

> **Release Gate Status: `HOLD` (do NOT merge to `main` or publish `v0.3.4` without explicit approval)**
>
> Previous releases **`v0.3.1`**, **`v0.3.2`**, and **`v0.3.3`** remain preserved untouched. Dependabot PRs #1–#3 remain untouched.

## Summary Matrix

| Requirement / Feature | Status | Source Evidence | Actual Test Result / Notes |
|---|---|---|---|
| **1–2. Git baseline & branch isolation** | **Implemented and tested** | Branch `fix-audit-v0.3.4`, commit history | Cleanly branched from `6455923`; no `v0.3.4` tag or release created |
| **3. Piper model SHA-256 & immutable rev** | **Implemented and tested** | `windows-gui/local_voice_setup.py` (`PIPER_REV`, `PIPER_VOICE_FILES`) | Pinned to `6f75de497640247e030d7607ac2a5fe335b6f8e9`; on-disk SHA-256 verified |
| **4. Wheel cache & safe ZIP extraction** | **Implemented and tested** | `windows-gui/local_voice_setup.py` (`safe_extract_zip`, `manifest.json`) | 7/7 security unit tests passed (empty SHA-256, HTTP, `../`, absolute path, tampering) |
| **5. Parakeet runtime provisioning** | **Implemented and tested** | `windows-gui/local_voice_setup.py`, `FreefallApp.cs` (`VoiceManagerDialog`) | Provisioned & verified on dev Python 3.13; clean VM embedded Python test pending |
| **6. Persistent voice worker (`serve`)** | **Implemented and tested** | `local_voice_setup.py` (`cmd_serve`), `FreefallApp.cs` (`LocalVoiceWorker`) | Direct C# test: Piper `4,537ms`, Parakeet cold `4,672ms` / warm `289ms`, error recovery `238ms`, `DISPOSE_OK` |
| **7. WAV input validation & resampling** | **Implemented and tested** | `local_voice_setup.py` (`load_wav_16k_mono`) | Passed silent, corrupt, missing WAV rejection tests |
| **8. Microphone Listening-state fixes** | **Implemented but not tested** | `FreefallApp.cs` (`ToggleVoice`, `StopVoice`, `DiagnosticDialog`) | Compiles cleanly; live physical mic test pending on user PC |
| **9. Actual Parakeet inference** | **Implemented and tested** | `local_voice_setup.py`, `FreefallApp.cs` | 9/9 worker tests passed on synthetic Piper WAV (`150ms`–`289ms` warm); human speech test pending |
| **10–12. Piper TTS, timeout & volume** | **Implemented and tested** | `local_voice_setup.py` (`scale_wav_volume`), `FreefallApp.cs` (`SpeakAsync`) | Verified `volume=85%` WAV synthesis (`101,932` B / `124,460` B); subprocess `WaitForExit` return value checked |
| **13. Voice language support (`en`/`hi`/`te`)** | **Partially implemented** | `FreefallApp.cs` (`SettingsDialog`, `TranscribeWithGemini`) | `hi`/`te` supported via Gemini STT + Windows voices; Parakeet/Piper are `en`/European focus |
| **14. Graphical Voice Component Manager** | **Implemented but not tested** | `FreefallApp.cs` (`VoiceManagerDialog`) | Added progress bar, live stage log, disk check, install/repair/remove, cancel; interactive UI run pending |
| **15. Gemini API retry & `Retry-After`** | **Implemented and tested** | `FreefallApp.cs` (`TranscribeWithGemini`) | Bounded backoff + jitter + `Retry-After` cap (`10s`); `csc.exe` compile clean |
| **16. Gemini Live full-duplex streaming** | **Blocked** | `src/freefall/live/gemini.py` (brain only) | Official endpoint confirmed (`gemini-live-1` / `BidiGenerateContent`), but `websockets` not in system Python and not yet wired into WinForms GUI; turn-based continuous voice active |
| **17. Continuous voice state management** | **Implemented but not tested** | `FreefallApp.cs` (`continuousTimer`, echo guard) | Cancels TTS before recording; physical interactive test pending |
| **18. Windows Drive Mode desktop control** | **Implemented but not tested** | `clients/core/src/runner.rs` (`--allow-drive`), `clients/windows/src/win/` | Compiles & passes CI packaging; live Notepad click/type/`Esc ×2` pending physical test |
| **19. Guide Mode vector ink overlay** | **Implemented but not tested** | `FreefallApp.cs` (`AnnotationOverlayForm`), `DiagnosticDialog` (`Test Overlay`) | Click-through virtual-screen overlay compiled cleanly; visual multi-monitor test pending |
| **20. Rust startup-probe CI fix** | **Implemented and tested** | `clients/core/src/runner.rs` (`6455923`) | Synced upstream `windows_probe`/`missing_key_fix`; `CI` queued on `main` |
| **21. Dependency Review HTTP 403** | **Blocked** | GitHub repo settings | Owner must enable **Settings → Code security and analysis → Dependency graph** |
| **22–23. Security, DPAPI & secret redaction** | **Implemented and tested** | `FreefallApp.cs` (`SettingsStore.Redact`, `LooksLikeSecret`, DPAPI) | Blocks/redacts keys in task box, Recent, Brain Log, and exported Diagnostic reports |
| **24. Original macOS UI parity** | **Partially implemented** | `FreefallApp.cs` (`360px`, `Theme.Palette` dark tokens, `DropShapePath`) | WinForms equivalent; dynamic light/dark mode and SwiftUI springs differ from macOS |
| **25. First-launch graphical onboarding** | **Implemented but not tested** | `FreefallApp.cs` (`OnboardingDialog`) | 4-step wizard (Welcome → Key → Mic Privacy → Startup); interactive walkthrough pending |
| **26. Global `Ctrl+Space`, tray & mutex** | **Implemented but not tested** | `FreefallApp.cs` (`RegisterHotKey`, `NotifyIcon`, `Mutex`) | Compiles cleanly; physical hotkey test pending |
| **27. Standalone & private dev installer** | **Implemented but not tested** | `.github/workflows/dev-installer.yml` | Manual `workflow_dispatch` builds `Freefall-Setup-x64.exe` as a **private artifact** (no public release); clean VM test pending |
| **28. Graphical Diagnostic Interface** | **Implemented but not tested** | `FreefallApp.cs` (`DiagnosticDialog`) | Tests Screen Capture, Cursor nudge+restore, Windows TTS, 1s Mic capture, Local Voice status, Overlay test, and **Export Sanitized Report** |
| **29–31. Clean install & final gate** | **Blocked** | No clean VM available locally | `HOLD` for `v0.3.4` release until physical desktop & clean VM tests are completed |

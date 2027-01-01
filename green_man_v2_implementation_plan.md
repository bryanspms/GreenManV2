# Green Man v2 — Phased Implementation Plan

**Status:** Phases 1–11 are implemented; differences from the original plan are noted in place.  
**Companion document:** [Software architecture](green_man_v2_architecture.md)  
**Target stack:** C#, .NET 10, Avalonia 11, local Ollama and OpenAI-compatible cloud APIs  
**Target platforms:** Linux (Ubuntu / GNOME), Windows (10/11). Windows code compiles but has not been runtime-tested.

---

## 1. Purpose & Methodology

This document records how **Green Man v2** was broken into small implementation chunks, what each one delivered, and how to verify it. Run all automated tests with `dotnet test GreenMan.sln`.

### Feature Checklist (Existing v1 + New v2 Agent Capabilities)

| Feature | v2 Component | Chunk |
| :--- | :--- | :--- |
| Selectable Model (**Local & Cloud**) | `ProviderRouter` (`Ollama` + OpenAI-Compatible/Cloud) | **Chunk 2.1, 4.2** |
| Input prompt (text) | `MainViewModel` / `MainWindow` | **Chunk 2.1, 4.1** |
| Prompt elapsed time & token stats | `Stopwatch` / `ChatResponseMetrics` | **Chunk 2.2, 4.3** |
| CPU & GPU utilization + temperature | `ISystemTelemetry` | **Chunk 3.1, 3.2, 4.3** |
| Selectable workspace folder | Folder picker + `settings.json` | **Chunk 5.1** |
| Reading documents & supported file types | `IDocumentReaderService` | **Chunk 5.2** |
| Pasting text, images, or supported files | Clipboard + Drag-and-Drop Attachment | **Chunk 5.3** |
| **Assistant Mode** (Window control + multi-step loop) | `AssistantOrchestrator` + `IWindowManager` | **Chunk 6.1, 6.2** |
| **Web Search & Webpage Fetching** | `IWebSearchService` (`web_search`, `fetch_webpage`) | **Chunk 6.3** |
| **File Write / Edit / Patch & Shell Execution** | `IFileSystemTool` + `IShellExecutor` | **Chunk 6.4** |
| Approved actions JSONL recording | `ApprovedActionRecorder` + `PiiScrubber` | **Chunk 6.5** |
| Voice output (TTS) | `ITextToSpeechService` | **Chunk 7.1** |
| Microphone input (STT) | `ISpeechToTextService` | **Chunk 7.2** |
| Persistent memories | `PersistentMemoryStore` | **Phase 8** |
| GPU monitoring selection | `ISystemTelemetry` | **Phase 9** |
| Animated avatar | `AvatarWindow` / `HologramAvatarControl` | **Phase 10** |
| Camera vision and microphone/camera selection | `ICameraCapture` / `ICameraCatalog` | **Phase 11** |

---

## 2. Chunk Dependency Overview

```mermaid
flowchart LR
    P1["Phase 1: Solution Skeleton"]
    P2["Phase 2: Hybrid LLM & Metrics"]
    P3["Phase 3: System Telemetry"]
    P4["Phase 4: Avalonia Shell"]
    P5["Phase 5: Workspace & Docs"]
    P6["Phase 6: Agent Tools (Desktop, Web, File I/O, Shell, JSONL)"]
    P7["Phase 7: Voice & Mic"]

    P8["Phase 8: Persistent Memories"]
    P9["Phase 9: GPU Selection"]
    P10["Phase 10: Avatar"]
    P11["Phase 11: Camera Vision"]

    P1 --> P2 --> P4
    P1 --> P3 --> P4
    P4 --> P5 --> P6 --> P7
    P4 --> P8
    P4 --> P9
    P7 --> P10 --> P11
```

---

## Phase 1: Solution Skeleton & Core Abstractions

### Chunk 1.1 — Create .NET 10 Solution & Project Structure
**Goal:** Establish the clean compile-time boundaries defined in the [architecture](green_man_v2_architecture.md).

* **Tasks:**
  1. Create `GreenMan.sln` with:
     * `src/GreenMan.Core`
     * `src/GreenMan.Platform.Linux`
     * `src/GreenMan.Platform.Windows`
     * `src/GreenMan.Desktop`
     * `tests/GreenMan.Core.Tests`
  2. Add core interfaces in `src/GreenMan.Core/Interfaces/`, for example:
     * `ILlmProvider.cs`, `ISecretStore.cs`, `ISystemTelemetry.cs`
     * `IDocumentReaderService.cs`, `IFileSystemTool.cs`
     * `IWebSearchService.cs`, `IShellExecutor.cs`, `IWindowManager.cs`
     * `ITextToSpeechService.cs`, `ISpeechToTextService.cs`
* **Verification:**
  ```bash
  dotnet build GreenMan.sln
  dotnet test GreenMan.sln
  ```

---

## Phase 2: Hybrid LLM Providers (Local + Cloud) & Metrics

### Chunk 2.1 — Local Ollama + Cloud OpenAI-Compatible Providers & Router
**Goal:** Seamlessly discover and route requests to both local and cloud models.

* **Tasks:**
  1. Implement `OllamaProvider : ILlmProvider` (`GET /api/tags`, `POST /api/chat`).
  2. Implement `OpenAICompatibleProvider : ILlmProvider` (`GET /v1/models`, `POST /v1/chat/completions` with tool-calling support) for OpenAI-compatible endpoints.
  3. Implement `ProviderRouter` that resolves model IDs prefixed with source tags (e.g., `local:qwen3-vl:4b-instruct`, `cloud:gpt-4o`).
  4. Implement `ISecretStore` (OS keyring on Linux/Windows) for API keys—never save secrets in `settings.json`.

* **As built:** the OpenAI-compatible provider is registered only as the cloud source, with a fixed model list (`gpt-4o`, `gpt-4o-mini`, `gemini-2.5-pro`, `claude-3-7-sonnet`). To use `llama-server`, enter its address as the Cloud API Base URL.

### Chunk 2.2 — Prompt Elapsed Time & Response Metrics
**Goal:** Measure end-to-end latency and token usage across both local and cloud calls.

* **Tasks:**
  1. Wrap every provider call with `System.Diagnostics.Stopwatch`.
  2. Return `ChatResponseMetrics` (`ElapsedTime`, `TimeToFirstToken`, `PromptTokens`, `CompletionTokens`, `ProviderType`, `ModelName`).
* **Verification Test:**
  ```bash
  dotnet test tests/GreenMan.Core.Tests --filter "FullyQualifiedName~ProviderRouterTests"
  ```
  *Pass criteria:* `local:*` and `cloud:*` model IDs route to the matching provider.

---

## Phase 3: System Telemetry (CPU & GPU Utilization / Temperature)

### Chunk 3.1 — Linux Telemetry Service (`GreenMan.Platform.Linux`)
* CPU usage from the change in `/proc/stat` between samples, CPU temp from the CPU's own `hwmon` sensor or thermal zone.
* GPU usage & temp from `nvidia-smi` for NVIDIA, and from DRM/`hwmon` files for other GPUs.

### Chunk 3.2 — Windows Telemetry Service (`GreenMan.Platform.Windows`)
* CPU usage via a `PerformanceCounter` kept between samples, GPU usage/temp via `nvidia-smi` (unavailable values show `--`). CPU temperature is not read.

* **Verification Script:**
  ```bash
  dotnet run --project src/GreenMan.Desktop -- --check-telemetry
  ```

---

## Phase 4: Minimalist Avalonia UI Shell

### Chunk 4.1 — Main Window, Theme & Prompt Input
* Fluent Light/Dark theme, selectable plain-text chat view, multi-line input with spell checking (`Enter` to send, `Shift+Enter` for newline).
* Markdown rendering was planned but is not implemented.

### Chunk 4.2 — Selectable Model Dropdown (Local/Cloud Badge) & Mode Toggle
* Model dropdown listing `local:` and `cloud:` model IDs.
* Toggle buttons: **Chat**, **Assistant** and **Autopilot**.
* Header indicator dot: **Green = Local**, **Blue = Cloud**, **Red = Offline**.
* Compact **Settings** panel to configure Cloud API Base URL, API Key (stored in `ISecretStore`), Search API key, and **Permission Profile** (`Strict` / `Workspace-Auto`).

### Chunk 4.3 — Compact Telemetry & Elapsed Time Status Bar
* Footer showing: `Last: 1.42s | CPU: 14% · 49°C | GPU: 8% · 42°C`.
* Show generation speed in `tk/s` when token usage is available. Ollama uses generation duration; OpenAI-compatible providers show an approximate end-to-end rate marked `~`. Unavailable rates display `--`.
* Stream response and provider-supplied thinking updates into the conversation as they arrive. Tool activity remains dependent on the Phase 6 orchestrator.

* **Verification Test:**
  ```bash
  dotnet run --project src/GreenMan.Desktop -- --smoke-test
  ```

---

## Phase 5: Workspace Folder, Document Reading & Paste/Attach

### Chunk 5.1 — Selectable Workspace Folder
* Native folder picker via `TopLevel.StorageProvider.OpenFolderPickerAsync(...)`, persisted in `settings.json`.

### Chunk 5.2 — Document Reader Service (`IDocumentReaderService`)
* Plain text/code (`.txt`, `.md`, `.json`, `.csv`, `.cs`, `.py`, `.js`, `.ts`, `.html`, `.xml`, `.yaml`, `.yml`, `.log`).
* Rich docs: `.pdf` (`PdfPig`), `.docx` (`DocumentFormat.OpenXml`).
* Vision images: `.png`, `.jpg`, `.jpeg`, `.webp` base64-encoded.

### Chunk 5.3 — Pasting Text, Images, or Supported Files
* Handle `Ctrl+V` paste and `DragDrop.DropEvent` on prompt input to attach files/images as removable chips above the input box.
* Attachments are limited to 20 MB per file. Text and extracted document contents are sent with the prompt; images are sent to vision-capable providers. Clipboard image support depends on the platform's advertised formats; images can also be attached as files.
* Linux external file-manager drag-and-drop is unavailable with Avalonia 11's X11 backend (including XWayland). Use **Attach files...** instead; a future Avalonia upgrade is needed for native cross-application drops.

* **Verification Test:**
  ```bash
  dotnet test tests/GreenMan.Core.Tests --filter "FullyQualifiedName~DocumentReaderTests"
  ```

---

## Phase 6: Agentic Tools (Desktop, Web, File Write, Shell) & JSONL

**Current progress:** Assistant mode streams model responses and tool activity, limits each prompt to eight tool calls, and offers Stop and inline approvals. Filesystem, shell, web, window, screen-capture and camera tools are implemented.

* **Permissions:** Strict automatically allows reads within the selected workspace and asks before changes. Workspace-Auto also permits workspace edits without approval. Deletes, shell commands, web requests, window changes, and paths outside the workspace require approval. Outside-workspace mutations ask first to read the target for a preview, then separately to perform the change. Approvals do not prevent other processes from changing files concurrently.
* **Autopilot:** the same tools as Assistant mode, with every approval granted automatically and each approved action listed in the chat.
* **Files:** Paths containing symbolic links or reparse points are rejected. Text reads and writes are limited to 256 KiB; deletion is limited to 20 MiB. `patch_file` replaces exactly one occurrence of `old_text`, rather than accepting a unified patch. The displayed write/patch preview is a unified diff; the actual target path is displayed separately. Linux filesystem tools require `openat2` support (Linux 5.6 or newer) and mounted `/proc`.
* **Web:** Enter a Brave Search API key in **Settings → Search API key** and click **Save** for `web_search`. Approved page fetches accept public HTTP(S) addresses only, do not follow redirects, and are limited to 256 KiB and 15 seconds. Search queries are sent to Brave; other fetched URLs are sent to their respective servers.
* **Recording:** The **Record** checkbox opt-in saves explicitly approved actions to `dataset.jsonl` in GreenMan's local application data directory. Redaction is best-effort and may miss sensitive information; review recordings before sharing them.
* **Screen capture:** Ask Assistant mode to describe the screen and use a vision-capable model. Every capture requires explicit approval; the screenshot is then sent to the selected model, including cloud providers. Screenshots cannot be redacted and may contain sensitive information. The image is not saved in the action dataset or subsequent chat history, but the Linux desktop portal may save its own screenshot file. Linux uses the desktop screenshot portal and may show another system dialog; Windows captures the virtual desktop. Captures are limited to 20 MiB; Windows also limits desktop size to 32 million pixels. Screen content protected by the OS or applications may be unavailable.
* **Platform validation:** Linux filesystem operations, the GNOME bridge protocol, and the screenshot portal protocol have automated coverage. The GNOME window extension must be installed and enabled separately as described below; it is not required for screenshots and has not been exercised in a live desktop session. Windows window, filesystem, and screenshot implementations compile but have not been runtime-tested on Windows.

#### GNOME window bridge setup

The bridge supports GNOME Shell versions 45–51. From the repository root, copy the extension into the current user's GNOME extensions directory:

```bash
mkdir -p "$HOME/.local/share/gnome-shell/extensions/greenman-windows@greenman.local"
cp src/GreenMan.Platform.Linux/gnome-extension/greenman-windows@greenman.local/{metadata.json,extension.js} \
  "$HOME/.local/share/gnome-shell/extensions/greenman-windows@greenman.local/"
gnome-extensions enable greenman-windows@greenman.local
```

If GNOME does not discover the newly installed extension, log out and back in, then run the enable command again. The same extension files are included under `gnome-extension/` in build and publish output. Disable it with `gnome-extensions disable greenman-windows@greenman.local`.

The bridge exposes window operations on the user's session D-Bus; other applications in the same session can also call it without GreenMan's approval bar. Enable it only in a trusted desktop session.

### Chunk 6.1 — OS Window Management (`IWindowManager`)
* **Linux:** `GnomeDBusWindowManager` via `Tmds.DBus` (`greenman-windows@greenman.local`).
* **Windows:** `Win32WindowManager` via P/Invoke (`EnumWindows`, `SetForegroundWindow`, `MoveWindow`).

### Chunk 6.2 — Multi-Step Assistant Orchestrator & Approval Bar
* Implement the bounded agent loop (e.g., max 8 tool iterations per prompt) with a **Stop** button to cancel runaway loops.
* Inline **Approval Bar** showing exact tool name, target path/command, and diff preview (`[Approve]`, `[Reject]`).

### Chunk 6.3 — Web Search & Webpage Fetching (`IWebSearchService`)
* **Tasks:**
  1. Implement `web_search(query, max_results)` behind `IWebSearchService`. Only the Brave Search API backend is implemented.
  2. Implement `fetch_webpage(url)` using `HttpClient` + HTML text extraction with response size and timeout limits.

### Chunk 6.4 — File Read/Write/Patch & Shell Executor (`IFileSystemTool`, `IShellExecutor`)
* **Tasks:**
  1. Implement `read_file`, `list_directory`, `search_files`, `write_file`, `patch_file`, and `delete_file`.
  2. Generate clean unified diffs before executing `write_file` / `patch_file` under **Strict** mode.
  3. Implement `run_shell_command(command, working_dir, timeout_sec)` using `/bin/bash` (Linux) or `cmd.exe` (Windows) with stdout/stderr capture and size cap.

### Chunk 6.5 — "Record Approved Actions" JSONL Pipeline
* Add **Record** toggle in header.
* Sanitize secrets/PII via `PiiScrubber` and append approved tool-call sequences (local or cloud) to `dataset.jsonl`.

* **Verification Test:**
  ```bash
  dotnet test tests/GreenMan.Core.Tests --filter "FullyQualifiedName~Tool|FullyQualifiedName~Orchestrator"
  ```
  *Pass criteria:* Unapproved tools never execute; file previews and limits are enforced; approved actions are recorded with redaction.

---

## Phase 7: Voice Output (TTS) & Microphone Input (STT)

**Current progress:** Assistant replies have **Speak / Stop speaking** controls and an opt-in **Auto-Speak** setting. **Mic** starts a recording; **Stop mic** stops it and transcribes the audio locally into the prompt without sending it. Recordings stop automatically after 60 seconds. While transcription is running, the same control can cancel it.

Audio remains local: transcription uses `whisper-cli`, not the selected cloud provider. Temporary recordings, Piper audio, and transcripts are kept in a user-private temporary directory and removed after use; a crash or forced termination may leave temporary files behind. Transcribed text is sent to the selected model only when the user sends the prompt. Speech output is audible to others nearby.

**Setup:**
* Linux speech uses `espeak-ng` by default. To use Piper instead, install `piper` and `aplay` on `PATH`, then select a local voice in Settings. GreenMan looks in the current directory, the configured model's directory, and `~/.local/share/piper/voices` (or `$XDG_DATA_HOME/piper/voices`) and its subdirectories. Use **Browse** for voices elsewhere, or enter a model path directly; the `.onnx.json` configuration must be beside the `.onnx` file. **Refresh voices** updates the list, and **System default** returns to `espeak-ng`. Voices are not downloaded automatically.
* Linux microphone recording requires `arecord` from `alsa-utils` and a configured ALSA input device. Windows uses NAudio for recording and the installed Windows speech voices for output.
* On either platform, install/build [whisper.cpp](https://github.com/ggml-org/whisper.cpp), obtain a compatible GGML model, and set **whisper-cli executable** and **Whisper GGML model** in Settings. The executable defaults to `whisper-cli` on `PATH`; an absolute executable path may also be used. No models are downloaded automatically.
* Run `dotnet run --project src/GreenMan.Desktop -- --check-audio` to check tool and model configuration without recording or playing audio. The command exits nonzero when a prerequisite is missing; it does not test the audio devices.

Linux recording, playback, and transcription orchestration have automated tests using simulated audio tools. Windows audio devices have not been runtime-tested.

### Chunk 7.1 — Local Text-to-Speech (`ITextToSpeechService`)
* Linux: `piper` when a voice is configured, otherwise `espeak-ng`. Windows: `System.Speech.Synthesis`.
* Speaker toggle on messages + global **Auto-Speak** setting.

### Chunk 7.2 — Local Microphone Input / Speech-to-Text (`ISpeechToTextService`)
* Record 16kHz mono `.wav` (`arecord` on Linux, `NAudio` on Windows).
* Transcribe locally with `whisper.cpp`. No cloud transcription is implemented.

* **Verification Script:**
  ```bash
  dotnet run --project src/GreenMan.Desktop -- --check-audio
  ```

---

## Phase 8: Persistent Memories

* `/remember`, `/memories` and `/forget`, with suggestions while typing. See the [memory guide](persistent_slash_command_memory_guide.md).

## Phase 9: GPU Monitoring Selection

* Choose the monitored GPU in Settings. See the [GPU guide](gpu_selection_implementation_guide.md).

## Phase 10: Animated Avatar

* A separate window with a procedurally rendered head, state animations and lip sync. See the [avatar document](green_man_v2_3d_hologram_avatar_plan.md).

## Phase 11: Camera Vision

* Microphone and camera selection in Settings, live preview, hands-free visual conversation and the `capture_camera_frame` tool. See the [camera specification](camera_vision_integration_spec.md).

---

## 3. Master Quick-Verification Checklist

```bash
# 1. Clean build & run all unit tests
dotnet test GreenMan.sln -c Release

# 2. Verify self-contained publish for Linux x64
dotnet publish src/GreenMan.Desktop -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o ./publish/linux-x64

# 3. Verify Windows cross-publish compiles cleanly
dotnet publish src/GreenMan.Desktop -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o ./publish/win-x64
```
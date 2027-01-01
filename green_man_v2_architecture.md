# Green Man v2 — Software Architecture

**Describes:** the code as built  
**Target platforms:** Linux (Ubuntu / GNOME, X11 or XWayland), Windows 10/11  
**Stack:** C#, .NET 10, Avalonia 11, local Ollama and OpenAI-compatible cloud APIs

Related documents: [README](README.md) (setup and use) and [implementation plan](green_man_v2_implementation_plan.md) (delivery status).

---

## 1. Overview

Green Man v2 is a desktop AI assistant. It streams chat from a local or cloud model and, in **Assistant** mode, runs a bounded tool loop over files, the shell, the web, desktop windows, the screen and the camera, with an approval step for sensitive actions. It also has local speech input and output, webcam-based visual conversation and an animated avatar.

Design rules:

* One desktop UI and one core library for Linux and Windows.
* Models are reached through the `ILlmProvider` interface, and routed by a `local:` or `cloud:` model ID prefix.
* Operating-system APIs live in the platform projects, behind interfaces declared in `GreenMan.Core`. Some portable services, such as whisper transcription, file tools and web search, are implemented in Core itself.
* Windows are plain AXAML/code-behind or code-only. `MainViewModel` is the composition root and constructs the platform services for the current OS; there is no dependency injection container.

---

## 2. High-level architecture

```mermaid
flowchart TB
    subgraph Desktop["GreenMan.Desktop"]
        Windows["MainWindow / AvatarWindow / CameraPreviewWindow"]
        VM["MainViewModel<br/>(composition root, approvals, audio, video)"]
        Stores["Settings, conversation history<br/>and memory files"]
    end

    subgraph Core["GreenMan.Core"]
        Router["ProviderRouter"]
        Orch["AssistantOrchestrator"]
        Tools["CompositeToolExecutor<br/>(files, shell, web, window, screen, camera)"]
        Recorder["ApprovedActionRecorder<br/>+ PiiScrubber"]
        Services["Documents, whisper transcription,<br/>lip sync, camera session"]
        Interfaces["Platform interfaces"]
    end

    subgraph Platforms["GreenMan.Platform.Linux / .Windows"]
        OS["Windows, telemetry, secrets, screen,<br/>microphone, speech, camera"]
    end

    subgraph AI["Model servers"]
        Ollama["Ollama (local)"]
        Cloud["OpenAI-compatible API"]
    end

    Brave["Brave Search / public web"]

    Windows --> VM
    VM --> Stores
    VM --> Router
    VM --> Orch
    VM --> Services
    Orch --> Router
    Orch --> Tools
    Orch --> Recorder
    Tools --> Interfaces
    Tools --> Brave
    Services --> Interfaces
    Interfaces -. implemented by .-> OS
    Router --> Ollama
    Router --> Cloud
```

---

## 3. Solution structure

```mermaid
flowchart LR
    Desktop["GreenMan.Desktop<br/>(Avalonia app)"]
    Linux["GreenMan.Platform.Linux<br/>(Tmds.DBus)"]
    Windows["GreenMan.Platform.Windows<br/>(NAudio, System.Speech, FlashCap, SkiaSharp)"]
    Core["GreenMan.Core<br/>(AI, tools, documents, audio, video)"]
    Tests["GreenMan.Core.Tests<br/>(xUnit, Avalonia.Headless)"]

    Desktop --> Core
    Desktop --> Linux
    Desktop --> Windows
    Linux --> Core
    Windows --> Core
    Tests --> Core
    Tests --> Desktop
```

```text
GreenManV2/
├── GreenMan.sln
├── README.md
├── src/
│   ├── GreenMan.Core/
│   │   ├── AI/              # OllamaProvider, OpenAICompatibleProvider, ProviderRouter
│   │   ├── Audio/           # Whisper transcription, pause detection, speech timing, lip sync
│   │   ├── Documents/       # Attachment reading and prompt building
│   │   ├── Interfaces/      # ILlmProvider, IWindowManager, ICameraCapture, ...
│   │   ├── Models/          # Tool calls, permission mode, avatar state
│   │   ├── Orchestration/   # Agent loop, tool executors, approved-action recorder
│   │   ├── Security/        # PiiScrubber
│   │   └── Video/           # Camera session, MJPEG splitting, visual-request detection
│   ├── GreenMan.Platform.Linux/     # Includes gnome-extension/ (window bridge)
│   ├── GreenMan.Platform.Windows/
│   └── GreenMan.Desktop/
│       ├── Controls/        # HologramAvatarControl
│       ├── Rendering/       # PlasmaHeadRenderer (see its README)
│       ├── Dictionaries/    # US English spell checking
│       ├── MainWindow.axaml, MainViewModel*.cs, AvatarWindow.cs, CameraPreviewWindow.cs
│       └── Program.cs       # Entry point and diagnostic command-line checks
└── tests/
    └── GreenMan.Core.Tests/
```

---

## 4. Model providers

| Source | Endpoints | Model IDs | Credentials |
| :--- | :--- | :--- | :--- |
| `OllamaProvider` (local) | `/api/tags`, `/api/chat` on `http://127.0.0.1:11434` | `local:<name>`, discovered from Ollama | None |
| `OpenAICompatibleProvider` (cloud) | `/v1/models`, `/v1/chat/completions` on the configured base URL (default `https://api.openai.com`) | `cloud:<name>`, from a fixed list: `gpt-4o`, `gpt-4o-mini`, `gemini-2.5-pro`, `claude-3-7-sonnet` | API key in `ISecretStore` |

Limitations:

* There are no native Gemini or Anthropic adapters. Those model names work only if the configured base URL is an OpenAI-compatible service that offers them.
* `llama-server` has no separate local provider. It can be used by entering its address as the **Cloud API Base URL**; GreenMan then labels it **Cloud**, even though it may be on this machine.

Responses report elapsed time, time to first token, token counts and generation speed (`ChatResponseMetrics`). The context-window budget defaults to 65536 tokens and can be set from 1024 to 4,000,000.

---

## 5. Assistant tools and permissions

**Chat** mode sends the conversation to the model without tools. **Assistant** mode runs `AssistantOrchestrator`, which allows at most 8 tool calls per prompt and truncates each tool result at 32768 characters. The user can press **Stop** at any time.

**Autopilot** mode runs the same loop and tools, but answers every approval itself and lists each approved action in the chat. The Approval column below does not prompt the user in this mode. Switching away from Autopilot during a run restores the prompts.

| Tools | Approval | Implementation |
| :--- | :--- | :--- |
| `read_file`, `list_directory`, `search_files` | Automatic inside the workspace | Paths through symbolic links are rejected; text limited to 256 KiB |
| `write_file`, `patch_file` | Strict: always. Workspace-Auto: only outside the workspace | Diff preview before approval |
| `delete_file` | Always | Limited to 20 MiB |
| `run_shell_command` | Always | `/bin/bash` or `cmd.exe`; 30 s default, 120 s maximum; capped output |
| `web_search`, `fetch_webpage` | Always | Brave Search API; public HTTP(S) pages only, no redirects, 256 KiB, 15 s |
| `list_windows`, `get_active_window` | Automatic | GNOME Shell extension over D-Bus, or Win32 |
| `focus_window`, `move_window`, `close_window` | Always | As above |
| `capture_screen` | Always | `xdg-desktop-portal`, or Windows GDI |
| `capture_camera_frame` | Only when video is off | The selected camera |

The permission profiles are **Strict** (default) and **Workspace-Auto**. Outside-workspace changes ask once to read the target for the preview, then again to make the change.

### Agent loop

```mermaid
sequenceDiagram
    actor User
    participant VM as MainViewModel
    participant Orch as AssistantOrchestrator
    participant LLM as ProviderRouter / model
    participant Tool as CompositeToolExecutor
    participant Rec as ApprovedActionRecorder

    User->>VM: Send prompt (Assistant mode)
    VM->>Orch: RunAsync
    loop Until the model answers (at most 8 tool calls)
        Orch->>LLM: Messages + tool definitions
        LLM-->>Orch: Streamed text and tool calls
        Orch->>Tool: PrepareAsync(call)
        alt Approval required
            Orch->>VM: Show approval bar (target, diff)
            User->>VM: Approve or Reject
        end
        opt Approved or automatic
            Orch->>Tool: Execute
            Tool-->>Orch: Result
        end
        opt Explicitly approved and Record is on
            Orch->>Rec: Redact and append to dataset.jsonl
        end
    end
    Orch-->>VM: Final response
```

---

## 6. Voice, camera and avatar

| Function | Linux | Windows |
| :--- | :--- | :--- |
| Recording | `arecord` | NAudio |
| Transcription | Local `whisper-cli` | Local `whisper-cli` |
| Speech output | Piper (with `aplay`) if a voice is selected, otherwise `espeak-ng` | `System.Speech` |
| Camera | `gst-launch-1.0` with `v4l2src` | FlashCap (DirectShow) and SkiaSharp |

**Mic** records once (up to 60 seconds) and puts the transcript in the prompt for review. **Video** opens a preview and listens hands-free: each sentence is sent automatically after a pause.

```mermaid
flowchart LR
    Video["Video button"] --> Session["Camera session<br/>(live preview)"]
    Video --> Listen["Hands-free microphone"]
    Typed["Visual phrase in a typed prompt"] --> Session
    Tool["capture_camera_frame tool"] --> Session
    Listen --> Pause["SpeechPauseDetector"] --> Whisper["whisper-cli"] --> Send["Send prompt"]
    Typed --> Send
    Session --> Frame["Latest frame<br/>(max 1024 px wide, JPEG)"]
    Frame --> Send
    Send --> Model["Vision model"]
```

The frame is attached to the outgoing request only; it is not saved or resent with later messages. The camera stays on until **Video** is toggled off or the preview is closed.

Transcription is always local, but the resulting text, and any camera frame, go to the selected model, which may be in the cloud.

`AvatarWindow` hosts `HologramAvatarControl`, a procedural OpenGL head driven by the assistant's state and lip-sync frames from the speech service. See the [renderer notes](src/GreenMan.Desktop/Rendering/README.md).

---

## 7. Local data, security and privacy

Files are kept in `GreenManV2` under the user's local application data directory:

| File | Contents |
| :--- | :--- |
| `settings.json` | Preferences, including device, GPU and model selections. No API keys. |
| `conversation.jsonl` | Conversation history |
| `memories.json` | Facts saved with `/remember` |
| `dataset.jsonl` | Explicitly approved actions, only when **Record** is on |

* **API keys** use `ISecretStore`: `secret-tool` (libsecret) on Linux and DPAPI on Windows. If libsecret is unavailable on Linux, keys are held in memory only and are lost on exit.
* **Cloud indicator:** the header shows Local (green), Cloud (blue) or Offline (red), based on the selected model's provider.
* **Redaction:** `PiiScrubber` removes private keys, bearer tokens, secret assignments and email addresses from records before they are saved. It is best-effort and does not apply to conversation history, the screen or camera images.
* **Approvals** do not stop other processes from changing files at the same time.

---

## 8. Build and publish

```bash
dotnet test GreenMan.sln

# Linux self-contained single-file publish
dotnet publish src/GreenMan.Desktop -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true

# Windows self-contained single-file publish (also works as a cross-publish from Linux)
dotnet publish src/GreenMan.Desktop -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

The output folder also contains native libraries, dictionaries and the GNOME extension; distribute the whole folder. The Windows implementations compile but have not been runtime-tested on Windows.

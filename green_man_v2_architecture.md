# Green Man v2 — Software Architecture Document

**Version:** 2.1.0-draft  
**Status:** Architectural Blueprint  
**Target Platforms:** Linux (Ubuntu / X11 & Wayland), Windows (10/11)  
**Primary Stack:** C#, .NET 10, Avalonia UI (MVVM), Hybrid LLM Backends (Local Ollama / `llama-server` + Cloud OpenAI-Compatible / Gemini / Anthropic APIs)

---

## 1. Executive Summary

**Green Man v2** is the production-ready evolution of the original Python/Tkinter desktop AI assistant prototype. Unlike v1, which was strictly local-only, **v2 is a hybrid, full-capability agentic desktop assistant**. It can seamlessly switch between local models (Ollama, `llama.cpp`) and cloud APIs (OpenAI, Gemini, Anthropic, OpenRouter), and is equipped with a unified **Tool Execution Engine** to interact with the desktop, query and browse the web, read and write files, and execute system commands—all governed by configurable user approval policies.

### Architectural Goals
1. **Cross-Platform Parity:** Single UI and core codebase targeting both **Linux** and **Windows** with identical visual rendering via Skia.
2. **Hybrid Local + Cloud AI:** First-class support for both local inference engines (`127.0.0.1`) and remote cloud providers via a unified `ILLMProvider` abstraction and encrypted API key storage.
3. **Full Agentic Tooling (Web, Files, Desktop, Shell):** Standardized tool registry enabling the model to query the web, fetch webpages, read/write/edit files, manage OS windows, and run shell commands.
4. **Clean, Non-Intrusive UX:** Replace prototype-era novelty animations with a crisp, minimalist desktop workspace and system-tray utility.
5. **Strict OS Isolation:** Decouple all platform-specific APIs (GNOME Shell DBus, Wayland/X11, Win32 P/Invoke) behind shared interfaces in `GreenMan.Core`.
6. **Approved Action Fine-Tuning Pipeline:** Preserve the **Approved Actions JSONL dataset pipeline** so user-verified actions from either local or cloud models can be used to fine-tune local models.
7. **Extensible Daemon Readiness:** Structure `GreenMan.Core` so future clients (such as a **VS Code Extension**) can connect to the same backend over IPC without duplicating business logic.

---

## 2. High-Level System Architecture

Green Man v2 uses a **Layered Clean Architecture** combined with **MVVM** for the desktop client and a pluggable **Tool Execution Engine** for agentic capabilities.

```mermaid
flowchart TB
    subgraph Clients["User & External Clients"]
        UI["GreenMan.Desktop\n(Avalonia UI / MVVM)"]
        Tray["System Tray\nQuick Actions"]
        VSCode["VS Code Extension\n(Future Companion Client)"]
    end

    subgraph Core["GreenMan.Core (Platform-Agnostic Domain)"]
        Orchestrator["Assistant Orchestrator\n(Agent Loop, Context, Permission Gate)"]
        LLMRouter["ILLMProvider Router\n(Local Ollama / Cloud APIs)"]
        Tools["Tool Registry & Executor\n(Web, File I/O, Shell, Desktop)"]
        Dataset["Approved Action Recorder\n(JSONL Exporter & Sanitizer)"]
        Settings["Config & Encrypted Secret Store"]
        IPC["Local IPC / Loopback API\n(Named Pipes / Unix Socket)"]
    end

    subgraph Abstractions["OS & Network Capability Interfaces"]
        IWM["IWindowManager"]
        IFS["IFileSystemTool"]
        IWeb["IWebSearchService"]
        IShell["IShellExecutor"]
        IAudio["ITTS / ISTT Services"]
        ITelemetry["ISystemTelemetryService"]
    end

    subgraph Platforms["Platform Implementations"]
        Linux["GreenMan.Platform.Linux\n(DBus / GNOME Shell / X11 / Wayland)"]
        Win["GreenMan.Platform.Windows\n(Win32 P/Invoke / user32.dll)"]
    end

    subgraph Inference["Hybrid AI Backends"]
        Local["Local Servers\n(Ollama / llama-server)"]
        Cloud["Cloud APIs\n(OpenAI / Gemini / Anthropic / Custom)"]
    end

    UI --> Orchestrator
    Tray --> Orchestrator
    VSCode -.-> IPC
    IPC --> Orchestrator

    Orchestrator --> LLMRouter
    Orchestrator --> Tools
    Orchestrator --> Dataset
    Orchestrator --> Settings

    Tools --> Abstractions
    Abstractions --> Linux
    Abstractions --> Win

    LLMRouter --> Local
    LLMRouter --> Cloud
```

---

## 3. Solution Structure & Project Dependencies

The `.NET 10` solution enforces compile-time architectural boundaries. `GreenMan.Core` never takes a dependency on UI frameworks or OS-specific packages.

```mermaid
flowchart LR
    Desktop["GreenMan.Desktop\n(Avalonia UI, App Host)"]
    Linux["GreenMan.Platform.Linux\n(Tmds.DBus, Linux Native)"]
    Windows["GreenMan.Platform.Windows\n(CsWin32 / P/Invoke)"]
    Core["GreenMan.Core\n(Domain, AI, Tools, JSONL)"]
    Tests["GreenMan.Tests\n(xUnit, NSubstitute)"]

    Desktop --> Core
    Desktop --> Linux
    Desktop --> Windows
    Linux --> Core
    Windows --> Core
    Tests --> Core
```

### Repository Layout

```text
GreenMan.v2/
├── GreenMan.sln
├── Architecture.md
├── Implementation.md
├── src/
│   ├── GreenMan.Core/
│   │   ├── Abstractions/          # ILLMProvider, IWindowManager, IWebSearchService, IFileSystemTool, IShellExecutor
│   │   ├── AI/                    # OllamaProvider, OpenAICompatibleProvider, ProviderRouter, ToolParser
│   │   ├── Tools/                 # WebSearchTool, WebFetchTool, FileReadWriteTool, WindowTool, ShellTool
│   │   ├── Dataset/               # ActionRecord, JsonlExporter, ApprovalWorkflow
│   │   ├── Security/              # SecretStore (API Keys), PermissionPolicy, PiiScrubber
│   │   ├── IPC/                   # Local socket/named-pipe host for future extensions
│   │   ├── Models/                # ChatMessage, WindowInfo, ToolProposal, SystemSnapshot
│   │   └── Orchestration/         # AssistantService (multi-step tool loop), ContextBuilder
│   ├── GreenMan.Platform.Linux/
│   │   ├── GnomeDBusWindowManager.cs
│   │   ├── LinuxSystemTelemetryService.cs
│   │   ├── LinuxSecretStore.cs    # libsecret / encrypted fallback
│   │   └── WaylandScreenCapture.cs
│   ├── GreenMan.Platform.Windows/
│   │   ├── Win32WindowManager.cs
│   │   ├── WindowsSystemTelemetryService.cs
│   │   ├── WindowsSecretStore.cs  # DPAPI / Credential Manager
│   │   └── DxgiScreenCapture.cs
│   └── GreenMan.Desktop/
│       ├── Assets/                # Minimalist vector icons & theme resources
│       ├── Styles/                # Clean Fluent/Minimalist Avalonia AXAML styles
│       ├── ViewModels/            # MainViewModel, SettingsViewModel, ApprovalBarViewModel
│       ├── Views/                 # MainWindow.axaml, SettingsView.axaml, TrayMenu
│       ├── App.axaml
│       └── Program.cs             # DI container, OS runtime detection
└── tests/
    └── GreenMan.Tests/
        ├── ProviderRouterTests.cs
        ├── ToolExecutionTests.cs
        ├── DatasetExportTests.cs
        └── DocumentReaderTests.cs
```

---

## 4. Hybrid AI Provider Layer

Green Man v2 routes requests through a single `ILLMProvider` interface backed by a `ProviderRouter`:

| Provider Type | Protocol / Transport | Use Case | Auth / Storage |
| :--- | :--- | :--- | :--- |
| **Ollama (Local)** | `http://127.0.0.1:11434/api/*` | Zero-cost offline inference, vision (`qwen3-vl:4b-instruct`), fast local actions | None |
| **`llama-server` (Local)** | OpenAI-compatible HTTP | Custom GGUF quantized models | Optional local token |
| **Cloud OpenAI-Compatible** | HTTPS (`POST /v1/chat/completions`) | OpenAI, OpenRouter, Groq, or custom hosted endpoints | Encrypted OS Keyring (`ISecretStore`) |
| **Cloud Gemini / Anthropic** | Native REST adapter (or OpenAI-compat shim) | Deep reasoning, large-context document synthesis, complex multi-step agents | Encrypted OS Keyring (`ISecretStore`) |

The UI model dropdown groups models cleanly by source (`[Local] qwen3-vl:4b-instruct`, `[Cloud] gpt-4o`, `[Cloud] gemini-2.5-pro`, etc.).

---

## 5. Agentic Tooling & Platform Abstraction

When **Assistant Mode** is active, the orchestrator supports a **multi-step agent loop** (model proposes tool calls -> permission check -> execute -> feed result back to model -> continue until final answer).

### Tool Capability Matrix

| Category | Tool Name | Risk Tier | Linux / Windows Implementation |
| :--- | :--- | :--- | :--- |
| **Desktop Windowing** | `list_windows`, `get_active_window` | Read-Only (Auto-Allow) | GNOME Shell DBus / Win32 `EnumWindows` |
| **Desktop Control** | `focus_window`, `move_window`, `close_window` | Mutating (Approve) | GNOME Shell DBus / Win32 `SetForegroundWindow`, `MoveWindow` |
| **Web Access** | `web_search`, `fetch_webpage` | Network (Configurable) | Search API (Tavily/Brave/SearXNG) + `HttpClient` HTML-to-Markdown extractor |
| **File Reading** | `read_file`, `list_directory`, `search_files` | Read-Only (Auto-Allow) | Sandboxed to workspace by default (user can approve outside paths) |
| **File Writing** | `write_file`, `patch_file`, `delete_file` | Mutating (Approve) | Atomic write with inline diff preview before approval |
| **System / Shell** | `run_shell_command` | High-Risk (Always Approve) | `/bin/bash -c` (Linux) / `pwsh` or `cmd.exe` (Windows) with timeout & output cap |
| **Vision / Screen** | `capture_screen` | Read-Only (Approve) | `xdg-desktop-portal` / PipeWire (Linux) & Win32/WGC (Windows) |

---

## 6. Agent Execution & Approved Action Pipeline

```mermaid
sequenceDiagram
    actor User
    participant UI as Avalonia UI
    participant Orch as Assistant Orchestrator
    participant LLM as ILLMProvider (Local or Cloud)
    participant Tool as Tool Executor (Web/Files/OS/Shell)
    participant Rec as JSONL Dataset Recorder

    User->>UI: Prompt (e.g., "Search docs for X, save summary to notes.md, tile editor")
    UI->>Orch: SubmitPromptAsync(prompt)
    loop Agent Step Loop (max configurable turns)
        Orch->>LLM: Send Messages + Tool Schemas
        LLM-->>Orch: Proposed Tool Call(s)
        alt Read-Only / Auto-Approved Tool
            Orch->>Tool: ExecuteAsync(call)
            Tool-->>Orch: Tool Result
        else Mutating / High-Risk Tool
            Orch->>UI: Display Inline Approval Bar (Command / Diff / Target)
            User->>UI: Approve or Reject
            opt Approved
                Orch->>Tool: ExecuteAsync(call)
                Tool-->>Orch: Tool Result
                opt "Record Approved Actions" ON
                    Orch->>Rec: Sanitize & Append to dataset.jsonl
                end
            end
        end
    end
    Orch-->>UI: Final Assistant Response + Elapsed Time
```

---

## 7. Security, Privacy & Permission Policies

Because Green Man v2 can access the internet, read/write files, and run commands—and may send prompts to cloud providers—security is built into the core orchestrator:

* **Permission Profiles:**
  * **Strict (Default):** Read-only tools auto-run; all writes, window mutations, and shell commands require explicit user approval.
  * **Workspace-Auto:** Reads and edits inside the selected workspace folder auto-run; outside paths, deletes, and shell commands require approval.
* **Cloud Data Indicator:** The header status dot clearly indicates **Local** (green) vs. **Cloud** (blue) so the user always knows when data leaves their machine.
* **Encrypted API Key Storage:** Cloud API keys and search API keys are stored via OS keyring (`libsecret` on Linux, DPAPI/Credential Manager on Windows)—never in plain-text JSON.
* **Secret & PII Redaction:** `PiiScrubber` runs before saving records to `dataset.jsonl` and before displaying or logging shell environments.

---

## 8. Packaging & Deployment

```bash
# Linux self-contained single-file publish
dotnet publish src/GreenMan.Desktop -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true

# Windows self-contained single-file publish
dotnet publish src/GreenMan.Desktop -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```
# Green Man v2

Green Man is a Linux and Windows desktop assistant built with .NET 10 and Avalonia. It supports local Ollama models, OpenAI-compatible endpoints, document attachments, optional assistant tools, and local speech input and output.

## Requirements

- Linux or Windows with a graphical desktop.
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) to build and run from source.
- For chat, a running [Ollama](https://ollama.com/) server with a downloaded model, or access to an OpenAI-compatible endpoint. Ollama is expected at `http://127.0.0.1:11434`.
- Optional voice and assistant features have additional requirements described below. Voice models are separate downloads; Green Man does not download them automatically.

## Build and run

From the repository root:

```bash
dotnet restore GreenMan.sln
dotnet build GreenMan.sln --no-restore
dotnet run --project src/GreenMan.Desktop
```

Run the automated tests with:

```bash
dotnet test GreenMan.sln
```

For local chat, install and start Ollama, download a model using `ollama pull <model-name>`, and select it in Green Man's model dropdown. For an OpenAI-compatible service, open **Settings**, enter the **Cloud API base URL** and any required **Cloud API key**, click **Save**, and select an appropriate cloud model. The current cloud model list is fixed; compatibility and model availability depend on the endpoint.

## Using the application

- Enter a prompt and press **Enter** to send; **Shift+Enter** adds a newline. **Stop** cancels a running request.
- Use **Workspace...** to choose a folder and **Attach files...** to add documents or images. Supported attachments include common text/code files, PDF, DOCX, PNG, JPEG, and WebP, up to 20 MiB each. Images require a vision-capable model. On Linux's Avalonia X11 backend, including XWayland, external file-manager drag-and-drop is unavailable; use **Attach files...** instead.
- **Chat** sends messages to the selected model. **Assistant** can also request file, shell, web, window, and screen-capture tools. Tool use depends on model support.
- **Strict** permissions require approval for changes; **Workspace-Auto** also allows edits within the selected workspace without approval. Shell commands, deletes, web requests, window changes, and outside-workspace access require approval. Review each request before approving it.
- The status bar shows elapsed time, token speed when available, and available system telemetry.

### Holographic avatar

Click **Avatar** to open the green plasma face in a separate window. Move or resize it with the normal window controls; close it independently and click **Avatar** to reopen it. The window requests always-on-top without taking focus when opened. Window managers may ignore that request, and it cannot override secure desktops or exclusive full-screen applications.

The face reflects listening, thinking, and speaking states. Piper speech on Linux provides approximate mouth movement from the generated audio; Windows System.Speech uses viseme events. Linux's default `espeak-ng` voice has no synchronized mouth animation. The window shows when lip sync is unavailable or approximate.

An OpenGL-capable graphical desktop is required. The background is opaque and dark, not transparent. Select **Reduced effects** in the avatar window if rendering is slow; close and reopen the window to retry after an OpenGL error. Rendering and window stacking depend on the graphics driver and desktop compositor; native Windows, X11, and Wayland behavior has not been verified in this development environment.

### Python dependencies in a workspace

Green Man itself is a .NET application; Python is only needed when a workspace project requires it. On modern Ubuntu, the system Python may be externally managed (PEP 668). Do not use `sudo pip`, `sudo python3 -m pip`, or `--break-system-packages` for project dependencies.

If virtual-environment support is missing, install `python3-venv` using the system package manager; on Ubuntu this can be done with `sudo apt install python3-venv`. `python3-pip` is optional for the system interpreter; the virtual environment normally has its own pip. System package installation requires appropriate privileges and user approval.

From the Python project directory containing `requirements.txt`:

```bash
python3 -m venv .venv
./.venv/bin/python -m pip --version
./.venv/bin/python -m pip install -r requirements.txt
```

Use `./.venv/bin/python` to run the project, or activate the environment with `source .venv/bin/activate` in an interactive shell. Each Assistant shell-tool call starts a new process, so activation and directory changes do not persist between calls; use the environment's Python path and the appropriate working directory for each call. Assistant mode receives this guidance, but models may not follow it; review shell commands before approving them.

### GPU monitoring

In **Settings → GPU to monitor**, choose a GPU or **Automatic**, then click **Save**. Use **Refresh GPUs** after connecting or disconnecting hardware. Hover over the status-bar telemetry to see the monitored GPU; `--` means a metric is unavailable.

On Linux, Automatic prefers the first detected AMD GPU, then the first other GPU. Devices are identified by PCI address when available; if a saved address disappears, the selection remains unavailable until reconnected or reselected. A PCI address identifies a slot and may be reused by different hardware. Devices without a PCI address use their DRM card number, which can change or be reused. On Windows, the picker currently lists NVIDIA GPUs detected by `nvidia-smi`; AMD and Intel enumeration is not implemented. Hardware or drivers may not expose utilization or temperature.

**This setting changes monitoring only, not inference.** Ollama and `llama-server` run separately and choose their own compute devices. Configure their GPU selection when starting or configuring those backends; for example, a compatible `llama-server` can use its `--device` option. Device names such as `Vulkan1` are backend-specific and may differ between systems.

### Optional assistant dependencies

- **Web search:** configure a Brave Search API key in **Settings → Search API key**. Search queries are sent to Brave.
- **Linux file tools:** Linux 5.6 or newer with `openat2` support and mounted `/proc` are required.
- **Linux window management:** install the GNOME Shell bridge separately; it supports GNOME Shell 45–51. Setup instructions and security considerations are in the [implementation plan](green_man_v2_implementation_plan.md#gnome-window-bridge-setup). It is not required for screenshots.
- **Linux screen capture:** a working desktop screenshot portal is required. The portal may display its own permission dialog.

## Voice setup

### Microphone and transcription

Microphone transcription needs **both** the `whisper-cli` executable **and** a compatible whisper.cpp GGML model. They are separate files; configuring the executable alone is not enough.

1. Install or build [whisper.cpp](https://github.com/ggml-org/whisper.cpp) and make `whisper-cli` available on `PATH`, or note its full executable path.
2. Download a compatible model, for example `ggml-base.en.bin` for English, from the [whisper.cpp model collection](https://huggingface.co/ggerganov/whisper.cpp/tree/main). A multilingual model such as `ggml-base.bin` is available for other languages.
3. Store the model anywhere the application can read it. For example, on Linux:

   ```bash
   mkdir -p "$HOME/.local/share/GreenManV2/models"
   ```

   Place the downloaded file there. On Windows, a similar location is `C:\Users\<username>\AppData\Local\GreenManV2\models\`.
4. Open **Settings**. Set **whisper-cli executable** to `whisper-cli` if it is on `PATH`, or to its full path. Set **Whisper GGML model** to the full path of the downloaded `.bin` file, then click **Save**. Use an absolute path, not `~` or `%LOCALAPPDATA%`.
5. On Linux, install `arecord` (provided by `alsa-utils` on Ubuntu) and configure an ALSA input device. On Windows, recording uses NAudio and a working microphone.

Click **Mic** to record, then **Stop mic** to transcribe. Recording stops automatically after 60 seconds. While transcription is running, the button cancels it. The recognized text is inserted into the prompt; it is not sent until you submit the prompt.

If you see **“Configure an existing whisper.cpp GGML model in Settings”**, check the *model* field separately from the executable field and confirm that the `.bin` file exists and is readable.

### Speech output

- On Linux, install `espeak-ng` for the default voice. To use Piper, install `piper` and `aplay` on `PATH` and obtain a Piper `.onnx` voice model with its matching `.onnx.json` configuration beside it.
- In **Settings → Piper voice**, select a discovered local voice, use **Browse...**, or enter the model path. **Refresh voices** updates the list. Green Man searches the current directory, the configured model's directory, and `~/.local/share/piper/voices` (or `$XDG_DATA_HOME/piper/voices`) and its subdirectories. Select **System default** to return to `espeak-ng`.
- On Windows, speech output uses installed Windows System.Speech voices; the Piper setting applies to Linux.
- Use **Speak** on an assistant response, or enable **Auto-Speak assistant replies** in Settings.

Check audio prerequisites without recording or playing sound:

```bash
dotnet run --project src/GreenMan.Desktop -- --check-audio
```

This checks configured tools and files, not whether audio devices work. Linux recording, playback, and transcription orchestration have automated tests with simulated tools; real audio devices and Windows audio have not been runtime-tested in the documented development environment.

## Privacy and local data

- Prompts, attachments, and approved tool results are sent to the selected model. Cloud endpoints receive this content remotely. Screenshots require approval and can contain sensitive information; they cannot be redacted before being sent to the selected model.
- Microphone transcription runs locally. Temporary audio and transcripts are removed after normal completion, failure, or cancellation; a crash or forced termination may leave temporary files behind. Speech output can be heard by others nearby.
- The optional **Record** checkbox saves approved actions to `dataset.jsonl` in Green Man's local application data directory. Redaction is best-effort and may miss sensitive information.
- Settings are stored in the user's local application data directory under `GreenManV2`. API keys use `secret-tool`/libsecret on Linux or DPAPI on Windows. If secure storage is unavailable or fails, keys may fall back to memory and not persist across restarts.

## Further documentation

- [Implementation plan](green_man_v2_implementation_plan.md): feature details, platform limitations, and verification.
- [Architecture](green_man_v2_architecture.md): architectural blueprint and design goals; some sections describe planned rather than current behavior.

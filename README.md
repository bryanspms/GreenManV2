# Green Man v2

Green Man is a Linux and Windows desktop assistant built with .NET 10 and Avalonia. It supports local Ollama models, OpenAI-compatible endpoints, document attachments, optional assistant tools, local speech input and output, and camera vision. The Windows build compiles but has not been runtime-tested on Windows.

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

For local chat, install and start Ollama, download a model using `ollama pull <model-name>`, and select it in Green Man's model dropdown. For an OpenAI-compatible service, open **Settings**, enter the **Cloud API base URL** and any required **Cloud API key**, click **Save**, and select an appropriate cloud model. The current cloud model list is fixed; compatibility and model availability depend on the endpoint. To use a local `llama-server`, enter its address as the **Cloud API base URL**; Green Man then labels it **Cloud**.

## Using the application

- Enter a prompt and press **Enter** to send; **Shift+Enter** adds a newline. **Stop** cancels a running request.
- The prompt checks spelling offline using American English. Right-click a marked word for suggestions; the context-menu key also offers suggestions at the caret.
- Use **Workspace...** to choose a folder and **Attach files...** to add documents or images. Supported attachments include common text/code files, PDF, DOCX, PNG, JPEG, and WebP, up to 20 MiB each. Images require a vision-capable model. On Linux's Avalonia X11 backend, including XWayland, external file-manager drag-and-drop is unavailable; use **Attach files...** instead.
- **Chat** sends messages to the selected model. **Assistant** can also request file, shell, web, window, screen-capture, and camera tools. Tool use depends on model support. **Autopilot** has the same tools but runs every action without asking, in any permission profile; each approved action is listed in the chat. The button for the current mode is green.
- In Autopilot, the model can run shell commands, delete files, capture the screen and turn on the camera on its own. Text it reads from web pages or files can steer it, so use it only for tasks and content you trust. **Stop** cancels the request, and switching to another mode brings the prompts back for its remaining actions. With hands-free voice input on, anything the microphone hears can be sent as a prompt.
- In Assistant mode, **Strict** permissions require approval for changes; **Workspace-Auto** also allows edits within the selected workspace without approval. Shell commands, deletes, web requests, window changes, screen captures, and outside-workspace access require approval. Review each request before approving it.
- The status bar shows elapsed time, token speed when available, and available system telemetry.

### Conversation history and context

Green Man restores saved conversation text on startup, scrolls to the latest message, and includes the newest complete turns in later requests, including requests to cloud models. In **Settings**, adjust the conversation text budget (UTF-8 bytes, default 65,536). If older turns do not fit, the app reports how many messages were omitted; it never cuts a turn in half. If the current prompt and text attachments exceed the budget, increase it or shorten them.

The budget measures conversation text, not model tokens. It excludes images, system instructions, tool calls and results, and space for the reply. Model limits vary; a provider may still truncate or reject a request. Configure the model backend's context window separately when appropriate.

Use **Settings → Clear history...** and confirm to delete saved conversation history and start a new conversation. Other open instances retain their own in-memory conversations until closed.

### Persistent memories

Use `/remember <fact>` to save a fact, `/memories` to list saved facts, and `/forget <number or keyword>` to remove one listed number or all facts containing a case-insensitive keyword. Numbers are positions in the current list and can change after deletion. Slash commands must start at the first character; unknown commands are handled locally too. Attachments remain attached when a command is run.

Type `/` in the prompt to see commands. Choose one with the mouse or arrow keys and Enter; `/forget` also shows matching saved memories. Choosing a memory fills the command without deleting it until you send it. Escape dismisses the suggestions. If the selected memory moves or changes before the command is sent, select it again.

Memories survive restarts and are included in the system context for each chat or assistant request, including requests to cloud providers. They are separate from the conversation text budget and do not guarantee that a model will retain or follow them. The file `memories.json` is unencrypted in Green Man's local application data directory; on Linux newly created files are accessible only to the current user, while Windows access follows the directory permissions. Do not save secrets or sensitive information there.

Clearing conversation history does not remove memories. Conversely, forgetting a memory does not remove any copies already present in conversation history or sent to a provider; use **Settings → Clear history...** to delete the local conversation history.

### Holographic avatar

Click **Avatar** to open the green wireframe-like plasma face in a separate window. Move or resize it with the normal window controls; close it independently and click **Avatar** to reopen it. The window requests always-on-top without taking focus when opened. Window managers may ignore that request, and it cannot override secure desktops or exclusive full-screen applications.

The face reflects listening, thinking, and speaking states. Piper speech on Linux provides approximate mouth movement from the generated audio; Windows System.Speech uses viseme events. Linux's default `espeak-ng` voice has no synchronized mouth animation. The window shows when lip sync is unavailable or approximate. While he is speaking, the head zooms in slightly, then eases back when he stops.

The pupils glow yellow while waiting for the first model output, including a tool call, and return to normal afterward. This is an approximation of loading: it can also include network delays, queueing, or prompt processing, even when the model is already loaded.

While the assistant is thinking, the avatar's pupils look up and to the left and dart back and forth at random, and his eyebrows move at random: one is raised and held for a moment, or he scrunches one or both. They return to normal when he starts speaking; with auto-speak off, they return when the answer text appears.

While speech plays, the avatar window shows subtitles with the current word highlighted. Windows uses speech-engine word events; Linux estimates word timing and labels it approximate, so highlighting can drift from the audio. Subtitles use the same cleaned text sent to the voice and disappear when playback stops.

After 60 seconds idle, the avatar turns away and its head becomes swirling green plasma. Mouse activity over either Green Man window or avatar activity wakes it. Adjust the delay in **Settings → Avatar idle delay**; mouse activity outside Green Man is not monitored.

Move the mouse over the avatar window to reveal **Voice speed**, then select 50%–200% of the normal rate. The selection is saved automatically and applies to the next spoken response, not speech already playing. Windows speech rates are approximate and depend on the voice.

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

CPU usage is the load since the previous reading. On Linux, the temperature comes from the CPU's own sensor (`coretemp`, `k10temp`, `zenpower`, or an x86 package or CPU thermal zone) and shows `--` if none is found. CPU temperature is not read on Windows.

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
6. In **Settings → Microphone**, choose the microphone Green Man listens to, or **System default**, then click **Save**. Use **Refresh devices** after connecting or disconnecting hardware. A saved microphone that is missing is not replaced with another one.

On Linux, microphones are listed from PipeWire (`pw-dump` and the PipeWire ALSA plugin), falling back to ALSA hardware devices from `arecord -l`. On Windows, microphones are identified by name, so identical models are told apart only by their order.

Click **Mic** to record, then **Stop mic** to transcribe. While recording, the button is red and the avatar's eyes glow bright red; both return to normal when recording stops. Recording stops automatically after 60 seconds. While transcription is running, the button cancels it. The recognized text is inserted into the prompt; it is not sent until you submit the prompt.

If you see **“Configure an existing whisper.cpp GGML model in Settings”**, check the *model* field separately from the executable field and confirm that the `.bin` file exists and is readable.

### Video camera

Green Man can send the selected model a still picture from your camera. This needs a model that accepts images. Choose the camera in **Settings → Video camera**, then click **Save**. On Linux, capture needs `gst-launch-1.0` with the V4L2 and JPEG plugins (`sudo apt install gstreamer1.0-tools gstreamer1.0-plugins-base gstreamer1.0-plugins-good` on Ubuntu); Windows uses DirectShow.

The camera turns on when you:

- Click **Video**. This also starts hands-free voice input, if transcription is configured (see above): speak, and each sentence is sent when you pause, then Green Man listens again. Anything in the room that is loud enough can be sent. Click **Stop mic** to stop listening and keep the video.
- Send a short request about your surroundings without attachments, such as "what am I holding?", "describe what you see", or "look at this". Only a few English phrasings are recognized.
- Approve the assistant's `capture_camera_frame` tool in **Assistant** mode. No approval is asked while video is already on.

While video is on, a preview window is open, the **Video** button is red, the avatar's pupils are red, and **a current picture is attached to every message you send**, including to cloud models. The camera stays on until you click **Video** again or close the preview. Pictures are scaled to at most 1024 pixels wide, are not saved in conversation history, and are not sent again with later messages. If the selected camera is missing or in use, Green Man reports it and does not substitute another camera.

Linux capture has been tested with MJPEG USB webcams. Windows camera capture has not been runtime-tested.

### Speech output

- On Linux, install `espeak-ng` for the default voice. To use Piper, install `piper` and `aplay` on `PATH` and obtain a Piper `.onnx` voice model with its matching `.onnx.json` configuration beside it.
- In **Settings → Piper voice**, select a discovered local voice, use **Browse...**, or enter the model path. **Refresh voices** updates the list. Green Man searches the current directory, the configured model's directory, and `~/.local/share/piper/voices` (or `$XDG_DATA_HOME/piper/voices`) and its subdirectories. Select **System default** to return to `espeak-ng`.
- On Windows, speech output uses installed Windows System.Speech voices; the Piper setting applies to Linux.
- Use **Speak** on an assistant response, or enable **Auto-Speak assistant replies** in Settings.
- Speech omits common Markdown formatting and emoji; the displayed response and conversation history are unchanged.

Check audio prerequisites without recording or playing sound:

```bash
dotnet run --project src/GreenMan.Desktop -- --check-audio
```

This checks configured tools and files, not whether audio devices work. Linux recording, playback, and transcription orchestration have automated tests with simulated tools; real audio devices and Windows audio have not been runtime-tested in the documented development environment.

## Privacy and local data

- Prompts, attachments, and approved tool results are sent to the selected model. Cloud endpoints receive this content remotely. Screenshots require approval and can contain sensitive information; they cannot be redacted before being sent to the selected model.
- Microphone transcription runs locally. With video on, transcribed sentences are sent to the selected model without waiting for you to submit them, together with a camera picture. Temporary audio and transcripts are removed after normal completion, failure, or cancellation; a crash or forced termination may leave temporary files behind. Speech output can be heard by others nearby.
- The optional **Record** checkbox saves approved actions to `dataset.jsonl` in Green Man's local application data directory. Redaction is best-effort and may miss sensitive information.
- Conversation messages and text document excerpts are automatically stored unencrypted in `conversation.jsonl` under the local application data directory and may be sent to cloud providers. Images, tool results, and thinking segments are not saved. On Linux, newly created history files are accessible only to the current user; on Windows, access follows the directory's permissions. Clearing history does not delete the separate action dataset.
- Settings are stored in the user's local application data directory under `GreenManV2`. API keys use `secret-tool`/libsecret on Linux or DPAPI on Windows. If secure storage is unavailable or fails, keys may fall back to memory and not persist across restarts.

---

## <span style="color: #2f6b3f;">Contributing</span>

Contributions are welcome. Please open a pull request with a clear explanation of the change and its purpose.

---

## <span style="color: #2f6b3f;">Help Me Help You</span>

Green Man is independently built and maintained, and developing it takes time—especially testing desktop integrations and keeping it reliable across Linux setups. Your support helps me continue improving the project, fixing issues, and keeping it free and local-first. If Green Man is useful to you, a contribution is greatly appreciated.


<a href="https://www.buymeacoffee.com/bryanspms" target="_blank">
  <img src= "BuyMeAcoffee-qrCode.png" alt="Buy Me A Coffee" width="180">
</a>
&nbsp;&nbsp;
<a href="https://www.buymeacoffee.com/bryanspms" target="_blank">
  <img src= "BuyMeAcoffee.gif" alt="Buy Me A Coffee" width="180">
</a>

---

## Further documentation

- [Architecture](green_man_v2_architecture.md): how the application is built, with diagrams.
- [Implementation plan](green_man_v2_implementation_plan.md): feature details, platform limitations, and verification.
- [Holographic avatar](green_man_v2_3d_hologram_avatar_plan.md) and [renderer notes](src/GreenMan.Desktop/Rendering/README.md).
- [Camera and vision specification](camera_vision_integration_spec.md), with implementation notes.
- [GPU selection](gpu_selection_implementation_guide.md).
- [Persistent memory](persistent_slash_command_memory_guide.md).

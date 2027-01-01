# Green Man v2 — Green Plasma Holographic Avatar Plan

**Version:** 1.1.0-draft

**Companion Documents:** [Architecture](green_man_v2_architecture.md), [Implementation Plan](green_man_v2_implementation_plan.md)

**Target Stack:** C#, .NET 10, Avalonia UI (`OpenGlControlBase`), `Silk.NET.OpenGL`, `SharpGLTF.Core`  
**Target Platforms:** Linux (Ubuntu / X11 & Wayland), Windows (10/11)

---

## Implementation status

The application now provides an independent, resizable avatar window with a topmost request, a reduced-effects option, and visible graphics errors. The face is original procedural ray-marched geometry with a surface-following wire grid and subtle plasma, not an authored GLB or ARKit morph-target model. It uses Avalonia's existing OpenGL bindings; Silk.NET, SharpGLTF, external assets, transparent compositing, and post-process bloom are not required or implemented. The window uses an opaque dark background.

The avatar follows assistant activity. Linux Piper playback provides an RMS-based mouth envelope timed from `aplay` process start; audio-server and device latency are not compensated. Windows System.Speech supplies visemes when available. Linux `espeak-ng` and unsupported WAV files explicitly fall back to speaking without synchronized mouth movement. No microphone or system audio is captured for animation.

The avatar window also shows the spoken text in short subtitle segments. Windows highlights words from System.Speech progress events; Linux estimates word timing from the Piper WAV duration or the default espeak-ng speaking rate. Linux highlights are labeled approximate and may drift, especially with pauses or audio-device latency.

Headless tests cover window properties, speech state and signal handling; offscreen OpenGL and shader validation exercise the renderer. These do not verify native window stacking, graphics-driver performance, audible synchronization, or Windows speech: those require testing on the target desktop. Always-on-top is a request and may be ignored by the compositor or superseded by secure or exclusive full-screen windows.

The sections below retain the original proposed architecture and milestones as design context; where they mention a GLB, dependencies, transparent output, or planned verification, the implementation and limitations above take precedence.

---

## 1. Overview & Goals

This plan adds a **live 3D holographic face made of green fire-like plasma** in its own resizable window, separate from the main chat window. The avatar has lip-sync driven by TTS audio where available and subtle animations reflecting the assistant's state (`Idle`, `Listening`, `Thinking`, `Speaking`).

The face should read as flowing, luminous emerald and lime plasma rather than a static green wireframe or photorealistic skin. Animated flame-like wisps, flicker, and glow should preserve recognizable facial features. A wireframe may provide underlying structure, but is not the final appearance. Mouth movement may be approximate; visual effects should have a reduced-cost fallback for less capable hardware.

The avatar window should remain above ordinary application windows without repeatedly stealing focus. Request always-on-top behavior, but do not promise it over secure desktops, exclusive full-screen applications, or on compositors that do not honor the request.

**Review findings before implementation:** The current `ITextToSpeechService` exposes only `SpeakAsync`, not PCM frames, timestamps, or visemes. Linux speech is played by external `espeak-ng` or Piper/`aplay` processes, and Windows speech uses `System.Speech` directly. Audio-driven animation therefore requires explicit playback integration, not just attaching an analyzer. The existing shader example below produces scanlines, not fire or plasma; the plasma effect and its performance must be implemented and validated separately. No avatar asset or avatar window currently exists in the project.

---

## 2. Architecture Diagram

```mermaid
flowchart TB
    subgraph Core["GreenMan.Core"]
        State["AvatarState\n(Idle / Listening / Thinking / Speaking)"]
        Frame["AvatarLipSyncFrame\n(JawOpen, MouthFunnel, Energy)"]
        Audio["AudioEnvelopeAnalyzer\n(RMS + Freq Bands from TTS PCM)"]
    end

    subgraph Desktop["GreenMan.Desktop (Avalonia UI)"]
        Window["AvatarWindow\n(resizable, topmost request)"]
        Loader["GlbHeadLoader\n(SharpGLTF.Core)"]
        Asset["greenman_head.glb\n(ARKit Blendshapes)"]
        Ctrl["HologramAvatarControl\n(OpenGlControlBase + Silk.NET.OpenGL)"]
        Shaders["GLSL Shaders\n(green plasma + glow)"]
    end

    Audio --> Frame
    Asset --> Loader --> Ctrl
    Window --> Ctrl
    State --> Ctrl
    Frame --> Ctrl
    Shaders --> Ctrl
```

---

## 3. Repository Additions

```text
GreenManV2/
├── green_man_v2_3d_hologram_avatar_plan.md
└── src/
    ├── GreenMan.Core/
    │   ├── Models/
    │   │   ├── AvatarState.cs
    │   │   └── AvatarLipSyncFrame.cs
    │   └── Audio/
    │       └── AudioEnvelopeAnalyzer.cs
    └── GreenMan.Desktop/
        ├── AvatarWindow.axaml
        ├── AvatarWindow.axaml.cs
        ├── Assets/
        │   └── Models/
        │       └── greenman_head.glb
        ├── Controls/
        │   └── HologramAvatarControl.cs
        └── Rendering/
            ├── GlbHeadLoader.cs
            └── Shaders/
                ├── hologram.vert
                └── hologram.frag
```

### NuGet Dependencies (`src/GreenMan.Desktop/GreenMan.Desktop.csproj`)
* **`Silk.NET.OpenGL`** — Cross-platform OpenGL bindings compatible with Avalonia's `OpenGlControlBase`.
* **`SharpGLTF.Core`** — Pure C# `.glb` / glTF 2.0 loader for reading vertex positions, indices, and morph target deltas without native Assimp binaries.

```bash
dotnet add src/GreenMan.Desktop package Silk.NET.OpenGL
dotnet add src/GreenMan.Desktop package SharpGLTF.Core
```

---

## 4. Phase 1: Acquire & Prepare the 3D Asset (`greenman_head.glb`)

1. Obtain a low-to-mid-poly 3D head mesh in **`.glb` (binary glTF)** format containing standard **ARKit blendshape** morph targets:
   * `jawOpen`
   * `mouthFunnel`
   * `mouthClose` (optional)
   * `eyeBlinkLeft`, `eyeBlinkRight` (optional for idle blinking)
   * Confirm the asset license permits the project's intended use and distribution, and record attribution if required.
2. Recommended triangle budget: **1,500 – 4,000 triangles** (dense enough for recognizable facial contours, sparse enough to look like a crisp sci-fi wireframe).
3. In Blender (optional cleanup):
   * Decimate if polygon count is too dense.
   * Ensure **Shape Keys / Morph Targets** are included on export.
   * Center the mesh origin at the head/neck pivot so yaw/pitch rotation looks natural.
4. Save the asset to `src/GreenMan.Desktop/Assets/Models/greenman_head.glb` and include it in `GreenMan.Desktop.csproj` as an `AvaloniaResource` or copied content file.

---

## 5. Phase 2: Core State & Lip-Sync Models (`GreenMan.Core`)

```csharp
namespace GreenMan.Core.Models;

public enum AvatarState
{
    Idle,
    Listening,
    Thinking,
    Speaking
}

public readonly record struct AvatarLipSyncFrame(
    float JawOpen,
    float MouthFunnel,
    float Energy);
```

* **`JawOpen`** (`0.0f` – `1.0f`): Primary mouth opening driven by audio loudness (RMS) or vowel energy.
* **`MouthFunnel`** (`0.0f` – `1.0f`): Secondary mouth rounding driven by high-frequency/consonant bands or viseme events.
* **`Energy`** (`0.0f` – `1.0f`): Overall brightness/scanline glow multiplier during speech.

---

## 6. Phase 3: Green Fire-Plasma Shaders

The snippets below illustrate morphing and scanlines only; they are not the finished fire-plasma renderer. Add animated procedural noise and upward-flowing, flame-like wisps, with layered emissive green/lime glow and restrained flicker. Keep the eyes, nose, mouth, and facial silhouette legible through movement. State changes should alter the intensity and motion within the green palette rather than switching to cyan or teal. Provide a simpler green rendering mode if the desired effects exceed the available GPU budget.

### `hologram.vert` (Vertex Shader — Blendshape Morphing)
```glsl
#version 330 core
layout (location = 0) in vec3 aBasePos;
layout (location = 1) in vec3 aDeltaJawOpen;
layout (location = 2) in vec3 aDeltaMouthFunnel;
layout (location = 3) in vec3 aDeltaBlink;

uniform mat4 uMvp;
uniform float uJawOpen;
uniform float uMouthFunnel;
uniform float uBlink;

out vec3 vModelPos;

void main()
{
    vec3 pos = aBasePos
             + (aDeltaJawOpen * uJawOpen)
             + (aDeltaMouthFunnel * uMouthFunnel)
             + (aDeltaBlink * uBlink);

    vModelPos = pos;
    gl_Position = uMvp * vec4(pos, 1.0);
}
```

### `hologram.frag` (Fragment Shader — Scanlines & State Glow)
```glsl
#version 330 core
in vec3 vModelPos;

uniform float uTime;
uniform float uEnergy;      // 0.0 (quiet) to 1.0 (loud speech)
uniform vec3 uBaseColor;    // e.g., green plasma (0.05, 0.9, 0.15)

out vec4 FragColor;

void main()
{
    // Moving horizontal scanlines
    float scanline = 0.78 + 0.22 * sin(vModelPos.y * 85.0 - uTime * 4.0);
    float pulse = 1.0 + (uEnergy * 0.65);
    FragColor = vec4(uBaseColor * scanline * pulse, 0.85);
}
```

---

## 7. Phase 4: Avalonia Control (`HologramAvatarControl`)

Create a separate Avalonia `AvatarWindow` hosting a `HologramAvatarControl` derived from `Avalonia.OpenGL.Controls.OpenGlControlBase`:

* Set `CanResize="True"` and request `Topmost="True"`; use normal window controls so the user can move, resize, and close it. Resizing must update the GL viewport and projection while keeping the face centered and undistorted, including on high-DPI displays.
* Provide a main-window control to show or reopen the avatar. Closing the avatar must not close Green Man. Opening it must not repeatedly force keyboard focus away from other applications.
* Window stacking and transparency are subject to the OS, window manager, and compositor. Verify on Windows, Linux X11/XWayland, and native Wayland where available; if topmost or transparency is unsupported, report the limitation and use a readable opaque background rather than claiming success.
* Treat OpenGL 3.3 support as a prerequisite to validate on each target; handle unavailable contexts or shader compilation errors visibly without crashing the main application.

1. **`OnOpenGlInit(GlInterface gl)`**
   * Initialize `Silk.NET.OpenGL.GL.GetApi(gl.GetProcAddress)`.
   * Load `greenman_head.glb` via `GlbHeadLoader` (`SharpGLTF.Core`).
   * Convert triangle indices into unique edge line pairs for clean `GL_LINES` wireframe rendering.
   * Upload base vertex positions and blendshape delta arrays into VBOs/VAOs.
   * Compile and link `hologram.vert` and `hologram.frag`.
   * Configure blending and any glow passes for the supported framebuffer; verify that the plasma remains legible against light and dark backgrounds.
2. **`OnOpenGlRender(GlInterface gl, int fb)`**
   * Use a transparent background where supported, with an opaque fallback where transparency is unavailable.
   * Smoothly interpolate current blendshape weights (`Lerp`) toward the latest `AvatarLipSyncFrame` so the jaw moves fluidly without jitter.
   * Apply subtle idle breathing (sine-wave vertical drift), optional mouse-cursor yaw/pitch tracking, and periodic eye blinks every 3–6 seconds.
   * Draw the face structure and animated green plasma/glow layers; a bare `GL_LINES` wireframe alone does not meet the visual goal.
   * Request new frames while visible. Target smooth animation, reducing or pausing work when hidden; 60 FPS is a target, not a portability guarantee.
3. **`OnOpenGlDeinit(GlInterface gl)`**
   * Dispose GPU resources cleanly, including when the window closes or its context is recreated.

---

## 8. Phase 5: Audio Lip-Sync & Assistant State Integration

### Real-Time Lip-Sync Progression
1. **MVP — Audio Envelope:**
   * Extend the current speech/playback abstraction to expose appropriately timed PCM frames or playback-position events without capturing unrelated system or microphone audio. Piper currently generates a WAV and plays it through `aplay`; `espeak-ng` and Windows System.Speech need their own supported playback integrations.
   * Compute the RMS amplitude every ~16–30 ms from the audio actually being played, then map smoothed RMS → `JawOpen` and `Energy`. Preserve existing cancellation and temporary-file cleanup.
   * For a backend that cannot provide a reliable audio signal, show the speaking state without claiming synchronized lip movement.
2. **Upgraded — Frequency-Band / Viseme Mapping:**
   * Experiment with low/mid and high-frequency energy as an approximate animation heuristic, or use timed viseme events when a selected TTS backend actually provides them. Frequency bands alone cannot reliably identify phonemes.

### Visual State Table

| `AvatarState` | Color Tint | Scanline Speed | Motion |
| :--- | :--- | :--- | :--- |
| **`Idle`** | Soft emerald plasma | Slow | Gentle breathing float + random blink |
| **`Listening`** | Bright green plasma | Medium | Attentive slight forward tilt |
| **`Thinking`** | Pulsing deep green | Fast upward sweep | Subtle slow yaw sweep |
| **`Speaking`** | Vivid lime/emerald plasma | Audio-reactive | `JawOpen` / `MouthFunnel` + brightness pulse where audio timing is available |

---

## 9. Incremental Milestones & Verification

| Milestone | Deliverable | Verification Criteria |
| :--- | :--- | :--- |
| **M1 — Window & GL Smoke Test** | Render a spinning cube in a separate `AvatarWindow` | Window is independently resizable and requests topmost; test stacking and transparency on supported desktop environments and document limitations |
| **M2 — Green Plasma Head** | Load `greenman_head.glb` and implement animated plasma/glow | Recognizable centered face with green fire-like movement; remains legible and undistorted during resize; reduced-cost fallback works |
| **M3 — Morph Test** | Add a temporary UI slider bound to `uJawOpen` (`0.0` → `1.0`) | Dragging slider smoothly opens/closes the mouth |
| **M4 — Live TTS Sync** | Connect supported TTS playback signals to `AudioEnvelopeAnalyzer` | For each supported backend, mouth follows audible speech and settles during pauses; unsupported backends use an explicit non-synced fallback |
| **M5 — Window Lifecycle** | Add show/reopen behavior and resource cleanup | Closing the avatar leaves chat running; reopening works; GPU resources are released; no repeated focus stealing |
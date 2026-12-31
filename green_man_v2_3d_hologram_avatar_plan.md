# Green Man v2 — 3D Holographic Wireframe Avatar Plan

**Version:** 1.0.0-draft  
**Companion Documents:** `Architecture.md`, `Implementation.md`  
**Target Stack:** C#, .NET 10, Avalonia UI (`OpenGlControlBase`), `Silk.NET.OpenGL`, `SharpGLTF.Core`  
**Target Platforms:** Linux (Ubuntu / X11 & Wayland), Windows (10/11)

---

## 1. Overview & Goals

This plan adds a **live 3D holographic wireframe head** directly inside `GreenMan.Desktop` with real-time lip-sync driven by TTS audio and subtle animations reflecting the assistant's state (`Idle`, `Listening`, `Thinking`, `Speaking`).

Because the avatar uses a glowing, translucent wireframe aesthetic rather than photorealistic skin, slight approximations in mouth movement feel natural and stylized while keeping GPU/CPU overhead minimal on both Linux and Windows.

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
        Loader["GlbHeadLoader\n(SharpGLTF.Core)"]
        Asset["greenman_head.glb\n(ARKit Blendshapes)"]
        Ctrl["HologramAvatarControl\n(OpenGlControlBase + Silk.NET.OpenGL)"]
        Shaders["GLSL Shaders\n(hologram.vert / hologram.frag)"]
    end

    Audio --> Frame
    Asset --> Loader --> Ctrl
    State --> Ctrl
    Frame --> Ctrl
    Shaders --> Ctrl
```

---

## 3. Repository Additions

```text
GreenManV2/
├── HologramAvatarPlan.md
└── src/
    ├── GreenMan.Core/
    │   ├── Models/
    │   │   ├── AvatarState.cs
    │   │   └── AvatarLipSyncFrame.cs
    │   └── Audio/
    │       └── AudioEnvelopeAnalyzer.cs
    └── GreenMan.Desktop/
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

## 6. Phase 3: GLSL Wireframe Shaders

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

out vec3 vWorldPos;

void main()
{
    vec3 pos = aBasePos
             + (aDeltaJawOpen * uJawOpen)
             + (aDeltaMouthFunnel * uMouthFunnel)
             + (aDeltaBlink * uBlink);

    vWorldPos = pos;
    gl_Position = uMvp * vec4(pos, 1.0);
}
```

### `hologram.frag` (Fragment Shader — Scanlines & State Glow)
```glsl
#version 330 core
in vec3 vWorldPos;

uniform float uTime;
uniform float uEnergy;      // 0.0 (quiet) to 1.0 (loud speech)
uniform vec3 uBaseColor;    // e.g., Emerald green (0.0, 1.0, 0.55)

out vec4 FragColor;

void main()
{
    // Moving horizontal scanlines
    float scanline = 0.78 + 0.22 * sin(vWorldPos.y * 85.0 - uTime * 4.0);
    float pulse = 1.0 + (uEnergy * 0.65);
    FragColor = vec4(uBaseColor * scanline * pulse, 0.85);
}
```

---

## 7. Phase 4: Avalonia Control (`HologramAvatarControl`)

Subclass `Avalonia.OpenGL.Controls.OpenGlControlBase` to render directly inside `MainWindow.axaml`:

1. **`OnOpenGlInit(GlInterface gl)`**
   * Initialize `Silk.NET.OpenGL.GL.GetApi(gl.GetProcAddress)`.
   * Load `greenman_head.glb` via `GlbHeadLoader` (`SharpGLTF.Core`).
   * Convert triangle indices into unique edge line pairs for clean `GL_LINES` wireframe rendering.
   * Upload base vertex positions and blendshape delta arrays into VBOs/VAOs.
   * Compile and link `hologram.vert` and `hologram.frag`.
   * Enable additive alpha blending (`GL_SRC_ALPHA`, `GL_ONE`).
2. **`OnOpenGlRender(GlInterface gl, int fb)`**
   * Clear with transparent alpha (`0, 0, 0, 0`) so the head floats cleanly over your Avalonia UI theme.
   * Smoothly interpolate current blendshape weights (`Lerp`) toward the latest `AvatarLipSyncFrame` so the jaw moves fluidly without jitter.
   * Apply subtle idle breathing (sine-wave vertical drift), optional mouse-cursor yaw/pitch tracking, and periodic eye blinks every 3–6 seconds.
   * Draw wireframe edges using `glDrawElements(GL_LINES, ...)`.
   * Call `RequestNextFrameRendering()` for a smooth 60 FPS animation loop.
3. **`OnOpenGlDeinit(GlInterface gl)`**
   * Dispose VBOs, VAOs, and shader programs cleanly.

---

## 8. Phase 5: Audio Lip-Sync & Assistant State Integration

### Real-Time Lip-Sync Progression
1. **MVP — Audio Envelope (Works with Any TTS):**
   * As your TTS service plays PCM audio (Piper, KokoroSharp, system TTS, or cloud TTS), `AudioEnvelopeAnalyzer` computes the RMS amplitude every ~16–30 ms.
   * Map smoothed RMS → `JawOpen` and `Energy`.
2. **Upgraded — Frequency-Band / Viseme Mapping:**
   * Split audio into low/mid bands (open vowels *AH/OH* → `JawOpen`) and higher bands (*EE/S/F* → `MouthFunnel`), or feed exact `VisemeReceived` timestamps if using a cloud TTS provider that emits them.

### Visual State Table

| `AvatarState` | Color Tint | Scanline Speed | Motion |
| :--- | :--- | :--- | :--- |
| **`Idle`** | Soft emerald green | Slow | Gentle breathing float + random blink |
| **`Listening`** | Bright cyan-green | Medium | Attentive slight forward tilt |
| **`Thinking`** | Pulsing teal-green | Fast upward sweep | Subtle slow yaw sweep |
| **`Speaking`** | Vivid emerald green | Audio-reactive | Real-time `JawOpen` / `MouthFunnel` + brightness pulse |

---

## 9. Incremental Milestones & Verification

| Milestone | Deliverable | Verification Criteria |
| :--- | :--- | :--- |
| **M1 — GL Smoke Test** | Render a spinning wireframe cube in `HologramAvatarControl` | Opens cleanly in `MainWindow.axaml` on Linux and Windows with transparent background |
| **M2 — Load Head Mesh** | Replace cube with `greenman_head.glb` + scanline shaders | Head is centered, crisp green wireframe, smooth 60 FPS idle float |
| **M3 — Morph Test** | Add a temporary UI slider bound to `uJawOpen` (`0.0` → `1.0`) | Dragging slider smoothly opens/closes the mouth |
| **M4 — Live TTS Sync** | Connect `AudioEnvelopeAnalyzer` from TTS playback stream | Mouth opens/closes in sync with speech and settles back to idle during pauses |
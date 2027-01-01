# Green Man v2 — Green Plasma Holographic Avatar

**Status:** implemented. This describes the avatar as built; it replaces the original GLB-based proposal.  
**Companion documents:** [Architecture](green_man_v2_architecture.md), [Implementation plan](green_man_v2_implementation_plan.md), [Renderer notes](src/GreenMan.Desktop/Rendering/README.md)

---

## 1. Goals

A live face made of green plasma, in its own resizable window, that reflects what the assistant is doing and moves its mouth with speech where timing is available.

---

## 2. Architecture

```mermaid
flowchart TB
    subgraph Core["GreenMan.Core"]
        Analyzer["AudioEnvelopeAnalyzer<br/>(Piper WAV)"]
        Visemes["SapiVisemeMapper<br/>(Windows)"]
        Timing["EstimatedSpeechTiming"]
        Models["AvatarState, AvatarLipSyncFrame,<br/>AvatarIdleAnimation"]
    end

    subgraph Speech["Platform speech services"]
        Linux["LinuxTextToSpeechService"]
        Win["WindowsTextToSpeechService"]
    end

    subgraph Desktop["GreenMan.Desktop"]
        VM["MainViewModel<br/>(activity state, camera state)"]
        Window["AvatarWindow<br/>(subtitles, status, reduced effects)"]
        Control["HologramAvatarControl<br/>(OpenGlControlBase)"]
        Renderer["PlasmaHeadRenderer<br/>(GLSL ray marching)"]
    end

    Analyzer --> Linux
    Visemes --> Win
    Timing --> Linux
    Linux -- lip sync and word timing --> VM
    Win -- lip sync and word timing --> VM
    Models --> Control
    VM --> Window --> Control --> Renderer
```

---

## 3. Files

```text
src/
├── GreenMan.Core/
│   ├── Models/          # AvatarState.cs (also AvatarLipSyncFrame), AvatarIdleAnimation.cs
│   └── Audio/           # AudioEnvelopeAnalyzer, SapiVisemeMapper, EstimatedSpeechTiming, LipSync
└── GreenMan.Desktop/
    ├── AvatarWindow.cs                    # Code-only window
    ├── Controls/HologramAvatarControl.cs
    └── Rendering/PlasmaHeadRenderer.cs    # Shaders are embedded strings
```

No additional NuGet packages or asset files are used. The control uses Avalonia's own OpenGL bindings.

---

## 4. Window

Open it with the **Avatar** button. It is resizable, requests always-on-top without taking focus, and can be closed and reopened independently of the main window. It shows spoken text as short subtitles, reports graphics and lip-sync limitations, and has a **Reduced effects** option. The background is opaque.

---

## 5. Rendering

The head is original procedural geometry, ray-marched from signed-distance functions, with a surface-following wire grid, plasma, soft emission and rising wisps. Animation targets 30 FPS and pauses while the window is hidden or minimized.

| State or signal | Effect |
| :--- | :--- |
| `Idle` | Gentle movement; after the idle delay (default 60 s) the head turns away into a plasma spiral |
| `Listening` (microphone recording) | Red eyes with a halo around them |
| `Thinking` | Extra head movement and pulsing; eyes look up and dart while the model ponders |
| `Speaking` | Mouth and brightness follow lip-sync frames where available |
| Waiting for first model output | Yellow pupils |
| Camera active | Red pupils |

---

## 6. Lip sync and subtitles

| Voice | Mouth movement | Word highlighting |
| :--- | :--- | :--- |
| Windows `System.Speech` | Viseme events | Speech progress events |
| Linux Piper | RMS envelope of the generated WAV, timed from `aplay` start | Estimated from WAV duration (approximate) |
| Linux `espeak-ng` | None | Estimated from speaking rate (approximate) |

Audio-server and device latency are not compensated, and unsupported WAV files fall back to speaking without mouth movement. No microphone or system audio is captured for animation.

---

## 7. Verification and limitations

Headless tests cover window properties, speech state and signal handling; offscreen OpenGL and shader validation exercise the renderer. Native window stacking, driver performance, audible synchronization and Windows speech need testing on the target desktop. Always-on-top may be ignored by the compositor.

Dropped from the original proposal: an authored GLB head with ARKit blendshapes, `Silk.NET.OpenGL`, `SharpGLTF.Core`, transparent compositing, post-process bloom and mouse-cursor head tracking.

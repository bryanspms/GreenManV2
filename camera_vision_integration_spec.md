# Camera & Vision Integration Specification

This document defines the standard behavior and architecture for adding live camera vision to the local AI assistant. It uses the industry-standard **on-demand frame grabber** pattern rather than streaming continuous 30–60 fps video into the model—giving you a responsive live preview window while keeping local `llama-server` (`mmproj`) inference fast and light on VRAM.

---

## 1. Core Principles (Standard Vision Architecture)

* **Live Preview, Snapshot Inference:** The camera preview window displays smooth live video locally (via OpenCV or the OS camera API), while the multimodal LLM only receives **single, resized JPEG snapshots** when a prompt or tool call actually asks it to look.
* **Resized Frames:** Captured frames sent to the LLM are downscaled (e.g., `640×480` to `1024×768`) and JPEG-compressed before base64 encoding to minimize prompt-processing latency and VRAM usage.
* **Single Source of Truth for Camera State:** A single boolean state (`is_video_active`) drives the camera capture loop, preview window, **Video** button color, and Avatar pupil color so the UI never gets out of sync.

---

## 2. Triggers (When the Camera Activates)

The camera session can be started in **three** ways:

1. **Manual Toggle (`Video` Button):** Clicking the **Video** button next to the **Mic** button starts/stops the camera session.
2. **User Prompt Trigger:** Saying or typing a visual request such as *"look at this"*, *"what am I holding?"*, or *"describe what you see"* automatically opens the camera (if not already active), captures a frame, and attaches it to the LLM request.
3. **Agent Tool Call:** The LLM can invoke a `capture_camera_frame()` tool whenever it needs visual confirmation to complete a task.

---

## 3. UI & Visual State Specification

| Component | Idle State (`is_video_active = false`) | Active State (`is_video_active = true`) |
| :--- | :--- | :--- |
| **`Video` Button** *(placed next to `Mic`)* | Default/normal button styling | **Red** background/indicator to signal active camera |
| **Preview Window** | Closed | Open in a **separate window** displaying the live camera feed |
| **Voice / Listening** | Standard `Mic` behavior | Listens for instructions (e.g., *"describe what you see"*) and attaches the latest frame when speaking finishes |
| **Avatar Pupils** *(if Avatar is displayed)* | Default/normal pupil color | **Red** pupils while camera is active |

### Toggle Behavior
* **1st Click on `Video`:** Opens the camera preview window, turns the `Video` button **red**, turns the Avatar's pupils **red** (if visible), and begins listening for voice instructions.
* **2nd Click on `Video` (or closing the preview window):** Stops the camera stream, releases the webcam device, closes the preview window, resets the `Video` button to normal, and restores the Avatar's pupils to normal.

---

## 4. Standard Frame-Capture & Inference Flow

1. **Start Session:** Set `is_video_active = true`, update button and Avatar pupils to red, launch the separate preview window, and buffer the latest camera frame in memory.
2. **Receive Instruction:** When the user asks a question (via voice or text) or the agent calls `capture_camera_frame()`, grab the **single latest frame** from the buffer.
3. **Preprocess Frame:**
   * Resize to a maximum width of `1024px` (preserving aspect ratio).
   * Encode as JPEG (quality `80–85`) and base64-encode it.
4. **Send to Multimodal Server (`llama-server`):**
   * Attach the image alongside the user's text using the OpenAI-compatible vision payload format:
     ```json
     {
       "role": "user",
       "content": [
         { "type": "text", "text": "Describe what you see." },
         { "type": "image_url", "image_url": { "url": "data:image/jpeg;base64,<BASE64_JPEG>" } }
       ]
     }
     ```
5. **Cleanup on Stop:** On button toggle-off, window close, or app exit, always release the camera handle cleanly so the device isn't left locked.

---

## 5. Implementation Checklist

* [x] Add **`Video`** toggle button immediately next to the **`Mic`** button.
* [x] Implement centralized `set_video_state(active: bool)` handler to sync:
  * Camera capture start/stop and device release.
  * Separate live preview window open/close (plus handling the user clicking the window's `X` button).
  * `Video` button styling (normal ↔ red).
  * Avatar pupil color (normal ↔ red when Avatar is displayed).
* [x] Buffer the latest frame in memory and attach it on voice/text turns while `is_video_active` is true.
* [x] Register `capture_camera_frame()` tool so the assistant can inspect the camera on its own when needed.
* [x] Resize/compress snapshots before sending to the multimodal model.
* [x] Ensure clean error handling if no camera is detected or if the device is already in use.

---

## 6. Implementation Notes

The specification is implemented. It differs from the text above as follows:

* **Names:** `set_video_state` is `SetVideoState(bool)` in [`MainViewModel.Video.cs`](src/GreenMan.Desktop/MainViewModel.Video.cs), and `is_video_active` is `IsVideoActive`.
* **Capture:** no OpenCV. Linux uses `gst-launch-1.0` (GStreamer); Windows uses FlashCap and SkiaSharp, and has not been runtime-tested.
* **Frames:** at most 1024 px wide, JPEG quality 82.
* **Model server:** frames go to whichever model is selected. Ollama receives them through its `images` field. The `image_url` payload shown above is used for OpenAI-compatible endpoints, which is how `llama-server` is reached (through the Cloud API Base URL setting).
* **Voice:** listening is hands-free while video is on; a sentence is sent after a pause. **Stop mic** stops listening and leaves video on.
* **Approval:** `capture_camera_frame` needs approval only when video is off.
* **Privacy:** a frame is attached to one request only and is not saved or resent.
* **Device:** the camera is chosen in Settings.

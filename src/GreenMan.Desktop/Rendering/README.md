# Plasma avatar renderer

`GreenMan.Desktop.Controls.HologramAvatarControl` is an Avalonia `OpenGlControlBase`.
It uses the existing Avalonia OpenGL bindings; no additional packages or assets are required.
Set/bind `State` (`AvatarState`) and `LipSync` (`AvatarLipSyncFrame`). Inputs are
clamped and smoothed. A zero/default lip-sync frame keeps the mouth closed even in
Speaking state; this renderer does not invent or capture audio. The Speaking state
also zooms the head in slightly. Set `LowQuality` to
reduce shader work. Rendering uses an opaque dark background.
Set `IsWaitingForModelOutput` to highlight the pupils yellow while awaiting the
first model output; this is not a direct model-loading signal.
The `Listening` state turns the eyes bright red with a halo around them.
Set `IsCameraActive` to turn the pupils red while the camera is on; it also keeps
the avatar from going idle.
Set `IsPondering` to ease the pupils up and toward screen left, where they dart
side to side at random intervals while the eyebrows move: one at a time is raised
and held briefly, and now and then one or both scrunch.

Bind `RenderError` to a visible error overlay **above** the control. Avalonia 11's
composition surface can cover the control's own fallback text after a context has
been created. A failed initialization is reported after an eight-second visible-time
watchdog because the base control does not expose context-creation failure. Remove
and re-add the control to retry. Context loss causes recreation on the next frame.
Animation is targeted at 30 FPS and rendering pauses while hidden or minimized;
visibility is polled at 2 Hz to notice restoration.

The repository has no licensed morphable GLB. Instead, the renderer uses original
procedural, ray-marched 3D signed-distance geometry with a skull, cheeks, brows,
eye sockets, eyes, nose, jaw and mouth cavity. Jaw and mouth-funnel deformation
are approximate, not ARKit blendshapes or a replacement for a quality authored
head. A surface-following wire grid, subtle plasma, soft emission and rising wisps
are shader-generated rather than a mesh; there is no post-process bloom. Actual
appearance and performance depend on the OpenGL driver
and must be validated on each target platform. OpenGL context creation, desktop GLSL
1.20/1.50 or GLES GLSL 1.00, and composition GPU interop are required.

After the configured idle delay, the head turns away before its rear surface blends
into an animated plasma spiral. Mouse activity in either application window or a
non-idle avatar state reverses the transition; mouse input outside the app is not monitored.

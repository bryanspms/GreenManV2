using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GreenMan.Core.Models;
using GreenMan.Desktop.Rendering;

namespace GreenMan.Desktop.Controls;

/// <summary>
/// A procedural, implicit 3D plasma head. Lip-sync inputs are normalized to 0..1.
/// </summary>
public sealed class HologramAvatarControl : OpenGlControlBase
{
    public static readonly StyledProperty<AvatarState> StateProperty =
        AvaloniaProperty.Register<HologramAvatarControl, AvatarState>(nameof(State));
    public static readonly StyledProperty<AvatarLipSyncFrame> LipSyncProperty =
        AvaloniaProperty.Register<HologramAvatarControl, AvatarLipSyncFrame>(nameof(LipSync));
    public static readonly StyledProperty<bool> LowQualityProperty =
        AvaloniaProperty.Register<HologramAvatarControl, bool>(nameof(LowQuality));
    public static readonly StyledProperty<int> IdleDelaySecondsProperty =
        AvaloniaProperty.Register<HologramAvatarControl, int>(nameof(IdleDelaySeconds), 60);
    public static readonly StyledProperty<bool> IsWaitingForModelOutputProperty =
        AvaloniaProperty.Register<HologramAvatarControl, bool>(nameof(IsWaitingForModelOutput));
    public static readonly StyledProperty<bool> IsPonderingProperty =
        AvaloniaProperty.Register<HologramAvatarControl, bool>(nameof(IsPondering));
    public static readonly StyledProperty<bool> IsCameraActiveProperty =
        AvaloniaProperty.Register<HologramAvatarControl, bool>(nameof(IsCameraActive));
    public static readonly DirectProperty<HologramAvatarControl, string?> RenderErrorProperty =
        AvaloniaProperty.RegisterDirect<HologramAvatarControl, string?>(nameof(RenderError), o => o.RenderError);

    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();
    private AvatarIdleAnimation _idleAnimation = new();
    private readonly ThinkingExpression _thinking = new(Random.Shared);
    private PlasmaHeadRenderer? _renderer;
    private string? _renderError;
    private TimeSpan _waiting;
    private TimeSpan _previous;
    private float _jaw, _funnel, _energy, _gaze, _zoom;
    private bool _initialized;

    public HologramAvatarControl()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += Tick;
        ClipToBounds = true;
    }

    public AvatarState State { get => GetValue(StateProperty); set => SetValue(StateProperty, value); }
    public AvatarLipSyncFrame LipSync { get => GetValue(LipSyncProperty); set => SetValue(LipSyncProperty, value); }
    public bool LowQuality { get => GetValue(LowQualityProperty); set => SetValue(LowQualityProperty, value); }
    public int IdleDelaySeconds { get => GetValue(IdleDelaySecondsProperty); set => SetValue(IdleDelaySecondsProperty, value); }
    public bool IsWaitingForModelOutput { get => GetValue(IsWaitingForModelOutputProperty); set => SetValue(IsWaitingForModelOutputProperty, value); }
    public bool IsPondering { get => GetValue(IsPonderingProperty); set => SetValue(IsPonderingProperty, value); }
    public bool IsCameraActive { get => GetValue(IsCameraActiveProperty); set => SetValue(IsCameraActiveProperty, value); }
    public string? RenderError { get => _renderError; private set => SetAndRaise(RenderErrorProperty, ref _renderError, value); }

    public void RecordMouseActivity() => _idleAnimation.RecordActivity(_clock.Elapsed);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StateProperty) _idleAnimation.RecordActivity(_clock.Elapsed);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _initialized = false;
        _waiting = TimeSpan.Zero;
        _previous = TimeSpan.Zero;
        RenderError = null;
        _clock.Restart();
        _idleAnimation = new AvatarIdleAnimation();
        base.OnAttachedToVisualTree(e);
        _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        _clock.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void Tick(object? sender, EventArgs e)
    {
        var now = _clock.Elapsed;
        var dt = Math.Clamp((now - _previous).TotalSeconds, 0, 0.1);
        _previous = now;
        // Keep facing the user while the camera is watching.
        if (IsCameraActive) _idleAnimation.RecordActivity(now);
        _idleAnimation.Update(now, TimeSpan.FromSeconds(dt), State, TimeSpan.FromSeconds(Math.Clamp(IdleDelaySeconds, 1, 3600)));
        if (!IsEffectivelyVisible || Bounds.Width <= 0 || Bounds.Height <= 0 ||
            TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.Minimized })
        {
            _timer.Interval = TimeSpan.FromMilliseconds(500);
            return;
        }
        _timer.Interval = TimeSpan.FromMilliseconds(33);

        if (!_initialized && RenderError is null)
        {
            _waiting += TimeSpan.FromSeconds(dt);
            // Avalonia 11 does not expose a callback when context creation itself fails.
            if (_waiting > TimeSpan.FromSeconds(8))
                SetError("OpenGL could not be initialized. Check graphics support and reopen the avatar.");
        }
        if (RenderError is not null) return;

        var blend = (float)(1 - Math.Exp(-dt * 14));
        var lipSync = LipSync;
        _jaw += (Clamp(lipSync.JawOpen) - _jaw) * blend;
        _funnel += (Clamp(lipSync.MouthFunnel) - _funnel) * blend;
        _energy += (Clamp(lipSync.Energy) - _energy) * blend;
        _gaze += ((IsPondering ? 1 : 0) - _gaze) * blend;
        // Slower than the mouth so the head glides in and out.
        _zoom += ((State == AvatarState.Speaking ? 1 : 0) - _zoom) * (float)(1 - Math.Exp(-dt * 4));
        _thinking.Update(TimeSpan.FromSeconds(dt), IsPondering);
        RequestNextFrameRendering();
    }

    private static float Clamp(double x) => double.IsFinite(x) ? (float)Math.Clamp(x, 0, 1) : 0;

    protected override void OnOpenGlInit(GlInterface gl)
    {
        try
        {
            _renderer = new PlasmaHeadRenderer(gl);
            _initialized = true;
            RenderError = null;
        }
        catch (Exception ex)
        {
            _initialized = false;
            SetError("OpenGL avatar initialization failed: " + ex.Message);
        }
    }

    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        if (_renderer is null || RenderError is not null) return;
        try
        {
            var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            var width = Math.Max(1, (int)(Bounds.Width * scale));
            var height = Math.Max(1, (int)(Bounds.Height * scale));
            var state = State switch { AvatarState.Listening => 1f, AvatarState.Thinking => 2f, AvatarState.Speaking => 3f, _ => 0f };
            _renderer.Render(gl, fb, width, height, (float)_clock.Elapsed.TotalSeconds, state, _jaw, _funnel, _energy,
                _idleAnimation.Progress, LowQuality, IsWaitingForModelOutput, _gaze, _thinking.Glance, _thinking.LeftBrow, _thinking.RightBrow, IsCameraActive, _zoom);
        }
        catch (Exception ex)
        {
            SetError("OpenGL avatar rendering failed: " + ex.Message);
        }
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        _renderer?.Dispose(gl);
        _renderer = null;
        _initialized = false;
    }

    protected override void OnOpenGlLost()
    {
        _renderer = null;
        _initialized = false;
        _waiting = TimeSpan.Zero;
        RenderError = null;
    }

    private void SetError(string message)
    {
        RenderError = message;
        ((Visual)this).InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (RenderError is not { } error) return;
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        var text = new FormattedText(error, System.Globalization.CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight, Typeface.Default, 14, Brushes.LightGreen)
        { MaxTextWidth = Math.Max(1, Bounds.Width - 24) };
        context.DrawText(text, new Point(12, 12));
    }
}

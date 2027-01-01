using System.Text.RegularExpressions;
using Avalonia.Threading;
using GreenMan.Core.Audio;
using GreenMan.Core.Interfaces;

namespace GreenMan.Desktop;

public sealed partial class MainViewModel
{
    private sealed record VideoRun(CancellationTokenSource Stop, Task<ICameraSession> Session);

    private readonly ICameraCapture _cameraCapture;
    private VideoRun? _video;
    private CancellationTokenSource? _listening;
    private bool _discardUtterance;
    private bool _isCapturing;

    /// <summary>Raised off the UI thread with each live JPEG frame.</summary>
    public event Action<byte[]>? CameraFrame;

    public bool IsVideoActive => _video is not null;
    private bool IsListeningHandsFree => _listening is not null;

    /// <summary>
    /// The only place video turns on or off. The preview window, button and avatar follow <see cref="IsVideoActive"/>.
    /// </summary>
    public void SetVideoState(bool active)
    {
        if (active == IsVideoActive) return;
        if (active)
        {
            var stop = new CancellationTokenSource();
            var run = new VideoRun(stop, _cameraCapture.StartAsync(Cameras.SelectedId, stop.Token));
            _video = run;
            OnPropertyChanged(nameof(IsVideoActive));
            _ = WatchCameraAsync(run);
        }
        else
        {
            var run = _video!;
            _video = null;
            run.Stop.Cancel();
            StopListening();
            if (run.Session.IsCompletedSuccessfully) run.Session.Result.Dispose();
            else
                _ = run.Session.ContinueWith(task => task.Result.Dispose(), CancellationToken.None,
                    TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            OnPropertyChanged(nameof(IsVideoActive));
        }
    }

    /// <summary>The Video button: turning video on this way also starts hands-free listening.</summary>
    public void ToggleVideo()
    {
        SetVideoState(!IsVideoActive);
        if (IsVideoActive) StartListening();
    }

    private async Task WatchCameraAsync(VideoRun run)
    {
        // A camera that fails at once must not turn video off while SetVideoState's caller is still using it.
        await Task.Yield();
        try
        {
            var session = await run.Session;
            if (_video != run) return;
            session.FrameAvailable += frame =>
            {
                if (!run.Stop.IsCancellationRequested) CameraFrame?.Invoke(frame);
            };
            await session.Ended;
        }
        catch (Exception ex)
        {
            if (_video != run) return;
            Messages.Add(new ChatEntry("System", $"Camera error: {ex.Message}", includeInHistory: false));
            SetVideoState(false);
        }
    }

    /// <summary>Takes a still for the model, turning video on first if necessary.</summary>
    public async Task<ChatImage> CaptureCameraFrameAsync(CancellationToken cancellationToken)
    {
        try
        {
            var session = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                SetVideoState(true);
                return _video!.Session;
            });
            var jpeg = await session.SnapshotAsync(cancellationToken).ConfigureAwait(false);
            return new ChatImage("image/jpeg", Convert.ToBase64String(jpeg));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("The camera was closed.");
        }
    }

    private void StartListening()
    {
        if (IsListeningHandsFree) return;
        ISpeechToTextService transcription;
        try { transcription = CreateTranscription(); }
        catch (InvalidOperationException ex)
        {
            Messages.Add(new ChatEntry("System",
                $"Video is on, but voice instructions are unavailable: {ex.Message}", includeInHistory: false));
            return;
        }
        _speechCancellation?.Cancel();
        var listening = CancellationTokenSource.CreateLinkedTokenSource(_audioLifetime.Token);
        _listening = listening;
        ListeningChanged();
        _ = ListenAsync(transcription, listening);
    }

    private void StopListening()
    {
        if (_listening is not { } listening) return;
        _listening = null;
        listening.Cancel();
        ListeningChanged();
    }

    private void ListeningChanged()
    {
        OnPropertyChanged(nameof(MicrophoneLabel));
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(CanUseMicrophone));
    }

    // Records one sentence at a time, and stays deaf while Green Man is working or talking.
    private async Task ListenAsync(ISpeechToTextService transcription, CancellationTokenSource listening)
    {
        var token = listening.Token;
        try
        {
            while (true)
            {
                while (IsSending || IsRecording || IsTranscribing || _isCapturing || _speakingEntry is not null)
                    await Task.Delay(200, token);
                var text = await HearSentenceAsync(transcription, token);
                token.ThrowIfCancellationRequested();
                if (text is null) continue;
                while (IsSending || _isCapturing) await Task.Delay(200, token);
                await SendAsync(text);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Messages.Add(new ChatEntry("System", $"Voice listening stopped: {ex.Message}", includeInHistory: false));
        }
        finally
        {
            if (_listening == listening)
            {
                _listening = null;
                ListeningChanged();
            }
            listening.Dispose();
        }
    }

    private async Task<string?> HearSentenceAsync(ISpeechToTextService transcription, CancellationToken token)
    {
        using var temp = new TemporaryAudioDirectory();
        using var utterance = CancellationTokenSource.CreateLinkedTokenSource(token);
        utterance.CancelAfter(TimeSpan.FromSeconds(55));
        var detector = new SpeechPauseDetector();
        _discardUtterance = false;
        _recordingStop = utterance;
        IsRecording = true;
        try
        {
            await _audioRecorder.RecordAsync(temp.File("recording.wav"), utterance.Token, audio =>
            {
                if (detector.Add(audio.Span)) _ = utterance.CancelAsync();
            });
        }
        finally
        {
            _recordingStop = null;
            IsRecording = false;
        }
        if (_discardUtterance || token.IsCancellationRequested || !detector.HeardSpeech) return null;

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        _transcriptionCancel = cancel;
        IsTranscribing = true;
        try
        {
            var text = await transcription.TranscribeAsync(temp.File("recording.wav"), cancel.Token);
            // Whisper labels non-speech sounds, for example "[BLANK_AUDIO]" or "(wind blowing)".
            text = Regex.Replace(text, @"\[[^\]]*\]|\([^)]*\)", "").Trim();
            return text.Length == 0 ? null : text;
        }
        catch (NoSpeechException) { return null; }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return null; }
        finally
        {
            _transcriptionCancel = null;
            IsTranscribing = false;
        }
    }

    private ISpeechToTextService CreateTranscription()
    {
        if (_speechToText is not null) return _speechToText;
        var whisper = new WhisperSpeechToTextService(WhisperModelPath.Trim(), WhisperExecutable.Trim());
        whisper.EnsureAvailable();
        return whisper;
    }
}

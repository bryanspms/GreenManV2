using System.Collections.Concurrent;
using System.Text;
using GreenMan.Core.Audio;
using GreenMan.Core.Models;
using GreenMan.Platform.Linux;
using Xunit;

namespace GreenMan.Core.Tests;

public sealed class SpeechLipSyncTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "greenman-lipsync-test-" + Guid.NewGuid().ToString("N"));

    public SpeechLipSyncTests() => Directory.CreateDirectory(_path);

    public void Dispose() => Directory.Delete(_path, recursive: true);

    [Fact]
    public void AnalyzerFollowsLoudnessWithoutDriftingAtPiperSampleRate()
    {
        var samples = new short[22050];
        Array.Fill(samples, (short)16000, 11025, 11025);
        Assert.True(AudioEnvelopeAnalyzer.TryAnalyze(Wave("speech.wav", samples, 22050), out var frames));
        Assert.Equal(40, frames.Count);
        Assert.All(frames.Take(20), frame => Assert.Equal(default, frame));
        Assert.All(frames.Skip(20), frame => Assert.Equal(new AvatarLipSyncFrame(1, 0, 1), frame));
    }

    [Theory]
    [InlineData("not-riff")]
    [InlineData("truncated")]
    [InlineData("compressed")]
    [InlineData("bad-alignment")]
    public void AnalyzerRejectsUnusableWaves(string defect)
    {
        var path = Wave("bad.wav", new short[800], 16000);
        var bytes = File.ReadAllBytes(path);
        if (defect == "not-riff") bytes[0] = 0;
        if (defect == "truncated") bytes = bytes[..^10];
        if (defect == "compressed") bytes[20] = 2;
        if (defect == "bad-alignment") bytes[32] = 3;
        File.WriteAllBytes(path, bytes);
        Assert.False(AudioEnvelopeAnalyzer.TryAnalyze(path, out var frames));
        Assert.Empty(frames);
    }

    [Fact]
    public async Task PiperPlaybackPublishesFramesThenSilence()
    {
        if (!OperatingSystem.IsLinux()) return;
        var service = Service(Loud(), "#!/bin/sh\nexec sleep 0.6\n");
        var frames = new ConcurrentQueue<AvatarLipSyncFrame>();
        var availability = new ConcurrentQueue<bool>();
        service.LipSyncFrame += _ => throw new InvalidOperationException("subscriber failure");
        service.LipSyncFrame += frames.Enqueue;
        service.LipSyncAvailable += availability.Enqueue;
        await service.SpeakAsync("hello");
        Assert.True(Assert.Single(availability));
        Assert.Contains(frames, frame => frame.JawOpen > 0);
        Assert.Equal(default, frames.Last());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StoppedOrFailedPlaybackEndsSilentAndRemovesAudio(bool cancel)
    {
        if (!OperatingSystem.IsLinux()) return;
        var marker = Path.Combine(_path, "audio-location");
        var service = Service(Loud(), $"#!/bin/sh\nprintf '%s' \"$2\" > '{marker}'\n" +
            (cancel ? "exec sleep 30\n" : "sleep 0.3\nexit 4\n"));
        var frames = new ConcurrentQueue<AvatarLipSyncFrame>();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        service.LipSyncFrame += frame =>
        {
            frames.Enqueue(frame);
            if (cancel && frame.JawOpen > 0 && File.Exists(marker) && new FileInfo(marker).Length > 0) cancellation.Cancel();
        };
        var speech = service.SpeakAsync("hello", cancellation.Token);
        if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => speech);
        else await Assert.ThrowsAsync<IOException>(() => speech);
        Assert.Equal(default, frames.Last());
        var count = frames.Count;
        await Task.Delay(100);
        Assert.Equal(count, frames.Count);
        Assert.False(Directory.Exists(Path.GetDirectoryName(await File.ReadAllTextAsync(marker))));
    }

    [Fact]
    public async Task UnanalyzableAudioStillPlaysWithOnlySilence()
    {
        if (!OperatingSystem.IsLinux()) return;
        var source = Path.Combine(_path, "unsupported");
        File.WriteAllText(source, "not a wave");
        var played = Path.Combine(_path, "played");
        var service = Service(source, $"#!/bin/sh\ncat \"$2\" > '{played}'\n");
        var frames = new ConcurrentQueue<AvatarLipSyncFrame>();
        var availability = new ConcurrentQueue<bool>();
        service.LipSyncFrame += frames.Enqueue;
        service.LipSyncAvailable += availability.Enqueue;
        await service.SpeakAsync("hello");
        Assert.Equal("not a wave", File.ReadAllText(played));
        Assert.False(Assert.Single(availability));
        Assert.Equal(default, Assert.Single(frames));
    }

    [Fact]
    public void VisemesMapToClosedOpenAndRoundedMouths()
    {
        Assert.Equal(default, SapiVisemeMapper.Map(0));
        Assert.Equal(default, SapiVisemeMapper.Map(21));
        Assert.Equal(default, SapiVisemeMapper.Map(99));
        Assert.Equal(1, SapiVisemeMapper.Map(2).JawOpen);
        Assert.Equal(1, SapiVisemeMapper.Map(7).MouthFunnel);
    }

    private string Loud()
    {
        var samples = new short[16000 * 5];
        Array.Fill(samples, (short)16000);
        return Wave("loud.wav", samples, 16000);
    }

    // The fake Piper copies synthetic audio, and the fake player never opens a sound device.
    private LinuxTextToSpeechService Service(string source, string playerScript)
    {
        var model = Path.Combine(_path, "voice.onnx");
        File.WriteAllText(model, "model");
        var piper = Script("piper", $"#!/bin/sh\ncat > /dev/null\ncp '{source}' \"$4\"\n");
        return new LinuxTextToSpeechService(() => model, piperExecutable: piper,
            playbackExecutable: Script("player", playerScript));
    }

    private string Script(string name, string content)
    {
        var path = Path.Combine(_path, name);
        File.WriteAllText(path, content);
        if (OperatingSystem.IsLinux())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private string Wave(string name, short[] samples, int rate)
    {
        var path = Path.Combine(_path, name);
        using var writer = new BinaryWriter(File.Create(path), Encoding.ASCII);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples.Length * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples.Length * 2);
        foreach (var sample in samples) writer.Write(sample);
        return path;
    }
}

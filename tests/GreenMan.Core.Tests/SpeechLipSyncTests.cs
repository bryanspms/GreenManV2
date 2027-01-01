using System.Collections.Concurrent;
using System.Text;
using System.Globalization;
using System.Diagnostics;
using System.Text.Json;
using GreenMan.Core.Audio;
using GreenMan.Core.Interfaces;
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

    [Fact]
    public async Task PiperPublishesApproximateWordsOnlyWhilePlaying()
    {
        if (!OperatingSystem.IsLinux()) return;
        var source = Wave("short.wav", new short[8000], 16000);
        var service = Service(source, "#!/bin/sh\nexec sleep 0.7\n");
        var words = new ConcurrentQueue<SpeechWordProgress>();
        service.WordSpoken += words.Enqueue;
        await service.SpeakAsync("hello world");
        Assert.Equal(new[]
        {
            new SpeechWordProgress(0, 5, true),
            new SpeechWordProgress(6, 5, true)
        }, words.ToArray());
        await Task.Delay(100);
        Assert.Equal(2, words.Count);
    }

    [Fact]
    public async Task EspeakPublishesApproximateWordsAndStopsOnCancellation()
    {
        if (!OperatingSystem.IsLinux()) return;
        var espeak = Script("espeak", "#!/bin/sh\ncat > /dev/null\nexec sleep 30\n");
        var service = new LinuxTextToSpeechService(() => null, espeakExecutable: espeak);
        var words = new ConcurrentQueue<SpeechWordProgress>();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        service.WordSpoken += word => { words.Enqueue(word); cancellation.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SpeakAsync("hello world", cancellation.Token));
        Assert.Equal(new SpeechWordProgress(0, 5, true), Assert.Single(words));
        await Task.Delay(400);
        Assert.Single(words);
    }

    [Fact]
    public async Task EspeakCapturesSpeedForEachUtterance()
    {
        if (!OperatingSystem.IsLinux()) return;
        var arguments = Path.Combine(_path, "espeak-arguments");
        var espeak = Script("espeak-rate", $"#!/bin/sh\nprintf '%s\\n' \"$@\" > '{arguments}'\ncat > /dev/null\nsleep 0.5\n");
        var service = new LinuxTextToSpeechService(() => null, espeakExecutable: espeak);
        var first = service.SpeakAsync("hello");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!File.Exists(arguments)) await Task.Delay(10, timeout.Token);
        service.Speed = 2;
        await first;
        Assert.Equal(new[] { "--stdin", "-s", "175" }, await File.ReadAllLinesAsync(arguments));
        await service.SpeakAsync("hello");
        Assert.Equal(new[] { "--stdin", "-s", "350" }, await File.ReadAllLinesAsync(arguments));
    }

    [Fact]
    public async Task PiperSpeedUsesVoiceDefaultAndPreservesNormalArguments()
    {
        if (!OperatingSystem.IsLinux()) return;
        var model = Path.Combine(_path, "rate.onnx");
        var arguments = Path.Combine(_path, "piper-arguments");
        var source = Wave("rate.wav", new short[800], 16000);
        File.WriteAllText(model, "model");
        File.WriteAllText(model + ".json", """{"inference":{"length_scale":0.8}}""");
        var piper = Script("piper-rate", $"#!/bin/sh\nprintf '%s\\n' \"$@\" > '{arguments}'\ncat > /dev/null\ncp '{source}' \"$4\"\n");
        var service = new LinuxTextToSpeechService(() => model, piperExecutable: piper,
            playbackExecutable: Script("player-rate", "#!/bin/sh\nexit 0\n"));
        await service.SpeakAsync("hello");
        Assert.Equal(4, (await File.ReadAllLinesAsync(arguments)).Length);
        service.Speed = 2;
        await service.SpeakAsync("hello");
        var args = await File.ReadAllLinesAsync(arguments);
        Assert.Equal(6, args.Length);
        Assert.Equal("--length_scale", args[4]);
        Assert.Equal(0.4, double.Parse(args[5], CultureInfo.InvariantCulture), 6);
        File.WriteAllText(model + ".json", "invalid");
        await Assert.ThrowsAnyAsync<JsonException>(() => service.SpeakAsync("hello"));
    }

    [Theory]
    [InlineData(0.5, 88, -5)]
    [InlineData(1.0, 175, 0)]
    [InlineData(2.0, 350, 5)]
    public void SpeedMapsToSupportedPlatformRates(double speed, int wordsPerMinute, int windowsRate)
    {
        Assert.Equal(wordsPerMinute, SpeechSpeed.EspeakWordsPerMinute(speed));
        Assert.Equal(windowsRate, SpeechSpeed.WindowsRate(speed));
    }

    [Fact]
    public async Task EstimatedWordTimingUsesSpeedUnlessAudioDurationIsKnown()
    {
        static async Task<TimeSpan> SecondWordTime(TimeSpan? duration, int wordsPerMinute)
        {
            var clock = Stopwatch.StartNew();
            var secondWord = TimeSpan.Zero;
            await EstimatedSpeechTiming.PlayAsync("hello world", duration, word =>
            {
                if (word.Start == 6) secondWord = clock.Elapsed;
            }, CancellationToken.None, wordsPerMinute);
            return secondWord;
        }

        var fast = await SecondWordTime(null, 350);
        var normal = await SecondWordTime(null, 175);
        var known = await SecondWordTime(TimeSpan.FromMilliseconds(800), 350);
        Assert.True(normal > fast + TimeSpan.FromMilliseconds(70));
        Assert.True(known >= TimeSpan.FromMilliseconds(300));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(2.1)]
    [InlineData(double.NaN)]
    public void SpeedRejectsInvalidValues(double speed)
    {
        var service = new LinuxTextToSpeechService(() => null);
        Assert.Throws<ArgumentOutOfRangeException>(() => service.Speed = speed);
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

using System.Text;
using GreenMan.Core.Audio;
using GreenMan.Platform.Linux;
using Xunit;

namespace GreenMan.Core.Tests;

public class AudioServiceTests
{
    [Fact]
    public async Task LinuxSpeechUsesEspeakOrPiperAndRemovesGeneratedAudio()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var temp = new TestDirectory();
        var textPath = temp.File("spoken");
        var espeak = temp.Script("espeak", $"""
            #!/bin/sh
            cat > '{textPath}'
            """);
        var fallback = new LinuxTextToSpeechService(() => null, espeakExecutable: espeak);
        await fallback.SpeakAsync("hello; not a command");
        Assert.Equal("hello; not a command", await File.ReadAllTextAsync(textPath));

        var model = temp.File("voice.onnx");
        await File.WriteAllTextAsync(model, "model");
        var audioPath = temp.File("audio-location");
        var piper = temp.Script("piper", $"""
            #!/bin/sh
            while [ "$#" -gt 0 ]; do
              if [ "$1" = "--output_file" ]; then shift; output="$1"; fi
              shift
            done
            cat > '{textPath}'
            printf '%s' "$output" > '{audioPath}'
            printf 'wav' > "$output"
            """);
        var player = temp.Script("aplay", "#!/bin/sh\ntest -f \"$2\"\n");
        var service = new LinuxTextToSpeechService(() => model, espeak, piper, player);
        await service.SpeakAsync("Piper voice");
        Assert.Equal("Piper voice", await File.ReadAllTextAsync(textPath));
        var generated = await File.ReadAllTextAsync(audioPath);
        Assert.False(File.Exists(generated));
        Assert.False(Directory.Exists(Path.GetDirectoryName(generated)));
    }

    [Fact]
    public async Task WhisperWritesTranscriptAndDeletesTemporaryFiles()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var temp = new TestDirectory();
        var marker = temp.File("transcript-location");
        var executable = temp.Script("whisper cli", $$"""
            #!/bin/sh
            while [ "$#" -gt 0 ]; do
              if [ "$1" = "-of" ]; then shift; output="$1"; fi
              shift
            done
            printf '%s' "$output" > '{{marker}}'
            printf '  recognized speech  \n' > "$output.txt"
            """);
        var model = temp.File("model with spaces.bin");
        var audio = temp.File("input with spaces.wav");
        await File.WriteAllTextAsync(model, "model");
        await File.WriteAllTextAsync(audio, "audio");
        var result = await new WhisperSpeechToTextService(model, executable).TranscribeAsync(audio);
        Assert.Equal("recognized speech", result);
        var location = await File.ReadAllTextAsync(marker);
        Assert.False(File.Exists(location + ".txt"));
        Assert.False(Directory.Exists(Path.GetDirectoryName(location)));
    }

    [Fact]
    public async Task WhisperReportsMissingModelAndFailedProcess()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var temp = new TestDirectory();
        var executable = temp.Script("failed", "#!/bin/sh\nprintf 'model failed' >&2\nexit 3\n");
        var audio = temp.File("sample.wav");
        await File.WriteAllTextAsync(audio, "audio");
        var missing = new WhisperSpeechToTextService(temp.File("missing"), executable);
        await Assert.ThrowsAsync<InvalidOperationException>(() => missing.TranscribeAsync(audio));
        var model = temp.File("model");
        await File.WriteAllTextAsync(model, "model");
        var error = await Assert.ThrowsAsync<IOException>(() => new WhisperSpeechToTextService(model, executable).TranscribeAsync(audio));
        Assert.Contains("model failed", error.Message);
    }

    [Fact]
    public async Task AudioProcessesStopOnCancellationAndTimeout()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var temp = new TestDirectory();
        var executable = temp.Script("wait", "#!/bin/sh\nexec sleep 30\n");
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AudioProcess.RunAsync(executable, [], null, TimeSpan.FromSeconds(10), cancellation.Token));
        await Assert.ThrowsAsync<TimeoutException>(() =>
            AudioProcess.RunAsync(executable, [], null, TimeSpan.FromMilliseconds(150), default));
    }

    [Fact]
    public async Task LinuxRecorderStopsAndProduces16KhzMonoPcmWave()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var temp = new TestDirectory();
        var marker = temp.File("ready");
        var executable = temp.Script("arecord", $"""
            #!/bin/sh
            printf '\001\000\002\000\003\000'
            printf x > '{marker}'
            exec sleep 30
            """);
        var output = temp.File("audio.wav");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var recording = new LinuxAudioRecorder(executable).RecordAsync(output, stop.Token);
        while (!File.Exists(marker)) await Task.Delay(10, stop.Token);
        stop.Cancel();
        await recording.WaitAsync(TimeSpan.FromSeconds(5));
        var bytes = await File.ReadAllBytesAsync(output);
        Assert.Equal(50, bytes.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(bytes, 8, 4));
        Assert.Equal(1, BitConverter.ToInt16(bytes, 22));
        Assert.Equal(16000, BitConverter.ToInt32(bytes, 24));
        Assert.Equal(16, BitConverter.ToInt16(bytes, 34));
        Assert.Equal(6, BitConverter.ToInt32(bytes, 40));
    }

    private sealed class TestDirectory : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), "greenman-audio-test-" + Guid.NewGuid().ToString("N"));
        public TestDirectory() => Directory.CreateDirectory(_path);
        public string File(string name) => Path.Combine(_path, name);
        public string Script(string name, string content)
        {
            var path = File(name);
            System.IO.File.WriteAllText(path, content);
            if (OperatingSystem.IsLinux()) System.IO.File.SetUnixFileMode(path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return path;
        }
        public void Dispose() => Directory.Delete(_path, recursive: true);
    }
}

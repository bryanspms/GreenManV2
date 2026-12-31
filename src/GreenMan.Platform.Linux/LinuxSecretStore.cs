using System.Collections.Concurrent;
using System.Diagnostics;
using GreenMan.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace GreenMan.Platform.Linux;

/// <summary>
/// ISecretStore implementation for Linux using libsecret via `secret-tool`.
/// Falls back to a thread-safe in-memory store when `secret-tool` isn't available.
/// </summary>
public sealed class LinuxSecretStore : ISecretStore
{
    private const string ServiceAttribute = "greenman-v2";
    private readonly ILogger<LinuxSecretStore>? _logger;
    private readonly ConcurrentDictionary<string, string> _inMemory = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly bool _hasSecretTool;

    public LinuxSecretStore(ILogger<LinuxSecretStore>? logger = null)
    {
        _logger = logger;
        _hasSecretTool = CheckSecretToolAvailable();
    }

    public async Task<string?> GetSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_hasSecretTool)
            {
                return _inMemory.TryGetValue(key, out var value) ? value : null;
            }

            var (exitCode, stdout, stderr) = await RunSecretToolAsync(
                $"lookup service {ServiceAttribute} key {Escape(key)}",
                stdin: null,
                cancellationToken).ConfigureAwait(false);

            if (exitCode == 0)
            {
                return stdout.TrimEnd('\r', '\n');
            }

            if (!string.IsNullOrWhiteSpace(stderr))
            {
                _logger?.LogWarning("secret-tool lookup failed for '{Key}': {Error}", key, stderr.Trim());
            }

            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetSecretAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_hasSecretTool)
            {
                _inMemory[key] = value;
                return;
            }

            var (exitCode, _, stderr) = await RunSecretToolAsync(
                $"store --label=\"GreenMan: {Escape(key)}\" service {ServiceAttribute} key {Escape(key)}",
                stdin: value,
                cancellationToken).ConfigureAwait(false);

            if (exitCode != 0)
            {
                _logger?.LogWarning("secret-tool store failed for '{Key}': {Error}", key, stderr.Trim());
                _inMemory[key] = value;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _inMemory.TryRemove(key, out _);

            if (!_hasSecretTool)
            {
                return;
            }

            var (exitCode, _, stderr) = await RunSecretToolAsync(
                $"clear service {ServiceAttribute} key {Escape(key)}",
                stdin: null,
                cancellationToken).ConfigureAwait(false);

            if (exitCode != 0 && !string.IsNullOrWhiteSpace(stderr))
            {
                _logger?.LogWarning("secret-tool clear failed for '{Key}': {Error}", key, stderr.Trim());
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool CheckSecretToolAvailable()
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "which",
                Arguments = "secret-tool",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });

            if (proc is null)
            {
                return false;
            }

            return proc.WaitForExit(2000) && proc.ExitCode == 0;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "secret-tool unavailable; falling back to in-memory secret store.");
            return false;
        }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunSecretToolAsync(
        string arguments,
        string? stdin,
        CancellationToken cancellationToken)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "secret-tool",
                Arguments = arguments,
                RedirectStandardInput = stdin is not null,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        proc.Start();

        if (stdin is not null)
        {
            await proc.StandardInput.WriteAsync(stdin.AsMemory(), cancellationToken).ConfigureAwait(false);
            await proc.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
            proc.StandardInput.Close();
        }

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = proc.StandardError.ReadToEndAsync(cancellationToken);

        await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        return (proc.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
    }

    private static string Escape(string value) => value.Replace("\"", "\\\"");
}
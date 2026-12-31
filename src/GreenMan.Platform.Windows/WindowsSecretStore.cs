using System.Collections.Concurrent;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using GreenMan.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace GreenMan.Platform.Windows;

/// <summary>
/// ISecretStore implementation for Windows using DPAPI (ProtectedData) persisted per-user
/// in %LOCALAPPDATA%\GreenManV2\secrets. Falls back to in-memory storage on non-Windows hosts.
/// </summary>
public sealed class WindowsSecretStore : ISecretStore
{
    private readonly string _storeDirectory;
    private readonly ILogger<WindowsSecretStore>? _logger;
    private readonly ConcurrentDictionary<string, string> _inMemory = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public WindowsSecretStore(string? storeDirectory = null, ILogger<WindowsSecretStore>? logger = null)
    {
        _logger = logger;
        _storeDirectory = storeDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GreenManV2",
            "secrets");
    }

    public async Task<string?> GetSecretAsync(string key, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                return _inMemory.TryGetValue(key, out var fallback) ? fallback : null;
            }

            var path = GetSecretFilePath(key);
            if (!File.Exists(path))
            {
                return null;
            }

            var encrypted = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            var decrypted = Unprotect(encrypted);
            return Encoding.UTF8.GetString(decrypted);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to read secret '{Key}' via DPAPI.", key);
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
            if (!OperatingSystem.IsWindows())
            {
                _inMemory[key] = value;
                return;
            }

            Directory.CreateDirectory(_storeDirectory);
            var plaintext = Encoding.UTF8.GetBytes(value);
            var encrypted = Protect(plaintext);
            await File.WriteAllBytesAsync(GetSecretFilePath(key), encrypted, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to store secret '{Key}' via DPAPI; using in-memory fallback.", key);
            _inMemory[key] = value;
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

            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            var path = GetSecretFilePath(key);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to delete secret '{Key}'.", key);
        }
        finally
        {
            _gate.Release();
        }
    }

    [SupportedOSPlatform("windows")]
    private static byte[] Protect(byte[] data) =>
        ProtectedData.Protect(data, optionalEntropy: null, DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private static byte[] Unprotect(byte[] data) =>
        ProtectedData.Unprotect(data, optionalEntropy: null, DataProtectionScope.CurrentUser);

    private string GetSecretFilePath(string key)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return Path.Combine(_storeDirectory, $"{hash}.dat");
    }
}
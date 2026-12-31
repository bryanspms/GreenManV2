# GPU Selection Implementation Guide (`GreenManV2`)

This guide outlines how to add selectable GPU support to `GreenManV2`, covering both **hardware telemetry** (status bar monitoring) and **AI inference** (backend compute routing).

**Implementation note:** GPU monitoring selection is available in Settings. Linux uses PCI addresses as device IDs when available, falling back to DRM card numbers for non-PCI devices; Windows currently lists NVIDIA GPUs using `nvidia-smi` UUIDs. An unavailable saved GPU is not silently replaced. The examples below illustrate the original approach and may differ from the implementation. Selection controls telemetry only, not inference. See the [README](README.md#gpu-monitoring) for usage and limitations.

---

## 1. Telemetry / Status Bar Selection

Currently, `LinuxSystemTelemetry` loops through `/sys/class/drm/card*` and returns the first card that reports usage or temperature. On multi-GPU systems (such as an Alienware 17 R4 with an internal Intel/NVIDIA GPU and an external AMD Radeon RX 9060 XT eGPU), this can accidentally track the internal GPU instead of the eGPU.

### Step 1: Update `src/GreenMan.Core/Interfaces/ISystemTelemetry.cs`
Add a `GpuDeviceInfo` record and expose `ListGpusAsync` and `SelectedGpuId` on `ISystemTelemetry`:

```csharp
namespace GreenMan.Core.Interfaces;

public record GpuDeviceInfo(
    string Id,
    string Name,
    string Vendor // "AMD", "NVIDIA", "Intel", etc.
);

public record SystemMetricsSnapshot(
    double CpuUsagePercent,
    double? CpuTemperatureC,
    double? GpuUsagePercent,
    double? GpuTemperatureC,
    string? ActiveGpuName,
    DateTimeOffset TimestampUtc);

public interface ISystemTelemetry
{
    Task<IReadOnlyList<GpuDeviceInfo>> ListGpusAsync(CancellationToken cancellationToken = default);
    string? SelectedGpuId { get; set; }
    Task<SystemMetricsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
}
```

### Step 2: Implement GPU Enumeration in `LinuxSystemTelemetry.cs`
On Linux, each GPU under `/sys/class/drm/card*` exposes a `device/vendor` file:
- `0x1002` → **AMD** (e.g., Radeon RX 9060 XT eGPU)
- `0x10de` → **NVIDIA** (e.g., GTX 1070)
- `0x8086` → **Intel** (integrated)

Add `SelectedGpuId` and `ListGpusAsync`:

```csharp
public string? SelectedGpuId { get; set; }

public async Task<IReadOnlyList<GpuDeviceInfo>> ListGpusAsync(CancellationToken cancellationToken = default)
{
    var gpus = new List<GpuDeviceInfo>();
    const string drmPath = "/sys/class/drm";
    if (!Directory.Exists(drmPath))
    {
        return gpus;
    }

    foreach (var card in Directory.GetDirectories(drmPath, "card*"))
    {
        var cardName = Path.GetFileName(card);
        if (cardName.Contains('-')) continue; // skip connector entries like card1-DP-1

        var vendorFile = Path.Combine(card, "device", "vendor");
        if (!File.Exists(vendorFile)) continue;

        var vendorId = (await File.ReadAllTextAsync(vendorFile, cancellationToken).ConfigureAwait(false))
            .Trim()
            .ToLowerInvariant();

        var vendor = vendorId switch
        {
            "0x1002" => "AMD",
            "0x10de" => "NVIDIA",
            "0x8086" => "Intel",
            _ => "Unknown"
        };

        gpus.Add(new GpuDeviceInfo(cardName, $"{vendor} GPU ({cardName})", vendor));
    }

    return gpus;
}
```

Update `GetGpuMetricsAsync(...)` to honor `SelectedGpuId`:
- **If `SelectedGpuId` is set** (e.g., `"card1"`): Read `gpu_busy_percent` and `hwmon/temp1_input` directly from `/sys/class/drm/{SelectedGpuId}` (or call `nvidia-smi` if the selected card is NVIDIA).
- **If `SelectedGpuId` is null**: Default to the first `AMD` card (`0x1002`) so it automatically tracks the eGPU instead of falling back to the internal GPU.

### Step 3: Wire It Into the UI
In `SettingsPanel` (or a small dropdown next to `TelemetryStatusBar`):
1. Call `await _telemetry.ListGpusAsync()` on startup.
2. Bind the returned list to a `ComboBox` displaying `GpuDeviceInfo.Name`.
3. When the selection changes, set `_telemetry.SelectedGpuId = selected.Id;`.
4. Persist `SelectedGpuId` in application settings so it survives restarts.

---

## 2. AI Inference GPU Selection

Because `GreenManV2` communicates with `Ollama` or `llama-server` over HTTP, **AI inference GPU selection is handled by the backend process**, not by the telemetry interface:

- **`llama.cpp` / `llama-server`:** Pass `--device Vulkan1` (or `-dev Vulkan1`) when launching `llama-server` to route inference to the external RX 9060 XT (`RADV GFX1200`).
- **`Ollama`:** Uses whichever GPU Ollama detects and selects via its environment/Vulkan configuration.

### Optional Future Enhancement
If you want `GreenManV2` to control inference GPU selection directly from the UI:
1. Add a `SelectedComputeDevice` setting (e.g., `"Vulkan0"`, `"Vulkan1"`, `"CPU"`).
2. Manage the `llama-server` child process lifecycle in `GreenManV2` so changing the dropdown restarts `llama-server` with the selected `--device` flag.

---

## 3. Windows Implementation Note
In `WindowsSystemTelemetry.cs`, implement `ListGpusAsync` and `SelectedGpuId` using the same interface contract (for example, returning entries from `nvidia-smi --query-gpu=index,name --format=csv,noheader` or WMI `Win32_VideoController` if needed later).
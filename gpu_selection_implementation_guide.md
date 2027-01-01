# GPU Selection in Green Man v2

This describes GPU selection as implemented. It affects **hardware telemetry** (the status bar) only. It does not choose which GPU runs AI inference. See the [README](README.md#gpu-monitoring) for everyday use.

---

## 1. Interface

[`ISystemTelemetry`](src/GreenMan.Core/Interfaces/ISystemTelemetry.cs):

```csharp
public record GpuDeviceInfo(string Id, string Name, string Vendor);

public interface ISystemTelemetry
{
    string? SelectedGpuId { get; set; }
    Task<IReadOnlyList<GpuDeviceInfo>> ListGpusAsync(CancellationToken cancellationToken = default);
    Task<SystemMetricsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
}
```

A `null` `SelectedGpuId` means **Automatic**. In Settings, choose **GPU to monitor** and click **Save**; **Refresh GPUs** re-enumerates hardware. The choice is stored in `settings.json`, and the status bar refreshes every 5 seconds.

A saved GPU that cannot be found is not replaced by another one: its metrics show `--` until it returns or you select a different GPU.

---

## 2. Linux

Implemented in [`LinuxSystemTelemetry`](src/GreenMan.Platform.Linux/LinuxSystemTelemetry.cs).

* **Enumeration:** `/sys/class/drm/card<N>` entries with a `device/vendor` file (`0x1002` AMD, `0x10de` NVIDIA, `0x8086` Intel, otherwise Unknown). Connector entries such as `card1-DP-1` are skipped.
* **IDs:** `pci:<address>` when `device/uevent` gives a PCI slot name, otherwise `drm:card<N>`. A PCI address identifies a slot and may later hold different hardware; DRM card numbers can change.
* **Automatic:** the first AMD GPU, otherwise the first GPU.
* **Metrics:** NVIDIA cards with a PCI address are queried with `nvidia-smi --id=<address>` (3 second timeout). Otherwise, and if that returns nothing, usage comes from `device/gpu_busy_percent` and temperature from the first readable `device/hwmon/*/temp1_input`. Drivers that do not provide these files show `--`.

---

## 3. Windows

Implemented in [`WindowsSystemTelemetry`](src/GreenMan.Platform.Windows/WindowsSystemTelemetry.cs).

* Only NVIDIA GPUs are listed, using `nvidia-smi` UUIDs. AMD and Intel enumeration is not implemented.
* **Automatic** uses the first GPU reported.
* This code has not been runtime-tested on Windows.

---

## 4. Inference GPU selection

Green Man talks to Ollama or another model server over HTTP, so that server chooses the compute device:

* **`llama-server`:** pass `--device` when launching it. Device names such as `Vulkan1` are specific to the machine; `llama-server --list-devices` shows them.
* **Ollama:** configure it through Ollama's own environment variables.

Green Man does not start or restart model servers, and has no compute-device setting.

---

## 5. CPU readings

The same status bar shows CPU figures. Usage is the load since the previous sample; the first sample is taken over 200 ms.

* **Linux:** usage comes from `/proc/stat`, counting I/O wait as idle. Temperature comes from a `coretemp`, `k10temp` or `zenpower` hwmon sensor, otherwise an `x86_pkg_temp` or CPU thermal zone, otherwise it shows `--`.
* **Windows:** usage comes from the processor performance counter. CPU temperature is not read.

using System.Collections.ObjectModel;
using System.ComponentModel;
using GreenMan.Core.Interfaces;

namespace GreenMan.Desktop;

public sealed record DeviceChoice(string? Id, string Name, bool IsUnavailable = false)
{
    public override string ToString() => Name;
}

/// <summary>A Settings drop-down for one kind of media device. A missing device is never substituted.</summary>
public sealed class DevicePicker(string kind, string defaultLabel, string? selectedId,
    Func<CancellationToken, Task<IReadOnlyList<MediaDeviceInfo>>> listDevices, Action<string?> apply) : INotifyPropertyChanged
{
    private DeviceChoice? _selected;
    private string _status = "";
    private bool _refreshing;
    private int _version;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<DeviceChoice> Choices { get; } = [];
    public string? SelectedId { get; private set; } = selectedId;

    public string Status
    {
        get => _status;
        private set { _status = value; PropertyChanged?.Invoke(this, new(nameof(Status))); }
    }

    public DeviceChoice? Selected
    {
        get => _selected;
        set
        {
            if (_refreshing || value is null || value == _selected) return;
            _selected = value;
            SelectedId = value.Id;
            apply(value.Id);
            PropertyChanged?.Invoke(this, new(nameof(Selected)));
            Status = value.IsUnavailable ? UnavailableStatus : "";
        }
    }

    private string UnavailableStatus => $"The selected {kind} is unavailable; no other {kind} will be substituted.";

    public async Task RefreshAsync()
    {
        var version = ++_version;
        try
        {
            var devices = await listDevices(default);
            if (version != _version) return;
            _refreshing = true;
            try
            {
                Choices.Clear();
                Choices.Add(new DeviceChoice(null, defaultLabel));
                foreach (var device in devices)
                    Choices.Add(new DeviceChoice(device.Id, device.Name));
                if (SelectedId is not null && devices.All(device => device.Id != SelectedId))
                    Choices.Add(new DeviceChoice(SelectedId, $"Unavailable: {SelectedId}", IsUnavailable: true));
                _selected = Choices.First(choice => choice.Id == SelectedId);
            }
            finally { _refreshing = false; }
            PropertyChanged?.Invoke(this, new(nameof(Selected)));
            Status = _selected.IsUnavailable ? UnavailableStatus
                : devices.Count == 0 ? $"No {kind}s detected." : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
        {
            if (version == _version) Status = $"Could not list {kind}s: {ex.Message}";
        }
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using GreenMan.Core.Documents;
using GreenMan.Core.Interfaces;
using GreenMan.Desktop.Controls;

namespace GreenMan.Desktop;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _isDark;
    private AvatarWindow? _avatarWindow;
    private CameraPreviewWindow? _cameraWindow;

    public MainWindow() : this(new MainViewModel())
    {
    }

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = _viewModel;
        AvatarWindow.TrackMouseActivity(this, () => _avatarWindow?.RecordMouseActivity());
        _isDark = _viewModel.ThemeVariant.Equals("Dark", StringComparison.OrdinalIgnoreCase);
        ApplyTheme();
        WireUi();
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsVideoActive)) SyncCameraWindow();
        };
        Closed += (_, _) =>
        {
            _avatarWindow?.Close();
            _viewModel.SetVideoState(false);
            _viewModel.StopAudio();
        };
    }

    private void SyncCameraWindow()
    {
        if (!_viewModel.IsVideoActive)
        {
            var open = _cameraWindow;
            _cameraWindow = null;
            open?.Close();
            return;
        }
        if (_cameraWindow is not null) return;
        var window = new CameraPreviewWindow(_viewModel);
        // The user closing the preview turns video off.
        window.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_cameraWindow, window)) return;
            _cameraWindow = null;
            _viewModel.SetVideoState(false);
        };
        _cameraWindow = window;
        window.Show();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private void ApplyTheme()
    {
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = _isDark ? ThemeVariant.Dark : ThemeVariant.Light;
        }
    }

    private void WireUi()
    {
        var promptInput = this.FindControl<TextBox>("PromptInput");
        var sendButton = this.FindControl<Button>("SendButton");
        var stopButton = this.FindControl<Button>("StopButton");
        var approveButton = this.FindControl<Button>("ApproveButton");
        var rejectButton = this.FindControl<Button>("RejectButton");
        var chatModeButton = this.FindControl<Button>("ChatModeButton");
        var assistantModeButton = this.FindControl<Button>("AssistantModeButton");
        var autopilotModeButton = this.FindControl<Button>("AutopilotModeButton");
        var settingsButton = this.FindControl<Button>("SettingsButton");
        var closeSettingsButton = this.FindControl<Button>("CloseSettingsButton");
        var saveSettingsButton = this.FindControl<Button>("SaveSettingsButton");
        var themeButton = this.FindControl<Button>("ThemeButton");
        var settingsPanel = this.FindControl<Border>("SettingsPanel");
        var chatScrollViewer = this.FindControl<ScrollViewer>("ChatScrollViewer");
        var workspaceButton = this.FindControl<Button>("WorkspaceButton");
        var attachButton = this.FindControl<Button>("AttachButton");
        var microphoneButton = this.FindControl<Button>("MicrophoneButton");
        var videoButton = this.FindControl<Button>("VideoButton");
        var browsePiperVoiceButton = this.FindControl<Button>("BrowsePiperVoiceButton");
        var refreshPiperVoicesButton = this.FindControl<Button>("RefreshPiperVoicesButton");
        var refreshGpusButton = this.FindControl<Button>("RefreshGpusButton");
        var refreshMediaDevicesButton = this.FindControl<Button>("RefreshMediaDevicesButton");
        var avatarButton = this.FindControl<Button>("AvatarButton");
        var clearHistoryButton = this.FindControl<Button>("ClearHistoryButton");
        var confirmClearHistoryButton = this.FindControl<Button>("ConfirmClearHistoryButton");
        var cancelClearHistoryButton = this.FindControl<Button>("CancelClearHistoryButton");
        var clearHistoryConfirmation = this.FindControl<StackPanel>("ClearHistoryConfirmation");

        if (clearHistoryButton is not null && clearHistoryConfirmation is not null)
            clearHistoryButton.Click += (_, _) => clearHistoryConfirmation.IsVisible = true;
        if (cancelClearHistoryButton is not null && clearHistoryConfirmation is not null)
            cancelClearHistoryButton.Click += (_, _) => clearHistoryConfirmation.IsVisible = false;
        if (confirmClearHistoryButton is not null && clearHistoryConfirmation is not null)
            confirmClearHistoryButton.Click += (_, _) =>
            {
                _viewModel.ClearConversationHistory();
                clearHistoryConfirmation.IsVisible = false;
            };

        if (workspaceButton is not null)
            workspaceButton.Click += async (_, _) => await SelectWorkspaceAsync();
        if (attachButton is not null)
            attachButton.Click += async (_, _) => await SelectFilesAsync();
        if (microphoneButton is not null)
            microphoneButton.Click += async (_, _) => await _viewModel.ToggleMicrophoneAsync();
        if (videoButton is not null)
            videoButton.Click += (_, _) => _viewModel.ToggleVideo();
        if (browsePiperVoiceButton is not null)
            browsePiperVoiceButton.Click += async (_, _) => await SelectPiperVoiceAsync();
        if (refreshPiperVoicesButton is not null)
            refreshPiperVoicesButton.Click += (_, _) => _viewModel.RefreshPiperVoices();
        if (refreshGpusButton is not null)
            refreshGpusButton.Click += async (_, _) => await _viewModel.RefreshGpuChoicesAsync();
        if (refreshMediaDevicesButton is not null)
            refreshMediaDevicesButton.Click += async (_, _) => await _viewModel.RefreshMediaDevicesAsync();
        if (avatarButton is not null)
            avatarButton.Click += (_, _) => ShowAvatar();

        if (promptInput is not null)
        {
            PromptSpellCheck.Initialize(promptInput, message =>
                _viewModel.ReportAttachmentError($"Spell checking unavailable: {message}"));
            var suggestions = new PromptCommandSuggestions(promptInput,
                this.FindControl<Avalonia.Controls.Primitives.Popup>("SlashSuggestionPopup")!,
                this.FindControl<Border>("SlashSuggestionBorder")!,
                this.FindControl<ListBox>("SlashSuggestionList")!, _viewModel);
            promptInput.AddHandler(KeyDownEvent, async (_, e) =>
            {
                if (suggestions.HandleKey(e))
                {
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.V && e.KeyModifiers == KeyModifiers.Control)
                {
                    e.Handled = true;
                    await PasteAsync(promptInput);
                    return;
                }
                if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                {
                    return;
                }

                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    _ = SendAsync();
                }
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            promptInput.AddHandler(DragDrop.DragOverEvent, (_, e) =>
            {
                e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            });
            promptInput.AddHandler(DragDrop.DropEvent, async (_, e) =>
            {
                e.Handled = true;
                await AttachItemsAsync(e.Data.GetFiles() ?? []);
            });
        }

        if (sendButton is not null)
        {
            sendButton.Click += (_, _) => _ = SendAsync();
        }
        if (stopButton is not null)
            stopButton.Click += (_, _) => _viewModel.StopSending();
        if (approveButton is not null)
            approveButton.Click += (_, _) => _viewModel.ResolveApproval(true);
        if (rejectButton is not null)
            rejectButton.Click += (_, _) => _viewModel.ResolveApproval(false);

        if (chatModeButton is not null)
        {
            chatModeButton.Click += (_, _) => _viewModel.SelectedMode = "Chat";
        }

        if (assistantModeButton is not null)
        {
            assistantModeButton.Click += (_, _) => _viewModel.SelectedMode = "Assistant";
        }

        if (autopilotModeButton is not null)
        {
            autopilotModeButton.Click += (_, _) => _viewModel.SelectedMode = "Autopilot";
        }

        if (settingsButton is not null && settingsPanel is not null)
        {
            settingsButton.Click += (_, _) =>
            {
                if (!settingsPanel.IsVisible) _viewModel.RefreshPiperVoices();
                if (!settingsPanel.IsVisible) _ = _viewModel.RefreshGpuChoicesAsync();
                if (!settingsPanel.IsVisible) _ = _viewModel.RefreshMediaDevicesAsync();
                settingsPanel.IsVisible = !settingsPanel.IsVisible;
            };
        }

        if (closeSettingsButton is not null && settingsPanel is not null)
        {
            closeSettingsButton.Click += (_, _) => settingsPanel.IsVisible = false;
        }

        if (saveSettingsButton is not null && settingsPanel is not null)
        {
            saveSettingsButton.Click += async (_, _) =>
            {
                if (await _viewModel.SaveSettingsAsync())
                    settingsPanel.IsVisible = false;
            };
        }

        if (themeButton is not null)
        {
            themeButton.Click += (_, _) =>
            {
                _isDark = !_isDark;
                _viewModel.SetTheme(_isDark ? "Dark" : "Light");
                ApplyTheme();
            };
        }

        if (chatScrollViewer is not null)
            Opened += (_, _) => Dispatcher.UIThread.Post(chatScrollViewer.ScrollToEnd, DispatcherPriority.Background);

        void ScrollChatToEnd()
        {
            if (chatScrollViewer is not null &&
                chatScrollViewer.Offset.Y + chatScrollViewer.Viewport.Height + 32 >= chatScrollViewer.Extent.Height)
            {
                Dispatcher.UIThread.Post(() =>
                    chatScrollViewer.Offset = new Vector(0, chatScrollViewer.Extent.Height),
                    DispatcherPriority.Background);
            }
        }

        _viewModel.Messages.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is not null)
            {
                foreach (ChatEntry entry in e.NewItems)
                    entry.PropertyChanged += (_, _) => ScrollChatToEnd();
            }
            ScrollChatToEnd();
        };
    }

    private async Task SendAsync()
    {
        await _viewModel.SendPromptAsync();
    }

    private void ShowAvatar()
    {
        if (_avatarWindow is not null)
        {
            if (_avatarWindow.WindowState == WindowState.Minimized)
                _avatarWindow.WindowState = WindowState.Normal;
            return;
        }

        var renderer = new HologramAvatarControl();
        var stateBinding = renderer.Bind(HologramAvatarControl.StateProperty,
            new Binding(nameof(MainViewModel.AvatarActivity)) { Source = _viewModel });
        var lipBinding = renderer.Bind(HologramAvatarControl.LipSyncProperty,
            new Binding(nameof(MainViewModel.LipSyncFrame)) { Source = _viewModel });
        var idleBinding = renderer.Bind(HologramAvatarControl.IdleDelaySecondsProperty,
            new Binding(nameof(MainViewModel.AvatarIdleDelaySeconds)) { Source = _viewModel });
        var waitingBinding = renderer.Bind(HologramAvatarControl.IsWaitingForModelOutputProperty,
            new Binding(nameof(MainViewModel.IsWaitingForModelOutput)) { Source = _viewModel });
        var ponderingBinding = renderer.Bind(HologramAvatarControl.IsPonderingProperty,
            new Binding(nameof(MainViewModel.IsPondering)) { Source = _viewModel });
        var cameraBinding = renderer.Bind(HologramAvatarControl.IsCameraActiveProperty,
            new Binding(nameof(MainViewModel.IsVideoActive)) { Source = _viewModel });
        var window = new AvatarWindow(renderer, _viewModel);
        window.Closed += (_, _) =>
        {
            cameraBinding.Dispose();
            stateBinding.Dispose();
            lipBinding.Dispose();
            idleBinding.Dispose();
            waitingBinding.Dispose();
            ponderingBinding.Dispose();
            if (ReferenceEquals(_avatarWindow, window)) _avatarWindow = null;
        };
        try
        {
            _avatarWindow = window;
            window.Show();
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException)
        {
            _avatarWindow = null;
            stateBinding.Dispose();
            lipBinding.Dispose();
            idleBinding.Dispose();
            cameraBinding.Dispose();
            _viewModel.ReportAttachmentError($"Could not open avatar window: {ex.Message}");
        }
    }

    private async Task SelectWorkspaceAsync()
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Choose workspace",
                AllowMultiple = false
            });
            if (folders.Count > 0)
            {
                var path = folders[0].TryGetLocalPath()
                    ?? throw new InvalidOperationException("The selected folder does not have a local path.");
                _viewModel.SetWorkspace(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _viewModel.ReportAttachmentError($"Could not select workspace: {ex.Message}");
        }
    }

    private async Task SelectFilesAsync()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Attach documents or images",
                AllowMultiple = true
            });
            await AttachItemsAsync(files);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _viewModel.ReportAttachmentError($"Could not select files: {ex.Message}");
        }
    }

    private async Task SelectPiperVoiceAsync()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose a Piper voice model",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Piper voice model") { Patterns = ["*.onnx"] }]
            });
            if (files.Count == 0) return;
            var path = files[0].TryGetLocalPath()
                ?? throw new InvalidOperationException("The selected voice does not have a local path.");
            if (!File.Exists(path + ".json"))
                throw new InvalidOperationException("The voice requires a matching .onnx.json configuration file.");
            _viewModel.PiperModelPath = path;
            _viewModel.RefreshPiperVoices();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            _viewModel.ReportPiperVoiceError($"Could not select Piper voice: {ex.Message}");
        }
    }

    private async Task AttachItemsAsync(IEnumerable<IStorageItem> items)
    {
        foreach (var item in items)
        {
            try
            {
                var path = item.TryGetLocalPath()
                    ?? throw new InvalidOperationException("The file does not have a local path.");
                await _viewModel.AttachFileAsync(path);
            }
            catch (Exception ex)
            {
                _viewModel.ReportAttachmentError($"Could not attach {item.Name}: {ex.Message}");
            }
        }
    }

    private async Task PasteAsync(TextBox input)
    {
        try
        {
            var clipboard = Clipboard ?? throw new InvalidOperationException("Clipboard is unavailable.");
            var formats = await clipboard.GetFormatsAsync();
            if (formats.Contains(DataFormats.Files))
            {
                var data = await clipboard.GetDataAsync(DataFormats.Files);
                if (data is IDataObject fileData)
                    data = fileData.GetFiles();
                if (data is IEnumerable<IStorageItem> items)
                {
                    await AttachItemsAsync(items);
                    return;
                }
            }

            foreach (var format in new[] { "image/png", "image/jpeg", "image/webp" })
            {
                if (!formats.Contains(format)) continue;
                var data = await clipboard.GetDataAsync(format);
                if (data is IDataObject imageData)
                    data = imageData.Get(format);
                if (data is byte[] bytes)
                {
                    _viewModel.AttachImage(bytes, format);
                    return;
                }
                if (data is Stream stream)
                {
                    await using (stream)
                    {
                        using var buffer = new MemoryStream();
                        var chunk = new byte[81920];
                        int count;
                        while ((count = await stream.ReadAsync(chunk)) > 0)
                        {
                            if (buffer.Length + count > DocumentReaderService.MaxFileBytes)
                                throw new InvalidDataException("Image exceeds the 20 MB attachment limit.");
                            await buffer.WriteAsync(chunk.AsMemory(0, count));
                        }
                        _viewModel.AttachImage(buffer.ToArray(), format);
                    }
                    return;
                }
            }

            var text = await clipboard.GetTextAsync();
            if (text is not null)
                input.SelectedText = text;
            else if (formats.Any(format => format.Contains("image", StringComparison.OrdinalIgnoreCase)))
                _viewModel.ReportAttachmentError("The clipboard image format is not supported. Save it as PNG, JPEG, or WebP and attach the file.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            _viewModel.ReportAttachmentError($"Could not paste clipboard content: {ex.Message}");
        }
    }

    private void RemoveAttachment(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Button { Tag: DocumentReadResult attachment })
            _viewModel.Attachments.Remove(attachment);
    }

    private async void ToggleSpeech(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Button { Tag: ChatEntry entry })
            await _viewModel.ToggleSpeechAsync(entry);
    }
}
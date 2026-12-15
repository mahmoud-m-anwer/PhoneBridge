using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NexLink.Core.Models;
using NexLink.Core.Protocol;
using NexLink.Windows.Services;

namespace NexLink.Windows.ViewModels;

public sealed partial class FilesAndClipboardViewModel : ObservableObject
{
    private readonly NexLinkApplicationHost _host;

    [ObservableProperty] private string _selectedStorageRoot = "Download";
    [ObservableProperty] private string _currentRelativePath = "";
    [ObservableProperty] private string _clipboardDraftText = "";
    [ObservableProperty] private string _incomingFolderDisplay = "";

    public IReadOnlyList<string> StorageRoots { get; } =
        ["Download", "DCIM", "Pictures", "Documents", "Music", "Movies", "InternalShared"];

    public ObservableCollection<RemoteStorageEntry> RemoteEntries { get; } = [];
    public ObservableCollection<FileTransferJob> TransferJobs { get; } = [];
    public ObservableCollection<ClipboardEntry> ClipboardHistory { get; } = [];

    public FilesAndClipboardViewModel(NexLinkApplicationHost host)
    {
        _host = host;
        _incomingFolderDisplay = _host.Transfers.DefaultIncomingDirectory;

        _host.RemoteDirectoryLoaded += (_, listing) =>
        {
            System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                CurrentRelativePath = listing.RelativePath;
                RemoteEntries.Clear();
                foreach (var e in listing.Entries) RemoteEntries.Add(e);
            });
        };

        _host.Transfers.TransferUpdated += (_, _) => RefreshTransfers();
    }

    partial void OnSelectedStorageRootChanged(string value)
    {
        CurrentRelativePath = "";
        _ = RequestRemoteDirectoryAsync();
    }

    public async Task RefreshAllAsync(bool requestRemoteDir = false)
    {
        IncomingFolderDisplay = _host.Transfers.DefaultIncomingDirectory;
        RefreshTransfers();
        await RefreshClipboardHistoryAsync();
        if (requestRemoteDir)
        {
            await RequestRemoteDirectoryAsync();
        }
    }

    public void RefreshTransfers()
    {
        var liveJobs = _host.Transfers.ActiveAndRecentJobs;
        System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            TransferJobs.Clear();
            foreach (var j in liveJobs) TransferJobs.Add(j);
        });
    }

    public async Task RefreshClipboardHistoryAsync()
    {
        var history = await _host.Repository.GetClipboardHistoryAsync(40);
        System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            ClipboardHistory.Clear();
            foreach (var h in history) ClipboardHistory.Add(h);
        });
    }

    [RelayCommand]
    public async Task RequestRemoteDirectoryAsync()
    {
        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.FsListRequest,
                _host.Identity.DeviceId,
                new FsListRequestPayload(SelectedStorageRoot, CurrentRelativePath),
                targetDeviceId: session.DeviceId));
        }
    }

    [RelayCommand]
    private async Task OpenOrDownloadRemoteEntryAsync(RemoteStorageEntry? entry)
    {
        if (entry is null) return;
        if (entry.IsDirectory)
        {
            CurrentRelativePath = entry.RelativePath;
            await RequestRemoteDirectoryAsync();
            return;
        }

        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.DeviceCommand,
                _host.Identity.DeviceId,
                new DeviceCommandPayload("download_file", $"{entry.RootCategory}:{entry.RelativePath}"),
                targetDeviceId: session.DeviceId));
        }
    }

    [RelayCommand]
    private async Task NavigateParentFolderAsync()
    {
        if (string.IsNullOrWhiteSpace(CurrentRelativePath)) return;
        int idx = CurrentRelativePath.Replace('\\', '/').LastIndexOf('/');
        CurrentRelativePath = idx <= 0 ? "" : CurrentRelativePath[..idx];
        await RequestRemoteDirectoryAsync();
    }

    [RelayCommand]
    private async Task PickAndUploadFilesAsync()
    {
        var session = _host.Mesh.ActiveSession;
        if (session is null || !session.IsConnected) return;

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select Files to Send via NEXLINK",
            Multiselect = true
        };
        if (dlg.ShowDialog() == true && dlg.FileNames.Length > 0)
        {
            await _host.Transfers.EnqueueUploadFilesOrFoldersAsync(session, dlg.FileNames);
            RefreshTransfers();
        }
    }

    [RelayCommand]
    private async Task PickAndUploadFolderAsync()
    {
        var session = _host.Mesh.ActiveSession;
        if (session is null || !session.IsConnected) return;

        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Select Folder to Transfer to Phone"
        };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            await _host.Transfers.EnqueueUploadFilesOrFoldersAsync(session, [dlg.FolderName]);
            RefreshTransfers();
        }
    }

    public async Task HandleDroppedPathsAsync(IEnumerable<string> droppedPaths)
    {
        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await _host.Transfers.EnqueueUploadFilesOrFoldersAsync(session, droppedPaths);
            RefreshTransfers();
        }
    }

    [RelayCommand]
    private void PauseTransfer(FileTransferJob? job)
    {
        if (job is not null) _host.Transfers.PauseTransfer(job.TransferId);
    }

    [RelayCommand]
    private void CancelTransfer(FileTransferJob? job)
    {
        if (job is not null) _host.Transfers.CancelTransfer(job.TransferId);
    }

    [RelayCommand]
    private void OpenIncomingFolder()
    {
        Directory.CreateDirectory(_host.Transfers.DefaultIncomingDirectory);
        Process.Start(new ProcessStartInfo
        {
            FileName = _host.Transfers.DefaultIncomingDirectory,
            UseShellExecute = true
        });
    }

    [RelayCommand]
    private void PushCurrentClipboardToPhone()
    {
        _host.Clipboard.TryCaptureCurrentClipboard("Windows PC (Manual Push)");
    }

    [RelayCommand]
    private async Task SendCustomTextClipboardAsync()
    {
        if (string.IsNullOrWhiteSpace(ClipboardDraftText)) return;
        System.Windows.Clipboard.SetText(ClipboardDraftText.Trim());
        _host.Clipboard.TryCaptureCurrentClipboard("Windows PC");
        ClipboardDraftText = "";
        await RefreshClipboardHistoryAsync();
    }

    [RelayCommand]
    private void RestoreClipboardItem(ClipboardEntry? item)
    {
        if (item is not null)
            _host.Clipboard.ApplyIncomingClipboardEntry(item);
    }

    [RelayCommand]
    private async Task ClearClipboardHistoryAsync()
    {
        await _host.Repository.ClearClipboardHistoryAsync(keepPinned: true);
        await RefreshClipboardHistoryAsync();
    }
}

public sealed partial class GalleryTileViewModel : ObservableObject
{
    public MediaGalleryItem Item { get; }
    [ObservableProperty] private string? _thumbnailBase64;

    public GalleryTileViewModel(MediaGalleryItem item)
    {
        Item = item;
        _thumbnailBase64 = item.ThumbnailBase64;
    }

    public string FileName => Item.FileName;
    public string DimensionsText => Item.Width > 0 ? $"{Item.Width}x{Item.Height}" : (Item.IsVideo ? "Video" : "Photo");
    public string DateText => Item.DateTakenUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public long SizeBytes => Item.SizeBytes;
    public bool IsVideo => Item.IsVideo;
}

public sealed partial class PhotosAndMediaViewModel : ObservableObject
{
    private readonly NexLinkApplicationHost _host;

    [ObservableProperty] private string _searchQuery = "";
    [ObservableProperty] private string _mediaTypeFilter = "All";
    [ObservableProperty] private bool _isGridLayout = true;
    [ObservableProperty] private GalleryTileViewModel? _lightboxItem;
    [ObservableProperty] private ActiveMediaSession _mediaSession = new();
    [ObservableProperty] private int _phoneMediaVolume = 65;
    [ObservableProperty] private string _pcSpeakerSinkStatus = "Select your Bluetooth phone (e.g. 'M'), turn ON Bluetooth on your phone, and click Connect.";
    [ObservableProperty] private string? _selectedBtSourceName;

    private readonly List<GalleryTileViewModel> _allLoadedTiles = [];
    public ObservableCollection<GalleryTileViewModel> FilteredGallery { get; } = [];
    public ObservableCollection<string> AvailableBtSourceNames { get; } = [];

    public PhotosAndMediaViewModel(NexLinkApplicationHost host)
    {
        _host = host;

        _host.GalleryItemsReceived += (_, items) =>
        {
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                _allLoadedTiles.Clear();
                foreach (var m in items.OrderByDescending(x => x.DateTakenUtc))
                    _allLoadedTiles.Add(new GalleryTileViewModel(m));
                ApplyGalleryFilter();
            });
            _ = RequestVisibleThumbnailsAsync();
        };

        _host.GalleryThumbnailReceived += (_, data) =>
        {
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                var tile = _allLoadedTiles.FirstOrDefault(x => x.Item.MediaId == data.MediaId);
                if (tile is not null && !string.IsNullOrWhiteSpace(data.JpegBase64))
                    tile.ThumbnailBase64 = data.JpegBase64;
            });
        };

        _host.Bluetooth.BluetoothAudioStatusChanged += (_, msg) =>
        {
            System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => PcSpeakerSinkStatus = msg);
        };
    }

    partial void OnSearchQueryChanged(string value) => ApplyGalleryFilter();
    partial void OnMediaTypeFilterChanged(string value) => ApplyGalleryFilter();

    public void RefreshMediaState()
    {
        MediaSession = _host.CurrentMedia;
        PcSpeakerSinkStatus = _host.Bluetooth.IsA2dpAudioSinkActive
            ? $"Streaming Phone Audio from '{_host.Bluetooth.ActiveAudioSinkDeviceName}' -> PC Headset"
            : "Turn ON Bluetooth on your phone, then click 'Toggle PC Speaker Sink' below.";
        _ = LoadBtSourceNamesAsync();
    }

    private async Task LoadBtSourceNamesAsync()
    {
        var names = await _host.Bluetooth.GetA2dpAudioSourceNamesAsync();
        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp is null) return;
        await disp.InvokeAsync(() =>
        {
            string? prev = SelectedBtSourceName;
            AvailableBtSourceNames.Clear();
            foreach (var n in names) AvailableBtSourceNames.Add(n);
            if (!string.IsNullOrWhiteSpace(prev) && AvailableBtSourceNames.Contains(prev))
                SelectedBtSourceName = prev;
            else
                SelectedBtSourceName = AvailableBtSourceNames.FirstOrDefault(n => string.Equals(n, "M", StringComparison.OrdinalIgnoreCase))
                                       ?? AvailableBtSourceNames.FirstOrDefault();
        });
    }

    private void ApplyGalleryFilter()
    {
        FilteredGallery.Clear();
        foreach (var tile in _allLoadedTiles)
        {
            if (MediaTypeFilter == "Photos" && tile.IsVideo) continue;
            if (MediaTypeFilter == "Videos" && !tile.IsVideo) continue;
            if (!string.IsNullOrWhiteSpace(SearchQuery) &&
                !tile.FileName.Contains(SearchQuery.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            FilteredGallery.Add(tile);
        }
    }

    private async Task RequestVisibleThumbnailsAsync()
    {
        if (_host.Mesh.ActiveSession is not { IsConnected: true } session) return;
        foreach (var tile in _allLoadedTiles.Where(t => string.IsNullOrWhiteSpace(t.ThumbnailBase64)).Take(48))
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.GalleryThumbnailRequest,
                _host.Identity.DeviceId,
                new GalleryThumbnailRequestPayload(tile.Item.MediaId, 280),
                targetDeviceId: session.DeviceId));
        }
    }

    [RelayCommand]
    public async Task RequestPhoneGalleryAsync()
    {
        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.GalleryListRequest,
                _host.Identity.DeviceId,
                new GalleryListRequestPayload(0, 80),
                targetDeviceId: session.DeviceId));
        }
    }

    [RelayCommand]
    private void ToggleGalleryLayout() => IsGridLayout = !IsGridLayout;

    [RelayCommand]
    private void OpenLightbox(GalleryTileViewModel? tile) => LightboxItem = tile;

    [RelayCommand]
    private void CloseLightbox() => LightboxItem = null;

    [RelayCommand]
    private async Task DownloadFullMediaAsync(GalleryTileViewModel? tile)
    {
        tile ??= LightboxItem;
        if (tile is null || _host.Mesh.ActiveSession is not { IsConnected: true } session) return;

        await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
            MessageTypes.GalleryDownloadRequest,
            _host.Identity.DeviceId,
            new GalleryDownloadRequestPayload(tile.Item.MediaId),
            targetDeviceId: session.DeviceId));
    }

    [RelayCommand]
    private void CopyThumbnailToClipboard(GalleryTileViewModel? tile)
    {
        tile ??= LightboxItem;
        if (tile?.ThumbnailBase64 is null) return;
        try
        {
            byte[] bytes = Convert.FromBase64String(tile.ThumbnailBase64);
            using var ms = new MemoryStream(bytes);
            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            System.Windows.Clipboard.SetImage(bmp);
        }
        catch
        {
        }
    }

    [RelayCommand]
    private async Task SendMediaCommandAsync(string? cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd) || _host.Mesh.ActiveSession is not { IsConnected: true } session)
            return;

        await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
            MessageTypes.MediaSessionCommand,
            _host.Identity.DeviceId,
            new DeviceCommandPayload(cmd),
            targetDeviceId: session.DeviceId));
    }

    [RelayCommand]
    private async Task ApplyPhoneVolumeAsync()
    {
        if (_host.Mesh.ActiveSession is not { IsConnected: true } session) return;
        await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
            MessageTypes.DeviceCommand,
            _host.Identity.DeviceId,
            new DeviceCommandPayload("volume_set", NumericValue: PhoneMediaVolume),
            targetDeviceId: session.DeviceId));
    }

    [RelayCommand]
    private async Task TogglePcSpeakerSinkAsync()
    {
        if (_host.Bluetooth.IsA2dpAudioSinkActive)
        {
            _host.Bluetooth.DisconnectA2dpSink();
            PcSpeakerSinkStatus = "PC Bluetooth Speaker Sink: Disconnected";
            return;
        }

        // Ask connected phone to turn ON Bluetooth if it is currently off
        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.DeviceCommand,
                _host.Identity.DeviceId,
                new DeviceCommandPayload("bluetooth_enable"),
                targetDeviceId: session.DeviceId));
        }

        string targetName = !string.IsNullOrWhiteSpace(SelectedBtSourceName)
            ? SelectedBtSourceName!
            : (_host.Mesh.ActiveSession?.DeviceName ?? "");

        PcSpeakerSinkStatus = $"Connecting PC Audio Sink to '{targetName}' (make sure Bluetooth is ON on your phone)...";
        var (_, msg) = await _host.Bluetooth.EnablePcBluetoothSpeakerSinkAsync(targetName);
        PcSpeakerSinkStatus = msg;
    }
}

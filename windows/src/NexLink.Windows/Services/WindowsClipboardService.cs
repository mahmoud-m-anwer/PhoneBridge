using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using NexLink.Core.Models;

namespace NexLink.Windows.Services;

public sealed partial class WindowsClipboardService : IDisposable
{
    private const int WmClipboardUpdate = 0x031D;

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AddClipboardFormatListener(IntPtr hwnd);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveClipboardFormatListener(IntPtr hwnd);

    private HwndSource? _hwndSource;
    private string _lastAppliedRemoteHash = "";
    private string _lastObservedLocalHash = "";

    public bool AutoSyncOutboundEnabled { get; set; } = true;

    public event EventHandler<ClipboardEntry>? LocalClipboardCaptured;

    public void AttachToWindow(Window window)
    {
        var helper = new WindowInteropHelper(window);
        if (helper.Handle == IntPtr.Zero) return;

        _hwndSource = HwndSource.FromHwnd(helper.Handle);
        _hwndSource?.AddHook(WndProc);
        AddClipboardFormatListener(helper.Handle);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmClipboardUpdate && AutoSyncOutboundEnabled)
        {
            TryCaptureCurrentClipboard("Windows PC");
        }
        return IntPtr.Zero;
    }

    public ClipboardEntry? TryCaptureCurrentClipboard(string originName)
    {
        try
        {
            if (System.Windows.Clipboard.ContainsText())
            {
                string text = System.Windows.Clipboard.GetText();
                if (string.IsNullOrWhiteSpace(text)) return null;

                string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
                if (hash == _lastAppliedRemoteHash || hash == _lastObservedLocalHash)
                    return null;

                _lastObservedLocalHash = hash;
                var entry = new ClipboardEntry
                {
                    Id = Guid.NewGuid().ToString("N"),
                    DeviceId = "local-windows",
                    OriginDeviceName = originName,
                    ContentType = "text/plain",
                    TextContent = text,
                    Sha256Hash = hash,
                    CapturedAtUtc = DateTimeOffset.UtcNow
                };
                LocalClipboardCaptured?.Invoke(this, entry);
                return entry;
            }

            if (System.Windows.Clipboard.ContainsImage())
            {
                BitmapSource? bmp = System.Windows.Clipboard.GetImage();
                if (bmp is null) return null;

                using var ms = new MemoryStream();
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bmp));
                encoder.Save(ms);
                byte[] pngBytes = ms.ToArray();

                string hash = Convert.ToHexString(SHA256.HashData(pngBytes));
                if (hash == _lastAppliedRemoteHash || hash == _lastObservedLocalHash)
                    return null;

                _lastObservedLocalHash = hash;
                var entry = new ClipboardEntry
                {
                    Id = Guid.NewGuid().ToString("N"),
                    DeviceId = "local-windows",
                    OriginDeviceName = originName,
                    ContentType = "image/png",
                    ImagePngBytes = pngBytes,
                    Sha256Hash = hash,
                    CapturedAtUtc = DateTimeOffset.UtcNow
                };
                LocalClipboardCaptured?.Invoke(this, entry);
                return entry;
            }
        }
        catch
        {
            // Clipboard temporarily locked by another Win32 process
        }
        return null;
    }

    public void ApplyIncomingClipboardEntry(ClipboardEntry entry)
    {
        _lastAppliedRemoteHash = entry.Sha256Hash;
        System.Windows.Application.Current?.Dispatcher.Invoke(() =>
        {
            try
            {
                if (entry.ContentType == "text/plain" && !string.IsNullOrEmpty(entry.TextContent))
                {
                    System.Windows.Clipboard.SetText(entry.TextContent);
                }
                else if (entry.ContentType == "image/png" && entry.ImagePngBytes is { Length: > 0 })
                {
                    using var ms = new MemoryStream(entry.ImagePngBytes);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    System.Windows.Clipboard.SetImage(bmp);
                }
            }
            catch
            {
            }
        });
    }

    public void Dispose()
    {
        if (_hwndSource is not null)
        {
            RemoveClipboardFormatListener(_hwndSource.Handle);
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
    }
}

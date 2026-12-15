using System.Drawing;
using System.Threading;
using System.Windows;
using System.Windows.Forms;
using Microsoft.Extensions.DependencyInjection;
using NexLink.Windows.Overlays;
using NexLink.Windows.Services;
using NexLink.Windows.ViewModels;

namespace NexLink.Windows;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\PhoneBridge_SingleInstance_Mutex_v1";
    private const string ActivateWindowEventName = @"Local\PhoneBridge_ActivateWindow_Event_v1";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _activateEvent;
    private CancellationTokenSource? _ipcCts;
    private ServiceProvider? _services;
    private MainWindow? _mainWindow;
    private NotifyIcon? _trayIcon;
    private IncomingCallWindow? _activeCallOverlay;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            // Another PhoneBridge instance is already running (e.g. minimized or in System Tray) -> wake its window and exit cleanly!
            try
            {
                using var existingEvent = EventWaitHandle.OpenExisting(ActivateWindowEventName);
                existingEvent.Set();
            }
            catch
            {
            }
            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown();
            return;
        }

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateWindowEventName);
        _ipcCts = new CancellationTokenSource();
        _ = ListenForSecondInstanceActivationAsync(_activateEvent, _ipcCts.Token);

        var sc = new ServiceCollection();
        sc.AddSingleton<NexLinkApplicationHost>();
        sc.AddSingleton<MainShellViewModel>();
        sc.AddSingleton<MainWindow>();
        _services = sc.BuildServiceProvider();

        var host = _services.GetRequiredService<NexLinkApplicationHost>();
        var shellVm = _services.GetRequiredService<MainShellViewModel>();

        // Load SQLite settings & active theme (~30ms) so MainWindow renders on-screen INSTANTLY (<0.4s)
        // before WinRT Bluetooth / ADB / LAN discovery hardware enumeration runs!
        await host.InitializeCoreThemeAsync();

        var mainWin = _services.GetRequiredService<MainWindow>();
        _mainWindow = mainWin;
        MainWindow = mainWin;
        BringMainWindowToFront();

        InitializeSystemTray(shellVm);

        try
        {
            await host.StartAsync();
            await shellVm.InitializeUiStateAsync();
        }
        catch (Exception ex)
        {
            shellVm.ShowEphemeralToast($"Startup notice: {ex.Message}");
        }

        host.NotificationBannerRequested += async (_, notif) =>
        {
            var rules = await host.Repository.GetAppNotificationRulesAsync();
            var rule = rules.FirstOrDefault(r => r.PackageName.Equals(notif.PackageName, StringComparison.OrdinalIgnoreCase));
            bool mask = host.AutomationEngine.ShouldMaskNotificationContent(notif, rule, host.ThemeEngine.Current.GlobalNotificationPrivacy);

            Dispatcher.Invoke(() =>
            {
                var banner = new NotificationBannerWindow(host, notif, mask);
                banner.Show();
            });
        };

        host.ActiveCallChanged += (_, call) =>
        {
            Dispatcher.Invoke(() =>
            {
                if (call is null)
                {
                    _activeCallOverlay?.Close();
                    _activeCallOverlay = null;
                    return;
                }

                if (_activeCallOverlay is { IsLoaded: true })
                {
                    _activeCallOverlay.BindCall(call);
                    if (!_activeCallOverlay.IsVisible)
                        _activeCallOverlay.Show();
                }
                else
                {
                    _activeCallOverlay = new IncomingCallWindow(host, call);
                    _activeCallOverlay.Closed += (_, _) => _activeCallOverlay = null;
                    _activeCallOverlay.Show();
                }
            });
        };
    }

    private void InitializeSystemTray(MainShellViewModel shellVm)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open PhoneBridge", null, (_, _) => Dispatcher.Invoke(BringMainWindowToFront));
        menu.Items.Add("Ring Phone", null, (_, _) => shellVm.SettingsAndDevicesVm.RingPhoneCommand.Execute(null));
        menu.Items.Add("Toggle Focus Mode", null, (_, _) => shellVm.ToggleFocusModeCommand.Execute(null));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit PhoneBridge", null, (_, _) => Dispatcher.Invoke(() =>
        {
            if (_mainWindow is not null) _mainWindow.AllowPermanentClose = true;
            Shutdown();
        }));

        Icon trayIco = SystemIcons.Application;
        try
        {
            var streamInfo = GetResourceStream(new Uri("pack://application:,,,/Assets/PhoneBridge.ico"));
            if (streamInfo?.Stream is not null)
            {
                trayIco = new Icon(streamInfo.Stream);
            }
        }
        catch
        {
        }

        _trayIcon = new NotifyIcon
        {
            Text = "PhoneBridge — Android & Windows Bridge",
            Icon = trayIco,
            Visible = true,
            ContextMenuStrip = menu
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(BringMainWindowToFront);
    }

    private void BringMainWindowToFront()
    {
        var win = _mainWindow ?? MainWindow;
        if (win is null) return;
        win.Show();
        if (win.WindowState == WindowState.Minimized)
            win.WindowState = WindowState.Normal;
        win.Topmost = true;
        win.Topmost = false;
        win.Activate();
        win.Focus();
    }

    private async Task ListenForSecondInstanceActivationAsync(EventWaitHandle handle, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            bool signaled = await Task.Run(() =>
            {
                try { return handle.WaitOne(1000); }
                catch { return false; }
            });
            if (signaled && !ct.IsCancellationRequested)
            {
                await Dispatcher.InvokeAsync(BringMainWindowToFront);
            }
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_ipcCts is not null)
        {
            await _ipcCts.CancelAsync();
            _ipcCts.Dispose();
        }
        _activateEvent?.Dispose();
        if (_instanceMutex is not null)
        {
            try { _instanceMutex.ReleaseMutex(); } catch { }
            _instanceMutex.Dispose();
            _instanceMutex = null;
        }
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        if (_services is not null)
        {
            var host = _services.GetRequiredService<NexLinkApplicationHost>();
            await host.DisposeAsync();
            await _services.DisposeAsync();
        }
        base.OnExit(e);
    }
}

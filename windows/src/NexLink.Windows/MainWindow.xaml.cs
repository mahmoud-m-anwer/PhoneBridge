using System.ComponentModel;
using System.Windows;
using NexLink.Windows.Themes;
using NexLink.Windows.ViewModels;

namespace NexLink.Windows;

public partial class MainWindow : Window
{
    private readonly MainShellViewModel _vm;
    public bool AllowPermanentClose { get; set; }

    public MainWindow(MainShellViewModel viewModel)
    {
        InitializeComponent();
        _vm = viewModel;
        DataContext = viewModel;

        SourceInitialized += (_, _) =>
        {
            viewModel.Host.Clipboard.AttachToWindow(this);
        };

        Loaded += (_, _) =>
        {
            if (_vm.ShowOnboarding)
            {
                NexMotion.PlayModalEntrance(OnboardingCard, _vm.Host.ThemeEngine.Current.Animation);
            }
        };

        _vm.PropertyChanged += OnViewModelPropertyChanged;
        _vm.Host.ThemeEngine.ThemeChanged += OnThemeChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var intensity = _vm.Host.ThemeEngine.Current.Animation;

        switch (e.PropertyName)
        {
            case nameof(MainShellViewModel.CurrentRoute):
                UIElement? activeView = _vm.CurrentRoute switch
                {
                    "Overview" => ViewOverview,
                    "Notifications" => ViewNotifications,
                    "Calls" => ViewCalls,
                    "Messages" => ViewMessages,
                    "Contacts" => ViewContacts,
                    "Photos" => ViewPhotos,
                    "Files" => ViewFiles,
                    "Mirroring" => ViewMirroring,
                    "MediaControl" => ViewMediaControl,
                    "DeviceManagement" => ViewDeviceManagement,
                    "Settings" => ViewSettings,
                    _ => null
                };
                NexMotion.PlayViewEntrance(activeView, intensity);
                break;

            case nameof(MainShellViewModel.ToastMessage):
                if (!string.IsNullOrWhiteSpace(_vm.ToastMessage))
                {
                    NexMotion.PlayToastEntrance(ToastBanner, intensity);
                }
                break;

            case nameof(MainShellViewModel.PendingPairingChallenge):
                if (_vm.PendingPairingChallenge is not null)
                {
                    NexMotion.PlayModalEntrance(SasPairingCard, intensity);
                }
                break;

            case nameof(MainShellViewModel.ShowOnboarding):
                if (_vm.ShowOnboarding)
                {
                    NexMotion.PlayModalEntrance(OnboardingCard, intensity);
                }
                break;
        }
    }

    private void OnThemeChanged(object? sender, NexLink.Core.Models.ThemeCustomization cfg)
    {
        Dispatcher.InvokeAsync(() => NexMotion.PlayThemeMorph(ShellMorphRoot, cfg.Animation));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowPermanentClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    private void MinimizeBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeBtn_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseBtn_Click(object sender, RoutedEventArgs e)
    {
        AllowPermanentClose = true;
        Close();
    }
}

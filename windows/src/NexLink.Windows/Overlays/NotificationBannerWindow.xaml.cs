using System.Windows;
using NexLink.Core.Models;
using NexLink.Core.Protocol;
using NexLink.Windows.Services;

namespace NexLink.Windows.Overlays;

public partial class NotificationBannerWindow : Window
{
    private readonly NexLinkApplicationHost _host;
    private readonly PhoneNotification _notification;

    public NotificationBannerWindow(NexLinkApplicationHost host, PhoneNotification notification, bool maskContent)
    {
        InitializeComponent();
        _host = host;
        _notification = notification;

        AppNameText.Text = notification.AppName;
        TitleText.Text = maskContent ? "Private Notification" : (string.IsNullOrWhiteSpace(notification.Title) ? notification.AppName : notification.Title);
        BodyText.Text = maskContent ? "Content hidden by NEXLINK Privacy Mode" : notification.Content;
        ReplyPanel.Visibility = (notification.SupportsReply && !maskContent) ? Visibility.Visible : Visibility.Collapsed;

        Loaded += (_, _) =>
        {
            var workArea = SystemParameters.WorkArea;
            Left = workArea.Right - Width - 12;
            Top = workArea.Bottom - ActualHeight - 12;
            Themes.NexMotion.PlayOverlayEntrance(RootBannerCard, _host.ThemeEngine.Current.Animation);
            _ = AutoCloseAfterDelayAsync();
        };
    }

    private async Task AutoCloseAfterDelayAsync()
    {
        await Task.Delay(7000);
        if (IsLoaded && !QuickReplyBox.IsKeyboardFocused)
            Close();
    }

    private async void SendReply_Click(object sender, RoutedEventArgs e)
    {
        string text = QuickReplyBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(text)) return;

        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.NotificationReply,
                _host.Identity.DeviceId,
                new NotificationReplyPayload(_notification.NotificationKey, text),
                targetDeviceId: session.DeviceId));
        }
        Close();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}

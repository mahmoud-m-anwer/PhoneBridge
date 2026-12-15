using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using NexLink.Core.Models;
using NexLink.Core.Protocol;
using NexLink.Windows.Services;

namespace NexLink.Windows.Overlays;

public partial class IncomingCallWindow : Window
{
    private readonly NexLinkApplicationHost _host;
    private readonly DispatcherTimer _durationTimer;
    private ActiveCallSession _call;
    private bool _speakerOn;
    private bool _muted;

    public IncomingCallWindow(NexLinkApplicationHost host, ActiveCallSession call)
    {
        InitializeComponent();
        _host = host;
        _call = call;

        _durationTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _durationTimer.Tick += (_, _) => UpdateTimerDisplay();

        BindCall(call);

        Loaded += (_, _) =>
        {
            var workArea = SystemParameters.WorkArea;
            Left = workArea.Right - Width - 18;
            Top = 26;
            var intensity = _host.ThemeEngine.Current.Animation;
            Themes.NexMotion.PlayOverlayEntrance(RootCallCard, intensity);
            if (_call.State == CallStateKind.IncomingRinging)
            {
                Themes.NexMotion.StartCallRingPulse(CallerAvatarBadge, intensity);
            }
            _durationTimer.Start();
        };

        Closed += (_, _) => _durationTimer.Stop();
    }

    public void BindCall(ActiveCallSession call)
    {
        _call = call;
        bool isRinging = call.State == CallStateKind.IncomingRinging;
        bool isDialing = call.State == CallStateKind.OutgoingDialing;

        CallStateLabel.Text = isRinging
            ? "INCOMING CALL — RINGING..."
            : isDialing
                ? "OUTGOING CALL — DIALING..."
                : "ACTIVE PHONE CALL";

        CallerNameText.Text = string.IsNullOrWhiteSpace(call.ContactName) ? call.PhoneNumber : call.ContactName;
        CallerNumberText.Text = call.PhoneNumber;

        AnswerBtn.Visibility = isRinging ? Visibility.Visible : Visibility.Collapsed;
        AnswerCol.Width = isRinging ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        SpacerCol.Width = isRinging ? new GridLength(10) : new GridLength(0);

        DeclineBtnLabel.Text = isRinging ? "Decline Call" : "End Call";
        CallTimerBadge.Visibility = isRinging ? Visibility.Collapsed : Visibility.Visible;
        UpdateTimerDisplay();
    }

    private void UpdateTimerDisplay()
    {
        var anchor = _call.ConnectedAtUtc ?? _call.StartedAtUtc;
        var elapsed = DateTimeOffset.UtcNow - anchor;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        CallTimerText.Text = elapsed.TotalHours >= 1
            ? $"{(int)elapsed.TotalHours:D2}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}"
            : $"{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void MinimizeOverlay_Click(object sender, RoutedEventArgs e) => Hide();

    private async void SpeakerBtn_Click(object sender, RoutedEventArgs e)
    {
        _speakerOn = !_speakerOn;
        SpeakerBtn.Content = _speakerOn ? "Phone Speaker: ON" : "Phone Speaker: OFF";
        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.DeviceCommand,
                _host.Identity.DeviceId,
                new DeviceCommandPayload("speaker_toggle"),
                targetDeviceId: session.DeviceId));
        }
    }

    private async void MuteBtn_Click(object sender, RoutedEventArgs e)
    {
        _muted = !_muted;
        MuteBtn.Content = _muted ? "Mute Mic: ON" : "Mute Mic: OFF";
        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.CallCommand,
                _host.Identity.DeviceId,
                new CallCommandPayload("mute_toggle", CallId: _call.CallId),
                targetDeviceId: session.DeviceId));
        }
    }

    private async void AnswerBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.CallCommand,
                _host.Identity.DeviceId,
                new CallCommandPayload("answer", CallId: _call.CallId),
                targetDeviceId: session.DeviceId));
        }
        _call.State = CallStateKind.Active;
        _call.ConnectedAtUtc = DateTimeOffset.UtcNow;
        BindCall(_call);
    }

    private async void DeclineBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.EndOrRejectActiveCallAsync();
        Close();
    }
}

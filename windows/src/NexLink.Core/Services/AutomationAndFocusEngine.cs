using NexLink.Core.Models;

namespace NexLink.Core.Services;

public sealed class AutomationAndFocusEngine
{
    private readonly INexLinkRepository _repository;
    private FocusSessionState _focusState = new();
    private DeviceProfile _activeProfile = CreateDefaultProfiles()[0];

    public event EventHandler<FocusSessionState>? FocusStateChanged;
    public event EventHandler<DeviceProfile>? ActiveProfileChanged;
    public event EventHandler<(AutomationRule Rule, string Detail)>? AutomationTriggered;

    public AutomationAndFocusEngine(INexLinkRepository repository)
    {
        _repository = repository;
    }

    public FocusSessionState CurrentFocus => _focusState;
    public DeviceProfile ActiveProfile => _activeProfile;

    public static IReadOnlyList<DeviceProfile> CreateDefaultProfiles() =>
    [
        new DeviceProfile
        {
            ProfileId = "personal",
            Name = "Personal",
            Description = "Balanced everyday notifications, sound alerts, and instant media sync.",
            MuteNotifications = false,
            HideNotificationContent = false,
            EnableNotificationSound = true,
            LinkedTheme = NexLinkThemeId.NexLinkDark
        },
        new DeviceProfile
        {
            ProfileId = "work",
            Name = "Work",
            Description = "Prioritizes productivity apps, silences non-work chimes, and applies Business clarity.",
            MuteNotifications = false,
            HideNotificationContent = false,
            EnableNotificationSound = false,
            WhitelistedPackages = ["com.Slack", "com.microsoft.teams", "com.google.android.gm", "com.google.android.apps.messaging"],
            LinkedTheme = NexLinkThemeId.Business
        },
        new DeviceProfile
        {
            ProfileId = "gaming",
            Name = "Gaming",
            Description = "Suppresses popup banners and notification sounds during full-screen sessions.",
            MuteNotifications = true,
            HideNotificationContent = false,
            EnableNotificationSound = false,
            LinkedTheme = NexLinkThemeId.Gaming
        },
        new DeviceProfile
        {
            ProfileId = "presentation",
            Name = "Presentation",
            Description = "Strict privacy mode: hides sensitive notification bodies and silences all alerts.",
            MuteNotifications = true,
            HideNotificationContent = true,
            EnableNotificationSound = false,
            LinkedTheme = NexLinkThemeId.Minimal
        }
    ];

    public async Task InitializeDefaultsAsync(CancellationToken ct = default)
    {
        var existingProfiles = await _repository.GetDeviceProfilesAsync(ct);
        if (existingProfiles.Count == 0)
        {
            foreach (var profile in CreateDefaultProfiles())
            {
                await _repository.UpsertDeviceProfileAsync(profile, ct);
            }
            existingProfiles = await _repository.GetDeviceProfilesAsync(ct);
        }

        string? savedProfileId = await _repository.GetSettingAsync<string>("active_profile_id", "personal", ct);
        _activeProfile = existingProfiles.FirstOrDefault(p => p.ProfileId == savedProfileId) ?? existingProfiles[0];

        var existingRules = await _repository.GetAutomationRulesAsync(ct);
        if (existingRules.Count == 0)
        {
            string defaultDownloads = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads",
                "NEXLINK");

            var starterRules = new[]
            {
                new AutomationRule
                {
                    RuleId = "rule-low-battery",
                    Name = "Alert when phone battery drops below 15%",
                    IsEnabled = true,
                    UserConfirmedPermission = true,
                    Trigger = AutomationTriggerKind.BatteryBelowThreshold,
                    TriggerParameter = "15",
                    Action = AutomationActionKind.ShowSystemAlert,
                    ActionParameter = "Phone battery is critically low (<15%). Connect a charger soon."
                },
                new AutomationRule
                {
                    RuleId = "rule-connect-dashboard",
                    Name = "Open Overview dashboard when phone connects",
                    IsEnabled = true,
                    UserConfirmedPermission = true,
                    Trigger = AutomationTriggerKind.PhoneConnected,
                    TriggerParameter = "*",
                    Action = AutomationActionKind.NavigateToOverview,
                    ActionParameter = "Overview"
                },
                new AutomationRule
                {
                    RuleId = "rule-gaming-mute",
                    Name = "Silence notification sounds when Gaming profile starts",
                    IsEnabled = true,
                    UserConfirmedPermission = true,
                    Trigger = AutomationTriggerKind.ProfileActivated,
                    TriggerParameter = "gaming",
                    Action = AutomationActionKind.MuteDesktopNotificationSound,
                    ActionParameter = "true"
                },
                new AutomationRule
                {
                    RuleId = "rule-incoming-files",
                    Name = "Route incoming files to NEXLINK Downloads folder",
                    IsEnabled = true,
                    UserConfirmedPermission = true,
                    Trigger = AutomationTriggerKind.FileReceived,
                    TriggerParameter = "*",
                    Action = AutomationActionKind.SaveIncomingFilesToFolder,
                    ActionParameter = defaultDownloads
                }
            };

            foreach (var rule in starterRules)
            {
                await _repository.UpsertAutomationRuleAsync(rule, ct);
            }
        }
    }

    public async Task ActivateProfileAsync(string profileId, CancellationToken ct = default)
    {
        var profiles = await _repository.GetDeviceProfilesAsync(ct);
        var match = profiles.FirstOrDefault(p => p.ProfileId.Equals(profileId, StringComparison.OrdinalIgnoreCase));
        if (match is null) return;

        _activeProfile = match;
        await _repository.SaveSettingAsync("active_profile_id", match.ProfileId, ct);
        ActiveProfileChanged?.Invoke(this, match);

        await EvaluateTriggerAsync(AutomationTriggerKind.ProfileActivated, match.ProfileId, ct);
    }

    public void StartFocusSession(int durationMinutes, IEnumerable<string>? whitelistedPackages = null, bool allowCalls = true)
    {
        int clamped = Math.Clamp(durationMinutes, 5, 480);
        var now = DateTimeOffset.UtcNow;
        _focusState = new FocusSessionState
        {
            IsActive = true,
            StartedAtUtc = now,
            EndsAtUtc = now.AddMinutes(clamped),
            PlannedMinutes = clamped,
            AllowCalls = allowCalls,
            WhitelistedPackages = whitelistedPackages?.ToList() ?? []
        };
        FocusStateChanged?.Invoke(this, _focusState);
    }

    public void StopFocusSession()
    {
        _focusState = new FocusSessionState { IsActive = false };
        FocusStateChanged?.Invoke(this, _focusState);
    }

    public bool ShouldSuppressNotificationBanner(string packageName, AppNotificationRule? appRule)
    {
        if (appRule is { IsMuted: true } or { ShowBanner: false })
            return true;

        if (_focusState.IsActive)
        {
            if (_focusState.EndsAtUtc is { } end && DateTimeOffset.UtcNow >= end)
            {
                StopFocusSession();
            }
            else if (!_focusState.WhitelistedPackages.Contains(packageName, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (_activeProfile.MuteNotifications &&
            !_activeProfile.WhitelistedPackages.Contains(packageName, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    public bool ShouldMaskNotificationContent(PhoneNotification notification, AppNotificationRule? appRule, bool globalPrivacy)
    {
        return globalPrivacy
               || notification.IsSensitive
               || (appRule?.HideSensitiveContent ?? false)
               || _activeProfile.HideNotificationContent;
    }

    public async Task<IReadOnlyList<AutomationRule>> EvaluateTriggerAsync(
        AutomationTriggerKind trigger,
        string contextValue,
        CancellationToken ct = default)
    {
        var rules = await _repository.GetAutomationRulesAsync(ct);
        var fired = new List<AutomationRule>();

        foreach (var rule in rules)
        {
            if (!rule.IsEnabled || !rule.UserConfirmedPermission || rule.Trigger != trigger)
                continue;

            bool matches = trigger switch
            {
                AutomationTriggerKind.BatteryBelowThreshold =>
                    int.TryParse(rule.TriggerParameter, out int threshold)
                    && int.TryParse(contextValue, out int currentBattery)
                    && currentBattery > 0
                    && currentBattery <= threshold,
                AutomationTriggerKind.ProfileActivated =>
                    string.IsNullOrWhiteSpace(rule.TriggerParameter)
                    || rule.TriggerParameter == "*"
                    || rule.TriggerParameter.Equals(contextValue, StringComparison.OrdinalIgnoreCase),
                _ => string.IsNullOrWhiteSpace(rule.TriggerParameter)
                     || rule.TriggerParameter == "*"
                     || contextValue.Contains(rule.TriggerParameter, StringComparison.OrdinalIgnoreCase)
            };

            if (!matches) continue;

            rule.LastExecutedUtc = DateTimeOffset.UtcNow;
            await _repository.UpsertAutomationRuleAsync(rule, ct);
            fired.Add(rule);
            AutomationTriggered?.Invoke(this, (rule, contextValue));
        }

        return fired;
    }
}

public sealed class UniversalSearchService(INexLinkRepository repository)
{
    public async Task<IReadOnlyList<UniversalSearchResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        string trimmed = query.Trim();
        var results = new List<UniversalSearchResult>();

        var devices = await repository.GetTrustedDevicesAsync(ct);
        foreach (var dev in devices.Where(d =>
                     d.DeviceName.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                     d.Model.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                     d.Manufacturer.Contains(trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            results.Add(new UniversalSearchResult(
                "Devices",
                dev.DeviceName,
                $"{dev.Manufacturer} {dev.Model} (Android {dev.OsVersion})",
                dev.LastEndpoint ?? "Paired Device",
                "DeviceManagement",
                dev.DeviceId,
                dev.LastConnectedAtUtc));
        }

        var contacts = await repository.GetContactsAsync(searchQuery: trimmed, ct: ct);
        foreach (var c in contacts.Take(12))
        {
            results.Add(new UniversalSearchResult(
                "Contacts",
                c.DisplayName,
                c.PhoneNumbers.FirstOrDefault() ?? "No phone number",
                c.Emails.FirstOrDefault() ?? "",
                "Contacts",
                c.ContactId,
                c.UpdatedAtUtc));
        }

        var smsMatches = await repository.SearchSmsMessagesAsync(trimmed, 15, ct);
        foreach (var m in smsMatches)
        {
            results.Add(new UniversalSearchResult(
                "Messages",
                m.Address,
                m.IsOutgoing ? "Sent SMS" : "Received SMS",
                m.Body,
                "Messages",
                m.ThreadId,
                m.TimestampUtc));
        }

        var notifications = await repository.GetNotificationsAsync(searchQuery: trimmed, includeDismissed: true, limit: 15, ct: ct);
        foreach (var n in notifications)
        {
            results.Add(new UniversalSearchResult(
                "Notifications",
                string.IsNullOrWhiteSpace(n.Title) ? n.AppName : n.Title,
                n.AppName,
                n.Content,
                "Notifications",
                n.NotificationKey,
                n.TimestampUtc));
        }

        var transfers = await repository.GetFileTransfersAsync(limit: 100, ct: ct);
        foreach (var t in transfers.Where(f => f.FileName.Contains(trimmed, StringComparison.OrdinalIgnoreCase)).Take(12))
        {
            results.Add(new UniversalSearchResult(
                "Files",
                t.FileName,
                $"{t.Direction} - {t.State}",
                t.DestinationPath,
                "Files",
                t.TransferId,
                t.CompletedAtUtc ?? t.StartedAtUtc));
        }

        return results;
    }
}

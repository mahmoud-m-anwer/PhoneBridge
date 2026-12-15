using Microsoft.Data.Sqlite;
using NexLink.Core.Models;
using NexLink.Core.Protocol;
using NexLink.Core.Services;

namespace NexLink.Data;

public sealed class SqliteNexLinkRepository : INexLinkRepository
{
    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public SqliteNexLinkRepository(string databasePath)
    {
        string? dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true
        };
        _connectionString = builder.ToString();
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var pragmaCmd = conn.CreateCommand();
        pragmaCmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;";
        await pragmaCmd.ExecuteNonQueryAsync(ct);
        return conn;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS trusted_devices (
                    device_id TEXT PRIMARY KEY,
                    device_name TEXT NOT NULL,
                    manufacturer TEXT NOT NULL,
                    model TEXT NOT NULL,
                    os_version TEXT NOT NULL,
                    api_level INTEGER NOT NULL,
                    cert_fingerprint TEXT NOT NULL,
                    last_endpoint TEXT,
                    bluetooth_address TEXT,
                    paired_at_utc TEXT NOT NULL,
                    last_connected_utc TEXT,
                    auto_connect INTEGER NOT NULL DEFAULT 1,
                    is_trusted INTEGER NOT NULL DEFAULT 1,
                    active_profile_id TEXT NOT NULL DEFAULT 'personal',
                    capabilities_json TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS notifications (
                    notification_key TEXT NOT NULL,
                    device_id TEXT NOT NULL,
                    package_name TEXT NOT NULL,
                    app_name TEXT NOT NULL,
                    app_icon_base64 TEXT,
                    title TEXT NOT NULL,
                    content TEXT NOT NULL,
                    big_text TEXT,
                    category TEXT NOT NULL,
                    group_key TEXT NOT NULL,
                    timestamp_utc TEXT NOT NULL,
                    is_clearable INTEGER NOT NULL,
                    is_sensitive INTEGER NOT NULL,
                    supports_reply INTEGER NOT NULL,
                    reply_label TEXT NOT NULL,
                    actions_json TEXT NOT NULL,
                    is_read INTEGER NOT NULL DEFAULT 0,
                    is_dismissed INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (device_id, notification_key)
                );
                CREATE INDEX IF NOT EXISTS idx_notifications_ts ON notifications(timestamp_utc DESC);

                CREATE TABLE IF NOT EXISTS app_notification_rules (
                    package_name TEXT PRIMARY KEY,
                    app_name TEXT NOT NULL,
                    app_icon_base64 TEXT,
                    is_muted INTEGER NOT NULL DEFAULT 0,
                    hide_sensitive INTEGER NOT NULL DEFAULT 0,
                    show_banner INTEGER NOT NULL DEFAULT 1,
                    play_sound INTEGER NOT NULL DEFAULT 1
                );

                CREATE TABLE IF NOT EXISTS contacts (
                    contact_id TEXT NOT NULL,
                    device_id TEXT NOT NULL,
                    display_name TEXT NOT NULL,
                    phones_json TEXT NOT NULL,
                    emails_json TEXT NOT NULL,
                    photo_base64 TEXT,
                    is_favorite INTEGER NOT NULL DEFAULT 0,
                    updated_at_utc TEXT NOT NULL,
                    PRIMARY KEY (device_id, contact_id)
                );
                CREATE INDEX IF NOT EXISTS idx_contacts_name ON contacts(display_name COLLATE NOCASE);

                CREATE TABLE IF NOT EXISTS sms_conversations (
                    thread_id TEXT NOT NULL,
                    device_id TEXT NOT NULL,
                    address TEXT NOT NULL,
                    contact_name TEXT NOT NULL,
                    contact_photo_base64 TEXT,
                    snippet TEXT NOT NULL,
                    unread_count INTEGER NOT NULL DEFAULT 0,
                    last_message_utc TEXT NOT NULL,
                    PRIMARY KEY (device_id, thread_id)
                );

                CREATE TABLE IF NOT EXISTS sms_messages (
                    message_id TEXT NOT NULL,
                    thread_id TEXT NOT NULL,
                    device_id TEXT NOT NULL,
                    address TEXT NOT NULL,
                    body TEXT NOT NULL,
                    timestamp_utc TEXT NOT NULL,
                    is_outgoing INTEGER NOT NULL,
                    delivery_status TEXT NOT NULL,
                    is_read INTEGER NOT NULL DEFAULT 1,
                    attachment_mime TEXT,
                    attachment_path TEXT,
                    PRIMARY KEY (device_id, message_id)
                );
                CREATE INDEX IF NOT EXISTS idx_sms_thread_ts ON sms_messages(device_id, thread_id, timestamp_utc ASC);

                CREATE TABLE IF NOT EXISTS call_history (
                    id TEXT NOT NULL,
                    device_id TEXT NOT NULL,
                    phone_number TEXT NOT NULL,
                    contact_name TEXT NOT NULL,
                    contact_photo_base64 TEXT,
                    direction INTEGER NOT NULL,
                    timestamp_utc TEXT NOT NULL,
                    duration_seconds INTEGER NOT NULL,
                    PRIMARY KEY (device_id, id)
                );

                CREATE TABLE IF NOT EXISTS file_transfers (
                    transfer_id TEXT PRIMARY KEY,
                    batch_id TEXT NOT NULL,
                    device_id TEXT NOT NULL,
                    device_name TEXT NOT NULL,
                    direction INTEGER NOT NULL,
                    file_name TEXT NOT NULL,
                    source_path TEXT NOT NULL,
                    destination_path TEXT NOT NULL,
                    total_bytes INTEGER NOT NULL,
                    transferred_bytes INTEGER NOT NULL,
                    resume_offset_bytes INTEGER NOT NULL,
                    sha256_expected TEXT NOT NULL,
                    sha256_actual TEXT NOT NULL,
                    state INTEGER NOT NULL,
                    duplicate_detected INTEGER NOT NULL DEFAULT 0,
                    error_message TEXT,
                    started_at_utc TEXT NOT NULL,
                    completed_at_utc TEXT
                );

                CREATE TABLE IF NOT EXISTS clipboard_history (
                    id TEXT PRIMARY KEY,
                    device_id TEXT NOT NULL,
                    origin_device_name TEXT NOT NULL,
                    content_type TEXT NOT NULL,
                    text_content TEXT,
                    image_png BLOB,
                    sha256_hash TEXT NOT NULL,
                    captured_at_utc TEXT NOT NULL,
                    is_pinned INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS device_profiles (
                    profile_id TEXT PRIMARY KEY,
                    json_data TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS automation_rules (
                    rule_id TEXT PRIMARY KEY,
                    json_data TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS app_settings (
                    setting_key TEXT PRIMARY KEY,
                    json_value TEXT NOT NULL,
                    updated_at_utc TEXT NOT NULL
                );
                """;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<TrustedDevice>> GetTrustedDevicesAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM trusted_devices ORDER BY COALESCE(last_connected_utc, paired_at_utc) DESC;";
        var list = new List<TrustedDevice>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadTrustedDevice(reader));
        }
        return list;
    }

    public async Task<TrustedDevice?> GetTrustedDeviceAsync(string deviceId, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM trusted_devices WHERE device_id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", deviceId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadTrustedDevice(reader) : null;
    }

    private static TrustedDevice ReadTrustedDevice(SqliteDataReader r) => new()
    {
        DeviceId = r.GetString(r.GetOrdinal("device_id")),
        DeviceName = r.GetString(r.GetOrdinal("device_name")),
        Manufacturer = r.GetString(r.GetOrdinal("manufacturer")),
        Model = r.GetString(r.GetOrdinal("model")),
        OsVersion = r.GetString(r.GetOrdinal("os_version")),
        ApiLevel = r.GetInt32(r.GetOrdinal("api_level")),
        CertificateFingerprint = r.GetString(r.GetOrdinal("cert_fingerprint")),
        LastEndpoint = r.IsDBNull(r.GetOrdinal("last_endpoint")) ? null : r.GetString(r.GetOrdinal("last_endpoint")),
        BluetoothAddress = r.IsDBNull(r.GetOrdinal("bluetooth_address")) ? null : r.GetString(r.GetOrdinal("bluetooth_address")),
        PairedAtUtc = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("paired_at_utc"))),
        LastConnectedAtUtc = r.IsDBNull(r.GetOrdinal("last_connected_utc")) ? null : DateTimeOffset.Parse(r.GetString(r.GetOrdinal("last_connected_utc"))),
        IsAutoConnectEnabled = r.GetInt32(r.GetOrdinal("auto_connect")) != 0,
        IsTrusted = r.GetInt32(r.GetOrdinal("is_trusted")) != 0,
        ActiveProfileId = r.GetString(r.GetOrdinal("active_profile_id")),
        Capabilities = NexLinkJson.Deserialize<DeviceCapabilities>(r.GetString(r.GetOrdinal("capabilities_json"))) ?? new DeviceCapabilities()
    };

    public async Task UpsertTrustedDeviceAsync(TrustedDevice device, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO trusted_devices (
                    device_id, device_name, manufacturer, model, os_version, api_level, cert_fingerprint,
                    last_endpoint, bluetooth_address, paired_at_utc, last_connected_utc, auto_connect, is_trusted, active_profile_id, capabilities_json
                ) VALUES (
                    $id, $name, $mfg, $model, $os, $api, $fp, $ep, $bt, $paired, $lastConn, $auto, $trusted, $profile, $caps
                )
                ON CONFLICT(device_id) DO UPDATE SET
                    device_name = excluded.device_name,
                    manufacturer = excluded.manufacturer,
                    model = excluded.model,
                    os_version = excluded.os_version,
                    api_level = excluded.api_level,
                    cert_fingerprint = excluded.cert_fingerprint,
                    last_endpoint = COALESCE(excluded.last_endpoint, trusted_devices.last_endpoint),
                    bluetooth_address = COALESCE(excluded.bluetooth_address, trusted_devices.bluetooth_address),
                    last_connected_utc = COALESCE(excluded.last_connected_utc, trusted_devices.last_connected_utc),
                    auto_connect = excluded.auto_connect,
                    is_trusted = excluded.is_trusted,
                    active_profile_id = excluded.active_profile_id,
                    capabilities_json = excluded.capabilities_json;
                """;
            cmd.Parameters.AddWithValue("$id", device.DeviceId);
            cmd.Parameters.AddWithValue("$name", device.DeviceName);
            cmd.Parameters.AddWithValue("$mfg", device.Manufacturer);
            cmd.Parameters.AddWithValue("$model", device.Model);
            cmd.Parameters.AddWithValue("$os", device.OsVersion);
            cmd.Parameters.AddWithValue("$api", device.ApiLevel);
            cmd.Parameters.AddWithValue("$fp", device.CertificateFingerprint);
            cmd.Parameters.AddWithValue("$ep", (object?)device.LastEndpoint ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$bt", (object?)device.BluetoothAddress ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$paired", device.PairedAtUtc.ToString("O"));
            cmd.Parameters.AddWithValue("$lastConn", device.LastConnectedAtUtc.HasValue ? device.LastConnectedAtUtc.Value.ToString("O") : DBNull.Value);
            cmd.Parameters.AddWithValue("$auto", device.IsAutoConnectEnabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$trusted", device.IsTrusted ? 1 : 0);
            cmd.Parameters.AddWithValue("$profile", device.ActiveProfileId);
            cmd.Parameters.AddWithValue("$caps", NexLinkJson.Serialize(device.Capabilities));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task RemoveTrustedDeviceAsync(string deviceId, bool purgeDeviceData = false, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = (SqliteTransaction)tx;
            cmd.Parameters.AddWithValue("$id", deviceId);
            cmd.CommandText = purgeDeviceData
                ? """
                  DELETE FROM trusted_devices WHERE device_id = $id;
                  DELETE FROM notifications WHERE device_id = $id;
                  DELETE FROM contacts WHERE device_id = $id;
                  DELETE FROM sms_conversations WHERE device_id = $id;
                  DELETE FROM sms_messages WHERE device_id = $id;
                  DELETE FROM call_history WHERE device_id = $id;
                  DELETE FROM file_transfers WHERE device_id = $id;
                  DELETE FROM clipboard_history WHERE device_id = $id;
                  """
                : "DELETE FROM trusted_devices WHERE device_id = $id;";
            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task UpsertNotificationAsync(PhoneNotification n, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO notifications (
                    notification_key, device_id, package_name, app_name, app_icon_base64, title, content, big_text,
                    category, group_key, timestamp_utc, is_clearable, is_sensitive, supports_reply, reply_label, actions_json, is_read, is_dismissed
                ) VALUES (
                    $key, $dev, $pkg, $app, $icon, $title, $content, $big, $cat, $grp, $ts, $clear, $sens, $reply, $rlabel, $actions, $read, $dismissed
                )
                ON CONFLICT(device_id, notification_key) DO UPDATE SET
                    app_name = excluded.app_name,
                    app_icon_base64 = COALESCE(excluded.app_icon_base64, notifications.app_icon_base64),
                    title = excluded.title,
                    content = excluded.content,
                    big_text = excluded.big_text,
                    timestamp_utc = excluded.timestamp_utc,
                    supports_reply = excluded.supports_reply,
                    reply_label = excluded.reply_label,
                    actions_json = excluded.actions_json,
                    is_dismissed = excluded.is_dismissed;

                INSERT INTO app_notification_rules (package_name, app_name, app_icon_base64)
                VALUES ($pkg, $app, $icon)
                ON CONFLICT(package_name) DO UPDATE SET
                    app_name = excluded.app_name,
                    app_icon_base64 = COALESCE(excluded.app_icon_base64, app_notification_rules.app_icon_base64);
                """;
            cmd.Parameters.AddWithValue("$key", n.NotificationKey);
            cmd.Parameters.AddWithValue("$dev", n.DeviceId);
            cmd.Parameters.AddWithValue("$pkg", n.PackageName);
            cmd.Parameters.AddWithValue("$app", n.AppName);
            cmd.Parameters.AddWithValue("$icon", (object?)n.AppIconBase64 ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$title", n.Title);
            cmd.Parameters.AddWithValue("$content", n.Content);
            cmd.Parameters.AddWithValue("$big", (object?)n.BigText ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cat", n.Category);
            cmd.Parameters.AddWithValue("$grp", n.GroupKey);
            cmd.Parameters.AddWithValue("$ts", n.TimestampUtc.ToString("O"));
            cmd.Parameters.AddWithValue("$clear", n.IsClearable ? 1 : 0);
            cmd.Parameters.AddWithValue("$sens", n.IsSensitive ? 1 : 0);
            cmd.Parameters.AddWithValue("$reply", n.SupportsReply ? 1 : 0);
            cmd.Parameters.AddWithValue("$rlabel", n.ReplyLabel);
            cmd.Parameters.AddWithValue("$actions", NexLinkJson.Serialize(n.Actions));
            cmd.Parameters.AddWithValue("$read", n.IsRead ? 1 : 0);
            cmd.Parameters.AddWithValue("$dismissed", n.IsDismissed ? 1 : 0);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task MarkNotificationDismissedAsync(string deviceId, string notificationKey, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE notifications SET is_dismissed = 1, is_read = 1 WHERE device_id = $dev AND notification_key = $key;";
            cmd.Parameters.AddWithValue("$dev", deviceId);
            cmd.Parameters.AddWithValue("$key", notificationKey);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task ClearNotificationsAsync(string deviceId, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE notifications SET is_dismissed = 1, is_read = 1 WHERE device_id = $dev;";
            cmd.Parameters.AddWithValue("$dev", deviceId);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<PhoneNotification>> GetNotificationsAsync(
        string? deviceId = null,
        string? searchQuery = null,
        bool includeDismissed = false,
        int limit = 250,
        CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        var clauses = new List<string>();
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            clauses.Add("device_id = $dev");
            cmd.Parameters.AddWithValue("$dev", deviceId);
        }
        if (!includeDismissed)
        {
            clauses.Add("is_dismissed = 0");
        }
        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            clauses.Add("(app_name LIKE $q OR title LIKE $q OR content LIKE $q)");
            cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
        }

        string whereSql = clauses.Count > 0 ? $"WHERE {string.Join(" AND ", clauses)}" : "";
        cmd.CommandText = $"SELECT * FROM notifications {whereSql} ORDER BY timestamp_utc DESC LIMIT $lim;";
        cmd.Parameters.AddWithValue("$lim", limit);

        var list = new List<PhoneNotification>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new PhoneNotification
            {
                NotificationKey = r.GetString(r.GetOrdinal("notification_key")),
                DeviceId = r.GetString(r.GetOrdinal("device_id")),
                PackageName = r.GetString(r.GetOrdinal("package_name")),
                AppName = r.GetString(r.GetOrdinal("app_name")),
                AppIconBase64 = r.IsDBNull(r.GetOrdinal("app_icon_base64")) ? null : r.GetString(r.GetOrdinal("app_icon_base64")),
                Title = r.GetString(r.GetOrdinal("title")),
                Content = r.GetString(r.GetOrdinal("content")),
                BigText = r.IsDBNull(r.GetOrdinal("big_text")) ? null : r.GetString(r.GetOrdinal("big_text")),
                Category = r.GetString(r.GetOrdinal("category")),
                GroupKey = r.GetString(r.GetOrdinal("group_key")),
                TimestampUtc = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("timestamp_utc"))),
                IsClearable = r.GetInt32(r.GetOrdinal("is_clearable")) != 0,
                IsSensitive = r.GetInt32(r.GetOrdinal("is_sensitive")) != 0,
                SupportsReply = r.GetInt32(r.GetOrdinal("supports_reply")) != 0,
                ReplyLabel = r.GetString(r.GetOrdinal("reply_label")),
                Actions = NexLinkJson.Deserialize<List<NotificationActionItem>>(r.GetString(r.GetOrdinal("actions_json"))) ?? [],
                IsRead = r.GetInt32(r.GetOrdinal("is_read")) != 0,
                IsDismissed = r.GetInt32(r.GetOrdinal("is_dismissed")) != 0
            });
        }
        return list;
    }

    public async Task<IReadOnlyList<AppNotificationRule>> GetAppNotificationRulesAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM app_notification_rules ORDER BY app_name COLLATE NOCASE ASC;";
        var list = new List<AppNotificationRule>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new AppNotificationRule
            {
                PackageName = r.GetString(r.GetOrdinal("package_name")),
                AppName = r.GetString(r.GetOrdinal("app_name")),
                AppIconBase64 = r.IsDBNull(r.GetOrdinal("app_icon_base64")) ? null : r.GetString(r.GetOrdinal("app_icon_base64")),
                IsMuted = r.GetInt32(r.GetOrdinal("is_muted")) != 0,
                HideSensitiveContent = r.GetInt32(r.GetOrdinal("hide_sensitive")) != 0,
                ShowBanner = r.GetInt32(r.GetOrdinal("show_banner")) != 0,
                PlaySound = r.GetInt32(r.GetOrdinal("play_sound")) != 0
            });
        }
        return list;
    }

    public async Task UpsertAppNotificationRuleAsync(AppNotificationRule rule, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO app_notification_rules (package_name, app_name, app_icon_base64, is_muted, hide_sensitive, show_banner, play_sound)
                VALUES ($pkg, $app, $icon, $muted, $hide, $banner, $sound)
                ON CONFLICT(package_name) DO UPDATE SET
                    app_name = excluded.app_name,
                    app_icon_base64 = COALESCE(excluded.app_icon_base64, app_notification_rules.app_icon_base64),
                    is_muted = excluded.is_muted,
                    hide_sensitive = excluded.hide_sensitive,
                    show_banner = excluded.show_banner,
                    play_sound = excluded.play_sound;
                """;
            cmd.Parameters.AddWithValue("$pkg", rule.PackageName);
            cmd.Parameters.AddWithValue("$app", rule.AppName);
            cmd.Parameters.AddWithValue("$icon", (object?)rule.AppIconBase64 ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$muted", rule.IsMuted ? 1 : 0);
            cmd.Parameters.AddWithValue("$hide", rule.HideSensitiveContent ? 1 : 0);
            cmd.Parameters.AddWithValue("$banner", rule.ShowBanner ? 1 : 0);
            cmd.Parameters.AddWithValue("$sound", rule.PlaySound ? 1 : 0);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task UpsertContactsBatchAsync(string deviceId, IEnumerable<ContactItem> contacts, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            foreach (var c in contacts)
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = (SqliteTransaction)tx;
                cmd.CommandText = """
                    INSERT INTO contacts (contact_id, device_id, display_name, phones_json, emails_json, photo_base64, is_favorite, updated_at_utc)
                    VALUES ($id, $dev, $name, $phones, $emails, $photo, $fav, $ts)
                    ON CONFLICT(device_id, contact_id) DO UPDATE SET
                        display_name = excluded.display_name,
                        phones_json = excluded.phones_json,
                        emails_json = excluded.emails_json,
                        photo_base64 = COALESCE(excluded.photo_base64, contacts.photo_base64),
                        is_favorite = excluded.is_favorite,
                        updated_at_utc = excluded.updated_at_utc;
                    """;
                cmd.Parameters.AddWithValue("$id", c.ContactId);
                cmd.Parameters.AddWithValue("$dev", deviceId);
                cmd.Parameters.AddWithValue("$name", c.DisplayName);
                cmd.Parameters.AddWithValue("$phones", NexLinkJson.Serialize(c.PhoneNumbers));
                cmd.Parameters.AddWithValue("$emails", NexLinkJson.Serialize(c.Emails));
                cmd.Parameters.AddWithValue("$photo", (object?)c.PhotoBase64 ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$fav", c.IsFavorite ? 1 : 0);
                cmd.Parameters.AddWithValue("$ts", c.UpdatedAtUtc.ToString("O"));
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<ContactItem>> GetContactsAsync(string? deviceId = null, string? searchQuery = null, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        var clauses = new List<string>();
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            clauses.Add("device_id = $dev");
            cmd.Parameters.AddWithValue("$dev", deviceId);
        }
        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            clauses.Add("(display_name LIKE $q OR phones_json LIKE $q OR emails_json LIKE $q)");
            cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
        }
        string whereSql = clauses.Count > 0 ? $"WHERE {string.Join(" AND ", clauses)}" : "";
        cmd.CommandText = $"SELECT * FROM contacts {whereSql};";
        var rawList = new List<ContactItem>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rawList.Add(new ContactItem
            {
                ContactId = r.GetString(r.GetOrdinal("contact_id")),
                DeviceId = r.GetString(r.GetOrdinal("device_id")),
                DisplayName = r.GetString(r.GetOrdinal("display_name")),
                PhoneNumbers = NexLinkJson.Deserialize<List<string>>(r.GetString(r.GetOrdinal("phones_json"))) ?? [],
                Emails = NexLinkJson.Deserialize<List<string>>(r.GetString(r.GetOrdinal("emails_json"))) ?? [],
                PhotoBase64 = r.IsDBNull(r.GetOrdinal("photo_base64")) ? null : r.GetString(r.GetOrdinal("photo_base64")),
                IsFavorite = r.GetInt32(r.GetOrdinal("is_favorite")) != 0,
                UpdatedAtUtc = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("updated_at_utc")))
            });
        }

        // Rank real human names (Arabic أ..ي & Latin A..Z) FIRST, pushing unnamed raw numbers (*35, +2010...) to the bottom,
        // and merge duplicate entries created by SIM / WhatsApp / Google Contacts for the same phone number!
        var ordered = rawList
            .OrderByDescending(c => c.IsFavorite)
            .ThenBy(c => GetContactNamePriorityBucket(c.DisplayName))
            .ThenBy(c => c.DisplayName.Trim(), StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var deduplicated = new List<ContactItem>(ordered.Count);
        var byPhoneKey = new Dictionary<string, ContactItem>(StringComparer.Ordinal);

        foreach (var item in ordered)
        {
            string primaryKey = item.PhoneNumbers.Select(NormalizePhoneKey).FirstOrDefault(k => k.Length > 0) ?? "";
            if (primaryKey.Length > 0 && byPhoneKey.TryGetValue(primaryKey, out var existing))
            {
                bool existingHasName = existing.DisplayName.Any(char.IsLetter);
                bool currentHasName = item.DisplayName.Any(char.IsLetter);
                bool sameDisplayName = string.Equals(existing.DisplayName.Trim(), item.DisplayName.Trim(), StringComparison.OrdinalIgnoreCase);

                if (sameDisplayName || (existingHasName && !currentHasName))
                {
                    foreach (var num in item.PhoneNumbers)
                    {
                        if (!existing.PhoneNumbers.Any(p => NormalizePhoneKey(p) == NormalizePhoneKey(num)))
                            existing.PhoneNumbers.Add(num);
                    }
                    continue;
                }
            }

            if (primaryKey.Length > 0 && !byPhoneKey.ContainsKey(primaryKey))
            {
                byPhoneKey[primaryKey] = item;
            }
            deduplicated.Add(item);
        }

        return deduplicated;
    }

    private static int GetContactNamePriorityBucket(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return 3;
        string trimmed = displayName.Trim();
        if (char.IsLetter(trimmed[0])) return 0;      // Starts with a real Arabic or English letter (e.g. أحمد, Mohamed)
        if (trimmed.Any(char.IsLetter)) return 1;     // Contains a name alongside digits (e.g. "+2010... (mica)")
        return 2;                                     // Pure phone number / USSD code (e.g. *35, +201015827720) -> bottom!
    }

    private static string NormalizePhoneKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var chars = raw.Where(c => char.IsAsciiDigit(c) || c is '*' or '#').ToArray();
        string cleaned = new(chars);
        // Match Egyptian/international mobile formats (+201096086936 == 01096086936 -> last 10 digits 1096086936)
        return cleaned.Length >= 10 && !cleaned.Contains('*') && !cleaned.Contains('#')
            ? cleaned[^10..]
            : cleaned;
    }

    public async Task UpsertSmsConversationsAsync(string deviceId, IEnumerable<SmsConversation> threads, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            foreach (var t in threads)
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = (SqliteTransaction)tx;
                cmd.CommandText = """
                    INSERT INTO sms_conversations (thread_id, device_id, address, contact_name, contact_photo_base64, snippet, unread_count, last_message_utc)
                    VALUES ($tid, $dev, $addr, $cname, $photo, $snip, $unread, $ts)
                    ON CONFLICT(device_id, thread_id) DO UPDATE SET
                        address = excluded.address,
                        contact_name = excluded.contact_name,
                        contact_photo_base64 = COALESCE(excluded.contact_photo_base64, sms_conversations.contact_photo_base64),
                        snippet = excluded.snippet,
                        unread_count = excluded.unread_count,
                        last_message_utc = excluded.last_message_utc;
                    """;
                cmd.Parameters.AddWithValue("$tid", t.ThreadId);
                cmd.Parameters.AddWithValue("$dev", deviceId);
                cmd.Parameters.AddWithValue("$addr", t.Address);
                cmd.Parameters.AddWithValue("$cname", t.ContactName);
                cmd.Parameters.AddWithValue("$photo", (object?)t.ContactPhotoBase64 ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$snip", t.Snippet);
                cmd.Parameters.AddWithValue("$unread", t.UnreadCount);
                cmd.Parameters.AddWithValue("$ts", t.LastMessageUtc.ToString("O"));
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<SmsConversation>> GetSmsConversationsAsync(string? deviceId = null, string? searchQuery = null, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        var clauses = new List<string>();
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            clauses.Add("device_id = $dev");
            cmd.Parameters.AddWithValue("$dev", deviceId);
        }
        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            clauses.Add("(contact_name LIKE $q OR address LIKE $q OR snippet LIKE $q)");
            cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
        }
        string whereSql = clauses.Count > 0 ? $"WHERE {string.Join(" AND ", clauses)}" : "";
        cmd.CommandText = $"SELECT * FROM sms_conversations {whereSql} ORDER BY last_message_utc DESC;";
        var list = new List<SmsConversation>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new SmsConversation
            {
                ThreadId = r.GetString(r.GetOrdinal("thread_id")),
                DeviceId = r.GetString(r.GetOrdinal("device_id")),
                Address = r.GetString(r.GetOrdinal("address")),
                ContactName = r.GetString(r.GetOrdinal("contact_name")),
                ContactPhotoBase64 = r.IsDBNull(r.GetOrdinal("contact_photo_base64")) ? null : r.GetString(r.GetOrdinal("contact_photo_base64")),
                Snippet = r.GetString(r.GetOrdinal("snippet")),
                UnreadCount = r.GetInt32(r.GetOrdinal("unread_count")),
                LastMessageUtc = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("last_message_utc")))
            });
        }
        return list;
    }

    public async Task UpsertSmsMessagesAsync(string deviceId, IEnumerable<SmsMessageItem> messages, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            foreach (var m in messages)
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = (SqliteTransaction)tx;
                cmd.CommandText = """
                    INSERT INTO sms_messages (message_id, thread_id, device_id, address, body, timestamp_utc, is_outgoing, delivery_status, is_read, attachment_mime, attachment_path)
                    VALUES ($id, $tid, $dev, $addr, $body, $ts, $out, $status, $read, $mime, $path)
                    ON CONFLICT(device_id, message_id) DO UPDATE SET
                        body = excluded.body,
                        delivery_status = excluded.delivery_status,
                        is_read = excluded.is_read,
                        attachment_path = COALESCE(excluded.attachment_path, sms_messages.attachment_path);
                    """;
                cmd.Parameters.AddWithValue("$id", m.MessageId);
                cmd.Parameters.AddWithValue("$tid", m.ThreadId);
                cmd.Parameters.AddWithValue("$dev", deviceId);
                cmd.Parameters.AddWithValue("$addr", m.Address);
                cmd.Parameters.AddWithValue("$body", m.Body);
                cmd.Parameters.AddWithValue("$ts", m.TimestampUtc.ToString("O"));
                cmd.Parameters.AddWithValue("$out", m.IsOutgoing ? 1 : 0);
                cmd.Parameters.AddWithValue("$status", m.DeliveryStatus);
                cmd.Parameters.AddWithValue("$read", m.IsRead ? 1 : 0);
                cmd.Parameters.AddWithValue("$mime", (object?)m.AttachmentMimeType ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$path", (object?)m.AttachmentLocalPath ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<SmsMessageItem>> GetSmsMessagesAsync(string deviceId, string threadId, int limit = 200, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT * FROM (
                SELECT * FROM sms_messages WHERE device_id = $dev AND thread_id = $tid ORDER BY timestamp_utc DESC LIMIT $lim
            ) ORDER BY timestamp_utc ASC;
            """;
        cmd.Parameters.AddWithValue("$dev", deviceId);
        cmd.Parameters.AddWithValue("$tid", threadId);
        cmd.Parameters.AddWithValue("$lim", limit);
        return await ReadSmsMessageListAsync(cmd, ct);
    }

    public async Task<IReadOnlyList<SmsMessageItem>> SearchSmsMessagesAsync(string query, int limit = 50, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM sms_messages WHERE body LIKE $q OR address LIKE $q ORDER BY timestamp_utc DESC LIMIT $lim;";
        cmd.Parameters.AddWithValue("$q", $"%{query.Trim()}%");
        cmd.Parameters.AddWithValue("$lim", limit);
        return await ReadSmsMessageListAsync(cmd, ct);
    }

    private static async Task<IReadOnlyList<SmsMessageItem>> ReadSmsMessageListAsync(SqliteCommand cmd, CancellationToken ct)
    {
        var list = new List<SmsMessageItem>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new SmsMessageItem
            {
                MessageId = r.GetString(r.GetOrdinal("message_id")),
                ThreadId = r.GetString(r.GetOrdinal("thread_id")),
                DeviceId = r.GetString(r.GetOrdinal("device_id")),
                Address = r.GetString(r.GetOrdinal("address")),
                Body = r.GetString(r.GetOrdinal("body")),
                TimestampUtc = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("timestamp_utc"))),
                IsOutgoing = r.GetInt32(r.GetOrdinal("is_outgoing")) != 0,
                DeliveryStatus = r.GetString(r.GetOrdinal("delivery_status")),
                IsRead = r.GetInt32(r.GetOrdinal("is_read")) != 0,
                AttachmentMimeType = r.IsDBNull(r.GetOrdinal("attachment_mime")) ? null : r.GetString(r.GetOrdinal("attachment_mime")),
                AttachmentLocalPath = r.IsDBNull(r.GetOrdinal("attachment_path")) ? null : r.GetString(r.GetOrdinal("attachment_path"))
            });
        }
        return list;
    }

    public async Task UpsertCallHistoryBatchAsync(string deviceId, IEnumerable<CallHistoryEntry> entries, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            foreach (var e in entries)
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = (SqliteTransaction)tx;
                cmd.CommandText = """
                    INSERT INTO call_history (id, device_id, phone_number, contact_name, contact_photo_base64, direction, timestamp_utc, duration_seconds)
                    VALUES ($id, $dev, $num, $name, $photo, $dir, $ts, $dur)
                    ON CONFLICT(device_id, id) DO UPDATE SET
                        contact_name = excluded.contact_name,
                        duration_seconds = excluded.duration_seconds;
                    """;
                cmd.Parameters.AddWithValue("$id", e.Id);
                cmd.Parameters.AddWithValue("$dev", deviceId);
                cmd.Parameters.AddWithValue("$num", e.PhoneNumber);
                cmd.Parameters.AddWithValue("$name", e.ContactName);
                cmd.Parameters.AddWithValue("$photo", (object?)e.ContactPhotoBase64 ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$dir", (int)e.Direction);
                cmd.Parameters.AddWithValue("$ts", e.TimestampUtc.ToString("O"));
                cmd.Parameters.AddWithValue("$dur", e.DurationSeconds);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<CallHistoryEntry>> GetCallHistoryAsync(string? deviceId = null, int limit = 100, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            cmd.CommandText = "SELECT * FROM call_history WHERE device_id = $dev ORDER BY timestamp_utc DESC LIMIT $lim;";
            cmd.Parameters.AddWithValue("$dev", deviceId);
        }
        else
        {
            cmd.CommandText = "SELECT * FROM call_history ORDER BY timestamp_utc DESC LIMIT $lim;";
        }
        cmd.Parameters.AddWithValue("$lim", limit);
        var list = new List<CallHistoryEntry>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new CallHistoryEntry
            {
                Id = r.GetString(r.GetOrdinal("id")),
                DeviceId = r.GetString(r.GetOrdinal("device_id")),
                PhoneNumber = r.GetString(r.GetOrdinal("phone_number")),
                ContactName = r.GetString(r.GetOrdinal("contact_name")),
                ContactPhotoBase64 = r.IsDBNull(r.GetOrdinal("contact_photo_base64")) ? null : r.GetString(r.GetOrdinal("contact_photo_base64")),
                Direction = (CallDirection)r.GetInt32(r.GetOrdinal("direction")),
                TimestampUtc = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("timestamp_utc"))),
                DurationSeconds = r.GetInt32(r.GetOrdinal("duration_seconds"))
            });
        }
        return list;
    }

    public async Task UpsertFileTransferAsync(FileTransferJob job, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO file_transfers (
                    transfer_id, batch_id, device_id, device_name, direction, file_name, source_path, destination_path,
                    total_bytes, transferred_bytes, resume_offset_bytes, sha256_expected, sha256_actual, state,
                    duplicate_detected, error_message, started_at_utc, completed_at_utc
                ) VALUES (
                    $id, $batch, $dev, $dname, $dir, $fname, $src, $dst, $total, $xfer, $resume, $exp, $act, $state, $dup, $err, $start, $comp
                )
                ON CONFLICT(transfer_id) DO UPDATE SET
                    transferred_bytes = excluded.transferred_bytes,
                    resume_offset_bytes = excluded.resume_offset_bytes,
                    sha256_actual = excluded.sha256_actual,
                    state = excluded.state,
                    duplicate_detected = excluded.duplicate_detected,
                    error_message = excluded.error_message,
                    completed_at_utc = excluded.completed_at_utc;
                """;
            cmd.Parameters.AddWithValue("$id", job.TransferId);
            cmd.Parameters.AddWithValue("$batch", job.BatchId);
            cmd.Parameters.AddWithValue("$dev", job.DeviceId);
            cmd.Parameters.AddWithValue("$dname", job.DeviceName);
            cmd.Parameters.AddWithValue("$dir", (int)job.Direction);
            cmd.Parameters.AddWithValue("$fname", job.FileName);
            cmd.Parameters.AddWithValue("$src", job.SourcePath);
            cmd.Parameters.AddWithValue("$dst", job.DestinationPath);
            cmd.Parameters.AddWithValue("$total", job.TotalBytes);
            cmd.Parameters.AddWithValue("$xfer", job.TransferredBytes);
            cmd.Parameters.AddWithValue("$resume", job.ResumeOffsetBytes);
            cmd.Parameters.AddWithValue("$exp", job.Sha256Expected);
            cmd.Parameters.AddWithValue("$act", job.Sha256Actual);
            cmd.Parameters.AddWithValue("$state", (int)job.State);
            cmd.Parameters.AddWithValue("$dup", job.DuplicateDetected ? 1 : 0);
            cmd.Parameters.AddWithValue("$err", (object?)job.ErrorMessage ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$start", job.StartedAtUtc.ToString("O"));
            cmd.Parameters.AddWithValue("$comp", job.CompletedAtUtc.HasValue ? job.CompletedAtUtc.Value.ToString("O") : DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<FileTransferJob>> GetFileTransfersAsync(string? deviceId = null, int limit = 100, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            cmd.CommandText = "SELECT * FROM file_transfers WHERE device_id = $dev ORDER BY started_at_utc DESC LIMIT $lim;";
            cmd.Parameters.AddWithValue("$dev", deviceId);
        }
        else
        {
            cmd.CommandText = "SELECT * FROM file_transfers ORDER BY started_at_utc DESC LIMIT $lim;";
        }
        cmd.Parameters.AddWithValue("$lim", limit);
        var list = new List<FileTransferJob>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new FileTransferJob
            {
                TransferId = r.GetString(r.GetOrdinal("transfer_id")),
                BatchId = r.GetString(r.GetOrdinal("batch_id")),
                DeviceId = r.GetString(r.GetOrdinal("device_id")),
                DeviceName = r.GetString(r.GetOrdinal("device_name")),
                Direction = (TransferDirection)r.GetInt32(r.GetOrdinal("direction")),
                FileName = r.GetString(r.GetOrdinal("file_name")),
                SourcePath = r.GetString(r.GetOrdinal("source_path")),
                DestinationPath = r.GetString(r.GetOrdinal("destination_path")),
                TotalBytes = r.GetInt64(r.GetOrdinal("total_bytes")),
                TransferredBytes = r.GetInt64(r.GetOrdinal("transferred_bytes")),
                ResumeOffsetBytes = r.GetInt64(r.GetOrdinal("resume_offset_bytes")),
                Sha256Expected = r.GetString(r.GetOrdinal("sha256_expected")),
                Sha256Actual = r.GetString(r.GetOrdinal("sha256_actual")),
                State = (TransferState)r.GetInt32(r.GetOrdinal("state")),
                DuplicateDetected = r.GetInt32(r.GetOrdinal("duplicate_detected")) != 0,
                ErrorMessage = r.IsDBNull(r.GetOrdinal("error_message")) ? null : r.GetString(r.GetOrdinal("error_message")),
                StartedAtUtc = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("started_at_utc"))),
                CompletedAtUtc = r.IsDBNull(r.GetOrdinal("completed_at_utc")) ? null : DateTimeOffset.Parse(r.GetString(r.GetOrdinal("completed_at_utc")))
            });
        }
        return list;
    }

    public async Task AddClipboardEntryAsync(ClipboardEntry entry, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                DELETE FROM clipboard_history WHERE sha256_hash = $hash AND is_pinned = 0;
                INSERT INTO clipboard_history (id, device_id, origin_device_name, content_type, text_content, image_png, sha256_hash, captured_at_utc, is_pinned)
                VALUES ($id, $dev, $origin, $ctype, $txt, $img, $hash, $ts, $pin);
                """;
            cmd.Parameters.AddWithValue("$id", entry.Id);
            cmd.Parameters.AddWithValue("$dev", entry.DeviceId);
            cmd.Parameters.AddWithValue("$origin", entry.OriginDeviceName);
            cmd.Parameters.AddWithValue("$ctype", entry.ContentType);
            cmd.Parameters.AddWithValue("$txt", (object?)entry.TextContent ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$img", (object?)entry.ImagePngBytes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$hash", entry.Sha256Hash);
            cmd.Parameters.AddWithValue("$ts", entry.CapturedAtUtc.ToString("O"));
            cmd.Parameters.AddWithValue("$pin", entry.IsPinned ? 1 : 0);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<ClipboardEntry>> GetClipboardHistoryAsync(int limit = 50, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM clipboard_history ORDER BY is_pinned DESC, captured_at_utc DESC LIMIT $lim;";
        cmd.Parameters.AddWithValue("$lim", limit);
        var list = new List<ClipboardEntry>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new ClipboardEntry
            {
                Id = r.GetString(r.GetOrdinal("id")),
                DeviceId = r.GetString(r.GetOrdinal("device_id")),
                OriginDeviceName = r.GetString(r.GetOrdinal("origin_device_name")),
                ContentType = r.GetString(r.GetOrdinal("content_type")),
                TextContent = r.IsDBNull(r.GetOrdinal("text_content")) ? null : r.GetString(r.GetOrdinal("text_content")),
                ImagePngBytes = r.IsDBNull(r.GetOrdinal("image_png")) ? null : (byte[])r["image_png"],
                Sha256Hash = r.GetString(r.GetOrdinal("sha256_hash")),
                CapturedAtUtc = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("captured_at_utc"))),
                IsPinned = r.GetInt32(r.GetOrdinal("is_pinned")) != 0
            });
        }
        return list;
    }

    public async Task DeleteClipboardEntryAsync(string id, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM clipboard_history WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task ClearClipboardHistoryAsync(bool keepPinned = true, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = keepPinned
                ? "DELETE FROM clipboard_history WHERE is_pinned = 0;"
                : "DELETE FROM clipboard_history;";
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<DeviceProfile>> GetDeviceProfilesAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT json_data FROM device_profiles;";
        var list = new List<DeviceProfile>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var profile = NexLinkJson.Deserialize<DeviceProfile>(r.GetString(0));
            if (profile is not null) list.Add(profile);
        }
        return list;
    }

    public async Task UpsertDeviceProfileAsync(DeviceProfile profile, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO device_profiles (profile_id, json_data) VALUES ($id, $json)
                ON CONFLICT(profile_id) DO UPDATE SET json_data = excluded.json_data;
                """;
            cmd.Parameters.AddWithValue("$id", profile.ProfileId);
            cmd.Parameters.AddWithValue("$json", NexLinkJson.Serialize(profile));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<AutomationRule>> GetAutomationRulesAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT json_data FROM automation_rules;";
        var list = new List<AutomationRule>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var rule = NexLinkJson.Deserialize<AutomationRule>(r.GetString(0));
            if (rule is not null) list.Add(rule);
        }
        return list;
    }

    public async Task UpsertAutomationRuleAsync(AutomationRule rule, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO automation_rules (rule_id, json_data) VALUES ($id, $json)
                ON CONFLICT(rule_id) DO UPDATE SET json_data = excluded.json_data;
                """;
            cmd.Parameters.AddWithValue("$id", rule.RuleId);
            cmd.Parameters.AddWithValue("$json", NexLinkJson.Serialize(rule));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task DeleteAutomationRuleAsync(string ruleId, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM automation_rules WHERE rule_id = $id;";
            cmd.Parameters.AddWithValue("$id", ruleId);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SaveSettingAsync<T>(string key, T value, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO app_settings (setting_key, json_value, updated_at_utc)
                VALUES ($key, $val, $ts)
                ON CONFLICT(setting_key) DO UPDATE SET
                    json_value = excluded.json_value,
                    updated_at_utc = excluded.updated_at_utc;
                """;
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$val", NexLinkJson.Serialize(value));
            cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<T?> GetSettingAsync<T>(string key, T? defaultValue = default, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT json_value FROM app_settings WHERE setting_key = $key LIMIT 1;";
        cmd.Parameters.AddWithValue("$key", key);
        object? scalar = await cmd.ExecuteScalarAsync(ct);
        if (scalar is not string json)
            return defaultValue;

        var parsed = NexLinkJson.Deserialize<T>(json);
        return parsed is null ? defaultValue : parsed;
    }

    public ValueTask DisposeAsync()
    {
        _writeLock.Dispose();
        SqliteConnection.ClearAllPools();
        return ValueTask.CompletedTask;
    }
}

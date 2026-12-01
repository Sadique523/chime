using System.Text.Json.Serialization;

namespace Chime.Models;

public enum AncsCategory : byte
{
    Other = 0,
    IncomingCall = 1,
    MissedCall = 2,
    Voicemail = 3,
    Social = 4,
    Schedule = 5,
    Email = 6,
    News = 7,
    HealthAndFitness = 8,
    BusinessAndFinance = 9,
    Location = 10,
    Entertainment = 11
}

public sealed class NotificationItem
{
    public uint Uid { get; set; }
    public string AppIdentifier { get; set; } = string.Empty;
    public string AppName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string Category { get; set; } = "Other";
    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.Now;
    public bool PreExisting { get; set; }
    public bool Silent { get; set; }
    public bool Important { get; set; }
    public bool HasPositiveAction { get; set; }
    public bool HasNegativeAction { get; set; }
    public string PositiveActionLabel { get; set; } = string.Empty;
    public string NegativeActionLabel { get; set; } = string.Empty;
    public bool Dismissed { get; set; }
    public bool IsTest { get; set; }
}

public sealed class AppRule
{
    public string AppIdentifier { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool Muted { get; set; }
    public int Count { get; set; }
    public DateTimeOffset LastSeen { get; set; } = DateTimeOffset.Now;
}

public sealed class BleDeviceSummary
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsConnected { get; set; }
    public bool IsPaired { get; set; }
    public bool HasAncs { get; set; }
}

public sealed class AdapterStatus
{
    public bool Available { get; set; }
    public bool LowEnergySupported { get; set; }
    public bool PeripheralRoleSupported { get; set; }
    public string AdapterName { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;
}

public sealed class ConnectionSnapshot
{
    public string Phase { get; set; } = "idle"; // idle | advertising | scanning | connecting | connected | error
    public string StatusText { get; set; } = "Waiting for iPhone";
    public string? ConnectedDeviceId { get; set; }
    public string? ConnectedDeviceName { get; set; }
    public bool IsAdvertising { get; set; }
    public AdapterStatus Adapter { get; set; } = new();
    public List<BleDeviceSummary> PairedDevices { get; set; } = new();
    public List<string> RecentLogs { get; set; } = new();
}

public sealed class AppSettings
{
    public bool DoNotDisturb { get; set; }
    public bool StartWithWindows { get; set; }
    public bool ShowPreExistingToasts { get; set; }
    public bool AutoAdvertise { get; set; } = true;
    public string? PreferredDeviceId { get; set; }
    public Dictionary<string, AppRule> AppRules { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class UiStatePayload
{
    public ConnectionSnapshot Connection { get; set; } = new();
    public AppSettings Settings { get; set; } = new();
    public List<NotificationItem> Notifications { get; set; } = new();
}

public sealed class UiCommand
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("uid")]
    public uint? Uid { get; set; }

    [JsonPropertyName("action")]
    public string? Action { get; set; }

    [JsonPropertyName("deviceId")]
    public string? DeviceId { get; set; }

    [JsonPropertyName("appIdentifier")]
    public string? AppIdentifier { get; set; }

    [JsonPropertyName("muted")]
    public bool? Muted { get; set; }

    [JsonPropertyName("value")]
    public bool? Value { get; set; }

    [JsonPropertyName("theme")]
    public string? Theme { get; set; }
}

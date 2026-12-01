using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Chime.Models;

namespace Chime.Services;

public static class AncsProtocol
{
    public static readonly Guid ServiceUuid = Guid.Parse("7905F431-B5CE-4E99-A40F-4B1E122D00D0");
    public static readonly Guid NotificationSourceUuid = Guid.Parse("9FBF120D-6301-42D9-8C58-25E699A21DBD");
    public static readonly Guid ControlPointUuid = Guid.Parse("69D1D8F3-45E1-49A8-9821-9BBDFDAAD9D9");
    public static readonly Guid DataSourceUuid = Guid.Parse("22EAC6E9-24D6-4BB5-BE44-B36ACE7C7BFB");

    // Custom local GATT service so Windows advertises as a connectable BLE peripheral
    public static readonly Guid CompanionServiceUuid = Guid.Parse("A1E7C410-5B3A-4E7D-9F2C-10C4B8000001");
    public static readonly Guid CompanionInfoCharUuid = Guid.Parse("A1E7C410-5B3A-4E7D-9F2C-10C4B8000002");

    // 128-bit Service Solicitation UUID for ANCS in BLE little-endian wire order (AD Type 0x15)
    public static readonly byte[] AncsSolicitationUuidBytes =
    [
        0xD0, 0x00, 0x2D, 0x12, 0x1E, 0x4B, 0x0F, 0xA4,
        0x99, 0x4E, 0xCE, 0xB5, 0x31, 0xF4, 0x05, 0x79
    ];

    public const byte AdTypeServiceSolicitation128 = 0x15;

    // Event IDs
    public const byte EventNotificationAdded = 0;
    public const byte EventNotificationModified = 1;
    public const byte EventNotificationRemoved = 2;

    // Event Flags
    public const byte FlagSilent = 1 << 0;
    public const byte FlagImportant = 1 << 1;
    public const byte FlagPreExisting = 1 << 2;
    public const byte FlagPositiveAction = 1 << 3;
    public const byte FlagNegativeAction = 1 << 4;

    // Command IDs
    public const byte CmdGetNotificationAttributes = 0;
    public const byte CmdGetAppAttributes = 1;
    public const byte CmdPerformNotificationAction = 2;

    // Notification Attribute IDs
    public const byte AttrAppIdentifier = 0;
    public const byte AttrTitle = 1;
    public const byte AttrSubtitle = 2;
    public const byte AttrMessage = 3;
    public const byte AttrMessageSize = 4;
    public const byte AttrDate = 5;
    public const byte AttrPositiveActionLabel = 6;
    public const byte AttrNegativeActionLabel = 7;

    // App Attribute IDs
    public const byte AppAttrDisplayName = 0;

    // Action IDs
    public const byte ActionPositive = 0;
    public const byte ActionNegative = 1;

    private static readonly Dictionary<string, string> KnownAppNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["com.apple.MobileSMS"] = "Messages",
        ["com.apple.mobilephone"] = "Phone",
        ["com.apple.mobilemail"] = "Mail",
        ["com.apple.mobilecal"] = "Calendar",
        ["com.apple.reminders"] = "Reminders",
        ["com.apple.facetime"] = "FaceTime",
        ["com.apple.AppStore"] = "App Store",
        ["com.apple.Home"] = "Home",
        ["com.apple.Passbook"] = "Wallet",
        ["net.whatsapp.WhatsApp"] = "WhatsApp",
        ["net.whatsapp.WhatsAppSMB"] = "WhatsApp Business",
        ["com.google.Gmail"] = "Gmail",
        ["com.burbn.instagram"] = "Instagram",
        ["com.atebits.Tweetie2"] = "X",
        ["ph.telegra.Telegraph"] = "Telegram",
        ["com.tinyspeck.chatlyio"] = "Slack",
        ["com.hammerandchisel.discord"] = "Discord",
        ["org.whispersystems.signal"] = "Signal",
        ["com.facebook.Messenger"] = "Messenger",
        ["com.spotify.client"] = "Spotify",
        ["com.google.ios.youtube"] = "YouTube",
        ["com.microsoft.Office.Outlook"] = "Outlook",
        ["com.microsoft.skype.teams"] = "Teams",
        ["com.linkedin.LinkedIn"] = "LinkedIn",
        ["com.reddit.Reddit"] = "Reddit",
        ["com.ubercab.UberClient"] = "Uber"
    };

    public readonly record struct NotificationSourceEvent(
        byte EventId,
        byte EventFlags,
        AncsCategory Category,
        byte CategoryCount,
        uint NotificationUid)
    {
        public bool IsSilent => (EventFlags & FlagSilent) != 0;
        public bool IsImportant => (EventFlags & FlagImportant) != 0;
        public bool IsPreExisting => (EventFlags & FlagPreExisting) != 0;
        public bool HasPositiveAction => (EventFlags & FlagPositiveAction) != 0;
        public bool HasNegativeAction => (EventFlags & FlagNegativeAction) != 0;
    }

    public static bool TryParseNotificationSource(ReadOnlySpan<byte> data, out NotificationSourceEvent evt)
    {
        if (data.Length < 8)
        {
            evt = default;
            return false;
        }

        var category = Enum.IsDefined(typeof(AncsCategory), data[2])
            ? (AncsCategory)data[2]
            : AncsCategory.Other;

        var uid = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4));
        evt = new NotificationSourceEvent(data[0], data[1], category, data[3], uid);
        return true;
    }

    public static (byte[] Packet, int ExpectedAttributes) BuildGetNotificationAttributesCommand(
        uint uid,
        bool includePositiveLabel,
        bool includeNegativeLabel)
    {
        var buffer = new List<byte>(24) { CmdGetNotificationAttributes };
        Span<byte> uidBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(uidBytes, uid);
        buffer.AddRange(uidBytes.ToArray());

        int count = 0;

        // AppIdentifier (no max length)
        buffer.Add(AttrAppIdentifier);
        count++;

        // Title (max 128 bytes)
        buffer.Add(AttrTitle);
        AppendUInt16LE(buffer, 128);
        count++;

        // Subtitle (max 128 bytes)
        buffer.Add(AttrSubtitle);
        AppendUInt16LE(buffer, 128);
        count++;

        // Message (max 512 bytes)
        buffer.Add(AttrMessage);
        AppendUInt16LE(buffer, 512);
        count++;

        // Date (no max length)
        buffer.Add(AttrDate);
        count++;

        if (includePositiveLabel)
        {
            buffer.Add(AttrPositiveActionLabel);
            count++;
        }

        if (includeNegativeLabel)
        {
            buffer.Add(AttrNegativeActionLabel);
            count++;
        }

        return (buffer.ToArray(), count);
    }

    public static byte[] BuildGetAppDisplayNameCommand(string appIdentifier)
    {
        var idBytes = Encoding.UTF8.GetBytes(appIdentifier);
        var packet = new byte[1 + idBytes.Length + 1 + 1];
        packet[0] = CmdGetAppAttributes;
        Buffer.BlockCopy(idBytes, 0, packet, 1, idBytes.Length);
        packet[1 + idBytes.Length] = 0x00; // NULL-terminated per ANCS spec
        packet[2 + idBytes.Length] = AppAttrDisplayName;
        return packet;
    }

    public static byte[] BuildPerformActionCommand(uint uid, bool positive)
    {
        var packet = new byte[6];
        packet[0] = CmdPerformNotificationAction;
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(1, 4), uid);
        packet[5] = positive ? ActionPositive : ActionNegative;
        return packet;
    }

    public static bool TryParseNotificationAttributesResponse(
        ReadOnlySpan<byte> buffer,
        uint expectedUid,
        int expectedAttributeCount,
        out Dictionary<byte, string> attributes)
    {
        attributes = new Dictionary<byte, string>();
        if (buffer.Length < 5 || buffer[0] != CmdGetNotificationAttributes)
        {
            return false;
        }

        var uid = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(1, 4));
        if (uid != expectedUid)
        {
            return false;
        }

        int offset = 5;
        for (int i = 0; i < expectedAttributeCount; i++)
        {
            if (offset + 3 > buffer.Length)
            {
                return false;
            }

            byte attrId = buffer[offset];
            ushort len = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(offset + 1, 2));
            offset += 3;

            if (offset + len > buffer.Length)
            {
                return false;
            }

            attributes[attrId] = len > 0
                ? Encoding.UTF8.GetString(buffer.Slice(offset, len))
                : string.Empty;
            offset += len;
        }

        return true;
    }

    public static bool TryParseAppAttributesResponse(
        ReadOnlySpan<byte> buffer,
        out string appIdentifier,
        out string displayName)
    {
        appIdentifier = string.Empty;
        displayName = string.Empty;

        if (buffer.Length < 5 || buffer[0] != CmdGetAppAttributes)
        {
            return false;
        }

        int nullIndex = buffer.Slice(1).IndexOf((byte)0x00);
        if (nullIndex < 0)
        {
            return false;
        }

        int idEnd = 1 + nullIndex;
        appIdentifier = Encoding.UTF8.GetString(buffer.Slice(1, nullIndex));

        int offset = idEnd + 1;
        if (offset + 3 > buffer.Length)
        {
            return false;
        }

        ushort len = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(offset + 1, 2));
        offset += 3;

        if (offset + len > buffer.Length)
        {
            return false;
        }

        displayName = len > 0
            ? Encoding.UTF8.GetString(buffer.Slice(offset, len))
            : appIdentifier;
        return true;
    }

    public static DateTimeOffset ParseAncsDate(string? raw)
    {
        if (!string.IsNullOrWhiteSpace(raw) &&
            DateTime.TryParseExact(
                raw.Trim(),
                "yyyyMMdd'T'HHmmss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,
                out var dt))
        {
            return new DateTimeOffset(dt);
        }

        return DateTimeOffset.Now;
    }

    public static string FallbackAppName(string appIdentifier)
    {
        if (string.IsNullOrWhiteSpace(appIdentifier))
        {
            return "iPhone";
        }

        if (KnownAppNames.TryGetValue(appIdentifier, out var known))
        {
            return known;
        }

        var parts = appIdentifier.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var last = parts.Length > 0 ? parts[^1] : appIdentifier;
        return string.IsNullOrWhiteSpace(last) ? appIdentifier : last;
    }

    public static string FormatCategory(AncsCategory category) => category switch
    {
        AncsCategory.IncomingCall => "Incoming call",
        AncsCategory.MissedCall => "Missed call",
        AncsCategory.Voicemail => "Voicemail",
        AncsCategory.Social => "Social",
        AncsCategory.Schedule => "Schedule",
        AncsCategory.Email => "Email",
        AncsCategory.News => "News",
        AncsCategory.HealthAndFitness => "Health",
        AncsCategory.BusinessAndFinance => "Finance",
        AncsCategory.Location => "Location",
        AncsCategory.Entertainment => "Entertainment",
        _ => "Other"
    };

    private static void AppendUInt16LE(List<byte> buffer, ushort value)
    {
        buffer.Add((byte)(value & 0xFF));
        buffer.Add((byte)((value >> 8) & 0xFF));
    }
}

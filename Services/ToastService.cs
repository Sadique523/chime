using Chime.Models;
using Microsoft.Toolkit.Uwp.Notifications;

namespace Chime.Services;

public sealed class ToastService : IDisposable
{
    private const string ToastGroup = "chime-iphone";

    public event Action? OpenAppRequested;
    public event Action<uint, bool>? NotificationActionRequested;

    public ToastService()
    {
        ToastNotificationManagerCompat.OnActivated += OnToastActivated;
    }

    public void Show(NotificationItem item)
    {
        try
        {
            var builder = new ToastContentBuilder()
                .AddArgument("action", "open")
                .AddArgument("uid", item.Uid)
                .AddAttributionText(item.AppName);

            var heading = string.IsNullOrWhiteSpace(item.Subtitle)
                ? item.Title
                : $"{item.Title} — {item.Subtitle}";

            builder.AddText(heading);

            if (!string.IsNullOrWhiteSpace(item.Message))
            {
                builder.AddText(item.Message);
            }

            if (item.HasPositiveAction && !string.IsNullOrWhiteSpace(item.PositiveActionLabel))
            {
                builder.AddButton(new ToastButton()
                    .SetContent(item.PositiveActionLabel)
                    .AddArgument("action", "positive")
                    .AddArgument("uid", item.Uid)
                    .SetBackgroundActivation());
            }

            if (item.HasNegativeAction && !string.IsNullOrWhiteSpace(item.NegativeActionLabel))
            {
                builder.AddButton(new ToastButton()
                    .SetContent(item.NegativeActionLabel)
                    .AddArgument("action", "negative")
                    .AddArgument("uid", item.Uid)
                    .SetBackgroundActivation());
            }

            if (item.Silent)
            {
                builder.AddAudio(null, silent: true);
            }

            builder.Show(toast =>
            {
                toast.Tag = TagFor(item.Uid);
                toast.Group = ToastGroup;
            });
        }
        catch
        {
            // Ignore toast subsystem exceptions if notifications are blocked by Windows Focus Assist
        }
    }

    public void Remove(uint uid)
    {
        try
        {
            ToastNotificationManagerCompat.History.Remove(TagFor(uid), ToastGroup);
        }
        catch
        {
            // Ignore
        }
    }

    public void ClearAll()
    {
        try
        {
            ToastNotificationManagerCompat.History.RemoveGroup(ToastGroup);
        }
        catch
        {
            // Ignore
        }
    }

    private void OnToastActivated(ToastNotificationActivatedEventArgsCompat e)
    {
        try
        {
            var args = ToastArguments.Parse(e.Argument);
            var action = args.TryGetValue("action", out var act) ? act : "open";

            if (action is "positive" or "negative" && args.TryGetValue("uid", out var uidStr) &&
                uint.TryParse(uidStr, out var uid))
            {
                NotificationActionRequested?.Invoke(uid, action == "positive");
                return;
            }

            OpenAppRequested?.Invoke();
        }
        catch
        {
            OpenAppRequested?.Invoke();
        }
    }

    private static string TagFor(uint uid) => $"n{uid}";

    public void Dispose()
    {
        ToastNotificationManagerCompat.OnActivated -= OnToastActivated;
    }
}

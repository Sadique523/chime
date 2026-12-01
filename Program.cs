using Chime.Services;
using Microsoft.Toolkit.Uwp.Notifications;

namespace Chime;

internal static class Program
{
    private const string MutexName = @"Local\Chime_iPhone_Notify_SingleInstance";

    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew)
        {
            return;
        }

        ApplicationConfiguration.Initialize();

        var startMinimized = args.Any(a =>
            string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase)) ||
            ToastNotificationManagerCompat.WasCurrentProcessToastActivated();

        var settings = new SettingsStore();
        var ble = new AncsBleService(settings);
        var toasts = new ToastService();

        using var mainForm = new MainForm(settings, ble, toasts, startMinimized);
        Application.Run(mainForm);
    }
}

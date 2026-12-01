# Chime

A lightweight native Windows 11 tray app and companion window that mirrors iPhone notifications over Bluetooth LE using Apple's **ANCS (Apple Notification Center Service)** — no iOS app or jailbreak required.

## Features

- **Real-time iPhone notifications as native Windows toasts** — shows app name, title, subtitle, message body, and interactive actions (Dismiss / Accept / Decline).
- **Two-way dismissal sync** — dismissing on Windows clears the alert on iPhone, and clearing on iPhone removes the Windows toast automatically.
- **Per-app mute controls** — silence noisy apps from popping Windows toasts while keeping them in your feed.
- **Do Not Disturb & Start with Windows** — quick toggles in both the companion window and the system tray menu.
- **Minimal Light & Dark UI** — compact window synced with the native Windows 11 title bar, live green-light connection status, and a dynamic system tray icon.

## Pairing your iPhone

1. Launch **Chime** (it advertises Apple ANCS support over Bluetooth LE automatically).
2. Open **Windows Bluetooth Settings** and pair your iPhone (or connect to this PC from **iPhone → Settings → Bluetooth**).
3. Accept the pairing code on both devices, then tap **Allow** when iPhone asks to share system notifications.
4. If alerts don't appear yet, tap **(i)** next to this PC in **iPhone → Settings → Bluetooth** and turn on **Share System Notifications**.

## Build & Run

```powershell
dotnet build Chime.csproj -c Release
.\bin\Release\net8.0-windows10.0.19041.0\Chime.exe
```

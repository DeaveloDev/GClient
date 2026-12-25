# GClient

A glass-styled Windows utility for repetitive clicking, holding, typing, and timed shutdowns.

## Why GClient?

I'm a software engineering student who likes to game. Between study projects and gaming, I kept needing small automation tools — an auto clicker, a mouse/key holder, an auto typer, and a shutdown timer. Using a separate app for each task cluttered my screen and taskbar.

So I built GClient: all of those tools in one package with a clean, glass-styled interface.

## Download

Open **Releases** and download the build you want:

- **GClient standalone** — recommended. Works immediately on Windows without installing anything.
- **GClient .NET build** — smaller download. Requires the [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0).

Both are single-file portable EXEs. No installer is needed.

> If Windows shows “Windows protected your PC”, click **More info → Run anyway**. The app is unsigned.

## Features

- **Auto Clicker** — single/double clicks, configurable interval, click duration, start delay, click limit or timer, target modes, humanization, and visual triggers.
- **Holder** — hold a mouse button or keyboard key until stopped or for a set duration.
- **Auto Typer** — message list, per-message editing, pauses, line breaks, typing speed, jitter, repeat or infinite runs, and reset hotkey.
- **Macro Recorder** — record and play back keyboard and mouse sequences, with optional looping.
- **Shutdown Timer** — countdown for shutdown, restart, hibernate, sleep, logout, or lock.
- **Themes** — six glass colour themes and adjustable tint strength.
- **Global Hotkeys** — customize start/stop and reset hotkeys.

## Quick Start

1. Download and run `GClient`.
2. Choose a tab: **Auto Clicker**, **Holder**, **Auto Typer**, or **Shutdown Timer**.
3. Adjust the options and press the main button or its hotkey.
4. Use the Settings tab to change themes, hotkeys, and behaviour.

Default hotkeys can be viewed and changed under **Settings → Global Hotkeys**.

## Notes

- Designed for Windows 10/11 x64.
- GClient sends real mouse and keyboard input. Use it responsibly and only in apps or games where automation is allowed.
- Shutdown and power actions execute real system commands. Save your work before using them.
- Settings are stored at `%APPDATA%\GClient\settings.json`.

## Build From Source

Requirements: .NET 9 SDK.

```powershell
dotnet publish GClient.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

For a standalone build:

```powershell
dotnet publish GClient.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish-standalone
```

## License

GClient binaries are free to download and use. The source code is publicly viewable for reference and learning; no permission is granted to copy, modify, or redistribute the source code without written permission.

© 2026 GClient. All rights reserved.

# Screen Management 🖥

> A lightweight Windows display management utility for quick switching display modes, HDR states, and circadian screen brightness via global hotkeys and system tray.

## 📸 Screenshots

### Main Window

![Main Window](docs/screenshots/main-window.png)

### Hotkey Settings

![Hotkey Settings](docs/screenshots/hotkey-settings.png)

## ✨ Features

- 🖥 **One-click display mode switching**: PC screen only / Duplicate / Extend / Second screen only
- 🎨 **HDR management**: Toggle HDR on/off for HDR-capable displays
- ☀ **Brightness control & 24-hour circadian brightness curves**:
  - Three-tier hardware backend (**HDR SDR white level → WMI → DDC/CI**) for internal and external displays; unsupported monitors are disabled for selection and safely skipped during execution
  - Built-in default circadian curve and reusable named curve presets with an interactive 24-hour drag-and-drop canvas and precise node editor (periodic monotone cubic interpolation)
  - Configure fixed brightness or a shared brightness curve for one, multiple, or all brightness-capable monitors in hotkeys and composite actions, with full state-restore support
  - Background clock-aligned scheduler (configurable 1–60 minutes, default 15 minutes) with wake-from-sleep, hot-plug/HDR channel resync, and persistence across restarts
  - Real-time brightness sliders and quick curve selectors directly on main window display cards
- ⌨ **Global hotkeys**: Customizable keyboard shortcuts
- 🔗 **Composite actions**: Execute multiple operations with one shortcut (e.g., extend mode + HDR + brightness curve or fixed brightness)
- 📌 **System tray**: Real-time status icon with context menu
- 🚀 **Auto-start**: Start minimized to system tray
- 🔄 **In-app update & auto-install**: Check for the latest GitHub Release from the tray menu or About window, automatically match your current package flavor (self-contained or framework-dependent), verify SHA-256 integrity, and perform in-place replacement via a background updater script

## 📋 Requirements

- Windows 10 2004+ / Windows 11
- .NET 10 Desktop Runtime (framework-dependent version)
- x64 architecture

## 📥 Installation

Download the latest version from [Releases](https://github.com/qiuhaotc/ScreenManagement/releases).

| File | Description |
|------|-------------|
| `ScreenManagement-vX.Y.Z-win-x64-full.zip` | Self-contained, no .NET Runtime required, larger size |
| `ScreenManagement-vX.Y.Z-win-x64.zip` | Framework-dependent, smaller size, requires [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) |

## ⌨ Default Hotkeys

| Shortcut | Action |
|----------|--------|
| Ctrl+Shift+F1 | PC screen only |
| Ctrl+Shift+F2 | Extend mode |
| Ctrl+Shift+F3 | Second screen only |

Hotkeys can be customized in the settings page.

## 🛠 Development

### Prerequisites

- .NET 10 SDK
- Windows 10/11
- Visual Studio 2026+ or VS Code with C# extension

### Build

```bash
dotnet restore
dotnet build
dotnet run --project src/ScreenManagement.UI
dotnet test src/ScreenManagement.Test/ScreenManagement.Test.csproj
dotnet publish src/ScreenManagement.UI/ScreenManagement.UI.csproj --configuration Release --runtime win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
```

### CI/CD & Release

- Pushes to `main` and pull requests targeting `main` run build, unit tests, and release script validation automatically.
- Uses three-segment semantic versioning `vMAJOR.MINOR.PATCH` (with `Directory.Build.props` `<Version>` as the single source of truth). Running `./build/Publish-Release.ps1` computes the next version, updates `CHANGELOG.md`, and pushes an annotated tag to trigger `.github/workflows/release.yml`, which verifies version alignment, runs tests, publishes both single-file zips with `release-metadata.json`, and publishes the GitHub Release.

## 📄 License

MIT License

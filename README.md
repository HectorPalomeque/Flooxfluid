# Flooxfluid

A macOS Drift-inspired **screensaver for Windows**. Flooxfluid combines the fluid renderer from the [Flux web app](https://flux.sandydoo.me/) with native Windows settings, a Now Playing widget, and colors that can follow your album art.

**[Download Flooxfluid Setup for Windows x64](https://github.com/HectorPalomeque/Flooxfluid/releases/download/v1.0.0/Flooxfluid-Setup.exe)** · [All release files](https://github.com/HectorPalomeque/Flooxfluid/releases/tag/v1.0.0)

![Flooxfluid running full-frame in the Plasma palette](screenshots/plasma-running.jpg)

## Now Playing and Dynamic Album Art

The optional **Now Playing** widget shows artwork, title, artist, album, and playback progress from eligible Windows media apps. Choose its size and display, hide the progress bar, or use the app allowlist, blocklist, and preferred app setting to control which source it follows.

**Dynamic Album Art** samples the selected cover to color the animation. It still works with the widget hidden. The examples below show the same renderer using two different covers.

| Afterglow: warm colors | Low Tide: cool colors |
| --- | --- |
| ![Flooxfluid running with warm pink and amber colors and the Now Playing card for Ember Lines](screenshots/dynamic-afterglow.jpg) | ![Flooxfluid running with cool blue and turquoise colors and the Now Playing card for Blue Current](screenshots/dynamic-low-tide.jpg) |

*Actual Flooxfluid renders. Track details and cover images in these screenshots are fictional demo data.*

![Animated demonstration of the Now Playing cover changing and the fluid palette following it](screenshots/dynamic-album-art.gif)

## Palettes and display options

- **Fixed palettes:** Original, Plasma, Poolside, Gumdrop, Silver, and Freedom.
- **Transitions Palette:** Choose which palettes take part, set their order or randomize it, and control the interval and fade duration. Six colors retain the original palette images; seven to ten use generated color stops.
- **Multiple displays:** The animation fills connected displays. Palettes can change together or alternate across displays; choose where the widget appears separately.
- **Input controls:** Optionally hide the pointer or block dedicated media and volume keys while the saver runs. Press Esc or move the mouse to exit.

![Flooxfluid running in Transitions Palette mode](screenshots/transitions-running.jpg)

## Settings

| Appearance and pointer controls | Widget and media source filters |
| --- | --- |
| ![Appearance tab showing Dynamic Album Art, artwork color count and pointer options](screenshots/appearance.png) | ![Now Playing tab with progress control, filter mode, list, and preferred media source](screenshots/now-playing-settings.png) |

| Palette rotation | Fluid simulation |
| --- | --- |
| ![Transitions Palette tab showing the color count, interval and palette order](screenshots/transitions-settings.png) | ![Advanced fluid tab containing the line, flow and noise settings](screenshots/advanced-fluid.png) |

## Install on Windows

1. Download and run [Flooxfluid-Setup.exe](https://github.com/HectorPalomeque/Flooxfluid/releases/download/v1.0.0/Flooxfluid-Setup.exe) (Windows x64).
2. Leave **Use Flooxfluid as my Windows screen saver** checked if you want to activate it now. If you already have a Windows screen saver wait time, Setup keeps it.

Setup includes .NET 8. It uses the existing WebView2 Runtime, or downloads and installs it automatically if missing. Only that first-time WebView2 download requires internet access. After installation, open **Flooxfluid → Settings** or **Flooxfluid → Preview** from the Start menu.

[Installer SHA-256](https://github.com/HectorPalomeque/Flooxfluid/releases/download/v1.0.0/Flooxfluid-Setup.exe.sha256)

### Portable ZIP

1. Download `Flooxfluid-1.0.0-win-x64.zip` from [Releases](https://github.com/HectorPalomeque/Flooxfluid/releases/tag/v1.0.0). Install the [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) and [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) if you do not already have them.
2. Extract the **whole ZIP** into a permanent folder. `Flooxfluid.scr` needs its neighboring files.
3. Open `Settings.cmd` to configure it or `Preview.cmd` to try it without changing your current Windows screen saver.
4. To use it automatically, right-click `Flooxfluid.scr` and choose **Install** (under **Show more options** on Windows 11). In Windows Screen Saver Settings, choose a wait time and apply it.

The release ZIP's SHA-256 is:

```text
49216ac487bafe0c9bb229c9e1925a7eaa4c51d4b9f4d26886e23fe5024292d6
```

## Build from source

On Windows, install the .NET 8 SDK and run `pwsh -File .\Build-Release.ps1`. This builds the Windows x64 ZIP and writes its SHA-256 alongside it. The checked-in `dist` contains the adapted, prebuilt renderer used by the Windows host; this build does not recompile the upstream WebAssembly. To run the isolated preview checks, use `pwsh -File .\tests\Smoke-Preview.ps1 -ReleaseFolder <extracted release folder>`.

Settings are normally stored in `%LOCALAPPDATA%\Flooxfluid`. Detailed diagnostic logging is off by default. If enabled, logs may include media titles and artists; check them before sharing.

## Credits

Windows adaptation and added features by Héctor Palomeque. The renderer and original palette images come from Sander Melnikov's [Flux project](https://github.com/sandydoo/flux). Flooxfluid is an independent adaptation, not an official Flux or Apple release. The original copyright and [Flux MIT license](Licenses/Flux-LICENSE.txt) are included. See [Third-party notices](THIRD-PARTY-NOTICES.md) for the other bundled components.


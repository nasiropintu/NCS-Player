# NCS Player

NCS Player is a Windows media player project built with WPF and .NET 8. Playback uses the LibVLC engine through LibVLCSharp.

## Build

Open `NcsPlayer.csproj` in Visual Studio or build it with the .NET SDK on Windows.

GitHub Actions builds a self-contained Windows x64 package on pushes, pull requests, or when started manually. Download the `NCSPlayer-win-x64` artifact from the workflow run, extract it, and run `NCSPlayer.exe`. Keep the included `libvlc` folder beside the executable; it contains VLC runtime files required for playback. Push a version tag such as `v0.1.0` to also create a GitHub Release with the app ZIP attached.

## Product direction

- Windows only
- Visual style aligned with NCS Accounts
- Local media playback
- Common audio and video formats through the bundled VLC engine
- Load an external subtitle file while video is playing
- Planned subtitle generation using Whisper with models downloaded on demand
- Planned local subtitle translation using Argos Translate, with model licenses checked per language pack

AI subtitle generation and translation are planned and are not implemented yet. External subtitle loading is available.

## Third-party notices

NCS Player uses LibVLCSharp and VideoLAN LibVLC for Windows. The Windows LibVLC package is licensed under LGPL-2.1-or-later. See the package license and VideoLAN's [redistribution guidance](https://docs.videolan.me/vlc-user/desktop/3.0/en/support/faq/legalconcerns.html) before distributing builds. The Windows runtime package is large and is included in published builds.

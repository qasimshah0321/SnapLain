# SnapLain for macOS

A port of SnapLain to macOS, built with [Avalonia](https://avaloniaui.net) on .NET 8. The Windows app in `../src` is unchanged; this folder is a separate copy.

> **Status: preview.** It builds and its editor, file format and windows have been checked off-screen, but it has not been run on a real Mac yet. Expect rough edges until it has.

## What works

| Feature | macOS version |
|---|---|
| Capture a region or window | macOS's own picker (`screencapture -i`): drag a region, or press Space to pick a window |
| Fullscreen / In 3 s | Main display |
| Global shortcut | Default ⌃⇧X; change it in Settings |
| Menu bar icon | Capture, Fullscreen, Capture in 3 seconds, Open SnapLain, Settings, Quit |
| Editor | All the Windows tools: arrow, line, rectangle, ellipse, highlight, blur, step, text, eraser, crop; undo/redo; zoom |
| Save | PNG, JPEG, and `.snaplain` projects. Project files are interchangeable with the Windows app |
| Copy | To the clipboard as an image |
| Share | Print (via Preview), Email (Mail with the image attached), WhatsApp, Show in Finder |
| Open at login | Through a LaunchAgent; starts in the background |

Not yet ported: **scrolling capture** (`Capture/Scrolling` has the stitcher ready for it) and capturing all displays at once.

## Build and run on a Mac

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bash
cd mac/src/SnapLain
dotnet run
```

## Make SnapLain.app and a .dmg

```bash
cd mac/packaging
chmod +x build-app.sh
./build-app.sh                    # Apple Silicon
./build-app.sh --arch x64         # Intel
./build-app.sh --arch universal   # both in one app
```

The output goes to `mac/packaging/Output/`: `SnapLain.app` and `SnapLain-<version>-<arch>.dmg`.

The default build is ad-hoc signed, which is fine on your own Mac. Other people downloading it will be told it "can't be checked for malware"; they have to right-click › Open the first time. To avoid that, sign and notarize it with an Apple Developer account (USD 99/year):

```bash
xcrun notarytool store-credentials snaplain --apple-id you@example.com --team-id TEAMID   # once
SIGN_IDENTITY="Developer ID Application: Your Name (TEAMID)" NOTARY_PROFILE=snaplain ./build-app.sh
```

### Without a Mac

`.github/workflows/mac-build.yml` builds both .dmg files on a GitHub-hosted Mac whenever `mac/` changes, or on demand from the repository's **Actions** tab › **macOS build** › **Run workflow**. Download them from the run's **Artifacts**.

## Permissions macOS will ask for

- **Screen Recording.** Needed to capture anything other than the wallpaper. SnapLain asks the first time you capture; turn it on in System Settings › Privacy & Security › Screen & System Audio Recording, then quit and reopen SnapLain. Settings shows the current state.
- **Automation (Mail, Finder).** Asked the first time you use Share › Email or Show in Finder.

The global shortcut uses the Carbon hotkey API, so it doesn't need Accessibility permission.

## Where things are stored

- Settings: `~/Library/Application Support/SnapLain/settings.json`
- Captures: `~/Pictures/SnapLain Screenshots` by default (change it in Settings)
- Login item: `~/Library/LaunchAgents/io.github.qasimshah0321.snaplain.plist`

## Layout

```
mac/
  SnapLain.Mac.sln
  src/SnapLain/
    Capture/      screencapture wrapper; scrolling stitcher (not wired up yet)
    Editor/       editor window, canvas, annotation model
    IO/           images, capture library, .snaplain project files
    Platform/     macOS glue: global hotkey, shell/AppleScript, Screen Recording permission
    Settings/     settings, shortcut, login item, settings page
    Sharing/      print, email, WhatsApp
    Theme/        colours, icons, control styles
  packaging/      Info.plist, entitlements, build-app.sh
```

## Roadmap

1. Run it on a real Mac and fix what turns up.
2. Scrolling capture.
3. Fullscreen capture of every display.
4. A monochrome template icon for the menu bar, so it follows light/dark mode.
5. Signed and notarized releases, then the Mac App Store, which also needs sandboxing.

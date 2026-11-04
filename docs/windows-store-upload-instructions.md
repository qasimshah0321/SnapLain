# Publishing SnapLain on the Microsoft Store

SnapLain is published as a free MSIX package. The Store signs the package itself, so no code-signing
certificate is needed, users don't see a SmartScreen warning, and the Store delivers updates.

## 1. Developer account

Register at https://partner.microsoft.com/dashboard/registration and choose **Individual**. Microsoft
stopped charging individual developers in 2025; check the page for the current terms.

## 2. Reserve the name

In Partner Center: **Apps and games → New product → MSIX or PWA app**, and reserve **SnapLain**.

## 3. Put the package identity in the build

Open **Product management → Product identity** and copy these three values into
`installer/msix/store-identity.json`:

| Partner Center field                  | `store-identity.json` key |
| ------------------------------------- | ------------------------- |
| Package/Identity/Name                 | `IdentityName`            |
| Package/Identity/Publisher (`CN=...`) | `Publisher`               |
| Package/Properties/PublisherDisplayName | `PublisherDisplayName`  |

The values committed in the file are local-test placeholders; the Store rejects a package built with them.

## 4. Build the package

```powershell
powershell -ExecutionPolicy Bypass -File installer\build-msix.ps1
```

This writes `installer\Output\SnapLain-<version>.msix`. The version comes from `<Version>` in
`src/SnapLain/SnapLain.csproj` (the package uses it with a fourth part of `.0`, as the Store requires); every
new submission needs a higher version.

To try the package on your own PC first (needs Windows Developer Mode):

```powershell
powershell -ExecutionPolicy Bypass -File installer\build-msix.ps1 -Register
# remove it afterwards:
Get-AppxPackage *SnapLain* | Remove-AppxPackage
```

## 5. Fill in the submission

- **Pricing and availability:** Free; pick the markets (all markets is fine).
- **Properties:** category *Photo & video* or *Productivity*.
- **Privacy policy URL:** https://github.com/qasimshah0321/PixoraCapture/blob/main/PRIVACY.md
- **Age ratings:** complete the questionnaire (SnapLain has no user-generated content sharing, chat or purchases).
- **Packages:** upload the `.msix` from step 4.
- **Store listing:** description, feature list and screenshots (the ones in `screenshots/` work). Don't
  mention Snagit or other trademarks in the name, description or keywords.
- **Submission options → restricted capability:** Partner Center asks why SnapLain uses `runFullTrust`.
  Explain that it is a desktop (WPF) app that needs full trust to capture the screen, register a global
  capture shortcut and show a notification-area icon.

Submit for certification; it usually takes from a few hours to about 3 days.

## Updates

Bump `<Version>` in `SnapLain.csproj`, rebuild with `build-msix.ps1`, and create a new submission in Partner
Center with the new package. Installed copies update automatically.

## How the Store build differs

- **Start with Windows** uses the package's startup task (`SnapLainStartup` in
  `installer/msix/AppxManifest.xml`) instead of the registry Run key; `Settings/StartupRegistration.cs`
  picks the right one at run time.
- Settings in `%AppData%\SnapLain` are kept in the package's private storage and removed on uninstall;
  captures in Pictures are unaffected.

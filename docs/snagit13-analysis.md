# Snagit 13 → Pixora: static analysis ledger

Target: TechSmith Snagit 13.0.3.7115, `C:\Program Files (x86)\TechSmith\Snagit 13\`
(1,942 files, 143 MB, 32-bit x86). Analysed with REA 6.8.0, static only — nothing was executed.
Managed assemblies were copied to `.rea-targets/snagit13/` for analysis (REA path rule on Windows).

Legend: **O** = observed in shipped metadata · **I** = inferred · **U** = unknown

## Architecture

| Layer | Files | Evidence |
|---|---|---|
| Capture app (native MFC host, tray, hotkeys) | `Snagit32.exe` (7.3 MB) | O — imports, `ev_5eed21d8…` |
| Editor app (native MFC host) | `SnagitEditor.exe` (7.7 MB) | O — file inventory |
| Capture UI (WPF, MVVM) | `CaptureDotNet.dll` (292 types) | O — `ev_18b18102…` |
| Editor UI (WPF, MVVM) | `EditorDotNet.dll` (322 types) | O — `ev_8e42606f…` |
| C++/CLI bridges native↔WPF | `CaptureInterop.dll`, `EditorInterop.dll`, `SnagitCommonInterop.dll` | O — `GeneratedClasses::C*` imports in Snagit32 |
| Screen recorder SDK | `CRecorderSDK` (TechSmith::ScreenRecorder), `AVStreamEncoder.*` (Media Foundation MP4) | O — delay imports |
| Scrolling capture stitching | `ScrollingCapture::StitcherFactory/PreviewImage` on OpenCV 3.0 (`opencv_core/imgproc300`) | O — imports |
| Rendering | GDI+, Direct2D/DirectWrite, D3D11, cairo + pango (text) | O — imports |
| Imaging codecs | LEADTOOLS (`Ltkrn15u`, `Ltclr15u`), PDFNet / PDFLib | O — file inventory, PDFPage imports |
| Services | Identity sign-in, cloud share (`ShareController`), updater, Trackerbird telemetry (`tb*`) | O — imports |

Pattern (I): native MFC shells own the windows/message loop and host WPF views through
interop DLLs; each WPF panel is `IXxxController` (native side) + `IXxxInterop` + `XxxVm`.

## Capture features (O — CaptureDotNet enums, `ev_3f679dd1…`)

- Modes: `AllInOne`, `Image`, `Video`
- Selection: Region, Window, ScrollingWindow, Menu, Freehand, Fullscreen, Panoramic,
  MultipleArea, Clipboard, File, Object, ScannerCamera (TWAIN)
- Region: Prompt / Fixed size · Window: Active / Prompt
- Timed capture: Delay, Interval, Schedule
- Share/outputs: File, Email, FTP, Program, Printer, Clipboard
- Output formats: BMP, TIFF, JPEG, GIF, PNG, TGA, RAS, WMF, EPS, OS2, WFX, EMF, WPG, PSD, ICO, CUR, PDF, **SNAG** (native project), MHT
- OneClick floating widget: Collapsed / Expanded / ExpandedPlusOptions / ExpandedMoving
- Video: recorder HUD, countdown, pause, webcam toggle, mic selection + volume meter, cursor recording, MP4 via Media Foundation
- Presets with hotkeys, import/export of preset profiles

## Editor features (O — EditorDotNet enums, `ev_4ae43a46…`)

- Tools: Selection, Callouts, Pen, Highlight, Arrow, Shape, Line, Fill, Eraser, Step, Stamp,
  Blur, Crop, VectorSelection, CutOut, Text, Magnify
- Shapes: Rectangle, RoundedRectangle, Ellipse, Polygon · Arrows: filled barbed / equilateral / line
- Pen tips: square, round, horizontal, vertical, slashes · Blur: smooth / pixelate
- Selection shapes: rect, ellipse, freehand, polygon, multiple
- Step numbering: circle / square (± pointed) · Callouts: 24 shape presets
- CutOut edges (H/V): none, fade, tear, sharktooth, wave, saw
- Effects: border, shadow, filter, color adjust, watermark, edges, rotation, resolution, trim
- Toolbar: undo/redo, new image, new-from-clipboard, open, save/save-as, duplicate, flatten, rotate, print
- Also: quickstyles, stamp gallery, tagging/library, undo-stack window, zoom, resize canvas,
  create GIF from video, video trim/cut frames, recent-captures tray

## Unknowns / next probes

- U: `.SNAG` file layout → inspect a sample `.snag` file (likely a container; check for ZIP/OLE).
- U: native capture internals (DWM/GDI/DXGI path, window/object detection) — needs Ghidra
  (`GHIDRA_INSTALL_DIR`) to decompile `Snagit32.exe`.
- U: scrolling-stitch algorithm details beyond OpenCV `CalculateSimilarity` use.

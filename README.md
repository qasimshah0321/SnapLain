# SnapLain

A small Windows screen-capture, screen-recording, video-editing and annotation tool (C# / WPF / .NET 8).
Its feature set is modelled on a study of Snagit 13 (`docs/snagit13-analysis.md`), but all code is original.

## Screenshots

**Main window**: start a capture (region or window, scrolling, fullscreen, or a 3-second delay) or **Record** a screen
video with your voice, browse recent captures and recordings (and **Edit video** to add text and trim), and change the save folder and shortcuts under Settings.

![SnapLain main window](screenshots/Mainwindow.png)

**Editor**: annotate a capture with arrows, lines, shapes, highlights, blur, numbered steps, text and the eraser;
pick a colour and width at the top right; save, export, copy, or use **Share** to print, email or send to WhatsApp.

![SnapLain editor](screenshots/editor.png)

**Video editor**: put text over a recording, drag it on the video and set when it shows on the timeline;
zoom in on what matters (or let **Auto zoom** follow your clicks), add **captions** of what you said, trim the
start and end with the yellow grips, then **Export video** to save a new MP4.

![SnapLain video editor](screenshots/VideoEditor.png)

**Meetings**: start a live meeting, send the link, and people join from any browser: cameras, sound, screen
sharing and chat, like Zoom or Loom. Record the meeting with one click; it lands in Recent captures, ready for the
video editor.

**Camera in recordings**: turn on **Camera** in Settings › Screen recording and your webcam joins the video in a
rounded (or round) bubble. Drag it where you want while recording; here a finished recording is open in the video editor.

![Screen recording with the camera bubble](screenshots/CamRecoding.png)

## Features

**Capture**
- All-in-one capture: the screen freezes, drag to select a region or click to grab the highlighted window
- Fullscreen (all monitors) and delayed capture: wait 1, 2, 3, 5 or 10 seconds (Settings › Delayed capture) to open a
  menu first. A countdown badge shows in the corner without taking the focus, and is left out of the shot; Esc calls it off
- **Copy text from the screen** (main window or tray): drag over any text, even in a picture or a paused video, and it
  goes to the clipboard. Read offline by the OCR engine built into Windows, in the languages installed in Windows
- Scrolling capture: pick the area that scrolls (or a window); SnapLain scrolls it with the mouse wheel and stitches one tall image.
  Sticky headers/footers are kept once and a moving scrollbar is trimmed. Press Esc to stop early.
- **Magnifier while selecting**: a loupe next to the pointer shows the pixels under it, enlarged, with a crosshair,
  the position (or the size while dragging) and the colour. Arrow keys move the pointer one pixel (Shift: ten), **C**
  copies the colour as hex, **M** hides or shows the loupe (remembered)
- **Pin to screen**: **Pin** (main window, tray, the editor's Share menu, or a capture's pin button) keeps a screenshot
  floating on top of every window, at its real size, to compare or copy from. Drag to move it, scroll to zoom,
  Ctrl+scroll to see through it, double-click to edit, Esc or middle-click to close; right-click for copy, save and more
- **Capture the same area again** (right-click **Capture**, or the tray): the last area captured or recorded, straight
  away, for before/after shots. While choosing an area, **R** picks the same one as last time
- **After a capture** (Settings): open the editor each time (as before), or skip it and **copy** the screenshot,
  **just keep it**, or **pin** it on top. It's always kept in Recent captures, to edit later
- Global capture shortcut, **Ctrl+Shift+X** by default, and recording shortcut, **Ctrl+Alt+R** (change them in Settings)

**Screen recording**
- **Record** (or **Ctrl+Alt+R** anywhere): drag an area, click a window or press **F** for the whole screen. A bar
  below the area keeps it simple: the area's size, **Full screen**, small icons showing whether the microphone,
  system sound and camera are on, **Record** (Enter) and **Cancel** (Esc). Drag again to change the area.
- **Settings › Screen recording**: switch **Microphone** (your voice), **System sound** (what the PC plays) and the
  **3-second countdown** on or off. Each sound source has a **live level meter**, so you can check your voice is picked
  up; a missing or blocked device says so under its switch. **Choose the microphone** when there are several (a headset,
  a USB mic); if it's unplugged, recordings use the Windows default instead
- **Reduce background noise** (under Microphone, on by default): fans, hum, hiss and room noise are turned down so
  your voice stands out, as in call apps. It runs on the PC as you record and leaves a clean voice as it is
- **Show clicks** (on by default): a ring spreads from each click, red for left and blue for right.
  **Highlight the pointer** puts a soft yellow circle behind it, so viewers can follow it
- **Show keyboard shortcuts** (Settings › Screen recording): shortcuts such as **Ctrl + C** or **Alt + Tab** appear at the
  bottom of the video, for tutorials. Only shortcuts and keys like Enter, Esc or F5 show: plain typing (passwords,
  messages) never does
- **Camera** (Settings › Screen recording › Camera): your laptop camera in a **bubble on the video**, with
  **rounded corners** or a **circle**, Small / Medium / Large, mirrored or not, and which camera if there are several.
  - The bubble appears when you press Record, so you can place it during the countdown. **Drag it** anywhere inside
    the area and **scroll** on it to resize; the video follows live, and SnapLain remembers the spot for next time
  - **Background**, as in video-call apps: **Blur** or **Strong blur** what's behind you, or replace it with a built-in
    backdrop (**Studio**, **Sunrise**, **Ocean**) or **a picture of your own**. Choose it in Settings, or
    **right-click the bubble** during the countdown to try them live before recording starts. It runs offline on the
    PC (Windows ML with Google's MediaPipe selfie segmentation model; see `THIRD-PARTY-NOTICES.md`)
  - The camera is drawn into the video itself (sharp at any display scaling); the bubble window is left out of the
    capture so it never appears twice
  - When the recording stops, the bubble **stays on screen** until you click its **×**, which turns the camera off
  - If the camera is blocked (Windows Settings › Privacy & security › Camera), in use by another app or missing,
    the bubble and a notification say so and the recording carries on without it
- **Frame rate and quality** (Settings › Screen recording › Video): **30 fps** for most things or **60 fps** for smooth
  scrolling, games and animation (areas above 2560 × 1440 are scaled down at 60 fps to fit the encoder), and
  **Smaller file**, **Standard** or **High quality**
- SnapLain records exactly that area to an **MP4**: H.264 video at 30 or 60 fps with the mouse pointer
  (Media Foundation; uses the graphics card's encoder when available) and AAC sound, both sources mixed into one track
- The microphone needs Windows Settings › Privacy & security › Microphone › "Let desktop apps access your microphone";
  if a sound source can't be opened, recording carries on without it and a notification says why
- A small toolbar shows the time with **Draw**, **Pause/Resume** and **Stop**; a red outline marks the area. Neither
  appears in the video, and the toolbar never takes focus from the app being recorded (drag it aside if it's in the way)
- **Draw on the screen while recording**: press the pen on the toolbar and draw with a **pen**, **arrow**, **box** or
  **highlighter** in five colours; the drawing is in the video. Drawings fade after 3 seconds, or tick **Keep** to keep
  them until **Clear**. Right-click (or the pen again) goes back to using your apps
- Every click is noted with the recording, so the video editor can zoom in on it
- Stop from the toolbar, the tray menu (**Stop recording**) or the recording shortcut (Ctrl+Alt+R; it also cancels the
  countdown). The video is saved to the
  screenshot folder as `SnapLain_yyyy-MM-dd_HH-mm-ss.mp4` and shows up in Recent captures
- Areas larger than 4096 × 2304 (e.g. several monitors) are scaled down to fit the encoder
- **Camera only** and **sound only** (right-click **Record**, or the tray): a video of just you, from the camera, with
  its bubble on screen as a preview; or only the microphone and/or the computer's sound, saved as an `.m4a`. Both use
  the same toolbar (Pause, Stop) and land in Recent captures

**Video editor** (Recent captures › a recording's **Edit video** button)
- **Text over the video**: **Add text** (T, or double-click the video where it should go), type it, drag it into
  place. Size, colour, bold, a background box (or an outline that stays readable on any picture) and fade in/out
- A **timeline** shows each text as a bar: drag it to change when the text shows, or drag its ends; edges snap to
  the playhead. Exact times can be typed too
- **Zoom**: **Zoom** (Z) zooms in from the playhead; drag the box on the video to choose the spot and **How close**
  (1.2× to 4×), and the bar's ends on the timeline to choose when. It eases in and out smoothly. **Auto zoom** places
  a zoom on each run of clicks made while recording (shown as dots on the video track), panning straight from one
  to the next; zooms you placed yourself are kept. Text stays where you put it while the picture zooms
- **Arrows, boxes, highlights and blur**: pick **Arrow** (A), **Box** (R), **Highlight** (H) or **Blur** (B) and drag on the
  video. Drag a shape to move it, or its round handles to reshape it (Shift keeps arrows straight and boxes square);
  thickness and colour in the side panel. Shapes show for 4 seconds from the playhead, a blur until the end, each as
  a bar on the timeline. They zoom with the picture, and a blur hides what's under it in the export, even when zoomed
- **Captions**: **Add captions** writes down what's said, with Windows' own speech recognition (offline, nothing
  leaves the PC), as short timed captions along the bottom of the video, sharing one lane on the timeline. Click one
  to correct it like any text. Exporting also saves them beside the video as a subtitles file (`.srt`)
- **Trim**: drag the yellow handles of the video track, or press **I** / **O** to start or end at the playhead
- **Cut out** a part in the middle: **Cut out** (X) marks a section from the playhead in red on the video track; drag
  its ends or the whole section to fit, and **Del** puts it back. Playback jumps over cuts, so you hear and see the
  video as it will be exported
- **Speed up** (S) a slow part instead of cutting it (an install, a page loading): it plays **2×, 4× or 8×** as fast,
  without sound, shown in blue on the video track. Any cut can be switched to a speed and back in the side panel
- **Remove silences** cuts out every pause of 2 seconds or more, measured against the recording's own background
  noise and keeping a moment either side so words aren't clipped. Each is an ordinary cut to drag or put back (Del),
  and Undo takes them all back
- **Crop and size** (Frame and size in the side panel): **Crop** (C) and drag on the video to keep only part of the
  picture; choose **1080p**, **720p** or **480p** to export smaller. Both apply to the video and the GIF
- Play/pause (Space), step a frame (← →, Shift for a second), undo/redo (Ctrl+Z / Ctrl+Y); edits are kept, so
  closing and reopening the editor carries on where you left off
- **Export video** (Ctrl+E) writes a new `…_edited.mp4` next to the recording, which is never changed. The preview
  and the export draw the text the same way, so the video looks exactly like the editor. Exporting runs faster than
  real time on the graphics card's encoder, with a progress bar and Cancel
- **Export GIF**: the edited video (trim, cuts, zooms and text) as an animated GIF that loops, Small (480 px), Medium (800 px),
  Large (1280 px) or full size, at 12 frames a second and without sound. Each frame has its own 255-colour palette and
  only what changed is stored, so screen recordings stay small

**Meetings** (main window › **Meeting**, or the tray)
- **Start a meeting**: SnapLain makes a meeting room and copies its **invite link**; paste it to anyone. They open
  it in any browser (no install) and join with camera and microphone
- The meeting header shows at a glance: **Live** with the running time, **how many people** are in, **REC** while
  recording, and when the meeting ends. People joining and leaving, and new chat messages, pop up briefly
- **Invite** opens a panel: copy the link, copy a ready-made **invitation** to paste into email, Teams or WhatsApp,
  or write it in your **email** app
- In the meeting: cameras in a grid, **screen sharing** (yours or theirs), **chat** (the **Chat** button shows how
  many messages you haven't read), the **people** list, mute and camera buttons. It's Daily's call, shown in
  SnapLain's colours
- **Record** saves the call to an MP4 in Recent captures: the picture, your microphone and everyone else's sound.
  Everyone in the meeting is told in the chat when recording starts and stops. Open it in the video editor to trim,
  zoom or add captions
- **Waiting room** (on by default, Settings › Meetings › **People ask to join**): people with the link ask to join,
  and a chip in the header (**Ana is waiting**) opens the list to **Let in** or **Turn away** each one, or let them all
  in. A notification says when someone knocks while the meeting is in the background. Switch it during the meeting in
  **Invite**. If your Daily plan doesn't allow it, the meeting starts open and says so
- **Host** controls in meetings you start: **Mute everyone else**, **People ask to join**, and **Lock the meeting** (no
  one new can join, the people in stay). Remove someone from the **People** list
- **End** asks the host to **Leave** (the others carry on) or **End for everyone** (the link stops working); rooms
  also end by themselves after 4 hours, with a warning 10 minutes before. Leaving a meeting with a waiting room
  offers to let people in without asking, since no one is left to let them in
- A link that doesn't work (the meeting has ended or doesn't exist) says so in the window, with **Try again**
- **Personal meeting link**: **Start my personal meeting** opens your own room, with the **same link every time**
  (for an email signature or "call me"). Copy it, or get a new one, in Settings › Meetings; ending it for everyone
  leaves the link working for next time
- **Schedule a meeting…** makes a **calendar invitation** (`.ics`) for a day, time and length with your personal
  link, opens it in your calendar app to send, and copies its text to paste in a chat. At the time, start your
  personal meeting
- **Join with a link…** joins a meeting someone sent you, inside SnapLain (the link from the clipboard is filled in)
- Meetings run on **Daily (daily.co)** with your own account: sign up at dashboard.daily.co (free minutes each
  month, then Daily's per-minute price), copy the API key from **Developers**, and paste it in
  **Settings › Meetings**. The key is kept encrypted on the PC. Joining needs no key. See `PRIVACY.md`

**Runs in the background**
- Closing the window keeps SnapLain in the notification area (system tray) with the shortcut still active.
  Click the tray icon to reopen it; right-click for Capture / Scrolling / Copy text / Fullscreen / Delayed / Record screen, the screenshot
  folder, Settings and **Exit SnapLain**
- Only one SnapLain runs at a time: launching it again brings the running one to the front

**Settings** (main window › Settings, stored in `%AppData%\SnapLain\settings.json`)
- Capture and record-screen shortcuts: click a box and press a new combination (needs Ctrl/Alt/Shift/Win, except
  F1–F24, Print Screen, Pause and Scroll Lock); shortcuts already taken by another app, or by the other action, are refused
- Delayed capture: how long it waits
- Screen recording: microphone (and which one), background noise reduction, system sound, countdown, show clicks
  and pointer highlight, with live level meters
- Save location for captures, with an offer to move existing captures to the new folder
- Start with Windows: SnapLain starts in the notification area at sign-in (no splash, no window), via the per-user
  Run key; switching it off in Windows Settings › Apps › Startup is respected
- Updates: once a day SnapLain asks GitHub's public releases API whether a newer version is out (nothing about the user
  or the PC is sent), says so from the tray, and **Download and install** fetches the setup from the release and runs
  it. Off switch and **Check now** in Settings; the Microsoft Store package is updated by the Store instead

**Capture history**
- Every capture is kept automatically in `Pictures\SnapLain Screenshots` (or the folder chosen in Settings) as `SnapLain_yyyy-MM-dd_HH-mm-ss.png`
  (annotations included): when you start the next capture, close the editor, or quit SnapLain
- The main window lists them newest first with thumbnail, time, size and dimensions;
  double-click (or Enter) opens one in the editor; hover for Edit / Copy / Show in folder
- Recordings are listed too, with a frame as thumbnail and their length: double-click plays one in the default
  video app; **Edit video** opens the video editor; Copy puts the file on the clipboard to paste into a chat, mail or folder
- Per-monitor DPI aware, so captures are in physical pixels

**Editor**
- Tools: Select/move (V), Arrow (A), Line (L), Rectangle (R), Ellipse (E), Highlight (H), Pen (P),
  Blur/pixelate (B), numbered Step (N), Text (T), Eraser (X), Crop (C). Hold Shift to snap lines to 45° or draw squares and circles.
- A menu bar lists every command: **File** (New Ctrl+N, Open, Save, Save as Ctrl+Shift+S, Export, Print, Email, WhatsApp,
  Close Ctrl+W), **Edit** (Undo, Redo, Copy picture, Paste Ctrl+V, Delete, Copy text, colours), **Image** (rotate, flip, resize, crop),
  **Tools** (every tool, the current one ticked) and **View** (zoom in/out Ctrl+Plus/Minus, 100% Ctrl+0, fit Ctrl+1).
  Alt+F, E, I, T or V opens a menu. **New** opens an empty white editor the size of the picture on the clipboard (or of
  the current picture when the clipboard has none).
- **Crop** copies the dragged area, markup included, to the clipboard; the picture stays as it is. **Ctrl+V** pastes it
  (or any copied picture) at the top left as a piece you can drag with Select, delete or undo; it's kept in the project.
  To work on the area alone, choose File › New: the empty editor is exactly that size, and Ctrl+V fills it.
- Text is typed right on the picture, in its own font, size and colour: click with Text (T) and type. Click a text
  (or double-click it with Select) to change it in place. Enter or Esc keeps it (Ctrl+Z takes it out again), Shift+Enter adds a line;
  clearing it removes it.
- Text style: with the Text tool, or a text selected or being typed, the toolbar shows the **font** (each listed in its
  own typeface), **size** (the small and large A buttons, Ctrl+[ / Ctrl+], or type a size), **Bold** (Ctrl+B) and **Italic** (Ctrl+I).
  Changes apply as you type, and the next text you add uses the same style
- Eraser: brush out parts of the markup (arrows, shapes, text, highlights); the screenshot itself stays intact.
  The Width setting picks the brush size; each stroke is one undo step and is kept in .snaplain projects
- 8-colour palette and stroke widths; picking a style while an object is selected restyles that object.
  Click the current colour for **any colour** (the Windows colour dialog) or one **picked from the screenshot**
- Arrow and Line styles: **straight or curved** (drag the diamond in the middle of a selected line to bend it as much as
  you like, Shift steps the bend; drag the round end handles to move the ends), **solid, dashed or dotted**, and for arrows
  a **filled or open head** in four **sizes**, on one end or both. New lines and arrows keep the last style picked
- Rectangle tool styles: **shape type** (rectangle, rounded rectangle, ellipse, triangle, diamond), **outline**
  colour or no outline, **fill** colour or no fill, **opacity** (10–100%) and **thickness**. The outline and fill
  palettes have 16 colours, **Pick a colour from the screenshot** (an eyedropper: click anywhere on the picture,
  with a preview swatch beside the cursor; Esc or right-click cancels) and **More colours…** for any colour. The
  controls show and change the selected
  shape, or set the style for the next one
- Pen: draw freehand in the chosen colour and width, smoothed as you go; a click leaves a dot
- **Image** menu: rotate left or right, flip horizontally or vertically, and **Resize…** (pixels or a percentage,
  proportions kept unless switched off). The drawn markup is merged into the picture first; Ctrl+Z brings it back
- **Copy text** (Ctrl+Shift+C): reads the text in the picture offline (blurred areas stay unreadable), copies it and
  shows it to check or copy part of. Long scrolling captures are read in strips cut between lines
- Undo/redo (Ctrl+Z / Ctrl+Y), delete the selection (Del), zoom and fit
- Save as an editable `.snaplain` project (Ctrl+S), export PNG/JPEG/BMP or **PDF** (Ctrl+E; A4, long captures carry
  on over several pages), copy to clipboard (Ctrl+C)
- Share menu: **Print** (Ctrl+P; long captures continue over several pages), **Email** (new message in the default
  mail program with the image attached; mail apps that can't take attachments directly get the Windows share panel),
  **WhatsApp** (copies the image and opens WhatsApp Desktop, or WhatsApp Web, to paste into a chat) and
  **More apps** (Windows share panel)

## Branding

`snapit.jpg` (repo root) is the master logo. `tools/BrandAssets` derives the app assets from it into
`src/SnapLain/Assets/`: `emblem.png` (the emblem alone on clean white — splash, beside a live "SnapLain" wordmark), `mark.png` (emblem on a white rounded
tile — in-app brand mark) and `snaplain.ico` (16–256 px — exe, taskbar and title bars). After changing the
logo, regenerate them:

```powershell
dotnet run --project tools/BrandAssets -- snapit.jpg src/SnapLain/Assets
```

On launch a 3-second splash shows the emblem, the SnapLain wordmark and version while the main window loads.
The UI palette follows the logo: brand blue `#1E88E5` → sky `#3AC1F1`, with orange `#FCAA20` as the spark colour.

## Install

Download [`installer/SnapLain-Setup-0.15.0.zip`](https://github.com/qasimshah0321/SnapLain/raw/main/installer/SnapLain-Setup-0.15.0.zip) (about 6 MB), unzip it and run `SnapLain-Setup-0.15.0.exe`. It installs for the current user without an admin prompt
(choose "Install for all users" on the first page to put it in Program Files instead), adds a Start menu
shortcut, and can optionally add a desktop shortcut and start SnapLain when you sign in. SnapLain needs the
[.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (x64); if the PC doesn't have it,
setup downloads it from Microsoft (about 55 MB) and installs it, which asks for administrator approval once.
Uninstall from Settings › Apps; your captures and settings are kept.

To build the installer (needs the .NET 8 SDK and Inno Setup 6, `winget install JRSoftware.InnoSetup`):

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1
```

The result is `installer\Output\SnapLain-Setup-<version>.exe`; the version comes from `src/SnapLain/SnapLain.csproj`.

### Microsoft Store package

```powershell
powershell -ExecutionPolicy Bypass -File installer\build-msix.ps1
```

builds `installer\Output\SnapLain-<version>.msix` for upload in Partner Center (the Store signs it). Put the
values from Partner Center's Product identity page in `installer\msix\store-identity.json` first. With
`-Register` it installs the package locally instead (needs Developer Mode). In the packaged build, Start with
Windows uses the package's startup task rather than the Run key. Privacy policy: [PRIVACY.md](PRIVACY.md).
Step-by-step submission guide: [docs/windows-store-upload-instructions.md](docs/windows-store-upload-instructions.md).

## Build & run

```powershell
dotnet build SnapLain.sln -c Release
dotnet run --project src/SnapLain
```

Requires the .NET 8 SDK on Windows 10 or later.

## `.snaplain` format

A ZIP file containing:
- `base.png`: the untouched capture
- `document.json`: `{ version, nextStep, annotations: [{ "type": "arrow", colorArgb, strokeWidth, x1, y1, x2, y2 }, …] }`

Projects saved as `.pixora` or `.snapit` (the app's former names, Pixora and SnapIT) use the same format and still open.

## Upgrading from SnapIT

On first launch SnapLain moves `Pictures\SnapIT Screenshots` to `Pictures\SnapLain Screenshots` (if the new folder
doesn't exist yet); older `SnapIT_*.png` captures keep their names and still appear in the history.

## Layout

```
src/SnapLain/
  Capture/   ScreenCapture (GDI BitBlt, window enumeration), CaptureOverlay, CaptureService, CountdownWindow,
             TextRecognition (Windows OCR, read in strips)
  Theme/     SnapLainTheme.xaml (palette, icons, control styles), DarkChrome (dark title bar)
  IO/CaptureLibrary   screenshot folder: auto-save naming and history listing
  Capture/Scrolling/   ScrollingCapture (wheel-driven frame loop), Stitcher (shift detection + compositing), ScrollingHud
  Capture/Recording/   ScreenRecorder (GDI frame loop), Mp4Writer (Media Foundation Sink Writer, H.264 + AAC),
                       AudioMixer (WASAPI microphone + loopback), RecordingHud
  VideoEditor/ VideoEditorWindow, VideoTimeline, OverlayTextElement (text drawn for preview and export),
               VideoExporter (Source Reader decode → text blend → Mp4Writer), VideoEdit (trim, cuts and text, kept in %AppData%),
               GifExporter + GifWriter (median-cut palettes, changed-pixels-only frames, LZW)
  Editor/    AnnotationCanvas (render + input), EditorWindow, ResizeWindow, TextResultWindow, UndoStack,
             Model/ (annotations, document)
  IO/        ProjectFile (.snaplain save/load, export), PdfExport (A4 pages of JPEG slices)
  Settings/  AppSettings (settings.json), Hotkey, StartupRegistration (sign-in start), SettingsView (Settings page),
             UpdateService (GitHub releases check, download and run the setup)
  TrayIcon   notification-area icon and menu
  Sharing/   ShareService (print layout, MAPI email, WhatsApp, Windows share panel)
  Native/    P/Invoke declarations; MediaFoundation (Sink Writer) and CoreAudio (WASAPI) COM calls
installer/   SnapLain.iss (Inno Setup script), build.ps1 (publish + compile the setup exe),
             msix/ + build-msix.ps1 (Microsoft Store package)
docs/        Snagit study notes, .snag format notes, snag_dump.py
```

## Roadmap

- See `docs/feature-roadmap.md`. Next: image watermark, keystroke display, speed changes, silence removal
- Signed installer: `installer/build.ps1` signs when a certificate is set (see the top of the script); a certificate is needed
- Interface in other languages
- Callouts, stamps, cut-out edges, effects (border, shadow)
- Read-only importer for `.snag` files (see `docs/snag-format.md`)

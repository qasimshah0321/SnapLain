# SnapLain feature roadmap (after 0.13.0)

What SnapLain could add next, judged against the tools people compare it with. It covers the whole app:
screenshots, screen recording, the video editor, meetings, sharing and the app itself.

- **Compared with:**
  - Screenshots: Snagit, ShareX, Greenshot, Snipaste, CleanShot X (Mac) and the Windows Snipping Tool.
  - Recording and editing: Loom, Camtasia, OBS Studio and Screen Studio-style recorders (FocuSee, Cap).
  - Meetings: Zoom, Microsoft Teams and Google Meet.
- **How "missing" was decided:** each item was checked against the README and the source code on 2026-11-26.
  - For example, `ScreenRecorder.FramesPerSecond` is still a constant 30.
  - There is no keyboard hook, pin window, magnifier, redaction, upload or video-speed code.
  - Meeting rooms are created public, with no knocking or password.
  - The installer isn't code-signed, and the UI is English only.
- **Already built, not repeated here:** everything in the README, including the 0.12.0 items from
  `docs/recording-feature-gaps.md`: click rings, pointer highlight, zoom and Auto zoom, noise reduction, captions
  and drawing while recording.
- **Sources:** "Who has it" names well-known features of those products, from their own feature pages and from
  the sources in `recording-feature-gaps.md`. Competitor features change often, so check one before relying on
  it in marketing text.
- **Effort** is a rough size for this codebase: **S** about a day, **M** a few days, **L** a week or more.

## Top 10 to build next

These are the items with the most value for the effort, in the suggested order.

| # | Feature | Area | Who has it | Effort | Why now |
|---|---|---|---|---|---|
| 1 | Test a live call, then add a waiting room and private meetings | Meetings | Zoom, Teams, Meet | S | Anyone with the link can walk in today; businesses expect the host to admit people |
| 2 | Host controls: mute all, remove someone, lock the meeting | Meetings | Zoom, Teams, Meet | M | Basic control for a business call |
| 3 | 30/60 fps and quality setting | Recording | OBS, Camtasia, ShareX | S | Smooth scrolling and demos; a small change |
| 4 | Pin a screenshot to the screen | Screenshots | Snipaste, ShareX | S | Keep a reference image on top while you work |
| 5 | Magnifier and pixel crosshair while selecting | Screenshots | ShareX, Greenshot, Snipaste | S | Pixel-exact regions on high-DPI screens |
| 6 | Shapes, arrows and blur in the video editor | Video editor | Camtasia, Snagit | M | Hide emails and keys in a recording after the fact |
| 7 | Keystroke display | Recording | Camtasia | M | Shortcuts visible in software tutorials |
| 8 | Schedule a meeting (calendar invite) | Meetings | Zoom, Teams, Meet | M | Meetings are planned, not only started now |
| 9 | Speed up parts of a video, and crop and resize on export | Video editor | Camtasia, most editors | M | Skip waiting and loading; fit platform sizes |
| 10 | Code-signed installer | App | Every commercial tool | S | Removes the SmartScreen "unknown publisher" warning |

## Meetings (business)

The meeting feature is new, so this is where the gap with Zoom and Teams is largest. Several items need only a
room setting or a meeting token from Daily, not new video code.

### Waiting room and private meetings (High, S)
- **Who has it:** Zoom (waiting room, passcode), Teams (lobby), Meet (knocking).
- **Today:** rooms are public, so anyone with the link gets in.
- **In SnapLain:** create rooms with Daily's `privacy: "private"` and `enable_knocking`. Give the host an owner
  meeting token so they can admit people from the People panel. Add a "Let people in without asking" switch to
  the Invite panel.
- **First:** test a live call with a real Daily key. The people count, unread badge and recording notice in chat
  have only been tested with simulated page messages.

### Host controls (High, M)
- **Who has it:** Zoom, Teams, Meet.
- **What it means:** mute everyone, turn off someone's camera, remove a participant, lock the meeting, and end
  screen sharing by others.
- **In SnapLain:** Daily Prebuilt shows these controls to an owner (from the owner token above). Add "Mute all"
  and "Lock meeting" buttons to SnapLain's header using daily-js `updateParticipants`.

### Scheduled meetings and calendar invites (Medium, M)
- **Who has it:** Zoom, Teams and Meet, all with Outlook and Google Calendar.
- **In SnapLain:** pick a date, time and length; create the room with a matching `nbf`/`exp`, and produce an
  `.ics` file or a "Add to Outlook/Google Calendar" link. Rooms currently expire 4 hours after creation.
- **Also:** a list of upcoming meetings in the main window.

### Personal meeting link (Medium, S)
- **Who has it:** Zoom (Personal Meeting ID), Teams (Meet now).
- **In SnapLain:** a reusable room per user (`snaplain-<name>`) that never expires, for "just call me" links in
  email signatures.

### Raise hand and reactions (Medium, S–M)
- **Who has it:** Zoom, Teams, Meet.
- **In SnapLain:** if Daily Prebuilt's own reactions aren't enough, send app messages (like the chat notice)
  and show them as toasts in `call.html`.

### Live captions, transcript and meeting notes (Medium, L)
- **Who has it:**
  - Zoom: captions and AI Companion summaries.
  - Teams: transcript and Copilot recap.
  - Meet: captions and "Take notes for me".
- **In SnapLain:**
  - **After the meeting (offline):** run the video editor's existing captioner on the recording and export a
    transcript.
  - **During the meeting:** Daily's paid transcription feature.
  - **Summaries:** need a language model and the user's consent. Low priority for an offline-first app.

### Recording layout choices (Low, M)
- **Who has it:** Zoom (cloud recording of active speaker, gallery or shared screen).
- **Today:** SnapLain records the call area as shown.
- **Option:** Daily's cloud recording (paid) records on the server, so it works if the host's PC is slow, and
  can record "active speaker" or "screen share only".

### Whiteboard and breakout rooms (Low, L)
- **Who has it:** Zoom and Teams (both), Meet (breakout rooms).
- **In SnapLain:** a shared whiteboard could reuse the capture editor's drawing tools, synced over app messages.
  These are large features, mainly for training and workshops.

### Easier setup for teams (Medium, M)
- **Today:** every host needs their own Daily account and API key.
- **Option 1:** a "team key" that an admin enters once, through a settings file or a Group Policy value.
- **Option 2:** a small SnapLain service that creates rooms, so users never see an API key. This means running a
  server, so it's a business decision more than a code change.

## Screenshots and the capture editor

### Pin to screen (High, S)
- **Who has it:** Snipaste (its best-known feature), ShareX.
- **What it means:** a captured region floats above all windows (move, zoom, change opacity, close with Esc), for
  copying numbers from one app to another or keeping a design reference visible.
- **In SnapLain:** a borderless topmost window from the capture result; "Pin" next to Edit and Copy in the capture
  overlay and Recent captures.

### Magnifier and crosshair while selecting (High, S)
- **Who has it:** ShareX, Greenshot, Snipaste.
- **What it means:** a zoomed loupe beside the cursor with pixel coordinates and the colour under it. Arrow keys
  move the selection edge one pixel at a time.
- **In SnapLain:** drawn in `CaptureOverlay` from the frozen screen bitmap it already has.

### Repeat last region (Medium, S)
- **Who has it:** ShareX (capture last region), Snagit (previous area).
- **What it means:** the same area captured again with one shortcut, for before/after shots and documentation.

### Smart redaction (Medium, M)
- **Who has it:** Snagit (Smart Redact).
- **What it means:** find emails, phone numbers, card numbers and URLs in a screenshot and blur them in one click.
- **In SnapLain:** the OCR already gives word positions; match patterns and place blur objects over them, which
  the user can then remove.

### Stamps, callouts, Spotlight and Magnify (Medium, M)
- **Who has it:** Snagit (stamps, callouts, Spotlight & Magnify, Simplify), CleanShot X.
- **What it means:**
  - Speech-bubble callouts with text.
  - Ticks, crosses and icons as stamps.
  - Spotlight: darken everything except one area.
  - Magnify: a zoomed circle of a detail.
- **In SnapLain:** new tools in `AnnotationCanvas` next to Step and Blur; Spotlight is a filled shape with a hole.

### Beautify: background, padding and shadow (Medium, S)
- **Who has it:** CleanShot X, Xnapper, Snagit (border and shadow effects).
- **What it means:** put the screenshot on a gradient or colour with rounded corners and a shadow, ready for
  social posts and docs.
- **In SnapLain:** an Image › Effects menu; the gradient code from the camera backdrops can be reused.

### Watermark (Low, S)
- **Who has it:** ShareX, Snagit.
- **What it means:** a logo or text added to every capture or export, for company documents.

### Combine images and templates (Low, M)
- **Who has it:** Snagit (Combine Images, templates).
- **What it means:** put several captures side by side or on a step-by-step template, then export one image or PDF.

### Read QR codes, colour picker and ruler (Low, S each)
- **Who has it:** ShareX.
- **What it means:** small utilities in the tray menu next to Copy text.

### Search and tags in Recent captures (Medium, M)
- **Who has it:** Snagit (library with tags and search), ShareX (history).
- **In SnapLain:** search by date, type and the text in the picture (OCR in the background), tags, and favourites.
  This matters once there are hundreds of captures.

## Screen recording

These items carry over from `docs/recording-feature-gaps.md` and are still open.

| Feature | Who has it | Effort | Priority |
|---|---|---|---|
| 30/60 fps and a quality/size setting | OBS, Camtasia, ShareX | S | High |
| Keystroke display (only Ctrl/Alt/Win shortcuts by default, so no typed text or passwords) | Camtasia | M | Medium |
| Camera-only and audio-only recording | Loom, most recorders | S | Medium |
| Separate microphone and system-sound tracks, with volume per track in the editor | OBS | S | Low |
| Pointer smoothing and hiding an idle pointer | Screen Studio, FocuSee | M | Low |
| Replay buffer ("save the last 30 seconds") | OBS | M | Low |
| Layouts while recording (screen + bubble, camera large, screen only) | OBS (scenes), Loom | L | Low |

## Video editor

| Feature | Who has it | Effort | Priority |
|---|---|---|---|
| Shapes, arrows, highlight and **blur** as timed overlays (reuse the screenshot editor) | Camtasia, Snagit | M | High |
| Speed up or slow down a section (2×, 4×, 8×) | Camtasia, most editors | M | Medium |
| Crop the frame; export size (1080p, 720p, original) and quality | Camtasia, most editors | S | Medium |
| Remove long silences as suggested cuts (filler words later, using the captioner) | Loom, Descript | M | Medium |
| Volume, fade in/out and background music | Camtasia | M | Low |
| Join several clips, and an intro or outro title card | Camtasia | L | Low |
| Burn captions into the video (today they're editable text and an `.srt`) | Loom, Camtasia | S | Low |
| Auto chapters, title and summary | Loom AI | L | Low |

## Sharing and async video (Loom-style)

### Share link after recording (Medium, L)
- **Who has it:** Loom (its core feature), ShareX (uploads to many services and copies the link).
- **In SnapLain:** "Upload and copy link" in the Share menu, using the user's OneDrive or Google Drive share links
  so SnapLain needs no server. This needs sign-in handling.
- **Loom extras:** viewer comments at a time in the video, reactions and view counts. These need a hosted service.

### After-capture actions (Medium, S)
- **Who has it:** ShareX (after-capture tasks).
- **What it means:** choose what happens after each capture: open the editor, copy only, save only, pin, or
  upload, set once in Settings instead of chosen each time.

### Teams and Slack sharing (Low, S)
- **What it means:** Share menu entries next to WhatsApp, which copy the image and open Teams or Slack.
- **Why:** these matter more than WhatsApp for business users.

## The app itself

| Feature | Why | Effort | Priority |
|---|---|---|---|
| Code-signed installer and exe | Removes SmartScreen's "Windows protected your PC" and the "unknown publisher" prompt; many companies block unsigned apps | S (plus a certificate) | High |
| Light theme, following Windows | The app is dark only; some offices and users prefer light | M | Medium |
| Other languages (localised UI) | Reaches non-English users; the strings are in XAML and code today | L | Medium |
| Accessibility pass (screen reader names, keyboard-only use, high contrast) | Required by many company and government buyers | M | Medium |
| Company deployment (MSI with settings and Group Policy values: save folder, meeting key, update off) | IT departments roll apps out centrally; an MSI build already exists | M | Medium |
| Command line and automation (`snaplain capture --region …`, `--record`) | ShareX-style workflows and scripts | S | Low |
| Portable version (no install, settings beside the exe) | Running from a USB stick or without admin rights | S | Low |
| Settings export and import | Moving to a new PC | S | Low |

## Suggested order

1. **Meetings ready for business:** a live test, then the waiting room and private rooms, then host controls.
   These are small changes with a big trust gain.
2. **Quick wins:** 60 fps, pin to screen, the magnifier, repeat last region and the signed installer.
3. **Video editor overlays and blur,** then speed and crop.
4. **Scheduled meetings, the personal link** and the keystroke display.
5. **Smart redaction, Spotlight, callouts and beautify** for the screenshot editor.
6. **Larger bets:** a share link (OneDrive or Google Drive), transcripts and summaries, a light theme and
   localisation.

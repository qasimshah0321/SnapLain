# SnapLain feature roadmap (after 0.14.0)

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

## Status

Items marked **Done** below shipped; the rest are open.

### Done in 0.14.0

| Feature | Area | Notes |
|---|---|---|
| Waiting room and private meetings | Meetings | People ask to join; Let in / Turn away / Let all in; falls back to an open room if the Daily plan refuses |
| Host controls: mute everyone, lock | Meetings | Host menu; removing someone is in Daily's People list |
| 30/60 fps and quality setting | Recording | Settings › Screen recording › Video |
| Pin a screenshot to the screen | Screenshots | Main window, tray, editor Share menu, Recent captures |
| Magnifier and pixel crosshair while selecting | Screenshots | Arrow keys nudge 1 px, C copies the colour, M hides it |
| Shapes, arrows, highlight and blur in the video editor | Video editor | Zoom with the picture; drawn into MP4 and GIF exports |
| Code-signing support in the installer build | App | `installer/build.ps1`; **still needs a certificate** to actually sign |

### Built for 0.15.0 (not released yet)

These were the "next to build" list after 0.14.0; all eight are built and tested in the harness.

| # | Feature | Area | Where it is |
|---|---|---|---|
| 1 | Repeat last region | Screenshots | Right-click Capture, the tray, or R while choosing an area |
| 2 | Personal meeting link | Meetings | Meeting menu and tray; copy or replace it in Settings › Meetings |
| 3 | After-capture actions | Screenshots | Settings › After a capture: editor, copy, just keep, or pin |
| 4 | Keystroke display | Recording | Settings › Screen recording › Show keyboard shortcuts (shortcuts only, never typing) |
| 5 | Speed up parts of a video; crop and resize on export | Video editor | Speed up (S) and 2×/4×/8× per section; Frame and size: Crop (C), 1080p/720p/480p |
| 6 | Schedule a meeting (calendar invite) | Meetings | Schedule a meeting…: an `.ics` with the personal link, opened in the calendar app |
| 7 | Camera-only and audio-only recording | Recording | Right-click Record, or the tray; sound only saves an `.m4a` |
| 8 | Remove long silences | Video editor | Remove silences: pauses of 2 s or more become ordinary cuts |

### Still to verify

- A live Daily call with a second person: waiting room, Mute everyone else, Lock (only tested with simulated page messages).
- A real 60 fps recording and the magnifier's look on an unlocked PC.
- 0.15.0 on a real desktop: the keystroke labels in a real recording, camera-only with a real webcam, the personal
  room and a scheduled invite against a real Daily account, and opening an `.ics` in Outlook or Windows Calendar.

## Next to build

The list above is built; the next items come from the sections below. The strongest candidates:

| # | Feature | Area | Who has it | Effort | Why now |
|---|---|---|---|---|---|
| 1 | Upload and share a link (own cloud storage) | Sharing | Loom, ShareX, CleanShot | L | Sending a link beats attaching a file |
| 2 | Smart redaction (find emails, numbers and keys, blur them) | Screenshots | Snagit, CleanShot | M | Safer sharing with one click |
| 3 | Beautify: background, padding and shadow | Screenshots | CleanShot, Snagit | S | Polished shots for docs and social posts |
| 4 | Code signing with a real certificate | App | Every paid tool | S | Removes the SmartScreen warning (needs a certificate) |

## Meetings (business)

The meeting feature is new, so this is where the gap with Zoom and Teams is largest. Several items need only a
room setting or a meeting token from Daily, not new video code.

### Waiting room and private meetings (Done in 0.14.0)
- **Who has it:** Zoom (waiting room, passcode), Teams (lobby), Meet (knocking).
- **Today:** rooms are public, so anyone with the link gets in.
- **In SnapLain:** create rooms with Daily's `privacy: "private"` and `enable_knocking`. Give the host an owner
  meeting token so they can admit people from the People panel. Add a "Let people in without asking" switch to
  the Invite panel.
- **First:** test a live call with a real Daily key. The people count, unread badge and recording notice in chat
  have only been tested with simulated page messages.

### Host controls (Done in 0.14.0: mute everyone, lock; remove via People)
- **Who has it:** Zoom, Teams, Meet.
- **What it means:** mute everyone, turn off someone's camera, remove a participant, lock the meeting, and end
  screen sharing by others.
- **In SnapLain:** Daily Prebuilt shows these controls to an owner (from the owner token above). Add "Mute all"
  and "Lock meeting" buttons to SnapLain's header using daily-js `updateParticipants`.

### Scheduled meetings and calendar invites (Built for 0.15.0)
- **Who has it:** Zoom, Teams and Meet, all with Outlook and Google Calendar.
- **In SnapLain:** pick a date, time and length; create the room with a matching `nbf`/`exp`, and produce an
  `.ics` file or a "Add to Outlook/Google Calendar" link. Rooms currently expire 4 hours after creation.
- **Also:** a list of upcoming meetings in the main window.

### Personal meeting link (Built for 0.15.0)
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

### Pin to screen (Done in 0.14.0)
- **Who has it:** Snipaste (its best-known feature), ShareX.
- **What it means:** a captured region floats above all windows (move, zoom, change opacity, close with Esc), for
  copying numbers from one app to another or keeping a design reference visible.
- **In SnapLain:** a borderless topmost window from the capture result; "Pin" next to Edit and Copy in the capture
  overlay and Recent captures.

### Magnifier and crosshair while selecting (Done in 0.14.0)
- **Who has it:** ShareX, Greenshot, Snipaste.
- **What it means:** a zoomed loupe beside the cursor with pixel coordinates and the colour under it. Arrow keys
  move the selection edge one pixel at a time.
- **In SnapLain:** drawn in `CaptureOverlay` from the frozen screen bitmap it already has.

### Repeat last region (Built for 0.15.0)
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
| 30/60 fps and a quality/size setting | OBS, Camtasia, ShareX | S | **Done in 0.14.0** |
| Keystroke display (only Ctrl/Alt/Win shortcuts by default, so no typed text or passwords) | Camtasia | M | **Built for 0.15.0** |
| Camera-only and audio-only recording | Loom, most recorders | S | **Built for 0.15.0** |
| Separate microphone and system-sound tracks, with volume per track in the editor | OBS | S | Low |
| Pointer smoothing and hiding an idle pointer | Screen Studio, FocuSee | M | Low |
| Replay buffer ("save the last 30 seconds") | OBS | M | Low |
| Layouts while recording (screen + bubble, camera large, screen only) | OBS (scenes), Loom | L | Low |

## Video editor

| Feature | Who has it | Effort | Priority |
|---|---|---|---|
| Shapes, arrows, highlight and **blur** as timed overlays | Camtasia, Snagit | M | **Done in 0.14.0** |
| Speed up or slow down a section (2×, 4×, 8×) | Camtasia, most editors | M | **Built for 0.15.0** |
| Crop the frame; export size (1080p, 720p, original) and quality | Camtasia, most editors | S | **Built for 0.15.0** (quality stays in Settings) |
| Remove long silences as suggested cuts (filler words later, using the captioner) | Loom, Descript | M | **Built for 0.15.0** (silences; filler words still open) |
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

### After-capture actions (Built for 0.15.0; upload waits for the share link)
- **Who has it:** ShareX (after-capture tasks).
- **What it means:** choose what happens after each capture: open the editor, copy only, save only, pin, or
  upload, set once in Settings instead of chosen each time.

### Teams and Slack sharing (Low, S)
- **What it means:** Share menu entries next to WhatsApp, which copy the image and open Teams or Slack.
- **Why:** these matter more than WhatsApp for business users.

## The app itself

| Feature | Why | Effort | Priority |
|---|---|---|---|
| Code-signed installer and exe | Removes SmartScreen's "Windows protected your PC" and the "unknown publisher" prompt; many companies block unsigned apps | S (plus a certificate) | Build support done in 0.14.0; **needs a certificate** |
| Light theme, following Windows | The app is dark only; some offices and users prefer light | M | Medium |
| Other languages (localised UI) | Reaches non-English users; the strings are in XAML and code today | L | Medium |
| Accessibility pass (screen reader names, keyboard-only use, high contrast) | Required by many company and government buyers | M | Medium |
| Company deployment (MSI with settings and Group Policy values: save folder, meeting key, update off) | IT departments roll apps out centrally; an MSI build already exists | M | Medium |
| Command line and automation (`snaplain capture --region …`, `--record`) | ShareX-style workflows and scripts | S | Low |
| Portable version (no install, settings beside the exe) | Running from a USB stick or without admin rights | S | Low |
| Settings export and import | Moving to a new PC | S | Low |

## Suggested order

1. ~~Meetings ready for business: waiting room, private rooms, host controls~~ (done in 0.14.0; a live test is still due).
2. ~~Quick wins: 60 fps, pin to screen, the magnifier, repeat last region~~ (0.14.0 and 0.15.0). Still open: a
   certificate for the signed installer.
3. ~~Video editor overlays and blur, speed, crop and silences~~ (0.14.0 and 0.15.0).
4. ~~Scheduled meetings, the personal link and the keystroke display~~ (built for 0.15.0).
5. **Smart redaction, Spotlight, callouts and beautify** for the screenshot editor.
6. **Larger bets:** a share link (OneDrive or Google Drive), transcripts and summaries, a light theme and
   localisation.

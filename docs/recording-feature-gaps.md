# Screen-recording features SnapLain doesn't have yet

What people commonly use in other screen recorders that SnapLain 0.11.0 was missing, with a suggested order to
build them in.

**Update (0.12.0):** the five high-priority features are now in SnapLain: cursor highlight and click rings (#1),
zoom and Auto zoom (#2), microphone noise reduction (#3), captions with `.srt` subtitles (#4) and drawing on the
screen while recording (#5). They're marked ✅ below.

- **Compared with:** Loom, Camtasia, Snagit 2025, OBS Studio, ShareX, Screen Studio and its Windows look-alikes
  (FocuSee, Recordly, Cap), and the Windows 11 Snipping Tool. These are the tools that 2026 roundups name most often.
- **How "missing" was decided:** each feature was checked against SnapLain's README *and* its source code (for
  example, the recorder is fixed at `FramesPerSecond = 30` in `ScreenRecorder.cs`, and there's no cursor, keystroke,
  noise, zoom or upload code anywhere). Features SnapLain already has are listed at the end so they aren't re-proposed.
- **Effort** is a rough size for this codebase: **S** about a day, **M** a few days, **L** a week or more.
- **Who has it** names the tools where the feature is documented in the sources at the end, or is a well-known
  feature of that product.

Compiled 2026-11-24.

## Summary

| # | Feature | Who has it | Why people use it | Effort | Priority |
|---|---|---|---|---|---|
| 1 | ✅ Cursor highlight and click effects | Camtasia, Snagit, Screen Studio, FocuSee | Viewers can follow the pointer and see each click | M | High |
| 2 | ✅ Auto zoom on clicks, and zoom & pan in the editor | Screen Studio, FocuSee, Recordly, Cap, Camtasia | Small UI stays readable, mainly in tutorials and demos | L | High |
| 3 | ✅ Microphone noise suppression | OBS, Snagit (audio clean-up) | Fan, keyboard and room noise removed from the voice | M | High |
| 4 | ✅ Captions and transcript | Loom (50+ languages), Camtasia | Sound-off viewing, accessibility, searching a video | L | High |
| 5 | ✅ Draw on the screen while recording | Snagit | Point things out live without editing afterwards | M | High |
| 6 | Frame rate and quality choice (30/60 fps) | OBS, Camtasia, ShareX, most others | Smooth scrolling, animation and games; smaller files | S | Medium |
| 7 | Keystroke display | Camtasia (keystroke callouts) | Shortcuts shown on screen in software tutorials | M | Medium |
| 8 | Shapes, arrows and blur in the video editor | Camtasia, Snagit | Point at things and hide private details after recording | M | Medium |
| 9 | Remove silences and filler words | Loom | Shorter, tighter videos without manual cutting | L | Medium |
| 10 | Share link / upload after recording | Loom, ShareX (many destinations) | Send a video as a link instead of a file | L | Medium |
| 11 | Speed up or slow down parts of a video | Camtasia, most editors | Skip waiting and loading without cutting it out | M | Medium |
| 12 | Separate audio tracks (mic and system sound) | OBS (multiple audio tracks) | Fix the voice volume later without the PC sound | S | Low |
| 13 | Camera-only and audio-only recording | Loom (camera only), most recorders | Quick talking-head messages, voice notes | S | Low |
| 14 | Video crop and export size choice | Camtasia, Snipping Tool (GIF quality), most editors | Smaller files, fitting a platform's size | S | Low |
| 15 | Auto chapters, titles and summary | Loom AI | Long videos easier to skim | L | Low |
| 16 | Step capture (click-by-click guide) | Snagit 2025 | Written how-to guides from one recording | L | Low |
| 17 | Replay buffer ("save the last 30 s") | OBS | Keep something that just happened | M | Low |
| 18 | Scenes and layouts (switch while recording) | OBS | Switch between screen, camera-only and side by side | L | Low |

## Recording

### 1. Cursor highlight and click effects
A soft circle behind the pointer, and a ripple or burst on each click. Camtasia has click bursts, ripples, rings, a
magnifier and a highlight. Snagit highlights the cursor and animates clicks as ripples. Screen Studio-style tools
smooth the pointer's movement too.
- **In SnapLain:** draw it into each frame where the recorder draws the pointer, the same way
  `CameraOverlay` draws the camera. Click times come from a low-level mouse hook. Offer it as Settings › Screen
  recording › Cursor (highlight on/off, click effect on/off, colour).

### 2. Auto zoom on clicks, and zoom & pan in the editor
Screen Studio's main draw, copied by FocuSee, Recordly and Cap: the video zooms smoothly toward each click and
follows the pointer, then zooms back out. Camtasia has manual zoom-and-pan, and automatic zoom in Camtasia Rev.
- **In SnapLain:** first, manual zoom regions on the video editor's timeline (like text bars), applied in
  `VideoExporter`. Then "auto zoom" suggestions placed from the recorded click positions (from #1's hook). The recorder
  would need to save the click positions and times next to the MP4.

### 6. Frame rate and quality choice
SnapLain always records 30 fps H.264 at a fixed quality. Other recorders offer 60 fps and a quality or size slider.
- **In SnapLain:** make `FramesPerSecond` a setting (30 / 60) and pass a bitrate to `Mp4Writer`. 60 fps at large
  sizes needs the graphics card's encoder, which SnapLain already uses when available.

### 7. Keystroke display
Pressed keys and shortcuts (for example "Ctrl + Shift + S") shown in a small box near the bottom of the video.
Camtasia builds keystroke callouts from the keys recorded.
- **In SnapLain:** a low-level keyboard hook during recording, drawn into the frames like #1. It must leave out
  typed text by default (only keys pressed together with Ctrl, Alt or Win), so passwords never appear in a video.

### 5. Draw on the screen while recording
Snagit lets you add arrows, shapes and step numbers on the screen while recording.
- **In SnapLain:** a "Draw" button on the recording toolbar puts a drawing layer over the area (Esc goes back to
  using the apps underneath). Its shapes are drawn into the video and fade out after a few seconds. The capture editor's arrow and shape drawing code
  can be reused.

### 13. Camera-only and audio-only recording
Loom records just the camera. Many recorders save a voice-only file.
- **In SnapLain:** camera only = record the camera full-frame (with the new background effect) instead of the
  screen. Audio only = the existing `AudioMixer` writing an M4A without video.

### 17. Replay buffer
OBS keeps the last few seconds or minutes in memory and saves them on a hotkey. This is mostly used for games.
- **In SnapLain:** low priority. It needs continuous encoding into a ring buffer.

### 18. Scenes and layouts
OBS has unlimited scenes and transitions between them. A simple version would be layout buttons while recording:
screen + bubble, camera large, screen only.

## Audio

### 3. Microphone noise suppression
OBS offers noise suppression, noise gate and gain filters per source. Snagit says it cleans up audio during recording.
- **In SnapLain:** an on/off "Reduce background noise" switch under Microphone. Options: the Windows voice-capture
  noise suppression (the communications signal processing Windows already ships), or a small noise-suppression
  model run with Windows ML like the camera background.

### 12. Separate audio tracks
SnapLain mixes the microphone and system sound into one AAC track. OBS can record several tracks.
- **In SnapLain:** write two audio tracks to the MP4 (mixed track first, so players still play both), and give the
  video editor a volume control per track.

### 9. Remove silences and filler words
Loom trims "um"s, "ah"s, repeats and long silences.
- **In SnapLain:** silence removal is the simpler half. Find long quiet stretches in the microphone track and offer
  them as cuts in the editor, using the cuts it already supports. Filler words need speech recognition (#4).

## Editing

### 8. Shapes, arrows and blur in the video editor
The video editor adds text only. Camtasia and Snagit add arrows, shapes, highlights and blur.
- **In SnapLain:** reuse the screenshot editor's arrows, rectangles, highlight and blur as timed video overlays,
  with timeline bars like text. Blur in videos matters for hiding emails, names and keys.

### 11. Speed up or slow down parts of a video
- **In SnapLain:** a "Speed" section on the timeline (like a cut) that plays at 2×, 4× or 8×, with sound muted or
  pitch-kept.

### 14. Video crop and export size
- **In SnapLain:** crop the video frame in the editor, and choose the export size (1080p, 720p, original) and
  quality. GIF export already has size choices.

### 4. Captions and transcript
Loom transcribes and captions in 50+ languages. Captions help sound-off viewing and accessibility.
- **In SnapLain:** offline speech recognition fits SnapLain's offline approach. Windows' built-in speech
  recognition (`Windows.Media.SpeechRecognition`) can be tried first. A Whisper-type model through Windows ML is more
  accurate but much larger. Captions would appear as text bars on the editor's timeline (editable), burned into the
  export, and saved as an `.srt` file next to it.

### 15. Auto chapters, titles and summary
Loom AI writes titles, summaries and chapters. This depends on #4 and on a language model. Low priority for an
offline app.

## Sharing and workflow

### 10. Share link / upload after recording
Loom's core feature is a link that plays in a browser. ShareX uploads to many services and copies the link.
- **In SnapLain:** without running a service, this means uploading to the user's own storage: OneDrive or Google
  Drive share links, or a custom destination. It would be an "Upload and copy link" item in the Share menu. Needs
  sign-in handling, so it's an L.

### 16. Step capture
Snagit 2025 records each click as a screenshot with a numbered step, to make a written guide.
- **In SnapLain:** uses the click hook from #1. Each click saves a capture with the click marked, and the steps open
  as one document to edit and export (PDF export already exists).

## Already in SnapLain (no need to add)

These are common in other recorders and SnapLain already has them, so they're left out above:

- Area, window or full-screen recording with a countdown, pause and resume, and a toolbar left out of the video
- Microphone and system sound with live level meters and microphone choice
- Webcam bubble (shape, size, mirror, drag and resize live) **with background blur and replacement** (0.11.0)
- MP4 (H.264 + AAC) using the graphics card's encoder
- Video editor: trim, cut out sections, timed text over the video, export MP4
- GIF export (Snipping Tool added this in 2025, capped at 30 seconds; SnapLain's has no cap)
- Recent captures list, global shortcuts, tray menu, start with Windows, update check
- Screenshot side: scrolling capture, copy text (OCR), full annotation editor, PDF, share menu

## Suggested order

1. **Cursor highlight and click effects (#1).** Its mouse hook also feeds auto zoom (#2) and step capture (#16).
2. **Frame rate and quality choice (#6).** Small change, often asked for.
3. **Noise suppression (#3).** Most viewers judge a recording by its voice.
4. **Zoom & pan in the editor, then auto zoom (#2).** The feature that makes recordings look professional.
5. **Shapes, arrows and blur in the video editor (#8).** Reuses the screenshot editor.
6. **Captions (#4),** then silence removal (#9) built on the same audio work.

## Sources

- Roundups of popular recorders: [Zapier](https://zapier.com/blog/best-screen-recording-software),
  [Tella](https://www.tella.com/blog/best-screen-recording-software),
  [Zight](https://zight.com/blog/best-screen-recorder-2026/),
  [TechSmith](https://www.techsmith.com/blog/best-screen-recorders/),
  [StreamYard](https://streamyard.com/blog/screen-recording-software-2026),
  [Descript](https://www.descript.com/blog/article/best-screen-recording-software)
- Loom: [AI features](https://support.atlassian.com/loom/docs/loom-ai-features/),
  [filler word and silence removal](https://support.atlassian.com/loom/docs/remove-filler-words-and-silences-from-your-video/),
  [Loom AI launch](https://www.atlassian.com/blog/loom/loom-ai-launch)
- Camtasia: [cursor effects](https://www.techsmith.com/learn/tutorials/camtasia/cursor-effects/),
  [cursor editing basics](https://techsmith.com/learn/tutorials/camtasia/cursor-editing-basics),
  [Camtasia 2025 overview](https://www.unic.ac.cy/ai-lc/2025/11/04/camtasia-2025-information-for-the-latest-tools-and-capabilities/)
- Snagit: [features](https://techsmith.com/snagit/features), [what's new](https://techsmith.com/snagit/whats-new),
  [Snagit and Camtasia 2025 release](https://www.thurrott.com/windows/windows-11/317143/techsmith-releases-snagit-2025-and-camtasia-2025),
  [Windows version history](https://support.techsmith.com/hc/en-us/articles/39102293598349-Snagit-Windows-2025-Version-History)
- OBS Studio: [overview guide](https://obsproject.com/kb/OBS-studio-overview),
  [OBS 29 release notes](https://obsproject.com/blog/obs-studio-29-release-notes), [obsproject.com](https://obsproject.com/)
- ShareX: [getsharex.com](https://getsharex.com/), [Windows Central](https://www.windowscentral.com/sharex-windows-screen-capture-app-could-replace-your-snipping-tool-good)
- Screen Studio-style auto zoom on Windows: [FocuSee comparison](https://focusee.imobie.com/reviews/screen-studio-for-windows.htm),
  [EaseUS alternatives](https://recorder.easeus.com/blog/screen-studio-alternative.html),
  [Recordly](https://www.techspot.com/downloads/7860-recordly.html)
- Windows Snipping Tool: [GIF export (Windows Insider blog)](https://blogs.windows.com/windows-insider/2025/06/19/gif-export-in-snipping-tool-begins-rolling-out-to-windows-insiders/),
  [EaseUS review](https://recorder.easeus.com/screen-recording-resource/snipping-tool-reviews.html)

Several roundups are written by companies that sell competing recorders, so they were used only to see which tools
and features come up most often, not for rankings.

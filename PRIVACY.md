# SnapLain Privacy Policy

_Effective date: 26 November 2026_

SnapLain is a screen capture, screen recording and annotation app for Windows. This policy explains what
information SnapLain handles, where it goes, and the choices you have. It applies to SnapLain from the Microsoft
Store and to the version installed from our website or GitHub.

## Summary

**SnapLain does not collect, store, sell or share any personal information.** It has no accounts, sign-in,
analytics, telemetry, crash reporting, advertising or tracking. Everything you capture stays on your PC unless you
choose to share it. The one exception you opt into is **Meetings**, which run on a video service, Daily, with your
own Daily account (see *Meetings* below).

## Information SnapLain handles on your PC

SnapLain works with the following only on your device. None of it is sent to us or to any server.

| What | Why | Where it's kept |
| --- | --- | --- |
| Screenshots, screen recordings and exported GIFs/PDFs | The captures you make | Your Pictures folder (`SnapLain Screenshots`), or a folder you choose |
| Your settings (shortcuts, save folder, recording options) | To remember your preferences | `%AppData%\SnapLain` in your user profile. The Store version keeps this in the app's private storage |
| Video edit details (trims, cuts, speed-ups and crop) | So you can come back to an edit | `%AppData%\SnapLain\VideoEdits` |
| The last area you captured or recorded | For *Capture the same area again* | In your settings |
| Meeting invitations you make | To open in your calendar app | `%LocalAppData%\SnapLain\Invitations` |
| Clipboard | When you copy a capture or recognised text, or paste an image into the editor | The Windows clipboard, only when you use Copy or Paste |

## Permissions SnapLain uses

- **Screen capture:** only when you start a screenshot, scrolling capture or screen recording.
- **Microphone:** only during a screen recording you start, if Microphone is switched on for it. The sound is saved
  in the video file on your PC. While the Settings page is open, a level meter shows the input volume; that sound is
  measured but never saved or sent.
- **Keyboard:** only during a screen recording, and only if *Show keyboard shortcuts* is on. SnapLain notes which
  keys are pressed to draw shortcuts such as Ctrl + C into the video. Plain typing (letters, numbers, punctuation,
  with or without Shift) is ignored, and no key is saved or sent anywhere: only the shortcut labels in your video.
- **Camera:** only if you switch on Camera for screen recordings, or record the camera only. The camera opens when a recording starts, appears
  in a bubble on your screen and is saved only into your video file. It turns off when the bubble is closed.
- **Run at startup:** only if you turn on *Start with Windows* in Settings.

You can withdraw camera and microphone access at any time in **Windows Settings → Privacy & security**.

## Text recognition (Copy text)

The *Copy text* feature uses the text recognition engine built into Windows. It runs offline on your PC, and the
text it finds goes only to your clipboard.

## Meetings

Meetings are off until you paste your own Daily (daily.co) API key in Settings › Meetings. The key is stored
encrypted for your Windows account and is sent only to Daily. When you start or join a meeting:

- SnapLain asks Daily to make (and, when you end it, remove) a meeting room. Daily sees your API key and your IP
  address. For a meeting you start, it also asks Daily for a host pass (a meeting token) so you can let people in,
  mute and remove; it's kept in memory only and never saved. Changing who can join (ask to join, lock) is sent to
  Daily the same way.
- Your **personal meeting room** stays at Daily between meetings, so its link keeps working. Its name and link are
  kept in your settings. **New link** in Settings › Meetings removes it from Daily and makes another.
- A **scheduled meeting** is an invitation file made on your PC with your personal link; SnapLain sends it nowhere.
  Your calendar app, and the people you send it to, see what's in it.
- The meeting runs in Daily's own call page inside SnapLain. Your camera, microphone, any screen you choose to
  share, your chat messages and the name you enter go through Daily to the other people in the meeting, under
  [Daily's Privacy Policy](https://www.daily.co/legal/privacy/). SnapLain doesn't keep any of it.
- **Recording a meeting** happens on your PC: the video, with your microphone and the other people's sound, is saved
  to your capture folder like any screen recording, and isn't uploaded. Tell the others before you record.

## Sharing

When you choose Share (print, email, WhatsApp or the Windows share panel), SnapLain passes the image to the app,
website or printer you pick. From then on that service's own privacy policy applies. SnapLain doesn't share anything
without you choosing to.

## Internet connections

- **Meetings**, when you use them, connect to Daily as described above.
- **Microsoft Store version:** SnapLain makes no other internet connections of its own. The Microsoft Store delivers
  updates, under [Microsoft's Privacy Statement](https://privacy.microsoft.com/privacystatement).
- **MSI version:** SnapLain makes no other internet connections of its own. It's updated by installing a newer MSI.
- **Setup (.exe) version from our website or GitHub:** about once a day, SnapLain reads a small file on GitHub that says whether a newer version
  exists. The request includes only the SnapLain version number. As with any web request, GitHub can see your IP
  address, which is covered by [GitHub's Privacy Statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement).
  You can turn this check off in Settings.

## Data retention and deletion

We hold none of your data, so there's nothing for us to keep or delete. Your captures stay in your capture folder
until you delete them. Uninstalling SnapLain removes the app and its settings (the Store version removes its private
storage automatically) but leaves your saved captures for you to keep or delete.

## Children

SnapLain doesn't collect personal information from anyone, including children under 13.

## Security

Because your captures never leave your device through SnapLain, they're protected by your Windows account and
device security.

## Changes to this policy

If SnapLain's handling of information changes, we'll update this policy and its effective date before the change
ships. The current version is always available on the
[SnapLain privacy policy page](https://github.com/qasimshah0321/SnapLain/blob/main/PRIVACY.md).

## Contact

For privacy questions or requests, open an issue on
[SnapLain's support page](https://github.com/qasimshah0321/Setups/issues).

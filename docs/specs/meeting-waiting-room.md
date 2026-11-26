# Spec: waiting room and private meetings

Item 1 on `docs/feature-roadmap.md`. Status: **proposed**, not built. Target version: 0.14.0.

## Problem

Today every SnapLain meeting is a public Daily room. `DailyClient.CreateRoomAsync` sends `privacy = "public"`.

- **Anyone with the link walks straight in.** A link forwarded in an email chain, pasted in the wrong chat, or
  left in a calendar invite lets strangers into a client call.
- **The host has no way to stop it** short of ending the meeting for everyone.
- **SnapLain doesn't know who the host is.** The host joins as an ordinary participant, so Daily gives them no
  owner rights in the call (admitting people, muting others, removing someone).

Business users expect the Zoom, Teams and Meet behaviour: people who aren't the host ask to join, and the host
lets them in.

## Goals

1. **People ask to join by default.** In a new meeting, everyone except the host waits until the host lets them in.
2. **The host sees who is waiting,** wherever they are in the meeting window and even when it's minimized, and
   can let them in or turn them away in one click.
3. **The host can turn the waiting room off** for a meeting ("Let people in without asking"), and back on.
4. **The host joins as the meeting's owner.** This is also the base for host controls, item 2 on the roadmap.
5. **Guests see a clear message:** that they're waiting, that they were let in, or that they weren't.

## Not in this version

- Passcodes. Daily's knocking plus private rooms covers the same need with less friction.
- Locking the meeting (no one new can join, not even by asking). That's part of host controls (roadmap item 2).
  It reuses the room update from this spec.
- More than one host (co-hosts).
- Changing meetings that are already running when SnapLain updates.

## How it works with Daily

These are the parts of Daily's API this spec relies on. **Check each one during the live test (Test plan, part 3)
before building on it**, especially that knocking is included in the user's Daily plan.

| Need | Daily feature |
|---|---|
| Only invited people get straight in | Room `privacy: "private"`: joining needs a meeting token |
| Others can ask to join | Room property `enable_knocking: true`: without a token, Prebuilt shows "Ask to join" |
| The host is the owner | `POST /v1/meeting-tokens` with `properties: { room_name, is_owner: true, user_name, exp }`, then `call.join({ url, token })` |
| See who is waiting | daily-js events `waiting-participant-added`, `-updated`, `-removed`; `call.waitingParticipants()` |
| Let in or turn away | `call.updateWaitingParticipant(id, { grantRequestedAccess: true/false })`; `call.updateWaitingParticipants({ "*": … })` for everyone |
| Guest's own waiting state | `access-state-updated` event and `call.accessState()` (`awaitingAccess`, `access.level`) |
| Turn the waiting room off and on during the meeting | `POST /v1/rooms/{name}` with `privacy: "public"` or `"private"`; it applies to people who join after the change |

Daily Prebuilt already shows a waiting list to owners in its People panel. SnapLain adds its own, in the header,
so the host notices people waiting without the People panel open, and gets a Windows notification when the window
isn't in front.

## User experience

### Host: starting a meeting
1. **Start a meeting** works as today. In the background SnapLain makes a private room with knocking on, plus an
   owner token for the host.
2. **The Invite panel** gains a switch under the link:
   - **People ask to join** (on by default): "Anyone with the link asks to join, and you let them in."
   - **Off:** "Anyone with the link can join straight away."
   - **Settings:** the default comes from a new switch under Settings › Meetings, "People ask to join (waiting
     room)", which is on by default.
3. **The invitation text** (Copy invitation, Email) adds one line when the waiting room is on: "You'll join as soon
   as the host lets you in."

### Host: someone asks to join
- **Header chip:** an amber chip appears next to the people chip, saying "Ana is waiting", or "3 waiting" for more
  than one person. It's a button.
- **Waiting list:** clicking the chip opens a small popup, styled like the Invite panel, with one row per person:
  their name (or "Guest" if they gave none), and **Let in** and **Turn away** buttons. When two or more people are
  waiting, it also has a **Let everyone in** button.
- **Notice in the call:** a toast in the call reads "Ana is asking to join".
- **Notification:** if the meeting window isn't the active window, a Windows notification goes out through
  `_notify`, saying "Ana is asking to join your meeting". Clicking it brings the meeting window to the front. It's
  sent once per person, not repeated.
- **Done:** after Let in or Turn away, the row disappears. The chip disappears when nobody is waiting.

### Host: turning the waiting room off or on during the meeting
- **Flipping the switch** in the Invite panel updates the room and shows a toast: "People with the link now join
  straight away" or "People with the link now ask to join".
- **Turning it off with people waiting** shows "Let the 2 people waiting in too?" with the answers Let them in /
  Keep them waiting.
- **If the update fails** (for example, offline), the switch goes back to how it was and a toast gives the reason.

### Host: leaving without ending
- **The End dialog's Leave choice** gets an extra line in a private room: "People who ask to join later won't be
  let in, because you're the host." It also offers a tick box, **Let people in without asking from now on**. If it's
  ticked, the room is switched to public before leaving.

### Guest (browser or SnapLain's Join with a link…)
- **Waiting:** Daily Prebuilt shows its own "Ask to join" and "Waiting for the host" screens.
- **In SnapLain's meeting window,** the header status shows: **Waiting for the host to let you in** (amber dot).
- **Let in:** the status turns to the normal **Live · 0:00**.
- **Turned away:** the problem card reads **"The host didn't let you in"**, "You can ask them to send the link
  again.", with Try again (which asks to join again).
- **Host not there:** if a guest has waited 5 minutes, a line is added: "The host may not be in the meeting yet."
  The guest keeps waiting.

## Changes by file

### `Meetings/DailyClient.cs`
- **`MeetingRoom`:** gets `bool AskToJoin` and `string? OwnerToken`. The token is kept in memory only and never
  written to settings or logs.
- **`CreateRoomAsync(apiKey, bool askToJoin, string hostName, …)`:**
  - Room body: `privacy = askToJoin ? "private" : "public"`, and when asking, `enable_knocking = true`.
  - Then `POST meeting-tokens` with `room_name`, `is_owner = true`, `user_name = hostName` and `exp` = the room's
    `exp`.
  - **Host's name:** the Windows display name, falling back to "Host". Prebuilt still lets them change it.
  - **If the token call fails,** delete the room and throw, so a half-made meeting is never left behind.
- **New `SetAskToJoinAsync(apiKey, name, bool askToJoin)`:** `POST rooms/{name}` with
  `{ privacy, properties: { enable_knocking } }`.
- **If Daily rejects `enable_knocking`** (for example, the plan doesn't include it), throw a `MeetingException`
  saying "Your Daily plan doesn't include waiting rooms, so people will join straight away." `Meetings.StartAsync`
  then retries once with `askToJoin = false` and shows that message.
- **Testing:** let tests pass an `HttpMessageHandler`, through an internal constructor-style factory for `Http`, so
  the request bodies can be checked without the network.

### `Meetings/Meetings.cs`
- **`StartAsync`:** pass `AppSettings.Current.MeetingsAskToJoin` and the host name, and handle the "plan doesn't
  include it" fallback.

### `Settings/AppSettings.cs` and `Settings/SettingsView.xaml(.cs)`
- **`AppSettings`:** add `bool MeetingsAskToJoin = true`.
- **Settings › Meetings:** add a switch, "People ask to join (waiting room)", with the help text "When it's on,
  people with the link wait until you let them in."

### `Meetings/MeetingWindow.cs`
- **Token handoff:** after navigating to the call page, wait for `{type:"ready"}` from the page, then send
  `{cmd:"join", token}`. The token is null for guests. It is **not** put in the page URL.
- **New header chip** `_waitingChip` (amber, a button) and a waiting popup built like `BuildInvitePopup`.
- **Page messages, handled in `OnPageMessage`:**
  - `{type:"waiting", people:[{id,name}]}`: refreshes the chip and popup. It also raises the notification for
    people not seen before (kept in a `HashSet<string>` of ids).
  - `{type:"state", state:"waiting"}`: the guest's status "Waiting for the host to let you in".
  - `{type:"state", state:"denied"}`: the guest's status "Not let in".
- **Commands to the page:** `{cmd:"admit", id, allow}`, where `id` may be `"*"`.
- **Invite panel:** the "People ask to join" switch (host only) calls `SetAskToJoinAsync`, and the invitation text
  gets the extra line.
- **`EndMeetingDialog`:** the extra line and tick box for Leave in a private room.

### `Meetings/Web/call.html`
- **Startup:** post `{type:"ready"}`, wait for `{cmd:"join", token}`, then call
  `call.join(token ? { url, token } : { url })`. Keep the token for Try again.
- **Host side:** on `waiting-participant-added/updated/removed`, send
  `{type:"waiting", people: Object.values(call.waitingParticipants()).map(p => ({ id: p.id, name: p.name }))}` and
  show the "… is asking to join" toast for additions.
- **Guest side:** on `access-state-updated`:
  - `awaitingAccess` set: send `state:"waiting"`.
  - Access granted (level `full`): the existing `joined-meeting` path takes over.
  - Turned away (waiting ends without full access): show the problem card "The host didn't let you in" and send
    `state:"denied"`.
- **Commands:** handle `admit` with `call.updateWaitingParticipant(id, { grantRequestedAccess: allow })`, or
  `updateWaitingParticipants` for `"*"`.

### Docs
- **`README.md`, Meetings section:** waiting room bullets.
- **`PRIVACY.md`:** the names of people asking to join are shown to the host and not stored. The owner token lives
  in memory for the meeting only.

## Edge cases

| Case | What happens |
|---|---|
| Host's window is closed with X while people wait | The existing `EndAsync` flow; the End dialog shows the private-room line |
| Host leaves (not End); someone knocks later | They wait. That's why the End dialog offers to switch to "join straight away" first |
| Someone knocks twice (Try again) | Daily gives a new waiting id; the old row is removed by `waiting-participant-removed`; no second notification for the same name within 30 s |
| Many people knock at once (a webinar) | The chip shows the count; the popup scrolls after 6 rows; **Let everyone in** is there |
| Owner token expired (the room was extended elsewhere) | Join fails: the problem card reads "Your host access ran out. Start a new meeting." |
| Room was made by SnapLain 0.13 (public, no token) | Works as before, with no switch in the Invite panel |
| Joining a non-SnapLain Daily room that knocks | The guest flow works the same: the waiting status, let in or turned away |
| Offline while flipping the switch | The switch goes back and a toast gives the reason; the room keeps its old setting |
| A guest's name contains markup | Names are set with `TextBlock.Text` and `textContent` only, never HTML |

## Test plan

1. **Without the network** (new tests in the feat harness, with a fake `HttpMessageHandler`):
   - The create-room body has `privacy:"private"` and `enable_knocking:true` when asking, and `"public"` without
     knocking when not.
   - The token request has `is_owner:true`, the room's name and the same `exp`.
   - If the token call fails, the room is deleted.
   - A rejected `enable_knocking` falls back to public with the plan message.
   - `SetAskToJoinAsync` sends the right body.
2. **Meeting window, with simulated page messages** (extend `MeetingUiTest`):
   - A `waiting` message with 1 person shows "Ana is waiting"; with 3 people, "3 waiting".
   - The popup lists the rows, and Let in sends `{cmd:"admit", id, allow:true}`.
   - A notification goes out only when the window isn't active, and only once per person.
   - The guest states `waiting` and `denied` show the right status text and problem card.
   - The token isn't in `web.Source`.
   - Screenshots of the chip, the popup and the guest waiting status.
3. **A live call** with a real Daily key, by hand. It's the first live test of meetings at all, so it also covers
   0.13's untested parts.
   - Host in SnapLain; guest A in Edge, guest B on a phone.
   - A and B see "Ask to join". The host sees the chip, the toast and, with the window minimized, the Windows
     notification.
   - Let A in; turn B away. B sees the turned-away screen. Try again, then Let everyone in.
   - Switch off "People ask to join": a new guest gets straight in. Switch it on again: the next guest asks.
   - Leave with the tick box ticked: a later guest gets straight in.
   - Also check the 0.13 parts: the people count, the unread chat badge, and the "being recorded" notice
     appearing in the guests' chat.

## Done when

- All three test parts pass.
- New meetings ask to join by default, and the Settings switch changes that.
- The README and PRIVACY.md are updated.
- The version is bumped to 0.14.0 and the installer is rebuilt.

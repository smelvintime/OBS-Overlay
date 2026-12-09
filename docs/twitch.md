# Twitch: alerts, goal boxes and the chat bot

Everything Twitch is optional — the music overlay works without any of it.

## The five-minute way: the setup wizard

The app opens **<http://127.0.0.1:8787/setup>** on its own the first time it runs
(also in the tray menu under **Twitch alerts and stats → Set up Twitch…**). It walks
you through the whole thing:

1. Your channel name, plus a Client ID and Secret from a Twitch app it shows you
   how to create — with pictures, and a copy button for the one URL Twitch needs.
2. A **Connect with Twitch** button that handles sign-in in your browser. No
   terminal, no tokens to paste anywhere.
3. **Test follow / sub** buttons so you see an alert fire before any real one exists.
4. The three URLs to put in OBS.

Because the wizard stores the Client Secret alongside the tokens, the connection
**renews itself indefinitely** — no expiring after a few hours, nothing to redo.

That's the whole setup. The rest of this page is what you get, how to style it,
and a by-hand route for people who'd rather not use the wizard.

## What you get

Two browser sources, separate from the now-playing card so they can be
positioned independently:

| Source | URL | What it does |
|---|---|---|
| **Alerts** | `/alerts` | Fires when someone follows, subscribes, resubscribes or gifts. Invisible between events, so it can cover the whole canvas. |
| **Followers & subs** | `/stats` | Two boxes, each alternating between who was most recent and a progress bar to the next goal. |

Goals left at `0` track the next round number above the current count, so the bar
always has somewhere to go without you configuring anything. Set a number in
`twitch-config.json` (`followerGoal`, `subGoal`) to pin it.

## Styling them

Open `/customize` and use the tabs at the top — both the alert page and the followers &
subs page have **Test follow / sub / gift** buttons so you can style them without waiting
for a real event. (On the followers & subs tab those do nothing unless **Break the cycle
and announce it here** is switched on — there is nothing for them to trigger otherwise.)
Every option is a query parameter, so the URLs can also be hand-edited:

**Alerts** — `?style=slide|slash|pop|bar` · `hold=6` (seconds on screen) ·
`frame=blade|twin|soft` · `slant=0|1` · `followColor=1db954` · `subColor=a970ff` ·
`giftColor=ff9d3f` · `align=left|center|right` · `valign=top|middle|bottom` ·
`scale` · `radius` · `opacity` · `demo=1`

**Followers & subs** — `?cycle=8` (seconds per face) · `transition=slide|slash|fade|none` ·
`mode=pair|rotate` · `order=subs|followers` · `arrange=stack|row` ·
`takeover=0|1` · `hold=6` · `frame=blade|twin|soft` · `slant=0|1` · `mark=2` ·
`width=300` · `gap=12` · `followGoal=500` · `subGoal=50` · `showFollowers=0|1` ·
`showSubs=0|1` · `theme=glass|solid` · plus the same position, scale, radius,
opacity and colour options · `demo=1`

`demo=1` fills either page with sample data so you can position it in OBS before any
real event happens. Leave it off the URL you actually use.

**Slash** is the arrival built for the Zed look: a long slow cut across the canvas
with the shuriken spinning a turn and a half and coasting to a stop, then the whole
thing retraced on the way back out. The other three arrivals are short nudges and
leave the mark still.

It is also available as `transition=slash` on the followers & subs boxes, so the
ordinary cycle between goal and most-recent uses the same cut. It runs close to a
second each way, so give it a longer `cycle=` than you would slide or fade — at
`cycle=3` the box spends most of its time animating.

**`slant=0`** squares off every diagonal — the tapered blades, their lit edges and the
goal bar. Scenes are rectangles, and the lean can fight the layout around it.

**`mark`** scales the shuriken on the goal box labels, where `1` is the original size
and `2` (the default) is twice that.

### Two ways to show followers and subs

`mode=pair` is the original: both boxes on screen together, each flipping between its
own goal and its own most recent name.

`mode=rotate` uses **one panel in one spot** and works through all four in turn — goal,
most recent, then the other box, and round again. `order=` picks which box leads and
`cycle=` sets how long each face holds. A channel that can't expose subscriptions drops
those two phases rather than cycling to blank ones.

`arrange=row` puts the two boxes side by side instead of stacked. It has nothing to
arrange in rotate mode, where only one is ever up.

### How the next goal is chosen

Left alone, an unmet goal is the next **round number** above the count, on a ladder
that grows with the channel — next 10, then 50, then 100. For a small channel that
first stop is a long way from home, so the **Next goal** sliders in the customizer
(`followStep=` / `subStep=` in the URL) keep the goal a fixed stride ahead instead:
a step of 2 climbs in twos (7 followers → goal 8), a step of 5 in fives (7 → 10).
Each goal has its own slider, the goal rolls forward the moment it is reached, and
a fixed `followGoal=`/`subGoal=` in the URL still beats everything — a number you
typed is more deliberate than a stride.

### Announcing events in the goal box

`takeover=1` makes the goal boxes and the alerts one thing. Instead of the box cycling
on regardless while an alert appears somewhere else, the box the event belongs to breaks
off its cycle, slashes the name in over its own spot with the shuriken spinning, holds
for `hold=` seconds and then goes back to the standby faces.

It plays in the box's own frame and colours rather than dropping the alert card in, so
it reads as the box reacting rather than as a second overlay landing on top of it.

Two things worth knowing:

- **If you also run the Twitch alerts source, every event shows up twice** — once in the
  alert and once in the goal box. That is inherent to running both; pick one, or place
  them so the repetition looks deliberate.
- Events **queue**, one at a time across both boxes, for the same reason the alerts page
  queues them: a gift bomb that also lands a follow would otherwise animate two panels
  against each other in the same stack.

## Sounds and clips on alerts

Alerts can play a sound and show a gif, image or looping video each time one lands.

1. **Right-click the tray icon → Open media folder** and drop your files in:
   `mp3` / `wav` / `ogg` / `opus` / `m4a` / `aac` / `flac` for sounds,
   `gif` / `apng` / `png` / `jpg` / `webp` / `avif` / `mp4` / `m4v` / `webm`
   for visuals. Spaces, apostrophes and accents in filenames are fine; a comma
   is the one character to avoid, because that is what separates the files in
   a group.
2. In the **Customize** tab, pick the alerts source — the **Sound and clip**
   section lists whatever is in the folder. Pick, set the volume, size and
   place the clip, copy the URL into OBS as usual.

Details worth knowing:

- **Each kind of event can have its own sound and clip** — or its own group of
  them. The main **Sound** and **Clip** picks play for everything; the **Per-event sound & clip**
  section below them overrides one event at a time — a gift bomb can land
  with its own fanfare while follows keep the house pick. Anything left on
  *Same as…* inherits the main pick, and *Nothing for this one* switches that
  event off without touching the rest. Size, position, delay and loop are
  shared by all of them: the clips change, the staging doesn't. The test
  buttons at the top of the customizer fire each kind through the real
  pipeline, so you can hear every combination before it ever plays live.
- **Any pick can be a group.** Press **Add another** under Sound or Clip (or
  under any of the per-event picks) and the alert draws one file from the
  group each time instead of always the same one — three hype gifs for gifts,
  say, or four different airhorns. **Order** decides how: *In turn* walks the
  list, so everything gets played and nothing repeats until the list has been
  round once; *Random* picks freely but never the same one twice running,
  because three identical clips in a row reads as a stuck alert rather than as
  chance. With two files in a group the two settings come out the same — there
  is only one other file to go to. Two kinds that inherit the same main pick
  share one walk through it, so a follow and the sub right behind it don't both
  open on the first clip.

  By hand the group is just a comma-separated list, so
  `?mediagift=boom.gif,hype.webm,confetti.gif&mediapick=random` is the same
  thing typed straight into the URL. Up to 24 files per group.

- **The clip restarts on every alert.** A gif, animated WebP or video begins at
  its first frame the moment the alert lands — the file is held ready in
  memory, so there is no loading pause and it never appears mid-loop. The
  first file of every group is held ready from the moment the source loads,
  and the next few follow a second later; past about eight extra files the
  rest load the first time they actually come up.
- **Place it anywhere.** The two position sliders pin the clip's centre to any
  point of the canvas — a corner, an edge, over the game. Dead centre is just
  the default, not the rule.
- **Clip delay** holds the visual back a beat after the alert lands, for a
  sound that builds up before the drop. Keep it shorter than the on-screen
  time, or the clip never gets its turn.
- **Loop it or play it once.** By default the clip repeats for as long as the
  alert is up. Switch **Loop the clip** off and it plays through a single
  time, then fades out on its own while the card finishes — even for gifs,
  whose loop instruction lives inside the file itself (the app edits its
  in-memory copy so one pass really is one pass).
- **Videos always play muted**; the sound comes from the separate sound
  setting, so the two can be mixed freely.
- **Hearing it in OBS**: browser sources output audio through OBS. If you don't
  hear it, check the source's *Control audio via OBS* setting and the Audio
  Mixer — the browser source has its own fader there.
- **The dashboard preview may stay silent** until you click somewhere on the
  page once. That is a browser autoplay rule, not a fault; OBS has no such rule
  and plays it every time.
- Keep clips short and reasonably sized — a gif is held decoded in memory for
  instant restarts, and a multi-hundred-MB video as an alert clip will stutter.
  A few seconds and a few MB is the sweet spot.

## Testing it with a second account

You can't follow your own channel, so a real end-to-end test needs another account.

1. Open **`/customize`** and pick the **Twitch alerts** tab. Leave it on screen.
2. The banner at the top should read *Connected to Twitch as &lt;you&gt;, listening for
   **follows***, followed by a running count of events received.
3. Follow the channel from the second account.
4. Within a second or two the count ticks up to *1 event received — last was
   **channel.follow** at hh:mm:ss*, and the alert plays in the preview.

That count is the useful part when something goes wrong, because it separates three
different faults that otherwise look identical:

| Symptom | Means |
|---|---|
| Banner never says *listening for follows* | The subscription was rejected — scope or Client ID problem |
| Listening, but count stays at `0` | Twitch never sent the event — check you actually followed from a *different* account, and that it wasn't already following |
| Count goes up but no alert appears | The event arrived; the problem is in the page or its position in OBS |

If the second account already follows, unfollow and wait a moment before
refollowing — Twitch only sends `channel.follow` on a genuine new follow.

## Rehearsing subscriber alerts without any subscribers

You cannot make a real subscription happen on a channel that has none, and on
someone else's channel you cannot make one happen at all. The **Test sub / resub /
gift** buttons exist for that gap.

They are not mock-ups. Each one builds a genuine EventSub notification — the same
envelope and the same field names Twitch sends — and pushes it through exactly the
code a live event goes through. So a test covers the JSON parsing, the field names,
the tier and cumulative-month handling, the gift de-duplication and the alert
queue. It does **not** cover the websocket itself or Twitch's delivery.

**Test gift is the one worth clicking.** A gift bomb on Twitch is one gift event
*plus one `channel.subscribe` for every recipient*, so five gifted subs arrive as
six notifications. The test replays all six, and `/twitch/test?type=gift` reports
what happened:

```json
{"fired":"gift","injected":6,"alerts":1}
```

Six in, one out — the recipients are being swallowed rather than firing six alerts
on the stream. If that ever reads `"alerts":6`, the de-duplication has broken.

Test events deliberately leave no trace: they don't move the counts, don't become
the "latest subscriber", and aren't written to disk. Rehearse as often as you like
without leaving fake names on someone's overlay.

## Behaviour details

- Follows and subs arrive over an **EventSub websocket**, so alerts appear within a
  second. Totals are polled separately every 60s, because EventSub has no "the count
  changed" event.
- **Gift subs fire one alert, not twenty.** Twitch also sends a separate event for each
  recipient of a gift bomb; those are suppressed so the gifter is announced once.
- Alerts are **queued**, so two follows a second apart play in turn with a full hold
  each rather than overwriting one another.
- **The most recent subscriber only ever arrives as an event** — Twitch's subscriber
  API carries no timestamp, so there is nothing to sort by. It is remembered across
  restarts, but a brand-new setup shows only the goal face until someone subscribes.
- **Subscriptions are optional throughout.** A followers-only token, or a channel
  that isn't affiliate, fails every subscription-related request — and that is
  treated as "no sub data", never as a broken token. The subscriber box hides
  itself rather than showing a zero, and follow alerts are completely unaffected.
- An **expired token** is reported in the tray and the customizer instead of the
  counts silently freezing — and with the wizard's setup it refreshes itself
  before you ever see that.
- The alerts page stays **completely invisible** when nothing is happening and when it
  cannot reach the server, so a connection problem never puts a box on your stream.

## The `!song` chat bot

Lets viewers type `!song` in chat and get the current track as a reply. The bot runs
inside the app — no second window — and speaks as **its own Twitch account** (or yours,
if you prefer), so it has its own sign-in.

1. **Open the dashboard's Chat bot tab** (<http://127.0.0.1:8787/app#bot>) and press
   **Set up the bot**. It signs in through the same Twitch app the main wizard
   registered, so do that setup first if you haven't.
2. **Sign in as the account the bot should speak as** when Twitch asks — a dedicated
   bot account, or your own if you want replies to come from you. If Twitch shows
   the wrong account, use its "Not you?" link first. The app learns the username
   from Twitch itself and stores everything, including a refresh token, so the
   bot's sign-in renews on its own from then on.
3. **Switch the bot on** in the same tab. It shows whether it connected, lists the
   commands, lets you add your own or delete any you don't want, and names the
   exact problem if something is wrong. Deleted a default by mistake? **Restore
   default commands** re-adds whatever is missing without touching the ones you
   kept or edited.

### Setting the bot up by hand instead

A hand-made token still works. Get one with the `chat:read` and `chat:edit` scopes,
logged in as the account you want speaking in chat — the official
[Twitch CLI](https://dev.twitch.tv/docs/cli/) route is
`twitch token -u -s "chat:read chat:edit"` — then fill in the chat half of
`twitch-config.json` and restart the app:

```json
{
  "botUsername": "your_bot_or_own_username",
  "oauthToken": "oauth:abcd1234..."
}
```

The token must keep the `oauth:` prefix. Note that hand-made tokens expire and don't
renew themselves — the **Set up the bot** button stores a refresh token alongside, so
that version heals itself when Twitch rotates it.

### Bot options (`twitch-config.json`)

| Key | Default | What it does |
|---|---|---|
| `command` | `!song` | The chat trigger |
| `cooldownSeconds` | `10` | Minimum gap between replies, to avoid chat spam |
| `responseTemplate` | `Now playing: {title} - {artist}` | Reply while playing |
| `pausedTemplate` | `Paused: {title} - {artist}` | Reply while paused |
| `notPlayingMessage` | `Nothing playing right now.` | Reply when nothing is loaded |
| `npUrl` | `http://127.0.0.1:8787/np` | Change if you moved the overlay port |

Templates support `{title}`, `{artist}`, `{album}`, and `{app}`.

### Bot behaviour

- Ignores its own messages, so it can't loop.
- `\n` typed in a command's reply text splits it into separate chat messages,
  up to five - Twitch chat has no real line breaks, so several messages is what
  a multi-line reply means there. The same works in the `!song` templates.
- `!songrequest` and similar won't trigger it — only `!song` exactly, or `!song <args>`.
- Reconnects automatically with backoff if the connection drops.
- Twitch silently drops an identical repeated message within 30s, so repeat answers get
  an invisible character appended to stay visible.
- If the overlay server isn't running, it replies with a clear message rather than
  going silent.

### Your own words on the live commands

Every live command answers with a sensible standard line out of the box. To
give one your own voice, type a line into its reply box on the bot tab and
drop the data in wherever you want it with the pieces listed under the box:

| Command | Pieces |
|---|---|
| `!song` | `{song}` `{title}` `{artist}` |
| `!uptime` | `{uptime}` |
| `!followage` | `{followage}` |
| `!record` | `{record}` `{last}` `{ranked}` |
| `!rank` | `{rank}` `{tier}` `{lp}` `{wins}` `{losses}` |
| `!ranks` | `{ranks}` |

`{user}` works in every reply but one — it becomes whoever asked. So `!rank`
with the template *"{user}, the climb currently sits at {rank} — {wins} wins
deep"* answers *"chatter42, the climb currently sits at Emerald II - 45 LP —
210 wins deep"*. Empty the box to go back to the standard line. When the data
isn't there (nothing playing, League closed), the bot uses its plain stock
answer rather than your template with holes in it.

`!record` is the one exception, and it stays **ranked only**, on purpose —
three pieces, nothing spare: `{record}` is the last five ranked results,
`{last}` is the last ranked game, and `{ranked}` is today's ranked win-loss
tally, the same number the session tracker's Ranked switch shows. No `{user}`
here — the record is a channel fact, not an answer to whoever typed the
command. Practice tool and tutorials never count.

The **follow thank-you** works the same way and always has: its message box on
the bot tab takes `{user}`, which becomes the follower's name — or several
names at once when a burst of follows is thanked in one line.

### If the bot seems deaf or mute

Three things trip up nearly every fresh bot account, and none of them are bugs:

- **Verify the bot account's email first.** Twitch silently drops every message
  from an unverified account — the bot believes it sent the reply, chat never sees
  it. When Twitch drops a message it usually says why in a server notice, which the
  Chat bot tab shows on its banner, but a brand-new account should just verify its
  email before anything else.
- **Test commands from a different account.** The bot ignores messages from its own
  account (that's the anti-loop protection), so typing `!song` while logged in as
  the bot will never get an answer. Use your main account or ask a viewer.
- **Changing the bot account's security settings signs the bot out.** Enabling
  two-factor authentication (or changing the password) makes Twitch revoke the bot's
  tokens — the tab will report an authentication failure. Nothing is broken: press
  **Reconnect** on the Chat bot tab and it's back in one click.

## League: game stats in chat and on screen

Everything League comes straight from the **League client running on the
streaming PC** — no Riot API key, no account linking, nothing to sign into,
nothing typed in that can go stale. It connects by itself whenever the client
is open.

In chat:

- **`!record`** (also `!last5`, `!wl`) answers with the last ranked game and
  the recent **ranked** record: *"Last game: Victory (12/3/8) - past 5 ranked:
  W W L W L"*. ARAMs, normals and the practice tool never muddy it — the
  record is the grind, and only the grind.
- **`!wr`** (also `!winrate`) answers with the season's ranked win rate,
  wins and losses: *"51% | 210-198"*. Read straight from the client like
  `!rank`, so it works with the Game stats switch off.
- **`!livegame`** (also `!ingame`) answers with op.gg's live-game page for
  whoever is signed into the client, e.g.
  *https://op.gg/lol/summoners/na/twtvAlexsZed-Zed/ingame*. The Riot ID comes
  from the client, so a name change or a different account is picked up by
  itself. Out of a game, op.gg's page says so. NA only for now.
- **`!pros`** (also `!pro`, `!streamer`, `!streamers`) names the pros and
  streamers in the current game: *"Pros/streamers: Us - Zven (Cloud9 ADC) |
  Them - Canyon (Gen.G Jungle), SomeStreamer (live)"*. The bot also says it
  by itself once when a game loads with any in it. How it knows, and what
  it will not guess at, is in [Pros in your game](#pros-in-your-game-pros)
  below.
- **"how back are we?"** restarts the app from chat — for looking after an
  install from another PC. It answers **one Twitch account only** (set in
  `src/BotCommands.cs`); from anyone else, mods and the broadcaster included,
  it is ignored. The phrase must be exact apart from the first letter, which
  can be `h` or `H`. It shows on the Chat bot tab as `!restartoverlay`, which
  is only its name there — typing that does nothing; the switch beside it
  turns the phrase off. Nothing is said on the way down. If GitHub has a newer
  version it is downloaded and built first, the same as an automatic update,
  ignoring the Auto tickbox and any League game in progress. That takes about
  a minute, with the overlay still up. Otherwise the restart is immediate. A
  failed update still restarts. The app comes back within a few seconds,
  every OBS source reconnects by itself, and the bot posts *"We are so back"*
  once it is in chat again. It cannot bring back an app that has fully
  closed; it needs the bot running and connected.
- **"Type 1 if …"** from that same one account gets the bot answering *"1"*:
  whatever single word sits between "type" and "if" comes back, so "Type W
  if" gets *"W"*. It has to start the message; case doesn't matter. Nobody
  else can set it off, and it has no dashboard row.
- **`!ranks`** (also `!lobby`, `!team`) answers with everyone's rank, stripped
  to the ranks themselves: *"Us: E3 E4 G3 E2 E3 | Them: E4 P2 E3 P1 E1"*.
  They are always in lane order — **top, jungle, mid, ADC, support** — so the
  position in the line is the lane, and the two halves line up for reading
  down the matchup. No labels: five ranks read faster than five ranks wearing
  name tags.
  - Tiers are the first letter plus the division — `E3` is Emerald III, `G1`
    Gold I, `P4` Platinum IV, `UR` unranked.
  - **Always five per team**, because the position in the line is the lane and
    a team that printed four made the other four unreadable — *"Them: M565
    M634"* cannot be answered, since nobody can tell whether that is top and
    jungle or ADC and support. A lane with nothing to say now shows `_`, so
    *"Them: \_ M565 \_ M634 \_"* says plainly: their jungler and ADC, and
    three we could not read.
  - `_` is **nothing to show for that lane** — the client withheld the player
    (every enemy in a ranked draft, by design) or never listed them at all.
    `?` is different and worth telling apart: the rank *was* asked for and no
    answer came back. One is the client keeping quiet; the other is something
    going wrong.
  - A player the client gives no position for is seated in a lane nobody
    claimed, in the order they were listed. With four lanes stated that is
    elimination; with none stated it is the listing order and no more than
    that.
  - **Master and above show LP instead of a division** — `M342` is Master on
    342 LP, `GM721` Grandmaster on 721, `C1204` Challenger on 1204. Apex is one
    pool with no divisions, so a bare `M` would file a freshly promoted Master
    and someone a game off Challenger in the same box — up there LP *is* the
    rank. Below apex it stays off: the division already places you inside the
    tier, and ten LP values would cost the line the glance it is built for.
  - **In game** (and right through the post-game screen) it shows **both
    teams**. Once a match starts the client stops hiding the enemy side, so
    their ranks become readable — this is the only window where that is true.
  - **In champ select** your team is real and the enemy is hidden — *"Us: E3
    E4 G3 E2 E3 | Them: \_ \_ \_ \_ \_"*. Ranked anonymises the enemy for the
    whole draft, so there is genuinely nothing to look up yet; the seats are
    printed anyway, because "five enemies, not readable yet" is an answer and
    half a lobby with no explanation is not. The layout matches the in-game
    line, so you watch the underscores turn into ranks when the match starts.
  - Outside a game it says so plainly rather than answering with a stale
    lobby.
- **`!rank`** (also `!elo`, `!lp`) answers with the real, current rank:
  *"Rank: Emerald II - 45 LP (Solo/Duo), 210W 198L this season"*. It reads the
  ladder from the client when asked, so it is never yesterday's rank. (It used
  to be a fill-in-the-text command; any old text version upgrades itself to
  the live one automatically.)
- **Announce when a game ends** posts the record line automatically as a
  **ranked** game finishes (on by default; switch it on the bot tab's Game
  stats panel). A finished ARAM or normal says nothing — the ranked record
  didn't move. The line lands while the post-game screen is still coming up:
  it is read from the client's own end-of-game data rather than waiting on
  Riot's match history, which can take a minute to catch up. (If that screen
  is skipped, it falls back to waiting for history, exactly as before.)
- **Repeat on a timer** re-posts it every 5/10/15 minutes — but only when a
  new ranked game has finished since it last spoke, so it never spams an
  unchanged record.

### Ghost watch: is the enemy team in your chat?

"Ghosting" (stream sniping) is an opponent opening your stream mid-game to
see your side of the map. Ghost watch automates the check streamers do by
hand — alt-tab, viewer list, squint at ten Riot names: while a match is on,
the **enemy team's names** from the League client are compared against
**who is in your chat** (Twitch's own chatter list, read with your channel's
connection), and a match gets called out:

> *Ghosters here: Dark Slayer (in chat as dark_slayer)*

- **Off until you switch it on** (the Ghost watch panel on the bot tab). It
  names real people in a public chat — that is a decision, not a default.
- **Each ghost is announced once per game**, the moment they are spotted. A
  sniper who closes the tab after being called out did not un-snipe, so the
  finding sticks for the rest of the game.
- **`!ghosts`** (also `!ghosters`, `!snipers`) answers on demand: the current
  findings, *"No ghosters spotted - 5 enemy names checked against 213 people
  in chat"*, or — between games — the last match's findings, honestly
  labelled as past. Updating from an older build? Switching Ghost watch on
  adds the command by itself.
- **The match has to be exact** — case, spaces and underscores aside — short
  names never count, and there is no "close enough": the one allowance is
  the `TTV`/`twitch` tag people staple onto their own names (`TTV BigGhost`
  in game, `bigghost` in chat, and the reverse), because that tag's entire
  meaning is "the rest of this is my Twitch name". A viewer merely *named
  like* an enemy stays unaccused; missing a sniper is cheaper than calling
  out the wrong person in front of everyone.
- **Your own team is never checked.** A duo partner lurking in chat is
  Tuesday, not a ghost.
- **In-game only.** Ranked hides the enemy team for the whole draft, so
  there is genuinely nothing to compare until the match starts; the check
  runs from first blood to the post-game screen.
- **Needs one extra Twitch permission** (`moderator:read:chatters`, the
  viewer list). New connections ask for it automatically; a connection made
  before ghost watch existed doesn't carry it, and the panel will say so —
  reconnect once on the Setup page and it sticks. A sniper who watches
  logged out (or never opens chat) is invisible to Twitch's list, and
  therefore to this — no tool sees a lurker on an incognito tab.
- The **bot speaks the call-out**, so the bot has to be on; with the bot off,
  ghost watch still looks and the findings show on the bot tab only.

### Pros in your game: `!pros`

`!pros` checks the nine other players in your game and names the ones it
knows:

> *Pros/streamers: Us - Zven (Cloud9 ADC) | Them - Canyon (Gen.G Jungle), SomeStreamer (live) | 1 hidden*

- **Said by itself at the loading screen.** When a game loads with a pro
  or a streamer in it, the bot posts that line once, unasked. A game with
  nobody known gets no message at all. Once per game, even across an app
  restart; it needs the bot on, and switching `!pros` off on the Chat bot
  tab silences it too.
- **On demand** with `!pros`, which also answers *"No pros/streamers (9
  checked)."* when there are none, and between games repeats the last
  match as *"Last game: ..."*.

It knows people three ways, tried in this order:

1. **The pro list**, `data/pros.json` in this repo, built into the app. Each
   pro with the Riot IDs (name **and** #tag) they are known to play on,
   seeded from [Tracking The Pros](https://www.trackingthepros.com/): every
   NA player's active NA accounts, plus the accounts Riot gave the teams at
   the Worlds 2026 bootcamp. Streamers come from [mid.gg](https://mid.gg/streamers):
   the NA accounts it links to each streamer it tracks, aliases included
   (Dantes as `NICHOLAS STEWART#DOUG`, Tyler1's `HULKHULKHULK#ASDF`), merged
   into the same row when the person is already listed. Edit it like any other file in the repo - add
   an account to someone's list, or a new person - and installs pick it up
   with their next automatic update.
2. **Players met before.** Whenever someone is recognised, their account's
   permanent ID is remembered in `%APPDATA%\NowPlayingOverlay\pros-seen.json`.
   Riot IDs change; that ID never does, so a pro found once is still found
   after a rename, and a streamer found once is still known on a day they
   are not live (*"SomeStreamer (streamer)"*).
3. **Twitch.** For everyone still unknown, the player's name is turned into
   the Twitch channels it could be (`TTV Some Streamer` → `somestreamer`,
   `some_streamer`), and Twitch is asked once which of those are **live in
   League right now**. A channel with exactly that name, live in League at
   the same minute that player is in a League game, is that player. Listed
   pros with a known channel are checked the same way and marked *live*.

The rules lean the same way ghost watch's do, because this names real
people in a public chat:

- **Exact matches only.** A list account needs its #tag: `Concrete
  jungle#USA` is a pro, `Concrete jungle#NA1` is a stranger. A Twitch
  channel has to be the player's name exactly, short names never count, and
  a `TTV`/`twitch` tag is only dropped when it is its own word (`TTV Name`,
  `NameTTV`), so `ttvalentine` is not a tag on `alentine`.
- **No guessing between two people.** If two players' names could both be
  the same live channel, neither is named. A channel that already belongs
  to a listed pro in the game is never handed to someone else.
- **Enemy streams are named, not linked, until the game ends.** A link
  mid-game is an invitation to watch the other team's screen. Your own
  team's live streams are linked, and after the game everyone's are.
- **In-game only.** Ranked hides the enemy team for the whole draft, so in
  champ select `!pros` says it will answer once the game loads. Between
  games it answers for the last match, labelled as past.
- **Hidden players stay hidden.** Anyone using Riot's anonymity option shows
  up as a count (*"1 hidden"*), never a guess.
- **Twitch is optional.** Without the main Twitch connection the list and
  the memory still work; only the live check is skipped. It needs no extra
  Twitch permission.
- NA only for now, like `!livegame`.

What it can't know: a pro on an account nobody has listed who isn't
streaming, or a streamer whose Riot name looks nothing like their channel.
Add them to the list once and the memory keeps them from then on. And a
player who copies a famous streamer's name exactly, in a game while that
streamer is live in League, would be taken for them; that is the one
mistake the Twitch check can make.

On screen — the **session tracker** (`/session`), its own OBS Browser Source,
dressed from the **League tracker** tab in the customizer:

- **Today's record** ("4W – 2L") and **form marks**, one square per game,
  wins in the accent, losses in red — recounted from the client's own match
  history, so it survives app restarts.
- **Current rank and LP**, plus **LP gained or lost today**, measured across
  promotions and demotions without lying at the border.
- **The bar is one length, whatever the rank is called.** Each block sits in a
  set column, sized on the ordinary case — every divisional tier at three
  digits of LP. Bouncing between Master and Grandmaster moves the words inside
  the plate and never the plate's own edges; the long apex names ride a few
  per cent smaller rather than pushing their column open, which keeps a
  Grandmaster's bar the same length as an Iron IV's. The LP pill reads
  "+18 LP" when the tally is beside it already saying TODAY, and spells out
  "+18 LP today" when the tally is switched off and it is on its own.
- **Which games count is yours to choose**: ranked, normals, ARAM and
  everything-else each have a switch. Practice tool and tutorials never
  count, whatever is ticked.
- The source stays **invisible until there is something to show**, and keeps
  the last numbers on screen if the League client closes between games.
- **Width and Height sliders** hold the plate at a set size, the same way the
  music card's do — Auto hugs the content, and a set size never squeezes
  below what the content needs. The size hint under the preview always shows
  the true painted size to type into OBS.
- **Accent corners** picks which corners carry the lit bracket — click them
  on a little rectangle, and the corners you light are the ones cut square.
  The alert card and the follower/sub boxes have the same control.
- It costs nothing while unused: the app only polls the League client while
  the tracker source is actually open (or the bot's Game stats switch is on).

Everything League here is **strictly read-only, by design.** The client's
local API can also act — pick, ban, trade. This app never calls any of that.

> There was briefly a champ-select **draft board** too — an OBS source showing
> picks, hovers and bans, plus a desktop popup over the client. Both were
> removed. The popup duplicated a window the streamer was already looking at,
> and the board showed viewers a draft they could already see on the stream.
> What was worth keeping is the part nobody can see anywhere — the ranks of
> the other nine players — and that lives in `!ranks`.

The panel on the bot tab shows what it is currently watching and the exact
line it would say. If it shows "waiting for the League client", start League —
there is nothing else to configure. The app finds the client by itself
wherever it is installed, whatever the drive letter, even when League runs
as administrator. In the rare setup where none of that works, the panel says
"League looks like it is running, but…" and shows a box: paste the folder
League is installed in (the one with `LeagueClient.exe` inside — the exe
itself or the `Riot Games` folder above it work too) and press Save. Leave
the box empty and Save to go back to automatic. The League client's local
data service is unofficial, so a big League patch could interrupt this
feature until an app update; if that happens the panel says so and
everything else keeps working.

## Setting it up by hand instead

If you'd rather not use the wizard, everything it does can be done manually.

1. **Register an app** in the [Twitch Developer Console](https://dev.twitch.tv/console)
   and note its **Client ID** (not secret) and **Client Secret**.

2. **Get a user token for your own account.** Only one scope is actually required:

   | Scope | Needed for | Required? |
   |---|---|---|
   | `moderator:read:followers` | Follower alerts, count and latest follower | **Yes** |
   | `channel:read:subscriptions` | Subscriber alerts and count | Optional |
   | `moderator:read:chatters` | Ghost watch (reading your own viewer list) | Optional |

   Via the [Twitch CLI](https://dev.twitch.tv/docs/cli/):
   ```
   twitch token -u -s "moderator:read:followers channel:read:subscriptions moderator:read:chatters"
   ```

   A followers-only token is a fully supported setup, not a degraded one. The
   subscriber box hides itself, sub alerts simply never fire, and follows work
   exactly as they would otherwise.

3. **Put everything in `twitch-config.json`** next to the app (it is read from the
   exe's folder or up to three levels above, so `dist\` works):
   ```json
   {
     "channel": "your_channel",
     "clientId": "your_client_id",
     "clientSecret": "your_client_secret",
     "apiToken": "your_user_token",
     "refreshToken": "your_refresh_token",
     "followerGoal": 0,
     "subGoal": 0
   }
   ```
   `clientSecret` and `refreshToken` are what make the token renew itself instead
   of expiring after a few hours — the refresh token is printed right alongside the
   access token by the same `twitch token` command. With both present, a rejected
   token is refreshed automatically the moment it's needed, and the file is
   rewritten in place with the new pair each time (Twitch issues a fresh refresh
   token on every use and invalidates the old one). Leave them out and you're
   choosing to regenerate by hand whenever the token expires.

4. **Restart the app.** The tray menu's *Twitch alerts and stats* submenu shows the
   connection state, and `/customize` shows a banner explaining any problem.

> **The most common mistake:** using a Client ID that did not issue the token. If you
> used a generator site rather than your own app, you must use *that site's* Client ID.
> Twitch checks the pair and rejects every request otherwise — which shows up as
> `Twitch rejected the token (401)`.

## Keeping the tokens safe

`twitch-config.json` holds a token that can post to chat as the bot account, and one
that can read your follower and subscriber lists. It's listed in `.gitignore` so it
won't be committed — keep it that way, and regenerate a token in Twitch if it ever
leaks.

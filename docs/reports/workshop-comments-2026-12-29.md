# Steam Workshop comments — investigation and reply drafts (2026-12-29)

Source: the Steam Workshop comment screenshot sent by the user on 2026-12-29 (repo base
`ed028d6`; this pass adds the gearbox ratio-slider work). All comments are on the ACE
Workshop item. Replies below are English drafts ready to paste; they assume the next upload is
v0.4.5. Findings and evidence are linked so claims can be checked before posting.

## Comment summary

| # | Commenter / date | Comment | Finding / action |
|---|---|---|---|
| 1 | Top comment (author not captured in the screenshot) | *"Is it possible to change gear ratios in gearboxes? I cant find any sliders or smth"* | **Implemented in v0.4.5.** ACE Menu > Mobility > Gearboxes now has ratio/final-drive sliders (CVT also min/max target RPM). See §1. |
| 2 | memes4life034 — 27 Dec | Wants to be friends; pushed a car past 150 km/h and got an aircraft working; asks for feedback / wants to send a video | **No bug action; positive report.** Reply with a friend invite and invite the video. See §2. |
| 3 | Arthur [author] — 27 Dec | Already replied in the thread | No action. |
| 4 | memes4life034 — 24 Dec 09:30 | 800 kg contraption doing 60 km/h with a 250cc single cylinder; asks to friend and send a video | **Positive report, plausible.** Check gearing/wheel size; invite the video/config. See §3. |
| 5 | memes4life034 — 24 Dec 08:42 | "ive used both and neither worked, i actually fed it to claude … it said something about it turning the wrong direction with straight and transaxe gearboxes? idk. i havent tested other gearbox types. also can i have permission to do further testing with claude as well in a separate branch? … dedicated suspension part where wheels are fake and are instead fancy raycasts…" | **Investigated; no direction sign bug.** Likely mounting/wheel orientation (straight/T5 + clutch output on +Y; inline/transaxial front/back). Plain wheel props required (Wheel/Motor tools rejected). Separate branch: yes; raycast suspension is out of ACE-main scope. See §4. |

## 1. Gearbox ratio sliders (top comment)

Confirmed: there were no sliders before this pass; gearboxes were spawned with fixed spec
ratios. Upstream ACE Menu has `ACE_GearboxGUICreate` / `ACE_GearsSlider` (non-CVT: each gear +
automatic reverse + final drive; CVT: reverse + min/max target RPM + final drive).

Added in this pass (details: `docs/reports/mobility.md` §2.3):

- Select **ACE Menu > Mobility > Gearboxes >** a gearbox. Under its stats a **Gearbox tune**
  block appears with sliders:
  - manual / automatic: **Gear 1..N ratio**, automatic **Reverse ratio (gear N+1)**, **Final drive**;
  - CVT: **Reverse ratio**, **Min target RPM**, **Max target RPM**, **Final drive**.
- Drag a slider, **or click its number and type an exact value** (Enter or click away applies; the
  handle follows), then **LMB** to spawn the gearbox with that tune. The same click-to-type works
  on fuel-tank/crate dimensions, fuse settings, crate loadout sliders and Armor Properties
  thickness/ductility. Aiming at an existing gearbox of the same model shows **Update gearbox**
  — **LMB** applies the tune (and id swap) in place and keeps links, health and Wirebox/Wiremod
  Port controls.
- Wire controls still work: **Gear / Gear Up / Gear Down / Clutch / Brake / CVT Ratio**, and
  outputs **Ratio / Current Gear / Min Target RPM / Max Target RPM** follow the tune.
- Not in the menu yet: automatic shift-point sliders/unit dropdown, CVT "Invert Final drive".

Evidence: `mobility_gearbox_tune.log`, `mobility_gearbox_wire.log`,
`mobility_gearbox_direction.log`, `mobility_gearbox_tune_ui.log`,
`mobility_gearbox_probe.log`; screenshots `docs/reports/screenshots/mobility_gearbox_sliders.png`
and `mobility_gearbox_cvt_sliders.png`.

## 2. memes4life034 — 27 Dec (friend, >150 km/h car, aircraft)

Positive report: the commenter got a car over 150 km/h and an aircraft working and wants to
share a video / add the author. No code defect is reported, and nothing in this pass changes
that path. S&box's 39.27 rad/s rigidbody cap limits wheel rpm but not the chassis speed once
wheel size/gearing allow it; aircraft are not a dedicated ACE feature (engines/gearboxes drive
any plain linked prop, so a prop aircraft can work if built and wired that way).

Suggested reply: see Reply A.

## 3. memes4life034 — 24 Dec 09:30 (800 kg, 250cc single, 60 km/h)

Positive report. 60 km/h with a 250cc single-cylinder engine on an 800 kg contraption is
plausible with enough reduction/wheel diameter (ACE's engine torque curves and clutch-slip
load math allow it); GEARBOX ratios were fixed before this pass, so the new ratio sliders also
let the owner trade acceleration for top speed. Ask for the engine id, gearbox id and wheel
setup if they want tuning tips; invite the video.

Suggested reply: see Reply B.

## 4. memes4life034 — 24 Dec 08:42 (straight/transaxle "wrong direction", Claude test, separate branch)

### Direction investigation (no sign bug)

Live matrix on all five gearbox families (3.2-B4 engine, static welded chassis, one plain
free wheel at a valid output, full throttle; log `mobility_gearbox_direction.log`):

- **Inline `4Gear-L-S`** and **transaxial `4Gear-T-S`** (and automatic `3Gear-A-L-S`): forward
  gives `omega.Right ≈ -19.3` (bottom velocity X negative → rolls +X); reverse gear 4 /
  Drive=2 gives `omega.Right ≈ +13.4`. Correct forward/reverse signs.
- **Straight/T5 `4Gear-ST-S`**: forward `omega.Right ≈ -37.6`, reverse gear 4 `+23.1`. Correct.
- **Clutch `Clutch-S-S`**: forward only (pass-through; no reverse gear), `omega.Right ≈ -39.27`
  at the engine cap. Correct.

**Why "straight and transaxle turn the wrong direction" is not a code sign bug:** the
straight/T5 (`t5small`) and flywheel/clutch models have their output nubs on **+Y**, i.e.
parallel to the gearbox's torque/Right axis. They are meant to be mounted **transverse** with
the wheel axle coaxial with +Y. Inline/transaxial outputs point **front/back**. Rotating a
straight or transaxial gearbox 90° to "point it rearward" turns the torque axis along the
chassis, so the wheel spins around the wrong axis or is blocked — which is what a Claude test
would likely see if it treated them as inline-style longitudinal gearboxes. Mount the wheel in
front of a real output nub with its axle aligned to the gearbox Right axis. Also: S&box
Wheel-tool and Motor-tool targets are rejected (plain wheel props only, v0.4.4); a Wheel/Motor
tool target will not be driven even if the link is near a nub. We did not see the commenter's
build; asking for the exact gearbox ids/model + a screenshot would confirm whether it is
mounting or a different setup issue.

### Separate branch + raycast suspension

- **Claude testing in a separate branch/fork: yes, allowed.** Keep experiments out of the main
  branch/PRs; the port is MIT-licensed (with ACE's MIT-licensed data/assets), and a fork or
  separate branch is the right place for experimental work. Please don't submit third-party
  assets generated by an AI without checking their rights.
- **Dedicated suspension with fake wheels driven by raycasts:** interesting, but out of scope
  for the ACE main port. ACE's model is linked prop wheels + gearbox/torque math; a raycast
  suspension/vehicle module should be a separate addon or branch, not part of ACE. Share a
  video/prototype and we can point people to it, but it won't be merged into ACE main.

Suggested reply: see Reply C.

## Reply drafts

### Reply A — top comment (gear ratios)

> Good catch — there were no ratio sliders before, only fixed ACE gearbox specs. I just added
> them in the next update: open **ACE Menu > Mobility > Gearboxes**, pick a gearbox, and the
> detail panel now has **Gear 1..N ratio**, automatic **Reverse ratio**, and **Final drive**
> sliders (CVTs get Reverse, Min/Max target RPM and Final drive). Drag the sliders, or **click
> any number and type an exact value** (Enter or click away applies, and the handle moves to
> match) — then **LMB** to spawn it with that tune, or **LMB** an existing gearbox of the same
> model to update its ratios in place (links, health and Wirebox/Wiremod controls are kept).
> The same click-to-type works on tank/crate dimensions, loadout sliders and armor settings. Wired gearboxes still
> shift via Gear / Gear Up/Down / Clutch / Brake and report the tuned ratio and CVT RPMs on
> their wire outputs. Automatic shift-point sliders (shift speed/unit) aren't in the menu yet —
> let me know if you want those next.

### Reply B — 27 Dec friend/video request + >150 km/h car / aircraft

> Hey! Great to hear the car is breaking 150 km/h and the aircraft is working — I'd love to see
> a video, feel free to post the link here. Go ahead and add me on Steam (same name as the
> Workshop author); if the friend request doesn't go through, drop your Steam profile link here.
> If you have a clip of the aircraft setup too, that's very welcome — it's not a dedicated ACE
> feature (the engine/gearbox just drives linked props), so it's always interesting to see what
> people build. In the next update there are also gearbox ratio sliders if you want to tune top
> speed vs acceleration.

### Reply C — 24 Dec 09:30 (800 kg, 250cc, 60 km/h)

> Nice — 60 km/h from a 250cc single on an 800 kg build sounds about right with enough
> reduction and wheel size, and it's cool that it's already moving that well. Yes, feel free to
> send a video and add me on Steam (same name); if the request doesn't work, post your profile
> link here. If you tell me the engine id, gearbox id and wheel size I can suggest gearing —
> and the next update adds gearbox ratio/final-drive sliders so you'll be able to trade
> acceleration for top speed directly in ACE Menu.

### Reply D — 24 Dec 08:42 (straight/transaxle, Claude, separate branch, raycast suspension)

> Thanks for testing this — I looked into the "wrong direction" theory and couldn't reproduce a
> sign bug. I ran every gearbox family (inline, transaxial, straight/T5, clutch, automatic) on
> a 3.2-B4 + welded chassis + plain wheel setup: all of them drive forward and reverse
> correctly. The catch is **mounting**: straight/T5 and clutch/flywheel gearboxes have their
> output on **+Y** (the same axis as the torque), so they have to be mounted **transverse**
> with the wheel axle in line with that +Y output. Inline/transaxial gearboxes output front/back.
> If you rotate a straight or transaxial gearbox 90° to point it rearward, its torque axis runs
> along the chassis and the wheel will spin on the wrong axis or jam — that's likely what
> Claude saw. Also make sure the wheel is a **plain physics prop**; S&box's Wheel-tool and
> Motor-tool props are rejected on purpose (they have their own joints/drive). If it still
> doesn't move, send me the exact gearbox ids/model and a screenshot of the mount and wheel
> position — that'll tell us right away.
>
> And yes, **feel free to test with Claude in a separate branch/fork** — just keep
> experiments out of the main branch and check any third-party assets. A dedicated raycast
> suspension / fake-wheel system sounds cool, but it's outside ACE's scope (ACE drives linked
> prop wheels), so it should stay a separate addon/branch rather than go into ACE main. If you
> get a prototype working, post a video — I'd like to see it.

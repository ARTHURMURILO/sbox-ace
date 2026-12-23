# ACE props: Collisions submenu in the Inspector right-click menu (task-10)

Date: 2026-12-23 · Branch `stable` at `ec58a75` (+ shared worktree changes) · Engine 26.12.18

User request: ACE props should have the same right-click **Collisions → Prop Collisions /
World Collisions** submenu as Sandbox props ("this would apply to all our ACE stuff").

Implemented and live-verified in S&box play mode. `AceContextMenuProbe` passed
**54/54 checks** (`docs/reports/logs/context_menu_probe.log`, `probe-run` exit 0), including
the real Inspector popup, real row callbacks, tags, persistence, negative controls,
host-RPC rejection, project collision rules and a falling-body physics proof.

## What changed

New files only (no existing runtime files edited):

| File | Purpose |
|---|---|
| `packages/ace/Assets/ace/core/AceContextMenu.csx` (+ `.meta`) | `AceContextMenu` helper/static `[Rpc.Host] SetCollisions` + `AceContextMenuSystem : GameObjectSystem` UI bridge. |
| `packages/ace/Assets/tests/AceContextMenuProbe.csx` (+ `.meta`) | Play-mode probe: 54 checks over menu, toggles, tags, persistence, negatives, rules and physics. |
| `docs/reports/context-menu-collisions.md` | This report. |
| `docs/reports/logs/context_menu_probe.log` | Passing `probe-run` transcript (219 lines). |
| `docs/reports/logs/context_menu_provider_discovery.log` | Evidence that a script `[ContextMenu]` provider cannot reference `ContextMenuBuilder`. |
| `docs/reports/screenshots/context_menu_collisions*.png` | Real menu screenshots (see "Visual evidence"). |

No `Prop`/`BuilderProp` was added to ACE roots (ACE keeps its own armor/health/break/damage
model); no Sandbox or engine files were touched; `AceEntity`/`AceWorld`/`AceTags`/`AceSpawner`
were not edited by this task.

## Mechanism

### Why the stock `[ContextMenu]` provider path does not work from scripts

Stock Sandbox (`addons/sandbox/Code/UI/ContextMenu/ContextMenuProviders.cs`) discovers
`[ContextMenu]` methods with `Game.TypeLibrary.GetMethodsWithAttribute<ContextMenuAttribute>(onlyStatic:false)`
and calls each `static void Method(ContextMenuBuilder menu)`. `GameManager.BuildCollisionsMenu`
(order 160) adds the submenu only when the target has `Prop` or `BuilderProp`.

Two live experiments on 2026-12-23 established the script limits:

1. A temporary `.csx` method `[ContextMenu(Order = 999)] static void Discovered()` **was**
   discovered by the same TypeLibrary query (`999 | AceCtxDiscoveryTemp.Discovered | static=True
   ret=Void params=`), so attributes on script methods are visible to the provider scanner.
2. The required signature is impossible in a script module: declaring
   `static void BuildTemp( ContextMenuBuilder menu )` fails to compile with
   `tests/acectxprovidertemp.csx(4,1): Type 'ContextMenuBuilder' is unavailable or its
   generic arguments do not satisfy its constraints.` `ContextMenuBuilder` is a public
   `readonly ref struct`; the script compiler (Breen) cannot reference it. The same limitation
   is noted by the published ToolTweaks addon ("The addon script runtime cannot accept a ref
   struct ContextMenuBuilder"). Evidence: `docs/reports/logs/context_menu_provider_discovery.log`.

Compiled `Code/` is not an option for this addon (scripts-only policy, and the ACE package
ships no compiled code). Therefore ACE cannot register a real `[ContextMenu]` provider.

### Chosen alternative: append to the opened Inspector root `Menu` (UI bridge)

Same approach as the published ToolTweaks addon, built entirely from public APIs:

- `AceContextMenuSystem : GameObjectSystem` (auto-created per scene; no scene/prefab wiring)
  listens to `Stage.FinishUpdate` (order 50). While `InspectCursor.IsOpen` in play,
  `SpawnMenuHost.GetActiveMode() as ContextMenuHost` gives the Inspector.
- The engine builds the stock menu synchronously on right-click and opens it as a `Popup`
  under the Inspector's popup layer. On the next update the system finds the newest
  Inspector-sourced `Popup` (`popup.PopupSource == inspector`, first `Menu` row →
  `first.RootMenu`), takes the target from `inspector.Selected.LastOrDefault()` (falling back
  to `inspector.Hovered`), and appends the submenu to that root `Menu` once (`_lastMenu`).
  Each right-click builds a fresh `Menu`, so checked state is rebuilt from current tags.
- Rows are added with the public `Menu.AddMenu` / `Menu.AddOption(string, Action<bool>)` API:
  `Collisions` (icon `layers`) → `Prop Collisions`, `World Collisions`. `Checked` is derived
  from the tags at open time; `StaysOpen = true` so both toggles can be flipped in one open,
  like the stock checkable rows.
- Visual layout is the stock popup; ACE's rows append after the stock options. Stock menu
  providers render synchronously in `Order`; because the bridge runs a frame later, the
  submenu appears immediately after opening but is ordered at the end of the root menu
  (no public insert-at-order API). Stock options for ACE props are Drive / Ignite / Delete,
  so the result reads `Drive, Ignite, Delete, ▸ Collisions`.

### Target predicate (all ACE props, nothing else)

`AceContextMenu.IsAceTarget(target)` (also used by the host RPC):

- valid, not destroyed, `Scene == Game.ActiveScene`;
- not `player`, not `world`;
- `AceTags.IsAcePart(target)` — true for the `ace` tag every ACE spawn carries, or an
  `AceEntity` on the target or an ancestor.

`ShowsCollisionsMenu(target)` additionally returns false when the target already has a
stock `Prop` or `BuilderProp`; Sandbox's stock provider already adds the same submenu for
those, so this avoids a duplicate. ACE roots have neither component, which is why they
previously had no menu; the predicate covers guns, ammo crates, missile racks, missiles,
armor plates (spawner-spawned and armor-tool-armored props, both carry `ace`/`AceArmor`),
explosives, sensors, and future `AceEntity`-derived mobility parts without listing types.

### Labels and icon

The internal Sandbox `LocalizedText.Resolve` is unavailable to scripts. The bridge resolves
the same stock phrase keys through the public `Game.Language` API
(`GetPhrase(key, data)` with explicit dictionary; `GetUiPhrase(key)` then English stock
label as fallbacks): `spawnmenu.inspect.collisions` → "Collisions",
`spawnmenu.inspect.prop_collisions` → "Prop Collisions",
`spawnmenu.inspect.world_collisions` → "World Collisions".
Verified live that the keys resolve to those exact labels in the running Sandbox game
(`Collisions`, `Prop Collisions`, `World Collisions`). Icon `layers` matches the stock
submenu. Note: `GetPhrase(key)` with the omitted optional dictionary threw in the script
host (`Call 'GetPhrase' is unavailable on LanguageContainer for these arguments`), which is
why the helper passes the dictionary explicitly and guards the fallbacks.

### Tags, host authority and multiplayer

- The toggles write exactly the stock public tags: `nocollide_props` and `nocollide_world`.
  The project (parent package `facepunch.sandbox`) loads Sandbox's
  `ProjectSettings/Collision.config` rules; verified live via
  `Scene.PhysicsWorld.GetCollisionRule`: `nocollide_props + solid = Ignore`,
  `nocollide_world + world = Ignore`, `nocollide_props + world = Collide` (38 rule pairs).
- Row callbacks call the static host RPC
  `[Rpc.Host] AceContextMenu.SetCollisions(GameObject target, bool props, bool world)`. On
  the host it mirrors `GameManager.SetCollisions`:
  `IsValid`/`IsDestroyed`/`IsProxy` guard, `IsAceTarget` gate (so clients cannot use the RPC
  on players/world/plain objects), then
  `OwnableExtensions.HasAccess(target, Rpc.Caller)` — the same host/admin/owner check stock
  uses — sets both tags and calls `target.Network.Refresh()` when the object is networked,
  so clients' next menu open derives the host's state from replicated tags.
- Menus are built locally on each peer; state shown is read from the local (replicated)
  tags. On a client the callback sends the RPC; the host validates and mutates. The row
  `Checked` state toggles locally on activation (stock `Menu` behaviour) and is re-derived
  from tags on the next open; no client-side tag mutation exists.
- A non-ACE target is rejected before any tag write (probe: plain prop and player, no tags
  written).

## Live verification

Environment: warm ACE editor (pids 282015/282251 during testing), play mode, host/single-player,
scene `scenes/testing_scene.scene`. (`testing_scene` currently carries other agents' test
objects, e.g. muzzle's `AceMuzzleShotProbe`; `--allow-dirty` was used; no scene edits/saves
from this task.)

Command (warm editor, no relaunch):

```sh
export SBOX_ENGINE=/mnt/fcef5714-9d37-4eb2-bf71-a82ea6022280/steamapps/common/sbox
tools/dev/probe-run packages/ace --ready 'Startup complete' --menu-hold \
  --exec /tmp/run-ace-context-menu-probe.cs \
  --until 'AceContextMenuProbe: PASS \([0-9]+/[0-9]+ checks\)' \
  --timeout 90 --allow-dirty \
  --log docs/reports/logs/context_menu_probe.log \
  --grep 'AceContextMenuProbe|AceContextMenu|AceCtxRun|probe-run:'
```

The `--exec` body attaches `AceContextMenuProbe` at runtime (no scene save/relaunch):

```csharp
var td = Game.TypeLibrary.GetType("AceContextMenuProbe");
var go = Game.ActiveScene.CreateObject(true);
go.Name = "AceContextMenuProbeRun";
go.Components.Create(td, true);
```

Result: `AceContextMenuProbe: PASS (54/54 checks)`, `probe-run: RESULT OK (exit 0)`;
timing total 54.4 s, play-start 1.5 s, setup 29.3 s, wait 21.7 s
(`docs/reports/logs/context_menu_probe.log`). The probe first pins the menu (`--menu-hold`)
and switches to `ContextMenuHost` itself while `InspectCursor.IsOpen`; it spawns its own ACE
armor/gun/ammo-crate props, a plain non-ACE prop and an ACE armor platform in a lane at
z=5200, and cleans them up.

What the 54 checks cover:

1. **Predicate** — spawned ACE armor, ACE gun (100mmC), ACE ammo crate all show the menu;
   plain rigidbody prop and local player do not.
2. **Real menu build** — `Inspector.OpenContextMenu(target)` (the exact call made by the
   engine's right-click handler `Inspector.WorldMouseRightDown` → `OpenContextMenu`) builds
   the inspector popup; the ACE armor prop's root menu contains `Collisions` with
   `HasOptions`, the `layers` icon, and exactly two rows `Prop Collisions` / `World Collisions`,
   both `Checked` initially, with no tags on the prop.
3. **Submenu + real callbacks** — activating the `Collisions` row opens the submenu popup
   (popup sourced from the row). Activating `Prop Collisions` → host RPC → `nocollide_props`
   set, `nocollide_world` absent, row unchecked, World row still checked. Activating
   `World Collisions` → both tags set, both rows unchecked.
4. **Persistence** — tags remain on the prop after closing; reopening builds a fresh root
   menu with both rows unchecked derived from tags; re-enabling Prop then World clears the
   tags and restores both checks (`SetCollisions` log lines confirm each host mutation).
5. **Coverage** — ACE gun and ACE ammo crate menus each contain the Collisions submenu with
   two checked toggles.
6. **Negatives** — plain non-ACE prop's stock menu has no Collisions row; direct calls to
   the host RPC with the plain prop and the player write no tags.
7. **Rules + physics** — `Scene.PhysicsWorld.GetCollisionRule` results as above. Physical
   proof: a plain dynamic box dropped from z=5260 onto a static ACE armor platform at
   z=5200 rests at **z=5215**; after tagging only the ACE platform `nocollide_props`, the box
   falls through to **z=4726.5** in 1.2 s (gravity `0,0,-850`). This demonstrates the stock
   tags actually change collision behaviour on an ACE prop.

Also verified during recon on the same live play session:
`nocollide_props + world = Collide` (world contact kept when only prop collisions are off),
and the phrase keys resolve to the stock labels.

### Visual evidence

Real engine popup with the ACE-owned rows rendered on an ACE armor prop
("ACE Context Test Armor", 40 kg shown in the Inspector). The menu is opened through the
same `Inspector.OpenContextMenu` the right-click handler calls; the harness has no synthetic
right-click on the 3D world (see Limits). Both captures ran on a fresh warm editor (pid
314000) and ended `probe-run: RESULT OK (exit 0)` with the marker values shown below.

- `docs/reports/screenshots/context_menu_collisions_submenu.png`
  (`docs/reports/logs/context_menu_shot_submenu.log`, 131 console lines): root menu at top
  left shows `Drive / Ignite / Delete / ▸ Collisions`; the `Collisions` submenu is open with
  `Prop Collisions ✓` and `World Collisions ✓`.
  Marker: `[AceCtxShot] READY submenu rows=[Prop Collisions:checked=True, World Collisions:checked=True]`.
- `docs/reports/screenshots/context_menu_collisions_toggled.png`
  (`docs/reports/logs/context_menu_shot_toggled.log`, 104 console lines): after activating
  the real `Prop Collisions` row callback, `Prop Collisions` is unchecked and
  `World Collisions` stays checked; the host RPC log line is
  `AceContextMenu: 'ACE Context Test Armor' propCollisions=False worldCollisions=True
  (nocollide_props=True, nocollide_world=False)`.
  Marker: `[AceCtxShot] READY toggled rows=[Prop Collisions:checked=False, World Collisions:checked=True] tags: nocollide_props=True nocollide_world=False`.

The popup position is under the current mouse position (top-left in this capture); the
submenu, labels, icons, checkmarks and layout are the engine's stock menu rendering.

### Editor health check

`editor-ctl check --pid 314000` (fresh warm editor with these scripts): `OK — Code errors: 0,
script diagnostics: 0`. `probe-run` runs reported no script diagnostics in their transcripts.

## Limits / notes

- **No `[ContextMenu]` provider** — impossible from `.csx` (ref struct `ContextMenuBuilder`);
  the UI bridge depends on the current Inspector popup shape (`PopupSource == inspector`,
  first `Menu` row's `RootMenu`), the same shape the published ToolTweaks addon already
  relies on. If Sandbox changes those internals, update `AceContextMenuSystem.ExtendInspector`.
- **Ordering** — appended at the end of the root menu, not inserted at stock order 160 (no
  public insert API). Stock options for ACE props remain first.
- **Multiplayer** — host RPC, `IsProxy` guard, ACE target gate, `OwnableExtensions.HasAccess`
  check and `Network.Refresh` are implemented and mirrored on stock `SetCollisions`. Live
  two-client verification (host + client menu toggles and tag replication) was **not run**
  in this session: editor slots/memory were contended and a two-client scenario is manual.
  Single-player host path is verified. In stock Sandbox, `sandbox.ownership.checks` is off by
  default, so `HasAccess` allows non-host callers unless prop protection is enabled; with
  it enabled, host/admin/owner pass and others are silently rejected exactly like stock
  prop Collisions.
- **Localization** — English labels verified; phrase resolution is attempted from the
  running game's language via public `Game.Language`, with `GetUiPhrase` and English stock
  labels as fallbacks. Non-English language packs were not exercised.
- **No undo entry** — like stock tag toggles, toggling collisions is not an engine undo
  action; tags are ordinary networked GameObject tags (persist on the object/dupes the same
  way stock `nocollide_*` tags do).
- **Stock props / builder props** — untouched; they keep using `GameManager.BuildCollisionsMenu`.
  An ACE prop that also has a `Prop` (e.g. armor tool applied to a stock prop) keeps the
  stock submenu and is skipped by the ACE bridge to avoid duplication.
- **Screenshot run caveat** — the first screenshot attempt failed because another agent
  saved a `.csx` while play was active (`HotloadObjectIndex` / "script closure is no longer
  current"), which invalidated the running system's `FinishUpdate` listener; the menu showed
  only stock rows. `probe-run` then auto-retried with `--reopen` on a fresh editor (pid
  314000) and both screenshot runs succeeded cleanly (`RESULT OK`). The 54/54 probe run
  immediately before the failed attempt was clean as well. This is a hotload-during-play
  limitation, not a menu logic failure; the probe file's checks only pass when the script
  module is current.
- **Probe route** — tested via `--exec` runtime attach (no scene save/relaunch). The probe
  file can also be placed with `probe-run --probe AceContextMenuProbe --menu-hold` (scene
  save/relaunch), but that route was not exercised here; the probe only requires
  `SpawnMenuHost.IsOpen` (pinned) and waits/switches to Inspector mode itself.

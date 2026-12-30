# Multiplayer ACE models: placeholder boxes on clients (2026-12-30)

## Report

Steam Workshop comments on ACE (item `3857938310`), 2026-12-29/30:

- **Glebenator (4h before the screenshot):** "when I spawn ACE components (engines, gearboxes, fuel
  tanks) as the host, other players see solid grey-beige placeholder boxes instead of the actual
  3D models. Standard props and wheels render fine for them, so physics and constraints sync
  properly, it's just the custom ACE models failing to load for connected clients."
- **Ballsack Dribling (19h before):** "My friend see white cubes instead ace models on my server.
  And me too if we play on his server. Looks like asset loading trouble!"
- **Arthur [author]:** acknowledged the reports and said the update was out; the issue was still
  reported afterwards.

Repo base: `03c37f8` (stable), engine **26.12.26**, 2026-12-30.

## Root cause (reproduced in a two-client test)

S&box's CodeArchive mirrors the host's **scripts** to joining clients, so ACE scripts, components,
physics and constraints run on the client even when the host's ACE **assets** are not available.
ACE's models, materials/textures and UI stylesheets only come from the **ACE Workshop addon**
when that addon is mounted on the client. A client mounts it when the host advertises it through
the S&box `WorkshopItems` table, which the host fills from its **enabled Sandbox addons**
(`WorkshopAddons.GetEnabledAddonsAsync`). Running the open `packages/ace` project does **not**
automatically advertise the ACE Workshop item.

When ACE scripts run on a client without the ACE addon assets, every custom ACE model load fails
and S&box draws its placeholder/error geometry where the model should be. That is the
"white cubes / grey-beige placeholder boxes" report. In the engine build tested here the missing
models render as S&box's orange `ERROR` meshes; the exact placeholder mesh varies by build/path,
but all of them are the engine's missing-model fallback, not ACE models. The underlying model
files are absent or unresolved on that client:

```text
[engine/ResourceSystem] Error loading resource file "models/engines/b4small.vmdl_c" (Error: ERROR_FILEOPEN: File not found)
[engine/ResourceSystem] Error loading resource file "models/engines/linear_s.vmdl_c" (Error: ERROR_FILEOPEN: File not found)
[Generic] Error opening stylesheet: /ace/ui/ace_hud.scss (File not found)
```

### Two-client reproduction

Setup: editor host from `packages/ace`, one local client (`network_spawn_instance`), eight ACE
engines and one gearbox spawned through `AceSpawner` before the client connected. Commands and
curated logs: [`logs/multiplayer_models.log`](logs/multiplayer_models.log).

- **ACE Workshop addon enabled on the host** (`facepunch.sandbox.3857938310` `true` in
  `config/workshop-addons.json`; host advertised 39 addons including ACE):
  - Host log: `[ACE] Asset check: ACE Workshop addon mounted on host.`
  - Client log: `[ACE] Asset check: client ACE assets present.` No `ERROR_FILEOPEN` or stylesheet
    errors.
  - Client renders the actual engine models:
    [`multiplayer_models_ace_on_client.png`](screenshots/multiplayer_models_ace_on_client.png).
- **ACE Workshop addon disabled on the host** (temporarily set to `false` to reproduce the
  "ACE not enabled on host" state; restored afterwards, `cmp` against the backup matches):
  - Host advertised 38 addons, **without ACE** (verified by reading the live
    `WorkshopItems.StringTable`).
  - The client still receives the ACE scripts (`[ACE] AceWorld ready`, self-tests, physics), but
    all nine ACE model loads and `/ace/ui/ace_hud.scss` fail with `ERROR_FILEOPEN`.
  - The client's ACE objects show S&box's missing-model placeholders:
    [`multiplayer_models_ace_off_error_models.png`](screenshots/multiplayer_models_ace_off_error_models.png).
  - ACE's own menu/HUD styles are absent (unstyled HUD in the same screenshot); standard props and
    physics are unaffected.

The failure case is equivalent to hosting the GitHub project in the editor without ACE enabled in
**Sandbox > Addons**, which is easy to do while developing. A host that starts Sandbox with ACE
enabled advertises it, and clients mount it. This pass did not test a second physical machine; the
engine's host-advertised Workshop install path is what the local client exercised, and the new
client check reports if a remote client ends up without the addon.

### What the mod cannot do from `.csx`

The mod cannot enable/subscribe the ACE Workshop item or add it to the host's `WorkshopItems`
table itself: `WorkshopItems`, `WorkshopFileSystem` and `WorkshopAddons` are internal engine
types, and Breen scripts have no reflection (`GetType`/`Reflection` unavailable). The fix therefore
has to make the misconfiguration visible and actionable on both sides, and keep silent placeholder
boxes from being mistaken for broken ACE networking.

## Fix in this pass

New [`packages/ace/Assets/ace/core/AceAssetHealth.csx`](../../packages/ace/Assets/ace/core/AceAssetHealth.csx)
(`AceAssetHealth` + `AceAssetHealthSystem`):

- **Host startup check:** looks for Workshop-only model-thumbnail markers
  (`models/engines/*.vmdl_c.t.png`) that S&box mounts with the downloaded ACE Workshop addon. If
  none is present, logs the full fix and shows a HUD banner:
  *"ACE Workshop addon is not enabled on this host — Clients joining will see placeholder models
  instead of ACE models. Enable ACE in Sandbox > Addons before starting the lobby…"*.
  The markers are not present in the local project, so the check is false when hosting only the
  open project. A healthy host logs one Info line and shows no banner.
- **Client startup check:** verifies core ACE mobility/UI assets
  (`linear_s.vmdl_c`, `b4small.vmdl_c`, `fueltank_1x1x1.vmdl_c`, both ACE SCSS files). If any are
  missing, logs the missing list, shows a client HUD banner with the host/player fix, and sends a
  reliable `[Rpc.Host]` report.
- **Runtime audit:** listens for ACE entities on clients and checks their `ModelRenderer` /
  `SkinnedModelRenderer` models (`null`, invalid or `IsError`), catching partial/old installs even
  when the core files exist.
- **Host report:** receives the client RPC, logs the client name and missing list, and shows a
  host banner ("`<Name>` is missing ACE models") with the host/player fix. One report per client
  per session; no RPC spam.
- **Style-independent banner:** built with inline `Panel.Style` in the stock Sandbox HUD, not ACE's
  SCSS (which is one of the missing assets in this state). It auto-hides after 60 s; a Sandbox
  notice is the fallback if no HUD panel exists. Healthy sessions show no banner.
- **No gameplay/networking changes:** visuals, physics, constraints and ACE contracts are
  unchanged; only diagnostics/notice code was added.

Docs also updated so the requirement is explicit in [README](../../README.md) and the Workshop
page (`docs/workshop/workshop-page.md`): the host must **subscribe to ACE, enable it in
Sandbox > Addons before starting the lobby**, and every player should subscribe/enable ACE and
rejoin; hosts should not rely on the open GitHub project alone to send assets to clients.

## QA

- **Live failure case (ACE addon disabled on host):** host logged the startup warning and showed
  [`multiplayer_models_ace_off_host_warning.png`](screenshots/multiplayer_models_ace_off_host_warning.png);
  client logged the missing model/stylesheet errors, showed
  [`multiplayer_models_ace_off_client_warning.png`](screenshots/multiplayer_models_ace_off_client_warning.png),
  and reported to the host; host logged `Client 'Homer' reports missing ACE assets (...)`, showed
  [`multiplayer_models_ace_off_host_client_report.png`](screenshots/multiplayer_models_ace_off_host_client_report.png),
  and the client's ACE props rendered missing-model placeholders
  ([`multiplayer_models_ace_off_error_models.png`](screenshots/multiplayer_models_ace_off_error_models.png)).
  Curated logs: [`logs/multiplayer_models.log`](logs/multiplayer_models.log).
- **Live healthy case (ACE addon restored/enabled):** host logged `ACE Workshop addon mounted on
  host`; client logged `client ACE assets present`; no warnings and no `ERROR_FILEOPEN`; client
  rendered real engine models in
  [`multiplayer_models_ace_on_client.png`](screenshots/multiplayer_models_ace_on_client.png).
- Scene files were not modified; the temporary config flip was restored and verified byte-identical
  to its pre-test backup; the temporary Workshop-file move used for an earlier single-model
  isolation test was restored and checksum-verified.
- Offline suites (must stay green): results in "Offline checks" below.

### Offline checks

All green on 2026-12-30; full transcript in
[`logs/offline_suites_multiplayer.log`](logs/offline_suites_multiplayer.log):

- `tests/damage/run.sh`: 66,111 checks, 0 failures (EXIT=0)
- `tools/golden-compare/guns/run.sh`: 86 guns, 16 classes, PASS
- `tools/golden-compare/points/run.sh`: PASS
- `python3 tools/lua-extract/verify.py`: PASS
- `python3 tools/asset-pipeline/selftest.py --ace-root ../ArmoredCombatExtended`:
  `SELFTEST OK` (EXIT=0)

No data tables, generators, models or materials were changed in this pass.

## Honest limits / next diagnostic step

- If a host has ACE enabled, Sandbox receives the addon requirement and the client should mount it
  automatically. If a player still reports boxes in that state, the new client log now names the
  exact missing files and the host receives a banner with the reported client. Ask for those lines
  from the client's `sbox.log` (`ERROR_FILEOPEN` around `models/...vmdl_c`) and the host banner text.
- A player without ACE must subscribe to ACE in Steam Workshop (and enable it in Sandbox > Addons)
  if automatic delivery fails; the in-game banner tells them that. The host must also enable ACE in
  Sandbox > Addons before starting the lobby; otherwise the ACE files are never sent.
- Mobility model casing is generally aligned between release and the published Workshop item; a
  known `B6Huge` source-vs-Workshop case difference is separate from this failure and was not
  changed here.

## Paste-ready Workshop replies

### To Glebenator + Ballsack Dribling (multiplayer placeholder models)

> Sorry for the trouble, and thanks for the detailed reports — I reproduced this in a two-client
> test. S&box mirrors ACE's scripts to clients, but the ACE models/UI come from the ACE Workshop
> addon itself. If the host doesn't have ACE enabled in Sandbox > Addons before hosting (for
> example when hosting from the GitHub project in the editor), clients only get the scripts, so
> S&box draws its placeholder/error meshes instead of ACE's models while physics still works. The
> client log then has lines like `Error loading resource file "models/engines/...vmdl_c"
> (ERROR_FILEOPEN: File not found)` and `Error opening stylesheet: /ace/ui/ace_hud.scss`.
>
> **Fix:** subscribe to ACE (Steam Workshop), open S&box **Sandbox > Addons**, enable **ACE**, and
> host again (restart S&box after subscribing). Clients should also subscribe to ACE and enable it
> in Sandbox > Addons, then rejoin. Don't host only from the local project without ACE enabled —
> the open project's assets aren't sent to joining players.
>
> The next update also adds an in-game warning: the host gets a banner if the ACE Workshop addon
> isn't enabled, and clients get a banner + log if ACE's models are missing (and the host is told).
> If you still see boxes after updating and both sides have ACE enabled, please paste the lines
> around `ERROR_FILEOPEN` from the client's `sbox.log` here and I'll dig further. Thanks!

## Files touched

- `packages/ace/Assets/ace/core/AceAssetHealth.csx` (+ `.meta` generated by the editor)
- `docs/reports/multiplayer-models.md`, `docs/reports/logs/multiplayer_models.log`,
  `docs/reports/screenshots/multiplayer_models_*.png`
- `README.md`, `docs/workshop/workshop-page.md`, `CHANGELOG.md`
- release rebuild via `python3 tools/dev/publish/prep_release.py` (pre-existing script; no rule changes)

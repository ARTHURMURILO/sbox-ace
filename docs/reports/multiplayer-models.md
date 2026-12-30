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
(`WorkshopAddons.GetEnabledAddonsAsync`). When the host advertises ACE, S&box's client join path
(`WorkshopItems.InstallAllAsync` -> `Storage.RequestDownload` -> `WorkshopFileSystem.OpenAsync`)
downloads and mounts that Workshop item before the scene loads; **clients normally do not need to
pre-install ACE themselves**. Running the open `packages/ace` project does **not** automatically
advertise the ACE Workshop item, which is the state we reproduced.

The normal host setup is therefore: subscribe to ACE, enable it in **Sandbox > Addons before
starting the lobby** (a host that plays ACE through the Workshop addon already has it enabled),
and let S&box deliver it. If a client still lacks the addon after that, automatic
download/update/mount failed; the client needs to subscribe to/update ACE (or retry the join).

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
enabled advertises it, and clients mount it.

### Clean-client auto-delivery

The host's enabled addons are supposed to be downloaded by clients automatically; clients should
not need to pre-install ACE when the host advertises it. We tried to simulate a clean client on
this single Steam account by moving the installed ACE folder aside and removing its entries from
`appworkshop_590830.acf`, while the host was advertising ACE (39 entries, version 1798576211):

- The client attempted the host-required item and failed the join with
  `Couldn't load Workshop item 3857938310 ... DirectoryNotFoundException` followed by
  `Disconnected: Failed to download or load a required Workshop item.`
- Steam's running client still reported the old installation path even after the ACF edit, so
  S&box tried to mount a folder that was no longer there. This was an artificially corrupted
  install, **not** a genuinely fresh client; it shows that a host-advertised ACE requirement
  reaches the client's install/load path and that a broken install blocks the join rather than
  silently producing placeholder boxes. The folder and ACF were restored byte-for-byte/checksum
  verified after the test.
- A truly fresh client (never installed ACE) was therefore not exercised end-to-end here. Engine
  source (`WorkshopItems.InstallAsync` -> `Storage.RequestDownload`) is designed to download it;
  a single-machine test with one Steam account cannot represent a second clean Steam library. If
  remote clients still see boxes while the host has ACE enabled and advertised, the new client log
  and host report will identify whether the item/update failed to mount or the client has stale
  files.

### What the mod cannot do from `.csx`

The mod cannot enable/subscribe the ACE Workshop item or add it to the host's `WorkshopItems`
table itself: `WorkshopItems`, `WorkshopFileSystem` and `WorkshopAddons` are internal engine
types, and Breen scripts have no reflection (`GetType`/`Reflection` unavailable). The per-join
asset delivery is owned by the engine; the mod's code fix can only make a missing host-advertised
addon/asset state visible and actionable, and keep silent placeholder boxes from being mistaken
for broken ACE networking.

## Fix in this pass

New [`packages/ace/Assets/ace/core/AceAssetHealth.csx`](../../packages/ace/Assets/ace/core/AceAssetHealth.csx)
(`AceAssetHealth` + `AceAssetHealthSystem`):

- **Host startup check:** looks for Workshop-only model-thumbnail markers
  (`models/engines/*.vmdl_c.t.png`) that S&box mounts with the downloaded ACE Workshop addon. If
  none is present, logs the full fix and shows a compact stock Sandbox notice:
  *"ACE addon not enabled — clients will see placeholder models. Enable ACE in Sandbox > Addons
  before hosting."*
  The markers are not present in the local project, so the check is false when hosting only the
  open project. A healthy host logs one Info line and shows no notice.
- **Client startup check:** verifies core ACE mobility/UI assets
  (`linear_s.vmdl_c`, `b4small.vmdl_c`, `fueltank_1x1x1.vmdl_c`, both ACE SCSS files). If any are
  missing, logs the missing list, shows a compact client notice
  (*"ACE models missing — ask the host to enable ACE in Sandbox > Addons, then rejoin."*), and
  sends a reliable `[Rpc.Host]` report.
- **Runtime audit:** listens for ACE entities on clients and checks their `ModelRenderer` /
  `SkinnedModelRenderer` models (`null`, invalid or `IsError`), catching partial/old installs even
  when the core files exist. The audit does not use `AceWorld.IsValid` (Breen rejects that member
  on `AceWorld`; caught and removed during retest).
- **Host report:** receives the client RPC, logs the client name and missing list, and shows a
  compact host notice ("`<Name>` is missing ACE models. Enable ACE in Sandbox > Addons before
  hosting."). One report per client per session; no RPC spam.
- **Compact stock notices, not a large banner:** uses Sandbox's built-in `Notices` panel, shifted
  down by setting `margin-top: 70px` so the notice sits below the HUD clock where it is fully
  readable and does not cover the play area. Notices auto-dismiss after 30 s; the detailed fix
  instructions stay in the log. ACE's SCSS is not used (it can itself be missing). Healthy
  sessions show no notices.
- **No gameplay/networking changes:** visuals, physics, constraints and ACE contracts are
  unchanged; only diagnostics/notice code was added.

Docs also updated so the requirement is explicit in [README](../../README.md) and the Workshop
page (`docs/workshop/workshop-page.md`): the host must **subscribe to ACE and enable it in
Sandbox > Addons before starting the lobby**; S&box then installs/mounts the addon for joining
clients, so clients normally do not need to pre-install it. Subscribing/enabling/updating ACE on
the client is the fallback if automatic delivery fails. Hosts should not rely on the open GitHub
project alone to send assets to clients.

## QA

- **Live failure case (ACE addon disabled on host, final compact-notice build):** host logged the
  startup warning and showed the compact notice
  [`multiplayer_models_ace_off_host_warning.png`](screenshots/multiplayer_models_ace_off_host_warning.png);
  client logged the missing model/stylesheet errors, showed the compact client notice
  [`multiplayer_models_ace_off_client_warning.png`](screenshots/multiplayer_models_ace_off_client_warning.png),
  and reported to the host; host logged `Client 'Smithers' reports missing ACE assets (...)`, showed
  the compact host report notice
  [`multiplayer_models_ace_off_host_client_report.png`](screenshots/multiplayer_models_ace_off_host_client_report.png);
  the client's ACE props rendered missing-model placeholders in the isolation run
  ([`multiplayer_models_ace_off_error_models.png`](screenshots/multiplayer_models_ace_off_error_models.png)).
  Curated logs: [`logs/multiplayer_models.log`](logs/multiplayer_models.log).
  The stock notices sit below the HUD clock (set via `margin-top: 70px` on the Sandbox `Notices`
  panel), auto-dismiss after 30 s and are far smaller than the earlier 60%-width banner.
- **Breen audit fix found during live QA:** the first client retest produced
  `AceAssetHealthSystem.ACE asset health: GetMember 'IsValid' is unavailable on AceWorld` when the
  new runtime audit ran; the `AceWorld.IsValid` guard was removed and the client/host were re-run.
  The final client log contains no `AceAssetHealthSystem`/Breen errors.
- **Live healthy case (ACE addon restored/enabled, final code):** host logged `ACE Workshop addon
  mounted on host`; client logged `client ACE assets present`; no notices, no `ERROR_FILEOPEN`, no
  Breen errors; client rendered the real engine models in
  [`multiplayer_models_ace_on_client.png`](screenshots/multiplayer_models_ace_on_client.png).
- **Clean-client auto-delivery probe:** the local ACE Workshop folder/ACF were moved aside while
  the host advertised ACE; the client attempted the required item and failed the join with
  `DirectoryNotFoundException` / "Failed to download or load a required Workshop item" (Steam still
  reported the old install path). Everything was restored: ACE folder (394 `vmdl_c`, checksum-
  verified `b4small.vmdl_c`) and `appworkshop_590830.acf` byte-identical to the backup. This was an
  artificially broken install, not a fresh-client test; see "Clean-client auto-delivery".
- Scene files were not modified; the temporary config flip was restored and `cmp`-verified
  byte-identical to its pre-test backup.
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

- **The host is the key side.** If the host has ACE enabled in Sandbox > Addons (any normal host
  playing ACE through the Workshop addon), S&box advertises it and clients should download/mount
  it automatically; clients do not need to pre-install ACE. The failure we reproduced is a host
  running the local editor project without ACE enabled/advertised. The mod cannot change that host
  setting from `.csx`; the new host notice tells the host exactly what to enable.
- **If the host already had ACE enabled** and clients still see boxes, automatic delivery/update or
  a stale client install is the remaining suspect. The new client log names the exact missing files
  (`ERROR_FILEOPEN` around `models/...vmdl_c`) and the host gets a compact notice naming the client; ask for
  those lines and the client's ACE version / install state. A truly clean second Steam library was
  not available in this pass to test fresh auto-download end-to-end.
- Clients can manually subscribe to ACE and enable it in Sandbox > Addons, then rejoin, if
  automatic delivery fails; the compact in-game notice and log say that. That is a fallback, not the
  expected normal setup.
- Mobility model casing is generally aligned between release and the published Workshop item; a
  known `B6Huge` source-vs-Workshop case difference is separate from this failure and was not
  changed here.

## Paste-ready Workshop replies

### To Glebenator + Ballsack Dribling (multiplayer placeholder models)

> Sorry for the trouble, and thanks for the detailed reports — I reproduced this in a two-client
> test. S&box mirrors ACE's **scripts** to clients, but the ACE models and UI stylesheets come from
> the ACE Workshop addon. When a host runs the local project without **ACE enabled in Sandbox >
> Addons** (or before clients have received the addon), clients only get the scripts and S&box
> draws placeholder/error meshes instead of ACE models while physics still works. The client log
> then has lines like `Error loading resource file "models/engines/...vmdl_c" (ERROR_FILEOPEN: File
> not found)` and `Error opening stylesheet: /ace/ui/ace_hud.scss`.
>
> **Host fix:** subscribe to ACE on the Steam Workshop, open **Sandbox > Addons**, tick **ACE**,
> and start the lobby again (restart S&box after subscribing if it wasn't listed). S&box then
> advertises ACE and installs/mounts it for joining clients automatically — players normally
> **don't** need to pre-install it. Don't host only from the local project without ACE enabled;
> the open project's assets aren't sent to clients. If a client still sees boxes after the host
> has ACE enabled, have them subscribe to/update ACE, enable it in Sandbox > Addons, and rejoin.
>
> The next update adds a compact in-game notice: the host gets one if ACE isn't
> enabled/advertised, clients get one plus a log if ACE's models are missing, and the host is told
> which client is affected. If you still see boxes after that with ACE enabled on the host, please paste the lines
> around `ERROR_FILEOPEN` from the client's `sbox.log` here and I'll dig further. Thanks!

## Files touched

- `packages/ace/Assets/ace/core/AceAssetHealth.csx` (+ `.meta` generated by the editor)
- `docs/reports/multiplayer-models.md`, `docs/reports/logs/multiplayer_models.log`,
  `docs/reports/screenshots/multiplayer_models_*.png`
- `README.md`, `docs/workshop/workshop-page.md`, `CHANGELOG.md`
- release rebuild via `python3 tools/dev/publish/prep_release.py` (pre-existing script; no rule changes)

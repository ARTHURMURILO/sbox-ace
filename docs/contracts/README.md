# Frozen contracts

These are the Lead-owned, source-controlled interfaces the rest of the team builds against. They
are seeded from the owners' drafts and runtime evidence in [docs/dev-loop.md](../dev-loop.md) and
the ACE self-test.

| Contract | File | Status |
|---|---|---|
| ACE core (AceWorld, AceEntity, logging, tags, tool helpers, extension seams) | [core.md](core.md) | **Frozen v1.1 — 2026-12-15.** Verified by the live `AceSelfTest` pass; v1.1 adds AD3 persistence evidence. |
| ACE contraption graph (CFW port: parts, edges, connected components, baseplate/mass/bullet filter, callbacks, physical-parent lookups) | [contraption.md](contraption.md) | **Frozen v1.0 — 2026-12-15.** Verified by the live `AceContraptionSelfTest` PASS in ACE. Frozen from Core's `packages/ace/Assets/ace/core/contraption/CONTRACTS.md` v0.2. |

The frozen file in this directory is authoritative; the draft `CONTRACTS.md` next to the contraption
code is kept as the author's working notes and may lag behind.

## Change process

- Proposed changes go to the Lead; after freeze, cross-workstream changes require a migration
  note in the contract and a heads-up to all owners.
- The executable test recipes stay with the code (e.g. `AceSelfTest`); contracts state what must
  remain true.
- Script-runtime limits (compiler subset and hot-reload caveats) are kept current in
  [../dev-loop.md](../dev-loop.md). They are platform facts, not contracts.
- The verified core session was S&box build 26.12.15a; re-verify at milestone boundaries and after
  engine updates.

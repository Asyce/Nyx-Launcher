# HoYoLAB HSR Anomaly Arbitration, December 2 2026

## Source and scopes

The authorized Europe role supplied populated official records through the read-only
`GET /event/game_record/hkrpg/api/challenge_peak` endpoint on
`sg-act-public-api.hoyolab.com`. The official page's
[`r_pc_hsr_arbitration_2b2b6a69.js`](https://act.hoyolab.com/app/community-game-records-sea/rpg/r_pc_hsr_arbitration_2b2b6a69.js)
was 51,350 bytes, SHA-256
`aa6a7b00c549a353cb5a3add8ba3020c48d225dc31073e889e969a7d56db2b44`.

| schedule_type | Snapshot field | Qualified meaning and bound |
| --- | --- | --- |
| 1 | overview | One overview record when captured |
| 2 | bossClearances | Up to five latest King in Check clearances |
| 3 | recentPeriods | Up to three recent Arbitration periods |

These are not current/previous pairs or lifetime totals. The official SPA can reuse
stale data after a route-parameter change; qualification used the matching network
request after a full navigation. The three live scopes returned 1/1/3 records.

The embedded reader verifies the selected role before and after the capture and
checks each response's role binding. It validates complete responses, bounds
transport and result sizes, and aborts on timeout, cancellation, redirects, unknown
fields, duplicates or partial data. No partial observation replaces a saved copy.
Empty/unavailable templates are not yet qualified and are rejected.

## Data semantics

- Multiple boss clearances may share a period. Their opaque record keys distinguish
  clearances; overview/history use unique period IDs. Keys stay in the protected,
  encrypted account payload and never appear in UI, diagnostics or public fixtures.
- Populated boss records can have `maze_id=0`; preserve that sentinel. Nonzero
  record IDs must match their boss metadata. Knight clear IDs refer to Knight metadata.
- Boss-only records have no Knight rows. A fast Knight clear may have no team and
  a null time; it remains a completed fast clear, not a fabricated battle.
- Recent-period best-record summaries can be null. Overview/boss summaries remain
  required. An absent summary is displayed as unavailable, never as zero totals.
- Summary and record counters are independent source values. Do not derive or
  validate invented equations between their battle or star totals.
- Retain supplied dates, version, status, teams, return-assist flags, boss mode,
  medals, buffs and clear details. Dates are server times. Captured period status
  does not assert that a period is still active today.
- Validate then discard artwork URLs and source nickname/level metadata. Render
  text through normal escaping; no source HTML executes.

## Consent, compatibility and deletion

Arbitration is an independent HSR-only capability. Its consent defaults off,
including migration. Existing Endgame consent still covers Forgotten Hall, Pure
Fiction and Apocalyptic Shadow independently. Refresh uses the existing serialized
publisher session, account/role/generation guards and post-capture sync path.

Game bundle schema 3 adds `arbitration` consent, observation, payload and tombstones.
Schema 2 remains readable with its original eight-capability field set and
64-tombstone bound; migration adds no consent or data. Unknown future schemas cannot
overwrite local state. The browser reads both schemas without modifying old copies.
The encrypted wire, recovery-code derivation, game-specific authenticated data and
opaque server storage are unchanged. Frozen legacy and schema-3 vectors verify
.NET/WebCrypto interoperability.

Protected sync state schema 6 adds the known Arbitration observation to pending
role deletions. Versions 1–5 remain readable without rewriting on read; missing
cutoffs remain unknown. Both local and remote deletion paths reject a newer or
previously unknown Arbitration observation. Queue identity, clone, serialization,
timestamp ordering and game scope include the new cutoff. Older launchers reject
unknown newer state rather than discard it.

## Acceptance boundary

The exact embedded script completed against the official prepared session, and
the web receiver accepted that normalized live snapshot in memory. Only sanitized
counts and structural evidence were retained. Synthetic fixtures cover zero maze
IDs, absent historical summaries, multiple clearances, fast clears, field bounds,
identity changes, cancellation, migration, deletion and encryption.

Browser qualification is not native storage or upload acceptance. Deploy the
compatible receiver first, then verify the packaged candidate's consent, capture,
encrypted upload and My HoYo rendering with preserved ordinary profile state
before publishing a launcher release that enables this feature.

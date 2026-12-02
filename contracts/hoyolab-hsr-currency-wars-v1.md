# HoYoLAB HSR Currency Wars, December 2 2026

## Qualified source

The authorized official Europe session supplied ten populated stage-clear records
through `GET /event/game_record/hkrpg/api/grid_fight` on
`sg-act-public-api.hoyolab.com`. HoYoLAB explicitly limits this history to the ten
most recent challenges. The complete response contains `grid_fight_brief` and
`grid_fight_archive_list`, without pagination or a lifetime-history guarantee.

The official shared module
[`hsr_currency_war~r_pc_hsr_index_abca04d9.js`](https://act.hoyolab.com/app/community-game-records-sea/rpg/hsr_currency_war~r_pc_hsr_index_abca04d9.js)
was 155,631 bytes, SHA-256
`b53ab6046e406e797a7a41917c13da7c43d845ce6e15c8b4c150b128eb858764`.
The exact embedded reader returned ten complete records, 60,421 normalized bytes.
Public fixtures contain only fabricated identities and records.

The response does not repeat the account identity. Bind the exact request to the
selected role/server, verify publisher role ownership before and after the read,
and retain native slot, generation, cancellation and serialized-session guards.
Nested `role_id` values identify lineup entities, not account owners. No gameplay,
external user mutation, secret extraction or new login is needed for this read.

## Complete data and limits

Preserve the summary, division and past seasons plus every supplied record's
mode, rank, time label, Unix seconds, HP, currency/value, division, front/back
rosters, positions, mode quality, stars, trial/upgrade/projection flags, equipment,
portals, augments, traits, damage and spotlights. Source artwork/wiki URLs are
validated as bounded strings and discarded. No stored source URL is executed.

Damage is an exact nonnegative fixed-decimal **string**, never a floating-point
number. Counters and IDs remain canonical digit strings. Four equipped items and
repeated equipment IDs are legitimate. NPCs may have avatar ID/stars/quality zero;
normal characters require positive avatar IDs. A spotlight may name an entity
absent from the final roster. Empty equipment names/categories are preserved.
Damage sources must reference the supplied roster or traits; roster IDs/positions
and damage identities must be unique. Summary counters have no invented equations.

Source time labels and Unix seconds are preserved separately: the observed label
was one hour ahead of UTC. The viewer formats Unix seconds locally and labels the
original source text separately. Recognized color tags become text; React escapes
all other markup. Exact damage totals are rendered without numerical conversion.

Bounds are 10 records, 32 front/back roles or equipped items per role, 128 traits,
256 damage rows, 32 portals/augments/spotlights and 128 past seasons. These are
implementation resource limits, not claims about game rules. Requests are bounded
to 8 MiB each / 24 MiB overall, results to 3 MiB and capture to 45 seconds. Empty,
locked, unplayed, malformed, redirected, timed-out, unknown or over-bound data
cannot replace a previous complete copy. No successful truncation is allowed.

## Independent consent and compatibility

`currencyWars` is an independent, default-off HSR capability. It does not enable
the unqualified account-currency capability, Arbitration or other endgame modes.
Game bundle schema 4 adds its consent, observation, payload and tombstones.
Schemas 2 and 3 retain their original field sets and 64/72 tombstone limits;
migration adds no consent, timestamp or data. Schema 4 permits 80 capability
tombstones. Other games cannot carry this capability. Unknown future schemas
cannot overwrite saved state.

Protected sync state schema 7 adds `knownCurrencyWarsAt` to pending role deletions.
Versions 1–6 remain readable without rewriting on read; missing cutoffs remain
unknown. Both local and remote deletion paths reject unseen/newer observations.
Queue identity, cloning, serialization and timestamp ordering include the cutoff.
Role deletion compares the newest Currency Wars observation too. Equal-time
different content conflicts, and capability deletion preserves other snapshots.

Encrypted transport, recovery derivation and the opaque server remain unchanged.
Frozen earlier vectors are untouched; four schema-4 vectors are independently
encrypted using WebCrypto and pinned byte-for-byte in both repositories. The new
Currency Wars vector includes HTML-safe JSON escaping matching the existing .NET
writer. It also covers decimals larger than JavaScript's safe integer precision.

## Acceptance boundary

Browser source qualification and synthetic capture/storage/deletion/crypto/view
tests are separate from native and production acceptance. Deploy the compatible
schema-2/3/4 viewer first, then verify native opt-in/capture, encrypted manual save,
production display, automatic-save advancement and persistence under preserved
profiles. Public release and installed-update proof remain subsequent gates.
Divergent Universe, other modes and full inventories remain separate work.

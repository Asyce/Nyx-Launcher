# HoYoLAB HSR Divergent Universe, December 2 2026

## Qualified source and complete observation windows

Use the existing selected-role session and
`GET https://sg-act-public-api.hoyolab.com/event/game_record/hkrpg/api/rogue_tourn`
with exactly `role_id`, `server` and `need_detail=true`. Overview responses do not
qualify. Verify role ownership before and after the signed read. The response's
`role` includes server, nickname and level but no role ID; it cannot replace the
request binding or native slot, generation, cancellation and ownership guards.

The official ordinary page explicitly limits its records to the latest three
clearances in the past three months. Each current/previous Cyclical Extrapolation
period has its own latest-three limit. Preserve all three windows, period IDs,
names, effects and attempts separately. The ordinary `weekly_challenge_counts`
was zero despite a populated ordinary record, so attempts are never equated with
record count. No cursor or continuation is supplied. This is not lifetime history.

The official route is `/hsr/universe_season`, with `type=daily` or `type=week`.
Reload after changing type: the official SPA can briefly retain the previous
ordinary detail under a weekly heading. Both weekly tabs were independently
confirmed as No data after reload. The qualified full response contains one
ordinary record, zero current-week and zero previous-week records. An empty weekly
window is not a lifetime zero or proof that the mode is unsupported.

The exact embedded reader completed against the authorized Europe session with
one record, 9,426 normalized bytes, four characters, seven groups / 52 blessings,
23 curios, one weighted curio, six equations, a mask and 15 route waypoints. No raw
account response or recovery material is persisted in source or audit evidence.
The contract fixture contains fabricated roles and records, including a synthetic
populated weekly record exercising the same shared official record component.

Public source modules at `https://act.hoyolab.com/app/community-game-records-sea/rpg/`:

- `r_pc_hsr_universe_season_8b003efa.js`: 61,092 bytes, SHA-256 `5bde9c8e82f1caf4546028ad69a7c6b13075d64c9bfab637054aab153bee1303`.
- `r_m_hsr_rogue_nous~r_pc_hsr_locust~r_pc_hsr_rogue~r_pc_hsr_universe_season_808f8a06.js`: 16,567 bytes, SHA-256 `8ae7b95cadcc175b163cf5c3253d7d3b8f694565bc65a37bfdcd8de2622a03e0`.

## Detail, safeguards and qualification limits

Preserve summary counters, past seasons, ordinary/weekly briefs, full teams and
trial state, difficulty/mode, path totals, every blessing and upgrade flag,
curios, weighted curios, equations, mask and all waypoint modifiers. Time is a
server-supplied calendar label without an established UTC offset; preserve and
label it as source time. Artwork URLs are bounded then discarded, never executed
or stored in the normalized snapshot. Source text is rendered escaped.

Unknown fields, malformed types, duplicate identities, incomplete blessing
groups, more than three records in any window, transport limits, role changes or
cancellation fail the complete capture and retain the prior copy. A response with
all three windows empty is not qualified by this populated-account pass and is
rejected. Legacy non-null `common_info` and nonempty `titan_bless_list` variants
remain unqualified; none of those fields is silently discarded. Other Simulated
Universe, Swarm Disaster, Gold and Gears and Unknowable Domain modes are separate.

Resource limits are 45 seconds, 8 MiB per response, 24 MiB overall and 3 MiB output.
Collection limits are eight characters, 32 blessing paths, 512 blessings per path,
256 curios per kind, 128 equations, 128 waypoints/modifiers, 128 past seasons and
128 weekly effects. These are implementation bounds, not statements of game rules.

## Independent consent and compatibility

Game bundle schema 5 adds the independent, default-off `divergentUniverse`
consent, observation and `hsrDivergentUniverse` payload. Schemas 2/3/4 retain
their original exact fields and capability-tombstone limits of 64/72/80;
schema 5 permits 88. Migration never enables consent or creates observations.
Only HSR can carry this capability. Missing/invalid details retain the prior copy.
Other modes keep independent consent, data and capability-deletion barriers.

Protected sync-state schema 8 adds `knownDivergentUniverseAt`. Versions 1–7
remain readable without rewriting on read; missing cutoffs remain unknown.
Both local and remote pending-deletion retries protect newer/unseen captures.
Queue identity, cloning and timestamp ordering include the new cutoff. Role
deletion compares the newest Divergent Universe observation; equal-time
different content conflicts. Older deletions cannot erase newer captures.

Five new schema-5 vectors cover HSR, Genshin, Arbitration, Currency Wars and
Divergent Universe. They are independently encrypted with WebCrypto and pinned
identically in both repositories. Earlier ciphertext fixtures remain untouched.
Recovery derivation, encryption format and the opaque server are unchanged.

## Remaining acceptance

The guarded reader, versioned storage, migration, deletion cutoffs, encrypted
vectors and browser view have focused test coverage. Full validation, native
capture and actual manual/automatic production sync remain release gates.
Deploy the compatible receiver before launcher acceptance. Do not equate this
slice with completion of the full R4–R6 backlog.

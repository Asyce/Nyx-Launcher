# Provenance

Pinned on 2026-08-03 for this branch-only test build.
Stardb public key maps last refreshed on 2026-12-02; later sections record other pin updates.

The user attested that Stardb's owner directly permitted Pengo/Nyx to reuse the
public Stardb key maps and extractor behavior. The two maps came from Stardb
v2.26.0 commit `76dc3ae06443ae46785b7542453becee18c1029b`:

| Map | Source path | Entries | Upstream raw SHA-256 | Canonical JSON SHA-256 |
| --- | --- | ---: | --- | --- |
| GI | `keys/gi.json` | 10 | `e0e1fcbfb6aa5d727367a60574b7688a4da14abe12c5a3bdad3a7fc87c694d18` | `37ccd359c35b0f990032e7941ed140914a322b935706a1c66d252b27dd74f3c3` |
| HSR | `keys/hsr.json` | 32 | `4e5efc2209448911ea1857bf861b72202c2aeacb508d15b8007b942e8be2810a` | `b75059a6576b41da02bce85caba5a32db4cab7c6be5b72c0dcf4f88d5f4fbeed` |

`apply_patch` changed only JSON line endings. Tests hash the sorted canonical
JSON, so any changed, missing, or extra key fails. The raw hashes above identify
the exact upstream files.

The December v2.26.0 refresh adds exactly two HSR entries and preserves all
30 v2.21.0 entries byte-for-byte; GI upstream bytes remain unchanged. A
regression removes those two IDs and checks the previous canonical hash,
then retains the earlier v2.20.0 preservation check. Every added value has
canonical standard base64 encoding and a 4096-byte decoded length. These are
public upstream protocol assets covered by the existing owner permission,
not player credentials. This establishes static key-map compatibility, not
live HSR 4.7 achievement or gear capture compatibility. No parser or capture
behavior is qualified by this data refresh.

Pinned parser forks are vendored in this folder so their release behavior can
be audited without relying on a moving Git checkout:

- `vendor/auto-artifactarium`: commit `04421c4f8a7ed7e7b65bb5e6e59231d4e98405cf`
- `vendor/auto-reliquary`: commit `bc23b48cb3b1b994a5d4405cefea42eb0e1d3735`
- `vendor/mhy-kcp`: commit `1acf4ba5938ff91f7f2d2a31e16bf1f8d2db9c8f`

Pengo's fork patches remove captured-field printing and all packet,
plaintext/ciphertext, and session-seed tracing. Parser logging is compile-time
disabled in release builds. Each vendor folder records its exact changes.

Artifactarium embeds two upstream static game-protocol RSA private-key files to
decode an encrypted dispatch field. They are public assets from the pinned MIT
source, not a Pengo user secret and not a player's login credential. The
retained LF-normalized PEM source hashes are:

| File | PEM bytes | PEM SHA-256 | Decoded PKCS#1 DER SHA-256 |
| --- | ---: | --- | --- |
| `private_key_4.pem` | 1,678 | `c43fafade9dbc63440339fab24fa19d5ae78bc69e60d66ee956d951d6ff6392f` | `e27f729e1944a7550b51d27b3c3bf4b680209cb982413d3245d56df2ae7f0602` |
| `private_key_5.pem` | 1,678 | `6a3fbd53387f9d13230f8558e40df18ad3a8fc11fc23da83a202eedc3bd70ce3` | `b4ab7873b89540628de48a250747d0746f3c76e64a17b77dad221578a60fd996` |

On a Windows checkout Git may render the same PEM text as 1,704 CRLF bytes.
Tests normalize line endings before checking the retained source hashes.

Packet capture starts from `emmachase/pktmon` commit
`33d1c0c421ed8610540bae3e34da3c1182cf28a2` and its crates.io `pktmon` 0.6.2
archive SHA-256
`138ba8229225b0334707e461dee957b8bbb0ca61c9be21d773991443e4364a08`. Pengo
vendors its Windows
11 realtime files, loads its DLL only from verified System32, bounds callback
descriptors, and removes the legacy ETL backend, fallback, and competing raw
console shutdown hook. See
`vendor/pktmon-realtime/PATCHES.md` and its retained `LICENSE`.

The final PE still imports `LoadLibraryA` through windows 0.48's internal
projection delay-loader. No Pengo or vendored capture/parser source calls it.
The PktMon loader itself uses only the absolute, verified System32 path and
`LoadLibraryExW`. Before any other startup work, the executable applies
`SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32)`. A non-elevated test
proves both `PktMonApi.dll` and `dbghelp.dll` ignore fake sibling files beside
the test executable.

The release build also uses Rust's static MSVC runtime and linker
`/DEPENDENTLOADFLAG:0x800`. The PE verifier requires no VCRUNTIME/UCRT DLL
imports, reads `IMAGE_LOAD_CONFIG_DIRECTORY64.DependentLoadFlags` directly,
and runs a copied release executable beside invalid `VCRUNTIME140.dll` and
`bcryptprimitives.dll` decoys. This protects dependencies loaded before
`main`; `bcryptprimitives.dll` remains a direct System32-only import.

The embedded released catalogs are built from Nyx's local database and pinned
by tests:

| Catalog | IDs | LF-normalized raw SHA-256 |
| --- | ---: | --- |
| GI | 1,909 | `46eb8d2709a012594944625bea0bc0b76db31c223b4c104296b28b4003059a33` |
| HSR | 1,993 | `a0885b0b6c2c8a8b94988cdf893f64f3c123da97956d61a3d9d10dcb4204883f` |

The build accepts only the repository's exact reviewed JSON bytes after the
single Windows-safe conversion from CRLF to LF. A bare carriage return,
changed field, changed ID, missing row, duplicate ID, or extra row still fails
the build. This avoids a false hash failure when Git checks out the same files
with Windows line endings.

## Optimizer manual-import schema pins

Pengo adapted only the manual-import schema shapes accepted by these pinned
consumers. No optimizer code was copied or adapted.

| Consumer | Reviewed commit | Test-only contract fixture | Fixture SHA-256 |
| --- | --- | --- | --- |
| HSR Optimizer / Fribbels | `99790f5514159655eb9865de612c7cdec01ae097` | `contracts/gear-export-hsr-fribbels-v4.fixture.json` | `8b22587549c236134d6f3acba9b96b11ca000ad7273bdc1053cc903ec96ad9dc` |
| Genshin Optimizer | `984d82cda1e37a3a634ab14d2059b6ad91b90a4a` | `contracts/gear-export-genshin-good-v3.fixture.json` | `3f91ecb188798db18de8e782ce88360a4f37864d37c55285957a91af8f8d1f64` |

Both fixtures are synthetic, identity-free, and used only for contract tests.
Local pinned-consumer acceptance passed at the exact commits above:

- HSR: a one-test Vitest wrapper instantiated
  `KelzFormatParser(ReliquaryArchiverConfig)` over the exact fixture: 1/1
  passed.
- Genshin: a one-test Vitest wrapper called `parseGOODImport` with
  `ArtCharDatabase` and `SandboxStorage` over the exact fixture: 1/1 passed.

At exact pin `984d82c`, the parser accepts missing optional `initialValue` and
preserves it absent. This is a fixture/parser observation, not a
packet-semantics claim.

These checks do not claim that the launcher implements gear export or that a
gear-export feature has been released.

## Npcap fallback review pin

Pengo does not bundle or install Npcap. The private GI/HSR capture path accepts
the user's installed Npcap only when all of these reviewed values match exactly:

- `Npcap version 1.88, based on libpcap version 1.10.6 (64-bit time_t)`
- `wpcap.dll`: `D1CA7FCF9128D02A75EAF29CE9A9D85C5697377460F92420D976DA187521CF39`
- `Packet.dll`: `2793CE72F0E04D5885AAEE1273A7373441D01934B2CFF3886B031C13CA826345`
- `npcap.sys`: `13D598E277E9C7BF43688D7087EF9B944E8036561A1E7169D31D9EC1D38F9A01`
- settings: `AdminOnly=0`, `WinPcapCompatible=1`, `LoopbackSupport=1`,
  `DltNull=1`, and `Dot11Support=0`
- service: running, System-start (`Start=1`), with exact image path
  `\SystemRoot\system32\DRIVERS\npcap.sys`

The reviewed files had valid Microsoft WHCP (`npcap.sys`) and Nmap Software LLC
(`wpcap.dll` and `Packet.dll`) signatures when pinned. Runtime SHA-256 checks
bind the accepted files to that review. No Npcap source or binary is copied into
this repository. The game enum selects one of two compiled filters only:
`udp and (port 22101 or port 22102)` for GI and
`udp and (port 23301 or port 23302)` for HSR.

## Genshin 7.0 offline artifact map

At the audited pin, Dimbreath/animegamedata2 has no repository license. On
2026-08-27 the user confirmed the necessary rightsholder approval for this
exact HoYo data use. That approval is limited to generating this
Pengo-generated offline mapping; it is not a public code license. The
generator copies no upstream code, uses only Python's standard library,
requires explicit local source roots, and never fetches at build time or
runtime.

The approved raw source is
[`Dimbreath/animegamedata2`](https://gitlab.com/Dimbreath/animegamedata2/-/tree/26df1dfbdf05a82bbb1d97506859f3e1c40718d8)
at commit `26df1dfbdf05a82bbb1d97506859f3e1c40718d8`:

| Source path | Rows | SHA-256 |
| --- | ---: | --- |
| `ExcelBinOutput/ReliquaryExcelConfigData.json` | 4,352 | `1b0ea4e5642f183d579e1f2701359a5e5afebfc886f7379d0f6ddf3dc7d9b4e5` |
| `ExcelBinOutput/ReliquaryMainPropExcelConfigData.json` | 66 | `c7c9ea5520fd090a090c0c7a12e750ac85fd80985a687194a30b9aa254d5c60b` |
| `ExcelBinOutput/ReliquaryAffixExcelConfigData.json` | 350 | `0e1f1461d86597b3126b4f9ed61ee8975a7839e47111060458e51ae1b756bc39` |

The validation source is
[`frzyc/genshin-optimizer`](https://github.com/frzyc/genshin-optimizer/tree/984d82cda1e37a3a634ab14d2059b6ad91b90a4a)
at commit `984d82cda1e37a3a634ab14d2059b6ad91b90a4a`:

| Source path | SHA-256 |
| --- | --- |
| `libs/gi/dm/src/mapping/artifact.ts` | `0619c7e58d77d04c5f3da37649f4bb860dbe6d9d2c18aeec016ee6ca16facda3` |
| `libs/gi/consts/src/artifact.ts` | `704ea84c1555e999ad6057e822e29922c58cfbc0cd7d8c52a616af9d5fc35781` |
| `libs/gi/dm/src/dm/character/AvatarExcelConfigData_idmap_gen.json` | `1c8f30d9aa78c0ad8afcd3f27bb3c0cecb6e26409174c6238a476d15a7b3c12e` |
| `libs/gi/consts/src/character.ts` | `1594571fb4a96c184f99e0f424313ff2c1ea8c749abd50a1b38f1dfde2962fdc` |

Hashes are over UTF-8 bytes after one Windows-safe CRLF-to-LF conversion.
Bare carriage returns are rejected. The generated map contains 3,520 item
rows, a 625-ID low-rarity allowlist, 56 main-property rows, 198
active/unactivated affix rows, and 124 character IDs covering 119 character
keys. All 29 referenced main-property depots and all 12 referenced
append-property depots are covered.

The 4,352 raw item rows have exactly these exclusions: 625 one- and two-star
rows, 175 rows from unsupported sets `15000`, `15004`, and `15012`, 32 rows
with no set ID, and zero unexplained rows. Percent properties are converted to
the GOOD percentage scale. Affix rows carry only their mapped `key` and
`value`; no `initialValue` is invented for unactivated or active rows.

The canonical contract is 613,555 UTF-8 bytes with SHA-256
`377e333336e6a94d01785612533c4241a83e49e1d414efe283e1458fefe78b1b`. Its
offline check covers canonical bytes, pins, counts, sorted IDs, depot
coverage, exclusions, and synthetic lookups including item `31533`, main
property `13007`, affixes `501022`, `501201`, `501241`, `501221`, character
`10000061`, and rejection of affix `401021` when used with depot `501`.

This mapping is checked-in static data only. It is not embedded in the helper
or package and does not enable gear export. It contains no user export,
account or game file, capture, packet, log, token, key, or network behavior.
Any later public packaging requires a separate permission and notice review.

## HSR 4.5 synthetic command-body qualification

This is the initial September 22 qualification. The October 13 subsection
below supersedes its command IDs and field mapping for the test-only reader.

`src/gear_observer/hsr_wire.rs` is reachable only through the existing
`cfg(test)` gear observer. It accepts a command ID and borrowed protobuf body,
not packets or ciphertext. Its wire shapes are adapted from MIT-licensed
IceDynamix/reliquary 23 at commit
`d5cf3b7e7e66470d2d8efff6676aa18762b21d3b`. The immutable raw source SHA-256
values were checked on 2026-08-31:

| Source path | SHA-256 |
| --- | --- |
| `src/network/command/proto/GetBagScRsp.rs` | `77f9c854a0d7253c33bfae5655a947d75f88588a3c2b6bd34ef235e2b08dde9f` |
| `src/network/command/proto/Relic.rs` | `a93111b0d82acddfdfd3f0ac5eae1e7edbc36d8300fdd30f55ae67b90c88ebd7` |
| `src/network/command/proto/RelicAffix.rs` | `51781661a10cd1e3267e5d3a2a5613f9e2feeffc799ae3fea70f19cac5984ebf` |
| `src/network/command/proto/PlayerGetTokenScRsp.rs` | `b49710d182a56649d017664670a4c08d3ea4a7d9ed13e4cb2970db89c6c2f532` |
| `src/network/command/proto/PlayerLoginFinishScRsp.rs` | `8da042b890155f31a1496872e1470fe2287c7960f2352abf9b90d0ed1af05912` |
| `src/network/command/command_id.rs` | `b145f494da230dff5f48bd0592d32c8079b9f8e65a3fe127e0bce653f2a45610` |

The related archiver reference is IceDynamix/reliquary-archiver 0.18 at
`cb109f17a4a15b7604cfe9d078a8735e7735cd25`; no archiver code is copied into
this slice. Both pinned `LICENSE` files normalize to the existing IceDynamix
MIT notice SHA-256
`61b5493c729fd3f29a72ede2e52bf36e8122fc2b460a5cadbc9446cfda5fa9fe`.

Only commands 19 (token), 36 (login finish), and 513 (bag) are qualified.
Token seed wire data is validated then discarded; description, BlackInfo,
authkey, and unrelated messages are skipped without retaining their bytes.
The bag result has only its return code and relic rows; every listed relic
field and current/preview/reforge affix is decoded without stat calculations.

The already-locked `protobuf` 3.7.2 is exposed as a direct dev-only dependency;
no package or version changes. Its concrete `CodedInputStream` handles tags,
varints, skipping, and nested limits. The existing frame and gear-row limits
apply. The qualification profile intentionally rejects duplicate known scalar
fields and groups, unlike general protobuf merge semantics. Omitted zero/false
scalars and empty repeated lists remain valid. Unrelated message payloads are
opaque: their declared wire type and length, not their internal schema, are
checked. Results and errors do not retain the token seed or auth bytes.

Tests alone supply explicit synthetic context, mapping, serialized, and imported
counts to the unchanged observer. Decoded row count and login finish do not
prove a full snapshot. The bag schema has no UID, pagination, total, or
completion marker. Upstream tail-magic proof is absent, and the current
transport heuristically finds a seed and drops direction/flow from returned
commands. These remain blockers before any live account attribution or
complete-bag claim. This slice changes no runtime transport, parser, exporter,
feature flag, mapping, launcher UI, or production package behavior.

### HSR 4.6 superseding source check, October 13

The HSR test-only reader above now qualifies the released 4.6 field layout
from MIT-licensed IceDynamix/reliquary 24 at
[`0b8c1d4f8eb5ae9722b5c3273e36a464b7188a38`](https://github.com/IceDynamix/reliquary/tree/0b8c1d4f8eb5ae9722b5c3273e36a464b7188a38).
This supersedes the 4.5 command/body mapping only. The token, login-finish,
and bag commands are now **16, 63, and 525**; the former 19/36/513 commands
are rejected. The relic-list field remains 9, but most relic scalar/list
tags and the token/return-code tags changed. BlackInfo is singular and
duplicate occurrences reject the body, consistently with the reader's
existing stricter-than-protobuf qualification policy.

| Current immutable source path | SHA-256 |
| --- | --- |
| `src/network/command/command_id.rs` | `872112fc26a87bce9a7024adf4e2d96f8d961cff459eb3fffdeb348f2e94e55c` |
| `src/network/command/proto/PlayerGetTokenScRsp.rs` | `3fe58d0d3c003f88af714c66358e944cbeb975bfd45da4d6acb241d2ee3e6439` |
| `src/network/command/proto/PlayerLoginFinishScRsp.rs` | `3861d683c312dac5042b3337e53947d1343b600f699f5573503831002405e5ab` |
| `src/network/command/proto/GetBagScRsp.rs` | `da8255dfe08c47c3f5f6900d2d1b00ece0392e0109bfc2ed711cd18a80af660b` |
| `src/network/command/proto/Relic.rs` | `35c8e731606f1c609fa7d8a356fa9f5b1a4cad3efe81e12d195892cf0b667d0e` |
| `src/network/command/proto/RelicAffix.rs` | `51781661a10cd1e3267e5d3a2a5613f9e2feeffc799ae3fea70f19cac5984ebf` |
| `LICENSE` | `3f4b674bf182e20916d119c86baa104fe0763dac96cdc555b186967e500eee09` |

RelicAffix and the existing MIT attribution remain unchanged. All checks use
synthetic bytes, including a literal-byte fixture independent of the fixture
encoder. No private packet, seed, key, account, live capture or output is used.
The module remains behind `cfg(test)`; runtime dependencies, vendored
achievement readers and public behavior are unchanged. Command dispatch is
pinned to 4.6, not a general version detector: a body alone does not prove its
game version, owning flow/account, completeness, update/delete semantics or
Fribbels acceptance. Those full-bag gates remain unpassed.

## Genshin candidate synthetic item-body qualification

`src/gear_observer/gi_wire.rs` is also reachable only through `cfg(test)`.
The September 22 preparation qualified command `8132` (`PlayerStoreNotify`) against the candidate used by
Irminsul `781006e82d76b29b10b21125aa3bc1b79ddf7b3c`: MIT-licensed
[`konkers/auto-artifactarium`](https://github.com/konkers/auto-artifactarium/tree/4ba25fac64b88970143af6bc2a2ef51338e620d0)
at `4ba25fac64b88970143af6bc2a2ef51338e620d0`. These immutable upstream raw
SHA-256 values were checked September 22, 2026:

| Source path | SHA-256 |
| --- | --- |
| `protos/protos.proto` | `0f0744decd88ad6ff6219e11f351acbe777cd4584bc7423460b2c1af633575fa` |
| `src/lib.rs` | `e6fb451800c2a21fa0839d5ffd42b937f1351f0c380550d1cbb201f402ffd029` |
| `LICENSE` | `3f4b674bf182e20916d119c86baa104fe0763dac96cdc555b186967e500eee09` |

September 27 supersedes only that candidate command/root-item pairing with the
released 7.1 upstream [abbbf7a](https://github.com/konkers/auto-artifactarium/commit/abbbf7a3f58846512250a789a76be2d3cdb115c1):
command `22160`, repeated item field `6`. The old command and old item field are
rejected; mixed old/new item fields cannot produce a partial observation. The
17 Genshin synthetic cases retain the existing bounded/strict item details and
add explicit cross-version rejection. Upstream's avatar command/list changes
are not adopted. The source still supplies no full-bag/account proof.

| Current immutable source at `abbbf7a3f58846512250a789a76be2d3cdb115c1` | SHA-256 |
| --- | --- |
| `protos/protos.proto` | `278394ca93aa02dfe27e6f43ad07d802c75dbb3cf7b182d876e383cd727114ff` |
| `src/lib.rs` | `66b75a50143fc6db52a4b488f2392482da9adb24d5edcc2124ff93483ca7d529` |
| `LICENSE` | `3f4b674bf182e20916d119c86baa104fe0763dac96cdc555b186967e500eee09` |

The current license is byte-identical to the previously checked MIT license.
Irminsul `49e66bdfc43c4c6e4293e7f1b7e85b6988069ae4` also incorporates this
candidate and fixes its GOOD `elixirCrafted` spelling. Nyx's existing GOOD v3
fixture already uses that spelling; no export field or interpretation changed.

The license normalizes to the existing IceDynamix MIT notice
`61b5493c729fd3f29a72ede2e52bf36e8122fc2b460a5cadbc9446cfda5fa9fe`.
Only command/field shapes were adapted. No upstream capture, transport, key,
avatar parser, GUI, file writer or minimum-item heuristic was adopted.

The reader accepts a borrowed body bounded to 2 MiB and returns at most 10,000
artifact candidates plus a count of explicitly typed other items. Each
artifact preserves the item ID, uint64 GUID, lock flag, and all eight
`Reliquary` fields: level, experience, promotion level, main-property ID,
append-property IDs, starred flag, upstream `elixer_choices`, and unactivated
property IDs. Values remain raw: no level subtraction, rarity classification,
stat calculation, equipped location or interpretation of `elixer_choices`.

Known non-artifact material, weapon and furniture details remain opaque with
their wire type and declared length checked. Item/equip details must have
exactly one known variant; duplicates, conflicting variants, missing details,
and unknown item/equip/reliquary fields reject the whole body. Root fields
other than the pinned item list are bounded and skipped without retention.
Duplicate known scalars, groups, wrong wire types, uint32 overflow and
out-of-bounds lengths fail closed. Repeated uint32 fields support packed,
unpacked and mixed encoding while preserving order and duplicates. Omitted
scalars retain protobuf defaults; that does not make a zero GUID or other
defaulted candidate valid for export. The shared `wire.rs` helpers were moved
from the HSR test reader without changing its parsing behavior; no dependency
or lockfile changed.

Synthetic tests cover exact body/row limits, truncation at every byte of a
nested fixture, opaque unrelated data, detail ambiguity, repeated fields and
duplicate instance rejection by the unchanged observer. Empty bodies and
single-item bodies decode without assuming either is a complete bag. No
capture, account data, packet or file export is an input or output of this
qualification.

This historical candidate is **not installed-game compatibility proof**.
Its item body supplies no account/session, total, pagination or completion
marker. Current command/envelope/key/session assumptions, full-bag boundaries,
account reset/relog/update/delete behavior, equipped-location evidence and the
mapping/count/import equation remain unqualified. The reader is not connected
to runtime transport, the observer, a launcher task, an exporter or a feature
flag. Existing vendored runtime parsers and public package behavior are
unchanged. STOP 6D and Release E remain blocked on their independent evidence.

## December 2, 2026 protocol refresh

The test-only body readers now use the released HSR 4.7 and Genshin 7.2
layouts. This section supersedes the older command/field pairings above;
those dated source records remain historical evidence.

HSR uses [IceDynamix/reliquary 25.0.1](https://github.com/IceDynamix/reliquary/tree/2e91a14fc4b36b7e59ed639b8879809c6f901596).
Its README maps this library version to game 4.7. Token, login-finish and
bag command IDs are **71, 13 and 519**. The relic list is field **11**;
token, return-code and relic tags have changed. Previous commands
16/63/525 and 19/36/513 are rejected. All twelve relic fields and all three
affix lists remain raw. Singular BlackInfo and known scalar duplicates
still reject the body. Session seeds, authkeys and unrelated message
payloads are validated and skipped without retention. RelicAffix is unchanged.

Genshin uses [konkers/auto-artifactarium's 7.2 update](https://github.com/konkers/auto-artifactarium/commit/7dafbf0af0bfece23e46382dd3f991d39a5436ac).
PlayerStoreNotify is **20892** with items in root field **2**. Nested
Item/Equip/Reliquary shapes are unchanged. Former commands 22160 and 8132
are rejected; former item fields 6 and 5 reject the entire body, including
when mixed with the current field in either order. They cannot silently
produce an empty or partial observation.

| Repository | Immutable source path | SHA-256 |
| --- | --- | --- |
| `IceDynamix/reliquary` | `README.md` | `06f8ee2fe0b99bfc20cc51f115bbb8ccbbe65096fbf8c4cbca5726989622b657` |
| `IceDynamix/reliquary` | `LICENSE` | `3f4b674bf182e20916d119c86baa104fe0763dac96cdc555b186967e500eee09` |
| `IceDynamix/reliquary` | `src/network/command/command_id.rs` | `b4f918ce295004b44be48f0ecc89c30dc85079d5bf474198d4f0250b1b710205` |
| `IceDynamix/reliquary` | `src/network/command/proto/PlayerGetTokenScRsp.rs` | `523d103d593fe45cfe1641617fbe09f85f36c1f8bc93fe36496a2515f6df2cd3` |
| `IceDynamix/reliquary` | `src/network/command/proto/PlayerLoginFinishScRsp.rs` | `de562ab9350ca571538fce6e08dc815113b298efedfd7a6b708eb0f2408b6019` |
| `IceDynamix/reliquary` | `src/network/command/proto/GetBagScRsp.rs` | `4e06401abe097a7c8c764f9149d9f089902c84d72339be6edb434de80cea4436` |
| `IceDynamix/reliquary` | `src/network/command/proto/Relic.rs` | `6be2155157603a2fdbc90da171ed5a2e718e3d43f7cb0ff9e24fd4cae68a5d20` |
| `IceDynamix/reliquary` | `src/network/command/proto/RelicAffix.rs` | `51781661a10cd1e3267e5d3a2a5613f9e2feeffc799ae3fea70f19cac5984ebf` |
| `konkers/auto-artifactarium` | `LICENSE` | `3f4b674bf182e20916d119c86baa104fe0763dac96cdc555b186967e500eee09` |
| `konkers/auto-artifactarium` | `src/lib.rs` | `fce6c268859ad448b610a7dfbf151d3496dbe5953433b04813066d921080c0cc` |
| `konkers/auto-artifactarium` | `protos/protos.proto` | `7e67ad9a5b788384307613eb5c1c4defe184403f35640f2e51242da6ae05ff18` |

Both MIT licenses are byte-identical to the previously reviewed license and
normalize to the existing IceDynamix attribution block
`61b5493c729fd3f29a72ede2e52bf36e8122fc2b460a5cadbc9446cfda5fa9fe`.
Only public command and field shapes were adapted. The 33 focused synthetic
reader/state-machine cases include independent literal-byte fixtures for
both versions, prior-version rejection, malformed/truncated bodies, exact
body/row limits, duplicate fields and explicit account/count requirements
at the synthetic observer boundary.

These modules remain behind `cfg(test)`. No live packet, account, session
key, transport, runtime achievement parser, dependency, export, feature flag
or launcher UI changes. A body alone does not establish its game version,
owning flow/account, full-message/completeness boundary, update/delete/relog
behavior, mapping coverage or GOOD/Fribbels acceptance. Full-inventory gates
still require separately qualified runtime and owned-session evidence.
An empty decoded body is not a complete empty bag.

## December 2, 2026 dependency security refresh

The first hosted checks of the protocol refresh found two advisories issued
after the previous accepted build. Update the locked runtime dependency
`etherparse` from 0.16.0 to **0.16.1** for
[RUSTSEC-2026-0596](https://rustsec.org/advisories/RUSTSEC-2026-0596), and the
transitive `rustix` dependency from 1.1.4 to **1.1.6** for
[RUSTSEC-2026-0486](https://rustsec.org/advisories/RUSTSEC-2026-0486).
Both vendored parser manifests now require at least etherparse 0.16.1. The
lockfile continues to determine the exact build and drops the no-longer-used
windows-link 0.2.1 / windows-sys 0.61.2 pair. No audit suppression was added.

The affected etherparse operation is iteration over IPv6 extension headers
after a lax parse. Both Nyx game adapters use strict
`SlicedPacket::from_ethernet` and never use the lax iterator. Their regression
cases now explicitly accept a complete IPv6 hop-by-hop/UDP frame and reject
every truncated extension prefix and an oversized extension length. These
are synthetic frames; no live packet or account material is retained.

| Package | Locked registry checksum | Published source revision |
| --- | --- | --- |
| etherparse 0.16.1 | `6675b9dd3d8cdc640df22790dd5a5154851cbab08bafac465a676cc71c164f77` | `d627778713c838bf1aa26330cdef07805d6d4b7e` |
| rustix 1.1.6 | `e5e76742e5294153d4dde1207dbec5bdd81eef6fabdc0d2118babadabfd858aa` | `4a563ad698b2c20ff848515821023d2265a788d0` |

Source revisions come from each registry package's `.cargo_vcs_info.json`.
etherparse's MIT license was read from its exact upstream revision because
the registry archive omits that file. Its normalized text still matches
notice block `f3915fdd70288b61b7373a4692e0acd25392f4342128034200fed4e95990bfa2`.
rustix's MIT license and COPYRIGHT are unchanged and match the existing
`23f18e03dc49df91622fe2a76176497404e46ced8a715d9d2b67a7446571cca3`
and `377c2e7c53250cc5905c0b0532d35973392af16ffb9596a41d99d202cf3617c9`
blocks. The notice table and block membership follow the updated lockfile.

Unlike the test-only protocol shapes above, etherparse is linked into the
runtime helper. Full locked tests, Clippy, dependency audit and exact-source
package verification therefore apply to this dependency change. This does
not qualify a new live full-inventory transport or enable its feature flags.

## December 12, 2026 JSON dependency refresh

Both the runtime and build script pin `serde_json` 1.0.157. This is the first
version covering all three RustSec notices that blocked the Windows check
on 1.0.149. See [RUSTSEC-2026-0649](https://rustsec.org/advisories/RUSTSEC-2026-0649.html),
[RUSTSEC-2026-0650](https://rustsec.org/advisories/RUSTSEC-2026-0650.html)
and [RUSTSEC-2026-0659](https://rustsec.org/advisories/RUSTSEC-2026-0659.html).

Only this crate changed in the lockfile. Its crates.io SHA-256 is
`debc07d7854b58dfc9e9b75c1ed833dbc8fa7e5a1458fc0c7e33d217567eb9cc`.
The MIT license file still matches the digest in THIRD_PARTY_NOTICES.md.
The existing RSA advisory exception remains the only CI exclusion for
dependency advisories. The unfiltered audit still reports it.

## Released achievement catalog refresh — December 2, 2026

The two checked-in contract snapshots are copied exactly (LF-normalized) from
PengoGG `f08f47bd7ea1c03340cd20987aef0a8e091310c1`, paths
`Database/Achievements/gi/catalog.json` and
`Database/Achievements/hsr/catalog.json`. This is a fixed build input, not a
sibling-checkout build dependency. The existing released-catalog pipeline and
confirmed-release metadata select Genshin 7.2 and HSR 4.7; every row's version
is at or before that game's released version.

Genshin grows from 1,844 to 1,909 unique IDs (65 additions); HSR grows from
1,921 to 1,993 (72 additions). No previous ID is removed. The table above
pins the complete new bytes, and generated Rust/C# export versions continue
to come from these same contract snapshots. Existing unknown-ID, wrong-game,
stale-catalog and atomic-publish refusal behavior is unchanged.

The catalogs retain upstream source metadata at MadeBaruna/paimon-moe commit
`4b873a6decad0384665084c69e9927a9fa266555` and theBowja/starrail-data commit
`db12d78f593cefe177b02b218dd3ee9faf258fac`. Both exact-source MIT licenses
were reviewed and included in the shipped THIRD_PARTY_NOTICES.md.

Regression checks exercise newly released GI ID 81733 and HSR ID 4035701
through the existing snapshot validator and the packaged HSR catalog/result
parser. They establish catalog recognition, not live packet-capture or full
inventory compatibility. Older accepted IDs and strict validation stay in place.

## December 2 transport context prerequisite

Pengo-authored changes to the existing MIT parser forks add an optional transport
observation API while retaining the achievement reader's API and decode behavior.
The observations retain flow, direction, conversation, local reconnect generation,
handshake presence, and command-rejection counts. No external code, new dependency,
account data, live capture, or protocol assumption is adopted. Existing licenses
and notices continue to cover the same vendored source trees.

Twenty-four synthetic tests exercise Ethernet/IP/UDP/KCP through command decoding,
including split and retransmitted commands, decode failures mixed with successful
commands, same-flow reconnects, foreign flows, disconnect, midstream capture,
conversation changes, and generation exhaustion. KCP elapsed time uses `Instant`
instead of a fallible wall-clock subtraction. Neither these tests nor the new API
qualify current-game authentication, HSR framing, complete bags, valid emptiness,
current gear mappings, optimizer import, or a public export feature. Those gates
remain open; the root helper still uses its existing achievement-only adapter.

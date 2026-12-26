# EWD 1.73 Spawn/Event integration

For current setup instructions, use the [mod compatibility guide](compatibility.md#expand-world-data). This document records technical contracts and review history, including later EWD layouts; its filename is not a supported-version limit.

Reviewed and patched on 2026-09-24 for DropNSpawn 1.3.14 and the existing Valheim 1.0.15 target. This is a DNS compatibility boundary, not an EWD fork or a game-version upgrade. Legacy standalone Expand World Spawns / Expand World Events installations are outside this change's supported/tested scope.

## Current event lookup and save hooks (EWD 1.86–1.87)

`Api.GetCurrentRandomEvent(Vector3)` no longer checks `DataEvents` in EWD 1.87. DNS validates the common `MultipleEvents` branch and native fallback before installing a dedicated prefix, without checking a version number. In either DNS multiple-event mode, the host or dedicated server returns the nearest active event by horizontal distance, or null if none is active. Remote clients and Vanilla mode use the native current event.

EWD's `Event.SavedEvents` hooks on `PersistentEventSystem.PrepareSave` and `Load` belong to its multiple-event scheduler, not to its separate persistent-event definitions. The existing ownership handoff suppresses those hooks and restores their registrations if installation fails. This does not add DNS save data or migrate EWD events.

## Blueprint object relocation (EWD 1.81)

EWD moved its spawn object from `ExpandWorldData.Data.BlueprintObject` to `Data.BlueprintObject`. DNS now takes the payload type from the public seven-argument `BPO` overload used by EWD's spawn loader, rather than guessing its namespace. The constructor and `Chance` field must still match. Missing or ambiguous spawn APIs fail during dependency detection, before DNS installs patches. No YAML changes are required.

DNS still rolls each auxiliary object's chance once and calls the unseeded overload. EWD handles any nested blueprint groups and weights; DNS does not reroll them or change domain ownership.

## Reorganized and transactional API layout (2026-10-19, DNS 1.4.8)

The supplied EWD 1.79 from the `asdfafd` profile has SHA-256 `1058952168312C0D1DE76D641CA3B38A5F4E44CC84B069D4F007B63226D0DB5D`. DNS 1.4.7 fails at its old `ExpandWorldData.BlueprintObject` type lookup before configuration or Harmony installation. The original DLL, not a publicized copy, is the evidence for this update. Valheim remains the existing 1.0.20 target; the EWD 1.71 compile reference is unchanged.

- Resolve known semantic type moves and exact signatures, without inspecting version labels for acceptance: `ExpandWorldData.Data.BlueprintObject`/`Create.BPO`, reorganized Spawn/Event/Drop domains, and biome/data/command/location managers. Opaque cached constructor/chance/spawn delegates remove stale direct Blueprint/BPO references while preserving standalone loading, constructor defaults, XZY offsets, chance draws and data/prefab callbacks. The two identical auxiliary-object parsers now share their implementation, with their original data lookup contexts preserved.
- `SpawnManager.Set` and `EventManager.Set` can return `SetResult`, where zero means Applied. These owned entrypoints now explicitly return the declared Failed enum value; the old bool-return shape still returns false. Replaced initialization entrypoints are selected by their actual API shape. Shared content initialization and its read-only original-event capture remain EWD-owned.
- `MetadataLoad` replaces Loader dictionaries during load/commit/rollback. DNS caches field access, not dictionary instances, and transfers prepared data/objects from the current maps. EWD owns the Requirements dictionary and its transaction/location-refresh lifecycle. Native AltBiome rows are used directly by the game, so no blanket clone hook or duplicate requirement store is added.
- Preserve the four exact Requirements callbacks and numeric-key check/mutation helpers. EWD's original activation gates remain in effect; all normal Spawn/Event/Drop callbacks and EWD's generic Consume postfix remain disabled. Only captured AltBiome rows with complex required-key metadata delegate consumption to EWD's original AND/OR algorithm from DNS's existing postfix. This runs once even with DNS overrides Off, retains the `nospawn` guard and does not consume ordinary DNS rows. Simple native numeric keys keep their previous DNS On/Off behavior. This distinction supersedes the older blanket numeric-key description below.
- Export preserves the eight required/forbidden global-key, environment, location and object fields alongside data/fields/objects/faction. Opaque DataField copy retains named or inline data without changing DNS's own YAML schema. `drops` stays excluded and current native intervals remain intact.
- A missing integrated Spawn patcher is not mistaken for data-only EWD when other integrated domain markers remain. Incompatible constructors, fields, methods and loader results fail explicitly. Known API shape compatibility is not a guarantee for arbitrary future semantic changes.

Verification includes the original supplied DLL, pinned EWD 1.71, preserved EWD 1.78 (`40A31C9FE68EA165085605577730552DF45663511E44CD99315FB3DB2BF986CC`) and absence. Temporary fixtures change plugin/assembly version labels without changing the accepted API, and reject broken constructors/chance/BPO/core/ownership contracts. Managed tests exercise metadata-map replacement/rollback, weak-row lifetime and export preservation. Unity Mono uses original client/server game assemblies and the original EWD callback bodies: actual Harmony handoff and Failed results, BPO dispatch with only native creation substituted, composed timer/requirement transpilers, complex key rejection/consumption and override-Off behavior. World/scene placement, complete BepInEx/ServerSync startup, remote synchronization, live location refresh and real multiplayer are not simulated. Native Unity internal-call warnings in this scene-free harness are not gameplay validation.

The unchanged baseline Debug build reproduced the existing ILRepack native-PDB crash; an explicit Rebuild succeeded before source edits. No failed-build DLL was deployed. Release verification and routine commands are documented in [development.md](development.md).

Release verification: Debug with deployment/code-generation verification and ordinary Release packaging completed with zero warnings/errors. The installed Debug DLL matches `1FBDE0CE4FF03A142FA0FFE2ED0B7C4FE53CE45598E3D8BC8CE77EF22E5D50BA`. Final Release passes 1,018 managed checks and 291 Unity Mono checks per original 1.0.20 client/server role with EWD 1.79. Client-side Release checks also pass with EWD absent (945 managed / 228 Mono), 1.71 (950 / 255) and 1.78 (1,001 / 278). Counts are assertions, not independent gameplay scenarios. Assembly/plugin/manifest versions agree; ServerSync/YamlDotNet are merged, and each ZIP entry matches its source. Release DLL SHA-256 is `02E64CC6D81284FDE72E44CAB84F8E703B4F2300A367EFD8268C9DBB57F24F96`; Thunderstore ZIP is `CE1D7C391150004D06B2E8F86D0A074881F57D04D81549E7FD8A17B7A93EDE62`; Nexus ZIP is `BC3FF04F240F6330ED60018025B251608AF387DF850B8186922E632A52E3C7A6`. Site publication was not separately inspected.

## EWD synced-manager layout update (2026-10-01)

### StartupAccelerator handoff fix (2026-10-08)

With the supplied EWD 1.74 and StartupAccelerator's `Delay Patching=On`, DNS's ownership gate was registered but not executable when DNS immediately refreshed EWD's patches. EWD therefore retained its lifecycle callbacks and DNS correctly rejected the incomplete handoff. The same DNS/EWD binaries initialized successfully without the deferrer; disabling the ownership guard is not a fix.

DNS now detects StartupAccelerator's active `UpdateWrapper` interceptor and temporarily adds only the handoff gate classes to its in-memory passthrough set: `ExpandWorldData.Patches` for the synced-manager layout, or the Spawn/Event patchers for the older integrated layout. The scope covers rollback too, and removes only entries DNS added. Saved settings, existing exemptions, unrelated batching, EWD world/AltBiome features and the ownership guard remain unchanged. An active interceptor with an unsupported passthrough contract fails before patch installation with an actionable diagnostic; detection does not depend on a version number or load an absent preloader.

Validation uses the supplied unmodified StartupAccelerator DLL, original Valheim 1.0.17 client assemblies and Unity Mono in a disposable process. The old Release DLL fails the new deferred-handoff check; the corrected Debug DLL passes with EWD 1.74 and 1.73. Checks include existing exemption preservation, unrelated patches staying queued, latest-state batch flush not resurrecting removed EWD callbacks, and deliberate handoff rejection restoring EWD while removing DNS callbacks. Managed contract/transport checks pass against Release 1.3.19. No game session or complete preloader/Chainloader startup is simulated; native Unity JIT warnings remain a harness limitation. Full startup and world entry in the affected profile remain runtime checks.

The supplied EWD 1.74 DLL (`adc/BepInEx/plugins/JereKuusela-Expand_World_Data/ExpandWorldData.dll`, SHA-256 `FA784B6DE84AE7F11BBDF5F992BB0F20B0B1CC56ED30D024B5BF827E6D7F349E`) replaces `Spawn.Manager` / `Event.Manager` with `SpawnManager` / `EventManager`, moves loading to per-domain synced managers, and introduces independent `Drops.DropManager`. The previous DNS build reproduces the reported `TypeLoadException` even though it builds successfully. This was an API-layout change, not a version-number rejection.

DNS now selects ownership patches by the actual types and exact method signatures, not `EWD.VERSION`, plugin version or assembly version. The earlier numeric minimum check is replaced by core data-API checks. Known pre-integration EWD, the original integrated managers and the synced-manager layout remain supported; missing required APIs fail explicitly rather than silently permitting overlapping ownership. This is not a promise of compatibility with arbitrary future API changes.

- New-layout `ExpandWorldData.Patches.Apply` receives `shouldPatch=false` only for Spawn/Event/Drops callback namespaces. Its native registry removes installed patches and executes cleanup callbacks; DNS verifies no overlapping EWD-owned patch remains. Subsequent refreshes cannot reinstall these patches, even with true saved settings or nonempty data tables.
- Per-domain create/read/sync/set/initialization/apply entrypoints are skipped, including migration and automatic drop-reference generation. Shared world/AltBiome loading and registration remain untouched. No EWD config/YAML or DLL is rewritten.
- Spawn drop conversion no longer checks `DataDrops` upstream. DNS replaces only reads of the spawn DTO's `drops` value with null; faction/fields still execute and the source DTO is unchanged. Existing weak payload handoff and export preservation for data/fields/objects/faction remain in place.
- The compile reference remains pinned to EWD 1.71. No dependencies, YAML/wire schemas or game-version support policy changed. The initial implementation did not change the mod version or create release packages; the separately requested release is 1.3.17.

Validation: Debug build with deployment and generated-code verification passes. With the supplied DLL, managed contract checks pass against original Valheim 1.0.15 client/server and 1.0.16 client/server assemblies, including unchanged five-domain wire/signatures against Release 1.3.16. Temporary DLL fixtures with changed version constants/plugin attributes/assembly versions retain the same patch plan; fixtures with missing core or ownership APIs are rejected. EWD 1.71, 1.73 and absence are also checked separately.

Unity Mono isolation passes with EWD 1.74 on original 1.0.16 client/server assemblies, plus EWD 1.73 and absence on the client. This exercises real Harmony installation/removal, role-specific refreshes, nonempty-table suppression, skipped manager calls, preserved saved flags, source DTO and faction data. The new patcher always queries native ZNet state, so the scene-free probe supplies only that server/client role as a fixture. Existing Unity Time/Random/Quaternion internal-call warnings remain a harness limitation. Full plugin startup, removal of an already-active gameplay scheduler/loot hook, AltBiome spawn/sync, actual drops, reconnect and multiplayer remain in-game checks; they are not established by these tests.

Release 1.3.17 validation:

- Debug build with `DeployToGame=true` and generated-code verification, then ordinary Release packaging: zero warnings/errors. Final Debug/local installed DLL SHA-256: `4A9765066C5C851D7424315A4D83DB0A0DAA4CEA77DCB899797BCE2D2E4BAAB6`.
- Final Release DLL with EWD 1.74: 1,220 managed checks per role on original 1.0.15 and 1.0.16 client/server assemblies. On 1.0.16, EWD absence passes 1,177 per role; EWD 1.71 and 1.73 pass 1,171 and 1,206 on the client. All compare five-domain wire/signatures with preserved Release 1.3.16.
- Final Release DLL under Unity Mono: 43 checks per role with EWD 1.74 and original 1.0.16 client/server assemblies; 35 with EWD 1.73 and 26 without EWD on the client. The scene-free limitations above still apply; no actual game/multiplayer session was run.
- Assembly/file/plugin/manifest versions agree on 1.3.17 (assembly version 1.3.17.0). Merged ServerSync/YamlDotNet and every Thunderstore/Nexus ZIP entry were verified against build/source inputs. Release DLL SHA-256: `6B3226BF72581E98EBA28E3E71817D281723CB8E37A5D2501E7ED70BF6947F4E`.
- Thunderstore ZIP SHA-256: `16FC447C992E7A6BAF6442345ECCFA2743FA2815DC95BB93FD2C7B5EFE8D7E85`; Nexus ZIP SHA-256: `BC542A3CF28A6F6E8C67C2D92075C7282DCCD84611CF46D15B0EED18D6F065D6`. Site publication is outside this build verification.

## Optional dependency update (2026-09-25, DropNSpawn 1.3.15)

DNS now declares EWD as a soft dependency and no longer requires it in the package manifest. EWD-present ownership and AltBiome behavior below are retained. BepInEx load order is preserved, and DNS checks the existing minimum EWD 1.71 before initializing domains; an unsupported installed EWD is not silently treated as absent. Compatibility patch failures still stop initialization rather than allowing overlapping owners.

Without EWD, core domains and native faction overrides remain available. Nonempty spawn `data`/`fields`/`objects` and event `startCommands`/`endCommands` are rejected at the shared local/synced acceptance boundary, before committing a new domain configuration. Empty fields and disabled spawn rows do not require EWD. Existing files are never rewritten. Install EWD on all participating peers when using its features; rejecting an incompatible synced domain is not a new mixed-mod connection negotiation protocol.

Opaque core payloads and non-inlined typed EWD helpers avoid optional type resolution in the standalone path. No extra runtime DLL, transport version, config key or general integration interface was introduced. Test commands and limits are in [development.md](development.md).

Initial implementation validation, before the 1.3.15 version bump:

- Debug build with `DeployToGame=true` and code-generation verification: zero warnings/errors; final merged DLL and local plugin SHA-256 both `D02D79B5484DB76C4C1ED8D380EC94AC335E6AD135A4F30D016D9D9E76500B47`. The unchanged baseline build initially hit the native-PDB writer crash noted below; an identical retry passed before editing.
- Original 1.0.15 client/server contracts: 694 checks per role with EWD loading denied. With official EWD 1.73 and the 1.3.14 Release baseline: 1,171 checks per role, including unchanged five-domain wire/signature fixtures. Pinned EWD 1.71: 1,138 checks on the client with the same baseline. Counts include field assertions, not independent gameplay scenarios.
- Isolated Unity Mono, original client/server assemblies: 20 checks per role with no EWD DLL, 27 per role with EWD 1.73. Native Unity Time/Random internal-call warnings arise during patch JIT in the scene-free host; those native methods are not executed by the checks.
- Real local parser rejection is covered for Spawner/SpawnSystem/Event; previous accepted payload retention is exercised through the actual reload coordinator for Spawner/Event. SpawnSystem's final rejection logger needs a native scene signature and remains a gameplay check. Full plugin startup, actual faction AI/ZDO propagation, world reload, remote clients and AltBiome gameplay were not executed.

Release 1.3.15 validation:

- Debug build with `DeployToGame=true` and code-generation verification, then ordinary Release packaging: zero warnings/errors. Final Debug DLL and local installed copy both have SHA-256 `E3EBC763D97A3F76203C1157FED5724D0260690C28BA2B0F045C3D5402741106`.
- Final Release DLL, original client/server assemblies, compared with the preserved 1.3.14 Release: 1,148 managed checks per role without EWD; 1,171 per role with EWD 1.73; 1,138 on the client with pinned EWD 1.71. All five domain wire/signature fixtures remain compatible.
- Final Release DLL passed 20 isolated Mono checks per role without EWD and 27 per role with EWD 1.73, with the same scene-free Unity internal-call warnings and gameplay limitations above.
- Assembly version is 1.3.15.0; file/plugin/manifest version is 1.3.15. The manifest and fallback template require only BepInExPack Valheim 5.4.2351. Release DLL SHA-256: `33354C4ED6E4A5547361C74D7F1FDB0E9610E74077F563E1DEF417AB5697C614`.
- Thunderstore and Nexus ZIP layouts and every entry's SHA-256 match their build/source inputs. Thunderstore ZIP SHA-256: `E67962E21F62C4EB19E2442422E7FF01D9DDE02C95D498E1FD7E9623CD59F002`; Nexus ZIP SHA-256: `E02A1CB712A45B30C222BEB156F93170988BC9701FE9F5507E826A50D826B0C1`. No actual game/multiplayer session or site-publication verification was performed.

## Ownership

- DNS owns normal SpawnSystem lists, raid definitions/scheduling, and its loot policy while installed. EWD's general Spawn/Event YAML create/read/sync/apply paths and event timing changes are suppressed, including reload callbacks. User EWD configuration values and YAML files are not rewritten or removed.
- EWD continues to own world, biome, AltBiome, data and blueprint infrastructure. `Alt biome data` retains its configured value. Its separate native AltBiome spawn list is not merged into DNS's normal table or affected by DNS's per-file interval multiplier.
- DNS override Off still means baseline restoration / no YAML override. It is not a handoff to EWD. Using EWD as the normal spawn/event owner would need a separate explicit ownership feature; this patch does not add it.
- EWD AltBiome spawn `data`, `fields`, `objects` and `faction` retain their prepared EWD semantics. EWD `drops` conversion remains disabled; use DNS character drop rules instead. Simple native numeric keys retain DNS's On/Off policy; complex EWD requirement rows use the single-consumer boundary described in the 1.4.8 update above.
- All peers need the matching patched DNS build. Restart after installing/removing mods; hot DLL unloading or ownership switching within a live world is not supported.

## Implementation and maintenance boundary

`ExpandWorldDataCompatibility` is one integration file rather than a general ownership framework. It keeps reflection/patch contracts together; it adds one startup navigation point but avoids spreading EWD-version details across domain managers. There is no added per-frame reflection, polling or scene search.

EWD Awake precedes DNS Awake. Tiny feature-getter detours can miss already-inlined callers, so DNS patches the legacy patcher consumers or the newer shared patch registry. The current-event API and drop conversion have separate handlers. EWD's own disable paths remove only its overlapping patches and update its patch-state flags. World and common data patches are not removed. Manager prefixes also block direct/reload/sync application independently of patch order.

The original EWD 1.73 patcher does not include AltBiome rows in its custom-spawn activation scan. The integration transfers prepared metadata from EWD's strong dictionaries to the existing DNS weak-key payload path. This reuses DNS's spawn hooks without adding per-spawn reflection or duplicate object creation. Old heightmaps retain valid old-row payloads until regeneration; discarded rows are collectible.

EWD 1.73 exports AltBiome runtime rows back to YAML for server synchronization, but its spawn exporter omits extension fields. A weak-key source record restores only `data/fields/objects/faction` on export, preserving current native values. It does not restore EWD loot. No DNS transport schema, RPC identifier or permission rule changes.

The tested source is upstream commit `2168284b489888b0678c7a8053d6afbfac66665d`, with the official Thunderstore 1.73.0 DLL SHA-256 `556DBB7178949E0AC5AF3547F0F57A301A35BBB4F0C6145AB608F1B0A10C424B`. Relevant binary contracts were checked against that DLL. The pinned EWD 1.71 compile-time reference, dependency minimum and external DLL packaging remain unchanged; EWD before the integrated features receives no patches. Later EWD versions require review, not an assumption of semantic compatibility based on matching signatures alone.

## Verification and remaining gameplay checks

The original Valheim client/server managed assemblies are used; no game DLL was publicized or replaced. Debug build, managed contract checks and isolated Unity Mono tests are distinct from real game execution. Commands and probe boundaries are in [development.md](development.md).

Initial implementation validation, before the 1.3.14 version bump:

- Baseline Debug build: zero warnings/errors; existing managed suite: 663 checks.
- Patched Debug build with code generation verification and `DeployToGame=true`: zero warnings/errors. ILRepack completed and the installed local DNS DLL matched the final build's SHA-256 (`DD823C12BF3B546637DD676261197336A0750429FC59A3C8D6208C02A65AEE1A`). One earlier native-PDB writer process crashed; subsequent unchanged build settings completed successfully. No failed-build DLL was deployed.
- Pinned EWD 1.71: 664 managed checks and 14 Mono checks passed.
- Official EWD 1.73.0: 697 managed checks on each original game role, including all 18 dynamic compatibility targets; 27 Mono checks on each role. Mono reported unresolved Unity Time internal-call warnings while preparing original methods in the scene-free process; the managed assertions completed with exit code 0. This is not a full EWD/game startup result.
- These initial checks preceded release packaging. The pinned libraries and dependency minimum remain unchanged in 1.3.14.

Release 1.3.14 validation:

- Debug build with `DeployToGame=true` and code generation verification, then the ordinary Release build: zero warnings/errors. The local game received the final Debug DLL with matching SHA-256 `375C51ECAE03BB76FD1800ACD6CE347826ECAFE22634343211712AB09E1124D7`.
- The updated Debug DLL passed 1,151 managed checks including transport/signature comparison against the previous 1.3.13 Release DLL. The final Release DLL passed 697 checks per game role with official EWD 1.73.0, plus 664 checks with the pinned EWD 1.71 reference.
- The final Release DLL passed 27 isolated Mono checks per game role, with the same Unity Time warning and scene-free limitations described above.
- Release assembly/file version is 1.3.14.0 and BepInPlugin/manifest version is 1.3.14. ServerSync and YamlDotNet are merged, and EWD remains external. Release DLL SHA-256: `A9A1F45F4AE2A00E92FCD00F5586CB4330A298DF1C057BAECEDF1E7074E568FD`.
- Thunderstore and Nexus ZIP layouts and every entry's hash were checked against their build/source inputs. Thunderstore ZIP SHA-256: `BD31217D320BBE0AF027F0A57FF5E823E21B681508AA0CC1AE4B3270992FD9C3`; Nexus ZIP SHA-256: `F8B736590708A66E3C574B693AC8A55415325BC9200697D5A9BBC9A6142F156E`.

Remaining in-game validation on a host and a dedicated server with a remote client:

1. Start with EWD Spawn/Event/Drop saved both Off and On. DNS must produce one normal spawn table and one event scheduler; EWD YAML/config must remain unchanged. In particular, exercise removal of EWD event patches already installed during EWD Awake.
2. Edit both DNS and EWD general spawn/event YAML while connected. Only DNS may update these systems. Create new zones and reconnect; no stale EWD table may replace DNS's table.
3. Edit an AltBiome spawn's native values and `data/fields/objects/faction` on the server. After regeneration and client sync, verify spawning on a client-owned zone, exactly one auxiliary-object set, and preserved environment/block rules.
4. Toggle DNS SpawnSystem/Event overrides Off and On. EWD normal domains remain suppressed; prepared AltBiome data and complex requirements still work. Simple native numeric keys follow DNS's existing On/Off policy; complex EWD rows consume only one successful numeric alternative per row, never twice.
5. Repeat AltBiome reload/world changes and verify old live heightmaps remain valid without retained discarded spawn records.

Full EWD/ServerSync startup, real network synchronization, native spawning, actual drops, environment appearance and long-session gameplay are not established by the isolated tests. EWD itself is neither modified nor installed by DNS's build/package process.

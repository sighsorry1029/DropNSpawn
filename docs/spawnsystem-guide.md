# World spawn guide

[Back to DropNSpawn](../README.md) · [Mod compatibility](compatibility.md)

`DNS_spawnsystem.yml` controls normal world spawns. SpawnArea, CreatureSpawner, raids and dungeon rules have separate files and systems.

## Keep the complete table

Active SpawnSystem YAML files together replace the main world spawn table. Once you name a prefab, keep every rule you want for it; DNS does not merge individual rules with its original ones. Valheim's separate AltBiome spawn lists are outside this replacement.

Use `DNS_spawnsystem.reference.yml` to find source values. Both `.yml` and `.yaml` work, including supplemental files such as `DNS_spawnsystem_mistlands.yml`. Reference and full-scaffold files are not loaded as overrides.

With no active SpawnSystem YAML, the host/server keeps the original normal spawns and creates `DNS_spawnsystem.yml` once the world's original spawn table is ready. An interval or reference file alone does not count. To disable all normal world spawns, put `[]` in an active file and leave no rows in any other active file. This works even with auto-import On; an empty file does not cancel rules in other files.

On multiplayer servers, edit the server files and install the same DNS build on every client. Accepted changes reload live. Invalid updates retain the last accepted configuration.

### Import prefabs missing from your YAML

**99 - Domains / Auto-import missing SpawnSystem prefabs** defaults to **On**. With SpawnSystem Overrides enabled, the host/server checks on world load and SpawnSystem reload, starting with the first load. For each vanilla or modded prefab missing from **all active YAML files**, it appends the prefab's original normal world spawn rules together to `DNS_spawnsystem_imported.yml`. A registered creature with no normal world spawn rules is not imported. Raids, dungeons, reference-only entries and separate AltBiome lists are not sources. Biome interval multipliers apply after import.

Some mods, including Bestiary and Monstrum, add normal spawn rules during zone startup. The host captures new rows added to the normal spawn lists by the time the DNS `SpawnSystem.Awake` postfix runs. After zones load, DNS updates the reference and checks for missing prefabs again. Wait for the first zones to load before inspecting the reference. A provider can register multiple rules for the same prefab, such as separate daytime and nighttime spawns. DNS preserves these together and ignores repeated registrations from other zones. Creatures without a normal spawn row no longer receive guessed reference entries from plugin metadata.

The capture covers new row objects. A mod that edits an existing row in place, registers after that postfix or uses a separate spawning system can fall outside this check. A reference row describes the source. The active YAML still determines what runs with overrides enabled. Imported rules become ordinary editable overrides. If you change the original mod settings later, remove all active rows for the affected prefab and reload to import the current observed group. Restart the world first if the provider only registers on zone startup.

**Path of Valheiman:** With **Enable SpawnSystem Overrides = On**, DNS skips PoV's natural spawn density adjustment, including its Mistlands group-size bonus. The reference, initial override, new imports and live spawns use values without that adjustment. PoV features that read the resulting cap, such as BlightMist, see the unadjusted cap. Fixed spawners and other mods' spawn edits are not blocked by this integration.

With the DNS switch **Off**, PoV runs its density adjustment normally, including biome-based pack sizes on builds that support them. DNS does not change PoV's biome levels, Hall spawn suppression or Mirror encounter pack sizes. No PoV setting is edited. Switching affects future calls only: restart the server and clients (or the game in single player) for a clean handover. Existing overrides and imports are not rewritten. If DNS cannot recognize PoV's density method, it warns and leaves PoV alone.

For example, if the source has day and night rules for `Gjall` but your YAML keeps only the day rule, DNS does not add the night rule. If you delete or comment out **every** Gjall row, including those in the imported file, both source rules return on the next check. To exclude Gjall entirely, keep a single `prefab: Gjall` row with `enabled: false` and no other enabled Gjall rows. To manage a strict whitelist instead, turn auto-import **Off**. It does not remove previously imported rows.

You can edit imported rows or move them into another active file. DNS reuses the same imported file (including an existing `.yaml` version); it never creates a numbered copy or deletes rules when a mod disappears. Keep the generated header and block-style YAML list so DNS can safely append without rewriting your comments.

If DNS cannot read the active spawn files safely, it defers the import. If a prefab's native fields would change when read back from DNS YAML (for example an unsupported forest flag combination), none of its rows are imported; check the server log. Manual overrides remain available.

## Progression spawn filter

`1 - General / Disable global key SpawnSystem entries in low tier biomes` defaults to `Off`. With `On` and SpawnSystem Overrides enabled, DNS excludes normal world spawn rules that have a nonempty `requiredGlobalKey` and include Meadows, BlackForest, Swamp, Mountain or Plains. It filters the whole matching source rule, including a rule that also lists other biomes.

This can prevent progression-unlocked creatures from appearing in earlier biomes, but it is not a night-only filter or a universal creature blacklist. Rules without that global-key requirement, raids, local spawners, dungeon rules and separate AltBiome lists are not disabled by this option. Change the server setting and use matching DNS builds on clients.

## World spawn tweaks by biome

For server-wide defaults, open **5 - World Spawns** in the cfg. **Spawn interval multiplier** accepts 0.01–10; **Max spawned multiplier** and **Group size multiplier** accept 0.1–10. All default to 1. A cfg interval multiplier below 0.01 is ignored with a warning: the previous value is kept (1 at startup). Changing a default updates normal world spawns without editing any YAML. Requires **Enable SpawnSystem Overrides**.

For exceptions, edit `DNS_spawnsystem.globaltweaks.yml`. New files contain only comments: uncomment a biome example or add your own. If an older file has a standalone `{}` line, replace that line with your entries.

Write one to three positive numbers in order: **[spawnInterval, maxSpawned, groupSize]**. Each number **replaces** that cfg multiplier; unlisted biomes and omitted trailing values still follow the cfg. You cannot skip a slot with `null`. To set group size, also specify interval and cap; use `1` to keep a base value unscaled, not to inherit the cfg.

```yaml
Meadows: [0.5]           # Half the wait; cap and group size follow the cfg
BlackForest: [0.5, 2]    # Half the wait, double the cap; group size follows the cfg
MyCustomBiome: [1, 1, 2] # Keep the base interval and cap, double the group size
```

These are multipliers on the **loaded override values**, including imported rules, not on a presumed vanilla value. For example, with a cfg group multiplier of 1, a BlackForest rule with a 60-second interval, a cap of 3 and a group of 1–2 becomes **30 seconds, 6, 1–2** with the second example. Neither the source YAML nor the reference is rewritten. Reloading does not apply the multipliers a second time.

Biomes stay in the same rule if the final interval, cap and both group sizes match, even if their multipliers differ. Otherwise DNS splits the rule internally: a mixed-biome zone can run separate timers, but both still count nearby instances of the same prefab. Spawn chance is unchanged.

- A comments-only file, empty file, empty mapping (`{}`) or missing file uses the cfg defaults everywhere.
- The YAML interval multiplier must be at least `0.01`; a smaller value rejects the reload instead of being rounded up. The cap and group multipliers can be any positive representable decimal. `0` does not disable spawning.
- Decimal seconds are preserved: `36 × 0.1 = 3.6`. The minimum effective interval is 0.01 seconds. Shorter intervals mean more checks, not guaranteed spawns.
- Counts round to the nearest integer, with halves rounded up; positive counts stay at least 1. An unlimited cap (0) stays unlimited. The group multiplier scales both ends of the range. The cap can still limit the number spawned in one attempt.
- Vanilla keys: `Meadows`, `BlackForest`, `Swamp`, `Ocean`, `Mountain`, `Plains`, `Mistlands`, `AshLands`, `DeepNorth`.
- For an Expand World Data custom biome, replace `MyCustomBiome` with its registered name on the server. Use one biome name per key, not `All`, `Land`, `None` or numeric masks.
- Use only one `DNS_spawnsystem.globaltweaks.yml` (or `.yaml`), including subfolders. Use brackets even for one multiplier. Invalid tuples, duplicate biomes or aliases, unregistered biomes and overflowing results reject the reload.

The server applies scaling once and sends effective rules to clients. Raids, dungeon rules, SpawnArea, CreatureSpawner and EWD's separate AltBiome lists are unaffected. Generated references show source values, not the expanded rules.

**Upgrading from DNS_spawnintervals.yml:** copy each entry manually: `Meadows: 0.5` becomes `Meadows: [0.5]` in the new file. DNS leaves the old file untouched and warns if it contains settings, but never applies both files. The older per-file `- spawnIntervalMultiplier: ...` header inside a spawn list still rejects the reload.

## Spawn limits

`maxSpawned` is a limit on a rule, checked against nearby instances of its prefab. Multiple rules for the same prefab do not receive independent populations simply because their names, conditions or biomes differ.

Valheim 1.0.30 counts new spawns per rule, so spawning a Boar no longer consumes a Deer's slots. But two active rules for the same prefab can each use the same free slots, and a catch-up group can exceed the remaining limit. In a DNS-managed normal list, each rule uses its own limit and counts all new instances of its prefab in this list update. For example, with a limit of 3 and groups of 2, the second group can add only 1. Chances, intervals and placement conditions are unchanged.

This is not a new world-wide hard cap across zones or separate lists. The correction is inactive with SpawnSystem Overrides off, and does not change event or AltBiome lists. A 100% chance still requires every other spawn condition to pass.

## Timers and live edits

DNS assigns internal content-based timer IDs. You do not need a unique `name` or a `timerId` field. Different rules for the same prefab have independent timers, and identical duplicate entries are also kept separate.

- Reordering rows or moving them between files preserves timers if their parsed settings stay the same.
- New or edited rules use the game's first-check timing, without an extra full-interval wait. Existing saved timers keep their progress.
- Changing effective values or the resulting biome groups can change the affected timer IDs, like editing the underlying rule. Multipliers that round to the original values do not reset timers.
- Timers are stored together; retired records are removed as the owning zones are processed.
- Older native timer keys are not migrated or deleted. Existing save warnings about those keys can remain.

Event and AltBiome timers remain native. Install the same updated DNS build on the server and clients.

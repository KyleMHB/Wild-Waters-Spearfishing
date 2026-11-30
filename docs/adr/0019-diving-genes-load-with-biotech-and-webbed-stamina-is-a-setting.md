# Diving genes load with Biotech, and webbed swim stamina is a setting

Decided with the author on 2026-11-22.

Three new genes, the nictitating membrane, gills and the enlarged spleen, live in a load folder that `LoadFolders.xml` adds only when Biotech is active. Without Biotech they don't exist, so the mod still needs no DLC (ADR 0003). Each gene works through a stat divers already have, or through one new stat, so gear and genes stay on the same levers.

The membrane counts as a glass mask rather than adding to one: with it, dive success is at least what a glass mask gives, and a mask only helps if it gives more. Gene offsets add up, so the membrane is a StatPart on dive success, not a stat offset.

Vanilla's webbed phalanges only makes swimming faster, so a player asked for it to help with Waves' swim exhaustion too. With the **Webbed swimmers** setting on (the default), the gene raises Waves' `Waves_SwimStamina` by 50%. That stat counts for all of Waves' deep-water swimming, not only for divers, so this mod changes Waves' balance for anyone who runs both mods. The setting lets a player keep Waves as it ships. A StatPart that an XML patch in the Biotech folder adds to Waves' stat def reads the setting live, so changing it needs no restart. The patch names no Waves type in C#, so ADR 0011 holds. On 2026-11-22, checked against Waves 1.3.2: `StatWorker_WavesSwim` overrides none of `StatWorker`'s value methods, so stat parts and offsets reach the stat.

## Considered Options

- Patch webbed phalanges with no setting: one less setting, but no way to keep Waves' balance untouched.
- Leave vanilla's gene alone and give stamina only to our genes: no change to Waves, but it ignores the gene that players already associate with swimming.
- The membrane adds to a mask: simpler, but a membrane plus a low-volume mask would beat any gear and make masks feel pointless.
- A sea-dwelling xenotype carrying the genes: deferred. Players build their own xenotypes, and a xenotype brings lore and faction balance with it.

## Amendment, 2026-11-27: the Webbed swimmers setting is removed

Waves 1.5.1 gives every gene with a `waterCellCost` of 2 or less, webbed phalanges included, +100% `Waves_SwimStamina` itself (its `docs/API.md`). Our +50% stacked on that to 250%, and unticking the setting no longer kept Waves' balance as it ships. Decided with the author: remove the setting, its StatPart and its Biotech patch, and leave webbed swim stamina to Waves. On a Waves older than 1.5.1 webbed pawns get no stamina bonus. The genes and the swim-home planning at webbed speed are unchanged.

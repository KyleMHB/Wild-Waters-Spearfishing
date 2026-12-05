# Changelog

<!-- Agent read route: read only the newest relevant release; locate older versions by searching `^## ` headings. -->

## 2026-12-05

Version 0.3.1.

### Added

- Added Russian and Chinese (Simplified) translations, including the Biotech genes.

### Fixed

- Restored manually forced clothing after a diver changes back, including after saving during the trip.
- Fixed divers setting out in ordinary clothes or staying ashore after an earlier attempt was refused. Snorkeling and spearfishing now retry independently.
- Stopped spearfishers from claiming dive apparel from storage when they have no spear and cannot fetch one.

## 2026-12-01

Version 0.3.0.

### Added

- Colonists now change into dive gear they carry in their inventory when they set out to spearfish or snorkel. The clothes it replaces go into the inventory, and they change back once they are ashore and no longer on a trip. A spearfisher equips a carried spear or speargun the same way and gets their own weapon back afterwards. Divers no longer need to wear a wetsuit or hold a spear all day.
- Added the **Spearfishers fetch dive gear** option, on by default. Before a trip, a colonist on Spearfishing work collects a spear and any dive gear they lack from storage, one piece at a time and the best first, and keeps it in their inventory. They ignore their outfit policy when fetching, so leave dive gear out of the policy if you don't want it worn all day. Snorkelers never fetch gear.

### Changed

- With the fetch option on, a colonist on Spearfishing work no longer needs a spear in hand to go fishing. Turn the option off to choose your divers by handing out spears, as before.
- A diver who changed into carried gear and is drafted or interrupted at sea now leaves the catch on the ground when they reach land, where haulers collect it. They no longer unload their whole inventory into storage, so their clothes and gear stay with them.

## 2026-11-30

Version 0.2.0, released on a new Workshop page. It includes every change since 0.1.0.

### Changed

- **Soft surf** is now on by default. If you never changed the setting, it turns on after this update. On a Waves version it hasn't been tested with, it still stays off until you tick it.
- The open-sea swell is now its own **Swell** option under Soft surf, off by default. It shows in the settings only while Soft surf is ticked. With it off, soft surf draws the see-through veil, foam and rollers only.
- Soft surf is now tested on Waves 1.5.1, so it applies there without ticking it again.

## 2026-11-26

### Changed

- Soft surf now reads the shore from Waves' public shore layout, so it needs Waves 1.5.0 or later. On an older Waves soft surf stays off, with one log warning, and the rest of the mod works as before.

## 2026-11-23

### Changed

- Redrew the **Restore sea floor** icon and designation mark as flat coral and kelp symbols.
- Redrew the **hatchery** as a round fish tank. Fish swim slowly round the feeder in the middle, some near the surface and some deeper down. They stop when the game is paused.

## 2026-11-22

### Added

- With Biotech, added three diving genes in a new Diving gene category, each with its own icon in vanilla's gene style. They come in genepacks for your own xenotypes. Without Biotech none of them loads.
  - **Nictitating membrane.** Complexity 1, metabolism −1, drawn as an eye above waves. A carrier sees fish under water as well as through a glass mask, for +20% dive success with no gear. It doesn't add to a mask, so a low-volume mask takes a carrier to 135%, the same as anyone wearing one.
  - **Gills.** Complexity 2, metabolism −2, drawn as gill arches. A gilled diver rests 40% less at the surface between spear dives, as with a rebreather, so they make more dives in an hour. It adds to a snorkel or rebreather, down to the shortest rest of 25%. Snorkeling is unchanged.
  - **Enlarged spleen.** Complexity 1, metabolism −1, drawn as a spleen with rising air bubbles. It gives +50% breath hold, so dives and freedives last half as long again.
- Added the **breath hold** stat, which loads with or without Biotech. It makes each spearfishing dive and snorkeling freedive last longer, and other mods can raise it. It shows on a pawn only when it isn't 100%. A diver who holds their breath longer still comes up early enough to keep the Rest and warmth for the swim home.
- With Endless Horizon on RimWorld 1.7, added reef and kelp past the map edge, and soft surf there too while it's on. Patches that reach the edge continue across it, and the sea floor further out gets reef and kelp by the map's own rules, the same on every load. It uses Endless Horizon's public API, so it needs Endless Horizon 1.0.0.4 or later. On an older version, or after an error, everything stops at the map edge as before, with one log warning.

### Changed

- Raised the required RimWorld: Waves version to 1.3.3. On lakes and rivers, the dive shadow and fish draw over Living Waters' murky veil only on Living Waters 1.4.2 or later.
- The spearfishing zone tool and the zone's **Expand zone** button have their own icon, a fish across a spear, in place of vanilla's growing-zone plant.
- New spearfishing zones are tinted in faint blues and teals instead of vanilla's fishing-zone oranges, which looked green over the water.

### Fixed

- Divers with webbed phalanges now plan their swim home at their real speed. Waves lets them cross deep water faster, but dive trips planned for the normal pace, so they turned back early and caught less.

## 2026-11-21

### Added

- Added the **Soft surf** setting, off by default. Ticked, it hides Waves' own sea surf and draws a softer one: a see-through veil that the reef, kelp, fish and divers show through, gentle swell on the open sea, foam just behind each breaking wave, and rollers that slow and bunch up as they reach the beach. Lakes and rivers keep Living Waters' look. The setting takes effect at once in a running game. It changes nothing in Waves' files, so with it off Waves looks exactly as it ships.
- Added fallbacks that bring back Waves' own surf when soft surf can't safely run. On a Waves version soft surf hasn't been tested with, it stays off and the setting names that version. Ticking it there turns it on for that Waves version only. If soft surf runs into a problem during play, it turns itself off for the session, shows one message, and tries again the next time the game starts. If Waves lacks something soft surf needs, the setting is greyed out with the reason.
- Added a stringer on divers carrying catch. It hangs at the hip on land and trails beside a swimmer in the water, with more fish on it as it fills. It stays on the way home until the diver drops the catch, and the **Dive visuals** setting doesn't hide it.
- Added a catch animation under the water. The speared fish rides on the spear tip ahead of the dive shadow until the diver comes up, then flips over at the surface. It looks like the dive shadow and the other fish, and fades with depth the same way.

### Changed

- Changed the dive shadow and fish over deep lakes and rivers to fade less, so they stay visible over deep fresh water. With Living Waters they now draw over its lake ripples, gusts and sun glints, which used to hide them. The sea looks the same as before.
- Changed the dive shadow to turn about the middle of the body instead of pivoting on its head, and to roll round slowly when the diver is nearly still.

## 2026-11-20

### Changed

- Redrew the hatchery to sit with vanilla's production buildings: an open steel tank of water and fry beside a pump and feed cabinet, seen from the same angle as the biofuel refinery, with no base plate and no square shadow under it.
- Redrew the artificial reef with clean, even steel bars and plain shading, in its built, half way and nearly reef stages. As it grows, the frame now darkens evenly toward the reef instead of breaking into blotches.

## 2026-11-18

### Added

- Added the artificial reef, a steel frame built on bare sea floor from the Misc tab for 40 steel, after the Spearfishing and Smithing research. A constructor swims out to build it. Over 15 days it crusts over in three visible stages, then the frame disappears and its cell becomes reef, with no steel back. It never spreads. It goes only on ocean floor that is not already reef or kelp.
- Added habitat restoration. The **Restore sea floor** order in the Orders tab marks bare sea floor and needs the Spearfishing research. A colonist on Spearfishing work, with no spear, swims to a marked cell beside reef or kelp and moves cuttings onto it using Plants, and the cell becomes the same kind of floor. Marked cells further out wait until restoration reaches them. Each restored cell then spreads to one marked bare cell beside it about every 15 days. Natural reef and artificial reef never spread.
- Added the hatchery, a powered 2x2 building in the Production tab for 100 steel and 2 components, using 120 W while it has feed and fry to raise, after the Spearfishing and Electricity research. Haulers fill it with hay, kibble or raw plant food, and it fills a pail of 30 fry every 3 days from 240 feed. A hauler releases the fry into the sea, lake or river chosen with **Choose water**, and they join its fish stock at once, never past capacity. A message reports each release and any fish lost to a full water. With Odyssey, a release raises Odyssey's fish population by the same share.
- Added two threat events, urchins and invasive predators, as small Misc storyteller events with a letter naming the water. Each needs fish stock management on and its own setting, **Urchin events** or **Invasive predator events**, both on by default and greyed out while management is off. Neither fires in the first 15 days, within 30 days of the last of its kind, or while one of its kind is active on the map, and each comes about once a year per map. Threats only slow regrowth and never take fish from the stock or lower capacity.
- Added urchin barrens. An urchin outbreak strikes only the sea, where reef or kelp shows, and grazes a connected patch of 10 to 20 reef and kelp cells. Barren cells look pale and drained, with small dark urchins, and they stop counting toward their water's reef share and lose reef's catch bonus. The barren grows by one reef or kelp cell beside it every 3 days.
- Added culling urchins as Spearfishing work. A diver with no order and no spear swims to a barren cell and works for about 7 seconds, using and training Melee. The job comes before trips and restoring, and pacifists can't do it. A culled cell shows bare sea floor and gets its reef or kelp back 5 days later. Culling the last barren cell ends the outbreak with a letter, and the culled cells keep their own 5 days. **Restore sea floor** refuses a culled cell, saying it is already growing back. Barren cells under a bridge or landfill can't be culled or spread, and get their reef or kelp back when the outbreak ends.
- Added invasive predators: lionfish at sea and snakeheads in lakes and rivers. An outbreak gives one body of fishing water a predator count, starting at about a tenth of its maximum of one predator per 24 fish of capacity (100 for a full sea) and nearing the maximum over about a season. The count cuts the water's regrowth by up to half, in proportion to the count, after the reef and kelp boost. Each fish a diver catches in that water is a predator with a chance of the count over its maximum, and each predator caught lowers the count by one and lands like any other catch. A letter says when the last one is culled. Odyssey's line fishing doesn't cull them.
- Added a line to the zone's inspect panel while its water has predators, such as "Invasive lionfish: 40, cutting regrowth by 20%", and a line about the cut in the regrowth tooltip.

### Changed

- Changed reef and kelp to speed up their water's regrowth while fish stock management is on. Regrowth is multiplied by 1 plus the share of the water's cells that are reef or kelp, so water that is all reef regrows twice as fast. The base rate is lower, so a sea with typical natural reef still regrows at most about 60 fish a day. Seas with less reef than usual regrow a little slower than before and seas with more regrow faster. Flat regrowth with fish stock management off is unchanged.
- Changed the regrowth tooltip in the zone's inspect panel to show the base regrowth and how much reef and kelp add.
- Changed the **Fish stock management** setting to also cover the artificial reef, habitat restoration and the hatchery. Turning it off hides the reef and hatchery from the Architect menu, cancels their blueprints and unfinished frames with the usual refund, clears Restore sea floor marks, pauses reef growth and restoration spreading, and leaves built hatcheries idle. Floor that has already become reef stays reef.
- Changed turning off **Fish stock management** to also end any urchin or predator outbreak at once, with no letter. Barren and culled cells get their reef or kelp back and the predator count drops to zero. Turning it back on brings no outbreak back. Turning off a threat's own setting does the same for that threat.
- Changed the Workshop page, README and mod description to describe fish recovery, the two threats and what turning fish stock management off removes.
- Changed kelp to sway in the swell: the forest bends along the current with a quick push and a slow drain, as a swell rolling through it, and deep kelp moves less than shallow.
- Changed the dive art in lakes and rivers to draw over Living Waters' water veil, so divers, their shadows and fish show there as they do at sea.
- Changed item and research descriptions to name the research each item needs in the same way, the research description to list what else it opens, and the Spearfishing work type to mention restoring sea floor and culling urchins. The **Dive visuals** setting's tooltip now says it also turns off the face-down look and the dive sounds.
- Renamed the mod to Wild Waters: Spearfishing, the first mod in the Wild Waters series. Its packageId changed from `kylemhb.spearfishing` to `kylemhb.wildwaters.spearfishing`.

## 2026-11-17

### Added

- Added industrial and spacer diving gear, unlocked by vanilla research with no new research projects. Each item also needs the Spearfishing research, and its description says what unlocks it.
  - Machining: the band speargun and the low-volume mask, made at the machining table.
  - Biofuel refining: plastic fins, the neoprene wetsuit and the foam buoy, made at a tailor bench, and the dry snorkel, which also needs Machining and is made at the machining table.
  - Advanced fabrication: the pneumatic speargun, long carbon fins and the rebreather, made at the fabrication bench.
  - Recon armor: the thermal wetsuit, made at the fabrication bench.
- Added the band and pneumatic spearguns, with dive power 1.0 and 1.15 against the steel-tipped pole spear's 0.85. Speargun dives use and train Shooting. In a fight a speargun fires one hard shot at 5 or 6 cells, reloads slowly and needs no ammo.
- Added plastic fins and long carbon fins, which raise swim speed by 40% and 60% against the wooden fins' 25%. Swimmers tire more slowly in each pair than in the pair below.
- Added the low-volume mask, which raises dive success by 35% against the glass mask's 20%.
- Added the dry snorkel and the rebreather, which make snorkeling more enjoyable and longer than the wooden snorkel and cut a spear diver's rest at the surface between dives by a quarter and by 40%. The rebreather takes the snorkel's place and is worn with a mask.
- Added the neoprene and thermal wetsuits, which let divers work water down to -5 °C and -20 °C, against the basic wetsuit's 5 °C.
- Added the foam buoy, which holds 10 fish on the stringer against the wooden buoy's 8, weighs less and keeps an exhausted diver afloat in the same way.
- Added shark encounters. At most once per trip, on a random dive over deep ocean, a shark may bite the diver, take the whole catch and leave, and the diver heads home. A diver holding a speargun may drive it off on a Shooting check and keep the catch. Sharks never come in shallow ocean, lakes or rivers, or while snorkeling, and the shark is a shadow drawn in the water, never an animal. A message reports each bite or drive-off.
- Added the **Shark chance per trip** setting, from 0 to 20% with a default of 1%. Setting it to 0 turns sharks off.
- Added the **Fish stock management** setting, on by default. With it on, fish regrow fastest when the water is about half full and slowly when it is nearly empty or nearly full, never below 0.25% of capacity a day, and the zone's inspect panel shows how many fish its water regrows a day, with a tooltip. With it off, the water regrows a flat 2.5% of its capacity a day and divers stop at a quarter. Switching it keeps every body of water's fish.
- Added a fish-down limit to each spearfishing zone while fish stock management is on. Divers stop when the water falls below it. It is half by default, and the zone's buttons move it from 10% to 90% in 10% steps. Zones on the same water keep their own limits, and the inspect panel shows the limit and says when the water is below it.

### Changed

- Changed the wooden fins and the basic wetsuit to raise Waves' own swimming stamina and insulation in cold water, so they combine with swim gear from other mods. Spearfishing now needs RimWorld: Waves 1.3.0 or later.
- Changed the fish stock to belong to each body of water. The sea, each deep lake and each deep river has one stock, shared by every spearfishing zone on it, so painting more zones adds no fish. Water holds one fish per cell, up to 2400, and a full coastal sea regrows at most about 60 fish a day. A catch lowers the whole body's stock instead of the water around the dive spot. Landfill, bridges and other terrain changes reshape the water without refilling it. Saves from before this change start every body of water full.
- Changed reef and kelp to make dives succeed more often instead of holding more fish. Dives over them succeed half again as often as over bare floor, and divers head for them when they can reach them. Deep water no longer holds more fish than shallow.
- Changed the catch rate to about half. A skilled diver with starting gear lands about 15 fish per 8 hours of trips, and about 45 with the best gear.
- Changed harder difficulties to lower the catch chance, as they lower Odyssey's fishing yield. The chance falls by a tenth on Blood and dust and by a fifth on Losing is fun.
- Changed Odyssey support to share the fish both ways. A catch by either spearfishing or line fishing lowers both populations by the same share, so line fishing the water empty stops divers too. A lake where Odyssey placed no fish stays fishable by divers.
- Changed the Workshop page, README and mod description to list every item with its tier, research and bench, to describe sharks and the shark setting, and to describe the shared fish stock, fish stock management and the fish-down limit.

### Fixed

- Fixed the Workshop page and README, which said the glass mask keeps divers down longer. With Waves' Rest drain a skilled diver's dive is cut short first, so masks are described by their catch bonus alone.

## 2026-11-16

### Added

- Added kelp forests beside the reef on new coastal maps. Kelp holds as many fish as reef. Coasts colder than 15°C on average get brown kelp, coasts from 15 to 22°C get olive kelp, and warmer coasts keep reef alone. Existing maps are unchanged.
- Added swim, dive and bubble sounds made from retuned RimWorld sounds: a quiet stroke while swimming at the surface, a splash going under and coming up, and soft bubbles in time with the dive bubbles. They play for pawns in view and follow the dive visuals setting.

### Changed

- Changed the dive shadow to the shape of a pawn seen from behind, about a pawn's size at the surface. Its edge is crisp over shallow water and softer over deep water.
- Changed the shoal fish edges to follow the water's depth, crisp over shallow water and softer over deep water. A fish crossing into deeper or shallower water now changes its size, fade and blur over half a second instead of at the cell edge.
- Changed shoal fish to swim on their own instead of turning with the shoal as one block. Each fish faces the way it swims and keeps to a believable speed, so a turning shoal bends. When a diver comes close, each fish darts away on its own line before the shoal regroups.

## 2026-11-15

First release, version 0.1.0, for RimWorld 1.6 and 1.7. Requires Harmony and RimWorld: Waves.

### Added

- Added the spearfishing zone, which goes on sea, deep lake and deep river water that Waves lets colonists swim in, with its fish stock and capacity in the inspect panel. The zone tool says why it refuses a cell: land, too shallow, frozen, toxic, marsh or under a cave roof.
- Added a fish stock that belongs to the water. Reef and deep water hold more fish, lakes and rivers hold fewer than the sea and have no reef, a catch lowers the stock around the dive spot, and fished-out water recovers over about five days.
- Added reef under the water, placed in coastal ocean when a new map is generated. Each map keeps reef in its own per-cell grid, and the sea floor stays ordinary ocean.
- Added the Spearfishing work type. Divers with a spear swim out and dive for 20 to 60 seconds at a time at normal game speed, longer as their skill grows. A tired diver cuts the dive short. Under the water they swim about the zone and come up where the dive ends. They keep their catch on a stringer and leave raw fish on the shore for haulers. They head home when the stringer is full, the zone runs low, or before Rest or the cold become dangerous, and a drafted diver keeps the catch. In a zone that reaches far out to sea, divers fish the part they can safely swim home from.
- Added the wooden pole spear, wooden fins and wooden buoy, which need no research, and the Spearfishing research, which unlocks the steel-tipped pole spear, the glass mask, the snorkel and the basic wetsuit.
- Added snorkeling as a recreation activity. Colonists swim out to swimmable sea, lake or river water near shore, float, freedive now and then, drifting under the water and coming up somewhere new, and swim home, with no gear, zone, spear or catch, so pacifists can snorkel too.
- Added the snorkel, which gives 35% more recreation while snorkeling and stretches a session from 1 hour to 1.6 hours.
- Added the Swimming recreation type for snorkeling and work trips. Work dives give a little of it, and recreation holds level while a work diver is in the water.
- Added dive visuals. A diver vanishes under the water during a dive and a catch shows a small burst. Shoals of fish shadows, shaped by species, swim around anyone in the water, with fewer fish where the water is fished out. A spearfisher sneaks up on a shoal, which scatters when they get close and regroups nearby, and snorkelers get circled. Their own shadow sinks and fades under the surface, stays larger and darker over shallow water near the shore, and turns to face the way they swim. A snorkeler vanishes the same way on a freedive. Snorkelers and divers resting at the surface are drawn face down, showing the back of the head with the mask strap and snorkel. A mod setting turns all of these off.
- Added removal-safe saves. The mod saves spearfishing zones outside RimWorld's zone list and saves a diver's current job as a vanilla wait job. A save then loads without the mod with its sea, stockpiles and other zones intact, and shows only one-time missing-def errors.
- Added optional support for Odyssey, whose fish species and fish population catches use, and for Dubs Bad Hygiene, where time in the sea on a trip or while snorkeling counts as a wash.

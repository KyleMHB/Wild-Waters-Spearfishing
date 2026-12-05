# Wild Waters: Spearfishing Devlog

<!-- Agent read route: read the newest entries; find others by searching `^## ` headings or `Post: not drafted`. -->

## 2026-12-01: Fixed changing into and out of dive gear

- Kind: mistake-fixed
- What changed: Divers keep their manual clothing choices when they change back. They can use packed gear as soon as a trip becomes viable, and workers without access to a spear leave dive apparel in storage.
- What was wrong: A dive could clear a forced clothing choice. A failed trip could keep packed gear out of use for an hour, and a worker with no available spear could claim the colony's only wetsuit.
- Before: `b70d06a:Source/Gear/DiveKit.cs`
- Asset: not built
- Post: not drafted

## 2026-12-01: Divers change into dive gear they carry

- Kind: milestone
- What changed: A colonist setting out to spearfish or snorkel changes into the dive gear in their inventory, and changes back once ashore and off the trip. A spearfisher swaps to a carried spear or speargun the same way. With the Spearfishers fetch dive gear option (on by default), a colonist on Spearfishing work first collects a spear and any missing gear from storage.
- What was wrong: Gear counted only while worn and the spear only in hand, so a diver wore the wetsuit and held the spear all day.
- Before: none (new).
- After: no capture yet. The `spearfishing-dive-kit` batch plays the change, the fetch and the change back but records nothing for a post.
- Asset: not built; best fit is a clip of one colonist walking to the shore in their own clothes, changing at the waterline, diving, and changing back on the beach
- Post: drafted (`work/posts/2026-12-01-carried-dive-gear/post.md`)

## 2026-11-23: Fish swimming in the hatchery tank

- Kind: before-after
- What changed: The hatchery is the author's own round tank, with a school of fish circling the feeder at two depths. Deeper fish slip under the rim and behind the feeder.
- What was wrong: The F4 hatchery (tank and cabinet) was a still image with empty water.
- Before: `art/hatchery/HatcheryF4.png`, approved 2026-11-20.
- After: `art/nursery-tank/preview.webp`; in game, the `deployed-close` still of run `20261123-232635-spearfishing-nursery-look-s1` (the run's recording did not start, so no in-game clip).
- Asset: not built
- Post: not drafted

## 2026-11-23: Flatter restoration symbols

- Kind: before-after
- What changed: The Restore sea floor button and cell mark use matching flat coral and kelp symbols.
- What was wrong: The author said the icons were "3d isntead of flat" and the unused diver's hand candidate was mangled.
- Before: `art/restoration/Restoration-A-cutting-and-arrow-Icon.png` and `Restoration-A-cutting-and-arrow-Mark.png`, approved 2026-11-18.
- After: `art/restoration/flat-candidates/C-Icon.png`, `C-Mark.png` and `work/contact-sheets/restoration-flat-ingame.png`, selected 2026-11-23.
- Asset: not built
- Post: not drafted

## 2026-11-22: Reef, kelp and soft surf past the map edge

- Kind: before-after
- What changed: With Endless Horizon, reef and kelp patches carry on across the map border, and more reef and kelp lie further out by the same rules. With soft surf on, its veil, foam, rollers and swell carry on past the edge too.
- What was wrong: Reef and kelp stopped in a straight line at the map border. With soft surf on, the sea beyond the edge had no surf at all, so the coast changed look on that line.
- Before: Endless Horizon's edge with Spearfishing before branch `horizon-edge` (no capture kept).
- After: the horizon batch's edge screenshots from runs `20261122-185602-spearfishing-horizon-s1-fc2c01bc` (reef), `20261122-184456-spearfishing-horizon-s1-61458806` (veil, foam and rollers) and `20261122-190318-spearfishing-horizon-s1-e0304783` (swell), 2026-11-22.
- Asset: `work/posts/2026-11-22-horizon-edge/edge.png` (the soft-surf-on shot, map border dashed)
- Post: drafted (`work/posts/2026-11-22-horizon-edge/post.md`)

## 2026-11-22: A fish-and-spear zone icon

- Kind: before-after
- What changed: The spearfishing zone button in the architect's Zone tab, and the zone's Expand zone button, show the mod's own pole spear on a diagonal with a raw fish across it.
- What was wrong: Both buttons borrowed vanilla's growing-zone plant, so the spearfishing zone looked like a farm. The author's words on 2026-11-22: "the actual gizmo for it should be a fish and spear icon instead of a plant icon".
- Before: `e1c6ee3:Source/Zones/Designator_ZoneAdd_Spearfishing.cs`, which loads vanilla's `UI/Designators/ZoneCreate_Growing`.
- After: `work/zone-icon/zone-architect.png` and `zone-gizmos.png` (main checkout), from run `20261122-114533-spearfishing-zone-s1-7178f170`, 2026-11-22.
- Asset: not built
- Post: not drafted

## 2026-11-22: Balance

- Kind: announcement
- What changed: Nothing new in the build. The post explains how divers are kept from emptying the water: one shared fish stock per body of water, regrowth fastest at half full and faster over reef and kelp, a per-zone fish-down limit (half by default, 10% to 90%), Odyssey's line fishing sharing the same fish, and the simpler mode with fish stock management off.
- What was wrong: Nothing. A player asked on Discord whether spearfishing uses Odyssey's fishing job and whether divers fish forever; the author asked for a follow-up post called "Balance".
- Asset: not made yet; best fit is a capture of a selected sea zone with its inspect panel and the fish-down limit buttons
- Post: drafted (`work/posts/2026-11-22-balance/post.md`)

## 2026-11-21: The game tests itself

- Kind: milestone
- What changed: About 190 automated checks run inside the game. Each one builds its own small scene (a pond, a diver, a zone), plays it out and checks the result. They cover dive trips, catch rates, sharks, cut-short dives, removing the mod from a running save, maps without sea, and Odyssey, Living Waters and Dubs Bad Hygiene. A full run takes about 4 minutes and gates merges to main. 1,003 runs were made from 15 to 21 Nov.
- What was wrong: Nothing was broken. The author chose a technical post after several animation posts, and asked to leave art out of it: "maybe dont use art as the testing showcase its a notoriously touching subject with AI".
- Asset: `work/posts/2026-11-21-testing/test-runs-grid.png`, one labelled screenshot per gameplay batch
- Post: drafted (`work/posts/2026-11-21-testing/post.md`)

## 2026-11-21: Divers carry their catch on a stringer

- Kind: milestone
- What changed: A diver carrying catch shows a cord stringer at the left hip, with more fish on it as it fills (a few, about half, full). In the water it trails at the swimmer's left side; under the water it hides with the pawn. It stays drawn on a swim home that ends at sea, until the fish are dropped.
- What was wrong: The catch was only numbers on the trip, so on screen nothing showed fish piling up. The gallery video review asked for it, and the author picked the cord loop from three candidates.
- Before: none (new).
- After: `work/contact-sheets/stringer-in-game.png` (main checkout, run `20261121-114226-spearfishing-stringer-look-s1-71e1a3fe`), candidates on `work/contact-sheets/stringer.png`.
- Asset: `work/posts/2026-11-21-stringer/stringer.mp4` and `stringer.png` (main checkout), with `work/contact-sheets/stringer-in-game.png` for the stages
- Post: posted 2026-11-21 in the mod's Discord thread with `stringer.mp4` (draft `work/posts/2026-11-21-stringer/post.md`)

## 2026-11-21: A catch you can see

- Kind: before-after
- What changed: When a diver spears a fish under the water, the fish rides on the spear tip ahead of the dive shadow until the diver comes up, then flips over at the surface. It is drawn like the other fish, dark and fading with depth.
- What was wrong: A catch was a small burst that was easy to miss, and in the gallery video the catch moment showed only the faint shadow. The first riding fish was pale; the author: "fish rides are great but the should be dark shadows not light", then of the dark version: "It should match the shadow of the diver and the other fish".
- Before: `work/clips/readability-03-catch-looks.mp4` (the old burst and the options, 2026-11-21) and `work/clips/readability-03-fish-rides-freshwater.mp4` (the fixed dark look), main checkout.
- After: `work/clips/readability-03-fish-rides-matched.mp4` (main checkout, run `20261121-122201-spearfishing-catch-look-s1`, deep lake with Living Waters).
- Asset: not built
- Post: not drafted

## 2026-11-21: Divers show on deep lakes

- Kind: mistake-fixed
- What changed: Over deep lakes and rivers the dive shadow and fish fade less, and with Living Waters they draw over its lake ripples and sun glints, so a diving lake no longer looks empty. The sea is unchanged.
- What was wrong: On deep Living Waters lakes the shadow and fish faded so far, under the lake's surface sparkle, that a diving lake looked empty while rivers read clearly.
- Before: `work/contact-sheets/readability-02-depth-fade.png`, "Before" column (main checkout).
- After: `work/contact-sheets/readability-02-depth-fade-lw.png`, "Over surface" column (main checkout).
- Asset: `work/contact-sheets/readability-02-depth-fade-lw.png`
- Post: not drafted

## 2026-11-20: A cleaner artificial reef

- Kind: before-after
- What changed: The artificial reef keeps its top-down steel frame, with even bars that meet cleanly at the rings and plain flat steel. As it grows it darkens evenly toward the reef.
- What was wrong: The first frame (2026-11-18) had lumpy, streaked bars of uneven width, blobs at the corners, and blotchy growth stages. The author tried three-quarter redraws, then chose the original layout: "I prefer the old one clean it up like we did for g2", and "can you remove the overly complex shading?".
- Before: run `20261120-212531-spearfishing-reef-look-s1-d2de0a9c`, the `deployed-deep-*` stills (the shared harness's `work/userdata/spear/SpearfishingTests/`, which its `prune` command can delete).
- After: the same run's `C2-deep-*` stills.
- Asset: `work/contact-sheets/artificial-reef-c2-ingame.png` (main checkout), with the candidates in `artificial-reef-redraw-preview.png`
- Post: not drafted

## 2026-11-20: The hatchery stands on the ground

- Kind: before-after
- What changed: The hatchery is an open steel tank of water and fry beside a pump and feed cabinet, drawn from vanilla's three-quarter angle with tops and front faces, light steel, muted water and copper pipe, like the biofuel refinery beside it.
- What was wrong: The first approved art (2026-11-18) was a round teal pool on a dark rounded plate, seen straight down. The author's reasons on 2026-11-20: it looked like an app icon, it had no height, it was too clean, and the water was too bright.
- Before: run `20261120-195352-spearfishing-nursery-look-s1-0b8814a8`, the `deployed-*` stills (the shared harness's `work/userdata/spear/SpearfishingTests/`, which its `prune` command can delete).
- After: the same run's `F4-*` stills, beside vanilla's refinery and paste dispenser.
- Asset: `work/contact-sheets/nursery-f4-ingame.png` (main checkout), with the candidates in `nursery-candidates-ingame.png`
- Post: not drafted

## 2026-11-18: Three days of the dive

- Kind: before-after
- What changed: The diver is filmed on a generated Waves coast at normal game speed. They wade out, swim face down with the spear at their side and dive, and their shadow shows on the sea floor among the fish and kelp.
- What was wrong: In the first working version (2026-11-15) the diver simply vanished and popped back up in a square test pond, with a few faint dots for fish. A day later there was a shadow, a ripple and shoals, still on a test pond. The first promo was sped up, on painted ponds, with the zone drawn over the water. The author's words on 2026-11-16: "Show it in 1x speed in the game its way to fast.", "Show it in the natural bodies of water of waves and living water not square ugly ponds" and "First hide the zone, it makes the video look ugly".
- Before: copies of two recorded test runs in `work/devlog/dive/`. First take: `2026-11-15-first-take.mp4` (run `20261115-190706-spearfishing-visuals-s1`, 19:07, five minutes after `f68afab`). Day two: `2026-11-16-day-two.mp4` (run `20261116-114702-spearfishing-visuals-s1`). Stages between: the other `*-spearfishing-visuals-s1` runs from those two days under the shared harness's `work/userdata/spear/SpearfishingTests/`, which its `prune` command can delete, and the four promo takes in `work/ticket-31*/` (2026-11-16).
- After: `work/promo/footage/diver/clip.mp4`, 8.5 to 18.5 s (filmed 2026-11-18 from `622f94c`).
- Asset: `work/discord/dive-before-after.mp4` and `work/discord/dive-before-after.png`
- Post: drafted (`work/discord/dive-before-after.md`)

## 2026-11-16: Shoal fish swim on their own

- Kind: before-after
- What changed: Each fish in a shoal keeps its own position and heading, swims toward its place at a capped speed and faces the way it travels. When a diver comes close, each fish flees on its own jittered line and the shoal fans out, then regroups.
- What was wrong: The first shoals (2026-11-16, `0de74bf`) placed every fish at a fixed slot rotated around the lead fish. When the leader turned, the whole shoal pivoted as one block: fish near the leader looked right, edge fish swept round far too fast and moved sideways. The author's words on 2026-11-16: "The whole scool pivots on an axis."
- Before: test run `20261116-050205-spearfishing-visuals-s1`, 22.5 to 24.4 s (05:02, first shoal code). The recording lives under the shared harness's `work/userdata/spear/SpearfishingTests/`, which its `prune` command can delete; a cropped copy is `work/posts/2026-11-18-shoals/src-050205.mp4`.
- After: test run `20261116-114702-spearfishing-visuals-s1`, 22.5 to 24.4 s (ticket 32's approval run, same seed and pond); cropped copy `work/posts/2026-11-18-shoals/src-114702.mp4`.
- Asset: `work/posts/2026-11-18-shoals/shoal-before-after.mp4` and `shoal-before-after.png` (the scatter at the pond's edge); `shoal-open-water.mp4` and `shoal-open-water.png` (a turn in open water, before 4.8 to 7.6 s, after 2.0 to 5.2 s)
- Post: drafted (`work/posts/2026-11-18-shoals/post.md`), with a section for Waves' author (2026-11-22) offering the fix, since Waves' shoals pivot the same way

using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace Spearfishing;

// What a pawn changed out of and into for a sea trip, so they can change back. Saved with the map (MapComponent_FishStock):
// the things are in the pawn's own apparel, equipment and inventory, so these are references only.
public class DiveKitRecord : IExposable
{
    public Pawn pawn;
    // Ordinary apparel and the ordinary weapon, now in the inventory.
    public List<Thing> stowed = new();
    public List<Apparel> stowedForced = new();
    // Dive gear put on from the inventory, and the spear if it came from there too.
    public List<Thing> worn = new();
    public Thing spear;
    // A catch carried in the inventory after a trip that ended at sea, dropped ashore on changing back.
    public List<ThingDef> fishDefs = new();
    public List<int> fishCounts = new();

    public void ExposeData()
    {
        Scribe_References.Look(ref pawn, "pawn");
        Scribe_Collections.Look(ref stowed, "stowed", LookMode.Reference);
        Scribe_Collections.Look(ref stowedForced, "stowedForced", LookMode.Reference);
        Scribe_Collections.Look(ref worn, "worn", LookMode.Reference);
        Scribe_References.Look(ref spear, "spear");
        Scribe_Collections.Look(ref fishDefs, "fishDefs", LookMode.Def);
        Scribe_Collections.Look(ref fishCounts, "fishCounts", LookMode.Value);
        if (Scribe.mode != LoadSaveMode.PostLoadInit) return;
        stowed ??= new List<Thing>();
        stowedForced ??= new List<Apparel>();
        worn ??= new List<Thing>();
        fishDefs ??= new List<ThingDef>();
        fishCounts ??= new List<int>();
        stowed.RemoveAll(t => t == null);
        stowedForced.RemoveAll(t => t == null);
        worn.RemoveAll(t => t == null);
    }
}

// Dive gear carried in the inventory (the user, 2026-12-01). A pawn about to set out on a sea trip puts on the dive gear they
// carry and, for spearfishing, equips a carried spear; the clothes and weapon this displaces go into the inventory. They change
// back once they stand on dry land and are no longer on a trip. A spearfisher also collects missing gear from storage first
// (a setting); a snorkeler never does. All of it is instant and uses no job of its own: the givers change the pawn in as they
// hand out the trip, and the map component changes them back.
//
// Dive gear is the apparel this mod defines. A spear is any weapon with dive power.
public static class DiveKit
{
    public const int CheckInterval = 60;

    public static bool FetchOn => SpearfishingMod.Settings.fetchDiveGear;

    public static bool IsDiveGear(ThingDef def) => def.IsApparel && def.modContentPack == SpearfishingMod.Pack;

    private static bool IsSpear(Thing thing) => thing.def.IsWeapon && thing.GetStatValue(SpearfishingDefOf.Spearfishing_DivePower) > 0f;

    // The best spear in the pawn's inventory that they may equip, or null.
    public static ThingWithComps PackedSpear(Pawn pawn)
    {
        ThingOwner<Thing> held = pawn.inventory?.innerContainer;
        if (held == null || pawn.equipment == null || pawn.WorkTagIsDisabled(WorkTags.Violent)) return null;
        ThingWithComps best = null;
        float bestPower = 0f;
        for (int i = 0; i < held.Count; i++)
        {
            if (held[i] is not ThingWithComps weapon || !IsSpear(weapon) || !EquipmentUtility.CanEquip(weapon, pawn)) continue;
            float power = weapon.GetStatValue(SpearfishingDefOf.Spearfishing_DivePower);
            if (power <= bestPower) continue;
            best = weapon;
            bestPower = power;
        }
        return best;
    }

    public static bool SpearAtHand(Pawn pawn) => SpearfishingUtility.Spear(pawn) != null || PackedSpear(pawn) != null;

    // Whether a trip is likely enough to change or fetch gear for: a zone worth a dive and a pawn willing to fish. Rest and
    // the cold are left out, since gear changes both.
    public static bool WorthGearingUp(Pawn pawn)
    {
        if (!OdysseyFish.WillingToFish(pawn)) return false;
        foreach (Zone zone in pawn.Map.zoneManager.AllZones)
            if (zone is Zone_Spearfishing { WorthADive: true }) return true;
        return false;
    }

    public static DiveKitRecord RecordOf(Pawn pawn)
    {
        List<Map> maps = Find.Maps;
        for (int m = 0; m < maps.Count; m++)
        {
            List<DiveKitRecord> kits = MapComponent_FishStock.Of(maps[m])?.DiveKits;
            if (kits == null) continue;
            for (int i = 0; i < kits.Count; i++)
                if (kits[i].pawn == pawn) return kits[i];
        }
        return null;
    }

    private static bool CanPutOn(Pawn pawn, Apparel gear) =>
        gear.PawnCanWear(pawn) && ApparelUtility.HasPartsToWear(pawn, gear.def) && EquipmentUtility.CanEquip(gear, pawn);

    private static readonly List<Apparel> packed = new();
    private static readonly List<Apparel> conflicts = new();

    // Puts on the carried dive gear, best first, and for a spearfisher equips a carried spear if none is equipped. Carried gear
    // never displaces dive gear already worn, or locked apparel. True if anything changed.
    public static bool ChangeIn(Pawn pawn, bool withSpear)
    {
        ThingOwner<Thing> held = pawn.inventory?.innerContainer;
        MapComponent_FishStock component = pawn.Spawned ? MapComponent_FishStock.Of(pawn.Map) : null;
        if (held == null || pawn.apparel == null || component == null || pawn.Faction != Faction.OfPlayer)
            return false;
        DiveKitRecord record = RecordOf(pawn);
        bool changed = false;
        packed.Clear();
        for (int i = 0; i < held.Count; i++)
            if (held[i] is Apparel gear && IsDiveGear(gear.def) && CanPutOn(pawn, gear)) packed.Add(gear);
        packed.SortByDescending(g => g.MarketValue);
        BodyDef body = pawn.RaceProps.body;
        foreach (Apparel gear in packed)
        {
            conflicts.Clear();
            bool blocked = false;
            foreach (Apparel on in pawn.apparel.WornApparel)
            {
                if (ApparelUtility.CanWearTogether(on.def, gear.def, body)) continue;
                blocked |= IsDiveGear(on.def) || pawn.apparel.IsLocked(on);
                conflicts.Add(on);
            }
            if (blocked) continue;
            record ??= component.AddDiveKit(pawn);
            foreach (Apparel on in conflicts)
            {
                if (pawn.outfits?.forcedHandler?.IsForced(on) == true) record.stowedForced.Add(on);
                pawn.apparel.Remove(on);
                Stow(pawn, on);
                record.stowed.Add(on);
            }
            held.Remove(gear);
            pawn.apparel.Wear(gear, dropReplacedApparel: false);
            // Forced, so an outfit policy that leaves dive gear out does not have the pawn take it off at sea.
            pawn.outfits?.forcedHandler?.SetForced(gear, true);
            record.worn.Add(gear);
            changed = true;
        }
        packed.Clear();
        conflicts.Clear();
        if (withSpear && SpearfishingUtility.Spear(pawn) == null && PackedSpear(pawn) is { } spear)
        {
            record ??= component.AddDiveKit(pawn);
            ThingWithComps weapon = pawn.equipment.Primary;
            if (weapon == null || pawn.equipment.TryTransferEquipmentToContainer(weapon, held))
            {
                if (weapon != null) record.stowed.Add(weapon);
                held.Remove(spear);
                pawn.equipment.AddEquipment(spear);
                record.spear = spear;
                changed = true;
            }
        }
        return changed;
    }

    public static bool WaitingToRetry(Pawn pawn, bool withSpear) =>
        MapComponent_FishStock.Of(pawn.Map)?.KitCoolingDown(pawn, withSpear) == true;

    // Remember the conditions after restoring the normal outfit, which is what the next job search sees.
    public static void GiveUp(Pawn pawn, bool withSpear)
    {
        ChangeBack(pawn);
        if (pawn.Spawned) MapComponent_FishStock.Of(pawn.Map)?.CoolDownKit(pawn, withSpear);
    }

    // Dive gear back into the inventory, the stowed clothes and weapon back on, and a carried catch left on the ground for
    // haulers, as a trip that ends ashore leaves it. A stowed piece the pawn can no longer wear stays in the inventory.
    public static void ChangeBack(Pawn pawn)
    {
        DiveKitRecord record = RecordOf(pawn);
        if (record == null) return;
        Forget(record);
        ThingOwner<Thing> held = pawn.inventory?.innerContainer;
        if (held == null || pawn.apparel == null) return;
        foreach (Thing thing in record.worn)
        {
            if (thing is not Apparel gear || !pawn.apparel.WornApparel.Contains(gear) || pawn.apparel.IsLocked(gear)) continue;
            pawn.outfits?.forcedHandler?.SetForced(gear, false);
            pawn.apparel.Remove(gear);
            Stow(pawn, gear);
        }
        BodyDef body = pawn.RaceProps.body;
        foreach (Thing thing in record.stowed)
        {
            if (thing is not Apparel clothes || !held.Contains(clothes) || !CanPutOn(pawn, clothes)) continue;
            bool free = true;
            foreach (Apparel on in pawn.apparel.WornApparel) free &= ApparelUtility.CanWearTogether(on.def, clothes.def, body);
            if (!free) continue;
            held.Remove(clothes);
            pawn.apparel.Wear(clothes, dropReplacedApparel: false);
            if (record.stowedForced.Contains(clothes)) pawn.outfits?.forcedHandler?.SetForced(clothes, true);
        }
        if (pawn.equipment != null)
        {
            if (record.spear is ThingWithComps spear && pawn.equipment.Primary == spear)
                pawn.equipment.TryTransferEquipmentToContainer(spear, held);
            foreach (Thing thing in record.stowed)
            {
                if (thing is not ThingWithComps weapon || weapon is Apparel || !held.Contains(weapon)) continue;
                if (pawn.equipment.Primary != null || !EquipmentUtility.CanEquip(weapon, pawn)) break;
                held.Remove(weapon);
                pawn.equipment.AddEquipment(weapon);
            }
        }
        if (!pawn.Spawned) return;
        for (int i = 0; i < record.fishDefs.Count && i < record.fishCounts.Count; i++) DropCatch(pawn, record.fishDefs[i], record.fishCounts[i]);
    }

    private static void Forget(DiveKitRecord record)
    {
        List<Map> maps = Find.Maps;
        for (int m = 0; m < maps.Count; m++) MapComponent_FishStock.Of(maps[m])?.DiveKits.Remove(record);
    }

    private static void Stow(Pawn pawn, Thing thing)
    {
        if (!pawn.inventory.innerContainer.TryAdd(thing) && pawn.Spawned)
            GenPlace.TryPlaceThing(thing, pawn.Position, pawn.Map, ThingPlaceMode.Near);
    }

    private static void DropCatch(Pawn pawn, ThingDef def, int count)
    {
        ThingOwner<Thing> held = pawn.inventory.innerContainer;
        for (int i = held.Count - 1; i >= 0 && count > 0; i--)
        {
            Thing stack = held[i];
            if (stack.def != def) continue;
            int take = UnityEngine.Mathf.Min(count, stack.stackCount);
            count -= take;
            if (held.TryDrop(stack, pawn.Position, pawn.Map, ThingPlaceMode.Near, take, out Thing dropped))
                dropped.SetForbidden(false, warnOnFail: false);
        }
    }

    // A changed diver's catch from a trip that ended at sea: remembered, so changing back ashore drops just the fish. False
    // for a pawn who did not change, whose whole inventory is unloaded as before.
    public static bool HoldCatch(Pawn pawn, Dictionary<ThingDef, int> fish)
    {
        DiveKitRecord record = RecordOf(pawn);
        if (record == null) return false;
        foreach (KeyValuePair<ThingDef, int> species in fish)
        {
            int at = record.fishDefs.IndexOf(species.Key);
            if (at >= 0) record.fishCounts[at] += species.Value;
            else
            {
                record.fishDefs.Add(species.Key);
                record.fishCounts.Add(species.Value);
            }
        }
        return true;
    }

    // Every CheckInterval ticks, for the map's changed pawns only: one standing on dry land and no longer on a trip changes
    // back, drafted or not, so a drafted diver has their own weapon as soon as they are ashore.
    public static void Tick(List<DiveKitRecord> kits)
    {
        for (int i = kits.Count - 1; i >= 0; i--)
        {
            Pawn pawn = kits[i].pawn;
            if (pawn == null || pawn.Dead || pawn.Destroyed)
            {
                kits.RemoveAt(i);
                continue;
            }
            if (!pawn.Spawned || pawn.Downed || pawn.jobs?.curDriver is JobDriver_SeaTrip) continue;
            if (SpearfishingUtility.IsDryLand(pawn.Map, pawn.Position)) ChangeBack(pawn);
        }
    }

    // A job to carry one missing piece of dive gear from storage to the inventory, or null: a spear first if the pawn has
    // none, then the dearest piece that goes with everything they already wear or carry. The outfit policy is not asked,
    // since a policy that allowed dive gear would have the pawn wear it all day.
    public static Job FetchJob(Pawn pawn)
    {
        if (pawn.inventory == null || pawn.apparel == null) return null;
        Thing best = null;
        float bestScore = 0f;
        if (!SpearAtHand(pawn))
        {
            if (pawn.equipment == null || pawn.WorkTagIsDisabled(WorkTags.Violent)) return null;
            foreach (Thing weapon in pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon))
            {
                if (!IsSpear(weapon)) continue;
                float power = weapon.GetStatValue(SpearfishingDefOf.Spearfishing_DivePower);
                if (power <= bestScore || !EquipmentUtility.CanEquip(weapon, pawn) || !Available(pawn, weapon)) continue;
                best = weapon;
                bestScore = power;
            }
            return best == null ? null : Take(best);
        }
        BodyDef body = pawn.RaceProps.body;
        foreach (Thing thing in pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.Apparel))
        {
            if (!IsDiveGear(thing.def) || thing is not Apparel gear) continue;
            float value = gear.MarketValue;
            if (value <= bestScore || Has(pawn, gear.def, body) || !CanPutOn(pawn, gear) || !Available(pawn, gear)) continue;
            best = gear;
            bestScore = value;
        }
        return best == null ? null : Take(best);
    }

    private static Job Take(Thing thing)
    {
        Job job = JobMaker.MakeJob(JobDefOf.TakeCountToInventory, thing);
        job.count = 1;
        return job;
    }

    // Whether the pawn already wears or carries dive gear that could not be worn with this def.
    private static bool Has(Pawn pawn, ThingDef def, BodyDef body)
    {
        foreach (Apparel on in pawn.apparel.WornApparel)
            if (IsDiveGear(on.def) && !ApparelUtility.CanWearTogether(on.def, def, body)) return true;
        ThingOwner<Thing> held = pawn.inventory.innerContainer;
        for (int i = 0; i < held.Count; i++)
            if (IsDiveGear(held[i].def) && !ApparelUtility.CanWearTogether(held[i].def, def, body)) return true;
        return false;
    }

    // In storage, as the game's own apparel choice requires, so gear lying where it fell is left alone.
    private static bool Available(Pawn pawn, Thing thing) =>
        thing.Spawned && thing.IsInAnyStorage() && !thing.IsForbidden(pawn) && !thing.IsBurning() &&
        pawn.CanReserveAndReach(thing, PathEndMode.ClosestTouch, Danger.Some);
}

using Fortified;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 砲兵標記互認（run_autotest.ps1 -CE -Only cemarks）：雷射標點會附上 CE 標記，CE 火砲認得；CE 望遠鏡標記給 FFF 的雷射導引與火砲用。
    /// 見 docs/CE整合_導彈與超視距火砲.md §6。CE 的型別一律用反射。
    /// Sharing target marks between CE and FFF.
    /// </summary>
    public static partial class AutoTest
    {
        private static Map mkMap;
        private static Pawn mkSpotter;

        private static ThingDef MkMarkerDef => DefDatabase<ThingDef>.GetNamed("ArtilleryMarker");
        private static List<Thing> MkMarkers(Map map) => map.listerThings.ThingsOfDef(MkMarkerDef).ToList();
        private static Pawn MkCaster(Thing marker) => Traverse.Create(marker).Field("caster").GetValue<Pawn>();
        private static float MkFloat(object o, string field) => Traverse.Create(o).Field(field).GetValue<float>();
        private static bool MkFound(Map map, Faction faction, out IntVec3 cell) => CombatCompat.Active.TryGetArtilleryMark(map, faction, out cell);
        private static IntVec3 MkLaserPick(Map map, Faction attacker) => new GuidanceType_Laser().PickTarget(new MissileSeekContext { Map = map, Attacker = attacker });

        private static void CEMarksStep(int n)
        {
            switch (n)
            {
                case 0: AirDefenseSetup(); ShellingSetup(); MkSetup(); break;
                case 1: MkLaserMark(); break;
                case 2: MkCEGun(); break;
                case 3: MkBinoculars(); break;
                case 4: MkArtilleryAim(); break;
                case 5: MkExpiry(); break;
                case 6: MkRealShot(); break;
                default: MkDone(); Finish(); break;
            }
        }

        private static void MkClear()
        {
            foreach (Thing t in MkMarkers(mkMap)) { t.Destroy(); }
            foreach (Thing t in LaserDesignatorUtility.MarkDefs.SelectMany(d => mkMap.listerThings.ThingsOfDef(d)).ToList()) { t.Destroy(); }
        }

        private static void MkSetup()
        {
            Section("Target marks: setup");
            Settlement place = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
            place.Tile = ShFreeTile(6f, 12f);
            place.SetFaction(Faction.OfPlayer);
            place.Name = "Mark test site";
            Find.WorldObjects.Add(place);
            mkMap = GetOrGenerateMapUtility.GetOrGenerateMap(place.Tile, new IntVec3(100, 1, 100), null);
            mkMap.fogGrid.ClearAllFog();
            foreach (IntVec3 c in CellRect.CenteredOn(mkMap.Center, 34).ClipInsideMap(mkMap))
            {
                foreach (Thing t in c.GetThingList(mkMap).ToList()) { if (t.def.destroyable && !(t is Pawn)) { t.Destroy(); } }
                mkMap.roofGrid.SetRoof(c, null);
            }
            mkSpotter = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, mustBeCapableOfViolence: true));
            GenSpawn.Spawn(mkSpotter, mkMap.Center + new IntVec3(-20, 0, 0), mkMap);
            Check(!MkFound(mkMap, Faction.OfPlayer, out _), "No marks at the start");
            Check(shComp.CanTargetTile(mkMap.Tile, out string why), "The Empero can reach the other map", why ?? "");
        }

        private static void MkEquip(string weapon)
        {
            mkSpotter.equipment.DestroyAllEquipment();
            mkSpotter.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(weapon)));
        }

        /// <summary>真的射出標定光束，等它落地。</summary>
        private static LaserDesignatorMark MkDesignate(IntVec3 cell)
        {
            MkEquip("DMSE_Gun_LaserDesignator");
            var beam = (Projectile)GenSpawn.Spawn(DefDatabase<ThingDef>.GetNamed("DMSE_Bullet_LaserDesignator"), mkSpotter.Position, mkMap);
            beam.Launch(mkSpotter, mkSpotter.DrawPos, cell, cell, ProjectileHitFlags.IntendedTarget, false, mkSpotter.equipment.Primary);
            for (int i = 0; i < 300 && !beam.Destroyed; i++) { TickFor(1); }
            return LaserDesignatorUtility.LatestMarkFor(mkMap, Faction.OfPlayer);
        }

        private static void MkLaserMark()
        {
            Section("Target marks: a laser designation also marks for CE");
            IntVec3 cell = mkMap.Center + new IntVec3(10, 0, 5);
            LaserDesignatorMark mark = MkDesignate(cell);
            Check(mark != null, "The beam leaves a laser designation", mark?.Position.ToString() ?? "none");
            List<Thing> markers = MkMarkers(mkMap);
            Check(markers.Count == 1 && markers[0].Position == mark.Position, "One CE marker stands on the same cell", markers.Count + " markers");
            Check(MkCaster(markers[0]) == mkSpotter, "It belongs to the one who designated");
            Check(Mathf.Approximately(MkFloat(markers[0], "sightsEfficiency"), 2f), "It carries the designator's sights", MkFloat(markers[0], "sightsEfficiency").ToString("0.00"));
            StatDef aiming = DefDatabase<StatDef>.GetNamed("AimingAccuracy");
            Check(Mathf.Approximately(MkFloat(markers[0], "aimingAccuracy"), mkSpotter.GetStatValue(aiming)), "And the spotter's aim", MkFloat(markers[0], "aimingAccuracy").ToString("0.00"));
            LaserDesignatorUtility.PlaceMark(mark.Position, mkMap, Faction.OfPlayer, null, 5000, mkSpotter);
            Check(MkMarkers(mkMap).Count == 1, "Designating the same cell again replaces the marker", MkMarkers(mkMap).Count.ToString());

            LaserDesignatorUtility.PlaceMark(mkMap.Center, mkMap, Faction.OfPlayer, null, 5000);
            Check(MkMarkers(mkMap).Count == 2, "A designation placed without a person still gives CE a marker");
            Check(MkFound(mkMap, Faction.OfPlayer, out IntVec3 found) && found == mark.Position, "But it belongs to nobody, so FFF guns do not use it", found.ToString());
            MkClear();
        }

        /// <summary>CE 迫擊砲跨地圖射擊的準度計算，有、沒有雷射標點各一次。</summary>
        private static void MkCEGun()
        {
            Section("Target marks: CE artillery accepts the laser designation");
            IntVec3 cell = mkMap.Center + new IntVec3(8, 0, -6);
            var mortar = (Building)MakeBuilding(DefDatabase<ThingDef>.GetNamed("Turret_Mortar"));
            GenSpawn.Spawn(mortar, uavMap.Center + new IntVec3(-14, 0, -10), uavMap);
            Verb verb = CEVerbs(mortar).FirstOrDefault(v => AccessTools.Field(v.GetType(), "targetHasMarker") != null);
            Check(verb != null, "The mortar has CE's mortar verb", string.Join(", ", CEVerbs(mortar).Select(v => v.GetType().Name)));
            var target = new GlobalTargetInfo(cell, mkMap);
            Traverse.Create(verb).Field("globalTargetInfo").SetValue(target);
            Traverse.Create(verb).Field("globalSourceInfo").SetValue(new GlobalTargetInfo(mortar));
            var report = AccessTools.Method(verb.GetType(), "ShiftVecReportFor", new[] { typeof(GlobalTargetInfo) });
            float before = MkFloat(report.Invoke(verb, new object[] { target }), "circularMissRadius");
            bool markedBefore = Traverse.Create(verb).Field("targetHasMarker").GetValue<bool>();
            LaserDesignatorUtility.PlaceMark(cell, mkMap, Faction.OfPlayer, null, 5000, mkSpotter);
            float after = MkFloat(report.Invoke(verb, new object[] { target }), "circularMissRadius");
            bool markedAfter = Traverse.Create(verb).Field("targetHasMarker").GetValue<bool>();
            Check(!markedBefore && markedAfter, "CE sees a marked target only once it is designated", markedBefore + " -> " + markedAfter);
            Check(before > 0f && Mathf.Abs(after - before * 0.5f) < 0.01f, "And halves its miss radius", before.ToString("0.0") + " -> " + after.ToString("0.0"));
            // Command_ArtilleryTarget 的選靶檢查：目標格上要有 ArtilleryMarker。
            Check(cell.GetThingList(mkMap).Any(t => t.def == MkMarkerDef), "CE's off-map targeting finds the marker on the target cell");
            mortar.Destroy();
            MkClear();
        }

        /// <summary>用 CE 望遠鏡的 verb 標記。</summary>
        private static Thing MkSpot(IntVec3 cell)
        {
            List<Thing> before = MkMarkers(mkMap);
            Verb verb = mkSpotter.equipment.PrimaryEq.PrimaryVerb;
            Traverse.Create(verb).Field("currentTarget").SetValue(new LocalTargetInfo(cell));
            AccessTools.Method(verb.GetType(), "TryCastShot").Invoke(verb, null);
            return MkMarkers(mkMap).Except(before).SingleOrDefault();
        }

        private static void MkBinoculars()
        {
            Section("Target marks: CE binoculars guide FFF missiles");
            MkEquip("Gun_BinocularsRadio");
            IntVec3 first = mkMap.Center + new IntVec3(-8, 0, 9), second = mkMap.Center + new IntVec3(9, 0, 9), laser = mkMap.Center + new IntVec3(0, 0, -12);
            Check(!MkLaserPick(mkMap, Faction.OfPlayer).IsValid, "Without a mark, laser guidance has nothing to lock");
            Check(MkSpot(first) != null, "The binoculars leave a CE marker");
            Check(MkLaserPick(mkMap, Faction.OfPlayer) == first, "Laser guidance locks the CE marker", MkLaserPick(mkMap, Faction.OfPlayer).ToString());
            Check(!MkLaserPick(mkMap, adEnemy).IsValid && !MkFound(mkMap, adEnemy, out _), "The enemy cannot use it");
            MkSpot(second);
            Check(MkFound(mkMap, Faction.OfPlayer, out IntVec3 found) && found == second, "The newest marker counts", found.ToString());
            LaserDesignatorUtility.PlaceMark(laser, mkMap, Faction.OfPlayer, null, 5000, mkSpotter);
            MkSpot(first);
            Check(MkLaserPick(mkMap, Faction.OfPlayer) == laser, "A laser designation still comes first for laser guidance", MkLaserPick(mkMap, Faction.OfPlayer).ToString());
            MkClear();
        }

        /// <summary>直接打一發，回傳離場的砲彈（帶著瞄準格與散佈）。</summary>
        private static Projectile_ArtilleryDeparture MkFire()
        {
            object ammo = Traverse.Create(shGun).Property("CompAmmo").GetValue();
            AccessTools.Method(ammo.GetType(), "ResetAmmoCount").Invoke(ammo, new object[] { null });
            ShPower();
            AccessTools.Method(typeof(CompArtilleryStrike), "FireSingleShot").Invoke(shComp, new object[] { mkMap.Tile });
            var shot = uavMap.listerThings.AllThings.OfType<Projectile_ArtilleryDeparture>().Last();
            shot.Destroy();
            return shot;
        }

        private static string MkShot(Projectile_ArtilleryDeparture s)
            => s.artilleryTargetCell + ", scatter " + s.artilleryScatterRadius + ", guided " + s.artilleryGuided + ", for effect " + s.artilleryFireForEffect;

        private static void MkArtilleryAim()
        {
            Section("Target marks: FFF artillery aims at the mark");
            IntVec3 cell = mkMap.Center + new IntVec3(15, 0, 11);
            float wide = shComp.Props.scatterRadius;
            shComp.SetFireForEffect(false);
            Projectile_ArtilleryDeparture shot = MkFire();
            Check(shot.artilleryTargetCell != cell && shot.artilleryScatterRadius == wide && !shot.artilleryFireForEffect, "Without a mark it ranges on the map centre as before", MkShot(shot));

            shComp.SetFireForEffect(true);
            Check(!shComp.CanTargetTile(mkMap.Tile, out string why) && why == "FFF.Artillery.NoRegistration".Translate(), "Fire for effect still needs ranging without a mark", why ?? "allowed");
            shComp.SetFireForEffect(false);

            MkEquip("Gun_BinocularsRadio");
            MkSpot(cell);
            shot = MkFire();
            Check(shot.artilleryTargetCell == cell && Mathf.Approximately(shot.artilleryScatterRadius, wide * 0.5f), "With a mark it aims there with half the scatter", MkShot(shot));
            shComp.SetFireForEffect(true);
            Check(shComp.CanTargetTile(mkMap.Tile, out why), "The mark stands in for ranging", why ?? "");
            shot = MkFire();
            Check(shot.artilleryTargetCell == cell && shot.artilleryScatterRadius <= wide * 0.5f, "Fire for effect goes to the mark", MkShot(shot));
            shComp.StartSustainedFire(mkMap.Tile);
            string text = shComp.CompInspectStringExtra();
            Check(text != null && text.Contains(cell.x + ", " + cell.z), "The gun shows the mark it is firing at", text?.Replace("\n", " / "));
            shComp.StopSustainedFire();
            shComp.SetFireForEffect(false);

            // 有雷達導引：標記決定打哪裡，雷達只縮小散佈。
            var radar = (Building)GenSpawn.Spawn(MakeBuilding(DefDatabase<ThingDef>.GetNamed("DMSE_FireControlRadar")), uavMap.Center + new IntVec3(-20, 0, 10), uavMap);
            var post = radar.GetComp<CompMannable>();
            if (post != null) { adBattery.Add(radar); EnsureCrew(); }
            if (radar.GetComp<CompPowerTrader>() is CompPowerTrader power) { power.PowerOn = true; }
            TickFor(1);
            ManBattery();
            if (radar.GetComp<CompPowerTrader>() is CompPowerTrader again) { again.PowerOn = true; }
            Check(shComp.RadarGuidanceAvailable, "Radar guidance is available");
            shot = MkFire();
            Check(shot.artilleryTargetCell == cell && !shot.artilleryGuided && Mathf.Approximately(shot.artilleryScatterRadius, shComp.Props.guidedScatterRadius * 0.5f),
                "With radar guidance it still hits the mark, tighter", MkShot(shot));
            if (post != null) { adBattery.Remove(radar); }
            radar.Destroy();
        }

        private static void MkExpiry()
        {
            Section("Target marks: when the CE marker runs out");
            MkClear();
            IntVec3 cell = mkMap.Center + new IntVec3(-14, 0, -11);
            LaserDesignatorUtility.PlaceMark(cell, mkMap, Faction.OfPlayer, null, 5000, mkSpotter);
            MkFire();
            TickFor(1830);
            Check(MkMarkers(mkMap).Count == 0, "The CE marker is gone after 1800 ticks");
            Check(LaserDesignatorUtility.LatestMarkFor(mkMap, Faction.OfPlayer)?.Position == cell, "The laser designation remains");
            Check(MkLaserPick(mkMap, Faction.OfPlayer) == cell, "Laser missiles still lock it");
            shComp.SetFireForEffect(true);
            Projectile_ArtilleryDeparture shot = MkFire();
            Check(shComp.CanTargetTile(mkMap.Tile, out string why) && shot.artilleryTargetCell == cell, "Fire for effect carries on at the same point", why ?? MkShot(shot));
            shComp.SetFireForEffect(false);
            MkClear();
        }

        /// <summary>完整流程：瞄準、開火、飛過世界地圖、落在標記附近。</summary>
        private static void MkRealShot()
        {
            Section("Target marks: a full shot");
            IntVec3 cell = mkMap.Center + new IntVec3(12, 0, -14);
            MkEquip("Gun_BinocularsRadio");
            Thing marker = MkSpot(cell);
            Traverse.Create(marker).Field("lifetimeTicks").SetValue(60000);
            Traverse.Create(shComp).Field("cooldownUntil").SetValue(0);
            shComp.StartSustainedFire(mkMap.Tile);
            Thing landing = null;
            int t = 0;
            for (; t < 12000 && landing == null; t++)
            {
                ShPower();
                TickFor(1);
                if (shComp.IsSustainedFiring && Find.WorldObjects.AllWorldObjects.OfType<WorldObject_ArtilleryStrike>().Any()) { shComp.StopSustainedFire(); }
                landing = CEShells(mkMap).FirstOrDefault();
            }
            shComp.StopSustainedFire();
            Check(landing != null, "The shell reaches the other map", t + " ticks");
            if (landing == null) { return; }
            IntVec3 last = landing.Position;
            for (int i = 0; i < 2000 && !landing.Destroyed; i++) { last = landing.Position; TickFor(1); }
            float off = (last - cell).LengthHorizontal;
            Check(landing.Destroyed && off <= shComp.Props.scatterRadius * 0.5f + 4f, "It lands around the mark", off.ToString("0.0") + " cells off");
        }

        private static void MkDone()
        {
            List<string> bad = errors.Skip(shErrors).ToList();
            Check(bad.Count == 0, "No errors in the whole run", string.Join(" | ", bad.Take(3)));
        }

        /// <summary>沒有 CE（-Only shells）：雷射標點照舊只給雷射導引用，火砲不受影響。</summary>
        private static void VanillaMarks()
        {
            Section("Laser designation without CE");
            IntVec3 cell = uavMap.Center + new IntVec3(9, 0, 3);
            Check(!MkLaserPick(uavMap, Faction.OfPlayer).IsValid, "Without a designation there is nothing to lock");
            LaserDesignatorMark mark = LaserDesignatorUtility.PlaceMark(cell, uavMap, Faction.OfPlayer, null, 5000);
            Check(mark != null && MkLaserPick(uavMap, Faction.OfPlayer) == cell, "Laser guidance locks the designation");
            Check(cell.GetThingList(uavMap).Count(t => t != mark && t.def.category == ThingCategory.Attachment) == 0, "Nothing else is placed with it");
            mark?.Destroy();
        }
    }
}

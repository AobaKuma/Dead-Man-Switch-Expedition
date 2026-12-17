using Fortified;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Verse;
using Verse.AI;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 導彈掛彈車拖行（-Only towcart）：分級設定、貼圖、移速，三人並排（輕型、中型、單兵 Stinger）截圖，
    /// 中型彈一路往東再轉北，量測車身的位置與朝向並截圖。
    /// Missile tow cart: props, textures, move speed, a lineup screenshot, then a walk east and a turn north with pose checks.
    /// </summary>
    public static partial class AutoTest
    {
        private static Pawn towLight, towMedium, towStinger;
        private static IntVec3 towOrigin;

        private static readonly MethodInfo CostToMoveIntoCell = AccessTools.Method(typeof(Pawn_PathFollower), "CostToMoveIntoCell", new[] { typeof(Pawn), typeof(IntVec3) });

        /// <summary>遊戲以 Normal 速度跑到這個 tick 才進下一步（以 tick 計，不受畫面幀率影響）。</summary>
        private static int towUntilTick;

        private static void TowStep(int n)
        {
            if (towUntilTick > 0 && Find.TickManager.TicksGame < towUntilTick)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                if (towMedium != null) { TowCamera(towMedium); }
                waitFrames = 5;
                step--;
                return;
            }
            towUntilTick = 0;
            switch (n)
            {
                case 0: TowSetup(); break;
                case 1: TowLineup(); break;
                case 2: CloseDialogs(); TowCheckLineup(); UiShot("tow_lineup"); break;
                case 3: TowWalk(towOrigin + new IntVec3(18, 0, 0), 240); break;
                case 4: TowCheckPose(90f, "east"); TowCamera(towMedium); break;
                case 5: UiShot("tow_east"); break;
                case 6: TowWalk(towMedium.Position + new IntVec3(0, 0, 16), 45); break;
                case 7: TowCamera(towMedium); break;
                case 8: UiShot("tow_turning"); break;
                case 9: TowResume(300); break;
                case 10: TowCheckPose(0f, "north"); TowCamera(towMedium); break;
                case 11: UiShot("tow_north"); break;
                case 12: TowFinalChecks(); break;
                default: Finish(); break;
            }
        }

        private static void CloseDialogs()
        {
            foreach (Window w in Find.WindowStack.Windows.Where(w => w.layer == WindowLayer.Dialog || w.layer == WindowLayer.SubSuper || w is LudeonTK.EditWindow_Log).ToList()) { w.Close(false); }
            Find.Selector.ClearSelection();
        }

        private static void TowSetup()
        {
            Section("Tow cart: props, textures, move speed");
            ThingDef light = DefDatabase<ThingDef>.GetNamed("DMSE_Missile_Grison");
            ThingDef medium = DefDatabase<ThingDef>.GetNamed("DMSE_Missile_Moskit");
            ThingDef stinger = DefDatabase<ThingDef>.GetNamed("DMSE_Missile_Stinger");
            ThingDef loiter = DefDatabase<ThingDef>.GetNamed("DMSE_Missile_Termite");

            Check(MissileSizeClassDefOf.Light.tow != null && MissileSizeClassDefOf.Medium.tow != null, "Light and Medium size classes have tow props");
            Check(MissileSizeClassDefOf.Loitering.tow == null && MissileSizeClassDefOf.Ballistic.tow == null, "Loitering and Ballistic are carried by hand");

            PlanetTile tile = TileFinder.RandomSettlementTileFor(Find.WorldGrid.Surface, Faction.OfPlayer, false, null);
            Settlement home = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
            home.Tile = tile;
            home.SetFaction(Faction.OfPlayer);
            home.Name = "Tow cart test base";
            Find.WorldObjects.Add(home);
            uavMap = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(80, 1, 80), null);
            Check(uavMap != null, "Surface test map generated", tile.ToString());
            if (uavMap == null) { return; }
            uavMap.fogGrid.ClearAllFog();
            uavMap.weatherManager.TransitionTo(WeatherDefOf.Clear);
            Current.Game.CurrentMap = uavMap;
            CameraJumper.TryHideWorld();

            towOrigin = uavMap.Center + new IntVec3(-14, 0, -8);
            CellRect area = CellRect.FromLimits(towOrigin.x - 6, towOrigin.z - 8, towOrigin.x + 24, towOrigin.z + 24);
            ClearArea(area);
            foreach (IntVec3 c in area.ClipInsideMap(uavMap)) { uavMap.terrainGrid.SetTerrain(c, TerrainDefOf.Concrete); }

            Thing grison = ThingMaker.MakeThing(light), moskit = ThingMaker.MakeThing(medium), sting = ThingMaker.MakeThing(stinger), termite = ThingMaker.MakeThing(loiter);
            MissileTowProps pl = MissileTowUtility.PropsFor(grison), pm = MissileTowUtility.PropsFor(moskit);
            Check(pl == MissileSizeClassDefOf.Light.tow, "Grison (Light) uses the Light cart");
            Check(pm == MissileSizeClassDefOf.Medium.tow, "Moskit (Medium) uses the Medium cart");
            Check(MissileTowUtility.PropsFor(sting) == null, "Stinger is excluded (MissileTowExtension disabled)");
            Check(MissileTowUtility.PropsFor(termite) == null, "Termite (Loitering) is carried by hand");
            if (pl != null && pm != null)
            {
                float cl = pl.CartLengthFor(grison), cm = pm.CartLengthFor(moskit);
                Check(cm > cl, "The cart grows with the missile", cl.ToString("0.00") + " vs " + cm.ToString("0.00"));
                Info("Reach: Grison " + MissileTowUtility.ReachFor(grison, pl).ToString("0.00") + ", Moskit " + MissileTowUtility.ReachFor(moskit, pm).ToString("0.00"));
            }
            foreach (string tex in new[] { "Things/MissileTow/vehicle_north", "Things/MissileTow/vehicle_east", "Things/MissileTow/vehicle_south", "Things/MissileTow/vehicle_northm", "Things/MissileTow/vehicle_eastm", "Things/MissileTow/vehicle_southm", "Things/MissileTow/vehicleSmall_north", "Things/MissileTow/vehicleSmall_east", "Things/MissileTow/vehicleSmall_south", "Things/MissileTow/vehicleSmall_northm", "Things/MissileTow/vehicleSmall_eastm", "Things/MissileTow/vehicleSmall_southm", "Things/MissileTow/vehicle_Handle", "Things/MissileTow/vehicle_Grip" })
            {
                Texture2D t = ContentFinder<Texture2D>.Get(tex, false);
                Check(t != null, "Texture " + tex + " is loaded", t != null ? t.width + "x" + t.height : null);
            }

            towLight = TowPawn(towOrigin + new IntVec3(0, 0, 6), grison);
            towMedium = TowPawn(towOrigin, moskit);
            towStinger = TowPawn(towOrigin + new IntVec3(0, 0, -5), sting);
            Check(towMedium.carryTracker.CarriedThing == moskit, "The test pawn carries the Moskit");

            // 同一格的移動成本：拿著 Moskit 對比空手。
            IntVec3 next = towMedium.Position + IntVec3.East;
            float loaded = (float)CostToMoveIntoCell.Invoke(null, new object[] { towMedium, next });
            Thing held = towMedium.carryTracker.CarriedThing;
            towMedium.carryTracker.innerContainer.Remove(held);
            float empty = (float)CostToMoveIntoCell.Invoke(null, new object[] { towMedium, next });
            towMedium.carryTracker.innerContainer.TryAdd(held);
            float ratio = empty > 0f ? loaded / empty : 0f;
            Check(pm != null && Mathf.Abs(ratio - 1f / pm.moveSpeedFactor) < 0.05f, "Towing a medium missile slows the move cost by 1/moveSpeedFactor",
                empty.ToString("0.0") + " -> " + loaded.ToString("0.0") + " (x" + ratio.ToString("0.00") + ")");
        }

        private static Pawn TowPawn(IntVec3 cell, Thing missile)
        {
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true));
            GenSpawn.Spawn(p, cell, uavMap, Rot4.East);
            p.drafter.Drafted = true;
            p.Rotation = Rot4.East;
            p.carryTracker.TryStartCarry(missile);
            return p;
        }

        private static void TowCamera(Pawn p)
        {
            foreach (Window w in Find.WindowStack.Windows.Where(w => w.layer == WindowLayer.Dialog || w is LudeonTK.EditWindow_Log).ToList()) { w.Close(false); }
            Find.Selector.ClearSelection();
            Find.CameraDriver.SetRootPosAndSize(p.DrawPos - new Vector3(1.5f, 0f, 0f), 9f);
        }

        private static void TowLineup()
        {
            Section("Tow cart: lineup (light / medium / Stinger)");
            foreach (Window w in Find.WindowStack.Windows.Where(w => w.layer == WindowLayer.Dialog || w is LudeonTK.EditWindow_Log).ToList()) { w.Close(false); }
            Find.Selector.ClearSelection();
            Find.CameraDriver.SetRootPosAndSize(towOrigin.ToVector3Shifted() + new Vector3(-2f, 0f, 0.5f), 11f);
            waitFrames = 60;
        }

        private static void TowCheckLineup()
        {
            foreach (Pawn p in new[] { towLight, towMedium })
            {
                Thing m = p.carryTracker.CarriedThing;
                MissileTowProps props = MissileTowUtility.PropsFor(m);
                bool drawn = MissileTowUtility.TryGetPose(p, out Vector3 center, out float angle);
                Vector3 puller = new Vector3(p.DrawPos.x, 0f, p.DrawPos.z);
                float dist = (puller - center).MagnitudeHorizontal();
                float reach = props != null ? MissileTowUtility.ReachFor(m, props) : 0f;
                Check(drawn, m?.def.defName + " is drawn as a tow");
                Check(drawn && Mathf.Abs(Mathf.DeltaAngle(angle, 90f)) < 1f && center.x < puller.x && Mathf.Abs(dist - reach) < 0.05f,
                    m?.def.defName + " cart starts behind an east-facing pawn",
                    "angle " + angle.ToString("0") + ", dist " + dist.ToString("0.00") + " / reach " + reach.ToString("0.00"));
            }
            Check(!MissileTowUtility.TryGetPose(towStinger, out _, out _), "Stinger is not drawn as a tow");
        }

        private static void TowWalk(IntVec3 target, int ticks)
        {
            Section("Tow cart: walk to " + target + " from " + towMedium.Position);
            Job job = JobMaker.MakeJob(JobDefOf.Goto, target);
            job.playerForced = true;
            towMedium.jobs.StartJob(job, JobCondition.InterruptForced);
            TowResume(ticks);
        }

        private static void TowResume(int ticks)
        {
            TowCamera(towMedium);
            Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            towUntilTick = Find.TickManager.TicksGame + ticks;
            waitFrames = 5;
        }

        private static void TowCheckPose(float wantAngle, string dir)
        {
            Thing m = towMedium.carryTracker.CarriedThing;
            Check(m != null && m.def.defName == "DMSE_Missile_Moskit", "Still carrying the Moskit while walking " + dir, m?.LabelCap);
            MissileTowProps props = MissileTowUtility.PropsFor(m);
            bool drawn = MissileTowUtility.TryGetPose(towMedium, out Vector3 center, out float angle);
            Vector3 puller = new Vector3(towMedium.DrawPos.x, 0f, towMedium.DrawPos.z);
            float dist = (puller - center).MagnitudeHorizontal();
            float reach = props != null ? MissileTowUtility.ReachFor(m, props) : 0f;
            float toPuller = (puller - center).AngleFlat();
            Info("Pawn at " + towMedium.Position + " (" + (towMedium.pather.Moving ? "moving" : "stopped") + "), cart angle " + angle.ToString("0")
                + ", bearing to pawn " + toPuller.ToString("0") + ", dist " + dist.ToString("0.00") + " / reach " + reach.ToString("0.00"));
            Check(drawn, "Cart is drawn while walking " + dir);
            Check(drawn && Mathf.Abs(Mathf.DeltaAngle(angle, wantAngle)) < 1f, "Cart heads " + dir + " (" + wantAngle + "°) while walking " + dir, angle.ToString("0"));
            Check(drawn && Mathf.Abs(Mathf.DeltaAngle(angle, Mathf.Round(angle / 45f) * 45f)) < 0.5f, "Cart heading is one of 8 directions", angle.ToString("0.0"));
            Check(drawn && Mathf.Abs(Mathf.DeltaAngle(angle, toPuller)) < 27.5f, "Cart nose points at the pawn (within half a step)", angle.ToString("0") + " vs " + toPuller.ToString("0"));
            Check(drawn && dist <= reach + 0.05f && dist > reach * 0.6f, "Cart trails at the tow distance", dist.ToString("0.00") + " / " + reach.ToString("0.00"));
        }

        private static void TowFinalChecks()
        {
            Section("Tow cart: log");
            List<string> towErrors;
            lock (reportLock) { towErrors = errors.Where(e => e.Contains("MissileTow") || e.Contains("TowKinematics")).ToList(); }
            Check(towErrors.Count == 0, "No errors mention the tow cart", string.Join(" | ", towErrors));
        }
    }
}

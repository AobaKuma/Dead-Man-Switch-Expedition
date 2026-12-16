using Fortified;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 可收放臨時橋（-Only bridge）：在軌道地圖的空處搭一艘小轉移船與對岸平台，走完展開、收起、對岸消失、起飛倒數、分離、
    /// 降落選位預覽（含旋轉）、降落後自動展開。
    /// Retractable bridge: a small transfer ship next to a pier, from extending to separation, landing preview and landing.
    /// </summary>
    public static partial class AutoTest
    {
        private const int BridgeGapCells = 5;

        private static Map bridgeMap;
        private static IntVec3 bridgeShipCorner;
        private static Building_RetractableBridge bridge;
        private static CompTransferConsole bridgeConsole;
        private static Pawn bridgePawn;
        private static WorldObject_TransferShip bridgeShip;
        private static IntVec3 bridgeOldPos;
        private static IntVec3? bridgeMouseCell;

        private static void BridgeStep(int n)
        {
            // 起飛過場播完才繼續，否則截圖拍到過場。
            if (n >= 7 && Find.WindowStack.Windows.Any(w => w.GetType().Name.Contains("Cutscene")))
            {
                waitFrames = 30;
                step--;
                return;
            }
            switch (n)
            {
                case 0: BridgeSetup(); break;
                case 1: BridgeExtendRetract(); break;
                case 2: BridgeCollapse(); break;
                case 3: BridgeLook(); break;
                case 4: UiShot("bridge_extended"); break;
                case 5: BridgeCountdown(); break;
                case 6: BridgeSeparate(); break;
                case 7: BridgeSeparated(); break;
                case 8: BridgePreview(); break;
                case 9: UiShot("bridge_landing_preview"); break;
                case 10: BridgePreviewFar(); break;
                case 11: UiShot("bridge_landing_preview_far"); break;
                case 12: BridgeLand(); break;
                case 13: BridgeLanded(); break;
                case 14: UiShot("bridge_landed"); break;
                default: BridgeMoreStep(n - 15); break;
            }
        }

        private static void BridgeSetup()
        {
            Section("Bridge: setup");
            new Harmony("dmse.autotest.bridge").Patch(AccessTools.Method(typeof(UI), nameof(UI.MouseCell)),
                postfix: new HarmonyMethod(typeof(AutoTest), nameof(BridgeMousePostfix)));
            bridgeMap = Map;
            bridgeShipCorner = IntVec3.Invalid;
            for (int z = 14; z < bridgeMap.Size.z - 36 && !bridgeShipCorner.IsValid; z++)
            {
                for (int x = 14; x < bridgeMap.Size.x - 44; x++)
                {
                    if (new CellRect(x - 2, z - 2, 32, 22).Cells.All(c => c.GetTerrain(bridgeMap) == TerrainDefOf.Space))
                    {
                        bridgeShipCorner = new IntVec3(x, 0, z);
                        break;
                    }
                }
            }
            Check(bridgeShipCorner.IsValid, "Free void for the test ship", bridgeShipCorner.ToString());
            TerrainDef platform = DefDatabase<TerrainDef>.GetNamed("DMS_OrbitalPlatform");
            foreach (IntVec3 c in new CellRect(bridgeShipCorner.x, bridgeShipCorner.z, 9, 9)) { bridgeMap.terrainGrid.SetTerrain(c, platform); }
            foreach (IntVec3 c in PierRect()) { bridgeMap.terrainGrid.SetTerrain(c, platform); }
            BridgeSpawn("DMSE_StructuralPile", new IntVec3(3, 0, 4), Rot4.North);
            bridgeConsole = BridgeSpawn("DMSE_TransferConsole", new IntVec3(3, 0, 7), Rot4.North).TryGetComp<CompTransferConsole>();
            bridge = (Building_RetractableBridge)BridgeSpawn("DMSE_RetractableBridge", new IntVec3(8, 0, 4), Rot4.East);
            bridgePawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true));
            bridgePawn.apparel.Wear((Apparel)ThingMaker.MakeThing(ThingDef.Named("Apparel_Vacsuit")), false);
            bridgePawn.apparel.Wear((Apparel)ThingMaker.MakeThing(ThingDef.Named("Apparel_VacsuitHelmet")), false);
            GenSpawn.Spawn(bridgePawn, bridgeShipCorner + new IntVec3(7, 0, 2), bridgeMap);
            bridgePawn.drafter.Drafted = true;

            PlaceWorker worker = bridge.def.PlaceWorkers.OfType<PlaceWorker_RetractableBridge>().Single();
            Check(worker.AllowsPlacing(bridge.def, bridge.Position, Rot4.East, bridgeMap).Accepted, "Can be placed facing the void");
            Check(!worker.AllowsPlacing(bridge.def, bridge.Position, Rot4.West, bridgeMap).Accepted, "Cannot be placed facing the deck");
        }

        private static CellRect PierRect() => new CellRect(bridgeShipCorner.x + 9 + BridgeGapCells, bridgeShipCorner.z, 8, 9);

        private static Building BridgeSpawn(string def, IntVec3 offset, Rot4 rot)
        {
            Building b = (Building)ThingMaker.MakeThing(ThingDef.Named(def));
            b.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(b, bridgeShipCorner + offset, bridgeMap, rot);
            return b;
        }

        private static int DeckCells(Map map) => map.AllCells.Count(c => TemporaryDeck.Is(map.terrainGrid.FoundationAt(c)));

        private static void BridgeTickUntil(RetractableBridgeState state, int max)
        {
            for (int i = 0; i < max && bridge.State != state; i++) { Find.TickManager.DoSingleTick(); }
        }

        private static bool BridgeReachesPier()
            => bridgeMap.reachability.CanReach(bridge.Position, PierRect().CenterCell, Verse.AI.PathEndMode.OnCell, TraverseParms.For(TraverseMode.NoPassClosedDoors));

        private static void BridgeExtendRetract()
        {
            Section("Bridge: extend and retract");
            // VGE 與 DMSE 的太空行走設定會把虛空改成可通行（很慢），那時一開始就走得到。
            Check(TerrainDefOf.Space.passability != Traversability.Impassable || !BridgeReachesPier(), "The pier is out of reach at first (unless the void is walkable)", TerrainDefOf.Space.passability.ToString());
            Check(bridge.Extend(), "Extend is accepted");
            BridgeTickUntil(RetractableBridgeState.Extended, 400);
            Check(bridge.State == RetractableBridgeState.Extended && DeckCells(bridgeMap) == BridgeGapCells, "Extended across the gap", bridge.State + ", " + DeckCells(bridgeMap) + " cells");
            Check(BridgeReachesPier(), "The pier can be reached on foot");

            PileNetwork net = bridgeConsole.Network;
            net?.RecalculateFootprint();
            Check(net != null && net.Footprint.Count == 81, "The ship hull stays its own 81 cells while connected", net?.Footprint.Count.ToString());

            IntVec3 far = bridge.Span[BridgeGapCells - 1];
            Thing steel = ThingMaker.MakeThing(ThingDefOf.Steel);
            GenSpawn.Spawn(steel, far, bridgeMap);
            bridgePawn.Position = far;
            bridgePawn.Notify_Teleported();
            bridge.Retract();
            TickFor(200);
            Check(bridge.State == RetractableBridgeState.Retracting && bridge.LaidCells == BridgeGapCells, "Retracting waits for the pawn on it", bridge.State + " " + bridge.LaidCells);
            Check(bridge.GetInspectString().Contains(bridgePawn.LabelShort), "The inspect string names the pawn");
            bridgePawn.Position = bridgeShipCorner + new IntVec3(7, 0, 2);
            bridgePawn.Notify_Teleported();
            BridgeTickUntil(RetractableBridgeState.Retracted, 400);
            Check(bridge.State == RetractableBridgeState.Retracted && DeckCells(bridgeMap) == 0, "Retracted once the pawn left", bridge.State + ", " + DeckCells(bridgeMap) + " cells");
            Check(steel.Spawned && steel.Position.GetTerrain(bridgeMap) != TerrainDefOf.Space, "The item was moved back to the deck", steel.Spawned ? steel.Position.ToString() : "gone");
        }

        private static void BridgeCollapse()
        {
            Section("Bridge: far side disappears");
            bridge.Extend();
            BridgeTickUntil(RetractableBridgeState.Extended, 400);
            bridgePawn.Position = bridge.Span[2];
            bridgePawn.Notify_Teleported();
            // 整排拆掉：只拆一格的話，下一格仍在跨距內。
            List<IntVec3> row = PierRect().Cells.Where(c => c.z == bridge.Position.z).ToList();
            TerrainDef old = bridge.Landing.GetTerrain(bridgeMap);
            foreach (IntVec3 c in row) { bridgeMap.terrainGrid.SetTerrain(c, TerrainDefOf.Space); }
            TickFor(70);
            Check(bridge.State == RetractableBridgeState.Retracted && DeckCells(bridgeMap) == 0, "Folds back when the far side is gone", bridge.State.ToString());
            Check(bridgePawn.Spawned && !bridgePawn.Dead && bridgePawn.Position.GetTerrain(bridgeMap) != TerrainDefOf.Space, "The pawn was pulled back to the deck", bridgePawn.Position.ToString());
            Check(!bridge.CanExtend(out string reason) && !reason.NullOrEmpty(), "Cannot extend without a far side", reason);
            foreach (IntVec3 c in row) { bridgeMap.terrainGrid.SetTerrain(c, old); }
            bridge.Extend();
            BridgeTickUntil(RetractableBridgeState.Extended, 400);
        }

        private static void BridgeLook()
        {
            CloseDialogs();
            Find.CameraDriver.SetRootPosAndSize((bridgeShipCorner + new IntVec3(11, 0, 4)).ToVector3Shifted(), 11f);
            waitFrames = 60;
        }

        private static void BridgeCountdown()
        {
            Section("Bridge: launch countdown");
            AccessTools.Field(typeof(CompTransferConsole), "state").SetValue(bridgeConsole, TransferConsoleState.AwaitingOperator);
            bridgeConsole.BeginCountdown();
            Check(bridgeConsole.State == TransferConsoleState.Countdown && bridge.State == RetractableBridgeState.Retracting, "The countdown retracts the bridge", bridge.State.ToString());
            Check(!bridge.CanExtend(out string reason), "Cannot extend during the countdown", reason);
            bridgeConsole.AbortPlan();
            BridgeTickUntil(RetractableBridgeState.Retracted, 400);
            Check(bridge.State == RetractableBridgeState.Retracted, "Fully retracted");
        }

        private static void BridgeSeparate()
        {
            Section("Bridge: separation with the bridge still out");
            bridge.Extend();
            BridgeTickUntil(RetractableBridgeState.Extended, 400);
            bridgePawn.Position = bridge.Span[3];
            bridgePawn.Notify_Teleported();
            bridgeOldPos = bridge.Position;
            ShipSeparationUtility.DebugSeparateNow(bridgeConsole);
            waitFrames = 30;
        }

        private static void BridgeSeparated()
        {
            Map shipMap = bridge.Map;
            bridgeShip = shipMap?.Parent as WorldObject_TransferShip;
            Check(bridgeShip != null, "The bridge left with the ship", shipMap?.Parent?.ToString());
            Check(bridge.State == RetractableBridgeState.Retracted && DeckCells(bridgeMap) == 0 && DeckCells(shipMap) == 0, "No walkway is left on either map");
            Check(bridgePawn.Map == shipMap, "The pawn on the bridge came aboard");
            Check(PierRect().Cells.All(c => c.GetTerrain(bridgeMap) != TerrainDefOf.Space), "The pier stayed whole");
            Check(TransferLandingUtility.HullCells(shipMap).Count == 81, "81 hull cells", TransferLandingUtility.HullCells(shipMap).Count.ToString());
        }

        private static RetractableBridgeUtility.LandingPreview PreviewAt(int turns, IntVec3 offset)
        {
            List<IntVec3> hull = TransferLandingUtility.HullCells(bridgeShip.Map);
            IntVec3 pivot = ShipRotationMath.Pivot(hull);
            RetractableBridgeUtility.LandingPreview p = new RetractableBridgeUtility.LandingPreview();
            RetractableBridgeUtility.BuildLandingPreview(bridgeShip.Map, bridgeMap, new HashSet<IntVec3>(ShipRotationMath.RotateCells(hull, pivot, turns)), pivot, turns, offset, p);
            return p;
        }

        public static void BridgeMousePostfix(ref IntVec3 __result)
        {
            if (bridgeMouseCell.HasValue) { __result = bridgeMouseCell.Value; }
        }

        private static void BridgePreview()
        {
            Section("Bridge: landing preview");
            IntVec3 home = bridgeOldPos - bridge.Position;
            RetractableBridgeUtility.LandingPreview p = PreviewAt(0, home);
            Check(p.shipBridges == 1 && p.connected == 1 && p.spanCells.Count == BridgeGapCells, "Connects at the old berth", p.connected + "/" + p.shipBridges + ", " + p.spanCells.Count + " cells");
            p = PreviewAt(0, home + IntVec3.East * 2);
            Check(p.connected == 1 && p.spanCells.Count == BridgeGapCells - 2, "Shorter when parked two cells closer", p.spanCells.Count.ToString());
            p = PreviewAt(0, home + IntVec3.West * 4);
            Check(p.connected == 0 && p.unreachedCells.Count == bridge.Ext.maxReach, "Shows the full reach when too far", p.unreachedCells.Count.ToString());
            p = PreviewAt(1, home);
            Check(p.connected == 0 && p.unreachedCells.Count == bridge.Ext.maxReach && p.unreachedCells.All(c => c.x == p.unreachedCells[0].x), "Turns with the ship", p.unreachedCells.Count + " cells");

            bridgeShip.landingTarget = bridgeMap.Tile;
            Current.Game.CurrentMap = bridgeMap;
            CameraJumper.TryHideWorld();
            BridgeLook();
            bridgeMouseCell = bridgeShipCorner + new IntVec3(4, 0, 4);
            Find.DesignatorManager.Select(new Designator_LandTransferShip(bridgeShip, bridgeMap));
        }

        private static void BridgePreviewFar()
        {
            bridgeMouseCell = bridgeShipCorner + new IntVec3(0, 0, 4);
            waitFrames = 10;
        }

        private static void BridgeLand()
        {
            Section("Bridge: landing");
            TransferLandingUtility.skipLandingCutscene = true;
            Designator_LandTransferShip d = Find.DesignatorManager.SelectedDesignator as Designator_LandTransferShip;
            Check(d != null, "The landing designator is active");
            bridgeMouseCell = null;
            d?.DesignateSingleCell(bridgeShipCorner + new IntVec3(5, 0, 4));
            waitFrames = 60;
        }

        private static void BridgeLanded()
        {
            TransferLandingUtility.skipLandingCutscene = false;
            Check(bridge.Map == bridgeMap && bridge.Position == bridgeOldPos + IntVec3.East, "Landed one cell closer", bridge.Position.ToString());
            Check(bridge.State == RetractableBridgeState.Extending, "Starts extending by itself", bridge.State.ToString());
            BridgeTickUntil(RetractableBridgeState.Extended, 400);
            Check(bridge.State == RetractableBridgeState.Extended && DeckCells(bridgeMap) == BridgeGapCells - 1 && BridgeReachesPier(), "Connected to the pier again", DeckCells(bridgeMap) + " cells");
            BridgeLook();
        }

        private static void BridgeLog()
        {
            Section("Bridge: log");
            List<string> found;
            lock (reportLock) { found = errors.Where(e => e.Contains("Bridge") || e.Contains("Fortified")).ToList(); }
            Check(found.Count == 0, "No errors mention the bridge or FFF", string.Join(" | ", found));
        }
    }
}

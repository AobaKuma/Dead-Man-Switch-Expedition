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
    /// 臨時橋的後半段測試（接在 -Only bridge 之後）：水面上的橋、各狀態存讀檔、原版逆重船伸著橋起飛與降落。
    /// Retractable bridge over water, save/load in every state, and a vanilla gravship launch with the bridge still out.
    /// </summary>
    public static partial class AutoTest
    {
        private const string BridgeSaveName = "DMSE_AutoTest_Bridge";

        private static Map waterMap;
        private static IntVec3 waterCorner;
        private static Building_RetractableBridge waterExtended, waterExtending, waterRetracting, waterClosed, gravBridge, gravBridgeOff;
        private static Building_GravEngine gravEngine;
        private static IntVec3 gravCorner;
        private static Pawn gravPilot;
        private static Thing gravSteel;
        private static string savedStates;
        private static int bridgeWaited;

        private static void BridgeMoreStep(int n)
        {
            // 逆重船過場（起飛、降落）還在播就等。
            if (n >= 8 && bridgeWaited < 400 && (bool)AccessTools.Field(typeof(WorldComponent_GravshipController), "cutsceneInProgress").GetValue(Find.GravshipController))
            {
                bridgeWaited++;
                waitFrames = 15;
                step--;
                return;
            }
            bridgeWaited = 0;
            switch (n)
            {
                case 0: WaterSetup(); break;
                case 1: WaterChecks(); break;
                case 2: UiShot("bridge_water"); break;
                case 3: BridgeSave(); break;
                case 4: BridgeLoaded(); break;
                case 5: WaterAfterLoad(); break;
                case 6: GravshipSetup(); break;
                case 7: GravshipTakeoff(); break;
                case 8: GravshipLeft(); break;
                case 9: GravshipLanding(); break;
                case 10: GravshipLanded(); break;
                case 11: UiShot("bridge_gravship_landed"); break;
                default: BridgeLog(); Finish(); break;
            }
        }

        private static Building_RetractableBridge WaterBridge(int x, int z, Rot4 rot)
        {
            Building_RetractableBridge b = (Building_RetractableBridge)ThingMaker.MakeThing(ThingDef.Named("DMSE_RetractableBridge"));
            b.SetFaction(Faction.OfPlayer);
            return (Building_RetractableBridge)GenSpawn.Spawn(b, waterCorner + new IntVec3(x, 0, z), waterMap, rot);
        }

        private static void TickUntil(Building_RetractableBridge b, RetractableBridgeState state, int max = 400)
        {
            for (int i = 0; i < max && b.State != state; i++) { Find.TickManager.DoSingleTick(); }
        }

        private static void PutOn(Pawn pawn, IntVec3 c)
        {
            pawn.Position = c;
            pawn.Notify_Teleported();
        }

        private static string Describe(Building_RetractableBridge b)
            => b.State + " " + b.LaidCells + "/" + b.Span.Count + " auto=" + b.AutoExtend + " [" + string.Join(",", b.Span) + "]";

        private static void WaterSetup()
        {
            Section("Bridge: water");
            PlanetTile tile = TileFinder.RandomSettlementTileFor(Find.WorldGrid.Surface, Faction.OfPlayer, false, null);
            Settlement home = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
            home.Tile = tile;
            home.SetFaction(Faction.OfPlayer);
            home.Name = "Bridge test shore";
            Find.WorldObjects.Add(home);
            waterMap = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(120, 1, 120), null);
            waterMap.fogGrid.ClearAllFog();
            waterCorner = waterMap.Center - new IntVec3(18, 0, 15);
            // 36x30 空地，中間一條 5 格寬的深水道；z=11 那一排是淺水。
            foreach (IntVec3 c in new CellRect(waterCorner.x, waterCorner.z, 36, 30))
            {
                foreach (Thing t in c.GetThingList(waterMap).ToList()) { if (!(t is Pawn) && !t.Destroyed) { t.Destroy(); } }
                waterMap.roofGrid.SetRoof(c, null);
                int x = c.x - waterCorner.x;
                bool channel = x >= 15 && x < 15 + BridgeGapCells;
                waterMap.terrainGrid.SetTerrain(c, !channel ? TerrainDefOf.Soil : c.z - waterCorner.z == 11 ? TerrainDefOf.WaterShallow : TerrainDefOf.WaterDeep);
            }
            waterExtended = WaterBridge(14, 2, Rot4.East);
            waterExtending = WaterBridge(14, 5, Rot4.East);
            waterRetracting = WaterBridge(20, 8, Rot4.West);
            waterClosed = WaterBridge(14, 11, Rot4.East);
            waterClosed.AutoExtend = false;
            Current.Game.CurrentMap = waterMap;
            CameraJumper.TryHideWorld();
        }

        private static void WaterChecks()
        {
            CloseDialogs();
            PlaceWorker worker = waterExtended.def.PlaceWorkers.OfType<PlaceWorker_RetractableBridge>().Single();
            Check(worker.AllowsPlacing(waterExtended.def, waterExtended.Position, Rot4.East, waterMap).Accepted, "Can be placed facing deep water");
            Check(!worker.AllowsPlacing(waterExtended.def, waterExtended.Position, Rot4.West, waterMap).Accepted, "Cannot be placed facing soil");
            IntVec3 far = waterCorner + new IntVec3(25, 0, 2);
            TraverseParms tp = TraverseParms.For(TraverseMode.NoPassClosedDoors);
            List<IntVec3> water = new CellRect(waterCorner.x + 15, waterCorner.z + 2, BridgeGapCells, 1).Cells.ToList();
            Check(water.All(c => !c.Walkable(waterMap)), "Deep water blocks walking before the bridge is out");
            waterExtended.Extend();
            TickUntil(waterExtended, RetractableBridgeState.Extended);
            Check(waterExtended.State == RetractableBridgeState.Extended && water.All(c => TemporaryDeck.Is(waterMap.terrainGrid.FoundationAt(c))), "Extended across deep water", Describe(waterExtended));
            Check(water.All(c => c.Walkable(waterMap)) && waterMap.reachability.CanReach(waterExtended.Position, far, Verse.AI.PathEndMode.OnCell, tp), "The far shore can be walked to");

            waterExtended.Retract();
            TickUntil(waterExtended, RetractableBridgeState.Retracted);
            Check(water.All(c => c.GetTerrain(waterMap) == TerrainDefOf.WaterDeep && !c.Walkable(waterMap)), "The deep water is back after retracting");

            waterClosed.Extend();
            TickUntil(waterClosed, RetractableBridgeState.Extended);
            Check(waterClosed.State == RetractableBridgeState.Extended, "Extended across shallow water", Describe(waterClosed));
            waterClosed.Retract();
            TickUntil(waterClosed, RetractableBridgeState.Retracted);
            Check(waterClosed.State == RetractableBridgeState.Retracted && (waterCorner + new IntVec3(15, 0, 11)).GetTerrain(waterMap) == TerrainDefOf.WaterShallow, "The shallow water is back after retracting");

            // 存檔用的四種狀態：展開（上面有人和貨）、展開到一半、收到一半、收起（自動展開關掉）。
            waterExtended.Extend();
            waterRetracting.Extend();
            TickUntil(waterExtended, RetractableBridgeState.Extended);
            TickUntil(waterRetracting, RetractableBridgeState.Extended);
            waterExtending.Extend();
            waterRetracting.Retract();
            for (int i = 0; i < 200 && waterExtending.LaidCells < 2; i++) { Find.TickManager.DoSingleTick(); }
            if (bridgePawn.Spawned) { bridgePawn.DeSpawn(); }
            GenSpawn.Spawn(bridgePawn, waterExtended.Span[2], waterMap);
            bridgePawn.drafter.Drafted = true;
            GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Steel), waterExtended.Span[3], waterMap);
            Find.CameraDriver.SetRootPosAndSize((waterCorner + new IntVec3(17, 0, 7)).ToVector3Shifted(), 11f);
            waitFrames = 60;
        }

        private static string StatesNow()
            => string.Join("; ", new[] { waterExtended, waterExtending, waterRetracting, waterClosed, bridge }.Select(Describe))
               + "; deck " + DeckCells(waterMap) + "/" + DeckCells(bridgeMap);

        private static void BridgeSave()
        {
            Section("Bridge: save and load");
            Check(waterExtended.State == RetractableBridgeState.Extended && waterExtending.State == RetractableBridgeState.Extending
                && waterRetracting.State == RetractableBridgeState.Retracting && waterClosed.State == RetractableBridgeState.Retracted, "One bridge in each state before saving");
            savedStates = StatesNow();
            GameDataSaveLoader.SaveGame(BridgeSaveName);
            GameDataSaveLoader.LoadGame(BridgeSaveName);
            waitFrames = 60;
        }

        private static Building_RetractableBridge Reloaded(Building_RetractableBridge old)
            => Find.Maps.SelectMany(m => m.listerBuildings.AllBuildingsColonistOfClass<Building_RetractableBridge>()).Single(b => b.thingIDNumber == old.thingIDNumber);

        private static void BridgeLoaded()
        {
            Building_RetractableBridge before = waterExtended;
            waterMap = Find.Maps.Single(m => m.uniqueID == waterMap.uniqueID);
            bridgeMap = Find.Maps.Single(m => m.uniqueID == bridgeMap.uniqueID);
            waterExtended = Reloaded(waterExtended);
            waterExtending = Reloaded(waterExtending);
            waterRetracting = Reloaded(waterRetracting);
            waterClosed = Reloaded(waterClosed);
            bridge = Reloaded(bridge);
            bridgePawn = waterMap.mapPawns.AllPawnsSpawned.Single(p => p.thingIDNumber == bridgePawn.thingIDNumber);
            Check(before != waterExtended, "The game was really reloaded");
            string now = StatesNow();
            Check(now == savedStates, "All bridges came back in the same state (" + now + ")", now == savedStates ? null : "saved " + savedStates);
            Check(bridgePawn.Position == waterExtended.Span[2], "The pawn is still standing on the walkway");
            Check(waterExtended.Span[3].GetThingList(waterMap).Any(t => t.def == ThingDefOf.Steel), "The steel is still on the walkway");
        }

        private static void WaterAfterLoad()
        {
            Section("Bridge: after loading");
            TickUntil(waterExtending, RetractableBridgeState.Extended);
            TickUntil(waterRetracting, RetractableBridgeState.Retracted);
            TickFor(130);
            Check(waterExtending.State == RetractableBridgeState.Extended && waterExtending.LaidCells == BridgeGapCells, "Half-extended bridge finishes extending", Describe(waterExtending));
            Check(waterRetracting.State == RetractableBridgeState.Retracted, "Half-retracted bridge finishes retracting", Describe(waterRetracting));
            Check(waterExtended.State == RetractableBridgeState.Extended && bridge.State == RetractableBridgeState.Extended, "Extended bridges stay out (water and ship)", Describe(waterExtended) + " / " + Describe(bridge));
            // 橋上有人時橋座被拆。
            IntVec3 steelCell = waterExtended.Span[3];
            PutOn(bridgePawn, waterExtended.Span[2]);
            waterExtended.Destroy();
            Check(DeckCells(waterMap) == BridgeGapCells && steelCell.GetTerrain(waterMap) == TerrainDefOf.WaterDeep, "Destroying the bridge removes its walkway", DeckCells(waterMap).ToString());
            Check(bridgePawn.Spawned && !bridgePawn.Dead && !bridgePawn.Position.GetTerrain(waterMap).IsWater, "The pawn was pulled back to the shore", bridgePawn.Position.GetTerrain(waterMap).defName);
            Check(new CellRect(waterCorner.x, waterCorner.z, 36, 30).Cells.Any(c => !c.GetTerrain(waterMap).IsWater && c.GetThingList(waterMap).Any(t => t.def == ThingDefOf.Steel)), "The steel was moved to the shore");
        }

        private static CellRect GravRect() => new CellRect(gravCorner.x, gravCorner.z, 9, 9);

        private static CellRect GravPier() => new CellRect(gravCorner.x + 9 + BridgeGapCells, gravCorner.z, 9, 9);

        private static Building GravSpawn(ThingDef def, IntVec3 c, Rot4 rot)
        {
            Building b = (Building)ThingMaker.MakeThing(def);
            b.SetFaction(Faction.OfPlayer);
            return (Building)GenSpawn.Spawn(b, c, bridgeMap, rot);
        }

        private static void GravshipSetup()
        {
            Section("Bridge: gravship");
            Current.Game.CurrentMap = bridgeMap;
            CameraJumper.TryHideWorld();
            gravCorner = IntVec3.Invalid;
            for (int z = 14; z < bridgeMap.Size.z - 24 && !gravCorner.IsValid; z++)
            {
                for (int x = 14; x < bridgeMap.Size.x - 40; x++)
                {
                    if (new CellRect(x - 2, z - 2, 27, 13).Cells.All(c => c.GetTerrain(bridgeMap) == TerrainDefOf.Space))
                    {
                        gravCorner = new IntVec3(x, 0, z);
                        break;
                    }
                }
            }
            Check(gravCorner.IsValid, "Free void for the gravship", gravCorner.ToString());
            foreach (IntVec3 c in GravRect()) { bridgeMap.terrainGrid.SetFoundation(c, TerrainDefOf.Substructure); }
            foreach (IntVec3 c in GravPier()) { bridgeMap.terrainGrid.SetTerrain(c, DefDatabase<TerrainDef>.GetNamed("DMS_OrbitalPlatform")); }
            gravEngine = (Building_GravEngine)GravSpawn(ThingDefOf.GravEngine, gravCorner + new IntVec3(4, 0, 4), Rot4.North);
            // 起飛方向取自駕駛台，少了它原版會丟例外。
            GravSpawn(ThingDefOf.PilotConsole, gravCorner + new IntVec3(4, 0, 7), Rot4.North);
            if (!bridgeMap.listerThings.AnyThingWithDef(ThingDefOf.GravAnchor)) { GravSpawn(ThingDefOf.GravAnchor, GravPier().CenterCell, Rot4.North); }
            gravBridge = (Building_RetractableBridge)GravSpawn(ThingDef.Named("DMSE_RetractableBridge"), gravCorner + new IntVec3(8, 0, 4), Rot4.East);
            gravBridgeOff = (Building_RetractableBridge)GravSpawn(ThingDef.Named("DMSE_RetractableBridge"), gravCorner + new IntVec3(8, 0, 1), Rot4.East);
            gravBridgeOff.AutoExtend = false;
            gravPilot = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true));
            foreach (string s in new[] { "Apparel_Vacsuit", "Apparel_VacsuitHelmet" }) { gravPilot.apparel.Wear((Apparel)ThingMaker.MakeThing(ThingDef.Named(s)), false); }
            GenSpawn.Spawn(gravPilot, gravCorner + new IntVec3(1, 0, 1), bridgeMap);
            gravPilot.drafter.Drafted = true;

            gravBridge.Extend();
            TickUntil(gravBridge, RetractableBridgeState.Extended);
            Check(gravBridge.State == RetractableBridgeState.Extended, "Extended from the gravship to the pier", Describe(gravBridge));
            gravEngine.ForceSubstructureDirty();
            Check(gravEngine.ValidSubstructure.Count == 81, "The walkway is not part of the gravship", gravEngine.ValidSubstructure.Count.ToString());
            if (bridgePawn.Spawned) { bridgePawn.DeSpawn(); }
            GenSpawn.Spawn(bridgePawn, gravBridge.Span[1], bridgeMap);
            bridgePawn.drafter.Drafted = true;
            gravSteel = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Steel), gravBridge.Span[3], bridgeMap);
        }

        private static void GravshipTakeoff()
        {
            CloseDialogs();
            gravEngine.launchInfo = new LaunchInfo { pilot = gravPilot, quality = 1f, doNegativeOutcome = false };
            // VGE 的發射資料平常由發射儀式建立。
            VanillaGravshipExpanded.LaunchInfo_ExposeData_Patch.extendedLaunchInfos[gravEngine.launchInfo] = new VanillaGravshipExpanded.ExtendedLaunchInfo { launchSourceTile = bridgeMap.Tile };
            Find.GravshipController.InitiateTakeoff(gravEngine, waterMap.Tile);
            waitFrames = 30;
        }

        private static void GravshipLeft()
        {
            Section("Bridge: gravship left");
            Gravship ship = Current.Game.Gravship;
            Check(ship != null && !gravEngine.Spawned && ship.Things.Contains(gravBridge), "The gravship took off with the bridge aboard", ship?.ToString());
            Check(Find.Maps.Contains(bridgeMap), "The map is kept by the grav anchor");
            Check(gravBridge.State == RetractableBridgeState.Retracted && gravBridge.LaidCells == 0 && GravRect().ExpandedBy(6).Cells.All(c => !TemporaryDeck.Is(bridgeMap.terrainGrid.FoundationAt(c))), "The walkway was folded away", Describe(gravBridge));
            Check(GravRect().Cells.All(c => c.GetTerrain(bridgeMap) == TerrainDefOf.Space), "Void is left where the gravship was");
            Check(GravPier().Cells.All(c => c.GetTerrain(bridgeMap) != TerrainDefOf.Space), "The pier stayed whole");
            Check(bridgePawn.Spawned && bridgePawn.Map == bridgeMap && !bridgePawn.Dead && bridgePawn.Position.GetTerrain(bridgeMap) != TerrainDefOf.Space, "The pawn on the walkway is safe on the pier side",
                bridgePawn.Spawned ? bridgePawn.Position + " " + bridgePawn.Position.GetTerrain(bridgeMap).defName : "not spawned");
            Check(gravSteel.Spawned && gravSteel.Map == bridgeMap && gravSteel.Position.GetTerrain(bridgeMap) != TerrainDefOf.Space, "The item on the walkway is on the pier side", gravSteel.Spawned ? gravSteel.Position.ToString() : "not spawned");
            Check(!gravPilot.Spawned && ship.Pawns.Contains(gravPilot), "The pilot is aboard");
        }

        private static void GravshipLanding()
        {
            CloseDialogs();
            Gravship ship = Current.Game.Gravship;
            GravshipUtility.ArriveExistingMap(ship);
            GravshipLandingMarker marker = (GravshipLandingMarker)AccessTools.Field(typeof(WorldComponent_GravshipController), "landingMarker").GetValue(Find.GravshipController);
            Find.DesignatorManager.Deselect();
            Current.Game.CurrentMap = waterMap;
            CameraJumper.TryHideWorld();
            // 船東緣貼著水道，橋朝東伸過水面。
            GenSpawn.Spawn(marker, waterCorner + new IntVec3(10, 0, 22), waterMap);
            marker.BeginLanding(Find.GravshipController);
            AccessTools.Field(typeof(WorldComponent_GravshipController), "landingMarker").SetValue(Find.GravshipController, null);
            waitFrames = 30;
        }

        private static void GravshipLanded()
        {
            Section("Bridge: gravship landed");
            Check(gravBridge.Spawned && gravBridge.Map == waterMap && gravBridge.Position == waterCorner + new IntVec3(14, 0, 22), "The bridge landed with the gravship", gravBridge.Spawned ? gravBridge.Position.ToString() : "not spawned");
            Check(gravBridge.State == RetractableBridgeState.Extending, "Starts extending by itself after the gravship landed", Describe(gravBridge));
            Check(gravBridgeOff.Spawned && gravBridgeOff.State == RetractableBridgeState.Retracted && gravBridgeOff.CanExtend(out _), "The bridge with auto extend off stays in", Describe(gravBridgeOff));
            TickUntil(gravBridge, RetractableBridgeState.Extended);
            Check(gravBridge.State == RetractableBridgeState.Extended && gravBridge.LaidCells == BridgeGapCells, "Connected the landed gravship to the far shore", Describe(gravBridge));
            gravEngine.ForceSubstructureDirty();
            Check(gravEngine.ValidSubstructure.Count == 81, "The gravship is still its own 81 cells", gravEngine.ValidSubstructure.Count.ToString());
            CloseDialogs();
            Find.ScreenshotModeHandler.Active = false;
            Find.CameraDriver.SetRootPosAndSize((waterCorner + new IntVec3(15, 0, 21)).ToVector3Shifted(), 11f);
            waitFrames = 60;
        }
    }
}

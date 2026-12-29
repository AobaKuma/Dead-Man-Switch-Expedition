using Fortified;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using System.Collections.Generic;
using System.Linq;
using Verse;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 放棄轉移船離開後的據點（-Only abandon）：軌道據點、小行星任務地點、其他派系的軌道據點，
    /// 以及原地點消失後轉移船的飛行、降落與存讀檔。船沿用 -Only bridge 的小轉移船。
    /// Abandoning what a transfer ship left behind: the orbital home, a quest asteroid and another faction's base.
    /// </summary>
    public static partial class AutoTest
    {
        private const string AbandonSaveName = "DMSE_AutoTest_Abandon";

        private static MapParent abandonSite;
        private static Quest abandonQuest;
        private static int abandonOriginMapId;
        private static PlanetTile abandonTile;

        private static void AbandonStep(int n)
        {
            if (n >= 2 && Find.WindowStack.Windows.Any(w => w.GetType().Name.Contains("Cutscene")))
            {
                waitFrames = 30;
                step--;
                return;
            }
            switch (n)
            {
                case 0: BridgeSetup(); break;
                case 1: AbandonBeforeLaunch(); break;
                case 2: AbandonAfterLaunch(); break;
                case 3: AbandonSaveLoad(); break;
                case 4: AbandonDialog(); break;
                case 5: UiShot("abandon_confirm"); break;
                case 6: AbandonConfirmHome(); break;
                case 7: AbandonShipAfterwards(); break;
                case 8: AbandonSaveLoad(); break;
                case 9: AbandonShipReloaded(); break;
                case 10: AbandonQuestAsteroid(); break;
                case 11: AbandonFactionBase(); break;
                default: AbandonLog(); Finish(); break;
            }
        }

        private static Command_Action AbandonGizmo(MapParent site)
        {
            string label = "FFF.Transfer.Site.Abandon".Translate();
            string vanilla = "CommandAbandonHome".Translate();
            List<Command_Action> found = site.GetGizmos().OfType<Command_Action>().Where(c => c.defaultLabel == label || c.defaultLabel == vanilla).ToList();
            Check(found.Count <= 1, "At most one abandon command on " + site.Label, found.Count.ToString());
            return found.FirstOrDefault();
        }

        private static string ShipAbandonCommands()
        {
            string own = TransferText.Key("FFF.Transfer.Ship.Abandon", bridgeShip).Translate();
            string site = "FFF.Transfer.Site.Abandon".Translate();
            string vanilla = "CommandAbandonHome".Translate();
            List<string> labels = bridgeShip.GetGizmos().OfType<Command>().Select(c => c.defaultLabel).ToList();
            return labels.Count(l => l == own) + " own, " + labels.Count(l => l == site || l == vanilla) + " other";
        }

        private static Dialog_MessageBox OpenAbandonDialog(MapParent site)
        {
            CloseDialogs();
            AbandonGizmo(site)?.action();
            return Find.WindowStack.WindowOfType<Dialog_MessageBox>();
        }

        private static void AbandonBeforeLaunch()
        {
            Section("Abandon: before and during launch");
            abandonSite = bridgeMap.Parent;
            abandonTile = abandonSite.Tile;
            abandonOriginMapId = bridgeMap.uniqueID;
            Info("Origin: " + abandonSite.def.defName + " (" + abandonSite.GetType().Name + "), faction " + abandonSite.Faction?.Name);
            Info("Vanilla AbandonComp added by another mod: " + (abandonSite.GetComponent<AbandonComp>() != null));
            Command_Action c = AbandonGizmo(abandonSite);
            Check(c != null && c.Disabled, "Disabled while every colonist is there", c?.disabledReason);
            ShipSeparationUtility.DebugSeparateNow(bridgeConsole);
            waitFrames = 30;
        }

        private static void AbandonAfterLaunch()
        {
            Section("Abandon: the site left behind");
            bridgeShip = bridgeConsole.parent.Map?.Parent as WorldObject_TransferShip;
            Check(bridgeShip != null && bridgePawn.Map == bridgeShip.Map, "The ship left with a colonist aboard");
            TickFor(600);
            Check(!abandonSite.Destroyed && abandonSite.HasMap, "The site stays by itself while people or buildings are left");
            Command_Action c = AbandonGizmo(abandonSite);
            Check(c != null && !c.Disabled, "The command is available", c?.disabledReason);
            Check(ShipAbandonCommands() == "1 own, 0 other", "The parked ship keeps its own command only", ShipAbandonCommands());

            TravellingTransporters pods = (TravellingTransporters)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.TravellingTransporters);
            pods.Tile = bridgeShip.Tile;
            pods.SetFaction(Faction.OfPlayer);
            pods.destinationTile = abandonTile;
            Find.WorldObjects.Add(pods);
            c = AbandonGizmo(abandonSite);
            Check(c != null && c.Disabled, "Disabled while transport pods are on their way", c?.disabledReason);
            pods.Destroy();
            bridgeShip.landingTarget = abandonTile;
        }

        private static void AbandonSaveLoad()
        {
            Section("Abandon: save and load");
            GameDataSaveLoader.SaveGame(AbandonSaveName);
            GameDataSaveLoader.LoadGame(AbandonSaveName);
            waitFrames = 60;
        }

        private static void AbandonReload()
        {
            WorldObject_TransferShip old = bridgeShip;
            bridgeShip = Find.WorldObjects.AllWorldObjects.OfType<WorldObject_TransferShip>().Single(s => s.ID == old.ID);
            Check(old != bridgeShip && bridgeShip.HasMap, "The game was really reloaded");
            bridgePawn = bridgeShip.Map.mapPawns.AllPawnsSpawned.Single(p => p.thingIDNumber == bridgePawn.thingIDNumber);
        }

        private static void AbandonDialog()
        {
            Section("Abandon: confirmation");
            AbandonReload();
            abandonSite = Find.WorldObjects.MapParentAt(abandonTile);
            bridgeMap = abandonSite.Map;
            Check(MapComponent_PileNetwork.For(bridgeMap).transferShipDeparted, "The departure is remembered in the save");
            Pawn prisoner = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Find.FactionManager.RandomNonHostileFaction());
            GenSpawn.Spawn(prisoner, PierRect().CenterCell, bridgeMap);
            prisoner.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            Pawn husky = PawnGenerator.GeneratePawn(PawnKindDef.Named("Husky"), Faction.OfPlayer);
            GenSpawn.Spawn(husky, PierRect().CenterCell, bridgeMap);
            Dialog_MessageBox d = OpenAbandonDialog(abandonSite);
            string text = d?.text.ToString() ?? "";
            Info(text);
            List<Pawn> left = bridgeMap.mapPawns.FreeColonistsSpawned.ToList();
            Check(left.Count > 0 && left.All(p => text.Contains(p.LabelCap)), "Lists the colonists left behind", left.Count.ToString());
            Check(text.Contains(prisoner.LabelCap) && text.Contains(husky.LabelCap), "Lists the prisoner and the animal");
            Check(text.Contains(bridgeShip.Label), "Lists the ship that wanted to land here");
            Check(abandonSite.HasMap, "Nothing happens before confirming");
            waitFrames = 60;
        }

        private static void AbandonConfirmHome()
        {
            Section("Abandon: the orbital home");
            Dialog_MessageBox d = Find.WindowStack.WindowOfType<Dialog_MessageBox>();
            d.buttonAAction();
            CloseDialogs();
            Check(abandonSite.Destroyed && !Find.WorldObjects.AnyWorldObjectAt(abandonTile), "The world object is gone and its tile is free");
            Check(Find.Maps.All(m => m.uniqueID != abandonOriginMapId), "The map is gone");
            Check(bridgeShip.HasMap && bridgePawn.Spawned && bridgePawn.Map == bridgeShip.Map, "The ship and its crew are untouched");
            Check(!Find.GameEnder.gameEnding, "The game goes on");
        }

        private static void AbandonShipAfterwards()
        {
            Section("Abandon: the ship afterwards");
            Current.Game.CurrentMap = bridgeShip.Map;
            TickFor(300);
            TransferLandingUtility.BeginLanding(bridgeShip);
            Check(!bridgeShip.landingTarget.Valid, "Landing at the vanished site is cancelled");
            Check(bridgeShip.GetInspectString() != null && bridgeShip.GetGizmos().Any(), "The ship can still be inspected");
            // 起點與要降落的地點都已消失時的飛行
            List<PlanetTile> near = new List<PlanetTile>();
            Find.WorldGrid.GetTileNeighbors(bridgeShip.Tile, near);
            bridgeShip.BeginFlight(abandonTile, near.First(t => t != abandonTile && !Find.WorldObjects.AnyWorldObjectAt(t)), 60, 60, 300, 0f, null);
            bridgeShip.landingTarget = abandonTile;
            TickFor(90);
            Check(bridgeShip.InFlight, "In flight while saving", bridgeShip.phase.ToString());
            Check(ShipAbandonCommands() == "0 own, 0 other", "No abandon command on a ship in flight", ShipAbandonCommands());
        }

        private static void AbandonShipReloaded()
        {
            Section("Abandon: flight after loading");
            AbandonReload();
            for (int i = 0; i < 1000 && bridgeShip.phase != TransferPhase.ArrivalBurn; i++) { Find.TickManager.DoSingleTick(); }
            Check(bridgeShip.phase == TransferPhase.ArrivalBurn, "Coasts on and starts the arrival burn", bridgeShip.phase.ToString());
            bridgeShip.arrivalBurnTicks = 60; // 測試船沒有引擎，減速會拖很久
            TickFor(120);
            Check(!bridgeShip.InFlight && !bridgeShip.landingTarget.Valid && bridgeShip.HasMap, "Arrives and stays in orbit", bridgeShip.phase + " " + bridgeShip.landingTarget);
        }

        private static MapParent AbandonTestSite(WorldObjectDef def, Faction faction)
        {
            Check(WorldComponent_LocationGenerator.TryFindSiteTile(bridgeShip.Tile.Layer, out PlanetTile tile), "Found a free orbit tile");
            MapParent site = (MapParent)WorldObjectMaker.MakeWorldObject(def);
            site.Tile = tile;
            if (faction != null) { site.SetFaction(faction); }
            Find.WorldObjects.Add(site);
            return site;
        }

        private static void AbandonQuestAsteroid()
        {
            Section("Abandon: a quest asteroid");
            MapParent site = AbandonTestSite(DefDatabase<WorldObjectDef>.GetNamed("AsteroidBasic"), null);
            abandonQuest = Quest.MakeRaw();
            abandonQuest.name = "Abandon test quest";
            abandonQuest.root = DefDatabase<QuestScriptDef>.GetNamed("DMSE_OpportunitySite_DerelictStation");
            string tag = "Quest" + abandonQuest.id + ".site";
            site.questTags = new List<string> { tag };
            QuestPart_SpawnWorldObject spawn = new QuestPart_SpawnWorldObject { worldObject = site };
            AccessTools.Field(typeof(QuestPart_SpawnWorldObject), "spawned").SetValue(spawn, true);
            abandonQuest.AddPart(spawn);
            abandonQuest.AddPart(new QuestPart_QuestEnd { inSignal = tag + ".MapRemoved", outcome = QuestEndOutcome.Unknown });
            Find.QuestManager.Add(abandonQuest);
            abandonQuest.Accept(null);
            Map map = GetOrGenerateMapUtility.GetOrGenerateMap(site.Tile, new IntVec3(200, 1, 200), null);
            Check(AbandonGizmo(site) == null, "No command on a site the player only visits");
            MapComponent_PileNetwork.For(map).transferShipDeparted = true;
            Dialog_MessageBox d = OpenAbandonDialog(site);
            Check(d != null && d.text.ToString().Contains(abandonQuest.name), "The quest is named in the confirmation", d?.text.ToString());
            d?.buttonAAction();
            CloseDialogs();
            Check(site.Destroyed && !Find.Maps.Contains(map), "The asteroid and its map are gone");
            Check(abandonQuest.State != QuestState.Ongoing, "The quest ended by its own signal", abandonQuest.State.ToString());
        }

        private static void AbandonFactionBase()
        {
            Section("Abandon: another faction's orbital base");
            Faction owner = Find.FactionManager.AllFactionsVisible.First(f => !f.IsPlayer && f.def.humanlikeFaction && !f.defeated);
            MapParent site = AbandonTestSite(DefDatabase<WorldObjectDef>.GetNamed("SpaceSettlement"), owner);
            Map map = GetOrGenerateMapUtility.GetOrGenerateMap(site.Tile, new IntVec3(200, 1, 200), null);
            MapComponent_PileNetwork.For(map).transferShipDeparted = true;
            OpenAbandonDialog(site)?.buttonAAction();
            CloseDialogs();
            Check(!Find.Maps.Contains(map) && !site.HasMap, "The map is gone");
            Check(!site.Destroyed && site.Spawned && site.Faction == owner, "The base itself stays with its faction");
            TickFor(300);
        }

        private static void AbandonLog()
        {
            Section("Abandon: log");
            List<string> found;
            lock (reportLock) { found = errors.Where(e => !e.StartsWith("[map generation]")).ToList(); }
            Check(found.Count == 0, "No errors since the test started", string.Join(" | ", found.Select(e => e.Length > 400 ? e.Substring(0, 400) : e)));
        }
    }
}

using Fortified;
using RimWorld;
using RimWorld.Planet;
using System.IO;
using System.Linq;
using UnityEngine;
using Verse;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 無人機介面截圖（-Only aerocraftui）：機體資訊頁、出擊編組視窗、打擊規劃視窗。圖存在報告旁。
    /// Screenshots of the UAV interface: aircraft tab, sortie dialog and strike planner, saved next to the report.
    /// </summary>
    public static partial class AutoTest
    {
        private static StrikeMission uiDraft;
        private static StrikeSortie uiSortie;
        private static CompStrikeConsole uiConsole;

        private static void UiSetup()
        {
            Section("UAV: interface screenshots");
            Current.Game.CurrentMap = uavMap;
            CameraJumper.TryHideWorld();
            CompAerocraft comp = uavRail.AirframeComp;
            comp.State.faction = Faction.OfPlayer;
            comp.State.home = uavMap.Parent;
            comp.State.wear = 0.85f;
            comp.State.overhaulRequested = true;
            foreach (ResearchProjectDef r in DefDatabase<ResearchProjectDef>.AllDefs) { if (!r.IsFinished) { Find.ResearchManager.FinishProject(r); } }
            Find.WindowStack.TryRemove(typeof(Dialog_MessageBox));
            ThingDef mavDef = DefDatabase<ThingDef>.GetNamed("DMSE_Missile_Maverick");
            Thing mav = ThingMaker.MakeThing(mavDef);
            Check(AerocraftHardpoints.Mount(comp, mav, 0, out string why) != null, "A Maverick mounts for the screenshot", why);
            comp.State.SetOrder(0, AerocraftSlotOrderKind.Empty);
            GenSpawn.Spawn(ThingMaker.MakeThing(mavDef), uavMap.Center + new IntVec3(-4, 0, -4), uavMap);
            Thing table = GenSpawn.Spawn(MakeBuilding(DefDatabase<ThingDef>.GetNamed("DMSE_StrikePlanningTable")), uavMap.Center + new IntVec3(-6, 0, -6), uavMap, Rot4.North);
            uiConsole = table.TryGetComp<CompStrikeConsole>();
            uiDraft = new StrikeMission
            {
                targetTile = TileAtDistance(uavMap.Tile, 3f, 6f), state = StrikeMissionState.Planning,
                createdTick = Find.TickManager.TicksGame, name = "UI test",
            };
            uiDraft.waves.Add(new StrikeWave());
            uiSortie = SortiePlanning.NewSortie(uavRail.Airframe, uavMap, uiDraft);
            UiOpenTab(uavRail);
        }

        private static void UiOpenTab(Thing thing)
        {
            foreach (Window w in Find.WindowStack.Windows.Where(w => w.layer == WindowLayer.Dialog || w is LudeonTK.EditWindow_Log).ToList()) { w.Close(false); }
            Find.Selector.ClearSelection();
            Find.CameraDriver.JumpToCurrentMapLoc(thing.Position);
            Find.Selector.Select(thing, false, false);
            InspectPaneUtility.OpenTab(typeof(ITab_Aerocraft));
            waitFrames = 60;
        }

        private static void UiShot(string name)
        {
            ScreenCapture.CaptureScreenshot(Path.Combine(Path.GetDirectoryName(reportPath), name + ".png"));
            Check(true, "Screenshot " + name);
            waitFrames = 20;
        }

        /// <summary>視窗逐一開給下一步截圖。</summary>
        private static void UiOpenWindow(Window window)
        {
            foreach (Window w in Find.WindowStack.Windows.Where(w => w.layer == WindowLayer.Dialog).ToList()) { w.Close(false); }
            foreach (Window w in Find.WindowStack.Windows.Where(w => w.layer == WindowLayer.Dialog || w is LudeonTK.EditWindow_Log).ToList()) { w.Close(false); }
            Find.Selector.ClearSelection();
            Find.WindowStack.Add(window);
            waitFrames = 60;
        }

        /// <summary>跑道頭（北、東向）與停機坪（空的、停著飛機）的地面標線。Ground markings of the runway head and hangar pad.</summary>
        private static void UiGround()
        {
            foreach (Window w in Find.WindowStack.Windows.Where(w => w.layer == WindowLayer.Dialog || w is LudeonTK.EditWindow_Log).ToList()) { w.Close(false); }
            Find.Selector.ClearSelection();
            IntVec3 c = new IntVec3(50, 0, 82);
            ClearArea(CellRect.FromLimits(c.x - 12, c.z - 12, c.x + 12, c.z + 12));
            ThingDef head = DefDatabase<ThingDef>.GetNamed("DMSE_Building_RunwayHead"), pad = DefDatabase<ThingDef>.GetNamed("DMSE_Building_HangarPad");
            foreach (IntVec3 f in CellRect.CenteredOn(c, 12)) { uavMap.terrainGrid.SetTerrain(f, f.x < c.x ? TerrainDefOf.Concrete : TerrainDefOf.Soil); }
            GenSpawn.Spawn(MakeBuilding(head), c + new IntVec3(-5, 0, 4), uavMap, Rot4.North);
            GenSpawn.Spawn(MakeBuilding(head), c + new IntVec3(5, 0, 4), uavMap, Rot4.East);
            GenSpawn.Spawn(MakeBuilding(pad), c + new IntVec3(-5, 0, -5), uavMap, Rot4.North);
            GenSpawn.Spawn(MakeBuilding(pad), c + new IntVec3(5, 0, -5), uavMap, Rot4.East);
            GenSpawn.Spawn(MakeBuilding(MediumUavDef), c + new IntVec3(5, 0, -5), uavMap, Rot4.East);
            Find.CameraDriver.SetRootPosAndSize(c.ToVector3Shifted(), 14f);
            waitFrames = 60;
        }

        /// <summary>站點地圖上的無人機指令列與掃射。UAV orders on the site map, and a strafing run.</summary>
        private static void UiSite()
        {
            Settlement site = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
            site.Tile = TileAtDistance(uavMap.Tile, 1.5f, 3f);
            site.SetFaction(Find.FactionManager.RandomEnemyFaction(allowHidden: false, allowDefeated: false, allowNonHumanlike: false));
            site.Name = "UAV screenshot target";
            Find.WorldObjects.Add(site);
            WorldObject_Aerocraft craft = MakeCraft(uavMap.Tile, Faction.OfPlayer);
            AerocraftHardpointSpec spec = AerocraftHardpoints.SpecFor(AerocraftExtension.Of(UavDef), 1);
            spec.acceptsPods = true;
            CompAerocraft comp = craft.Airframe.TryGetComp<CompAerocraft>();
            Check(AerocraftHardpoints.MountPod(comp, DefDatabase<AerocraftWeaponPodDef>.GetNamed("DMSE_Pod_Gun"), 1, out string mw), "Gun pod mounts", mw);
            AerocraftHardpoints.Mount(comp, ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("DMSE_Missile_Maverick")), 0, out _);
            AerocraftExtension.Of(UavDef).hardpoints.Add(new AerocraftHardpointSpec { acceptsPods = true });
            comp.State.hardpoints.Add(new AerocraftHardpoint { slot = 2, pod = DefDatabase<AerocraftWeaponPodDef>.GetNamed("DMSE_Pod_Rocket"), podPasses = 2 });
            AerocraftExtension.Of(UavDef).passFlyBy = AerocraftExtension.Of(MediumUavDef).passFlyBy;
            TickFor(130);
            Check(craft.AttackSite(site.Tile, out string why), "The UAV heads for the site", why);
            TickUntil(() => craft.OverSite, 6000);
            Map map = site.Map;
            Current.Game.CurrentMap = map;
            CameraJumper.TryHideWorld();
            Find.MainTabsRoot.EscapeCurrentTab(false);
            Find.Selector.ClearSelection();
            map.weatherManager.TransitionTo(WeatherDefOf.Clear);
            Check(craft.OrderStrafe(map.Center, out string sw), "A run is ordered", sw);
            FlyByThing plane = null;
            TickUntil(() => (plane = map.listerThings.AllThings.OfType<FlyByThing>().FirstOrDefault()) != null && plane.ageTicks > -25f, 1500);
            Check(plane != null, "The fly-by is on the map");
            foreach (Window w in Find.WindowStack.Windows.Where(w => w is LudeonTK.EditWindow_Log).ToList()) { w.Close(false); }
            Find.CameraDriver.SetRootPosAndSize((plane?.Position ?? map.Center).ToVector3Shifted(), 20f);
            waitFrames = 10;
        }

        private static void UiStep(int n)
        {
            switch (n)
            {
                case 0: AerocraftSetup(); break;
                case 1: UiSetup(); break;
                case 2: UiShot("ui_tab_mounted"); break;
                case 3:
                    uavRail.AirframeComp.State.wear = 0.1f;
                    uavRail.AirframeComp.State.overhaulRequested = false;
                    uavRail.AirframeComp.State.SetOrder(0, AerocraftSlotOrderKind.Keep);
                    UiOpenTab(uavRail);
                    break;
                case 4: UiShot("ui_tab_normal"); break;
                case 5: UiOpenWindow(new Dialog_StrikeSortie(uiDraft, uiSortie, uavMap, null)); break;
                case 6: UiShot("ui_sortie_new"); break;
                case 7: uiDraft.sorties.Add(uiSortie); uiSortie.gate = null; UiOpenWindow(new Dialog_StrikeSortie(uiDraft, uiSortie, uavMap, null)); break;
                case 8: UiShot("ui_sortie_invalid"); break;
                case 9: uiSortie.gate = uavRail; UiOpenWindow(new Dialog_StrikePlan(uiConsole, uiDraft)); break;
                case 10: UiShot("ui_plan"); break;
                case 11: UiGround(); break;
                case 12: UiShot("ui_runway"); break;
                case 13: UiSite(); break;
                case 14: UiShot("ui_site"); break;
                default: Finish(); break;
            }
        }
    }
}

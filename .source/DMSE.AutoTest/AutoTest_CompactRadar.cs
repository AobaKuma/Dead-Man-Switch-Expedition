using DMSE;
using Fortified;
using RimWorld;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 緊湊雷達與步兵雷達（-Only compactradar）：Def 數值、工作台配方、背包部署與拾起、內置電池的耗電／充電／存檔、
    /// 需要操作員的瞄準具，以及實機攔截與模擬的比對。見 docs/緊湊與步兵雷達_數值設計.md。
    /// Compact and infantry radars: defs, recipe, deploy and pick up, built-in battery, live intercepts.
    /// </summary>
    public static partial class AutoTest
    {
        private const string CompactSaveName = "DMSE_AutoTest_CompactRadar";
        private static ThingDef crSearch, crSight;
        private static float crStored;

        private static void CompactRadarStep(int n)
        {
            switch (n)
            {
                case 0: AirDefenseSetup(); CompactRadarDefs(); break;
                case 1: CompactRadarDeploy(crSearch); break;
                case 2: CompactRadarDeploy(crSight); break;
                case 3: CompactRadarBattery(); break;
                case 4: LiveVsSim(CompactDefense("DMSE_CompactFireControlRadar"), "DMSE_MissileBody_Light", 4, 30, 30); break;
                case 5: LiveVsSim(CompactDefense("DMSE_InfantryFireControlSight"), "DMSE_MissileBody_Loiter", 2, 60, 40); break;
                case 6: LiveVsSim(CompactDefense("DMSE_InfantryFireControlSight"), "DMSE_MissileBody_Shahed", 2, 60, 30); break;
                case 7: CompactRadarMatrix(); CompactRadarLineup(); break;
                case 8: UiShot("compact_radars"); break;
                case 9: CompactRadarSave(); break;
                case 10: CompactRadarReloaded(); break;
                default: Finish(); break;
            }
        }

        private static int CompactDefense(string def)
            => BenchmarkDef.defenses.FindIndex(d => d.buildings != null && d.buildings.Any(b => b.thingDef.defName == def));

        private static void CompactRadarDefs()
        {
            Section("Compact radars: defs");
            crSearch = DefDatabase<ThingDef>.GetNamed("DMSE_InfantrySearchRadar");
            crSight = DefDatabase<ThingDef>.GetNamed("DMSE_InfantryFireControlSight");
            ThingDef search = DefDatabase<ThingDef>.GetNamed("DMSE_CompactSearchRadar");
            ThingDef control = DefDatabase<ThingDef>.GetNamed("DMSE_CompactFireControlRadar");
            var full = DefDatabase<ThingDef>.GetNamed("DMSE_FireControlRadar").GetCompProperties<CompProperties_FireControlRadar>();
            var compact = control.GetCompProperties<CompProperties_FireControlRadar>();
            var sight = crSight.GetCompProperties<CompProperties_FireControlRadar>();
            Check(search.size == new IntVec2(3, 1) && control.size == new IntVec2(2, 2) && crSearch.size == IntVec2.One && crSight.size == IntVec2.One, "Sizes are 3x1, 2x2, 1x1, 1x1");
            Check(compact.maxTargets == 4 && compact.lockOnTicks == Mathf.RoundToInt(full.lockOnTicks * 1.5f), "Compact fire control: 4 channels, 1.5x lock time", compact.lockOnTicks + " vs " + full.lockOnTicks);
            Check(compact.supportsStrikeGuidance && sight.supportsStrikeGuidance, "Both fire controls can guide strike missiles");
            Check(sight.maxTargets == 1 && crSight.HasComp(typeof(CompMannable)), "The sight has one channel and needs an operator");
            foreach (ThingDef def in new[] { search, control, crSearch, crSight })
            {
                Check(def.uiIcon != null && def.uiIcon != BaseContent.BadTex, def.defName + " has an icon");
                Info(def.defName + " market value " + def.BaseMarketValue.ToString("0"));
            }
            foreach (ThingDef def in new[] { crSearch, crSight })
            {
                RecipeDef recipe = DefDatabase<RecipeDef>.AllDefsListForReading.FirstOrDefault(r => r.ProducedThingDef == def);
                Check(recipe != null && recipe.AllRecipeUsers.Any(u => u.defName == "DMS_TableMachinePrinter"), def.defName + " has a workbench recipe", recipe?.defName);
                if (recipe == null) { continue; }
                Pawn crafter = CompactSoldier(uavMap.Center + new IntVec3(0, 0, 25));
                List<Thing> made = GenRecipe.MakeRecipeProducts(recipe, crafter, new List<Thing>(), null, crafter).ToList();
                Check(made.Count == 1 && made[0] is MinifiedThingDeployable m && m.InnerThing?.def == def, "The recipe yields a carried " + def.defName, made.FirstOrDefault()?.ToString());
                crafter.Destroy();
            }
        }

        private static Pawn CompactSoldier(IntVec3 cell)
        {
            Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, mustBeCapableOfViolence: true));
            return (Pawn)GenSpawn.Spawn(pawn, cell, uavMap);
        }

        /// <summary>背包 → 部署 → 運作 → 拾起回背包，電量全程保留。</summary>
        private static void CompactRadarDeploy(ThingDef def)
        {
            Section("Infantry device: carry, deploy, pick up - " + def.defName);
            Pawn pawn = CompactSoldier(uavMap.Center);
            pawn.drafter.Drafted = true;
            Thing inner = MakeBuilding(def);
            inner.TryGetComp<CompBuiltInBattery>().Stored = 30f;
            Thing carried = inner.MakeMinified();
            Check(carried is MinifiedThingDeployable && pawn.inventory.innerContainer.TryAdd(carried), "It fits in the inventory", carried.LabelCap);
            Find.Selector.ClearSelection();
            Current.Game.CurrentMap = uavMap;
            Find.Selector.Select(pawn, false, false);
            Check(pawn.GetGizmos().OfType<Command_Target>().Any(g => g.defaultLabel == inner.Label && !g.Disabled), "The drafted carrier has a deploy button", inner.Label);
            Check(!carried.GetInspectString().NullOrEmpty(), "It can be inspected while stowed", carried.GetInspectString().Replace("\n", " | "));
            pawn.Rotation = Rot4.North;
            IntVec3 cell = pawn.Position + IntVec3.North;
            Check(((MinifiedThingDeployable)carried).Deploy(cell, pawn) && inner.Spawned && inner.Position == cell, "It deploys on the adjacent cell");
            var device = (Building)inner;
            CompAirDefenseDevice radar = device.GetComp<CompAirDefenseDevice>();
            CompBuiltInBattery battery = device.GetComp<CompBuiltInBattery>();
            bool manned = device.GetComp<CompMannable>() != null;
            if (manned) { Check(!radar.Active, "It does nothing without an operator"); }
            TickFor(300);
            if (manned) { Check(device.GetComp<CompMannable>().MannedNow, "The carrier mans it after deploying"); }
            Check(radar.Active, "It runs on its battery without a power grid", device.GetInspectString().Replace("\n", " | "));
            Check(battery.Stored < 30f, "The battery drains while it runs", battery.Stored.ToString("0.000") + " Wd");
            if (manned)
            {
                pawn.jobs.StopAll();
                pawn.drafter.Drafted = false;
                pawn.drafter.Drafted = true;
                TickFor(5);
                float idle = battery.Stored;
                TickFor(200);
                Check(!radar.Active && Mathf.Approximately(idle, battery.Stored), "Without an operator it stops and saves power");
            }
            float before = battery.Stored;
            device.GetComp<CompUseEffect>().DoEffect(pawn);
            Thing back = pawn.inventory.innerContainer.FirstOrDefault(t => t is MinifiedThing m && m.InnerThing == device);
            Check(back != null && !device.Spawned, "Picking it up puts it back in the inventory");
            Check(Mathf.Approximately(before, battery.Stored), "The charge is kept", battery.Stored.ToString("0.000") + " Wd");
            pawn.Destroy();
        }

        /// <summary>離網耗電速率、耗盡停機、開關省電、接上電網自動充電並繼續運作。</summary>
        private static void CompactRadarBattery()
        {
            Section("Built-in battery");
            IntVec3 cell = uavMap.Center + new IntVec3(0, 0, 8);
            var device = (Building)GenSpawn.Spawn(MakeBuilding(crSearch), cell, uavMap);
            CompBuiltInBattery battery = device.GetComp<CompBuiltInBattery>();
            CompSearchRadar radar = device.GetComp<CompSearchRadar>();
            CompPowerTrader power = device.GetComp<CompPowerTrader>();
            Check(battery.Full, "A new device starts fully charged");
            TickFor(1000);
            float used = battery.Props.capacity - battery.Stored, want = power.Props.PowerConsumption * 1000f / 60000f;
            Check(Mathf.Abs(used - want) < want * 0.02f, "It drains at its rated power", used.ToString("0.000") + " Wd, expected " + want.ToString("0.000"));
            battery.Stored = battery.Props.capacity;
            Info("Full charge lasts " + battery.HoursLeft.ToString("0.0") + " h; sight " + (crSight.GetCompProperties<CompProperties_BuiltInBattery>().capacity / crSight.GetCompProperties<CompProperties_Power>().PowerConsumption * 24f).ToString("0.0") + " h");
            Check(GuidanceType.PowerDraw(device) > 0f, "Electromagnetic seekers see it running on battery");
            battery.Stored = 0.01f;
            TickFor(20);
            Check(battery.Stored <= 0f && !radar.Active, "An empty battery shuts it down");

            // 旁邊新建有電的電網：應自動接線、恢復運作並充電。
            var conduit = (Building)GenSpawn.Spawn(MakeBuilding(ThingDefOf.PowerConduit), cell + new IntVec3(2, 0, 0), uavMap);
            var bank = (Building)GenSpawn.Spawn(MakeBuilding(ThingDefOf.Battery), cell + new IntVec3(3, 0, 0), uavMap);
            bank.GetComp<CompPowerBattery>().SetStoredEnergyPct(1f);
            GridTick(400);
            Info("conduit spawned " + conduit.Spawned + ", net " + (conduit.PowerComp?.PowerNet != null) + ", stored " + conduit.PowerComp?.PowerNet?.CurrentStoredEnergy() + ", device parent " + power.connectParent?.parent);
            Check(power.PowerOn && radar.Active, "A powered grid built nearby connects it", device.GetInspectString().Replace("\n", " | "));
            Check(battery.Stored > 0f, "It charges from the grid", battery.Stored.ToString("0.000") + " Wd");
            var second = (Building)GenSpawn.Spawn(MakeBuilding(crSearch), cell + new IntVec3(0, 0, 2), uavMap);
            second.GetComp<CompBuiltInBattery>().Stored = 0f;
            GridTick(400);
            Check(second.GetComp<CompPowerTrader>().PowerOn && second.GetComp<CompBuiltInBattery>().Stored > 0f, "One set up next to an existing grid charges too", second.GetComp<CompBuiltInBattery>().Stored.ToString("0.000") + " Wd");
            second.Destroy();
            battery.Stored = battery.Props.capacity;
            TickFor(5);
            Check(Mathf.Approximately(power.PowerOutput, -power.Props.PowerConsumption), "A full battery stops drawing extra power", power.PowerOutput.ToString("0") + " W");

            // 電網斷電：無縫轉成電池。
            bank.Destroy();
            bool alwaysOn = true;
            for (int i = 0; i < 300; i++) { GridTick(1); alwaysOn &= radar.Active; }
            Check(alwaysOn && !power.PowerOn && battery.Stored < battery.Props.capacity, "When the grid fails it switches to the battery without a gap");
            device.Destroy();
        }

        /// <summary>原版在每個畫面更新時（Map.MapUpdate）才重建電網；測試在同一畫面內連跑 ticks，要自己更新。</summary>
        private static void GridTick(int ticks)
        {
            for (int i = 0; i < ticks; i++)
            {
                uavMap.powerNetManager.UpdatePowerNetsAndConnections_First();
                Find.TickManager.DoSingleTick();
            }
        }

        private static void CompactRadarMatrix()
        {
            Section("Compact radars: benchmark");
            int[] columns = { 2, CompactDefense("DMSE_CompactFireControlRadar"), 1, CompactDefense("DMSE_InfantryFireControlSight") };
            Info("full search+FC | compact search+FC | field air defense x2 | infantry set (leak with 1 missile / default salvo / capacity / detection tiles / warning ticks)");
            foreach (MissileBodyDef threat in BenchmarkDef.threats)
            {
                string row = threat.defName.Replace("DMSE_MissileBody_", "").PadRight(18);
                foreach (int c in columns)
                {
                    BVRDefenseModel model = BVRDefenseModel.Build(BenchmarkDef.defenses[c]);
                    BVRThreatModel target = BVRThreatModel.Build(threat);
                    BVRBenchmarkScenario scenario = BVRBenchmarkScenario.Default;
                    BVRBenchmarkResult r = BVRBenchmarkSim.Run(model, target, scenario);
                    scenario.salvo = 1;
                    scenario.trials = 2000;
                    string single = (BVRBenchmarkSim.Run(model, target, scenario).LeakRate * 100f).ToString("0") + "% / ";
                    scenario.salvo = BVRBenchmarkScenario.Default.salvo;
                    scenario.trials = 100;
                    row += (single + (r.LeakRate * 100f).ToString("0") + "% / " + BVRBenchmarkSim.Capacity(model, target, scenario) + " / " + r.detectionTiles.ToString("0.0") + " / " + r.WarningTicks.ToString("0")).PadRight(33);
                }
                Info(row);
            }
        }

        private static void CompactRadarLineup()
        {
            foreach (Building b in adBattery) { if (!b.Destroyed) { b.Destroy(); } }
            adBattery.Clear();
            TickFor(3000); // 等發射煙霧散去再拍
            string[] names = { "DMSE_CompactSearchRadar", "DMSE_CompactFireControlRadar", "DMSE_InfantrySearchRadar", "DMSE_InfantryFireControlSight" };
            for (int i = 0; i < names.Length; i++)
            {
                ThingDef def = DefDatabase<ThingDef>.GetNamed(names[i]);
                IntVec3 at = uavMap.Center + new IntVec3(-7 + i * 4, 0, 2);
                adBattery.Add((Building)GenSpawn.Spawn(MakeBuilding(def), at, uavMap, Rot4.North));
                adBattery.Add((Building)GenSpawn.Spawn(MakeBuilding(def), at + new IntVec3(0, 0, -5), uavMap, Rot4.East));
                if (i >= 2) { GenSpawn.Spawn(MakeBuilding(def).MakeMinified(), at + new IntVec3(0, 0, -8), uavMap); }
            }
            foreach (Window w in Find.WindowStack.Windows.Where(w => w.layer == WindowLayer.Dialog || w is LudeonTK.EditWindow_Log).ToList()) { w.Close(false); }
            Current.Game.CurrentMap = uavMap;
            foreach (Building b in adBattery) { b.GetComp<CompPowerTrader>().PowerOn = true; }
            Messages.Clear();
            Find.CameraDriver.SetRootPosAndSize(uavMap.Center.ToVector3Shifted(), 11f);
            Find.Selector.ClearSelection();
            Find.Selector.Select(adBattery[4], false, false);
            waitFrames = 90;
        }

        private static void CompactRadarSave()
        {
            Section("Compact radars: save and load");
            CompBuiltInBattery battery = adBattery[4].GetComp<CompBuiltInBattery>();
            battery.Stored = crStored = 33f;
            GameDataSaveLoader.SaveGame(CompactSaveName);
            uavMap = null;
            GameDataSaveLoader.LoadGame(CompactSaveName);
            waitFrames = 60;
        }

        private static void CompactRadarReloaded()
        {
            Building device = Find.Maps.SelectMany(m => m.listerBuildings.allBuildingsColonist).FirstOrDefault(b => b.def == crSearch && Mathf.Abs(b.GetComp<CompBuiltInBattery>().Stored - crStored) < 1f);
            Check(device != null, "The charge survives a reload", device?.GetComp<CompBuiltInBattery>().Stored.ToString("0.00"));
            if (device == null) { return; }
            TickFor(100);
            Check(device.GetComp<CompSearchRadar>().Active && device.GetComp<CompBuiltInBattery>().Stored < crStored, "It keeps running on its battery after a reload");
        }
    }
}

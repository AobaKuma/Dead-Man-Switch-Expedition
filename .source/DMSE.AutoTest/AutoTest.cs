using HarmonyLib;
using PipeSystem;
using RimWorld;
using RimWorld.Planet;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using UnityEngine;
using VanillaGravshipExpanded;
using Verse;
using Verse.AI.Group;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 只在以 -dmseautotest 啟動時作用（run_autotest.ps1 會加上 -quicktest 與隔離的 -savedatafolder）。
    /// 把 quick test 的墜毀劇本換成「叛逃者」（DMSE_Deviant，軌道船塢開局），在 VGE 下檢查開局燃料、氧氣與管線，寫報告後關閉遊戲。
    /// Only acts with -dmseautotest. Replaces the quick test game with The Deviant (orbital shipyard start)
    /// and checks the VGE starting-ship fuel, oxygen and pipes, then writes a report and quits.
    /// </summary>
    public class AutoTestMod : Mod
    {
        public AutoTestMod(ModContentPack content) : base(content)
        {
            if (!AutoTest.Active)
            {
                return;
            }
            AutoTest.Init();
            Harmony harmony = new Harmony("Aoba.DeadManSwitch.Expedition.AutoTest");
            harmony.Patch(AccessTools.Method(typeof(Log), nameof(Log.Error), new[] { typeof(string) }),
                prefix: new HarmonyMethod(typeof(AutoTest), nameof(AutoTest.LogErrorPrefix)));
            harmony.Patch(AccessTools.Method(typeof(Log), nameof(Log.Warning), new[] { typeof(string) }),
                prefix: new HarmonyMethod(typeof(AutoTest), nameof(AutoTest.LogWarningPrefix)));
            harmony.Patch(AccessTools.Method(typeof(Log), nameof(Log.Message), new[] { typeof(string) }),
                prefix: new HarmonyMethod(typeof(AutoTest), nameof(AutoTest.LogMessagePrefix)));
            harmony.Patch(AccessTools.Method(typeof(Root_Play), nameof(Root_Play.SetupForQuickTestPlay)),
                prefix: new HarmonyMethod(typeof(AutoTest), nameof(AutoTest.SetupPrefix)));
        }
    }

    public class AutoTestGameComponent : GameComponent
    {
        public AutoTestGameComponent(Game game)
        {
        }

        public override void GameComponentUpdate()
        {
            if (AutoTest.Active)
            {
                AutoTest.Update();
            }
        }
    }

    public static partial class AutoTest
    {
        private const string ScenarioDefName = "DMSE_Deviant";
        private const int DefaultTimeoutMinutes = 20;

        /// <summary>氧氣泵把房間補成有空氣要跑的 tick 數。Ticks given to the pumps to pressurize the rooms.</summary>
        private const int PressurizeTicks = 30000;
        private const int RefillTicks = 5000;

        public static bool Active => GenCommandLine.CommandLineArgPassed("dmseautotest");

        private static readonly Stopwatch clock = new Stopwatch();
        private static readonly object reportLock = new object();
        private static readonly StringBuilder body = new StringBuilder();
        private static readonly List<string> errors = new List<string>();
        private static readonly List<string> warnings = new List<string>();
        private static readonly List<string> stationMessages = new List<string>();
        private static Timer watchdog;
        private static string reportPath;
        private static string seed;
        private static string phase = "loading mods";
        private static int passed;
        private static int failed;
        private static int step;
        private static int waitFrames;
        private static int frame;
        private static int quitFrame = -1;
        private static bool finished;
        private static string only;

        private static float oxygenAtStart;

        public static void Init()
        {
            clock.Start();
            reportPath = GenCommandLine.TryGetCommandLineArg("dmsereport", out string path) && !path.NullOrEmpty()
                ? path
                : Path.Combine(GenFilePaths.SaveDataFolderPath, "DMSE_AutoTest_Report.txt");
            seed = GenCommandLine.TryGetCommandLineArg("dmseseed", out string s) && !s.NullOrEmpty() ? s : "dmseautotest";
            only = GenCommandLine.TryGetCommandLineArg("dmseonly", out string o) && !o.NullOrEmpty() ? o.ToLowerInvariant() : null;
            int minutes = GenCommandLine.TryGetCommandLineArg("dmsetimeout", out string m) && int.TryParse(m, out int parsed) ? parsed : DefaultTimeoutMinutes;
            watchdog = new Timer(_ =>
            {
                Info("Timed out after " + minutes + " minutes in phase \"" + phase + "\".");
                failed++;
                WriteReport();
                Environment.Exit(2);
            }, null, TimeSpan.FromMinutes(minutes), Timeout.InfiniteTimeSpan);
            WriteReport();
        }

        public static void LogErrorPrefix(string text)
        {
            lock (reportLock)
            {
                errors.Add("[" + phase + "] " + text);
            }
        }

        public static void LogMessagePrefix(string text)
        {
            if (text != null && text.StartsWith("[DMSE] Modular station:"))
            {
                lock (reportLock)
                {
                    stationMessages.Add(text);
                }
            }
        }

        public static void LogWarningPrefix(string text)
        {
            lock (reportLock)
            {
                warnings.Add("[" + phase + "] " + text);
            }
        }

        /// <summary>Root_Play.SetupForQuickTestPlay with The Deviant; its ScenPart_ForcedMap picks the orbit tile during world generation.</summary>
        public static bool SetupPrefix()
        {
            ScenarioDef scenarioDef = DefDatabase<ScenarioDef>.GetNamedSilentFail(ScenarioDefName);
            if (scenarioDef == null)
            {
                Check(false, "Scenario " + ScenarioDefName + " is loaded");
                Finish();
                return true;
            }
            try
            {
                phase = "world generation";
                Current.ProgramState = ProgramState.Entry;
                Game.ClearCaches();
                Current.Game = new Game();
                Current.Game.InitData = new GameInitData();
                Current.Game.Scenario = scenarioDef.scenario.CopyForEditing();
                Find.Scenario.PreConfigure();
                Current.Game.storyteller = new Storyteller(StorytellerDefOf.Cassandra, DifficultyDefOf.Rough);
                Current.Game.World = WorldGenerator.GenerateWorld(0.3f, seed, OverallRainfall.Normal, OverallTemperature.Normal, OverallPopulation.Normal, LandmarkDensity.Normal);
                if (!Find.GameInitData.startingTile.Valid)
                {
                    Find.GameInitData.ChooseRandomStartingTile();
                }
                // 船塢結構 158x112，原版 quick test 的 150 放不下。The shipyard is 158x112.
                Find.GameInitData.mapSize = 250;
                Find.GameInitData.startedFromEntry = true;
                phase = "starting pawns";
                Find.Scenario.PostIdeoChosen();
                phase = "map generation";
            }
            catch (Exception ex)
            {
                Check(false, "Game setup in phase \"" + phase + "\"", ex.ToString());
                WriteReport();
                throw;
            }
            return false;
        }

        public static void Update()
        {
            frame++;
            if (quitFrame >= 0)
            {
                if (frame - quitFrame > 240)
                {
                    Environment.Exit(failed == 0 ? 0 : 1);
                }
                return;
            }
            if (finished || Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null || LongEventHandler.AnyEventNowOrWaiting)
            {
                return;
            }
            DrawSampleIfPlaying(); // 拖車繪製測試要逐格取樣
            if (waitFrames > 0)
            {
                waitFrames--;
                return;
            }
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            try
            {
                // 野生動物會走進跑道與起降坪淨空區，讓起飛檢查隨機失敗：每一步開始前清掉。Wild animals block take-off lanes at random.
                ClearWildAnimals();
                if (only == "aerocraftui") { UiStep(step); if (finished) { return; } }
                else if (only == "towcart") { TowStep(step); if (finished) { return; } }
                else if (only == "bridge") { BridgeStep(step); if (finished) { return; } }
                else if (only == "abandon") { AbandonStep(step); if (finished) { return; } }
                else if (only == "compactradar") { CompactRadarStep(step); if (finished) { return; } }
                else if (only == "bvrguide") { BVRGuideStep(step); if (finished) { return; } }
                else if (only == "relocation") { RelocationStep(step); if (finished) { return; } }
                else if (only == "engagerange") { if (step == 0) { AirDefenseSetup(); } else if (step <= 6) { EngagementRangeChecks(); } else { Finish(); return; } }
                else if (only == "airdefense") { AirDefenseStep(step); if (finished) { return; } }
                else if (only == "podaim") { PodAimStep(step); if (finished) { return; } }
                else if (only == "lightloiter") { LightLoiterStep(step); if (finished) { return; } }
                else if (only == "hellfire") { HellfireStep(step); if (finished) { return; } }
                else if (only == "cebridge") { CEBridgeStep(step); if (finished) { return; } }
                else if (only == "ceshelling") { CEShellingStep(step); if (finished) { return; } }
                else if (only == "ceciws") { CECiwsStep(step); if (finished) { return; } }
                else if (only == "cemarks") { CEMarksStep(step); if (finished) { return; } }
                else if (only == "cetracks") { CETracksStep(step); if (finished) { return; } }
                else if (only == "shells") { VanillaShellsStep(step); if (finished) { return; } }
                else if (only == "aerocraft")
                {
                    switch (step)
                    {
                        case 0: AerocraftSetup(); break;
                        case 1: AerocraftFlight(); break;
                        case 2: AerocraftAbort(); break;
                        case 3: AerocraftCombat(); break;
                        case 4: AerocraftStrike(); break;
                        case 5: AerocraftAirToAir(); break;
                        case 6: AerocraftSiteAttack(); break;
                        case 7: AerocraftRecoveryNet(); break;
                        case 8: AerocraftCrash(); break;
                        case 9: AerocraftRunway(); break;
                        case 10: AerocraftRelocate(); break;
                        case 11: AerocraftVtolPad(); break;
                        case 12: AerocraftRefitStep(); break;
                        case 13: AerocraftMountAndRelay(); break;
                        case 14: AerocraftStrikePlanner(); break;
                        case 15: AerocraftSortieStep(); break;
                        case 16: AerocraftRunwaySortieStep(); break;
                        case 17: RunwayMunitionStep(); break;
                        case 18: AerocraftTugSortie(); break;
                        default: Finish(); return;
                    }
                }
                else switch (step)
                {
                    case 0: Arrival(); break;
                    case 1: Storage(); break;
                    case 2: Networks(); break;
                    case 3: Pressurize(); break;
                    case 4: AngledHull(); break;
                    case 5: IceAsteroidGenerate(); break;
                    case 6: IceAsteroidChecks(); break;
                    case 7: IceAsteroidShot(); break;
                    case 8: IceMelt(); break;
                    case 9: StationGenerate(); break;
                    case 10: AstrofuelParts(); break;
                    case 11: AerocraftSetup(); break;
                    case 12: AerocraftFlight(); break;
                    case 13: AerocraftAbort(); break;
                    case 14: AerocraftCombat(); break;
                    case 15: AerocraftStrike(); break;
                    case 16: AerocraftAirToAir(); break;
                    case 17: AerocraftSiteAttack(); break;
                    case 18: AerocraftRecoveryNet(); break;
                    case 19: AerocraftCrash(); break;
                    case 20: AerocraftRunway(); break;
                    case 21: AerocraftRelocate(); break;
                    case 22: AerocraftVtolPad(); break;
                    case 23: AerocraftRefitStep(); break;
                    case 24: AerocraftMountAndRelay(); break;
                    case 25: AerocraftStrikePlanner(); break;
                    case 26: AerocraftSortieStep(); break;
                    case 27: AerocraftRunwaySortieStep(); break;
                    case 28: RunwayMunitionStep(); break;
                    default: Finish(); return;
                }
            }
            catch (Exception ex)
            {
                Check(false, "Step " + step + " (" + phase + ") ran without an exception", ex.ToString());
                Finish();
                return;
            }
            step++;
            waitFrames = Math.Max(waitFrames, 5);
            WriteReport();
        }

        // ---------------------------------------------------------------- helpers

        private static Map Map => Find.CurrentMap;

        private static List<Building> PlayerBuildings(string defName)
            => Map.listerBuildings.allBuildingsColonist.Where(b => b.def.defName == defName).ToList();

        private static IEnumerable<CompResourceStorage> Storages(PipeNetDef net)
            => Map.listerBuildings.allBuildingsColonist.SelectMany(b => b.GetComps<CompResourceStorage>()).Where(s => s.Props.pipeNet == net);

        private static PipeNetDef NetDef(string defName) => DefDatabase<PipeNetDef>.GetNamed(defName);

        private static void TickFor(int ticks)
        {
            for (int i = 0; i < ticks; i++)
            {
                Find.TickManager.DoSingleTick();
            }
        }

        /// <summary>泵實際送氣的那個房間（與 VGE 的 CompResourceTrader_OxygenPusher 相同的輸出格）。The room the pump blows into.</summary>
        private static List<Room> PumpRooms(Thing pump)
        {
            Room room = OutputCell(pump).GetRoom(Map);
            return room != null && !room.ExposedToSpace && !room.TouchesMapEdge ? new List<Room> { room } : new List<Room>();
        }

        private static IntVec3 OutputCell(Thing pump)
        {
            CompProperties_ResourceTrader_OxygenPusher props = pump.def.comps.OfType<CompProperties_ResourceTrader_OxygenPusher>().FirstOrDefault();
            return pump.Position + (props?.oxygenCellOffset ?? IntVec3.Zero).RotatedBy(pump.Rotation);
        }

        private static string PumpState(Building pump)
        {
            CompPowerTrader power = pump.GetComp<CompPowerTrader>();
            CompResource comp = pump.GetComps<CompResource>().FirstOrDefault(c => c.Props.pipeNet.defName == "VGE_OxygenNet");
            Room room = OutputCell(pump).GetRoom(Map);
            return "pump " + pump.Position + " rot " + pump.Rotation.AsInt + " power " + (power == null ? "-" : power.PowerOn ? "on" : "OFF")
                + " net " + (comp?.PipeNet == null ? "none" : comp.PipeNet.Stored.ToString("0"))
                + " room " + (room == null ? "none" : room.CellCount + " cells, vacuum " + room.Vacuum.ToString("0.00") + (room.ExposedToSpace ? ", EXPOSED" : ""));
        }

        // ---------------------------------------------------------------- steps

        private static void Arrival()
        {
            Section("Arrival");
            Map map = Map;
            Info("Map layer: " + map.Tile.LayerDef?.defName + ", generator: " + map.generatorDef?.defName + ", size " + map.Size);
            Check(map.Tile.LayerDef == PlanetLayerDefOf.Orbit, "Game started in orbit", map.Tile.LayerDef?.defName);
            Check(map.mapPawns.FreeColonistsSpawnedCount > 0, "Starting colonist is on the map", map.mapPawns.FreeColonistsSpawnedCount.ToString());
            Check(PlayerBuildings("GravEngine").Count == 1, "The shipyard structure spawned (one player grav engine)", PlayerBuildings("GravEngine").Count.ToString());
            Check(PlayerBuildings("DMSE_NuclearThruster").Count == 4, "Four nuclear thrusters", PlayerBuildings("DMSE_NuclearThruster").Count.ToString());
            Check(PlayerBuildings("DMSE_FuelSiloTank").Count == 9, "Nine fuel silos (one of ten swapped for an oxygen tank)", PlayerBuildings("DMSE_FuelSiloTank").Count.ToString());
            Check(!errors.Any(e => e.Contains("Gravship start failed")), "FFF gravship start did not fall back to drop pods");
        }

        private static void Storage()
        {
            Section("Tanks filled at start");
            foreach (string defName in new[] { "DMSE_FuelSiloTank", "DMSE_FuelTankSmall", "VGE_LargeOxygenTank" })
            {
                List<Building> tanks = PlayerBuildings(defName);
                List<string> notFull = tanks.Select(t => t.GetComp<CompResourceStorage>())
                    .Where(s => s == null || s.AmountStored < s.Props.storageCapacity - 0.5f)
                    .Select(s => s == null ? "no storage comp" : s.parent.Position + " " + s.AmountStored.ToString("0") + "/" + s.Props.storageCapacity)
                    .ToList();
                Check(tanks.Count > 0 && notFull.Count == 0, defName + " x" + tanks.Count + " full", string.Join("; ", notFull));
            }
            List<Building> oxygenTanks = PlayerBuildings("VGE_LargeOxygenTank");
            Info("Oxygen tanks at " + string.Join(", ", oxygenTanks.Select(t => t.Position.ToString())));
            Check(oxygenTanks.Count >= 2, "At least two oxygen tanks (core silo swap + outer ring)", oxygenTanks.Count.ToString());
            Info("Hidden astrofuel pipes: " + PlayerBuildings("VGE_HiddenAstrofuelPipe").Count + ", hidden oxygen pipes: " + PlayerBuildings("VGE_HiddenOxygenPipe").Count);
            oxygenAtStart = Storages(NetDef("VGE_OxygenNet")).Sum(s => s.AmountStored);
            Info("Oxygen stored: " + oxygenAtStart.ToString("0") + ", astrofuel stored: " + Storages(NetDef("VGE_AstrofuelNet")).Sum(s => s.AmountStored).ToString("0"));
        }

        private static void Networks()
        {
            Section("Pipe networks");
            // PipeSystem 的網路每 PipeNetTickInterval 才結算一次；跑一陣子讓推進器的 HasFuel 與燃料圖示更新。
            TickFor(300);

            List<string> thrustersWithoutFuel = new List<string>();
            int thrusters = 0;
            foreach (Building b in Map.listerBuildings.allBuildingsColonist)
            {
                CompResourceThruster thruster = b.GetComp<CompResourceThruster>();
                if (thruster == null)
                {
                    continue;
                }
                thrusters++;
                if (!thruster.HasFuel)
                {
                    thrustersWithoutFuel.Add(b.def.defName + "@" + b.Position);
                }
            }
            Check(thrusters >= 6, "Astrofuel thrusters found (4 nuclear + 2 chemical)", thrusters.ToString());
            Check(thrustersWithoutFuel.Count == 0, "Every astrofuel thruster has fuel (no red no-fuel overlay)", string.Join(", ", thrustersWithoutFuel));

            PipeNetDef oxygen = NetDef("VGE_OxygenNet");
            List<Building> pumps = PlayerBuildings("OxygenPump");
            List<string> dry = new List<string>();
            foreach (Building pump in pumps)
            {
                CompResource comp = pump.GetComps<CompResource>().FirstOrDefault(c => c.Props.pipeNet == oxygen);
                if (comp?.PipeNet == null || comp.PipeNet.Stored <= 0f)
                {
                    dry.Add(pump.Position.ToString());
                }
            }
            Check(pumps.Count > 0, "Oxygen pumps found", pumps.Count.ToString());
            Check(dry.Count == 0, "Every oxygen pump is on an oxygen net with stored oxygen", dry.Count + ": " + string.Join(", ", dry));

            PipeNetDef astrofuel = NetDef("VGE_AstrofuelNet");
            List<PipeNet> fuelNets = Map.listerBuildings.allBuildingsColonist
                .SelectMany(b => b.GetComps<CompResource>()).Where(c => c.Props.pipeNet == astrofuel && c.PipeNet != null)
                .Select(c => c.PipeNet).Distinct().ToList();
            List<PipeNet> oxygenNets = Map.listerBuildings.allBuildingsColonist
                .SelectMany(b => b.GetComps<CompResource>()).Where(c => c.Props.pipeNet == oxygen && c.PipeNet != null)
                .Select(c => c.PipeNet).Distinct().ToList();
            Info("Astrofuel nets: " + fuelNets.Count + " (stored " + string.Join(", ", fuelNets.Select(n => n.Stored.ToString("0"))) + ")");
            Info("Oxygen nets: " + oxygenNets.Count + " (stored " + string.Join(", ", oxygenNets.Select(n => n.Stored.ToString("0"))) + ")");
        }

        private static void Pressurize()
        {
            Section("Pressurizing");
            List<Building> pumps = PlayerBuildings("OxygenPump");
            List<Room> rooms = pumps.SelectMany(PumpRooms).Distinct().ToList();
            Info("Rooms served by pumps: " + rooms.Count + ", max vacuum at start " + (rooms.Count > 0 ? rooms.Max(r => r.Vacuum).ToString("0.00") : "-")
                + ", rooms with vacuum > 0.1: " + rooms.Count(r => r.Vacuum > 0.1f));
            foreach (Room leaky in rooms.Where(r => r.Vacuum > 0.1f))
            {
                List<string> border = leaky.BorderCells.Where(c => c.InBounds(Map))
                    .Select(c => c.GetEdifice(Map) is Building b ? b.def.defName : "(no edifice:" + string.Join("/", c.GetThingList(Map).Select(t => t.def.defName)) + " terrain " + c.GetTerrain(Map)?.defName + ")")
                    .GroupBy(s => s).Select(g => g.Key + " x" + g.Count()).ToList();
                Info("Leaky room " + leaky.Cells.First() + ": contains " + string.Join(", ", leaky.ContainedAndAdjacentThings.Select(t => t.def.defName).Distinct().Take(25)));
                Info("  border: " + string.Join(", ", border));
            }
            Check(rooms.Count > 0 && rooms.All(r => r.Vacuum <= 0.1f), "The station's sealed rooms start pressurized",
                string.Join("; ", rooms.Where(r => r.Vacuum > 0.1f).Select(r => r.Cells.First() + " " + r.CellCount + " cells vacuum " + r.Vacuum.ToString("0.00"))));

            WatchVenting(PressurizeTicks);
            // 站體模組的門直接通往露天走道（26 扇，無氣閘），殖民者穿真空裝出門閒晃時會把模組（與以通風口相連的房間）洩壓，再由氧氣泵補回。
            // 最後讓殖民者徵召待命一段時間，檢查泵能把所有房間補回，而不是剛好碰上洩壓中途。
            // Module doors open straight onto open walkways, so wandering colonists vent rooms that the pumps then refill.
            // Draft the colonists for a while so the check sees refilled rooms, not one caught mid-refill.
            foreach (Pawn p in Map.mapPawns.FreeColonistsSpawned)
            {
                Info("Colonist " + p.LabelShort + " vacuum resistance " + p.GetStatValue(StatDefOf.VacuumResistance).ToStringPercent()
                    + ", apparel: " + string.Join(", ", p.apparel?.WornApparel.Select(a => a.def.defName) ?? Enumerable.Empty<string>()));
                if (p.drafter != null)
                {
                    p.drafter.Drafted = true;
                }
            }
            TickFor(RefillTicks);
            foreach (Pawn p in Map.mapPawns.FreeColonistsSpawned.Where(p => p.drafter != null).ToList())
            {
                p.drafter.Drafted = false;
            }

            rooms = pumps.SelectMany(PumpRooms).Distinct().ToList();
            List<Room> stillVacuum = rooms.Where(r => r.Vacuum > 0.1f).ToList();
            float oxygenNow = Storages(NetDef("VGE_OxygenNet")).Sum(s => s.AmountStored);
            Info("After " + PressurizeTicks + " ticks: oxygen stored " + oxygenNow.ToString("0") + " (was " + oxygenAtStart.ToString("0") + ")");
            Check(stillVacuum.Count == 0, "Every room with an oxygen pump is pressurized after " + PressurizeTicks + " ticks and " + RefillTicks + " drafted ticks",
                string.Join("; ", stillVacuum.Select(r => r.Cells.First() + " " + r.CellCount + " cells vacuum " + r.Vacuum.ToString("0.00"))));
            foreach (Building pump in pumps.Where(p => PumpRooms(p).Any(r => r.Vacuum > 0.1f) || !PumpRooms(p).Any()))
            {
                Info(PumpState(pump));
            }
            foreach (CompResourceStorage s in Storages(NetDef("VGE_OxygenNet")))
            {
                int netPumps = pumps.Count(p => p.GetComps<CompResource>().Any(c => c.PipeNet == s.PipeNet));
                int netRoomCells = pumps.Where(p => p.GetComps<CompResource>().Any(c => c.PipeNet == s.PipeNet))
                    .SelectMany(PumpRooms).Distinct().Sum(r => r.CellCount);
                float thrusterDist = PlayerBuildings("DMSE_NuclearThruster").Min(t => t.Position.DistanceTo(s.parent.Position));
                Info("Oxygen tank " + s.parent.Position + ": " + s.AmountStored.ToString("0") + " left; net has " + netPumps + " pumps feeding "
                    + netRoomCells + " room cells; nearest nuclear thruster " + thrusterDist.ToString("0") + " cells (core if small)");
            }
            Check(oxygenNow > 0f, "Oxygen left in the tanks", oxygenNow.ToString("0"));
            foreach (Pawn p in Map.mapPawns.FreeColonistsSpawned)
            {
                Room room = p.GetRoom();
                Info("Colonist " + p.LabelShort + " at " + p.Position + " job " + p.CurJobDef?.defName + ", room " + (room == null ? "none" : room.CellCount + " cells vacuum " + room.Vacuum.ToString("0.00") + (room.ExposedToSpace ? " EXPOSED" : ""))
                    + ", hediffs: " + string.Join(", ", p.health.hediffSet.hediffs.Select(h => h.def.defName + "(" + h.Severity.ToString("0.00") + ", age " + h.ageTicks + ")")));
            }
            // 殖民者穿真空裝（約 97% 抗性）在露天走道閒晃時，暴露仍會慢慢累積到「初期」階段（0.15）；那是原版行為。
            // 只有到「輕度」（0.3）以上才算這個開局真的傷到人。
            // A vacsuited colonist outside still builds slight exposure (initial stage, 0.15) in vanilla; only mild (0.3) and up counts.
            int hurt = Map.mapPawns.FreeColonistsSpawned.Count(p => p.health.hediffSet.hediffs.Any(h => h.def.defName.IndexOf("Vacuum", StringComparison.OrdinalIgnoreCase) >= 0 && h.Severity >= 0.3f));
            Check(hurt == 0, "No colonist is harmed by vacuum (mild stage, severity >= 0.3)", hurt.ToString());
        }

        /// <summary>
        /// 跑 ticks 個 tick，每 60 tick 比對各封閉房間的真空度；上升超過 0.05 就記下當時開著的門、不氣密的邊界與殖民者動向。
        /// Ticks while watching for rooms whose vacuum jumps, logging open doors, leaky borders and colonists at that moment.
        /// </summary>
        private static void WatchVenting(int ticks)
        {
            Map map = Map;
            Dictionary<int, float> last = new Dictionary<int, float>();
            HashSet<IntVec3> dumped = new HashSet<IntVec3>();
            int logged = 0;
            List<Building_Door> exterior = ExteriorDoors(map);
            Info("Doors from a sealed room (more than 4 cells) straight to space: " + exterior.Count + " " + string.Join(" ", exterior.Select(d => d.Position.x + "," + d.Position.z)));
            foreach (Building_Door d in exterior.Take(2))
            {
                dumped.Add(d.Position);
                DumpArea(map, d.Position, 9);
            }
            for (int done = 0; done < ticks; done += 60)
            {
                TickFor(Math.Min(60, ticks - done));
                foreach (Room room in map.regionGrid.AllRooms)
                {
                    if (room.ExposedToSpace || room.IsDoorway || room.TouchesMapEdge)
                    {
                        continue;
                    }
                    float v = room.Vacuum;
                    if (last.TryGetValue(room.ID, out float before) && v - before > 0.05f && logged < 40)
                    {
                        logged++;
                        IEnumerable<Building_Door> doors = room.ContainedAndAdjacentThings.OfType<Building_Door>();
                        List<string> leaks = room.BorderCells.Where(c => c.InBounds(map))
                            .Where(c => c.GetEdifice(map) is Building b && b.ExchangeVacuum && !(b is Building_Door))
                            .Select(c => c + ":" + c.GetEdifice(map).def.defName).Distinct().Take(8).ToList();
                        Info("t+" + done + " room " + room.ID + " at " + room.Cells.First() + " (" + room.CellCount + " cells) vacuum " + before.ToString("0.00") + " -> " + v.ToString("0.00")
                            + "; open doors: " + string.Join(", ", doors.Where(d => d.Open).Select(d => d.def.defName + d.Position + (d.HoldOpen ? " held" : "")))
                            + "; vacuum-exchanging border: " + (leaks.Count == 0 ? "none" : string.Join(", ", leaks)));
                        foreach (Building_Door d in doors.Where(d => d.Open && dumped.Add(d.Position)))
                        {
                            DumpArea(map, d.Position, 9);
                        }
                        foreach (Pawn p in map.mapPawns.FreeColonistsSpawned)
                        {
                            Info("    " + p.LabelShort + " at " + p.Position + " job " + p.CurJobDef?.defName + " room " + p.GetRoom()?.ID + (p.pather.Moving ? " moving to " + p.pather.Destination : ""));
                        }
                    }
                    last[room.ID] = v;
                }
            }
            Info("Venting events logged: " + logged);
        }

        /// <summary>一側暴露於太空、另一側是超過 4 格封閉房間的門（不是氣閘室）。Doors that open a sealed room straight to space.</summary>
        private static List<Building_Door> ExteriorDoors(Map map)
        {
            List<Building_Door> result = new List<Building_Door>();
            foreach (Building_Door d in map.listerBuildings.allBuildingsColonist.OfType<Building_Door>())
            {
                List<Room> sides = GenAdj.CellsAdjacentCardinal(d).Where(c => c.InBounds(map)).Select(c => c.GetRoom(map)).Where(r => r != null && !r.IsDoorway).Distinct().ToList();
                if (sides.Any(r => r.ExposedToSpace) && sides.Any(r => !r.ExposedToSpace && r.CellCount > 4))
                {
                    result.Add(d);
                }
            }
            return result;
        }

        /// <summary>
        /// 以文字畫出 center 周圍的格子（北在上）：# 氣密建物、D 門、V 通風口、o 其他建物、. 封閉房間、_ 暴露於太空的地面、~ 太空、@ 殖民者。
        /// ASCII map around a cell, north up.
        /// </summary>
        private static void DumpArea(Map map, IntVec3 center, int radius)
        {
            Info("    map around " + center + " (# airtight, D door, V vent, o other building, . sealed room, _ exposed floor, ~ space, @ colonist):");
            for (int z = center.z + radius; z >= center.z - radius; z--)
            {
                StringBuilder row = new StringBuilder();
                for (int x = center.x - radius; x <= center.x + radius; x++)
                {
                    IntVec3 c = new IntVec3(x, 0, z);
                    if (!c.InBounds(map)) { row.Append(' '); continue; }
                    Building e = c.GetEdifice(map);
                    Room r = c.GetRoom(map);
                    char ch;
                    if (c.GetFirstPawn(map) is Pawn p && p.IsColonist) ch = '@';
                    else if (e is Building_Door) ch = 'D';
                    else if (e != null && e.def.defName == "Vent") ch = 'V';
                    else if (e != null && !e.ExchangeVacuum && e.def.passability == Traversability.Impassable) ch = '#';
                    else if (e != null) ch = 'o';
                    else if (c.GetTerrain(map) == TerrainDefOf.Space) ch = '~';
                    else if (r != null && !r.ExposedToSpace) ch = '.';
                    else ch = '_';
                    row.Append(ch);
                }
                Info("    " + z.ToString().PadLeft(3) + " " + row);
            }
            Info("        x from " + (center.x - radius) + " to " + (center.x + radius));
        }

        // ---------------------------------------------------------------- astrofuel missile parts (VGE only)

        /// <summary>
        /// 星宇燃料彈頭／推進部（1.7/GravshipExpanded/Defs/Missile/DMSE_AstrofuelParts.xml）：載入、相容彈體、花費、研究，
        /// 並在起始地圖的真空空地用星火彈頭的傷害型別引爆一次，確認會點起 VGE_Astrofire。
        /// Astrofuel parts load and fit their bodies; an astrofire blast in vacuum starts astrofire.
        /// </summary>
        private static void AstrofuelParts()
        {
            Section("Astrofuel missile parts");
            ThingDef astrofuel = DefDatabase<ThingDef>.GetNamedSilentFail("VGE_Astrofuel");
            ResearchProjectDef refining = DefDatabase<ResearchProjectDef>.GetNamedSilentFail("VGE_AstrofuelRefining");
            var expected = new Dictionary<string, string[]>
            {
                { "DMSE_Warhead_Astrofuel", new[] { "Moskit", "Oniks", "Yj", "Tochka", "AdvancedCruise" } },
                { "DMSE_Light_Warhead_Astrofuel", new[] { "Light", "FFF_MissileBody_Stinger", "Maverick", "Sparrow", "FFF_MissileBody_Hellfire" } },
                { "DMSE_Propulsion_Astrofuel", new[] { "Moskit", "Oniks", "Yj", "Tochka" } },
                { "DMSE_AdvCruise_Propulsion_Astrofuel", new[] { "AdvancedCruise" } },
            };
            foreach (KeyValuePair<string, string[]> entry in expected)
            {
                Fortified.MissilePartDef part = DefDatabase<Fortified.MissilePartDef>.GetNamedSilentFail(entry.Key);
                Check(part != null, entry.Key + " is loaded");
                if (part == null)
                {
                    continue;
                }
                List<string> unfit = entry.Value.Where(b =>
                {
                    Fortified.MissileBodyDef body = DefDatabase<Fortified.MissileBodyDef>.GetNamedSilentFail(b.StartsWith("FFF_") ? b : "DMSE_MissileBody_" + b);
                    return body == null || !part.CompatibleWith(body);
                }).ToList();
                Check(unfit.Count == 0, entry.Key + " fits " + string.Join("/", entry.Value), string.Join(", ", unfit));
                Check(part.costList != null && part.costList.Any(c => c.thingDef == astrofuel && c.count > 0), entry.Key + " costs astrofuel",
                    part.costList == null ? "no cost" : string.Join(", ", part.costList.Select(c => c.thingDef?.defName + " x" + c.count)));
                Check(refining != null && part.researchPrerequisites != null && part.researchPrerequisites.Contains(refining), entry.Key + " needs astrofuel refining");
                Check(!part.label.NullOrEmpty() && !part.description.NullOrEmpty(), entry.Key + " has a label and description", part.label);
                Info(entry.Key + ": " + part.label + " [" + part.designWord + "]");
            }
            Check(!errors.Any(e => e.Contains("Astrofuel")), "No config errors mention the astrofuel parts",
                string.Join("; ", errors.Where(e => e.Contains("Astrofuel"))));

            Fortified.MissileBodyDef moskit = DefDatabase<Fortified.MissileBodyDef>.GetNamedSilentFail("DMSE_MissileBody_Moskit");
            Fortified.MissilePartDef warhead = DefDatabase<Fortified.MissilePartDef>.GetNamedSilentFail("DMSE_Warhead_Astrofuel");
            Fortified.MissilePartDef motor = DefDatabase<Fortified.MissilePartDef>.GetNamedSilentFail("DMSE_Propulsion_Astrofuel");
            if (moskit == null || warhead == null || motor == null)
            {
                return;
            }
            Fortified.MissileConfig stock = Fortified.MissileConfig.NewWithDefaults(moskit);
            Fortified.MissileConfig astro = Fortified.MissileConfig.NewWithDefaults(moskit);
            astro.SetPart(warhead.category, warhead);
            astro.SetPart(motor.category, motor);
            Info("Moskit stock: " + stock.DamageDef?.defName + " " + stock.DamageAmount + " r" + stock.ExplosionRadius.ToString("0.#")
                + ", speed " + stock.WorldSpeedFactor.ToString("0.##") + ", Isp " + stock.SpecificImpulse.ToString("0.##"));
            Info("Moskit astrofuel: " + astro.DamageDef?.defName + " " + astro.DamageAmount + " r" + astro.ExplosionRadius.ToString("0.#")
                + ", speed " + astro.WorldSpeedFactor.ToString("0.##") + ", Isp " + astro.SpecificImpulse.ToString("0.##"));
            Check(astro.DamageDef?.defName == "VGE_AstrofireDamage", "Moskit with the astrofire warhead deals astrofire damage", astro.DamageDef?.defName);
            Check(astro.WorldSpeedFactor > stock.WorldSpeedFactor && astro.SpecificImpulse > stock.SpecificImpulse,
                "The astrofuel motor is faster and more efficient than the stock motor");

            // 起始地圖（軌道）的站體上沒有 6x6 空地：在遠離殖民者的太空格鋪一塊 substructure 當測試台，放幾堆木材，用該設定的傷害型別引爆。
            // The station has no free 6x6 floor: lay a substructure pad in open space, away from colonists, and blast it.
            Map map = Find.Maps.FirstOrDefault(m => m.IsPlayerHome) ?? Map;
            TerrainDef pad = DefDatabase<TerrainDef>.GetNamedSilentFail("Substructure");
            CellRect? site = FindSite(map, c => c.GetTerrain(map) == TerrainDefOf.Space && c.DistanceToEdge(map) > 10
                && !map.mapPawns.AllPawnsSpawned.Any(p => p.Position.InHorDistOf(c, 20f))
                && !GenRadial.RadialDistinctThingsAround(c, map, 9f, true).Any(t => t.def.category == ThingCategory.Building));
            Check(pad != null && site.HasValue, "Open-space test site found on the starting map", site?.ToString());
            if (pad == null || !site.HasValue)
            {
                return;
            }
            foreach (IntVec3 c in site.Value.ExpandedBy(2).ClipInsideMap(map))
            {
                map.terrainGrid.SetTerrain(c, pad);
            }
            Room padRoom = site.Value.CenterCell.GetRoom(map);
            Info("Test pad " + site.Value + ": room vacuum " + (padRoom == null ? "none" : padRoom.Vacuum.ToString("0.00")) + ", roofed " + site.Value.CenterCell.Roofed(map));
            IntVec3 center = site.Value.CenterCell;
            // 燃料：中心一圈木材（會被爆炸直接燒毀）、外圈木牆，以及爆炸邊緣一頭動物（燒傷時會掛上星火）。
            // Fuel: logs at the centre (the blast may destroy them), wooden walls further out, and an animal at the edge.
            List<Thing> fuel = new List<Thing>();
            foreach (IntVec3 c in GenRadial.RadialCellsAround(center, 1.5f, true))
            {
                Thing log = ThingMaker.MakeThing(ThingDefOf.WoodLog);
                log.stackCount = 75;
                fuel.Add(GenSpawn.Spawn(log, c, map));
            }
            foreach (IntVec3 c in GenRadial.RadialCellsAround(center, 2.9f, true).Where(c => c.DistanceTo(center) > 2.1f))
            {
                fuel.Add(GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.WoodLog), c, map, WipeMode.Vanish));
            }
            Pawn animal = PawnGenerator.GeneratePawn(PawnKindDef.Named("Muffalo"));
            GenSpawn.Spawn(animal, center + new IntVec3(0, 0, 2), map, WipeMode.Vanish);
            ThingDef astrofire = DefDatabase<ThingDef>.GetNamed("VGE_Astrofire");
            GenExplosion.DoExplosion(center, map, 2.9f, astro.DamageDef, null, astro.DamageAmount);
            int most = 0;
            bool animalBurning = false;
            for (int i = 0; i < 300; i++)
            {
                TickFor(1);
                most = Math.Max(most, map.listerThings.ThingsOfDef(astrofire).Count(t => t.Position.InHorDistOf(center, 6f)));
                animalBurning |= animal.Spawned && animal.GetAttachment(astrofire) != null;
            }
            int vanillaFire = map.listerThings.ThingsOfDef(ThingDefOf.Fire).Count(t => t.Position.InHorDistOf(center, 6f));
            Info("Fuel after the blast: " + string.Join(", ", fuel.GroupBy(t => t.def.defName).Select(g => g.Key + " " + g.Count(t => !t.Destroyed) + "/" + g.Count() + " left")));
            Info("Animal: " + (animal.Dead ? "dead" : "alive") + ", burns " + animal.health.hediffSet.hediffs.Count(h => h.def.defName == "Burn")
                + ", astrofire attached at some point: " + animalBurning);
            Info("Astrofire near the blast (most at once in 300 ticks): " + most + ", vanilla fire: " + vanillaFire);
            Check(most > 0, "The astrofire blast starts astrofire in vacuum", most.ToString());
            // 清場。Clean up the pad.
            foreach (Thing t in GenRadial.RadialDistinctThingsAround(center, map, 8f, true)
                         .Where(t => !t.Destroyed && (t.def == astrofire || t.def == ThingDefOf.Fire || fuel.Contains(t) || t is Corpse)).ToList())
            {
                t.Destroy();
            }
            if (!animal.Destroyed)
            {
                animal.Destroy();
            }
            foreach (IntVec3 c in site.Value.ExpandedBy(2).ClipInsideMap(map))
            {
                map.terrainGrid.SetTerrain(c, TerrainDefOf.Space);
            }
        }

        // ---------------------------------------------------------------- angled hull (FFF SectionLayer_AngledHull)

        /// <summary>
        /// 在平台上與平台外各找一塊空地，用 DMSE_PlatformHull（onlyOnPlatform，2026-12-06 與軌道結構牆合併）蓋斜接（兩段牆只以斜角相接）
        /// 與 L 形轉角的測試牆，重建 SectionLayer_AngledHull 後數斜角片：平台上斜接有斜角片、L 形內角維持直角；平台外一律沒有。
        /// Builds platform-hull test walls on and off a platform, regenerates the angled-hull layer and counts corner pieces.
        /// </summary>
        private static void AngledHull()
        {
            Section("Angled hull corners");
            Map map = Map;
            ThingDef hull = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_PlatformHull");
            Check(hull != null, "DMSE_PlatformHull is loaded");
            Check(DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_OrbitalStructureWall") == null, "The merged DMSE_OrbitalStructureWall def is gone");
            if (hull == null)
            {
                return;
            }
            Check(hull.graphicData?.texPath == "Things/Building/Wall/Wall_Atlas_OrbitalStructure", "Platform hull uses the orbital structure atlas", hull.graphicData?.texPath);
            Fortified.AngledHullExtension ext = hull.GetModExtension<Fortified.AngledHullExtension>();
            Check(ext != null && ext.onlyOnPlatform, "Platform hull has AngledHullExtension with onlyOnPlatform");
            if (ext == null)
            {
                return;
            }
            Check(!warnings.Any(w => w.Contains("AngledHullExtension")), "Angled hull textures were found for every wall",
                string.Join("; ", warnings.Where(w => w.Contains("AngledHullExtension"))));
            Check(map.mapDrawer.SectionAt(map.Center).GetLayer(typeof(Fortified.SectionLayer_AngledHull)) != null, "SectionLayer_AngledHull exists in map sections");

            Info("Platform cells on the map: " + map.AllCells.Count(c => ext.IsPlatform(c, map)));
            // 結構生成會擦掉牆不支援的地形；船塢的船體牆底下要保住平台，否則平台上的斜角補不出來。
            List<Building> shipyardHull = PlayerBuildings("DMSE_PlatformHull");
            List<IntVec3> offPlatform = shipyardHull.Where(b => !ext.IsPlatform(b.Position, map)).Select(b => b.Position).ToList();
            Check(shipyardHull.Count > 0 && offPlatform.Count == 0, "Every shipyard platform hull (" + shipyardHull.Count + ") stands on platform terrain",
                offPlatform.Count + ": " + string.Join(", ", offPlatform.Take(10)));
            CellRect? onSite = FindSite(map, c => ext.IsPlatform(c, map));
            CellRect? offSite = FindSite(map, c => !ext.IsPlatform(c, map) && c.DistanceToEdge(map) > 8);
            Check(onSite.HasValue && offSite.HasValue, "Free 6x6 test sites found on and off the platform", "on " + onSite + ", off " + offSite);
            if (!onSite.HasValue || !offSite.HasValue)
            {
                return;
            }

            // 斜接：(1,1) 與 (2,2)，兩個缺口格 (2,1)、(1,2) 各補一片 Partial。Diagonal join: one piece in each gap cell.
            int n = CountPieces(map, onSite.Value, hull, Diagonal, "Angled_");
            Check(n == 2, "Diagonal join on a platform draws 2 angled pieces", n.ToString());
            n = CountPieces(map, offSite.Value, hull, Diagonal, "Angled_");
            Check(n == 0, "Diagonal join off the platform draws no angled pieces", n.ToString());
            n = CountPieces(map, onSite.Value, hull, LShape, "Angled_");
            Check(n == 0, "L corner on a platform keeps its inner corner square", n.ToString());
            n = CountPieces(map, offSite.Value, hull, LShape, "Angled_");
            Check(n == 0, "L corner off the platform draws no angled pieces", n.ToString());

            Paint(map, onSite.Value, hull);
        }

        /// <summary>像原版牆一樣能上漆：牆本身與斜角片都換成漆色。Paint the hull like a regular wall: the wall and its angled pieces take the paint colour.</summary>
        private static void Paint(Map map, CellRect site, ThingDef hull)
        {
            Check(hull.building.paintable, "Platform hull is paintable (building.paintable)");
            foreach (string path in new[] { "Things/Building/Linked/Wall/Wall_Atlas_Smooth", "Things/Building/Linked/Wall/Wall_Atlas_Bricks", "Things/Building/Linked/GravshipHull/GravshipHull_Atlas",
                         "Things/Building/Wall/Wall_Atlas_OrbitalStructure", "Things/Building/Wall/OrbitalStructureAngled/Angled_northwest" })
            {
                Info("Texture brightness " + path + ": " + MeanBrightness(path));
            }
            Check(DefDatabase<ThingDef>.GetNamed("Wall").building.paintable, "Vanilla wall is paintable (reference)");
            ColorDef paint = DefDatabase<ColorDef>.AllDefs.Where(c => c.colorType == ColorType.Structure).OrderBy(c => c.defName).FirstOrDefault(c => c.color.r > 0.5f && c.color.b < 0.4f)
                ?? DefDatabase<ColorDef>.AllDefs.First(c => c.colorType == ColorType.Structure);
            List<Building> walls = new List<Building>();
            try
            {
                foreach (IntVec3 offset in Diagonal)
                {
                    Building b = (Building)ThingMaker.MakeThing(hull, ThingDefOf.Steel);
                    b.SetFaction(Faction.OfPlayer);
                    walls.Add((Building)GenSpawn.Spawn(b, site.Min + offset, map));
                }
                Color steel = walls[0].DrawColor;
                foreach (Building b in walls)
                {
                    b.ChangePaint(paint);
                }
                // 連接牆的 Graphic 是 Graphic_Linked 包裝（自身顏色是白），實際上色的是裡面的 subGraphic。
                Graphic g = walls[0].Graphic;
                Graphic inner = g is Graphic_Linked ? Traverse.Create(g).Field("subGraphic").GetValue<Graphic>() : g;
                Info("Paint " + paint.defName + " " + paint.color + ", unpainted steel " + steel + ", painted DrawColor " + walls[0].DrawColor
                    + ", graphic " + g.GetType().Name + " inner " + inner?.GetType().Name + " colour " + inner?.Color);
                Check(walls[0].DrawColor == paint.color, "Painted hull DrawColor is the paint colour", walls[0].DrawColor.ToString());
                Check(inner != null && inner.Color == paint.color, "Painted hull wall graphic uses the paint colour", inner?.Color.ToString());
                List<Color32> pieceColors = new List<Color32>();
                foreach (Section section in site.ExpandedBy(2).ClipInsideMap(map).Cells.Select(c => map.mapDrawer.SectionAt(c)).Distinct())
                {
                    SectionLayer layer = section.GetLayer(typeof(Fortified.SectionLayer_AngledHull));
                    layer.Regenerate();
                    foreach (LayerSubMesh sm in layer.subMeshes.Where(sm => sm.material?.mainTexture != null && sm.material.mainTexture.name.StartsWith("Angled_")))
                    {
                        if (sm.material.shader != ShaderDatabase.CutoutOverlay)
                        {
                            continue;
                        }
                        // 每片以第一個頂點（2×2 的左下角）歸屬，與 CountPieces 相同；鄰近船塢牆的斜角片不算。
                        for (int v = 0; v + 3 < sm.verts.Count; v += 4)
                        {
                            if (site.ExpandedBy(1).Contains(new IntVec3(Mathf.FloorToInt(sm.verts[v].x), 0, Mathf.FloorToInt(sm.verts[v].z))))
                            {
                                pieceColors.Add(sm.colors[v]);
                            }
                        }
                    }
                }
                Color32 expected = paint.color;
                Check(pieceColors.Count > 0 && pieceColors.All(c => c.r == expected.r && c.g == expected.g && c.b == expected.b), "Angled pieces take the paint colour",
                    pieceColors.Count + " pieces, first " + (pieceColors.Count > 0 ? pieceColors[0].ToString() : "-") + ", expected " + expected);
            }
            finally
            {
                foreach (Building b in walls)
                {
                    if (!b.Destroyed)
                    {
                        b.Destroy(DestroyMode.Vanish);
                    }
                }
            }
        }

        private static readonly IntVec3[] Diagonal = { new IntVec3(1, 0, 1), new IntVec3(2, 0, 2) };

        // L 形：(1,1)、(2,1)、(1,2)，缺口 (2,2) 是西南型直角轉角。L shape; the gap (2,2) is a SW corner.
        private static readonly IntVec3[] LShape = { new IntVec3(1, 0, 1), new IntVec3(2, 0, 1), new IntVec3(1, 0, 2) };

        private static CellRect? FindSite(Map map, Predicate<IntVec3> ok)
        {
            foreach (IntVec3 c in map.AllCells)
            {
                if (c.x % 3 != 0 || c.z % 3 != 0)
                {
                    continue;
                }
                CellRect rect = new CellRect(c.x, c.z, 6, 6);
                if (rect.InBounds(map) && rect.Cells.All(x => ok(x) && x.GetThingList(map).Count == 0 && x.GetFirstPawn(map) == null))
                {
                    return rect;
                }
            }
            return null;
        }

        /// <summary>在 site 內蓋牆、重建斜角層，數 site 內貼圖名以 texPrefix 開頭的斜角片（不含室內遮罩），之後拆掉牆。</summary>
        private static int CountPieces(Map map, CellRect site, ThingDef wall, IntVec3[] shape, string texPrefix)
        {
            List<Thing> spawned = new List<Thing>();
            try
            {
                foreach (IntVec3 offset in shape)
                {
                    Thing t = ThingMaker.MakeThing(wall, wall.MadeFromStuff ? ThingDefOf.Steel : null);
                    t.SetFaction(Faction.OfPlayer);
                    spawned.Add(GenSpawn.Spawn(t, site.Min + offset, map));
                }
                int pieces = 0;
                foreach (Section section in site.ExpandedBy(2).ClipInsideMap(map).Cells.Select(c => map.mapDrawer.SectionAt(c)).Distinct())
                {
                    SectionLayer layer = section.GetLayer(typeof(Fortified.SectionLayer_AngledHull));
                    layer.Regenerate();
                    foreach (LayerSubMesh sm in layer.subMeshes)
                    {
                        if (sm.material == null || sm.material.shader != ShaderDatabase.CutoutOverlay || sm.material.mainTexture == null
                            || !sm.material.mainTexture.name.StartsWith(texPrefix))
                        {
                            continue;
                        }
                        for (int v = 0; v + 3 < sm.verts.Count; v += 4)
                        {
                            IntVec3 corner = new IntVec3(Mathf.FloorToInt(sm.verts[v].x), 0, Mathf.FloorToInt(sm.verts[v].z));
                            if (site.ExpandedBy(1).Contains(corner))
                            {
                                pieces++;
                            }
                        }
                    }
                }
                return pieces;
            }
            finally
            {
                foreach (Thing t in spawned)
                {
                    if (!t.Destroyed)
                    {
                        t.Destroy(DestroyMode.Vanish);
                    }
                }
            }
        }

        /// <summary>不透明像素的平均 RGB（以 RenderTexture 讀回，遊戲內貼圖不可直接讀）。Mean RGB of opaque pixels.</summary>
        private static string MeanBrightness(string path)
        {
            Texture2D tex = ContentFinder<Texture2D>.Get(path, reportFailure: false);
            if (tex == null)
            {
                return "missing";
            }
            RenderTexture rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            RenderTexture prev = RenderTexture.active;
            Graphics.Blit(tex, rt);
            RenderTexture.active = rt;
            Texture2D copy = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false);
            copy.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0);
            copy.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            Color32[] px = copy.GetPixels32();
            UnityEngine.Object.Destroy(copy);
            long r = 0, g = 0, b = 0, n = 0;
            foreach (Color32 c in px)
            {
                if (c.a > 200)
                {
                    r += c.r; g += c.g; b += c.b; n++;
                }
            }
            return n == 0 ? "no opaque pixels" : "(" + r / n + ", " + g / n + ", " + b / n + ") over " + n + " px, size " + tex.width + "x" + tex.height;
        }

        // ---------------------------------------------------------------- ice asteroid

        private static Map iceMap;
        private static int errorsBeforeIce;

        /// <summary>
        /// 在軌道層放一顆冰小行星（DMSE_IceAsteroid）並生成地圖，切過去讓它渲染（小行星邊緣材質在第一次繪製時才建立）。
        /// Places an ice asteroid on the orbit layer, generates its map and switches to it so the edge materials get drawn.
        /// </summary>
        /// <summary>
        /// 原版位置產生器（WorldComponent_LocationGenerator）：冰小行星與廢棄太空站都以 GeneratedLocationDef 加入軌道層。
        /// 開局的數量只記錄（隨機），再直接呼叫它的 GenerateLocationForLayer 多次，確認兩者都會出現且不超過 layerMaximum。
        /// Vanilla location generator: the ice asteroid and the derelict station are GeneratedLocationDefs on the orbit layer.
        /// Counts at game start are only logged (random); then GenerateLocationForLayer is called repeatedly to check both appear
        /// and stay within layerMaximum.
        /// </summary>
        private static void GeneratedLocations()
        {
            Section("Generated orbital locations");
            GeneratedLocationDef iceLoc = DefDatabase<GeneratedLocationDef>.GetNamedSilentFail("DMSE_IceAsteroids");
            GeneratedLocationDef stationLoc = DefDatabase<GeneratedLocationDef>.GetNamedSilentFail("DMSE_DerelictStations");
            Check(iceLoc != null && iceLoc.LayerDefs.Contains(PlanetLayerDefOf.Orbit), "GeneratedLocationDef DMSE_IceAsteroids is on the orbit layer");
            Check(stationLoc != null && stationLoc.LayerDefs.Contains(PlanetLayerDefOf.Orbit), "GeneratedLocationDef DMSE_DerelictStations is on the orbit layer");
            var comp = Find.World.GetComponent<WorldComponent_LocationGenerator>();
            if (iceLoc == null || stationLoc == null || comp == null)
            {
                Check(comp != null, "WorldComponent_LocationGenerator exists");
                return;
            }
            PlanetLayer orbit = Map.Tile.Layer;
            Func<WorldObjectDef, List<WorldObject>> on = d => Find.WorldObjects.AllWorldObjects.Where(o => o.def == d && o.Tile.Layer == orbit).ToList();
            Info("At game start: " + on(iceLoc.worldObjectDef).Count + " ice asteroids, " + on(stationLoc.worldObjectDef).Count
                 + " derelict stations, " + Find.WorldObjects.AllWorldObjects.Count(o => o.isGeneratedLocation && o.Tile.Layer == orbit) + " generated orbital locations in all ("
                 + string.Join(", ", Find.WorldObjects.AllWorldObjects.Where(o => o.isGeneratedLocation).GroupBy(o => o.def.defName + "@" + o.Tile.LayerDef?.defName).Select(g => g.Key + " x" + g.Count())) + ")");
            for (int i = 0; i < 60; i++)
                Traverse.Create(comp).Method("GenerateLocationForLayer", new[] { typeof(PlanetLayer) }, new object[] { orbit }).GetValue();
            List<WorldObject> ice = on(iceLoc.worldObjectDef), stations = on(stationLoc.worldObjectDef);
            Info("After 60 more: " + ice.Count + " ice asteroids, " + stations.Count + " derelict stations: " + string.Join(", ", stations.Select(o => o.Label)));
            Check(ice.Count >= 1, "The vanilla location generator places ice asteroids", ice.Count.ToString());
            Check(stations.Count >= 1, "The vanilla location generator places derelict stations", stations.Count.ToString());
            Check(ice.Count <= iceLoc.layerMaximum && stations.Count <= stationLoc.layerMaximum, "layerMaximum is respected",
                ice.Count + "/" + iceLoc.layerMaximum + ", " + stations.Count + "/" + stationLoc.layerMaximum);
            // 冰小行星和原版小行星共用 AsteroidMine 圖示，顏色要明顯不同才看得出來。
            // The ice asteroid shares the AsteroidMine icon with vanilla asteroids, so its colour must clearly differ.
            WorldObject basic = Find.WorldObjects.AllWorldObjects.FirstOrDefault(o => o.def.defName == "AsteroidBasic");
            if (ice.Count > 0 && basic != null)
            {
                Color a = ice[0].ExpandingIconColor, b = basic.ExpandingIconColor;
                float diff = Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b);
                Check(diff > 0.3f, "Ice asteroid icon colour stands out from vanilla asteroids", a + " vs " + b);
            }
            generatedStation = stations.FirstOrDefault() as MapParent;
            Check(generatedStation is SpaceMapParent sp && !string.IsNullOrEmpty(sp.Name) && sp.isGeneratedLocation,
                "A generated derelict station is a named SpaceMapParent", generatedStation?.Label);
        }

        private static void IceAsteroidGenerate()
        {
            GeneratedLocations();
            Section("Ice asteroid: generation");
            errorsBeforeIce = errors.Count;
            WorldObjectDef woDef = DefDatabase<WorldObjectDef>.GetNamedSilentFail("DMSE_IceAsteroid");
            GeneratedLocationDef location = DefDatabase<GeneratedLocationDef>.GetNamedSilentFail("DMSE_IceAsteroids");
            Check(woDef != null, "WorldObjectDef DMSE_IceAsteroid is loaded");
            Check(location != null && location.worldObjectDef == woDef && location.LayerDefs.Contains(PlanetLayerDefOf.Orbit),
                "GeneratedLocationDef DMSE_IceAsteroids spawns it on the orbit layer");
            if (woDef == null)
            {
                return;
            }
            PlanetLayer orbit = Map.Tile.Layer;
            if (!WorldComponent_LocationGenerator.TryFindSiteTile(orbit, out PlanetTile tile))
            {
                Check(false, "Found a free orbit tile for the ice asteroid");
                return;
            }
            WorldObject wo = WorldObjectMaker.MakeWorldObject(woDef);
            if (wo is INameableWorldObject nameable)
            {
                nameable.Name = NameGenerator.GenerateName(wo.def.nameMaker, (Predicate<string>)null, false, "r_name", null, null);
            }
            wo.Tile = tile;
            Find.WorldObjects.Add(wo);
            Info("World object " + wo.GetType().Name + " \"" + wo.Label + "\" at " + tile);
            Check(wo is BasicAsteroidMapParent, "World object class is BasicAsteroidMapParent", wo.GetType().Name);

            Stopwatch sw = Stopwatch.StartNew();
            iceMap = GetOrGenerateMapUtility.GetOrGenerateMap(tile, woDef.overrideMapSize ?? new IntVec3(250, 1, 250), null);
            Info("Map generated in " + sw.ElapsedMilliseconds + " ms, generator " + iceMap?.generatorDef?.defName + ", size " + iceMap?.Size);
            Check(iceMap != null && iceMap.generatorDef?.defName == "DMSE_IceAsteroid", "Map generated with DMSE_IceAsteroid");
            if (iceMap != null)
            {
                Current.Game.CurrentMap = iceMap;
                Find.CameraDriver.JumpToCurrentMapLoc(iceMap.Center);
            }
            waitFrames = 60;
        }

        private static void IceAsteroidChecks()
        {
            Section("Ice asteroid: contents");
            if (iceMap == null)
            {
                Check(false, "Ice asteroid map exists");
                return;
            }
            Map map = iceMap;
            ThingDef ice = DefDatabase<ThingDef>.GetNamed("DMSE_AsteroidIce");
            ThingDef waterIce = DefDatabase<ThingDef>.GetNamed("DMSE_IceChunk");
            TerrainDef surface = DefDatabase<TerrainDef>.GetNamed("DMSE_IceAsteroidSurface");
            TerrainDef vacTerrain = DefDatabase<TerrainDef>.GetNamed("Vacstone_Rough");

            int iceRocks = 0, vacRocks = 0, ores = 0, iceGround = 0, vacGround = 0, space = 0;
            foreach (IntVec3 c in map.AllCells)
            {
                TerrainDef t = c.GetTerrain(map);
                if (t == surface) iceGround++;
                else if (t == vacTerrain) vacGround++;
                else if (t == TerrainDefOf.Space) space++;
                Building e = c.GetEdifice(map);
                if (e == null) continue;
                if (e.def == ice) iceRocks++;
                else if (e.def == ThingDefOf.Vacstone) vacRocks++;
                else if (e.def.mineable) ores++;
            }
            Info("Rock: " + iceRocks + " asteroid ice, " + vacRocks + " vacstone, " + ores + " other mineables; ground: "
                + iceGround + " ice surface, " + vacGround + " vacstone, " + space + " space");
            Check(iceRocks > 2000, "Asteroid ice is the main rock", iceRocks.ToString());
            Check(vacRocks > 0 && vacRocks < iceRocks / 2, "Vacstone survives only as inclusions", vacRocks + " vs " + iceRocks);
            Check(ores > 0, "Ore lumps were scattered", ores.ToString());
            Check(iceGround > vacGround, "Ice surface is the main ground", iceGround + " vs " + vacGround);
            Check(map.OrbitalDebris == OrbitalDebrisDefOf.Asteroid, "Orbital debris is the asteroid set");

            Check(surface.spaceEdgeGraphicData?.overrideColor != null, "Ice surface tints the asteroid edge",
                surface.spaceEdgeGraphicData?.overrideColor?.ToString());
            Check(!surface.BuildableByPlayer, "Ice surface is natural only (not buildable)");
            Check(DefDatabase<TerrainDef>.GetNamedSilentFail("DMSE_IceAsteroidPlatform") == null, "The buildable ice platform is gone");

            // 採掘一格冰：產出水冰。Mine one ice cell: it yields ice chunks.
            // 冰岩一格掉 1 塊、機率 0.5（與原版岩石掉石塊相同）：挖 20 格，期望約 10 塊。
            // One chunk per cell at 50% (like vanilla rock chunks): mine 20 cells, expect about 10.
            List<Mineable> targets = map.listerThings.ThingsOfDef(ice).OfType<Mineable>().Take(20).ToList();
            int chunksBefore = map.listerThings.ThingsOfDef(waterIce).Count;
            IntVec3 lastMined = IntVec3.Invalid;
            foreach (Mineable m in targets)
            {
                lastMined = m.Position;
                m.DestroyMined(null);
            }
            List<Thing> chunks = map.listerThings.ThingsOfDef(waterIce);
            int dropped = chunks.Count - chunksBefore;
            Info("Mined " + targets.Count + " asteroid ice cells: " + dropped + " ice chunks");
            Check(targets.Count == 20 && dropped >= 3 && dropped <= 18, "Mining asteroid ice drops ice chunks about half the time", dropped + "/" + targets.Count);
            Check(chunks.All(t => t.stackCount == 1) && waterIce.stackLimit == 1, "Ice chunks are single chunks (stack limit 1)", waterIce.stackLimit.ToString());
            Check(waterIce.thingCategories.Any(c => c.defName == "Chunks") && waterIce.passability == Traversability.PassThroughOnly,
                "Ice chunks are in the chunks category and block like rock chunks");
            if (lastMined.IsValid)
            {
                Check(lastMined.GetTerrain(map) == surface, "Mined ice leaves ice surface", lastMined.GetTerrain(map).defName);
            }

            // 冰面可用「拆除平台」拆回太空，約一半機率得到冰塊。
            // The ice surface can be removed down to space with Remove platform, dropping a chunk about half the time.
            map.fogGrid.ClearAllFog();
            var remove = new Fortified.Designator_RemovePlatform();
            List<IntVec3> bare = map.AllCells.Where(c => c.GetTerrain(map) == surface && c.GetThingList(map).Count == 0).Take(20).ToList();
            int designatable = bare.Count(c => remove.CanDesignateCell(c).Accepted);
            Check(bare.Count == 20 && designatable == 20, "Remove platform can be designated on the ice surface", designatable + "/" + bare.Count);
            chunksBefore = map.listerThings.ThingsOfDef(waterIce).Count;
            foreach (IntVec3 c in bare)
            {
                Fortified.PlatformRemovalUtility.Remove(c, map, doLeavings: true);
            }
            int recovered = map.listerThings.ThingsOfDef(waterIce).Count - chunksBefore;
            Check(bare.All(c => c.GetTerrain(map) == TerrainDefOf.Space), "Removing the ice surface leaves space");
            Check(recovered >= 3 && recovered <= 18, "Removing the ice surface drops ice chunks about half the time", recovered + "/" + bare.Count);

            RecipeDef recipe = DefDatabase<RecipeDef>.GetNamedSilentFail("DMSE_Make_ChemfuelFromIce");
            ThingDef refinery = DefDatabase<ThingDef>.GetNamed("BiofuelRefinery");
            Check(recipe != null && refinery.AllRecipes.Count(r => r == recipe) == 1, "Biofuel refinery offers chemfuel from ice exactly once");
            // 工作檯清單只列 AvailableNow 的配方；研究前置會把它藏起來。The bill menu lists only recipes available now.
            Check(recipe != null && recipe.researchPrerequisite == null && recipe.researchPrerequisites.NullOrEmpty(),
                "Chemfuel from ice needs no research (shown in the bill menu)", recipe?.researchPrerequisite?.defName);
            foreach (string bench in new[] { "DMS_LabReactor", "DMS_ReactionChamber" })
            {
                ThingDef benchDef = DefDatabase<ThingDef>.GetNamedSilentFail(bench);
                int listed = benchDef == null || recipe == null ? 0 : benchDef.AllRecipes.Count(r => r == recipe);
                Check(listed == 1, bench + " offers chemfuel from ice exactly once", listed.ToString());
            }
            Check(recipe != null && recipe.products.Any(p => p.thingDef == ThingDefOf.Chemfuel), "The recipe makes chemfuel");

            List<string> iceErrors = errors.Skip(errorsBeforeIce).ToList();
            Check(iceErrors.Count == 0, "No errors while generating and drawing the ice asteroid", iceErrors.Count + (iceErrors.Count > 0 ? ": " + iceErrors[0] : ""));
            foreach (string tex in new[] { "Things/Building/Linked/SolidIceWall_Atlas", "Things/Building/Linked/SmoothedIce_Atlas",
                "Terrain/Surfaces/Ice", "Terrain/Surfaces/Asteroid/Loop/AsteroidEdge_Loop1", "Things/Item/Chunk/ChunkStone/ChunkStoneA" })
            {
                Info("Texture mean " + tex + ": " + MeanBrightness(tex));
            }

            // 截圖前揭開迷霧並把鏡頭移到地圖中央（小行星本體），等幾幀讓畫面重繪。Unfog, frame the asteroid, let it redraw.
            map.fogGrid.ClearAllFog();
            Find.CameraDriver.JumpToCurrentMapLoc(map.Center);
            waitFrames = 60;
        }

        private static void IceAsteroidShot()
        {
            try
            {
                string shot = Path.Combine(Path.GetDirectoryName(reportPath), "DMSE_IceAsteroid.png");
                ScreenCapture.CaptureScreenshot(shot);
                Info("Screenshot requested: " + shot);
            }
            catch (Exception ex)
            {
                Info("Screenshot failed: " + ex.Message);
            }
        }

        /// <summary>
        /// 冰塊在 25°C 的密閉房間裡融化並冒煙；放在冰小行星的真空地表（約 -75°C）則不融。
        /// Ice chunks melt and smoke in a 25°C room, and stay put on the ice asteroid's vacuum surface.
        /// </summary>
        private static void IceMelt()
        {
            Section("Ice chunks melt above 0°C");
            ThingDef chunk = DefDatabase<ThingDef>.GetNamed("DMSE_IceChunk");
            Check(chunk.comps.Any(c => c.compClass?.Name == "CompIceMelt") && chunk.tickerType == TickerType.Rare, "Ice chunks have the melt comp and rare ticks");
            Map home = Find.Maps.FirstOrDefault(m => m != iceMap);
            Room room = home?.regionGrid.AllRooms
                .Where(r => !r.ExposedToSpace && !r.TouchesMapEdge && !r.PsychologicallyOutdoors && r.CellCount >= 9)
                .OrderByDescending(r => r.CellCount).FirstOrDefault();
            IntVec3 warmCell = room == null ? IntVec3.Invalid
                : room.Cells.FirstOrDefault(c => c.Standable(home) && c.GetFirstItem(home) == null && home.gasGrid.DensityAt(c, GasType.BlindSmoke) == 0);
            Check(warmCell.IsValid, "Found a free cell in a closed room on the home map");
            // 真空格放在母地圖：無人的冰小行星地圖會在等待期間被原版移除；也要避開太空地形（物品在上面會因真空快速損壞）。
            // The vacuum cell is on the home map: the unattended ice asteroid map is removed by vanilla while we wait.
            Map coldMap = home;
            IntVec3 coldCell = home.AllCells.FirstOrDefault(c => !c.CloseToEdge(home, 10) && c.GetTerrain(home) != TerrainDefOf.Space && c.Standable(home) && c.GetFirstItem(home) == null && c.GetEdifice(home) == null
                && c.GetRoom(home) is Room r && (r.ExposedToSpace || r.Vacuum >= 0.5f));
            if (!warmCell.IsValid || !coldCell.IsValid)
            {
                return;
            }

            Thing warm = ThingMaker.MakeThing(chunk);
            GenSpawn.Spawn(warm, warmCell, home);
            Thing cold = ThingMaker.MakeThing(chunk);
            GenSpawn.Spawn(cold, coldCell, coldMap);

            // 0.05 塊/度/天 × 25°C = 每天 1.25 塊：半天後還剩一點，0.85 天時融光。
            // 0.05 per degree-day × 25°C = 1.25 chunks a day: still there after half a day, gone by 0.85 days.
            int smokeSeen = 0;
            string coldLost = null, coldInspect = null;
            void Run(int ticks)
            {
                for (int i = 0; i < ticks; i++)
                {
                    if (i % 250 == 0)
                    {
                        room.Temperature = 25f;
                    }
                    Find.TickManager.DoSingleTick();
                    if (coldLost == null && (cold.Destroyed || !cold.Spawned))
                    {
                        coldLost = "tick " + Find.TickManager.TicksGame + ", destroyed " + cold.Destroyed + ", spawned " + cold.Spawned
                            + ", holder " + (cold.ParentHolder?.GetType().Name ?? "-") + ", last inspect '" + coldInspect + "'";
                    }
                    else if (coldLost == null && i % 250 == 0)
                    {
                        coldInspect = cold.GetInspectString()?.Replace("\n", " | ") + " @" + cold.Position + " " + cold.Position.GetTerrain(home)?.defName;
                    }
                    if (i % 250 == 249)
                    {
                        smokeSeen = Mathf.Max(smokeSeen, GenRadial.RadialCellsAround(warmCell, 2f, true).Where(c => c.InBounds(home))
                            .Max(c => (int)home.gasGrid.DensityAt(c, GasType.BlindSmoke)));
                    }
                }
            }
            int FilthAround(string defName) => GenRadial.RadialCellsAround(warmCell, 4f, true).Where(c => c.InBounds(home))
                .SelectMany(c => c.GetThingList(home)).OfType<Filth>().Where(f => f.def.defName == defName).Sum(f => f.thickness);

            Run(GenDate.TicksPerDay / 2);
            string inspect = warm.Destroyed ? null : warm.GetInspectString();
            int water = FilthAround("Filth_Water");
            int chipped = FilthAround("Filth_ChippedIce");
            Info("Room " + room.CellCount + " cells at " + room.Temperature.ToString("0") + "°C; after half a day the warm chunk is "
                + (warm.Destroyed ? "gone" : "still there") + "; inspect: " + inspect?.Replace("\n", " | ")
                + "; filth around it: water " + water + ", chipped ice " + chipped + "; peak smoke " + smokeSeen);
            Check(!warm.Destroyed, "A chunk at 25°C is still there after half a day");
            Check(inspect != null && inspect.Contains("DMSE_IceMelting".Translate(" ").ToString().Split(' ')[0]), "Inspect pane shows melting");
            Check(smokeSeen > 0, "Melting ice gives off smoke while it melts", smokeSeen.ToString());
            Check(water > 0, "Melting leaves water puddles", water.ToString());

            Run(GenDate.TicksPerDay * 35 / 100);
            // 碎冰期望值約每塊 3 片，半天時只融了約 0.6 塊，隨機取整可能為 0；改在整塊融完後取兩次的最大值。
            // Chipped ice averages ~3 per chunk; at half a day only ~0.6 has melted, so check after the full melt.
            chipped = Mathf.Max(chipped, FilthAround("Filth_ChippedIce"));
            Check(chipped > 0, "Melting leaves chipped ice", chipped.ToString());
            Info("After 0.85 days the warm chunk is " + (warm.Destroyed ? "gone" : "still there") + "; cold chunk at "
                + coldCell.GetTemperature(coldMap).ToString("0") + "°C (room vacuum " + (coldCell.GetRoom(coldMap)?.Vacuum.ToString("0.00") ?? "-")
                + (coldCell.GetRoom(coldMap)?.ExposedToSpace == true ? ", exposed" : "") + ") is " + (cold.Destroyed ? "gone" : "still there"));
            Check(warm.Destroyed, "A chunk at 25°C has melted away by 0.85 days");
            Info("Vacuum chunk: " + (coldLost ?? "never lost; " + coldInspect));
            Check(!cold.Destroyed, "Ice in vacuum does not melt");
            if (!warm.Destroyed) warm.Destroy();
            if (!cold.Destroyed) cold.Destroy();
        }

        // ---------------------------------------------------------------- derelict station

        private const int StationCount = 7;
        private static MapParent generatedStation;
        private static readonly List<Map> stationMaps = new List<Map>();

        /// <summary>
        /// 在軌道層放三個廢棄太空站站點（DMSE_DerelictStation）並生成地圖，逐一檢查艙段對接、外門、加壓與守軍。
        /// Places three derelict-station sites on the orbit layer, generates their maps and checks docking, outer doors,
        /// pressure and the garrison on each.
        /// </summary>
        private static void StationGenerate()
        {
            Section("Derelict station: generation");
            SitePartDef part = DefDatabase<SitePartDef>.GetNamedSilentFail("DMSE_DerelictStation");
            Check(part != null, "SitePartDef DMSE_DerelictStation is loaded");
            Check(DefDatabase<QuestScriptDef>.GetNamedSilentFail("DMSE_OpportunitySite_DerelictStation")?.givenBy?.Any(t => t.ToString() == "OrbitalScanner") == true,
                "The orbital scanner can give the derelict station quest");
            if (part == null)
            {
                return;
            }
            bool devMode = Prefs.DevMode;
            Prefs.DevMode = true;
            PlanetLayer orbit = Find.Maps.First(m => m.Tile.LayerDef == PlanetLayerDefOf.Orbit).Tile.Layer;
            // 最後一座把起降甲板 K 的權重拉高，確保它至少被對接一次。The last station forces landing deck K to dock.
            object genStep = DefDatabase<GenStepDef>.GetNamed("DMSE_DerelictStation").genStep;
            object moduleK = ((System.Collections.IEnumerable)Traverse.Create(genStep).Field("modules").GetValue()).Cast<object>()
                .First(m => (Traverse.Create(m).Field("structure").GetValue() as Def)?.defName == "DMSE_StationSection_K");
            float weightK = Traverse.Create(moduleK).Field("weight").GetValue<float>();
            for (int i = 0; i < StationCount; i++)
            {
                if (i == StationCount - 1) Traverse.Create(moduleK).Field("weight").SetValue(1000f);
                int errorsBefore = errors.Count;
                int messagesBefore = stationMessages.Count;
                // 第 0 座用原版位置產生器放的世界物件；其他用任務站點。Station 0 is the vanilla-generated location; the rest are quest sites.
                PlanetTile tile;
                if (i == 0 && generatedStation != null)
                {
                    tile = generatedStation.Tile;
                }
                else
                {
                    if (!WorldComponent_LocationGenerator.TryFindSiteTile(orbit, out tile))
                    {
                        Check(false, "Found a free orbit tile for station " + i);
                        continue;
                    }
                    Site site = SiteMaker.MakeSite(part, tile, null, true, 800f, WorldObjectDefOf.ClaimableSpaceSite);
                    Find.WorldObjects.Add(site);
                }
                Stopwatch sw = Stopwatch.StartNew();
                Map map = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(200, 1, 200), null);
                stationMaps.Add(map);
                if (i == 0 && generatedStation != null)
                    Check(map?.generatorDef?.defName == "DMSE_DerelictStation", "Station 0 (generated location) uses the DMSE_DerelictStation map generator", map?.generatorDef?.defName);
                Info("Station " + i + ": map generated in " + sw.ElapsedMilliseconds + " ms; " + string.Join(" | ", stationMessages.Skip(messagesBefore)));
                List<string> newErrors = errors.Skip(errorsBefore).ToList();
                Check(newErrors.Count == 0, "Station " + i + " generated without errors", string.Join(" || ", newErrors.Select(e => e.Length > 300 ? e.Substring(0, 300) : e)));
                StationChecks(i, map);
                StationDraw(i, map);
            }
            Traverse.Create(moduleK).Field("weight").SetValue(weightK);
            Check(stationMessages.LastOrDefault()?.Contains("DMSE_StationSection_K") == true, "Landing deck K docks when favoured (last station)");
            Prefs.DevMode = devMode;

            List<string> sectionDefs = DefDatabase<Fortified.Structures.FFF_StructureDef>.AllDefs.Select(d => d.defName)
                .Where(n => n.StartsWith("DMSE_StationSection_")).OrderBy(n => n).ToList();
            Check(sectionDefs.Count >= 15, "Station sections A–O are loaded", string.Join(", ", sectionDefs));
            List<string> used = sectionDefs.Where(n => stationMessages.Any(m => m.Contains(n + ",") || m.Contains(n + ")"))).ToList();
            Info("Sections used across " + StationCount + " stations: " + string.Join(", ", used) + "; unused: " + string.Join(", ", sectionDefs.Except(used)));
            StationTerminalHack();
        }

        /// <summary>
        /// 駭入第 0 座站的資料終端：要產生一個清單裡的限時任務；再逐一強制揭露清單裡每種任務，確認都能生成。
        /// Hacks station 0's data terminal: one timed quest from the list must appear. Then forces each quest in the
        /// list once to check they all generate.
        /// </summary>
        private static void StationTerminalHack()
        {
            Section("Orbital data terminal");
            Building terminal = stationMaps.FirstOrDefault()?.listerThings.AllThings.OfType<Building>().FirstOrDefault(t => t.def.defName == "DMSE_OrbitalDataTerminal");
            if (terminal == null)
            {
                Check(false, "Station 0 has a data terminal to hack");
                return;
            }
            // 測試框架不引用 DMSE.dll，用反射讀 comp。The harness does not reference DMSE.dll: reach the comp by reflection.
            ThingComp reveal = terminal.AllComps.First(c => c.GetType().Name == "CompHackRevealLocation");
            List<QuestScriptDef> listed = ((System.Collections.IEnumerable)Traverse.Create(reveal.props).Field("quests").GetValue()).Cast<object>()
                .Select(o => Traverse.Create(o).Field("quest").GetValue<QuestScriptDef>()).ToList();
            var allowed = new HashSet<string>(listed.Select(q => q.defName));
            int errorsBefore = errors.Count;
            int questsBefore = Find.QuestManager.QuestsListForReading.Count;
            int objectsBefore = Find.WorldObjects.AllWorldObjects.Count;
            CompHackable hack = terminal.TryGetComp<CompHackable>();
            hack.Hack(hack.defence + 1f);
            List<Quest> made = Find.QuestManager.QuestsListForReading.Skip(questsBefore).ToList();
            Info("Hacked: " + string.Join(", ", made.Select(q => q.root.defName + " \"" + q.name + "\"")));
            Check(hack.IsHacked, "The terminal reports hacked");
            Check(made.Count == 1 && allowed.Contains(made[0].root.defName), "Hacking makes one quest from the terminal's list", made.Count.ToString());
            Check(Find.WorldObjects.AllWorldObjects.Count > objectsBefore, "The quest placed a world object");
            Check(made.All(q => q.State == QuestState.Ongoing), "The quest is accepted and ongoing");
            Check(made.All(q => q.description.ToString().Contains("DMSE_QuestDiscoveredFromStationData".Translate())),
                "The quest text names the decrypted data as the source", new string((made.FirstOrDefault()?.description.ToString() ?? "").Take(120).ToArray()));
            Check(made.All(q => q.PartsListForReading.Any(p => p is QuestPart_Delay || p.GetType().Name.Contains("Timeout"))),
                "The quest has a time limit");

            var failed = new List<string>();
            foreach (QuestScriptDef def in listed)
            {
                Quest q = Traverse.Create(reveal).Method("Reveal", new[] { typeof(QuestScriptDef) }, new object[] { def }).GetValue<Quest>();
                Info("Revealed " + def.defName + ": " + (q == null ? "nothing" : "\"" + q.name + "\""));
                if (q == null || q.root != def) failed.Add(def.defName);
            }
            Check(failed.Count == 0, "Every quest in the terminal's list can be revealed", string.Join(", ", failed));
            List<string> newErrors = errors.Skip(errorsBefore).ToList();
            Check(newErrors.Count == 0, "No errors while hacking and revealing", string.Join(" || ", newErrors.Select(e => e.Length > 300 ? e.Substring(0, 300) : e)));
        }

        private static void StationChecks(int i, Map map)
        {
            string tag = "Station " + i + ": ";
            Check(stationMessages.Count > 0 && stationMessages.Last().Contains("sections ("), tag + "assembler reported its sections");
            string message = stationMessages.LastOrDefault() ?? "";
            int sections = message.Split(',').Count(x => x.Contains("DMSE_StationSection_"));
            Check(sections >= 4, tag + "at least four sections docked", sections.ToString());

            // 每扇門兩側都要有地板或建築：沒用到的外門應已封成船殼。Every door has floor or a building on both sides.
            List<Building_Door> doors = map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial).OfType<Building_Door>().ToList();
            List<string> toSpace = new List<string>();
            foreach (Building_Door door in doors)
            {
                foreach (IntVec3 c in GenAdj.CellsAdjacentCardinal(door))
                {
                    if (c.InBounds(map) && c.GetTerrain(map) == TerrainDefOf.Space && c.GetEdifice(map) == null)
                    {
                        toSpace.Add(door.Position.ToString());
                        break;
                    }
                }
            }
            Check(doors.Count > 0 && toSpace.Count == 0, tag + "no door opens onto bare space (" + doors.Count + " doors)", string.Join(", ", toSpace));
            Check(doors.All(d => d.Faction == null), tag + "doors belong to no faction", doors.Count(d => d.Faction != null).ToString());

            // 封閉艙室已加壓。Sealed rooms are pressurized.
            List<Room> rooms = map.regionGrid.AllRooms.Where(r => !r.ExposedToSpace && r.ProperRoom && r.CellCount >= 4).ToList();
            List<Room> leaking = rooms.Where(r => r.Vacuum > 0.1f).ToList();
            Check(rooms.Count >= 5, tag + "sealed rooms exist", rooms.Count.ToString());
            Check(leaking.Count == 0, tag + "sealed rooms start pressurized", string.Join(", ", leaking.Select(r => r.Cells.First() + " v=" + r.Vacuum.ToString("0.00"))));
            Check(rooms.All(r => Mathf.Abs(r.Temperature - 20f) < 3f), tag + "sealed rooms start near 20°C",
                string.Join(", ", rooms.Where(r => Mathf.Abs(r.Temperature - 20f) >= 3f).Select(r => r.Temperature.ToString("0"))));
            int exposed = map.regionGrid.AllRooms.Count(r => r.ExposedToSpace && r.Cells.Any(c => c.Roofed(map)));
            Info(tag + rooms.Count + " sealed rooms, " + exposed + " roofed rooms open to space");

            // 守軍。Garrison.
            List<Pawn> garrison = map.mapPawns.AllPawnsSpawned.Where(p => p.Faction?.def.defName == "DMS_Legacy").ToList();
            Check(garrison.Count > 0, tag + "a pioneer-remnant garrison spawned", garrison.Count + " (" + string.Join(", ", garrison.Select(p => p.kindDef.defName).Distinct()) + ")");
            Check(garrison.All(p => p.Position.Roofed(map) && p.GetRoom() is Room r && !r.ExposedToSpace), tag + "the garrison stands in sealed rooms");
            Check(garrison.All(p => p.GetLord() != null), tag + "the garrison has a lord");

            // 防禦與戰利品。Defences and loot.
            int turrets = map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial).OfType<Building_Turret>().Count(t => t.Faction?.def.defName == "DMS_Legacy");
            Check(turrets > 0, tag + "turrets belong to the station faction", turrets.ToString());
            int loot = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver).Count(t => t.IsForbidden(Faction.OfPlayer) && t.def.category == ThingCategory.Item);
            Check(loot > 0, tag + "forbidden loot was placed", loot.ToString());
            Check(map.OrbitalDebris?.defName == "Manmade", tag + "orbital debris is the man-made set", map.OrbitalDebris?.defName);

            // 資料終端：至少一台、無派系、可駭入、互動格在加壓艙室裡且可站立。
            // Data terminals: at least one, unowned, hackable, interaction cell standable inside a pressurized room.
            List<Building> terminals = map.listerThings.AllThings.OfType<Building>().Where(t => t.def.defName == "DMSE_OrbitalDataTerminal").ToList();
            Check(terminals.Count >= 1, tag + "at least one orbital data terminal", terminals.Count.ToString());
            Check(terminals.All(t => t.Faction == null && t.TryGetComp<CompHackable>() != null && t.AllComps.Any(c => c.GetType().Name == "CompHackRevealLocation")),
                tag + "terminals are unowned and hackable");
            Check(terminals.All(t => t.InteractionCell.Standable(map) && t.InteractionCell.GetRoom(map) is Room r && !r.ExposedToSpace && r.Vacuum < 0.1f),
                tag + "terminal interaction cells are standable in pressurized rooms",
                string.Join(", ", terminals.Select(t => t.Position + "/" + t.Rotation.ToStringHuman())));
        }

        /// <summary>
        /// 把站點畫成俯視圖 PNG（每格 4 像素），不靠螢幕截圖：Waylith 在視窗最小化或被遮住時不渲染，ScreenCapture 就不會寫檔。
        /// Draws the station as a top-down PNG (4 px per cell) instead of a screenshot: Waylith skips rendering while the
        /// window is minimized or hidden, and then ScreenCapture never writes its file.
        /// </summary>
        private static void StationDraw(int i, Map map)
        {
            const int Px = 4;
            CellRect bounds = CellRect.FromCellList(map.AllCells.Where(c => c.GetTerrain(map) != TerrainDefOf.Space)).ExpandedBy(3).ClipInsideMap(map);
            int w = bounds.Width * Px, h = bounds.Height * Px;
            byte[] rgb = new byte[w * h * 3];
            foreach (IntVec3 c in bounds)
            {
                Color32 col = CellColor(map, c);
                int cx = (c.x - bounds.minX) * Px, cy = (bounds.maxZ - c.z) * Px;
                for (int dy = 0; dy < Px; dy++)
                {
                    for (int dx = 0; dx < Px; dx++)
                    {
                        // 格線：每格右下一像素稍暗。Grid: the last pixel row/column of each cell is a little darker.
                        float k = (dx == Px - 1 || dy == Px - 1) ? 0.8f : 1f;
                        int o = ((cy + dy) * w + cx + dx) * 3;
                        rgb[o] = (byte)(col.r * k);
                        rgb[o + 1] = (byte)(col.g * k);
                        rgb[o + 2] = (byte)(col.b * k);
                    }
                }
            }
            string path = Path.Combine(Path.GetDirectoryName(reportPath), "DMSE_Station_" + i + ".png");
            File.WriteAllBytes(path, EncodePng(rgb, w, h));
            Info("Station " + i + ": layout drawn to " + path + " (" + bounds.Width + "x" + bounds.Height + " cells)");
        }

        private static Color32 CellColor(Map map, IntVec3 c)
        {
            Pawn pawn = c.GetFirstPawn(map);
            if (pawn != null) return new Color32(255, 0, 220, 255);
            Building b = c.GetEdifice(map);
            List<Thing> things = c.GetThingList(map);
            Building other = b ?? things.OfType<Building>().FirstOrDefault(t => t.def.category == ThingCategory.Building && !t.def.IsBlueprint);
            if (b is Building_Door) return new Color32(255, 210, 40, 255);
            if (b?.def.defName == "DMSE_OrbitalDataTerminal") return new Color32(0, 255, 255, 255);
            if (other is Building_Turret || other?.def.building?.IsTurret == true) return new Color32(230, 40, 40, 255);
            if (b != null && b.def.defName == "DMSE_PlatformHull") return new Color32(150, 170, 190, 255);
            if (b != null && (b.def.IsWall || b.def.passability == Traversability.Impassable && b.def.fillPercent >= 1f)) return new Color32(235, 235, 235, 255);
            if (other != null && other.def.building?.isNaturalRock != true && !(other is Building_Door)) return new Color32(70, 120, 230, 255);
            if (things.Any(t => t.def.category == ThingCategory.Item)) return new Color32(60, 220, 90, 255);
            TerrainDef t0 = c.GetTerrain(map);
            if (t0 == TerrainDefOf.Space) return new Color32(12, 12, 20, 255);
            bool roofed = c.Roofed(map);
            Room room = c.GetRoom(map);
            if (roofed && room != null && !room.ExposedToSpace) return new Color32(95, 100, 110, 255);
            if (roofed) return new Color32(140, 80, 60, 255);
            return new Color32(55, 58, 64, 255);
        }

        private static byte[] EncodePng(byte[] rgb, int w, int h)
        {
            byte[] raw = new byte[(w * 3 + 1) * h];
            for (int y = 0; y < h; y++)
            {
                raw[y * (w * 3 + 1)] = 0;
                Buffer.BlockCopy(rgb, y * w * 3, raw, y * (w * 3 + 1) + 1, w * 3);
            }
            byte[] compressed;
            using (MemoryStream ms = new MemoryStream())
            {
                using (System.IO.Compression.ZLibStream z = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionLevel.Optimal, true))
                {
                    z.Write(raw, 0, raw.Length);
                }
                compressed = ms.ToArray();
            }
            using (MemoryStream png = new MemoryStream())
            {
                png.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, 0, 8);
                byte[] ihdr = new byte[13];
                WriteBE(ihdr, 0, w);
                WriteBE(ihdr, 4, h);
                ihdr[8] = 8;
                ihdr[9] = 2;
                PngChunk(png, "IHDR", ihdr);
                PngChunk(png, "IDAT", compressed);
                PngChunk(png, "IEND", new byte[0]);
                return png.ToArray();
            }
        }

        private static void PngChunk(Stream s, string type, byte[] data)
        {
            byte[] len = new byte[4];
            WriteBE(len, 0, data.Length);
            s.Write(len, 0, 4);
            byte[] body = new byte[4 + data.Length];
            Encoding.ASCII.GetBytes(type, 0, 4, body, 0);
            Buffer.BlockCopy(data, 0, body, 4, data.Length);
            s.Write(body, 0, body.Length);
            uint crc = 0xFFFFFFFFu;
            foreach (byte bt in body)
            {
                crc ^= bt;
                for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
            byte[] crcBytes = new byte[4];
            WriteBE(crcBytes, 0, (int)(crc ^ 0xFFFFFFFFu));
            s.Write(crcBytes, 0, 4);
        }

        private static void WriteBE(byte[] b, int o, int v)
        {
            b[o] = (byte)(v >> 24);
            b[o + 1] = (byte)(v >> 16);
            b[o + 2] = (byte)(v >> 8);
            b[o + 3] = (byte)v;
        }

        // ---------------------------------------------------------------- report

        private static void Check(bool ok, string what, string detail = null)
        {
            lock (reportLock)
            {
                if (ok)
                {
                    passed++;
                }
                else
                {
                    failed++;
                }
                body.AppendLine((ok ? "PASS  " : "FAIL  ") + what + (detail.NullOrEmpty() ? "" : "   [" + detail + "]"));
            }
        }

        private static void Info(string text)
        {
            lock (reportLock)
            {
                body.AppendLine("      " + text);
            }
        }

        private static void Section(string name)
        {
            phase = name;
            lock (reportLock)
            {
                body.AppendLine();
                body.AppendLine("== " + name);
            }
        }

        private static void Finish()
        {
            if (finished)
            {
                return;
            }
            finished = true;
            phase = "finished";
            List<string> ours = errors.Where(IsOurs).ToList();
            Check(ours.Count == 0, "No errors from DMSE, FFF, VGE or PipeSystem", ours.Count.ToString());
            WriteReport();
            watchdog?.Dispose();
            quitFrame = frame;
            try
            {
                Root.Shutdown();
            }
            catch (Exception)
            {
                Environment.Exit(failed == 0 ? 0 : 1);
            }
        }

        private static bool IsOurs(string error)
        {
            string[] markers = { "DMSE", "Fortified", "[FFF]", "VanillaGravshipExpanded", "PipeSystem", "StartingShip", "Deviant", "Shipyard" };
            return markers.Any(m => error.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static void WriteReport()
        {
            lock (reportLock)
            {
                StringBuilder text = new StringBuilder();
                text.AppendLine("DMSE auto test - The Deviant (orbital shipyard) under VGE");
                text.AppendLine("Written " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + ", " + clock.Elapsed.TotalSeconds.ToString("0") + " s after mod load, world seed \"" + seed + "\"");
                ModContentPack ce = LoadedModManager.RunningModsListForReading.FirstOrDefault(m => m.PackageIdPlayerFacing.EqualsIgnoreCase("ceteam.combatextended"));
                if (ce != null) { text.AppendLine("Combat Extended " + ce.ModMetaData.ModVersion + " from " + ce.RootDir); }
                text.AppendLine((finished ? "FINISHED" : "IN PROGRESS (phase: " + phase + ")") + " - " + passed + " passed, " + failed + " failed, "
                    + errors.Count + " errors and " + warnings.Count + " warnings logged");
                text.Append(body);
                text.AppendLine();
                text.AppendLine("== Errors logged (" + errors.Count + ")");
                foreach (string error in errors)
                {
                    text.AppendLine((IsOurs(error) ? "OURS  " : "      ") + error.Replace("\n", "\n      "));
                }
                text.AppendLine();
                text.AppendLine("== Warnings logged (" + warnings.Count + ")");
                foreach (string warning in warnings)
                {
                    text.AppendLine((IsOurs(warning) ? "OURS  " : "      ") + warning.Replace("\n", "\n      "));
                }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(reportPath));
                    File.WriteAllText(reportPath, text.ToString(), new UTF8Encoding(false));
                }
                catch (Exception)
                {
                }
            }
        }
    }
}

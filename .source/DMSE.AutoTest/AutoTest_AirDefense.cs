using DMSE;
using Fortified;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Verse;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 防空攔截量化（-Only airdefense）：用真正的引擎反覆發射同樣的齊射，和 DMSE 的快速模擬比對，確認模擬沒有失準；
    /// 再匯出整張「威脅 × 防禦」矩陣的 CSV 並截圖量化視窗。見 docs/防空攔截量化工具.md。
    /// Cross-checks the intercept benchmark simulator against the live engine, then exports the full matrix.
    /// </summary>
    public static partial class AutoTest
    {
        private static Faction adEnemy;
        private static readonly List<Building> adBattery = new List<Building>();
        private static readonly FieldInfo LauncherCooldown = AccessTools.Field(typeof(CompMissileLauncher), "cooldownUntil");
        /// <summary>需要有人操作的裝置各配一名砲手。</summary>
        private static readonly Dictionary<CompMannable, Pawn> adCrew = new Dictionary<CompMannable, Pawn>();
        private static int adSam, adCiws, adShots, adSplash;

        private static void AirDefenseStep(int n)
        {
            switch (n)
            {
                case 0: AirDefenseSetup(); break;
                case 1: LiveVsSim(2, "DMSE_MissileBody_Light", 4, 30, 40); break;
                case 2: LiveVsSim(3, "DMSE_MissileBody_Moskit", 6, 30, 40); break;
                case 3: LiveVsSim(4, "DMSE_MissileBody_Oniks", 5, 30, 40); break;
                case 4: LiveVsSim(1, "DMSE_MissileBody_AdvancedCruise", 10, 30, 30); break;
                case 5: LiveVsSim(5, "DMSE_MissileBody_Maverick", 20, 30, 30); break;
                case 6: LiveVsSim(2, "DMSE_MissileBody_Moskit", 4, 30, 60); break;
                case 7: LiveVsSim(3, "DMSE_MissileBody_Tochka", 4, 30, 40); break;
                case 8: LiveVsSim(5, "DMSE_MissileBody_Oniks", 4, 30, 60); break;
                case 9: LiveVsSim(0, "DMSE_MissileBody_Light", 4, 30, 60); break;
                case 10: TerminalWindowChecks(); break;
                case 11: AirDefenseReport(); break;
                case 12: UiShot("bvr_benchmark_result"); break;
                case 13: BenchmarkWindow.SetTab(true); waitFrames = 30; break;
                case 14: UiShot("bvr_benchmark_tuning"); break;
                default: Finish(); break;
            }
        }

        private static BVRBenchmarkDef BenchmarkDef => DefDatabase<BVRBenchmarkDef>.AllDefsListForReading.First();
        private static Dialog_BVRBenchmark BenchmarkWindow => Find.WindowStack.WindowOfType<Dialog_BVRBenchmark>();

        private static void AirDefenseSetup()
        {
            Section("Air defense benchmark: base");
            Check(BenchmarkDef.defenses.Count > 0 && BenchmarkDef.threats.Count > 0 && BenchmarkDef.threats.All(t => t != null), "Benchmark def loads",
                BenchmarkDef.defenses.Count + " defenses, " + BenchmarkDef.threats.Count + " threats");
            PlanetTile tile = TileFinder.RandomSettlementTileFor(Find.WorldGrid.Surface, Faction.OfPlayer, false, null);
            Settlement home = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
            home.Tile = tile;
            home.SetFaction(Faction.OfPlayer);
            home.Name = "Air defense test base";
            Find.WorldObjects.Add(home);
            uavMap = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(100, 1, 100), null);
            uavMap.fogGrid.ClearAllFog();
            ClearArea(CellRect.CenteredOn(uavMap.Center, 34));
            adEnemy = Find.FactionManager.RandomEnemyFaction(allowHidden: false, allowDefeated: false, allowNonHumanlike: false);
            Check(adEnemy != null, "Found an enemy faction", adEnemy?.Name);
            AirCombatEvents.Raised += OnAirCombat;
        }

        private static void OnAirCombat(AirCombatEvent e)
        {
            // 開局的軌道船塢也有自己的 CIWS，只算測試基地的事件。
            if (e.Defender != Faction.OfPlayer || e.Site != uavMap?.Parent) { return; }
            if (e.Kind == AirCombatEventKind.InterceptorLaunched && e.Layer == AirCombatLayer.World) { adShots++; }
            if (e.Kind != AirCombatEventKind.InterceptResolved || e.Outcome != AirInterceptOutcome.Hit) { return; }
            if (e.Layer == AirCombatLayer.World) { adSam++; if (e.Secondary) { adSplash++; } } else if (e.Terminal) { adCiws++; }
        }

        private static void BuildBattery(BVRBenchmarkDefense defense)
        {
            foreach (Building b in adBattery) { if (!b.Destroyed) { b.Destroy(); } }
            adBattery.Clear();
            foreach (Pawn pawn in adCrew.Values) { if (!pawn.Destroyed) { pawn.Destroy(); } }
            adCrew.Clear();
            int index = 0;
            foreach (ThingDefCountClass entry in defense.buildings)
            {
                for (int i = 0; i < entry.count; i++, index++)
                {
                    IntVec3 cell = uavMap.Center + new IntVec3(-24 + index % 5 * 12, 0, -18 + index / 5 * 12);
                    adBattery.Add((Building)GenSpawn.Spawn(MakeBuilding(entry.thingDef), cell, uavMap, Rot4.North));
                }
            }
            foreach (Building b in adBattery) { if (b.GetComp<CompPowerTrader>() is CompPowerTrader power) { power.PowerOn = true; } }
            EnsureCrew();
            TickFor(5);
            ManBattery();
        }

        /// <summary>需要有人操作的裝置各配一名砲手；死亡或離開地圖的換新，每波重設需求以免餓倒。</summary>
        private static void EnsureCrew()
        {
            foreach (Building b in adBattery)
            {
                if (!(b.GetComp<CompMannable>() is CompMannable post)) { continue; }
                if (!adCrew.TryGetValue(post, out Pawn pawn) || pawn.Dead || pawn.Downed || pawn.InMentalState || !pawn.Spawned)
                {
                    if (pawn != null && !pawn.Destroyed) { pawn.Destroy(); }
                    pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, mustBeCapableOfViolence: true));
                    adCrew[post] = (Pawn)GenSpawn.Spawn(pawn, b.InteractionCell, uavMap);
                }
                pawn.needs?.SetInitialLevels();
            }
            ManBattery();
        }

        /// <summary>讓砲手在這個 tick 算作正在操作。</summary>
        private static void ManBattery()
        {
            foreach (KeyValuePair<CompMannable, Pawn> post in adCrew) { if (post.Value.Spawned) { post.Key.ManForATick(post.Value); } }
        }

        /// <summary>每一波開始前回到滿狀態：滿彈、滿油、沒有冷卻、滿血。</summary>
        private static void ResetBattery(BVRBenchmarkDefense defense)
        {
            EnsureCrew();
            foreach (Building b in adBattery)
            {
                b.HitPoints = b.MaxHitPoints;
                b.GetComp<CompBreakdownable>()?.Notify_Repaired();
                if (b.GetComp<CompPowerTrader>() is CompPowerTrader power) { power.PowerOn = true; }
                if (b.GetComp<CompRefuelable>() is CompRefuelable fuel) { fuel.Refuel(Mathf.Max(0f, fuel.Props.fuelCapacity - fuel.Fuel)); }
                if (b.GetComp<CompTerminalCIWS>() is CompTerminalCIWS ciws) { ciws.cooldownUntil = 0; }
                if (b.GetComp<CompMissileLauncher_Interceptor>() is CompMissileLauncher_Interceptor launcher && defense.interceptor != null)
                {
                    LauncherCooldown.SetValue(launcher, 0);
                    ThingOwner held = b.GetComp<CompMissileRackStorage>()?.HeldContainer ?? (b as IThingHolder)?.GetDirectlyHeldThings();
                    int capacity = b.def.GetModExtension<MissileRackExtension>()?.capacity ?? 1;
                    while (held != null && held.TotalStackCount < capacity && held.TryAdd(ThingMaker.MakeThing(defense.interceptor))) { }
                }
            }
        }

        private static void LiveVsSim(int defenseIndex, string threatName, int salvo, int spacing, int waves)
        {
            BVRBenchmarkDefense defense = BenchmarkDef.defenses[defenseIndex];
            MissileBodyDef threat = DefDatabase<MissileBodyDef>.GetNamed(threatName);
            string name = defense.label.Replace("\r", "").Replace("\n", " ") + " vs " + threatName + " x" + salvo;
            Section("Live engine vs simulator: " + name);
            BuildBattery(defense);
            ResetBattery(defense);
            foreach (Building b in adBattery)
            {
                if (b.GetComp<CompMissileLauncher_Interceptor>() is CompMissileLauncher_Interceptor l && l.Props.CanIntercept) { Check(l.Armed, b.def.defName + " is armed"); }
                if (b.GetComp<CompTerminalCIWS>() is CompTerminalCIWS c) { Check(c.CanEngage, b.def.defName + " can engage"); }
                if (b.GetComp<CompFireControlRadar>() is CompFireControlRadar r) { Check(r.Active, b.def.defName + " fire control is active"); }
                if (b.GetComp<CompSearchRadar>() is CompSearchRadar s) { Check(s.Active, b.def.defName + " search radar is active"); }
            }
            PlanetTile home = uavMap.Tile;
            BVRDefenseModel model = BVRDefenseModel.Build(defense);
            BVRThreatModel threatModel = BVRThreatModel.Build(threat);
            // 從偵測圈外發射；只有 CIWS 時近距離發射就好。
            float want = Mathf.Max(3f, model.DetectionRange(threatModel.signature) + 1f);
            if (threatModel.range > 0) { want = Mathf.Min(want, threatModel.range - 1f); }
            PlanetTile source = FarTile(home, want);
            Check(source.Valid, "Found a launch tile", want.ToString("0.0") + " tiles wanted");
            if (!source.Valid) { return; }
            float tiles = MissileWorldUtility.SurfaceTilesBetween(MissileWorldUtility.TileCenter(home), MissileWorldUtility.TileCenter(source));

            adSam = adCiws = adShots = adSplash = 0;
            int leaks = 0;
            double squares = 0;
            MapComponent_AirDefense manager = uavMap.GetComponent<MapComponent_AirDefense>();
            for (int wave = 0; wave < waves; wave++)
            {
                ResetBattery(defense);
                TickFor(Rand.Range(1, 16));
                var missiles = new List<WorldObject>();
                int landed = 0;
                for (int tick = 0; tick < 60000; tick++)
                {
                    if (tick % Mathf.Max(1, spacing) == 0 && missiles.Count < salvo)
                    {
                        missiles.Add(IncomingMissileUtility.Launch(source, home, MissileConfig.NewWithDefaults(threat), adEnemy, target: uavMap.Parent));
                    }
                    ManBattery();
                    Find.TickManager.DoSingleTick();
                    // 落地前收走：只計數，不讓爆炸毀掉陣地。
                    foreach (Thing thing in uavMap.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).Where(t => t is IIncomingMissile).ToList())
                    {
                        landed++;
                        thing.Destroy();
                    }
                    if (missiles.Count >= salvo && missiles.All(m => m.Destroyed) && manager.Waves.Count == 0) { break; }
                }
                foreach (WorldObject shot in Find.WorldObjects.AllWorldObjects.OfType<WorldObject_Interceptor>().ToList()) { shot.Destroy(); }
                leaks += landed;
                squares += landed * landed;
            }

            float total = waves * salvo;
            BVRBenchmarkScenario scenario = new BVRBenchmarkScenario { salvo = salvo, spacingTicks = spacing, launchTiles = tiles, trials = 2000, seed = 7 };
            BVRBenchmarkResult sim = BVRBenchmarkSim.Run(model, threatModel, scenario);
            float live = leaks / total;
            double mean = (double)leaks / waves;
            float liveMargin = (float)(1.96 * Math.Sqrt(Math.Max(0.0, squares / waves - mean * mean) / waves) / salvo);
            Info("Launched from " + tiles.ToString("0.0") + " tiles, detection " + sim.detectionTiles.ToString("0.0") + " tiles, " + waves + " waves");
            Info("live: leak " + live.ToStringPercent("0.0") + " ± " + liveMargin.ToStringPercent("0.0") + ", SAM " + (adSam / total).ToStringPercent("0.0") + ", CIWS "
                + (adCiws / total).ToStringPercent("0.0") + ", shots/target " + (adShots / total).ToString("0.00") + ", splash kills " + adSplash);
            Info("sim : leak " + sim.LeakRate.ToStringPercent("0.0") + " ± " + sim.LeakMargin.ToStringPercent("0.0") + ", SAM " + sim.SamRate.ToStringPercent("0.0") + ", CIWS "
                + sim.CiwsRate.ToStringPercent("0.0") + ", shots/target " + sim.ShotsPerTarget.ToString("0.00"));
            Check(Mathf.Abs(leaks + adSam + adCiws - total) < 0.5f, "Every missile is accounted for", leaks + " + " + adSam + " + " + adCiws + " / " + total);
            // 容差：約 3 個標準誤，再加 3 個百分點給沒有模擬的細節。實機波數少、漏彈少時樣本變異數會低估，以模擬的變異數為下限。
            float expectedMargin = sim.LeakMargin * Mathf.Sqrt((float)scenario.trials / waves);
            float tolerance = 1.5f * (Mathf.Max(liveMargin, expectedMargin) + sim.LeakMargin) + 0.03f;
            Check(Mathf.Abs(live - sim.LeakRate) <= tolerance, "Leak rate matches the live engine", "difference " + (live - sim.LeakRate).ToStringPercent("0.0") + ", tolerance " + tolerance.ToStringPercent("0.0"));
            // 擊落數是二項分布，用最寬的 p=0.5 估標準誤。
            float killTolerance = 3f * Mathf.Sqrt(0.25f / total) + 0.03f;
            Check(Mathf.Abs(adSam / total - sim.SamRate) <= killTolerance, "Interceptor kill rate matches", (adSam / total - sim.SamRate).ToStringPercent("0.0") + ", tolerance " + killTolerance.ToStringPercent("0.0"));
            float shotTolerance = 0.12f * Mathf.Max(1f, sim.ShotsPerTarget);
            Check(Mathf.Abs(adShots / total - sim.ShotsPerTarget) <= shotTolerance, "Interceptors fired match", (adShots / total - sim.ShotsPerTarget).ToString("0.00") + ", tolerance " + shotTolerance.ToString("0.00"));
        }

        /// <summary>末端窗口依速度縮短、上限，以及不同速度的導彈不互相拖累。</summary>
        private static void TerminalWindowChecks()
        {
            Section("Terminal window by speed");
            BuildBattery(BenchmarkDef.defenses[5]);
            ResetBattery(BenchmarkDef.defenses[5]);
            MapComponent_AirDefense manager = uavMap.GetComponent<MapComponent_AirDefense>();
            Faction player = Faction.OfPlayer;
            foreach (var (speed, want) in new[] { (7f, 1200), (20f, 1200), (45f, 533), (90f, 360), (135f, 360) })
            {
                Check(manager.TerminalWindowTicks(player, speed) == want, "Window at speed " + speed, manager.TerminalWindowTicks(player, speed) + " ticks, expected " + want);
            }
            CompProperties_TerminalCIWS props = adBattery[0].GetComp<CompTerminalCIWS>().Props;
            int original = props.terminalWindowTicks;
            props.terminalWindowTicks = 1800;
            Check(manager.TerminalWindowTicks(player, 20f) == 1200, "A longer CIWS window is capped", manager.TerminalWindowTicks(player, 20f) + " ticks");
            props.terminalWindowTicks = original;

            Thing Incoming(string body)
            {
                MissileBodyDef def = DefDatabase<MissileBodyDef>.GetNamed("DMSE_MissileBody_" + body);
                Thing thing = MissileProjectileMaker.MakeIncoming(def.incomingSkyfaller);
                ((IIncomingMissile)thing).Config = MissileConfig.NewWithDefaults(def);
                ((IIncomingMissile)thing).Attacker = adEnemy;
                return thing;
            }
            int now = Find.TickManager.TicksGame;
            manager.RegisterTerminal(Incoming("Moskit"), uavMap.Center, player);
            manager.RegisterTerminal(Incoming("Light"), uavMap.Center, player);
            manager.RegisterTerminal(Incoming("Light"), uavMap.Center, player);
            List<int> left = manager.Waves.Select(w => w.tickToImpact - now).OrderBy(t => t).ToList();
            Check(left.Count == 2 && left[0] == 533 && left[1] > 1000, "A fast missile does not shorten the slow missiles' window", string.Join(", ", left) + " ticks");
            manager.Waves.Clear();
        }

        /// <summary>至少 <paramref name="min"/> 格遠的地表格（<see cref="TileAtDistance"/> 最多只找 12 圈）。</summary>
        private static PlanetTile FarTile(PlanetTile home, float min)
        {
            Vector3 origin = MissileWorldUtility.TileCenter(home);
            PlanetTile best = PlanetTile.Invalid;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < Find.WorldGrid.Surface.TilesCount; i++)
            {
                PlanetTile tile = new PlanetTile(i, Find.WorldGrid.Surface);
                float d = MissileWorldUtility.SurfaceTilesBetween(origin, MissileWorldUtility.TileCenter(tile));
                if (d >= min && d < bestDistance) { best = tile; bestDistance = d; }
            }
            return best;
        }

        private static void AirDefenseReport()
        {
            AirCombatEvents.Raised -= OnAirCombat;
            Section("Benchmark matrix");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var quick = new BVRBenchmarkMatrix(BenchmarkDef, BVRBenchmarkScenario.Default, withCapacity: false);
            quick.Step(-1f);
            Info("Default matrix: " + quick.Total + " cells x " + quick.scenario.trials + " trials in " + watch.ElapsedMilliseconds + " ms");
            var matrix = new BVRBenchmarkMatrix(BenchmarkDef, BVRBenchmarkScenario.Default, withCapacity: true);
            matrix.Step(-1f);
            Check(matrix.Done, "The whole matrix computes", matrix.Total + " cells");
            Info("CSV: " + matrix.SaveCsv("bvr_autotest.csv"));
            for (int d = 0; d < BenchmarkDef.defenses.Count; d++)
            {
                Info("[" + (char)('A' + d) + "] " + BenchmarkDef.defenses[d].label.Replace("\r", "").Replace("\n", " "));
            }
            for (int t = 0; t < BenchmarkDef.threats.Count; t++)
            {
                string row = BenchmarkDef.threats[t].defName.Replace("DMSE_MissileBody_", "").PadRight(18);
                for (int d = 0; d < BenchmarkDef.defenses.Count; d++)
                {
                    BVRBenchmarkCell cell = matrix.cells[t, d];
                    row += ((char)('A' + d) + ":" + (cell.result.LeakRate * 100f).ToString("0") + "%/" + cell.capacity).PadRight(11);
                }
                Info(row);
            }
            // 調整 → 還原。
            List<BVRTunable> fields = BVRBenchmarkTuning.For(BenchmarkDef.defenses[2], BenchmarkDef.threats[4]);
            BVRTunable hit = fields.First(f => f.field.Name == "maxHitChance");
            float before = BVRBenchmarkSim.Run(BVRDefenseModel.Build(BenchmarkDef.defenses[2]), BVRThreatModel.Build(BenchmarkDef.threats[4]), BVRBenchmarkScenario.Default).LeakRate;
            hit.Value = 0.4f;
            float after = BVRBenchmarkSim.Run(BVRDefenseModel.Build(BenchmarkDef.defenses[2]), BVRThreatModel.Build(BenchmarkDef.threats[4]), BVRBenchmarkScenario.Default).LeakRate;
            Check(after > before, "Halving the hit chance raises the leak rate", before.ToStringPercent() + " -> " + after.ToStringPercent());
            Check(BVRBenchmarkTuning.Export().Contains("<maxHitChance>0.4</maxHitChance>"), "Changed values export as XML", BVRBenchmarkTuning.Export().Replace("\r", "").Replace("\n", " "));
            BVRBenchmarkTuning.ResetAll();
            Check(!BVRBenchmarkTuning.Changed.Any(), "Reset restores every value", BVRTunable.Format(hit.Value));
            UiOpenWindow(new Dialog_BVRBenchmark(BenchmarkDef));
            waitFrames = 240;
        }
    }
}

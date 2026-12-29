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
using Verse.AI;
using Verse.AI.Group;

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
                case 11: EngagementRangeChecks(); break;
                case 12: ManualAimChecks(); break;
                case 13: ManualAimPodChecks(1); break;
                case 14: ManualAimPodChecks(2); break;
                case 15: AirDefenseReport(); break;
                case 16: UiShot("bvr_benchmark_result"); break;
                case 17: BenchmarkWindow.SetTab(true); waitFrames = 30; break;
                case 18: UiShot("bvr_benchmark_tuning"); break;
                default: Finish(); break;
            }
        }

        /// <summary>只跑空投艙的人工瞄準檢查（-Only podaim），不跑耗時的量化矩陣。</summary>
        private static void PodAimStep(int n)
        {
            switch (n)
            {
                case 0: AirDefenseSetup(); break;
                case 1: ManualAimPodChecks(1); break;
                case 2: ManualAimPodChecks(2); break;
                default: AirCombatEvents.Raised -= OnAirCombat; Finish(); break;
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
            var harmony = new HarmonyLib.Harmony("dmse.autotest.airdefense");
            // 說書人的突襲會拆掉、偷走陣地的雷達：測試期間不產生隨機事件。
            var skip = new HarmonyLib.HarmonyMethod(typeof(AutoTest), nameof(SkipOriginal));
            harmony.Patch(HarmonyLib.AccessTools.Method(typeof(Storyteller), nameof(Storyteller.StorytellerTick)), prefix: skip);
            harmony.Patch(HarmonyLib.AccessTools.Method(typeof(IncidentQueue), nameof(IncidentQueue.IncidentQueueTick)), prefix: skip);
            harmony.Patch(HarmonyLib.AccessTools.Method(typeof(Building), nameof(Building.DeSpawn)),
                prefix: new HarmonyLib.HarmonyMethod(typeof(AutoTest), nameof(WatchBattery)));
        }

        private static bool SkipOriginal() => false;

        /// <summary>陣地的建築在測試途中被移出地圖時，記下是誰移除的（隨機事件會讓後面的檢查全部失敗）。</summary>
        private static void WatchBattery(Building __instance)
        {
            if (!adBattery.Contains(__instance)) { return; }
            string stack = new System.Diagnostics.StackTrace(1, false).ToString();
            if (stack.Contains("BuildBattery") || stack.Contains("AutoTest.Bg") || stack.Contains("CompactRadar")) { return; }
            Pawn by = __instance.Map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.CurJob != null && p.CurJob.AnyTargetIs(__instance));
            string who = by == null ? "nobody" : by.KindLabel + " of " + (by.Faction?.Name ?? "no faction") + ", job " + by.CurJob.def.defName + " from " + by.CurJob.jobGiver?.GetType().Name + "/" + by.CurJob.workGiverDef?.defName + ", mental " + by.MentalStateDef?.defName + ", lord " + by.GetLord()?.LordJob?.GetType().Name;
            Info("REMOVED " + __instance.def.defName + " at " + __instance.Position + " hp " + __instance.HitPoints + " by " + who + ": " + stack.Replace("\r", "").Replace("\n", " < "));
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
                if (b.GetComp<CompBuiltInBattery>() is CompBuiltInBattery cell) { cell.Stored = cell.Props.capacity; }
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

        private sealed class LayerShot { public string missile; public float tiles; }

        /// <summary>清空發射架再裝入指定的彈（每座各一組），不看正常補彈。</summary>
        private static void LoadLaunchers(params string[] missiles)
        {
            foreach (Building b in adBattery)
            {
                if (!(b.GetComp<CompMissileLauncher_Interceptor>() is CompMissileLauncher_Interceptor launcher)) { continue; }
                LauncherCooldown.SetValue(launcher, 0);
                ThingOwner held = b.GetComp<CompMissileRackStorage>()?.HeldContainer ?? (b as IThingHolder)?.GetDirectlyHeldThings();
                held.ClearAndDestroyContents();
                foreach (string name in missiles) { held.TryAdd(ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(name)), false); }
            }
        }

        private static int Loaded(string name)
        {
            int count = 0;
            foreach (Building b in adBattery)
            {
                ThingOwner held = b.GetComp<CompMissileRackStorage>()?.HeldContainer ?? (b as IThingHolder)?.GetDirectlyHeldThings();
                if (held == null || b.GetComp<CompMissileLauncher_Interceptor>() == null) { continue; }
                count += held.Where(t => t.def.defName == name).Sum(t => t.stackCount);
            }
            return count;
        }

        /// <summary>打一枚導彈，攔截彈一律設成不命中，記下每一發用了哪種彈、會合點離陣地幾格。</summary>
        private static List<LayerShot> FlyThrough(PlanetTile source, MissileBodyDef threat, string[] load, out bool sawRangeDenied)
        {
            LoadLaunchers(load);
            Dictionary<string, int> before = load.Distinct().ToDictionary(n => n, Loaded);
            var shots = new List<LayerShot>();
            var seen = new HashSet<int>();
            sawRangeDenied = false;
            WorldObject missile = IncomingMissileUtility.Launch(source, uavMap.Tile, MissileConfig.NewWithDefaults(threat), adEnemy, target: uavMap.Parent);
            Vector3 home = MissileWorldUtility.TileCenter(uavMap.Tile);
            for (int tick = 0; tick < 60000 && !missile.Destroyed; tick++)
            {
                ManBattery();
                Find.TickManager.DoSingleTick();
                if (missile is IAirDefenseTrack track && track.State.rangeDenied) { sawRangeDenied = true; }
                foreach (WorldObject_Interceptor shot in Find.WorldObjects.AllWorldObjects.OfType<WorldObject_Interceptor>().ToList())
                {
                    if (shot.launchNode != uavMap.Parent || !seen.Add(shot.ID)) { continue; }
                    shot.hitChance = 0f;
                    string used = before.Keys.FirstOrDefault(n => Loaded(n) < before[n]);
                    if (used != null) { before[used] = Loaded(used); }
                    shots.Add(new LayerShot { missile = used, tiles = MissileWorldUtility.SurfaceTilesBetween(home, shot.end) });
                }
            }
            foreach (Thing thing in uavMap.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).Where(t => t is IIncomingMissile).ToList()) { thing.Destroy(); }
            uavMap.GetComponent<MapComponent_AirDefense>().Waves.Clear();
            Info(string.Join("+", load.Distinct()).Replace("DMSE_Missile_", "") + ": " + (shots.Count == 0 ? "no shots"
                : string.Join(", ", shots.Select(s => (s.missile ?? "?").Replace("DMSE_Missile_", "") + " @ " + s.tiles.ToString("0.0")))));
            if (shots.Count < load.Length)
            {
                // 偶發停擺時查原因：故障、斷電、沒人操作或地圖狀態（日焰等）。
                Info("  devices: " + string.Join(", ", adBattery.Select(b => b.def.defName + " ready " + CompAirDefenseDevice.IsReady(b)
                    + " broken " + (b.GetComp<CompBreakdownable>()?.BrokenDown == true) + " power " + (b.GetComp<CompPowerTrader>()?.PowerOn.ToString() ?? "-") + " switch " + (b.GetComp<CompFlickable>()?.SwitchIsOn.ToString() ?? "-") + " step " + (b.GetComp<CompPowerThrottle>()?.Step.ToString() ?? "-")
                    + " stun " + (b.GetComp<CompStunnable>()?.StunHandler?.StunTicksLeft.ToString() ?? "-") + " spawned " + b.Spawned + " hp " + b.HitPoints + "/" + b.MaxHitPoints)));
                Info("  conditions: " + string.Join(", ", uavMap.gameConditionManager.ActiveConditions.Select(c => c.def.defName)));
            }
            return shots;
        }

        /// <summary>接戰距離：短程彈等目標進入範圍，長程彈先打，混裝時依距離選彈。</summary>
        private static void EngagementRangeChecks()
        {
            Section("Engagement range and layered defense");
            BuildBattery(BenchmarkDef.defenses[2]);
            ResetBattery(BenchmarkDef.defenses[2]);
            MissileBodyDef threat = DefDatabase<MissileBodyDef>.GetNamed("DMSE_MissileBody_Light");
            MissileBodyDef outer = DefDatabase<MissileBodyDef>.GetNamed("DMSE_MissileBody_Sparrow");
            PlanetTile source = FarTile(uavMap.Tile, 14f);
            const string sparrow = "DMSE_Missile_Sparrow", grison = "DMSE_Missile_Grison";
            List<LayerShot> far = FlyThrough(source, threat, new[] { sparrow, sparrow }, out _);
            List<LayerShot> near = FlyThrough(source, threat, new[] { grison, grison }, out bool denied);
            List<LayerShot> mixed = FlyThrough(source, threat, new[] { grison, sparrow }, out _);
            Check(far.Count > 0 && far.All(s => s.tiles >= outer.minEngageTiles - 0.05f && s.tiles <= outer.maxEngageTiles + 0.05f), "The long-range interceptor stays inside its band");
            Check(near.Count > 0 && near.All(s => s.tiles <= threat.maxEngageTiles + 0.05f), "The short-range interceptor stays inside its band");
            Check(near.Count > 0 && near[0].tiles > threat.maxEngageTiles - 1f, "It fires as soon as the target enters the band", near.Count > 0 ? near[0].tiles.ToString("0.00") + " tiles" : "no shot");
            Check(denied, "The track shows 'outside engagement range' before that");
            Check(far.Count > 0 && near.Count > 0 && far[0].tiles > near[0].tiles + 1f, "The long-range interceptor meets the target farther out");
            Check(mixed.Count > 1 && mixed[0].missile == sparrow && mixed.Any(s => s.missile == grison), "A mixed load fires the long-range missile first, then the short-range one");
            Check(mixed.Where(s => s.tiles > threat.maxEngageTiles + 0.05f).All(s => s.missile == sparrow), "Beyond the short range only the long-range missile is used");
        }

        /// <summary>人工瞄準的四聯裝發射架打世界層導彈：由真的操作工作操作，砲頭對準並追蹤滿時間才射，沒裝滿也不離崗。</summary>
        private static void ManualAimChecks()
        {
            Section("Manually aimed launcher against world-layer missiles");
            ThingDef def = DefDatabase<ThingDef>.GetNamed("DMSE_Building_RotaryMissileLauncher");
            BVRBenchmarkDefense setup = new BVRBenchmarkDefense { buildings = new List<ThingDefCountClass>
            {
                new ThingDefCountClass(DefDatabase<ThingDef>.GetNamed("DMSE_SearchRadar"), 1),
                new ThingDefCountClass(DefDatabase<ThingDef>.GetNamed("DMSE_FireControlRadar"), 1),
                new ThingDefCountClass(def, 1),
                new ThingDefCountClass(DefDatabase<ThingDef>.GetNamed("DMSE_MissileRack"), 1),
            } };
            BuildBattery(setup);
            Building building = adBattery.First(b => b.def == def);
            CompMissileLauncher_Interceptor launcher = building.GetComp<CompMissileLauncher_Interceptor>();
            ITurretFacing turret = TurretFacing.For(building);
            int aim = MissileLauncherExtension.AimTicksOf(building);
            CompMannable post = building.GetComp<CompMannable>();
            Pawn gunner = adCrew[post];
            const string grison = "DMSE_Missile_Grison";
            ThingOwner held = ((IThingHolder)building).GetDirectlyHeldThings();
            ThingOwner spare = ((IThingHolder)adBattery.Last()).GetDirectlyHeldThings();
            void Man()
            {
                gunner.jobs.StopAll();
                gunner.Position = building.InteractionCell;
                gunner.jobs.StartJob(JobMaker.MakeJob(FFF_MissileDefOf.FFF_ManMissileLauncher, building));
            }

            // 沒裝滿、沒有備彈：仍要能操作。
            held.ClearAndDestroyContents();
            spare.ClearAndDestroyContents();
            for (int i = 0; i < 3; i++) { held.TryAdd(ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(grison)), false); }
            Man();
            TickFor(120);
            Check(post.MannedNow, "A partly loaded launcher without spare missiles is still manned");

            // 有備彈：接戰期間不離崗，打完威脅才補彈。
            MissileBodyDef threat = DefDatabase<MissileBodyDef>.GetNamed("DMSE_MissileBody_Light");
            WorldObject missile = IncomingMissileUtility.Launch(FarTile(uavMap.Tile, 14f), uavMap.Tile, MissileConfig.NewWithDefaults(threat), adEnemy, target: uavMap.Parent);
            for (int i = 0; i < 60; i++) { Find.TickManager.DoSingleTick(); }
            for (int i = 0; i < 4; i++) { spare.TryAdd(ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(grison)), false); }
            var seen = new HashSet<int>();
            var off = new List<float>();
            var aimed = new List<int>();
            int tracking = 0, unmanned = 0, shotCount = 0;
            for (int tick = 0; tick < 60000 && !missile.Destroyed; tick++)
            {
                tracking = launcher.AimingTicksLeft(Find.TickManager.TicksGame) > 0 ? tracking + 1 : tracking;
                float facing = turret.CurRotation;
                Find.TickManager.DoSingleTick();
                if (held.Count > 0 && missile is IAirDefenseTrack t && t.State.FactionSees(Faction.OfPlayer, Find.TickManager.TicksGame - 30) && !post.MannedNow) { unmanned++; }
                foreach (WorldObject_Interceptor shot in Find.WorldObjects.AllWorldObjects.OfType<WorldObject_Interceptor>().ToList())
                {
                    if (shot.launchNode != uavMap.Parent || !seen.Add(shot.ID)) { continue; }
                    shot.hitChance = 0f;
                    shotCount++;
                    float? bearing = MissileProjectileMaker.WorldInterceptBearing(uavMap.Tile, shot.end);
                    off.Add(bearing.HasValue ? Mathf.Abs(Mathf.DeltaAngle(facing, bearing.Value)) : 0f);
                    aimed.Add(tracking);
                    tracking = 0;
                }
            }
            Info("Shots " + shotCount + ", aim ticks " + string.Join(", ", aimed) + ", off by " + string.Join(", ", off.Select(o => o.ToString("0.0"))) + " deg, unmanned ticks " + unmanned);
            Check(shotCount >= 2, "It keeps engaging the world-layer missile with the rounds it has", shotCount + " shots");
            Check(aimed.Count > 0 && aimed.All(a => a >= aim - 20), "Every shot waits for the aiming time", aim + " ticks");
            Check(off.Count > 0 && off.All(o => o <= 5f), "The launcher points toward the meeting point when it fires");
            Check(unmanned == 0, "The operator stays at the post while the threat is inbound");
            foreach (Thing thing in uavMap.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).Where(t => t is IIncomingMissile).ToList()) { thing.Destroy(); }
            uavMap.GetComponent<MapComponent_AirDefense>().Waves.Clear();
            int left = held.Count;
            for (int i = 0; i < 6000 && held.Count <= left; i++) { Find.TickManager.DoSingleTick(); }
            Check(held.Count > left, "Once the threat is gone, the operator reloads", left + " -> " + held.Count);
        }

        /// <summary>
        /// 多個空投艙同時被鎖定（地圖層）：人工瞄準的發射架要逐一瞄準、逐一發射，不能讓目標輪流重置瞄準計時；
        /// 有兩座時各瞄各的。
        /// </summary>
        private static void ManualAimPodChecks(int launcherCount)
        {
            Section("Manually aimed launcher against several drop pods, launchers: " + launcherCount);
            ThingDef def = DefDatabase<ThingDef>.GetNamed("DMSE_Building_RotaryMissileLauncher");
            BuildBattery(new BVRBenchmarkDefense { buildings = new List<ThingDefCountClass>
            {
                new ThingDefCountClass(DefDatabase<ThingDef>.GetNamed("DMSE_SearchRadar"), 1),
                new ThingDefCountClass(DefDatabase<ThingDef>.GetNamed("DMSE_FireControlRadar"), 1),
                new ThingDefCountClass(def, launcherCount),
            } });
            List<Building> racks = adBattery.Where(b => b.def == def).ToList();
            int aim = MissileLauncherExtension.AimTicksOf(racks[0]);
            void Refill(Building rack)
            {
                ThingOwner held = ((IThingHolder)rack).GetDirectlyHeldThings();
                held.ClearAndDestroyContents();
                for (int i = 0; i < 4; i++) { held.TryAdd(ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("DMSE_Missile_Grison")), false); }
            }
            racks.ForEach(Refill);

            MapComponent_AirDefense manager = uavMap.GetComponent<MapComponent_AirDefense>();
            manager.Waves.Clear();
            for (int i = 0; i < 8; i++)
            {
                Pawn raider = PawnGenerator.GeneratePawn(new PawnGenerationRequest(adEnemy.RandomPawnKind(), adEnemy, forceGenerateNewPawn: true));
                ActiveTransporterInfo info = new ActiveTransporterInfo();
                info.innerContainer.TryAdd(raider);
                DropPodUtility.MakeDropPodAt(uavMap.Center + new IntVec3(-14 + i * 4, 0, 26), uavMap, info);
            }
            Check(manager.Waves.Sum(w => w.targets.Count) == 8, "The search radar picks up every drop pod", manager.Waves.Sum(w => w.targets.Count) + " targets");
            // 固定攔截窗口，不受雷達預警與合併縮短影響。
            int start = Find.TickManager.TicksGame;
            foreach (AirDefenseWave wave in manager.Waves) { wave.tickToImpact = start + 2500; }

            var shots = new List<(int tick, Thing rack, Thing pod)>();
            int maxLocked = 0;
            void OnShot(AirCombatEvent e)
            {
                if (e.Kind == AirCombatEventKind.InterceptorLaunched && e.Layer == AirCombatLayer.Map && e.Site == uavMap.Parent)
                {
                    shots.Add((Find.TickManager.TicksGame - start, e.Effector, e.TargetThing));
                }
            }
            AirCombatEvents.Raised += OnShot;
            for (int tick = 0; tick < 2000 && manager.Waves.Count > 0; tick++)
            {
                ManBattery();
                Find.TickManager.DoSingleTick();
                maxLocked = Mathf.Max(maxLocked, manager.Waves.Sum(w => w.targets.Count(t => t.lockUntil >= 0)));
                // 射空就補滿：只看瞄準與分配，不看操作員補彈。
                foreach (Building rack in racks) { if (((IThingHolder)rack).GetDirectlyHeldThings().Count == 0) { Refill(rack); } }
            }
            AirCombatEvents.Raised -= OnShot;
            manager.Waves.Clear();

            Info("Locked at once: " + maxLocked + "; shots at ticks " + string.Join(", ", shots.Select(s => s.tick + " (rack " + racks.IndexOf(s.rack as Building) + ")")));
            Check(maxLocked >= 2, "Several drop pods are locked at the same time", maxLocked + " locked");
            Check(shots.Count >= 3 * launcherCount, "The launcher keeps firing while several drop pods are locked", shots.Count + " salvos");
            Check(shots.Select(s => s.pod).Distinct().Count() >= 2, "It moves on to another drop pod after a salvo");
            foreach (Building rack in racks)
            {
                List<int> ticks = shots.Where(s => s.rack == rack).Select(s => s.tick).ToList();
                Check(ticks.Count > 0, "Launcher " + racks.IndexOf(rack) + " takes part", ticks.Count + " salvos");
                Check(ticks.Zip(ticks.Skip(1), (a, b) => b - a).All(gap => gap >= aim), "Every salvo of launcher " + racks.IndexOf(rack) + " waits for the aiming time", aim + " ticks");
            }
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

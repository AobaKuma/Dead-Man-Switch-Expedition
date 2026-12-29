using DMSE;
using Fortified;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;
using GuideStep = Fortified.AirDefenseStep;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 內容提醒與防空教學（-Only bvrguide）：確認視窗、補信、站點事件緩衝期、六步判定、面板截圖、命中檢討、存檔，
    /// 以及建議配置對舊式陣地齊射的突防率。見 docs/BVR內容鎖與防空教學_設計規劃.md。
    /// BVR notice and air defense guide: confirmation, letters, grace period, six steps, panel, hit review, save, suggested kit.
    /// </summary>
    public static partial class AutoTest
    {
        private const string GuideSaveName = "DMSE_AutoTest_BVRGuide";
        private static ResearchProjectDef bgEntry, bgNetwork, bgBallistics;
        private static int bgLetters;

        private static GameComponent_AirDefenseGuide BgGuide => GameComponent_AirDefenseGuide.Current;
        private static string BgLetterLabel => "DMSE.BVRIntro.Letter.Label".Translate();
        private static List<Letter> BgNotices => Find.LetterStack.LettersListForReading.Where(l => l.Label.ToString() == BgLetterLabel).ToList();
        private static Dialog_MessageBox BgDialog => Find.WindowStack.Windows.OfType<Dialog_MessageBox>().FirstOrDefault();
        private static MainTabWindow_Research BgTab => (MainTabWindow_Research)MainButtonDefOf.Research.TabWindow;

        private static void BVRGuideStep(int n)
        {
            switch (n)
            {
                case 0: AirDefenseSetup(); BgIncidents(); break;
                case 1: BgOpenResearch(); break;
                case 2: UiShot("bvr_banner"); break;
                case 3: BgConfirm(); break;
                case 4: UiShot("bvr_confirm"); break;
                case 5: BgAccept(); break;
                case 6: BgStartedOnly(); break;
                case 7: BgStartedLetter(); break;
                case 8: BgChainLetter(); break;
                case 9: BgSteps(); break;
                case 10: UiShot("bvr_guide_start"); break;
                case 11: BgAlertShown(); break;
                case 12: UiShot("bvr_guide_alert"); break;
                case 13: BgBuildUp(); break;
                case 14: UiShot("bvr_guide_done"); break;
                case 15: BgHitReview(); break;
                case 16: BgKit(); break;
                case 17: BgSave(); break;
                case 18: BgReloaded(); break;
                default: Finish(); break;
            }
        }

        private static void BgCloseDialogs()
        {
            foreach (Window w in Find.WindowStack.Windows.Where(w => w.layer == WindowLayer.Dialog || w is LudeonTK.EditWindow_Log).ToList()) { w.Close(false); }
        }

        private static void BgForget()
        {
            Find.ResearchManager.ResetAllProgress();
            Traverse guide = Traverse.Create(BgGuide);
            guide.Field("acknowledged").GetValue<List<ResearchProjectDef>>().Clear();
            guide.Field("finishedTicks").GetValue<Dictionary<ResearchProjectDef, int>>().Clear();
            guide.Field("pendingNotices").GetValue<List<ResearchProjectDef>>().Clear();
            guide.Field("completed").SetValue(false);
        }

        private static void BgIncidents()
        {
            Section("BVR notice: enemy sites and grace period");
            Check(BgGuide != null, "The guide component exists");
            bgEntry = DefDatabase<ResearchProjectDef>.GetNamed("DMSE_RadarBasis");
            bgNetwork = DefDatabase<ResearchProjectDef>.GetNamed("DMSE_RadarNetwork");
            bgBallistics = DefDatabase<ResearchProjectDef>.GetNamed("DMSE_Ballistics");
            Info("Scenario start: entry finished " + bgEntry.IsFinished + ", notices " + BgNotices.Count);
            BgForget();
            Check(AirDefenseGuideDef.Active == null && !AlertActive(), "No guide before the entry research");

            foreach (IncidentDef def in DefDatabase<IncidentDef>.AllDefsListForReading.Where(d => d.HasModExtension<FieldLaunchSiteIncidentExtension>()))
            {
                Check(def.GetModExtension<FieldLaunchSiteIncidentExtension>().requiredResearch != null && !BgCanFire(def), def.defName + " cannot fire without research");
            }
            IncidentDef early = DefDatabase<IncidentDef>.GetNamed("DMSE_EarlyLaunchSiteDeployed");
            Find.ResearchManager.FinishProject(bgEntry);
            Check(GameComponent_AirDefenseGuide.DaysSinceFinished(bgEntry) < 0.01f && !BgCanFire(early), "The crude position stays away right after the research");
            var ticks = Traverse.Create(BgGuide).Field("finishedTicks").GetValue<Dictionary<ResearchProjectDef, int>>();
            ticks[bgEntry] = Find.TickManager.TicksGame - 14 * GenDate.TicksPerDay;
            Check(!BgCanFire(early), "Still blocked after 14 days");
            ticks[bgEntry] = Find.TickManager.TicksGame - 16 * GenDate.TicksPerDay;
            Check(BgCanFire(early), "It can appear after 15 days");
            ticks.Clear();
            Check(BgCanFire(early), "Starting technology has no grace period");
            foreach (IncidentDef def in DefDatabase<IncidentDef>.AllDefsListForReading.Where(d => d.HasModExtension<FieldLaunchSiteIncidentExtension>()))
            {
                Find.ResearchManager.FinishProject(def.GetModExtension<FieldLaunchSiteIncidentExtension>().requiredResearch);
                ticks.Clear();
                Info(def.defName + " with its research: " + BgCanFire(def));
            }
            BgForget();

            RecipeDef recipe = AirDefenseGuideDef.RecipeFor(DefDatabase<ThingDef>.GetNamed("DMSE_Missile_Rheintochter"));
            Check(recipe.AllRecipeUsers.Any(u => u.defName == "TableMachining") && recipe.AllRecipeUsers.Any(u => u.defName == "DMS_TableMachinePrinter"), "Both benches make the first interceptor");
            Check(AirDefenseGuideDef.BenchFor(recipe)?.defName == "TableMachining", "The guide points at the cheaper bench", AirDefenseGuideDef.BenchFor(recipe)?.defName);
            ThingDef mirror = DefDatabase<ThingDef>.GetNamed("DMSE_AcousticEarlyWarningRadar");
            Check(mirror.costStuffCount == 1250 && mirror.CostList.All(c => c.thingDef.defName != "BlocksGranite"), "The acoustic mirror takes any stone");
        }

        /// <summary>直接呼叫事件自己的判定：<c>CanFireNow</c> 會快取同一 tick 的結果。</summary>
        private static bool BgCanFire(IncidentDef def)
            => (bool)AccessTools.Method(def.Worker.GetType(), "CanFireNowSub").Invoke(def.Worker, new object[] { new IncidentParms { target = uavMap, points = 2000f } });

        private static bool AlertActive()
        {
            Current.Game.CurrentMap = uavMap;
            return new Alert_AirDefenseGuide().GetReport().active;
        }

        private static void BgOpenResearch()
        {
            Section("BVR notice: research tab");
            BgCloseDialogs();
            bgLetters = BgNotices.Count;
            foreach (ResearchProjectDef p in bgEntry.prerequisites) { Find.ResearchManager.FinishProject(p); }
            Find.MainTabsRoot.SetCurrentTab(MainButtonDefOf.Research);
            BgTab.Select(bgEntry);
            waitFrames = 60;
        }

        private static void BgAttempt(ResearchProjectDef project) => AccessTools.Method(typeof(MainTabWindow_Research), "AttemptBeginResearch").Invoke(BgTab, new object[] { project });

        private static void BgConfirm()
        {
            BgAttempt(bgEntry);
            Check(BgDialog != null && !Find.ResearchManager.IsCurrentProject(bgEntry), "Starting the entry project asks first");
            BgDialog?.buttonBAction?.Invoke();
            BgCloseDialogs();
            Check(!BgGuide.Acknowledged(bgEntry), "Declining is not remembered");
            BgAttempt(bgEntry);
            Check(BgDialog != null, "It asks again next time");
            waitFrames = 60;
        }

        private static void BgAccept()
        {
            BgDialog?.buttonAAction?.Invoke();
            BgCloseDialogs();
            Check(BgGuide.Acknowledged(bgEntry) && Find.ResearchManager.IsCurrentProject(bgEntry), "Accepting starts the project");
            Find.ResearchManager.SetCurrentProject(DefDatabase<ResearchProjectDef>.AllDefsListForReading.First(p => p.CanStartNow && ResearchNoticeExtension.Of(p) == null));
            BgAttempt(bgEntry);
            Check(BgDialog == null && Find.ResearchManager.IsCurrentProject(bgEntry), "It does not ask twice");
            BgAttempt(DefDatabase<ResearchProjectDef>.GetNamed("DMSE_LoiteringMunitions"));
            Check(BgDialog == null, "An ordinary BVR project does not ask");
            waitFrames = 10;
        }

        private static void BgStartedOnly()
        {
            Check(BgNotices.Count == bgLetters, "No letter when the window was used", BgNotices.Count + " vs " + bgLetters);
            Find.ResearchManager.SetCurrentProject(bgNetwork);
            waitFrames = 10;
        }

        private static void BgStartedLetter()
        {
            List<Letter> letters = BgNotices;
            Check(letters.Count == bgLetters + 1, "Starting from elsewhere sends a letter", letters.Count + " vs " + bgLetters);
            string text = (letters.LastOrDefault() as ChoiceLetter)?.Text.ToString() ?? "";
            Check(text.Contains(bgNetwork.LabelCap.ToString()) && text.Contains("DMSE.BVRIntro.Letter.Started".Translate().ToString()), "The letter says it can still be changed", text.Replace("\n", " | "));
            BgForget();
            bgLetters = letters.Count;
            Find.ResearchManager.FinishProject(bgBallistics);
            waitFrames = 10;
        }

        private static void BgChainLetter()
        {
            Check(bgEntry.IsFinished, "Finishing a late project finishes the entry project too");
            Check(BgNotices.Count == bgLetters + 1, "Projects finished together share one letter", (BgNotices.Count - bgLetters).ToString());
            string text = (BgNotices.LastOrDefault() as ChoiceLetter)?.Text.ToString() ?? "";
            Check(text.Contains(bgEntry.LabelCap.ToString()) && text.Contains(bgBallistics.LabelCap.ToString()) && !text.Contains("DMSE.BVRIntro.Letter.Started".Translate().ToString()), "It lists them and does not offer a way back", text.Replace("\n", " | "));
            Find.MainTabsRoot.EscapeCurrentTab(false);
            BgCloseDialogs();
        }

        // ---------------------------------------------------------------- 六步

        private static AirDefenseStepState BgState(GuideStep step) => AirDefenseReadiness.Evaluate(uavMap).steps.First(s => s.step == step);

        private static void BgExpect(GuideStep step, bool done, string what)
        {
            AirDefenseStepState s = BgState(step);
            Check(s.done == done, what, s.detail + (s.actionLabel == null ? "" : " / " + s.actionLabel));
        }

        private static void BgSteps()
        {
            Section("Air defense guide: empty base");
            BgForget();
            Find.ResearchManager.FinishProject(bgEntry);
            Check(AlertActive(), "The alert shows after the entry research", new Alert_AirDefenseGuide().GetLabel());
            AirDefenseReadiness state = AirDefenseReadiness.Evaluate(uavMap);
            Check(state.steps.Count == 6 && state.DoneCount == 0, "Six steps, none done", state.DoneCount + "/" + state.steps.Count);
            foreach (AirDefenseStepState s in state.steps) { Info(s.Label + ": " + s.detail + " / " + s.actionLabel); }
            Check(state.steps.Where(s => s.step != GuideStep.Crew).All(s => s.action != null), "Every step offers something to do");
            Check(new Alert_AirDefenseGuide().GetExplanation().ToString().Length > 0, "The alert explains itself");
            BgCloseDialogs();
            Dialog_AirDefenseGuide.Open(uavMap);
            Messages.Clear();
            waitFrames = 60;
        }

        /// <summary>右側提示與面板底部的建議清單。原版前 600 ticks 不顯示提示。</summary>
        private static void BgAlertShown()
        {
            BgCloseDialogs();
            Find.LetterStack.LettersListForReading.ToList().ForEach(l => Find.LetterStack.RemoveLetter(l));
            TickFor(700);
            Check(Traverse.Create(Find.Alerts).Field("AllAlerts").GetValue<List<Alert>>().Any(a => a is Alert_AirDefenseGuide), "The game created the alert");
            // 直接捲到面板底部，看建議清單。
            Dialog_AirDefenseGuide.Open(uavMap);
            Traverse.Create(Find.WindowStack.Windows.OfType<Dialog_AirDefenseGuide>().First()).Field("scroll").SetValue(new Vector2(0f, 5000f));
            waitFrames = 600;
        }

        private static Building BgPlace(string def, int x, int z)
        {
            var b = (Building)GenSpawn.Spawn(MakeBuilding(DefDatabase<ThingDef>.GetNamed(def)), uavMap.Center + new IntVec3(x, 0, z), uavMap, Rot4.North);
            adBattery.Add(b);
            return b;
        }

        private static void BgBuildUp()
        {
            Section("Air defense guide: building it up");
            BgCloseDialogs();
            foreach (ResearchProjectDef p in new[] { "GasOperation", "DMSE_LoiteringMunitions" }.Select(n => DefDatabase<ResearchProjectDef>.GetNamed(n))) { Find.ResearchManager.FinishProject(p); }
            AirDefenseStepState terminal = BgState(GuideStep.Terminal);
            terminal.action();
            Check((Find.DesignatorManager.SelectedDesignator as Designator_Build)?.PlacingDef.defName == "DMSE_Turret_LegacyFlak", "The build button picks the flak gun", terminal.actionLabel);
            Find.DesignatorManager.Deselect();

            Building flak = BgPlace("DMSE_Turret_LegacyFlak", -20, -15);
            flak.GetComp<CompRefuelable>().ConsumeFuel(flak.GetComp<CompRefuelable>().Fuel);
            BgExpect(GuideStep.Terminal, false, "An empty flak gun does not count");
            CompRefuelable fuel = flak.GetComp<CompRefuelable>();
            fuel.Refuel(fuel.Props.fuelCapacity);
            BgExpect(GuideStep.Terminal, true, "A loaded flak gun counts without a crew");
            BgPlace("DMSE_AcousticEarlyWarningRadar", -5, -15);
            BgExpect(GuideStep.Warning, true, "The acoustic mirror counts");
            Building control = BgPlace("DMSE_EarlyFireControlRadar", 10, -15);
            TickFor(5);
            BgExpect(GuideStep.FireControl, false, "An unpowered fire control radar does not count");
            control.GetComp<CompPowerTrader>().PowerOn = true;
            BgExpect(GuideStep.FireControl, true, "A powered one counts without an operator");

            BgExpect(GuideStep.Interceptor, false, "No interceptor yet");
            Building launcher = BgPlace("DMSE_Building_LoiteringLauncher", -10, 5);
            BgExpect(GuideStep.Launcher, false, "An empty launcher does not count");
            BgGuide.CheckMap(uavMap);
            Check(!BgGuide.Completed, "The guide goes on while something is missing");
            ThingDef missile = DefDatabase<ThingDef>.GetNamed("DMSE_Missile_Rheintochter");
            Thing loose = GenSpawn.Spawn(ThingMaker.MakeThing(missile), uavMap.Center + new IntVec3(15, 0, 10), uavMap);
            BgExpect(GuideStep.Interceptor, true, "A missile on the ground counts");
            loose.Destroy();
            ThingOwner held = launcher.GetComp<CompMissileRackStorage>()?.HeldContainer ?? (launcher as IThingHolder)?.GetDirectlyHeldThings();
            held.TryAdd(ThingMaker.MakeThing(missile));
            BgExpect(GuideStep.Interceptor, true, "A missile in a launcher counts");
            BgExpect(GuideStep.Launcher, true, "The loaded launcher counts");
            BgExpect(GuideStep.Crew, false, "The last step waits for crews");

            AirDefenseReadiness state = AirDefenseReadiness.Evaluate(uavMap);
            Check(state.posts.Count == 2 && state.VacantPosts.Count == 2, "Two posts, both vacant", state.VacantPosts.Count + "/" + state.posts.Count);
            Check(state.ChainProblem() != null, "The chain is broken while nobody operates fire control", state.Conclusion().Replace("\n", " | "));
            Check(AirDefenseReadiness.LetterStatus(uavMap) != null, "Site letters get a status line", AirDefenseReadiness.LetterStatus(uavMap));
            Check(launcher.GetGizmos().OfType<Command_Action>().Count(g => g.defaultLabel == "FFF.BVR.Guide.Open".Translate()) == 1
                && control.GetGizmos().OfType<Command_Action>().Count(g => g.defaultLabel == "FFF.BVR.Guide.Open".Translate()) == 1, "Each device has one guide button");

            Current.Game.CurrentMap = uavMap;
            EnsureCrew();
            TickFor(1);
            ManBattery();
            state = AirDefenseReadiness.Evaluate(uavMap);
            Check(state.DoneCount == 6 && state.ChainProblem() == null, "With crews all six steps are done and the chain works", state.Conclusion().Replace("\n", " | "));
            Dialog_AirDefenseGuide.Open(uavMap);
            BgGuide.CheckMap(uavMap);
            Check(BgGuide.Completed && !AlertActive(), "The guide completes and the alert goes away");
            Traverse.Create(typeof(AirDefenseReadiness)).Field("cached").SetValue(null);
            Alert_AirDefenseStatus status = new Alert_AirDefenseStatus();
            Check(status.GetReport().active, "The status alert takes over", status.GetExplanation().ToString().Replace("\n", " | "));
            waitFrames = 60;
        }

        private static void BgHitReview()
        {
            Section("First hit review");
            BgCloseDialogs();
            foreach (Building b in adBattery) { if (!b.Destroyed) { b.Destroy(); } }
            adBattery.Clear();
            Check(!new Alert_AirDefenseStatus().GetReport().active, "No status alert without devices");
            Check(BgLaunchAndLand(), "A missile reached the base");
            string label = "FFF.BVR.HitReview.Label".Translate();
            var letters = Find.LetterStack.LettersListForReading.Where(l => l.Label.ToString() == label).OfType<ChoiceLetter>().ToList();
            Check(letters.Count == 1, "The first hit sends one review", letters.FirstOrDefault()?.Text.ToString().Replace("\n", " | "));
            BgLaunchAndLand();
            Check(Find.LetterStack.LettersListForReading.Count(l => l.Label.ToString() == label) == 1, "Later hits do not");
        }

        private static bool BgLaunchAndLand()
        {
            WorldObject missile = IncomingMissileUtility.Launch(FarTile(uavMap.Tile, 3f), uavMap.Tile,
                MissileConfig.NewWithDefaults(DefDatabase<MissileBodyDef>.GetNamed("DMSE_MissileBody_LegacyLoiter")), adEnemy, target: uavMap.Parent);
            bool seen = false;
            for (int tick = 0; tick < 60000; tick++)
            {
                Find.TickManager.DoSingleTick();
                bool inbound = uavMap.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).Any(t => t is IIncomingMissile);
                seen |= inbound;
                if (missile.Destroyed && !inbound && uavMap.GetComponent<MapComponent_AirDefense>().Waves.Count == 0) { return seen; }
            }
            return false;
        }

        private static void BgKit()
        {
            Section("Suggested kit against the crude position");
            AirDefenseGuideDef guide = DefDatabase<AirDefenseGuideDef>.GetNamed("DMSE_AirDefenseGuide");
            int column = BenchmarkDef.defenses.FindIndex(d => d.buildings != null && d.buildings.Any(b => b.thingDef.defName == "DMSE_Building_LoiteringLauncher"));
            Check(column >= 0 && BenchmarkDef.defenses[column].buildings.All(b => guide.kit.Any(k => k.thingDef == b.thingDef && k.count == b.count)), "The benchmark column matches the kit");
            foreach (int salvo in new[] { 1, 2, 3 })
            {
                foreach (int c in new[] { column, 0, 5 })
                {
                    BVRBenchmarkScenario scenario = BVRBenchmarkScenario.Default;
                    scenario.salvo = salvo;
                    scenario.trials = 2000;
                    BVRBenchmarkResult r = BVRBenchmarkSim.Run(BVRDefenseModel.Build(BenchmarkDef.defenses[c]), BVRThreatModel.Build(DefDatabase<MissileBodyDef>.GetNamed("DMSE_MissileBody_LegacyLoiter")), scenario);
                    Info("salvo " + salvo + ", " + BenchmarkDef.defenses[c].label.Replace("\r", "").Replace("\n", " ") + ": leak " + r.LeakRate.ToStringPercent("0") + ", SAM " + r.SamRate.ToStringPercent("0") + ", CIWS " + r.CiwsRate.ToStringPercent("0"));
                }
            }
            LiveVsSim(column, "DMSE_MissileBody_LegacyLoiter", 3, 60, 30);
        }

        private static void BgSave()
        {
            Section("Guide state: save and load");
            BgGuide.hidden = true;
            BgGuide.Acknowledge(bgEntry);
            GameDataSaveLoader.SaveGame(GuideSaveName);
            uavMap = null;
            GameDataSaveLoader.LoadGame(GuideSaveName);
            waitFrames = 60;
        }

        private static void BgReloaded()
        {
            Check(BgGuide.Acknowledged(bgEntry) && BgGuide.Completed && BgGuide.hidden, "Acknowledged projects and progress survive a reload");
            Check(GameComponent_AirDefenseGuide.DaysSinceFinished(bgEntry) < 60f, "So does the finish time", GameComponent_AirDefenseGuide.DaysSinceFinished(bgEntry).ToString("0.00") + " days");
            // 加入本功能前的存檔：沒有任何記錄。
            BgForget();
            Find.ResearchManager.FinishProject(bgEntry);
            Traverse guide = Traverse.Create(BgGuide);
            guide.Field("pendingNotices").GetValue<List<ResearchProjectDef>>().Clear();
            guide.Field("acknowledged").GetValue<List<ResearchProjectDef>>().Clear();
            guide.Field("initialized").SetValue(false);
            BgGuide.LoadedGame();
            Check(BgGuide.Acknowledged(bgEntry) && !BgGuide.Acknowledged(bgNetwork) && guide.Field("pendingNotices").GetValue<List<ResearchProjectDef>>().Count == 0, "An old save adopts finished projects silently");
        }
    }
}

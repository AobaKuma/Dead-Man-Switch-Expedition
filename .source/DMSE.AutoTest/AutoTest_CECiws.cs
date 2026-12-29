using DMSE;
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
    /// CE 近防砲攔截 FFF 導彈（run_autotest.ps1 -CE -Only ceciws）：只有 KPV 的基地有接戰時間、扣彈、能攔下導彈；
    /// 停火、關總開關、沒人操作、沒子彈、超出射程時不攔；已有 CompTerminalCIWS 的砲塔不重複計算。見 docs/CE整合_導彈與超視距火砲.md §5。
    /// CE point defense turrets against FFF missiles.
    /// </summary>
    public static partial class AutoTest
    {
        private const string CECiwsSave = "DMSE_AutoTest_CECiws";
        private static Building cpGun;
        private static object cpDefault;
        private static readonly List<AirCombatEvent> cpEvents = new List<AirCombatEvent>();

        private static MapComponent_AirDefense CpDefense => uavMap.GetComponent<MapComponent_AirDefense>();
        private static IMapAirEffector CpEffector(Thing t) => t.Map.GetComponent<MapComponent_AirEffectors>().MapEffectors.SingleOrDefault(e => e.Source == t);

        private static void CECiwsStep(int n)
        {
            switch (n)
            {
                case 0: AirDefenseSetup(); CpSetup(); break;
                case 1: CpIntercepts(); break;
                case 2: CpMisses(); break;
                case 3: CpCannotServe(); break;
                case 4: CpRadarWave(); break;
                case 5: CpOthers(); break;
                case 6: CpSave(); break;
                case 7: CpReloaded(); break;
                default: Finish(); break;
            }
        }

        private static void CpSwitch(bool on)
            => Traverse.Create(AccessTools.Field(AccessTools.TypeByName("CombatExtended.Controller"), "settings").GetValue(null)).Field("enableCIWS").SetValue(on);

        private static void CpChance(float chance) => Traverse.Create(cpDefault).Field("interceptChance").SetValue(chance);

        private static void CpFill(Building b)
        {
            object ammo = Traverse.Create(b).Property("CompAmmo").GetValue();
            AccessTools.Method(ammo.GetType(), "ResetAmmoCount").Invoke(ammo, new object[] { null });
        }

        private static void CpSetup()
        {
            Section("CE point defense: setup");
            if (CombatCompat.Active == null) { Check(false, "The CE compatibility layer is active"); Finish(); return; }
            CpSwitch(true);
            cpDefault = AccessTools.Field(AccessTools.TypeByName("FortifiedCE.ModExtension_CEPointDefense"), "Default").GetValue(null);
            Check(Mathf.Approximately(Traverse.Create(cpDefault).Field("interceptChance").GetValue<float>(), 0.1f), "A turret without its own numbers intercepts at 10%");
            AirCombatEvents.Raised += e => { if (e.Effector != null && !e.Pending) { cpEvents.Add(e); } };
            ceErrorsBefore = errors.Count;
            BuildBattery(new BVRBenchmarkDefense { buildings = new List<ThingDefCountClass> { new ThingDefCountClass(DefDatabase<ThingDef>.GetNamed("Turret_KPV"), 1) } });
            cpGun = adBattery[0];
            CpFill(cpGun);
            Check(CpEffector(cpGun) != null, "The KPV joins the terminal defense");
            Check(CombatCompat.Active.LoadedRounds(cpGun) == 50, "Its magazine is full", CombatCompat.Active.LoadedRounds(cpGun).ToString());
        }

        /// <summary>世界層已結算的導彈到達落點；回傳是否被 BVR 收進波次。</summary>
        private static bool CpArrive(IntVec3 cell, Faction attacker, bool worldDone = true)
        {
            MissileBodyDef body = DefDatabase<MissileBodyDef>.GetNamed("DMSE_MissileBody_Light");
            Thing thing = MissileProjectileMaker.SpawnIncoming(body.incomingSkyfaller, cell, uavMap);
            var incoming = (IIncomingMissile)thing;
            incoming.Config = MissileConfig.NewWithDefaults(body);
            incoming.WorldPhaseDone = worldDone;
            incoming.Attacker = attacker;
            bool taken = MissileAirDefenseUtility.TryRegister(thing, cell);
            if (!taken) { thing.Destroy(); }
            return taken;
        }

        /// <summary>跑到波次清空；操作員每 tick 都在崗位上。</summary>
        private static int CpRun(int max = 2500)
        {
            int t = 0;
            for (; t < max && CpDefense.Waves.Count > 0; t++) { ManBattery(); TickFor(1); }
            return t;
        }

        private static void CpReset()
        {
            CpDefense.Waves.Clear();
            cpEvents.Clear();
            EnsureCrew();
            CpFill(cpGun);
            cpGun.HitPoints = cpGun.MaxHitPoints;
            TickFor(1);
            ManBattery();
        }

        private static List<AirCombatEvent> CpResults(Thing gun) => cpEvents.Where(e => e.Kind == AirCombatEventKind.InterceptResolved && e.Effector == gun).ToList();

        private static void CpIntercepts()
        {
            Section("CE point defense: a base with only a KPV");
            CpReset();
            CpChance(1f);
            Check(CpDefense.TerminalWindowTicks(Faction.OfPlayer, 20f) == 0, "It does not cut the midcourse phase of radar waves short");
            Check(CpArrive(uavMap.Center, adEnemy), "The missile is held for the terminal defense");
            int left = CpDefense.Waves.Count == 0 ? 0 : CpDefense.Waves[0].tickToImpact - Find.TickManager.TicksGame;
            Check(left > 300, "There is time to engage", left + " ticks");
            int ticks = CpRun();
            int used = 50 - CombatCompat.Active.LoadedRounds(cpGun);
            Check(CpResults(cpGun).Count == 1 && CpResults(cpGun)[0].Outcome == AirInterceptOutcome.Hit, "One burst brings it down", CpResults(cpGun).Count + " bursts, " + ticks + " ticks");
            Check(used == 15, "The burst used 15 rounds from the CE magazine", used + " rounds");
        }

        private static void CpMisses()
        {
            Section("CE point defense: misses");
            CpReset();
            CpChance(0.000001f);
            CpArrive(uavMap.Center, adEnemy);
            CpRun();
            List<AirCombatEvent> results = CpResults(cpGun);
            Info("Rounds left " + CombatCompat.Active.LoadedRounds(cpGun) + ", reloading " + Traverse.Create(cpGun).Field("isReloading").GetValue());
            Check(results.Count >= 3 && results.All(e => e.Outcome == AirInterceptOutcome.Miss), "It keeps firing until the magazine runs dry", results.Count + " bursts");
            Check(CpDefense.Waves.Count == 0, "The missile it misses lands");

            CpReset();
            CpChance(0.1f);
            CpArrive(uavMap.Center, adEnemy);
            CpRun();
            results = CpResults(cpGun);
            Check(results.Count > 0 && Mathf.Abs(results[0].HitChance - 0.1f) < 0.02f, "The default chance per full burst reaches the roll", results.Count > 0 ? results[0].HitChance.ToString("0.000") : "no burst");
        }

        private static void CpCannotServe()
        {
            Section("CE point defense: turrets that cannot serve");
            CpChance(1f);
            void Expect(string what, bool operational = false)
            {
                bool ready = CpEffector(cpGun).Operational;
                bool taken = CpArrive(uavMap.Center, adEnemy);
                Check(ready == operational && taken == operational, what, "operational " + ready + ", held " + taken);
                CpDefense.Waves.Clear();
            }
            CpReset();
            Expect("Control: manned and loaded, it defends", true);

            CpSwitch(false);
            Expect("CE's CIWS switch off: the missile lands at once");
            CpSwitch(true);

            Verb verb = CEVerbs(cpGun).First(v => v.GetType().Name.StartsWith("VerbCIWS"));
            Traverse.Create(verb).Property("HoldFire").SetValue(true);
            Expect("CIWS mode on hold");
            Traverse.Create(verb).Property("HoldFire").SetValue(false);

            Traverse.Create(cpGun).Field("holdFire").SetValue(true);
            Expect("The turret holds fire");
            Traverse.Create(cpGun).Field("holdFire").SetValue(false);

            CombatCompat.Active.TryConsumeRounds(cpGun, CombatCompat.Active.LoadedRounds(cpGun));
            Traverse.Create(cpGun).Field("isReloading").SetValue(false);
            Expect("Empty magazine");
            CpFill(cpGun);

            foreach (Pawn pawn in adCrew.Values) { pawn.jobs.StopAll(); pawn.DeSpawn(); }
            TickFor(5);
            Expect("Nobody at the gun");
            CpReset();
            Expect("Back in service", true);

            // 射程外：算防禦方，但不開火。
            CpReset();
            float range = verb.verbProps.range;
            verb.verbProps.range = 5f;
            CpArrive(uavMap.Center, adEnemy);
            CpRun();
            verb.verbProps.range = range;
            Check(CpResults(cpGun).Count == 0, "It does not fire at a missile landing out of range");
        }

        private static void CpRadarWave()
        {
            Section("CE point defense: waves seen by radar");
            var radar = (Building)GenSpawn.Spawn(MakeBuilding(DefDatabase<ThingDef>.GetNamed("DMSE_SearchRadar")), uavMap.Center + new IntVec3(0, 0, 22), uavMap);
            adBattery.Add(radar);
            if (radar.GetComp<CompPowerTrader>() is CompPowerTrader power) { power.PowerOn = true; }
            TickFor(5);
            CpReset();
            CpChance(1f);
            Check(CpArrive(uavMap.Center, adEnemy, worldDone: false), "The radar puts the missile in a wave");
            int impact = CpDefense.Waves.Count == 0 ? 0 : CpDefense.Waves[0].tickToImpact;
            int fired = -1;
            for (int i = 0; i < 6000 && CpDefense.Waves.Count > 0; i++)
            {
                if (radar.GetComp<CompPowerTrader>() is CompPowerTrader p) { p.PowerOn = true; }
                ManBattery();
                TickFor(1);
                if (fired < 0 && CombatCompat.Active.LoadedRounds(cpGun) < 50) { fired = impact - Find.TickManager.TicksGame; }
            }
            Check(CpResults(cpGun).Any(e => e.Outcome == AirInterceptOutcome.Hit), "The KPV brings it down", CpResults(cpGun).Count + " bursts");
            Check(fired > 0 && fired <= 1200, "It opens fire only inside its own window", fired + " ticks before impact");
            radar.Destroy();
            adBattery.Remove(radar);
        }

        private static void CpOthers()
        {
            Section("CE point defense: other turrets and sides");
            CpReset();
            Building wingBack = CEWingBack(Faction.OfPlayer, uavMap.Center + new IntVec3(10, 0, 0));
            Check(wingBack.GetComp<CompTerminalCIWS>() != null && CpEffector(wingBack) == null, "The Wing-Back keeps its own terminal defense and is not counted twice");
            wingBack.Destroy();

            // NPC 的 KPV 打玩家的導彈；玩家自己的 KPV 不打玩家的導彈。
            Check(!CpArrive(uavMap.Center, Faction.OfPlayer), "The player's KPV ignores the player's own missile");
            var enemyGun = (Building)MakeBuilding(cpGun.def);
            enemyGun.SetFaction(adEnemy);
            GenSpawn.Spawn(enemyGun, uavMap.Center + new IntVec3(14, 0, 14), uavMap);
            CpFill(enemyGun);
            Pawn gunner = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Villager, adEnemy, forceGenerateNewPawn: true, mustBeCapableOfViolence: true));
            GenSpawn.Spawn(gunner, enemyGun.InteractionCell, uavMap);
            foreach (Pawn pawn in adCrew.Values) { pawn.DeSpawn(); }
            enemyGun.GetComp<CompMannable>().ManForATick(gunner);
            Check(CpArrive(uavMap.Center, Faction.OfPlayer), "An enemy KPV holds the player's missile");
            for (int i = 0; i < 2500 && CpDefense.Waves.Count > 0 && !gunner.Dead; i++) { enemyGun.GetComp<CompMannable>().ManForATick(gunner); TickFor(1); }
            Check(CpResults(enemyGun).Any(e => e.Outcome == AirInterceptOutcome.Hit), "And shoots it down", CpResults(enemyGun).Count + " bursts");
            MapComponent_AirEffectors registry = uavMap.GetComponent<MapComponent_AirEffectors>();
            enemyGun.Destroy();
            Check(!registry.MapEffectors.Any(e => e.Source == enemyGun), "A destroyed turret leaves the registry");
            if (!gunner.Destroyed) { gunner.Destroy(); }
        }

        private static void CpSave()
        {
            Section("CE point defense: save and load");
            CpReset();
            CpArrive(uavMap.Center, adEnemy);
            // 存在連射途中。
            for (int i = 0; i < 300 && CombatCompat.Active.LoadedRounds(cpGun) > 45; i++) { ManBattery(); TickFor(1); }
            Check(CpDefense.Waves.Count == 1 && CombatCompat.Active.LoadedRounds(cpGun) < 50, "Saved in the middle of a burst", CombatCompat.Active.LoadedRounds(cpGun) + " rounds left");
            ceGunId = cpGun.ThingID;
            GameDataSaveLoader.SaveGame(CECiwsSave);
            uavMap = null;
            adBattery.Clear();
            adCrew.Clear();
            cpEvents.Clear();
            GameDataSaveLoader.LoadGame(CECiwsSave);
            waitFrames = 60;
        }

        private static void CpReloaded()
        {
            Section("CE point defense: after loading");
            uavMap = Find.Maps.First(m => m.listerThings.AllThings.Any(t => t.ThingID == ceGunId));
            cpGun = (Building)uavMap.listerThings.AllThings.First(t => t.ThingID == ceGunId);
            adBattery.Add(cpGun);
            Check(CpEffector(cpGun) != null, "The KPV is registered exactly once");
            EnsureCrew();
            Check(CpDefense.Waves.Count == 1, "The missile is still on its way", CpDefense.Waves.Count.ToString());
            CpRun();
            Check(CpResults(cpGun).Any(e => e.Outcome == AirInterceptOutcome.Hit), "The interrupted burst starts over and brings it down", CpResults(cpGun).Count + " bursts");
            List<string> bad = errors.Skip(ceErrorsBefore).ToList();
            Check(bad.Count == 0, "No errors in the whole run", string.Join(" | ", bad.Take(3)));
        }
    }
}

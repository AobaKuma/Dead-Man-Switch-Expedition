using Fortified;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Verse;

namespace DMSE_AutoTest
{
    /// <summary>
    /// CE 相容層（run_autotest.ps1 -CE -Only cebridge）：世界砲擊的落彈帶著真正的發射者，CE 近防砲判斷敵我、開火、
    /// 沒有發射者時不拋例外，以及發射者的存讀檔。見 docs/CE整合_導彈與超視距火砲.md §3。
    /// 測試組件不參考 CE（沒裝 CE 時也要能載入），CE 的型別一律用反射。
    /// Combat Extended bridge: incoming shells carry their real launcher. CE types are reached by reflection only.
    /// </summary>
    public static partial class AutoTest
    {
        private const string CESaveName = "DMSE_AutoTest_CEBridge";
        private static Building ceGun, ceWingBack;
        private static object ceVerb;
        private static MethodInfo ceIsFriendly;
        private static string ceGunId;
        private static int ceErrorsBefore;

        /// <summary>有 CE 用 CE 的 155 榴彈，沒有就用原版迫擊砲彈。</summary>
        private static ThingDef CEShell => CombatCompat.Active != null ? DefDatabase<ThingDef>.GetNamed("Bullet_155mmHowitzerShell_HE") : DefDatabase<ThingDef>.GetNamed("Bullet_Shell_HighExplosive");
        private static Map CEHome => Find.Maps.First(m => m != uavMap);

        private static void CEBridgeStep(int n)
        {
            switch (n)
            {
                case 0: AirDefenseSetup(); CEBridgeSetup(); break;
                case 1: CELauncherChecks(); break;
                case 2: CELiveFire(); break;
                case 3: CESmallLauncherMap(); break;
                case 4: CENullLauncherControl(); break;
                case 5: CESave(); break;
                case 6: CEReloaded(); break;
                default: Finish(); break;
            }
        }

        /// <summary>
        /// 沒有 CE 的同一條路（run_autotest.ps1 -Only shells）：落彈照常落地，發射者的存讀檔正常。
        /// The same path without CE: shells still land, and the launcher survives a save.
        /// </summary>
        private static void VanillaShellsStep(int n)
        {
            switch (n)
            {
                case 0:
                    AirDefenseSetup();
                    ceErrorsBefore = errors.Count;
                    ceGun = (Building)GenSpawn.Spawn(MakeBuilding(DefDatabase<ThingDef>.GetNamed("DMSE_Turret_Empero")), new IntVec3(20, 0, 20), CEHome);
                    break;
                case 1: VanillaShellLands(); break;
                case 2: VanillaShelling(); VanillaMarks(); VanillaShellTracks(); break;
                case 3: CESave(); break;
                case 4: CEReloaded(); break;
                default: Finish(); break;
            }
        }

        private static void VanillaShellLands()
        {
            Section("World artillery without CE");
            Check(CombatCompat.Active == null, "CE is not loaded");
            IntVec3 target = uavMap.Center + new IntVec3(12, 0, 12);
            var marker = (Building)GenSpawn.Spawn(MakeBuilding(ThingDefOf.Wall), target, uavMap);
            marker.HitPoints = 1;
            Thing shell = CEFire(uavMap, ceGun, Faction.OfPlayer, new IntVec3(1, 0, 50), target);
            Check(shell is Projectile, "The shell spawns as a vanilla projectile", shell?.ToString() ?? "null");
            int t = 0;
            IntVec3 last = IntVec3.Invalid;
            while (t < 1500 && shell != null && !shell.Destroyed) { last = shell.Position; TickFor(1); t++; }
            // 爆炸在之後的 tick 才逐格造成傷害。
            bool atOnce = marker.Destroyed;
            TickFor(60);
            Check(shell != null && shell.Destroyed && marker.Destroyed, "It lands on its target and explodes", t + " ticks, last at " + last + " for target " + target + ", wall gone at once " + atOnce + ", after the blast " + marker.Destroyed);
        }

        private static void CEBridgeSetup()
        {
            Section("CE bridge: setup");
            if (CombatCompat.Active == null) { Check(false, "The CE compatibility layer is active"); Finish(); return; }
            Check(true, "The CE compatibility layer is active");
            ceErrorsBefore = errors.Count;
            // 全新的設定檔下 CE 的近防總開關是關的（欄位初值 false），測試要自己打開。
            // CE's CIWS master switch is off on a fresh config, so the test turns it on.
            object ceSettings = AccessTools.Field(AccessTools.TypeByName("CombatExtended.Controller"), "settings").GetValue(null);
            Info("CE's CIWS switch was " + Traverse.Create(ceSettings).Field("enableCIWS").GetValue<bool>());
            Traverse.Create(ceSettings).Field("enableCIWS").SetValue(true);
            // 發射的砲在另一張地圖（真實情況）；近防砲在目標地圖。
            ceGun = (Building)GenSpawn.Spawn(MakeBuilding(DefDatabase<ThingDef>.GetNamed("DMSE_Turret_Empero")), new IntVec3(20, 0, 20), CEHome);
            ceWingBack = CEWingBack(adEnemy, uavMap.Center);
            ceVerb = CEVerbs(ceWingBack).FirstOrDefault(v => v.GetType().Name == "VerbCIWSProjectile");
            Check(ceVerb != null, "The Wing-Back has CE's anti-projectile verb", string.Join(", ", CEVerbs(ceWingBack).Select(v => v.GetType().Name)));
            ceIsFriendly = AccessTools.DeclaredMethod(ceVerb.GetType(), "IsFriendlyTo");
        }

        private static Building CEWingBack(Faction faction, IntVec3 cell)
        {
            Thing t = MakeBuilding(DefDatabase<ThingDef>.GetNamed("DMSE_Turret_Vulcan_WingBack"));
            t.SetFaction(faction);
            var b = (Building)GenSpawn.Spawn(t, cell, uavMap);
            CompRefuelable barrel = b.GetComp<CompRefuelable>();
            barrel?.Refuel(barrel.Props.fuelCapacity);
            object ammo = Traverse.Create(b).Property("CompAmmo").GetValue();
            AccessTools.Method(ammo.GetType(), "ResetAmmoCount").Invoke(ammo, new object[] { null });
            Info("Wing-Back rounds " + CombatCompat.Active.LoadedRounds(b));
            return b;
        }

        private static List<Verb> CEVerbs(Building turret)
            => ((CompEquippable)Traverse.Create(turret).Property("GunCompEq").GetValue()).AllVerbs;

        private static List<Thing> CEShells(Map map) => map.listerThings.ThingsOfDef(CEShell).ToList();

        private static Thing CEFire(Map map, Thing launcher, Faction attacker, IntVec3 entry, IntVec3 target)
        {
            List<Thing> before = CEShells(map);
            ArtilleryStrikeUtility.SpawnShell(new ArtilleryShellRequest
            {
                targetCell = target, entryEdgeCell = entry, projectileDef = CEShell, attackerFaction = attacker, launcher = launcher, fireForEffect = true,
            }, map);
            return CEShells(map).Except(before).SingleOrDefault();
        }

        private static Thing CELauncher(Thing shell) => (Thing)AccessTools.Field(shell.GetType(), "launcher").GetValue(shell);

        private static string CEFriendly(Thing shell)
        {
            try { return ceIsFriendly.Invoke(ceVerb, new object[] { shell }).ToString(); }
            catch (TargetInvocationException ex) { return ex.InnerException.GetType().Name; }
        }

        private static bool CERemembersFaction => AccessTools.Property(AccessTools.TypeByName("CombatExtended.ProjectileCE"), "LauncherFaction") != null;

        private static void CELauncherChecks()
        {
            Section("CE bridge: who fired the shell");
            IntVec3 entry = new IntVec3(1, 0, 50), target = uavMap.Center + new IntVec3(0, 0, 20);

            Thing shell = CEFire(uavMap, ceGun, Faction.OfPlayer, entry, target);
            Check(shell != null && CELauncher(shell) == ceGun, "The shell's launcher is the gun on the other map", shell == null ? "no shell" : CELauncher(shell)?.ToString() ?? "null");
            Check(CEFriendly(shell) == "False", "An enemy Wing-Back sees the player's shell as hostile", CEFriendly(shell));
            shell.Destroy();

            Thing enemyGun = MakeBuilding(ThingDefOf.Turret_MiniTurret);
            enemyGun.SetFaction(adEnemy);
            GenSpawn.Spawn(enemyGun, new IntVec3(30, 0, 20), CEHome);
            shell = CEFire(uavMap, enemyGun, adEnemy, entry, target);
            Check(CEFriendly(shell) == "True", "It leaves a shell from its own side alone", CEFriendly(shell));
            shell.Destroy();

            enemyGun.Destroy();
            shell = CEFire(uavMap, enemyGun, adEnemy, entry, target);
            Thing stand = CELauncher(shell);
            Check(stand is Pawn && stand.Faction == adEnemy, "With the enemy gun destroyed, one of that faction's people stands in", stand?.ToString() ?? "null");
            Check(stand != null && stand.HostileTo(Faction.OfPlayer), "The stand-in still counts as hostile to the player");
            shell.Destroy();

            shell = CEFire(uavMap, null, Faction.OfPlayer, entry, target);
            Check(shell != null && CELauncher(shell) == null, "A player shell without a gun has no launcher");
            // CE 17.8 起砲彈記住派系，敵方近防砲認得出是玩家的；較舊的 CE 由我們的修補視為非敵對。
            Check(CEFriendly(shell) == (CERemembersFaction ? "False" : "True"), "A shell without a launcher does not throw" + (CERemembersFaction ? " and is still hostile" : " and is left alone"), CEFriendly(shell));
            if (CERemembersFaction)
            {
                Thing own = CEFire(uavMap, null, adEnemy, entry, target);
                Traverse.Create(own).Field("launcher").SetValue(null);
                Traverse.Create(own).Field("savedLauncherFaction").SetValue(adEnemy);
                Check(CEFriendly(own) == "True", "One of its own side is left alone", CEFriendly(own));
                own.Destroy();
            }
            shell.Destroy();
        }

        private static void CELiveFire()
        {
            Section("CE bridge: the Wing-Back shoots at shells");
            int rounds = CombatCompat.Active.LoadedRounds(ceWingBack);
            int errorsHere = errors.Count, targeted = 0, shells = 0, downed = 0;
            for (int i = 0; i < 6; i++)
            {
                Thing shell = CEFire(uavMap, ceGun, Faction.OfPlayer, new IntVec3(1, 0, 50), uavMap.Center + new IntVec3(12, 0, 12));
                if (shell != null) { shells++; }
                bool hit = false;
                float height = 0f;
                int active = 0, available = 0, line = 0, life = 0;
                object[] lineArgs = { ceWingBack.Position, new LocalTargetInfo(shell), null, null };
                MethodInfo findLine = AccessTools.Method(ceVerb.GetType(), "TryFindCEShootLineFromTo",
                    new[] { typeof(IntVec3), typeof(LocalTargetInfo), typeof(ShootLine).MakeByRefType(), typeof(UnityEngine.Vector3).MakeByRefType() });
                for (int t = 0; t < 1500 && shell != null && !shell.Destroyed; t++)
                {
                    ceWingBack.GetComp<CompPowerTrader>().PowerOn = true;
                    height = Traverse.Create(shell).Property("ExactPosition").GetValue<UnityEngine.Vector3>().y;
                    TickFor(1);
                    if (ceWingBack.Destroyed) { break; }
                    hit |= ((Building_Turret)ceWingBack).CurrentTarget.Thing == shell;
                    life++;
                    if (Traverse.Create(ceWingBack).Property("Active").GetValue<bool>()) { active++; }
                    if (((Verb)ceVerb).Available()) { available++; }
                    if (!shell.Destroyed && (bool)findLine.Invoke(ceVerb, lineArgs)) { line++; }
                }
                Info("shell " + i + ": " + life + " ticks in the air; turret active " + active + ", verb available " + available + ", firing solution " + line + ", targeted " + hit
                    + "; hold fire " + Traverse.Create(ceVerb).Property("HoldFire").GetValue() + ", cooldown " + Traverse.Create(ceWingBack).Field("burstCooldownTicksLeft").GetValue());
                if (hit) { targeted++; }
                // 落地前最後一 tick 還在高處消失＝被打下來（落速約每 tick 1～2 格）。
                if (shell != null && shell.Destroyed && height > 5f) { downed++; }
                Info("shell " + i + " was last seen at height " + height.ToString("0.0"));
                if (ceWingBack.Destroyed) { break; }
            }
            int spent = ceWingBack.Destroyed ? -1 : rounds - CombatCompat.Active.LoadedRounds(ceWingBack);
            Info("Shells " + shells + ", targeted " + targeted + ", shot down " + downed + ", rounds spent " + spent);
            Check(targeted > 0 && spent > 0, "The enemy Wing-Back targets the player's shells and spends ammo", targeted + "/" + shells + " targeted, " + spent + " rounds");
            Check(errors.Count == errorsHere, "No errors while it tracks them", string.Join(" | ", errors.Skip(errorsHere).Take(2)));
        }

        /// <summary>發射地圖（100x100）比目標地圖（250x250）小：CE 的 Launch 用發射者的地圖查屋頂，直接傳砲塔會越界。</summary>
        private static void CESmallLauncherMap()
        {
            Section("CE bridge: gun on a smaller map than the target");
            Building small = (Building)GenSpawn.Spawn(MakeBuilding(ThingDefOf.Turret_MiniTurret), new IntVec3(5, 0, 5), uavMap);
            Info("Gun map " + uavMap.Size + ", target map " + CEHome.Size);
            Thing shell = CEFire(CEHome, small, Faction.OfPlayer, new IntVec3(CEHome.Size.x - 2, 0, CEHome.Size.z - 2), new IntVec3(CEHome.Size.x - 30, 0, CEHome.Size.z - 30));
            Check(shell != null && CELauncher(shell) == small, "The shell spawns without an out-of-bounds roof lookup");
            shell?.Destroy();
            small.Destroy();
        }

        /// <summary>對照：拿掉我們的 prefix，確認 CE 原本真的會拋例外，再裝回去。</summary>
        private static void CENullLauncherControl()
        {
            Section("CE bridge: control without the null-launcher patch");
            if (ceWingBack.Destroyed)
            {
                ceWingBack = CEWingBack(adEnemy, uavMap.Center);
                ceVerb = CEVerbs(ceWingBack).First(v => v.GetType().Name == "VerbCIWSProjectile");
            }
            if (CERemembersFaction)
            {
                Check(Harmony.GetPatchInfo(ceIsFriendly)?.Owners.Contains("FortificationCE") != true, "This CE handles it itself, so our patch stays off");
                return;
            }
            Type patch = AccessTools.TypeByName("FortifiedCE.Patch_CIWSProjectile_NullLauncher");
            Thing shell = CEFire(uavMap, null, Faction.OfPlayer, new IntVec3(1, 0, 50), uavMap.Center + new IntVec3(0, 0, 20));
            var harmony = new Harmony("FortificationCE");
            harmony.Unpatch(ceIsFriendly, AccessTools.Method(patch, "Prefix"));
            string bare = CEFriendly(shell);
            harmony.CreateClassProcessor(patch).Patch();
            Check(bare == nameof(NullReferenceException), "Without the patch CE throws on a shell with no launcher", bare);
            Check(CEFriendly(shell) == "True", "With the patch back it does not", CEFriendly(shell));
            shell.Destroy();
        }

        private static WorldObject_ArtilleryStrike CEStrike(Thing launcher)
        {
            var wo = (WorldObject_ArtilleryStrike)WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("DMSE_WorldObject_ArtilleryStrike"));
            wo.Tile = uavMap.Tile;
            wo.destinationTile = TileAtDistance(uavMap.Tile, 8f, 15f);
            wo.projectileDef = CEShell;
            wo.attackerFaction = Faction.OfPlayer;
            wo.launcher = launcher;
            wo.worldTicksPerTile = 5000f;
            Find.WorldObjects.Add(wo);
            return wo;
        }

        private static List<Thing> CERounds(Map map)
            => map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile).Where(t => t.GetType().Name == "ProjectileCE_CIWS").ToList();

        /// <summary>
        /// 近防砲彈還在空中、目標已毀時存檔：讀檔後目標是 null，CE 原本每 tick 拋例外（Patch_ProjectileCIWS_NullTarget）。
        /// CIWS rounds in the air whose target is already gone when the game is saved.
        /// </summary>
        private static void CEOrphanRounds()
        {
            for (int i = 0; i < 1500 && CERounds(uavMap).Count > 0; i++) { TickFor(1); }
            Thing shell = CEFire(uavMap, ceGun, Faction.OfPlayer, new IntVec3(1, 0, 50), uavMap.Center + new IntVec3(12, 0, 12));
            for (int i = 0; i < 1500 && !shell.Destroyed && CERounds(uavMap).Count == 0; i++)
            {
                ceWingBack.GetComp<CompPowerTrader>().PowerOn = true;
                TickFor(1);
            }
            if (!shell.Destroyed) { shell.Destroy(); }
            int orphans = CERounds(uavMap).Count(t => ((LocalTargetInfo)AccessTools.Field(t.GetType(), "intendedTarget").GetValue(t)).ThingDestroyed);
            Check(orphans > 0, "Saved with CIWS rounds in the air whose target is gone", orphans + " rounds");
        }

        private static void CESave()
        {
            Section("CE bridge: save and load");
            ceGunId = ceGun.ThingID;
            Thing gone = GenSpawn.Spawn(MakeBuilding(ThingDefOf.Turret_MiniTurret), new IntVec3(5, 0, 5), uavMap);
            CEStrike(ceGun);
            CEStrike(gone);
            uavMap.GetComponent<MapComponent_ArtilleryStrikes>().Enqueue(new ArtilleryShellRequest
            {
                fireTick = Find.TickManager.TicksGame + 60000, targetCell = uavMap.Center, entryEdgeCell = new IntVec3(1, 0, 50),
                projectileDef = CEShell, attackerFaction = Faction.OfPlayer, launcher = ceGun,
            });
            gone.Destroy();
            if (CombatCompat.Active != null) { CEOrphanRounds(); }
            GameDataSaveLoader.SaveGame(CESaveName);
            uavMap = null;
            GameDataSaveLoader.LoadGame(CESaveName);
            waitFrames = 60;
        }

        private static void CEReloaded()
        {
            Section("CE bridge: after loading");
            List<WorldObject_ArtilleryStrike> strikes = Find.WorldObjects.AllWorldObjects.OfType<WorldObject_ArtilleryStrike>().ToList();
            Check(strikes.Count == 2, "Both shells in flight were saved", strikes.Count.ToString());
            Check(strikes.Count(s => s.launcher != null && s.launcher.ThingID == ceGunId && s.launcher.Spawned) == 1, "The shell in flight still knows its gun",
                string.Join(", ", strikes.Select(s => s.launcher?.ToString() ?? "null")));
            Check(strikes.Count(s => s.launcher == null) == 1, "The one whose gun was destroyed has none");
            ArtilleryShellRequest request = Find.Maps.Select(m => m.GetComponent<MapComponent_ArtilleryStrikes>()).Where(c => c != null).SelectMany(c => c.Pending).SingleOrDefault();
            Check(request?.launcher?.ThingID == ceGunId, "So does the shell waiting to land", request?.launcher?.ToString() ?? "null");
            if (CombatCompat.Active != null)
            {
                for (int i = 0; i < 1500 && Find.Maps.Any(m => CERounds(m).Count > 0); i++) { TickFor(1); }
                Check(!Find.Maps.Any(m => CERounds(m).Count > 0), "The CIWS rounds that lost their target fly on and leave");
            }
            List<string> bad = errors.Skip(ceErrorsBefore).Where(e => e.Contains("NullReference") || e.Contains("launcher") || e.Contains("Could not resolve reference")).ToList();
            Check(bad.Count == 0, "No launcher or reference errors in the whole run", string.Join(" | ", bad.Take(3)));
        }
    }
}

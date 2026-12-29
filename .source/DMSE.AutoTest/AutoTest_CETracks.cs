using Fortified;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 砲彈進入雷達（run_autotest.ps1 -CE -Only cetracks）：CE 與 FFF 的世界砲彈成為航跡，玩家雷達看見來襲砲彈會預警但不攔截，
    /// NPC 只記情報不升警戒，無人機不能鎖定。見 docs/CE整合_導彈與超視距火砲.md §7。CE 的型別一律用反射。
    /// World shells as radar tracks.
    /// </summary>
    public static partial class AutoTest
    {
        private const string CETracksSave = "DMSE_AutoTest_CETracks";
        private static Settlement ctEnemy;
        private static int ctShellId;
        private static int ctPlayerShellId;
        private static string ctGunnerId, ctGunId;

        private static WorldComponent_AirDefenseNetwork CtNet => WorldComponent_AirDefenseNetwork.Current;
        private static IAirDefenseTrack CtTrack(WorldObject wo) => CtNet.Tracks.FirstOrDefault(t => t.Self == wo);
        private static bool CtIsCE(WorldObject wo) => wo.GetType().Name == "TravelingShell";
        private static int CtLetters() => Find.LetterStack.LettersListForReading.Count(l => l.Label == "FFF.BVR.World.ShellLetter".Translate());

        private static void CETracksStep(int n)
        {
            switch (n)
            {
                case 0: AirDefenseSetup(); ShellingSetup(); CtSetup(); break;
                case 1: CtUnseen(); break;
                case 2: CtWarning(); break;
                case 3: CtBarrage(); break;
                case 4: CtUav(); break;
                case 5: CtNpc(); break;
                case 6: CtClose(); break;
                case 7: CtSave(); break;
                case 8: CtReloaded(); break;
                default: Finish(); break;
            }
        }

        private static void CtSetup()
        {
            Section("Shell tracks: setup");
            // 不是每個派系在 CE 都有還擊火砲：挑一個有的。
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading.Where(f => !f.Hidden && !f.defeated && f != Faction.OfPlayer && f.def.humanlikeFaction))
            {
                if (!f.HostileTo(Faction.OfPlayer)) { continue; }
                ctEnemy = ShSettlement(f, 7f, 9f);
                if (Traverse.Create(CtSheller).Property("AbleToShellResponse").GetValue<bool>()) { break; }
                ctEnemy.Destroy();
                ctEnemy = null;
            }
            Check(ctEnemy != null, "A hostile faction with CE artillery", ctEnemy?.Faction.Name);
            Check(ctEnemy.Tile.Valid, "An enemy settlement within radar range", MissileWorldUtility.RangeDistance(uavMap.Tile, ctEnemy.Tile).ToString("0.0") + " tiles");
        }

        private static object CtSheller => Traverse.Create(ShComp(ctEnemy, "HostilityComp")).Field("sheller").GetValue();

        /// <summary>讓 CE 的據點還擊程式打一發（與遊戲中相同的路徑）。</summary>
        private static WorldObject CtShoot(IntVec3 cell)
        {
            object sheller = CtSheller;
            Traverse.Create(sheller).Field("target").SetValue(new GlobalTargetInfo(cell, uavMap));
            List<WorldObject> before = Find.WorldObjects.AllWorldObjects.Where(CtIsCE).ToList();
            AccessTools.Method(sheller.GetType(), "LaunchProjectile").Invoke(sheller, new object[] { CEShell });
            return Find.WorldObjects.AllWorldObjects.Where(CtIsCE).Except(before).SingleOrDefault();
        }

        private static WorldObject_ArtilleryStrike CtStrike(PlanetTile from, PlanetTile to, Faction faction, float ticksPerTile = 20f)
        {
            var wo = (WorldObject_ArtilleryStrike)WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("DMSE_WorldObject_ArtilleryStrike"));
            wo.Tile = from;
            wo.destinationTile = to;
            wo.projectileDef = CEShell;
            wo.attackerFaction = faction;
            wo.worldTicksPerTile = ticksPerTile;
            Find.WorldObjects.Add(wo);
            return wo;
        }

        private static void CtTick(int ticks)
        {
            for (int i = 0; i < ticks; i++)
            {
                foreach (Building b in adBattery) { if (!b.Destroyed && b.GetComp<CompPowerTrader>() is CompPowerTrader power) { power.PowerOn = true; } }
                ManBattery();
                TickFor(1);
            }
        }

        /// <summary>原版每隔最多 15 ticks 才更新一次世界物件，DrawPos 可能落後這麼多。</summary>
        private static bool CtNear(IAirDefenseTrack track, Vector3 predicted, WorldObject wo, out string off)
        {
            float d = MissileWorldUtility.SurfaceTilesBetween(predicted, wo.DrawPos);
            float slack = MissileWorldUtility.SurfaceTilesBetween(track.PositionAt(0), track.PositionAt(15)) + 0.1f;
            off = d.ToString("0.00") + " tiles off, at most " + slack.ToString("0.00");
            return d <= slack;
        }

        private static void CtClearShells()
        {
            foreach (WorldObject wo in Find.WorldObjects.AllWorldObjects.Where(w => CtIsCE(w) || w is WorldObject_ArtilleryStrike).ToList()) { wo.Destroy(); }
            foreach (Thing t in CEShells(uavMap)) { t.Destroy(); }
        }

        private static void CtUnseen()
        {
            Section("Shell tracks: without a radar");
            int letters = CtLetters();
            WorldObject shell = CtShoot(uavMap.Center + new IntVec3(25, 0, 25));
            Check(shell != null, "CE's return fire launches a shell");
            CtTick(16);
            IAirDefenseTrack track = CtTrack(shell);
            Check(track != null && track.IsShell, "It is a track on the network");
            Check(track.Attacker == ctEnemy.Faction && track.Origin == ctEnemy.Tile && track.Destination == uavMap.Tile, "With the right side, origin and destination", track.Attacker?.Name + ", " + track.Origin + " -> " + track.Destination);
            // 直接比座標：SurfaceTilesBetween 用 acos，兩點重合時單精度誤差就有 0.05 格上下。
            float apart = (track.PositionAt(0) - shell.DrawPos).magnitude;
            Check(apart < 0.001f, "At the shell's own position", apart + " world units, " + MissileWorldUtility.SurfaceTilesBetween(track.PositionAt(0), shell.DrawPos).ToString("0.000") + " tiles by acos");
            Vector3 predicted = track.PositionAt(20);
            int eta = track.TicksToArrival;
            CtTick(20);
            Check(CtNear(track, predicted, shell, out string off), "The prediction 20 ticks ahead is right", off);
            Check(track.State.detectedByFaction != Faction.OfPlayer && CtLetters() == letters && !CtNet.PlayerIncoming.Any(), "Nobody sees it without a radar: no letter, no alert", track.State.detectedByFaction?.Name ?? "nobody");
            int left = 0;
            while (!shell.Destroyed && left < 2000) { CtTick(1); left++; }
            Check(shell.Destroyed && Mathf.Abs(left + 20 - eta) <= 15, "It arrives when predicted", (left + 20) + " ticks, predicted " + eta);
            Check(CEShells(uavMap).Count > 0, "And CE still drops it on the map");
            CtClearShells();
        }

        private static void CtWarning()
        {
            Section("Shell tracks: radar warning");
            BuildBattery(BenchmarkDef.defenses[2]);
            ResetBattery(BenchmarkDef.defenses[2]);
            Check(adBattery.Any(b => b.GetComp<CompSearchRadar>()?.Active == true) && adBattery.Any(b => b.GetComp<CompFireControlRadar>()?.Active == true)
                && adBattery.Any(b => b.GetComp<CompMissileLauncher_Interceptor>()?.Armed == true), "Search radar, fire control and loaded launchers are working");
            adShots = 0;
            int letters = CtLetters(), all = Find.LetterStack.LettersListForReading.Count;
            WorldObject shell = CtShoot(uavMap.Center + new IntVec3(25, 0, 25));
            IAirDefenseTrack track = null;
            int seen = -1, warned = 0;
            bool locked = false;
            string label = null, text = null;
            for (int i = 0; i < 2000 && !shell.Destroyed; i++)
            {
                CtTick(1);
                if (shell.Destroyed) { break; }
                track = track ?? CtTrack(shell);
                if (track == null) { continue; }
                locked |= track.State.lockUntil >= 0 || track.State.interceptor != null;
                if (seen < 0 && track.State.detectedByFaction == Faction.OfPlayer)
                {
                    seen = i;
                    warned = track.TicksToArrival;
                    var alert = new Alert_WorldIncoming();
                    label = alert.GetLabel();
                    text = alert.GetExplanation();
                    Check(alert.GetReport().active, "The incoming alert is on");
                }
            }
            Check(seen >= 0, "The radar sees it", "after " + seen + " ticks, " + warned + " ticks before it lands");
            Check(CtLetters() == letters + 1, "One bombardment letter", (CtLetters() - letters).ToString());
            Check(Find.LetterStack.LettersListForReading.Count == all + 1, "And no missile letter");
            Letter letter = Find.LetterStack.LettersListForReading.Last();
            Check(letter is ChoiceLetter choice && choice.Text.ToString().Contains(ctEnemy.LabelCap) && choice.Text.ToString().Contains(uavMap.Parent.LabelCap), "It names both sides", (letter as ChoiceLetter)?.Text.ToString().Replace("\n", " / "));
            Check(label == "FFF.BVR.World.IncomingShellLabel".Translate(1, warned.ToStringTicksToPeriod()).ToString(), "The alert counts it as a shell", label);
            Check(text != null && text.Contains("FFF.BVR.World.ShellClickHint".Translate()) && !text.Contains("FFF.BVR.World.ClickHint".Translate()), "With the text for shells", text?.Replace("\n", " / "));
            Check(!locked && adShots == 0, "No lock and no interceptor", adShots + " fired");
            CtClearShells();
        }

        private static void CtBarrage()
        {
            Section("Shell tracks: a whole bombardment");
            int letters = CtLetters(), messages = Find.Archive.ArchivablesListForReading.Count(a => a is Message);
            object sheller = CtSheller;
            Func<bool> start = () => (bool)AccessTools.Method(sheller.GetType(), "TryStartShelling").Invoke(sheller, new object[] { new GlobalTargetInfo(uavMap.Center + new IntVec3(28, 0, 28), uavMap), 3000f, Faction.OfPlayer });
            Check(start(), "CE starts its return fire");
            var seen = new HashSet<int>();
            var fired = new HashSet<int>();
            int most = 0;
            for (int i = 0; i < 2500; i++)
            {
                CtTick(1);
                foreach (WorldObject wo in Find.WorldObjects.AllWorldObjects.Where(CtIsCE)) { fired.Add(wo.ID); }
                List<IAirDefenseTrack> incoming = CtNet.PlayerIncoming.ToList();
                foreach (IAirDefenseTrack t in incoming) { seen.Add(t.Self.ID); }
                most = Math.Max(most, incoming.Count);
                // CE 一輪打幾發是隨機的，抽到貴的彈種可能一發就用完預算：同一輪砲擊裡再補。
                if (i % 200 == 199 && fired.Count < 4 && !Traverse.Create(sheller).Property("Shooting").GetValue<bool>())
                {
                    Traverse.Create(sheller).Field("cooldownTicks").SetValue(0);
                    start();
                }
                if (i % 50 == 0) { foreach (Building b in adBattery) { b.HitPoints = b.MaxHitPoints; } EnsureCrew(); }
            }
            AccessTools.Method(sheller.GetType(), "Stop").Invoke(sheller, null);
            Check(fired.Count >= 2 && seen.Count >= fired.Count - 1, "The radar follows every shell", seen.Count + " of " + fired.Count + ", at most " + most + " at once");
            Check(CtLetters() == letters, "No further letters in the same bombardment", (CtLetters() - letters).ToString());
            Check(!Find.Archive.ArchivablesListForReading.OfType<Message>().Skip(messages).Any(m => m.text.Contains("FFF.BVR.World.ShellLetter".Translate())), "And no messages about it");
            CtClearShells();
        }

        private static void CtUav()
        {
            Section("Shell tracks: UAVs");
            WorldObject_Aerocraft eye = MakeCraft(uavMap.Tile, Faction.OfPlayer);
            WorldObject shell = CtShoot(uavMap.Center + new IntVec3(28, 0, 28));
            CtTick(30);
            IAirDefenseTrack track = CtTrack(shell);
            Check(track?.State.detectedByFaction == Faction.OfPlayer, "The shell is known to the player");
            Check(!eye.IsAirTarget(track, out string reason), "But a UAV cannot target it", reason);
            WorldObject_Missile missile = IncomingMissileUtility.Launch(ctEnemy.Tile, uavMap.Tile, MissileConfig.NewWithDefaults(DefDatabase<MissileBodyDef>.GetNamed("DMSE_MissileBody_LegacyLoiter")), adEnemy, target: uavMap.Parent);
            CtTick(30);
            IAirDefenseTrack real = CtTrack(missile);
            Check(real != null && eye.IsAirTarget(real, out reason), "It still can target a missile", reason ?? "");
            string label = new Alert_WorldIncoming().GetLabel();
            Check(shell.Destroyed || label.Contains("\n"), "The alert lists missiles and shells separately", label.Replace("\n", " / "));
            missile.Destroy();
            eye.Lose();
            CtClearShells();
        }

        private static void CtNpc()
        {
            Section("Shell tracks: what NPC air defense makes of them");
            ResearchProjectDef research = AirDefenseTuningDef.Current.networkResearch;
            if (research != null && !research.IsFinished) { Find.ResearchManager.FinishProject(research); }
            WorldComponent_FactionAirDefenseAlert alerts = WorldComponent_FactionAirDefenseAlert.Current;
            Site site = null;
            for (int kind = 0; kind < ShSites.Length && site == null; kind++)
            {
                Site made = ShMakeSite(kind, 5f, 7f);
                if (made.GetComponent<WorldObjectComp_AirDefense>()?.Available == true) { site = made; } else { made.Destroy(); }
            }
            Check(site != null, "An enemy site with its own air defense", site?.def.defName);
            if (site == null) { return; }
            CtNet.MarkNodesDirty();
            alerts.DevSetStage(site, 3);
            AirDefenseSiteAlert state = alerts.StateFor(site);
            state.radarWarmUntil = -1;
            float local = state.local, regional = state.regional;

            WorldObject_ArtilleryStrike strike = CtStrike(uavMap.Tile, site.Tile, Faction.OfPlayer, 40f);
            CtTick(16);
            IAirDefenseTrack track = CtTrack(strike);
            Check(track != null && track.IsShell, "An FFF shell is a track too");
            Vector3 predicted = track.PositionAt(20);
            CtTick(20);
            Check(CtNear(track, predicted, strike, out string off), "Its predicted position is right", off);
            bool seen = false, locked = false;
            for (int i = 0; i < 400 && !strike.Destroyed && track.TicksToArrival > 5; i++)
            {
                CtTick(1);
                seen |= track.State.FactionSees(adEnemy, Find.TickManager.TicksGame - 30);
                locked |= track.State.lockUntil >= 0 || track.State.interceptor != null;
            }
            Check(seen, "The site sees it and records it");
            Check(!locked, "It does not engage it");
            Check(state.local <= local && state.regional <= regional && state.stage == 3 && state.RecentWaves(Find.TickManager.TicksGame) == 0, "Its alert does not rise", "local " + state.local + ", regional " + state.regional + ", stage " + state.stage);
            Check(!CtNet.PlayerIncoming.Any(), "The player's own shell is no incoming threat");
            if (!strike.Destroyed) { strike.Destroy(); }

            // 對照：同一條路線上的導彈會推高警戒。
            WorldObject_Missile missile = IncomingMissileUtility.Launch(uavMap.Tile, site.Tile, MissileConfig.NewWithDefaults(DefDatabase<MissileBodyDef>.GetNamed("DMSE_MissileBody_LegacyLoiter")), Faction.OfPlayer, target: site);
            for (int i = 0; i < 6000 && !missile.Destroyed && state.local <= local; i++) { CtTick(1); }
            Check(state.local > local, "A missile on the same route does raise it", "local " + state.local);
            if (!missile.Destroyed) { missile.Destroy(); }
            site.Destroy();
        }

        private static void CtClose()
        {
            Section("Shell tracks: next door");
            var neighbors = new List<PlanetTile>();
            Find.WorldGrid.GetTileNeighbors(uavMap.Tile, neighbors);
            // 直接做一發 CE 世界砲彈，距離只有一格；總格數取整數後可能是 0。
            var shell = WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("TravelingShell"));
            shell.SetFaction(adEnemy);
            shell.Tile = neighbors[0];
            Find.WorldObjects.Add(shell);
            Traverse.Create(shell).Field("shellDef").SetValue(CEShell);
            Traverse.Create(shell).Field("globalSource").SetValue(new GlobalTargetInfo(neighbors[0]));
            Traverse.Create(shell).Field("globalTarget").SetValue(new GlobalTargetInfo(uavMap.Center + new IntVec3(28, 0, 28), uavMap));
            AccessTools.Method(shell.GetType(), "TryTravel").Invoke(shell, new object[] { neighbors[0], uavMap.Tile });
            foreach (int distance in new[] { Traverse.Create(shell).Field("distanceInTiles").GetValue<int>(), 0 })
            {
                Traverse.Create(shell).Field("distanceInTiles").SetValue(distance);
                IAirDefenseTrack track = CtTrack(shell);
                Vector3 p = track.PositionAt(0), q = track.PositionAt(50);
                Check(track.TicksToArrival >= 1 && track.TicksToArrival < 1000 && !float.IsNaN(p.x + q.x + track.AngularSpeed + track.AltitudeAt(0)), "Numbers stay finite at " + distance + " tiles", "eta " + track.TicksToArrival);
            }
            shell.Destroy();
            CtTick(20);
            Check(!CtNet.Tracks.Any(t => t.IsShell), "No track is left behind");
            CtClearShells();

            Section("CE shells without a gunner");
            WorldObject orphan = CtShoot(uavMap.Center + new IntVec3(28, 0, 28));
            CtLauncher(orphan) = null;
            TickUntil(() => orphan.Destroyed, 2000);
            Thing landed = CEShells(uavMap).FirstOrDefault();
            Check(landed != null && Traverse.Create(landed).Field("launcher").GetValue<Thing>()?.Faction == ctEnemy.Faction, "A shell without a launcher still belongs to its faction");
            Check(CtHits(landed, uavMap.Center + new IntVec3(28, 0, 28), out string where), "And flies to its target", where);
            CtClearShells();
        }

        /// <summary>
        /// 落彈真的飛到瞄準點。只看地圖上有沒有砲彈不夠：CE 先生成砲彈才發射，發射拋例外時它會停在生成的位置。
        /// </summary>
        private static bool CtHits(Thing shell, IntVec3 cell, out string where)
        {
            where = "no shell";
            if (shell == null) { return false; }
            IntVec3 last = shell.Position;
            int t = TickUntil(() => { if (shell.Spawned) { last = shell.Position; } return shell.Destroyed; }, 1500);
            float off = last.DistanceTo(cell);
            where = off.ToString("0.0") + " cells off after " + t + " ticks, " + (shell.Destroyed ? "exploded" : "still there");
            return shell.Destroyed && off < 6f;
        }

        private static ref Thing CtLauncher(WorldObject shell) => ref AccessTools.FieldRefAccess<Thing>(shell.GetType(), "launcher")(shell);

        /// <summary>玩家的 CE 砲彈，發射者是地圖上的砲塔。</summary>
        private static WorldObject CtPlayerShell(PlanetTile to)
        {
            var shell = WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("TravelingShell"));
            shell.SetFaction(Faction.OfPlayer);
            shell.Tile = uavMap.Tile;
            Find.WorldObjects.Add(shell);
            CtLauncher(shell) = shGun;
            Traverse.Create(shell).Field("shellDef").SetValue(CEShell);
            Traverse.Create(shell).Field("globalSource").SetValue(new GlobalTargetInfo(shGun.Position, uavMap));
            Traverse.Create(shell).Field("globalTarget").SetValue(new GlobalTargetInfo(to));
            AccessTools.Method(shell.GetType(), "TryTravel").Invoke(shell, new object[] { uavMap.Tile, to });
            return shell;
        }

        private static void CtSave()
        {
            Section("Shell tracks: save and load");
            // CE 的 ExplosionCE 會把 damagedThings 存兩次，爆炸進行中存檔讀回來會報錯（CE 的問題，與砲彈無關）：等上一發炸完再存。
            Func<int> explosions = () => uavMap.listerThings.AllThings.Count(t => t is Explosion);
            int burning = explosions();
            Info("Explosions still going before the save: " + burning + ", over after " + TickUntil(() => explosions() == 0, 600) + " ticks");
            WorldObject shell = CtShoot(uavMap.Center + new IntVec3(28, 0, 28));
            for (int i = 0; i < 200 && CtTrack(shell)?.State.detectedByFaction != Faction.OfPlayer; i++) { CtTick(1); }
            Check(CtTrack(shell)?.State.playerNotified == true, "A detected shell is in the air");
            ctShellId = shell.ID;
            ctGunnerId = CtLauncher(shell).ThingID;
            ctPlayerShellId = CtPlayerShell(ctEnemy.Tile).ID;
            ctGunId = shGun.ThingID;
            GameDataSaveLoader.SaveGame(CETracksSave);
            uavMap = null; shGun = null; shComp = null; ctEnemy = null;
            adBattery.Clear();
            adCrew.Clear();
            GameDataSaveLoader.LoadGame(CETracksSave);
            waitFrames = 60;
        }

        private static void CtReloaded()
        {
            Section("Shell tracks: after loading");
            uavMap = Find.Maps.First(m => (m.Parent as Settlement)?.Name == "Air defense test base");
            WorldObject shell = Find.WorldObjects.AllWorldObjects.FirstOrDefault(w => w.ID == ctShellId);
            Check(shell != null, "The shell is still flying");
            WorldObject mine = Find.WorldObjects.AllWorldObjects.FirstOrDefault(w => w.ID == ctPlayerShellId);
            Check(mine != null && CtLauncher(mine)?.ThingID == ctGunId, "The player's shell still knows its gun", mine == null ? "gone" : CtLauncher(mine)?.ThingID ?? "null");
            if (mine != null) { mine.Destroy(); }
            if (shell != null)
            {
                Check(CtLauncher(shell)?.ThingID == ctGunnerId, "The enemy shell still knows its gunner", (CtLauncher(shell)?.ThingID ?? "null") + ", was " + ctGunnerId);
                IAirDefenseTrack track = CtTrack(shell);
                Check(track != null && track.State.playerNotified && track.State.detectedByFaction == Faction.OfPlayer, "Its track keeps its state");
                int letters = CtLetters(), eta = track.TicksToArrival;
                int t = TickUntil(() => shell.Destroyed, 2000);
                Check(shell.Destroyed && Mathf.Abs(t - eta) <= 15 && CEShells(uavMap).Count > 0, "It lands when predicted", t + " ticks, predicted " + eta);
                Check(CtLetters() == letters, "Without another letter");
                Check(CtHits(CEShells(uavMap).FirstOrDefault(), uavMap.Center + new IntVec3(28, 0, 28), out string where), "And its shell flies to its target", where);
            }
            List<string> bad = errors.Skip(shErrors).ToList();
            Check(bad.Count == 0, "No errors in the whole run", string.Join(" | ", bad.Take(3)));
        }

        /// <summary>沒有 CE（-Only shells）：FFF 的砲彈不進雷達，行為不變。</summary>
        private static void VanillaShellTracks()
        {
            Section("World shells without CE");
            Settlement target = ShSettlement(adEnemy, 6f, 12f);
            WorldObject_ArtilleryStrike strike = CtStrike(uavMap.Tile, target.Tile, Faction.OfPlayer, 40f);
            TickFor(20);
            Check(!strike.Destroyed && CtTrack(strike) == null, "An FFF shell is not on the radar network");
            strike.Destroy();
            target.Destroy();
        }
    }
}

using Fortified;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Verse;

namespace DMSE_AutoTest
{
    /// <summary>
    /// CE 世界砲擊（run_autotest.ps1 -CE -Only ceshelling）：FFF 火砲打沒有地圖的據點、CE 火砲打 DMSE 陣地、陣地用導彈還擊。
    /// 見 docs/CE整合_導彈與超視距火砲.md §4。CE 的型別一律用反射。
    /// Combat Extended world shelling: guns against sites without a map, and the missile counterstrike.
    /// </summary>
    public static partial class AutoTest
    {
        private const string ShellingSaveName = "DMSE_AutoTest_CEShelling";
        private static Building shGun;
        private static CompArtilleryStrike shComp;
        private static Site shSite;
        private static int shErrors;
        private static float shSavedHealth;

        private static readonly string[][] ShSites =
        {
            new[] { "DMSE_MissileBase", "DMSE_MissileBaseSitePart" },
            new[] { "DMSE_FieldLaunchSite", "DMSE_FieldLaunchSitePart" },
            new[] { "DMSE_EarlyLaunchSite", "DMSE_EarlyLaunchSitePart" },
            new[] { "DMSE_SeaLaunchSite", "DMSE_SeaLaunchSitePart" },
            new[] { "DMSE_BallisticLaunchSite", "DMSE_BallisticLaunchSitePart" },
        };

        private static void CEShellingStep(int n)
        {
            switch (n)
            {
                case 0: AirDefenseSetup(); ShellingSetup(); break;
                case 1: ShellingDefs(); break;
                case 2: ShellingTargets(); break;
                case 3: ShellingSettlement(); break;
                case 4: ShellingRealShot(); break;
                case 5: ShellingRetaliation(); break;
                case 6: ShellingCEGun(); break;
                case 7: ShellingCancelled(); break;
                case 8: ShellingOnMap(); break;
                case 9: ShellingSave(); break;
                case 10: ShellingReloaded(); break;
                default: Finish(); break;
            }
        }

        private static void ShellingSetup()
        {
            Section("CE shelling: setup");
            if (CombatCompat.Active == null) { Check(false, "The CE compatibility layer is active"); Finish(); return; }
            shErrors = errors.Count;
            shGun = (Building)GenSpawn.Spawn(MakeBuilding(DefDatabase<ThingDef>.GetNamed("DMSE_Turret_Empero")), uavMap.Center, uavMap);
            shComp = shGun.GetComp<CompArtilleryStrike>();
            object ammo = Traverse.Create(shGun).Property("CompAmmo").GetValue();
            ThingDef he = DefDatabase<ThingDef>.GetNamed("Ammo_155mmHowitzerShell_HE");
            AccessTools.Method(ammo.GetType(), "ResetAmmoCount").Invoke(ammo, new object[] { he });
            ShPower();
            Check(CombatCompat.Active.LoadedProjectile(shGun) == CEShell, "The Empero is loaded with 155 mm HE",
                CombatCompat.Active.LoadedProjectile(shGun)?.defName ?? "null");
        }

        private static void ShPower() { if (shGun.GetComp<CompPowerTrader>() is CompPowerTrader p) { p.PowerOn = true; } }

        // ── 工具 ──

        private static WorldObjectComp ShComp(WorldObject wo, string type) => wo.AllComps.FirstOrDefault(c => c.GetType().Name == type);
        private static float ShHealth(WorldObject wo) => Traverse.Create(ShComp(wo, "HealthComp")).Property("Health").GetValue<float>();
        private static void ShSetHealth(WorldObject wo, float v) => Traverse.Create(ShComp(wo, "HealthComp")).Property("Health").SetValue(v);
        private static WorldObjectComp_MissileBase ShBase(WorldObject wo) => wo.GetComponent<WorldObjectComp_MissileBase>();
        private static int ShField(WorldObject wo, string name) => Traverse.Create(ShBase(wo)).Field(name).GetValue<int>();
        private static void ShSetField(WorldObject wo, string name, int v) => Traverse.Create(ShBase(wo)).Field(name).SetValue(v);

        private static List<WorldObject_IncomingMissile> ShMissiles()
            => Find.WorldObjects.AllWorldObjects.OfType<WorldObject_IncomingMissile>().ToList();

        /// <summary>離測試基地 [min, max] 格、沒有世界物件、不是水域也不是不可通行的地表格。</summary>
        private static PlanetTile ShFreeTile(float min, float max)
        {
            var seen = new HashSet<PlanetTile> { uavMap.Tile };
            var queue = new Queue<PlanetTile>(seen);
            var buffer = new List<PlanetTile>();
            PlanetTile water = PlanetTile.Invalid;
            while (queue.Count > 0)
            {
                PlanetTile t = queue.Dequeue();
                float d = MissileWorldUtility.RangeDistance(uavMap.Tile, t);
                if (d > max + 1f) { continue; }
                if (d >= min && d <= max && t.Tile.hilliness != Hilliness.Impassable && !Find.WorldObjects.AnyWorldObjectAt(t))
                {
                    if (!t.Tile.WaterCovered) { return t; }
                    if (!water.Valid) { water = t; }
                }
                buffer.Clear();
                Find.WorldGrid.GetTileNeighbors(t, buffer);
                foreach (PlanetTile n in buffer) { if (seen.Add(n)) { queue.Enqueue(n); } }
            }
            // 基地可能落在小島上。沒有 CE 的那組不生成目標地圖，水面格也能用。
            if (CombatCompat.Active == null && water.Valid) { return water; }
            Check(false, "Found a test tile " + min + "-" + max + " tiles away");
            return PlanetTile.Invalid;
        }

        private static Settlement ShSettlement(Faction faction, float min, float max)
        {
            var s = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
            s.Tile = ShFreeTile(min, max);
            s.SetFaction(faction);
            s.Name = "Shelling target";
            Find.WorldObjects.Add(s);
            return s;
        }

        private static Site ShMakeSite(int kind, float min, float max)
        {
            var site = (Site)WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed(ShSites[kind][0]));
            site.Tile = ShFreeTile(min, max);
            site.SetFaction(adEnemy);
            site.AddPart(new SitePart(site, DefDatabase<SitePartDef>.GetNamed(ShSites[kind][1]), new SitePartParams { points = 800f, threatPoints = 800f }));
            Find.WorldObjects.Add(site);
            return site;
        }

        /// <summary>一發已經在路上的 FFF 世界砲彈，馬上抵達。</summary>
        private static void ShStrike(WorldObject target, int count = 1)
        {
            var wo = (WorldObject_ArtilleryStrike)WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("DMSE_WorldObject_ArtilleryStrike"));
            wo.Tile = uavMap.Tile;
            wo.destinationTile = target.Tile;
            wo.projectileDef = CEShell;
            wo.attackerFaction = Faction.OfPlayer;
            wo.launcher = shGun;
            wo.salvoCount = count;
            wo.worldTicksPerTile = 1f;
            Find.WorldObjects.Add(wo);
            int t = TickUntil(() => wo.Destroyed, 200);
            if (!wo.Destroyed) { Check(false, "The test shell arrived", t + " ticks"); }
        }

        // ── 檢查 ──

        private static void ShellingDefs()
        {
            Section("CE shelling: site defs");
            foreach (string[] pair in ShSites)
            {
                WorldObjectDef def = DefDatabase<WorldObjectDef>.GetNamed(pair[0]);
                SitePartDef part = DefDatabase<SitePartDef>.GetNamed(pair[1]);
                int comps = def.comps.Count(c => c.GetType().Name == "WorldObjectCompProperties_Health" || c.GetType().Name == "WorldObjectCompProperties_Hostility");
                object health = part.modExtensions?.FirstOrDefault(e => e.GetType().Name == "WorldObjectHealthExtension");
                object hostility = part.modExtensions?.FirstOrDefault(e => e.GetType().Name == "WorldObjectHostilityExtension");
                Check(comps == 2 && health != null && Traverse.Create(health).Field("healthModifier").GetValue<float>() == 2f
                    && hostility != null && Traverse.Create(hostility).Field("AbleToRaidResponse").GetValue<bool?>() == false
                    && Traverse.Create(hostility).Field("AbleToShellingResponse").GetValue<bool?>() == false,
                    pair[0] + " has CE site health and leaves the response to missiles", comps + " comps, extensions " + (health != null) + "/" + (hostility != null));
                MissileBodyDef body = def.comps.OfType<WorldObjectCompProperties_MissileBase>().FirstOrDefault()?.missileBody;
                int range = body != null ? new MissileConfig(body).Range : -1;
                Check(range == 0 || range > 60, pair[0] + " outranges a 155 mm howitzer (60 tiles)", (body?.defName ?? "no missileBody set") + ", " + range + " tiles");
            }
        }

        private static void ShellingTargets()
        {
            Section("CE shelling: choosing a target");
            Settlement enemy = ShSettlement(adEnemy, 6f, 12f);
            Check(shComp.CanTargetTile(enemy.Tile, out string why), "An enemy settlement without a map can be shelled", why ?? "ok");
            shComp.SetFireForEffect(true);
            Check(shComp.CanTargetTile(enemy.Tile, out why), "Also in fire-for-effect mode, without a ranging shot", why ?? "ok");
            shComp.SetFireForEffect(false);
            PlanetTile empty = ShFreeTile(5f, 12f);
            Check(!shComp.CanTargetTile(empty, out why) && why == "FFF.Artillery.NothingToShell".Translate(), "An empty tile cannot", why);
            Settlement far = ShSettlement(adEnemy, 21f, 26f);
            Check(!shComp.CanTargetTile(far.Tile, out why), "Nor can one out of range", why);
            far.Destroy();

            Faction neutral = Find.FactionManager.AllFactionsVisible.FirstOrDefault(f => !f.IsPlayer && f.def.humanlikeFaction && !f.HostileTo(Faction.OfPlayer) && !f.def.permanentEnemy);
            if (neutral == null) { Check(false, "Found a non-hostile faction for the confirmation test"); return; }
            Settlement friend = ShSettlement(neutral, 6f, 14f);
            int goodwill = neutral.GoodwillWith(Faction.OfPlayer);
            MethodInfo choose = AccessTools.Method(typeof(CompArtilleryStrike), "ChooseWorldTarget");
            bool closed = (bool)choose.Invoke(null, new object[] { new List<CompArtilleryStrike> { shComp }, new GlobalTargetInfo(friend) });
            Dialog_MessageBox box = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault();
            Check(!closed && box != null && !shComp.IsSustainedFiring, "Shelling a non-hostile settlement asks first", box?.text.ToString() ?? "no dialog");
            box?.Close(false);
            ShStrike(friend);
            Check(neutral.GoodwillWith(Faction.OfPlayer) <= goodwill - 60 && neutral.GoodwillWith(Faction.OfPlayer) >= UnityEngine.Mathf.Max(-100, goodwill - 90),
                "One shell costs goodwill once", goodwill + " -> " + neutral.GoodwillWith(Faction.OfPlayer));
            friend.Destroy();
            enemy.Destroy();
        }

        /// <summary>沒有 CE（-Only shells）：沒有地圖的據點不能砲擊，砲彈落空，陣地不還擊。</summary>
        private static void VanillaShelling()
        {
            Section("World artillery without CE: sites without a map");
            shGun = (Building)GenSpawn.Spawn(MakeBuilding(DefDatabase<ThingDef>.GetNamed("DMSE_Turret_Empero")), uavMap.Center + new IntVec3(-15, 0, 0), uavMap);
            shComp = shGun.GetComp<CompArtilleryStrike>();
            Settlement enemy = ShSettlement(adEnemy, 6f, 12f);
            Check(!shComp.CanTargetTile(enemy.Tile, out string why) && why == "FFF.Artillery.MapNotSpawned".Translate(), "A settlement without a map is refused as before", why ?? "allowed");
            Site site = ShMakeSite(1, 6f, 12f);
            ShStrike(site);
            Check(!site.Destroyed && !site.HasMap && !ShBase(site).RetaliationPending, "A shell at a launch site without a map misses and provokes nothing");
            enemy.Destroy();
            site.Destroy();
            shGun.Destroy();
        }

        private static void ShellingSettlement()
        {
            Section("CE shelling: a settlement without a map");
            Settlement target = ShSettlement(adEnemy, 6f, 12f);
            ShStrike(target);
            float one = 1f - ShHealth(target);
            Check(one > 0f && !target.HasMap, "One shell takes site health and generates no map", (one * 100f).ToString("0.0") + "%");
            ShStrike(target, 3);
            Check(1f - ShHealth(target) > one, "A three-round salvo takes more", ((1f - ShHealth(target)) * 100f).ToString("0.0") + "%");

            shComp.StartSustainedFire(target.Tile);
            ShSetHealth(target, 0.001f);
            ShStrike(target);
            Check(target.Destroyed, "The last shell destroys it");
            int t = TickUntil(() => { ShPower(); return !shComp.IsSustainedFiring; }, 1000);
            Check(!shComp.IsSustainedFiring, "The gun stops by itself once the target is gone", t + " ticks");
            shComp.StopSustainedFire();
        }

        private static void ShellingRealShot()
        {
            Section("CE shelling: a real shot at a launch site");
            // 平時上限 15 格的野戰發射站，砲在 16–19 格外：照平時的上限它還擊不到。
            shSite = ShMakeSite(1, 16f, 19f);
            float distance = MissileWorldUtility.RangeDistance(shSite.Tile, uavMap.Tile);
            Info("Site range " + ShBase(shSite).Props.range + ", distance " + distance.ToString("0.0") + ", in normal range " + (distance <= ShBase(shSite).Props.range));
            Check(shComp.CanTargetTile(shSite.Tile, out string why), "The gun reaches the site from outside its normal range", why ?? "ok");
            int rounds = CombatCompat.Active.LoadedRounds(shGun);
            // 山區地圖的邊緣常是厚岩頂：離場的砲彈照樣要能飛出去。
            var roofs = new CellRect(0, 0, uavMap.Size.x, uavMap.Size.z).EdgeCells.Distinct().ToDictionary(c => c, c => uavMap.roofGrid.RoofAt(c));
            foreach (IntVec3 c in roofs.Keys) { uavMap.roofGrid.SetRoof(c, RoofDefOf.RoofRockThick); }
            shComp.StartSustainedFire(shSite.Tile);
            var flights = new Dictionary<int, string>();
            var onMap = new HashSet<string>();
            int t = TickUntil(() =>
            {
                ShPower();
                foreach (Thing p in uavMap.listerThings.AllThings.Where(x => x is Projectile_ArtilleryDeparture)) { onMap.Add(p.ThingID); }
                foreach (WorldObject_ArtilleryStrike s in Find.WorldObjects.AllWorldObjects.OfType<WorldObject_ArtilleryStrike>())
                {
                    flights[s.ID] = s.InitialTile + " -> " + s.destinationTile + " " + s.TraveledPct.ToString("0.00") + " " + s.projectileDef?.defName;
                }
                return ShHealth(shSite) < 1f;
            }, 6000);
            shComp.StopSustainedFire();
            foreach (KeyValuePair<IntVec3, RoofDef> r in roofs) { uavMap.roofGrid.SetRoof(r.Key, r.Value); }
            Info("Shells leaving the map " + onMap.Count + "; on the world map: " + string.Join("; ", flights.Values) + "; site tile " + shSite.Tile
                + ", target found " + (CombatCompat.Active.UnloadedStrikeTarget(shSite.Tile, CEShell)?.def.defName ?? "none") + ", last message "
                + (Find.Archive.ArchivablesListForReading.OfType<Message>().LastOrDefault()?.text ?? "none"));
            Check(ShHealth(shSite) < 1f && CombatCompat.Active.LoadedRounds(shGun) < rounds, "The gun fires and its shell damages the site",
                t + " ticks, health " + (ShHealth(shSite) * 100f).ToString("0.0") + "%, rounds " + rounds + " -> " + CombatCompat.Active.LoadedRounds(shGun));
            TickUntil(() => !Find.WorldObjects.AllWorldObjects.OfType<WorldObject_ArtilleryStrike>().Any(), 3000);
        }

        private static void ShellingRetaliation()
        {
            Section("CE shelling: missile counterstrike");
            int now = Find.TickManager.TicksGame, at = ShField(shSite, "retaliationTick");
            Check(ShBase(shSite).RetaliationPending && at - now <= 3 * GenDate.TicksPerHour, "The site schedules a counterstrike within three hours", (at - now) + " ticks left");
            Check(ShBase(shSite).CompInspectStringExtra().Contains("FFF.MissileBase.RetaliationIn".Translate("").ToString().TrimEnd()), "Its inspect text says so");
            object sheller = Traverse.Create(ShComp(shSite, "HostilityComp")).Field("sheller").GetValue();
            object raider = Traverse.Create(ShComp(shSite, "HostilityComp")).Field("raider").GetValue();
            Check(!Traverse.Create(sheller).Property("AbleToShellResponse").GetValue<bool>() && !Traverse.Create(raider).Property("AbleToRaidResponse").GetValue<bool>(),
                "CE's own counter-battery fire and raid stay off");

            ShStrike(shSite);
            Check(ShField(shSite, "retaliationTick") == at, "More shells do not move or add a counterstrike");
            int next = ShField(shSite, "nextFireTick");
            List<WorldObject_IncomingMissile> before = ShMissiles();
            ShSetField(shSite, "retaliationTick", Find.TickManager.TicksGame + 5);
            TickFor(10);
            List<WorldObject_IncomingMissile> wave = ShMissiles().Except(before).ToList();
            Check(wave.Count > 0 && wave.All(m => m.destinationTile == uavMap.Tile), "It fires a salvo at the gun's map", wave.Count + " missiles");
            float distance = MissileWorldUtility.RangeDistance(shSite.Tile, uavMap.Tile);
            Check(wave.Count > 0 && wave.All(m => m.EffectiveRange == 0 || m.EffectiveRange >= distance), "The missiles ignore the site's normal range limit",
                string.Join(", ", wave.Select(m => m.EffectiveRange)) + " for " + distance.ToString("0.0") + " tiles");
            Check(ShField(shSite, "nextFireTick") == next, "The normal firing schedule is untouched");
            ShStrike(shSite);
            Check(!ShBase(shSite).RetaliationPending, "Shelling during the cooldown gets no second salvo");
            ShSetField(shSite, "retaliationReadyTick", Find.TickManager.TicksGame);
            ShStrike(shSite);
            Check(ShBase(shSite).RetaliationPending, "After the cooldown it responds again");
            foreach (WorldObject_IncomingMissile m in wave) { if (!m.Destroyed) { m.Destroy(); } }
        }

        private static void ShellingCEGun()
        {
            Section("CE shelling: CE's own world shell");
            Site site = ShMakeSite(0, 8f, 14f);
            WorldObjectDef shellDef = DefDatabase<WorldObjectDef>.AllDefsListForReading.First(d => d.worldObjectClass?.Name == "TravelingShell");
            WorldObject shell = WorldObjectMaker.MakeWorldObject(shellDef);
            shell.SetFaction(Faction.OfPlayer);
            shell.Tile = uavMap.Tile;
            Traverse tr = Traverse.Create(shell);
            tr.Field("shellDef").SetValue(CEShell);
            tr.Field("launcher").SetValue(shGun);
            tr.Field("globalSource").SetValue(new GlobalTargetInfo(shGun.Position, uavMap));
            tr.Field("globalTarget").SetValue(new GlobalTargetInfo(site));
            Find.WorldObjects.Add(shell);
            bool flying = (bool)AccessTools.Method(shell.GetType(), "TryTravel").Invoke(shell, new object[] { uavMap.Tile, site.Tile });
            int t = TickUntil(() => shell.Destroyed, 2000);
            Check(flying && ShHealth(site) < 1f, "A CE howitzer shell damages the site", t + " ticks, health " + (ShHealth(site) * 100f).ToString("0.0") + "%");
            Check(ShBase(site).RetaliationPending, "It provokes the same missile counterstrike");
            site.Destroy();
        }

        private static void ShellingCancelled()
        {
            Section("CE shelling: no counterstrike");
            Site site = ShMakeSite(2, 6f, 14f);
            ShBase(site).Notify_Bombarded(Faction.OfPlayer, ShFreeTile(5f, 12f));
            Check(!ShBase(site).RetaliationPending, "None when there is no map where the shells came from");
            ShStrike(site);
            Check(ShBase(site).RetaliationPending, "The early launch site responds");
            ShSetHealth(site, 0.001f);
            int before = ShMissiles().Count;
            ShStrike(site);
            Check(site.Destroyed, "Shelling alone can destroy a launch site");
            TickFor(30);
            Check(ShMissiles().Count == before && !Find.WorldObjects.Contains(site), "A site destroyed before its counterstrike does not fire");
        }

        private static void ShellingOnMap()
        {
            Section("CE shelling: site map loaded");
            // 沒有殖民者在場時遊戲會立刻收走地圖；這裡只測發射架，不派人進去。
            var harmony = new Harmony("dmse.autotest.ceshelling");
            MethodInfo remove = AccessTools.Method(typeof(MapParent), nameof(MapParent.CheckRemoveMapNow));
            harmony.Patch(remove, prefix: new HarmonyMethod(typeof(AutoTest), nameof(SkipOriginal)));
            Site site = ShMakeSite(1, 16f, 19f);
            Map map = GetOrGenerateMapUtility.GetOrGenerateMap(site.Tile, new IntVec3(100, 1, 100), null);
            MapComponent_MissileBase comp = map.GetComponent<MapComponent_MissileBase>();
            MethodInfo find = AccessTools.Method(typeof(MapComponent_MissileBase), "FindPlayerTargetsInRange");
            MissileConfig cfg = ShBase(site).BuildFireConfig();
            bool InRange() => ((List<MapParent>)find.Invoke(comp, new object[] { site, ShBase(site).Props.range, cfg })).Contains(uavMap.Parent);
            Check(!InRange(), "The gun's map is out of the launchers' normal range");
            float health = ShHealth(site);
            ShStrike(site);
            Check(site.HasMap, "The site map is still loaded when the shell arrives");
            Check(InRange(), "After a shell lands, the launchers may fire at it");
            Check(ShHealth(site) == health && !ShBase(site).RetaliationPending, "No site health is lost and no abstract salvo is scheduled");
            List<WorldObject_IncomingMissile> before = ShMissiles();
            int t = TickUntil(() => ShMissiles().Except(before).Any(m => m.destinationTile == uavMap.Tile), 2500);
            WorldObject_IncomingMissile fired = ShMissiles().Except(before).FirstOrDefault(m => m.destinationTile == uavMap.Tile);
            Check(fired != null, "The launchers on the map actually fire back", fired == null ? "none in " + t + " ticks" : "after " + t + " ticks, range limit " + fired.EffectiveRange);
            ShSetField(site, "retaliationWindowEnd", Find.TickManager.TicksGame);
            Check(!InRange(), "The exception ends after a day");
            harmony.Unpatch(remove, HarmonyPatchType.Prefix, "dmse.autotest.ceshelling");
        }

        private static void ShellingSave()
        {
            Section("CE shelling: save and load");
            foreach (WorldObject_IncomingMissile m in ShMissiles()) { m.Destroy(); }
            Check(ShBase(shSite).RetaliationPending, "A counterstrike is pending before saving");
            shSavedHealth = ShHealth(shSite);
            PlanetTile tile = shSite.Tile;
            ceGunId = tile.ToString();
            GameDataSaveLoader.SaveGame(ShellingSaveName);
            uavMap = null;
            shGun = null;
            shComp = null;
            shSite = null;
            GameDataSaveLoader.LoadGame(ShellingSaveName);
            waitFrames = 60;
        }

        private static void ShellingReloaded()
        {
            Section("CE shelling: after loading");
            shSite = Find.WorldObjects.AllWorldObjects.OfType<Site>().FirstOrDefault(s => s.Tile.ToString() == ceGunId);
            Check(shSite != null && UnityEngine.Mathf.Abs(ShHealth(shSite) - shSavedHealth) < 0.01f, "Site health is saved", shSite == null ? "no site" : ShHealth(shSite).ToString("0.000"));
            Check(shSite != null && ShBase(shSite).RetaliationPending, "So is the pending counterstrike");
            if (shSite != null)
            {
                ShSetField(shSite, "retaliationTick", Find.TickManager.TicksGame + 5);
                List<WorldObject_IncomingMissile> before = ShMissiles();
                TickFor(10);
                Check(ShMissiles().Except(before).Any(), "It still fires after loading");
            }
            List<string> bad = errors.Skip(shErrors).Where(e => e.Contains("Exception") || e.Contains("Fortified") || e.Contains("CE:")).ToList();
            Check(bad.Count == 0, "No errors in the whole run", string.Join(" | ", bad.Take(3)));
        }
    }
}

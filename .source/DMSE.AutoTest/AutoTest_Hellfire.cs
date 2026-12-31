using DMSE;
using Fortified;
using RimWorld;
using RimWorld.Planet;
using System.Collections.Generic;
using System.Linq;
using Verse;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 先進通用導彈（-Only hellfire）：定義在 FFF、DMSE 補丁有套上、舊存檔的名稱讀得回來、輕型發射架能裝填並射向世界目標、落點會爆炸。
    /// The advanced general-purpose missile (Hellfire): FFF defs plus DMSE's patches, old save names, a world launch and an impact.
    /// </summary>
    public static partial class AutoTest
    {
        private static readonly string[] HellfireParts =
        {
            "Warhead_HEAT", "Warhead_BlastFrag", "Warhead_Thermobaric", "Warhead_Kinetic",
            "Guidance_Inertial", "Guidance_Imaging", "Guidance_IIR", "Guidance_Laser", "Guidance_MMW",
            "Payload_None", "Payload_HE", "Payload_FragSleeve", "Payload_Chaff",
        };

        private static void HellfireStep(int n)
        {
            switch (n)
            {
                case 0: AirDefenseSetup(); break;
                case 1: HellfireDefs(); break;
                case 2: HellfireLaunch(); break;
                case 3: HellfireImpact(); break;
                default: AirCombatEvents.Raised -= OnAirCombat; Finish(); break;
            }
        }

        private static MissilePartDef HfPart(string name) => DefDatabase<MissilePartDef>.GetNamedSilentFail("FFF_Hellfire_" + name);

        private static string Costs(List<ThingDefCountClass> list) => string.Join(" ", (list ?? new List<ThingDefCountClass>()).Select(c => c.thingDef.defName + c.count).OrderBy(s => s, System.StringComparer.Ordinal));

        private static void HellfireDefs()
        {
            Section("Hellfire: defs");
            ThingDef item = Td("FFF_Missile_Hellfire");
            MissileBodyDef body = DefDatabase<MissileBodyDef>.GetNamedSilentFail("FFF_MissileBody_Hellfire");
            List<string> missing = HellfireParts.Where(p => HfPart(p) == null).ToList();
            Check(item != null && body != null && missing.Count == 0, "Item, body and 13 parts exist", string.Join(", ", missing));
            if (item == null || body == null || missing.Count > 0) { return; }
            Check(item.modContentPack?.PackageId.Contains("framework") == true, "Defined by FFF", item.modContentPack?.PackageId);
            List<string> leftovers = GenDefDatabase.AllDefTypesWithDatabases().SelectMany(t => GenDefDatabase.GetAllDefsInDatabaseForDef(t))
                .Where(d => d.defName.StartsWith("DMSE_AdvLight_") || (d.defName.Contains("AdvancedLight") && !d.defName.StartsWith("DMSE_Namer"))).Select(d => d.defName).ToList();
            Check(leftovers.Count == 0, "No def keeps an old name", string.Join(", ", leftovers));
            Check(item.BaseMarketValue == 1900f && item.tradeability == Tradeability.Sellable && item.tickerType == TickerType.Rare, "Price and trade are as DMSE sets them", item.BaseMarketValue + ", " + item.tradeability + ", " + item.tickerType);
            Check(Costs(item.costList) == "Chemfuel170 ComponentIndustrial4 ComponentSpacer3 DMSE_Graphene24 DMSE_TantastenAlloy19", "Materials", Costs(item.costList));
            RecipeDef recipe = DefDatabase<RecipeDef>.GetNamedSilentFail("Make_FFF_Missile_Hellfire");
            Check(recipe != null && recipe.AllRecipeUsers.Any(u => u.defName == "DMS_TableMachinePrinter") && recipe.researchPrerequisite?.defName == "DMSE_IntegratedCircuits", "Recipe bench and research", recipe?.researchPrerequisite?.defName);
            Check(item.GetModExtension<MissileItemExtension>() == null && item.HasComp(typeof(CompMissileConfig)) && item.HasComp(typeof(CompRenameable)) && item.inspectorTabs?.Contains(typeof(ITab_MissileAssembly)) == true, "It can be customised and renamed");
            Check(item.GetCompProperties<CompProperties_DurabilityDecay>()?.shelterBuildings?.Count == 6, "Decays outside its racks");
            Check(body.namer?.defName == "DMSE_Namer_AdvancedLight" && !body.expandingIconPath.NullOrEmpty(), "Design names and world icon", body.namer?.defName);

            var expected = new Dictionary<string, string>
            {
                { "Warhead_HEAT", "DMSE_IntegratedCircuits|DMSE_TantastenAlloy6 Steel40" },
                { "Warhead_BlastFrag", "DMSE_IntegratedCircuits|Chemfuel25 Steel30" },
                { "Warhead_Thermobaric", "DMSE_IntegratedCircuits|Chemfuel35 DMSE_TantastenAlloy8 Steel25" },
                { "Warhead_Kinetic", "DMSE_IntegratedCircuits|DMSE_TantastenAlloy10 Steel20" },
                { "Guidance_Inertial", "|" },
                { "Guidance_Imaging", "DMSE_IntegratedCircuits|ComponentIndustrial4 ComponentSpacer1" },
                { "Guidance_IIR", "DMSE_IntegratedAirDefense|ComponentIndustrial3" },
                { "Guidance_Laser", "DMSE_FireControlNetwork|ComponentIndustrial3 ComponentSpacer1" },
                { "Guidance_MMW", "DMSE_RadarNetwork|ComponentIndustrial4 ComponentSpacer2" },
                { "Payload_None", "|" },
                { "Payload_HE", "DMSE_LoiteringMunitions|Chemfuel20 Steel20" },
                { "Payload_FragSleeve", "DMSE_IntegratedCircuits|Steel20" },
                { "Payload_Chaff", "DMSE_FireControlNetwork|ComponentIndustrial3 Steel15" },
            };
            List<string> wrong = new List<string>();
            foreach (KeyValuePair<string, string> e in expected)
            {
                MissilePartDef part = HfPart(e.Key);
                string now = string.Join(",", (part.researchPrerequisites ?? new List<ResearchProjectDef>()).Select(r => r.defName)) + "|" + Costs(part.costList);
                if (now != e.Value) { wrong.Add(e.Key + ": " + now); }
                if (!part.CompatibleWith(body) || part.label.NullOrEmpty() || part.description.NullOrEmpty()) { wrong.Add(e.Key + ": fit or text"); }
            }
            Check(wrong.Count == 0, "Every part keeps its research, materials and text", string.Join("; ", wrong));
            MissileBodyDef maverick = DefDatabase<MissileBodyDef>.GetNamed("DMSE_MissileBody_Maverick");
            Check(HfPart("Guidance_Imaging").CompatibleWith(maverick) && MissileConfig.NewWithDefaults(maverick).parts.Contains(HfPart("Guidance_Imaging")), "The Maverick still uses the imaging seeker");
            foreach (string borrower in new[] { "DMSE_Light_Payload_Chaff", "DMSE_AdvCruise_Payload_Chaff" })
            {
                Check(DefDatabase<MissilePartDef>.GetNamed(borrower).label == HfPart("Payload_Chaff").label, borrower + " still borrows the chaff text");
            }
            foreach (string holder in new[] { "DMSE_Building_LightMissileLauncher", "DMSE_Building_LightMissileVLS", "DMSE_Building_NLOSLauncher", "DMSE_Building_RotaryLauncher", "DMSE_MissileRack", "DMSE_MissileAssemblyBench" })
            {
                Check(Td(holder)?.building?.fixedStorageSettings?.filter.Allows(item) == true, holder + " accepts it");
            }
            Check(item.graphicData.Graphic?.MatSingle != BaseContent.BadMat && body.launchProjectile.graphicData.Graphic?.MatSingle != BaseContent.BadMat && body.incomingSkyfaller.graphicData.Graphic?.MatSingle != BaseContent.BadMat, "Textures load from FFF");
            MissileConfig config = MissileConfig.NewWithDefaults(body);
            Check(config.DamageAmount == 250 && UnityEngine.Mathf.Approximately(config.ExplosionRadius, 3f) && config.parts.Count == 3, "Default build is unchanged", config.DamageAmount + " damage, radius " + config.ExplosionRadius + ", range " + config.Range);

            Section("Hellfire: old saves");
            const string oldConfig = "<body>DMSE_MissileBody_AdvancedLight</body><parts><li>DMSE_AdvLight_Warhead_Thermobaric</li><li>DMSE_AdvLight_Guidance_MMW</li><li>DMSE_AdvLight_Payload_Chaff</li></parts>";
            Thing old = LoadOld("ThingWithComps", "DMSE_Missile_AdvancedLight", "<config>" + oldConfig + "</config><defaultsSeeded>False</defaultsSeeded>");
            MissileConfig oldBuild = old?.TryGetComp<CompMissileConfig>()?.config;
            Check(old?.def == item && oldBuild?.body == body && oldBuild.parts.SequenceEqual(new[] { HfPart("Warhead_Thermobaric"), HfPart("Guidance_MMW"), HfPart("Payload_Chaff") }), "A stored custom missile keeps its parts", old?.def.defName + ", " + oldBuild?.parts.Count);
            foreach (string part in HellfireParts)
            {
                string now = BackCompatibility.BackCompatibleDefName(typeof(MissilePartDef), "DMSE_AdvLight_" + part);
                if (now != "FFF_Hellfire_" + part) { Check(false, part + " name converts", now); }
            }
            Check(BackCompatibility.BackCompatibleDefName(typeof(ThingDef), "DMSE_Incoming_AdvancedLightMissile") == body.incomingSkyfaller.defName
                && BackCompatibility.BackCompatibleDefName(typeof(ThingDef), "DMSE_Launch_AdvancedLight") == body.launchProjectile.defName, "Missiles in flight convert");
            Check(BackCompatibility.BackCompatibleDefName(typeof(RecipeDef), "Make_DMSE_Missile_AdvancedLight") == recipe?.defName, "A bill converts");
            MissileDesignBlueprint design = new MissileDesignBlueprint { bodyDefName = "DMSE_MissileBody_AdvancedLight", partDefNames = new List<string> { "DMSE_AdvLight_Warhead_HEAT", "DMSE_AdvLight_Guidance_IIR", "DMSE_AdvLight_Payload_None" } };
            Check(design.ToConfig()?.parts.Count == 3, "A saved design still works", design.unusableReason);
            if (oldBuild != null)
            {
                string key = StrikeRoundUtility.GroupKey(oldBuild, old);
                string oldKey = StrikeRoundUtility.CurrentGroupKey("DMSE_MissileBody_AdvancedLight|DMSE_AdvLight_Guidance_MMW|DMSE_AdvLight_Payload_Chaff|DMSE_AdvLight_Warhead_Thermobaric");
                Check(oldKey == key, "A saved loadout still matches", oldKey + " / " + key);
            }
        }

        private static void HellfireLaunch()
        {
            Section("Hellfire: world strike from the light missile launcher");
            BuildBattery(new BVRBenchmarkDefense { buildings = new List<ThingDefCountClass> { new ThingDefCountClass(Td("DMSE_FireControlRadar"), 1), new ThingDefCountClass(Td("DMSE_Building_LightMissileLauncher"), 1) } });
            Building launcher = adBattery[1];
            Thing round = ThingMaker.MakeThing(Td("FFF_Missile_Hellfire"));
            ThingOwner held = launcher.GetComp<CompMissileRackStorage>()?.HeldContainer ?? (launcher as IThingHolder)?.GetDirectlyHeldThings();
            Check(held != null && held.TryAdd(round), "It loads into the launcher");
            PlanetTile tile = TileAtDistance(uavMap.Tile, 2f, 5f);
            Settlement site = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
            site.Tile = tile;
            site.SetFaction(adEnemy);
            site.Name = "Hellfire target";
            Find.WorldObjects.Add(site);
            ManBattery();
            TickFor(5);
            CompMissileLauncher_WorldTargeting comp = launcher.AllComps.OfType<CompMissileLauncher_WorldTargeting>().FirstOrDefault();
            WorldObject_OutgoingMissile missile = comp?.TryLaunchRound(new GlobalTargetInfo(site), round, false, out string why);
            Check(missile != null, "The launcher fires it", comp?.SingleLaunchDisabledReason());
            if (missile == null) { site.Destroy(); return; }
            Check(missile.skyfallerIncoming == Td("FFF_Incoming_Hellfire") && round.Destroyed, "The round is used and will arrive as itself");
            bool climbed = TickUntil(() => uavMap.listerThings.ThingsOfDef(Td("FFF_Launch_Hellfire")).Count > 0, 600) < 600;
            Check(climbed, "It climbs off the launcher");
            int t = TickUntil(() => missile.Spawned, 1200);
            Check(missile.Spawned, "It reaches the world map", t + " ticks");
            if (!missile.Destroyed) { missile.Destroy(); }
            site.Destroy();
        }

        private static void HellfireImpact()
        {
            Section("Hellfire: impact");
            BuildBattery(new BVRBenchmarkDefense { buildings = new List<ThingDefCountClass>() });
            IntVec3 cell = uavMap.Center;
            Building wall = (Building)GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), cell, uavMap);
            MissileBodyDef body = DefDatabase<MissileBodyDef>.GetNamed("FFF_MissileBody_Hellfire");
            MissileConfig config = new MissileConfig(body) { parts = new List<MissilePartDef> { HfPart("Warhead_HEAT"), HfPart("Guidance_Inertial"), HfPart("Payload_None") } };
            Thing thing = MissileProjectileMaker.SpawnIncoming(body.incomingSkyfaller, cell, uavMap);
            var incoming = (IIncomingMissile)thing;
            incoming.Config = config;
            incoming.WorldPhaseDone = true;
            incoming.Attacker = adEnemy;
            int hp = wall.HitPoints;
            TickUntil(() => thing.Destroyed, 2000);
            TickFor(60);
            Check(thing.Destroyed && (wall.Destroyed || wall.HitPoints < hp), "It dives and explodes on the spot", wall.Destroyed ? "wall destroyed" : hp + " -> " + wall.HitPoints);
        }
    }
}

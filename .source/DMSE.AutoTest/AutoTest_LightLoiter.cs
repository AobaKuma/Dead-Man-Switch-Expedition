using Fortified;
using RimWorld;
using System.Collections.Generic;
using System.Linq;
using Verse;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 輕型巡飛彈（-Only lightloiter）：定義在 FFF、DMSE 補丁有套上、舊存檔的名稱讀得回來、單兵發射具能裝填並射出、升空後落回本圖。
    /// The light loitering munition: FFF defs plus DMSE's patches, old save names, and a full shot from the shoulder launcher.
    /// </summary>
    public static partial class AutoTest
    {
        private static void LightLoiterStep(int n)
        {
            switch (n)
            {
                case 0: AirDefenseSetup(); break;
                case 1: LightLoiterDefs(); break;
                case 2: LightLoiterShot(); break;
                default: AirCombatEvents.Raised -= OnAirCombat; Finish(); break;
            }
        }

        private static ThingDef Td(string name) => DefDatabase<ThingDef>.GetNamedSilentFail(name);

        private static void LightLoiterDefs()
        {
            Section("Light loitering munition: defs");
            ThingDef item = Td("FFF_Missile_LightLoiter");
            MissileBodyDef body = DefDatabase<MissileBodyDef>.GetNamedSilentFail("FFF_MissileBody_LightLoiter");
            MissilePartDef loiter = DefDatabase<MissilePartDef>.GetNamedSilentFail("FFF_Payload_Loiter");
            Check(item != null && body != null && loiter != null, "Item, body and loiter flight control exist");
            if (item == null || body == null || loiter == null) { return; }
            Check(item.modContentPack?.PackageId.Contains("framework") == true, "Defined by FFF", item.modContentPack?.PackageId);
            List<string> leftovers = GenDefDatabase.AllDefTypesWithDatabases().SelectMany(t => GenDefDatabase.GetAllDefsInDatabaseForDef(t))
                .Where(d => d.defName.Contains("Sabre") || d.defName == "DMSE_Payload_Loiter").Select(d => d.defName).ToList();
            Check(leftovers.Count == 0, "No def keeps an old name", string.Join(", ", leftovers));
            Check(item.BaseMarketValue == 650f && item.tradeability == Tradeability.Sellable && item.tickerType == TickerType.Rare, "Price and trade are as DMSE sets them", item.BaseMarketValue + ", " + item.tradeability + ", " + item.tickerType);
            Check(item.costList.Select(c => c.thingDef.defName + c.count).OrderBy(s => s).SequenceEqual(new[] { "Chemfuel20", "ComponentStamped3", "Tungsteel5" }), "Materials", string.Join(", ", item.costList.Select(c => c.thingDef.defName + " " + c.count)));
            RecipeDef recipe = DefDatabase<RecipeDef>.GetNamedSilentFail("Make_FFF_Missile_LightLoiter");
            Check(recipe != null && recipe.AllRecipeUsers.Any(u => u.defName == "DMS_TableMachinePrinter") && recipe.researchPrerequisite?.defName == "DMSE_FireControlNetwork", "Recipe bench and research", recipe?.researchPrerequisite?.defName);
            CompProperties_DurabilityDecay decay = item.GetCompProperties<CompProperties_DurabilityDecay>();
            Check(decay?.shelterBuildings?.Count == 3 && item.HasComp(typeof(CompRenameable)), "Decays outside its racks and can be renamed", decay?.shelterBuildings?.Count.ToString());
            foreach (string holder in new[] { "DMSE_LoiteringRack", "DMSE_Building_LoiteringLauncher", "DMSE_Building_RotaryLauncher" })
            {
                Check(Td(holder)?.building?.fixedStorageSettings?.filter.Allows(item) == true, holder + " accepts it");
            }
            MissileConfig config = MissileConfig.NewWithDefaults(body);
            Check(config.parts.Count == 2 && config.LoiterTicks == 2500, "Default seeker and loiter time", config.parts.Count + " parts, " + config.LoiterTicks);
            Check(item.graphicData.Graphic?.MatSingle != null && body.launchProjectile.graphicData.Graphic?.MatSingle != BaseContent.BadMat && item.graphicData.Graphic.MatSingle != BaseContent.BadMat, "Textures load from FFF");
            MissileBodyDef shahed = DefDatabase<MissileBodyDef>.GetNamedSilentFail("DMSE_MissileBody_Shahed");
            Check(shahed != null && loiter.CompatibleWith(shahed), "The long-range loitering munition can still take the loiter flight control");

            Section("Light loitering munition: old saves");
            const string oldConfig = "<body>DMSE_MissileBody_Sabre</body><parts><li>DMSE_Sabre_Guidance_Imaging</li><li>DMSE_Payload_Loiter</li></parts>";
            Thing old = LoadOld("ThingWithComps", "DMSE_Missile_Sabre", "");
            Check(old?.def == item && MissileItemExtension.ConfigFor(old)?.body == body, "A stored missile loads", old?.def.defName);
            CompManPortableSAM launcher = LoadOld("Apparel", "DMSE_Apparel_SamLauncher", "<remainingCharges>1</remainingCharges><manPortableSamLoadedConfigs><li>" + oldConfig + "</li></manPortableSamLoadedConfigs>")?.TryGetComp<CompManPortableSAM>();
            Check(launcher?.NextAmmoDef == item && launcher.NextConfig.parts.Count == 2 && !launcher.NextConfig.parts.Contains(null), "A launcher loaded with one keeps it", launcher?.NextAmmoDef?.defName);
            foreach (string kind in new[] { "Projectile", "Incoming", "Launch" })
            {
                string now = BackCompatibility.BackCompatibleDefName(typeof(ThingDef), "DMSE_" + kind + "_Sabre");
                Check(now == "FFF_" + kind + "_LightLoiter" && Td(now) != null, kind + " name converts", now);
            }
            Check(BackCompatibility.BackCompatibleDefName(typeof(RecipeDef), "Make_DMSE_Missile_Sabre") == recipe?.defName, "A bill converts");
        }

        private static void LightLoiterShot()
        {
            Section("Light loitering munition: shoulder launch");
            ThingDef item = Td("FFF_Missile_LightLoiter");
            Pawn shooter = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, mustBeCapableOfViolence: true));
            GenSpawn.Spawn(shooter, uavMap.Center + new IntVec3(-12, 0, 0), uavMap);
            Apparel gear = (Apparel)ThingMaker.MakeThing(Td("FFF_Apparel_StingerLauncher"));
            shooter.apparel.Wear(gear, false);
            CompManPortableSAM launcher = gear.GetComp<CompManPortableSAM>();
            launcher.UsedOnce();
            int before = launcher.RemainingCharges;
            launcher.ReloadFrom(ThingMaker.MakeThing(item));
            Check(launcher.RemainingCharges == before + 1 && launcher.NextAmmoDef == item, "It loads into the launcher", launcher.NextAmmoDef?.defName);
            Verb_LaunchManPortableLoiter verb = launcher.AllVerbs.OfType<Verb_LaunchManPortableLoiter>().FirstOrDefault();
            Check(verb != null && verb.Available() && launcher.CannotFireReason(shooter) != null, "The ground attack is available, air defence is not", launcher.CannotFireReason(shooter));
            if (verb == null) { return; }
            shooter.drafter.Drafted = true;
            IntVec3 aim = uavMap.Center + new IntVec3(12, 0, 0);
            Check(verb.TryStartCastOn(aim), "The shot starts");
            ThingDef up = Td("FFF_Launch_LightLoiter"), down = Td("FFF_Incoming_LightLoiter");
            bool launched = false;
            for (int i = 0; i < 600 && !launched; i++)
            {
                TickFor(1);
                launched = uavMap.listerThings.ThingsOfDef(up).Count > 0;
            }
            Check(launched && launcher.RemainingCharges == before, "It climbs out of the tube and uses one round");
            MapComponent_AirDefense air = uavMap.GetComponent<MapComponent_AirDefense>();
            bool Tracked() => air.Waves.Any(w => w.targets.Any(t => t.Payload?.def == down));
            for (int i = 0; i < 1200 && !Tracked(); i++) { TickFor(1); }
            TickFor(300);
            Check(Tracked(), "With no enemy near the spot it comes back and loiters");
            Pawn enemy = PawnGenerator.GeneratePawn(PawnKindDefOf.Pirate, adEnemy);
            GenSpawn.Spawn(enemy, aim + new IntVec3(3, 0, 0), uavMap);
            enemy.stances.stunner.StunFor(6000, null, false);
            float health = enemy.health.summaryHealth.SummaryHealthPercent;
            bool hit = false;
            for (int i = 0; i < 2200 && !hit; i++)
            {
                TickFor(1);
                hit = enemy.Dead || enemy.health.summaryHealth.SummaryHealthPercent < health;
            }
            Check(hit, "It dives on an enemy that appears near the spot");
        }
    }
}

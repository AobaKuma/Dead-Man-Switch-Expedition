using System.Collections.Generic;
using System.Linq;
using Fortified;
using RimWorld;
using UnityEngine;
using Verse;

namespace DMSE
{
    /// <summary>
    /// 防空攔截量化工具（開發者模式）的測試組合：要比較哪些防禦、哪些威脅。
    /// 見 docs/防空攔截量化工具.md。
    /// </summary>
    public class BVRBenchmarkDef : Def
    {
        public List<BVRBenchmarkDefense> defenses = new List<BVRBenchmarkDefense>();
        public List<MissileBodyDef> threats = new List<MissileBodyDef>();

        public override IEnumerable<string> ConfigErrors()
        {
            foreach (string error in base.ConfigErrors()) { yield return error; }
            foreach (BVRBenchmarkDefense defense in defenses)
            {
                if (defense.label.NullOrEmpty()) { yield return $"{defName}: a defense has no label"; }
                if (defense.buildings.NullOrEmpty() && !defense.IsAbstract)
                {
                    yield return $"{defName}: {defense.label} needs buildings, a doctrine or a site";
                }
            }
        }
    }

    /// <summary>一套防禦：建築清單，或沒有地圖的抽象據點（陣營準則／站點）。</summary>
    public class BVRBenchmarkDefense
    {
        public string label;
        public List<ThingDefCountClass> buildings;

        /// <summary>發射架裡裝的攔截彈。</summary>
        public ThingDef interceptor;

        /// <summary>除了彈艙內的一輪，交戰中還能補幾輪。</summary>
        public int reloads;

        public MissileDoctrineDef doctrine;
        public WorldObjectDef site;

        public bool IsAbstract => doctrine != null || site != null;

        public WorldObjectCompProperties_AirDefense SiteProps
            => site?.comps?.OfType<WorldObjectCompProperties_AirDefense>().FirstOrDefault();
    }

    /// <summary>防禦方展開後的參數。欄位直接指向 Def 的屬性物件，所以每次模擬前重建就會讀到調整後的值。</summary>
    public class BVRDefenseModel
    {
        public struct Radar { public float range; public int antiStealth; public float resolution; }
        public struct Launcher { public int cooldown; public int stock; public int aim; }
        public struct Ciws { public CompProperties_TerminalCIWS props; public float fuel; }

        public readonly List<Radar> radars = new List<Radar>();
        public readonly List<CompProperties_FireControlRadar> fireControls = new List<CompProperties_FireControlRadar>();
        public readonly List<Launcher> launchers = new List<Launcher>();
        public readonly List<Ciws> ciws = new List<Ciws>();
        public int channels;

        // 攔截彈（與 AirDefenseHooks.ShotFrom 相同；沒有彈體設定時係數為 1）
        public float interceptorSpeed = 1f;
        public float hitFactor = 1f;
        public float hitBonus;
        public int extraRolls;
        /// <summary>接戰距離（會合點到陣地的格數；最大值 0 = 不限）。</summary>
        public float minEngageTiles;
        public float maxEngageTiles;
        public float interceptorCost;

        public static BVRDefenseModel Build(BVRBenchmarkDefense d)
        {
            var m = new BVRDefenseModel();
            MissileConfig config = null;
            if (d.doctrine != null)
            {
                SettlementAirDefenseProps props = d.doctrine.settlementDefense;
                if (props == null) { return m; }
                m.AddAbstract(props.detectionRange, props.antiStealthLevel, props.FireControl, props.channels, props.maxStock, props.cooldownTicks);
                config = props.Interceptor;
                m.interceptorCost = BVRBenchmarkUtility.CostOf(props.interceptorBody);
            }
            else if (d.site != null)
            {
                WorldObjectCompProperties_AirDefense props = d.SiteProps;
                if (props == null) { return m; }
                m.AddAbstract(props.worldDetectionRange, props.antiStealthLevel,
                    props.fireControlDef?.comps?.OfType<CompProperties_FireControlRadar>().FirstOrDefault(),
                    props.channels, props.interceptorStock, props.launchCooldownTicks);
                config = new MissileConfig(props.interceptorBody);
                if (props.interceptorWarhead != null) { config.SetPart(MissilePartCategoryDefOf.Warhead, props.interceptorWarhead); }
                m.interceptorCost = BVRBenchmarkUtility.CostOf(props.interceptorBody);
            }
            else
            {
                config = BVRBenchmarkUtility.ConfigOf(d.interceptor);
                m.interceptorCost = d.interceptor?.BaseMarketValue ?? 0f;
                foreach (ThingDefCountClass entry in d.buildings ?? new List<ThingDefCountClass>())
                {
                    if (entry?.thingDef == null) { continue; }
                    for (int i = 0; i < entry.count; i++) { m.AddBuilding(entry.thingDef, d); }
                }
            }
            if (config != null)
            {
                WarheadEffect warhead = config.PartFor(MissilePartCategoryDefOf.Warhead)?.warheadEffect;
                m.interceptorSpeed = config.WorldSpeedFactor;
                m.hitFactor = config.InterceptHitFactor;
                m.minEngageTiles = config.MinEngageTiles;
                m.maxEngageTiles = config.MaxEngageTiles;
                m.hitBonus = warhead?.InterceptBonus(config.PayloadCapacity) ?? 0f;
                m.extraRolls = warhead?.ExtraInterceptRolls(config.PayloadCapacity) ?? 0;
            }
            return m;
        }

        private void AddAbstract(float range, int antiStealth, CompProperties_FireControlRadar fireControl, int channelCount, int stock, int cooldown)
        {
            radars.Add(new Radar { range = range, antiStealth = antiStealth });
            if (fireControl != null) { fireControls.Add(fireControl); }
            channels = channelCount;
            launchers.Add(new Launcher { cooldown = cooldown, stock = stock });
        }

        private void AddBuilding(ThingDef def, BVRBenchmarkDefense d)
        {
            foreach (CompProperties comp in def.comps)
            {
                switch (comp)
                {
                    case CompProperties_SearchRadar search:
                        radars.Add(new Radar { range = search.worldDetectionRange, antiStealth = search.antiStealthLevel, resolution = search.resolutionLevel });
                        break;
                    case CompProperties_FireControlRadar fireControl:
                        fireControls.Add(fireControl);
                        channels += fireControl.maxTargets;
                        break;
                    case CompProperties_MissileLauncher launcher when launcher.CanIntercept && d.interceptor != null:
                        int capacity = def.GetModExtension<MissileRackExtension>()?.capacity ?? 1;
                        launchers.Add(new Launcher { cooldown = launcher.reloadCooldownTicks, stock = capacity * (1 + Mathf.Max(0, d.reloads)), aim = def.GetModExtension<MissileLauncherExtension>()?.aimTicks ?? 0 });
                        break;
                    case CompProperties_TerminalCIWS gun:
                        ciws.Add(new Ciws { props = gun, fuel = def.GetCompProperties<CompProperties_Refuelable>()?.fuelCapacity ?? float.MaxValue });
                        break;
                }
            }
        }

        public float DetectionRange(AirTargetExtension target)
        {
            float best = 0f;
            foreach (Radar r in radars)
            {
                best = Mathf.Max(best, MissileWorldMotion.DetectionRange(r.range, r.antiStealth, target, r.resolution));
            }
            return best;
        }
    }

    /// <summary>一種來襲導彈展開後的參數（彈體的預設裝配）。</summary>
    public class BVRThreatModel
    {
        public AirTargetExtension signature;
        public AirDefenseTarget target;
        public float speed;
        public float jam;
        public int chaff;
        public int range;
        public bool decoy;
        public int fidelity;
        public float cost;

        public static BVRThreatModel Build(MissileBodyDef body)
        {
            MissileConfig config = MissileConfig.NewWithDefaults(body);
            AirTargetExtension props = body.incomingSkyfaller?.GetModExtension<AirTargetExtension>() ?? AirTargetExtension.Default;
            AirTrackSignature s = props.Signature;
            s.distanceLevel *= config.SignatureFactor;
            props = props.WithSignature(s);
            return new BVRThreatModel
            {
                signature = props,
                target = new AirDefenseTarget { stealthLevel = props.stealthLevel, speed = props.speed, altitude = props.altitude, domain = body.domain },
                speed = config.WorldSpeedFactor,
                jam = config.JamStrength,
                chaff = config.ChaffCharges,
                range = config.Range,
                decoy = body.decoy != null,
                fidelity = body.decoy?.fidelity ?? 0,
                cost = BVRBenchmarkUtility.CostOf(body),
            };
        }
    }

    public static class BVRBenchmarkUtility
    {
        /// <summary>物品出廠的裝配（同 <see cref="MissileItemExtension.ConfigFor"/>，但不必生成物品）；沒有宣告彈體時為 null。</summary>
        public static MissileConfig ConfigOf(ThingDef item)
        {
            MissileBodyDef body = BodyOf(item);
            return body != null ? MissileConfig.NewWithDefaults(body) : null;
        }

        public static MissileBodyDef BodyOf(ThingDef item)
            => item?.GetCompProperties<CompProperties_MissileConfig>()?.defaultBody ?? item?.GetModExtension<MissileItemExtension>()?.body;

        private static readonly Dictionary<MissileBodyDef, ThingDef> items = new Dictionary<MissileBodyDef, ThingDef>();

        /// <summary>這種彈體對應物品的市價；沒有對應物品（彈道導彈在井內組裝）時為 0。</summary>
        public static float CostOf(MissileBodyDef body)
        {
            if (body == null) { return 0f; }
            if (!items.TryGetValue(body, out ThingDef item))
            {
                item = DefDatabase<ThingDef>.AllDefsListForReading.FirstOrDefault(t => t.category == ThingCategory.Item && BodyOf(t) == body);
                items[body] = item;
            }
            return item?.BaseMarketValue ?? 0f;
        }

        public static string LabelOf(MissileBodyDef body) => body.label.NullOrEmpty() ? body.defName : body.LabelCap.ToString();
    }
}

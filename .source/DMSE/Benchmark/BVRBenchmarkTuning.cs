using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Fortified;
using RimWorld;
using UnityEngine;
using Verse;

namespace DMSE
{
    /// <summary>
    /// 一個可即時調整的 Def 數值。寫回的就是遊戲正在用的屬性物件，所以調完立刻影響目前這局（實機也能直接試）；
    /// 不存檔，重開遊戲即還原。
    /// </summary>
    public class BVRTunable
    {
        public string group;
        public string defName;
        public string typeName;
        public FieldInfo field;
        public object owner;
        public float original;
        public float step;

        public bool IsInt => field.FieldType == typeof(int);

        public float Value
        {
            get => Convert.ToSingle(field.GetValue(owner), CultureInfo.InvariantCulture);
            set
            {
                if (IsInt) { field.SetValue(owner, Mathf.RoundToInt(value)); }
                else { field.SetValue(owner, (float)Math.Round(value, 4)); }
            }
        }

        public bool Changed => Mathf.Abs(Value - original) > 0.00005f;
        public static string Format(float v) => v.ToString("0.####", CultureInfo.InvariantCulture);
    }

    public static class BVRBenchmarkTuning
    {
        private static readonly Dictionary<(object, string), BVRTunable> all = new Dictionary<(object, string), BVRTunable>();

        public static IEnumerable<BVRTunable> Changed => all.Values.Where(t => t.Changed);

        private static readonly string[] SearchFields = { "worldDetectionRange", "antiStealthLevel", "resolutionLevel" };
        private static readonly string[] FireControlFields =
        {
            "maxTargets", "powerLevel", "maxHitChance", "guidanceAccuracyTime", "maxRangeTicks", "lockOnTicks", "stealthMissFactor",
            "minInterceptAltitude", "maxInterceptAltitude", "decoyDiscrimination",
        };
        private static readonly string[] CiwsFields =
            { "interceptChance", "cooldownTicks", "shotsPerBurst", "ticksBetweenShots", "terminalWindowTicks", "fuelPerShot" };
        private static readonly string[] SettlementFields = { "detectionRange", "antiStealthLevel", "channels", "maxStock", "cooldownTicks" };
        private static readonly string[] SiteFields = { "worldDetectionRange", "antiStealthLevel", "channels", "interceptorStock", "launchCooldownTicks" };
        private static readonly string[] SignatureFields = { "distanceLevel", "stealthLevel", "speed", "altitude", "terminalInterceptFactor" };
        private static readonly string[] GlobalFields =
        {
            "interceptorSpeedMultiplier", "ticksPerTileAtSpeed1", "minInterceptMarginTicks", "scanIntervalTicks", "stealthDetectFactor",
            "antiStealthRangeBonusPerLevel", "minAltitudeFactor", "maxAltitudeFactor", "chaffBreakChance", "chaffLockDelayTicks",
            "waveMergeTicks", "windowPenaltyPerExtraTarget", "terminalWindowMaxTicks", "terminalWindowRefSpeed", "terminalWindowMinSpeedFactor", "airburstRadiusTiles",
        };

        /// <summary>影響這一格（防禦 × 威脅）結果的所有數值。</summary>
        public static List<BVRTunable> For(BVRBenchmarkDefense defense, MissileBodyDef threat)
        {
            var list = new List<BVRTunable>();
            if (defense.doctrine?.settlementDefense is SettlementAirDefenseProps settlement)
            {
                Add(list, "據點防空", defense.doctrine, settlement, SettlementFields);
                AddComps(list, settlement.fireControlDef, onlyFireControl: true);
                Add(list, "攔截彈", settlement.interceptorBody, settlement.interceptorBody, "interceptHitFactor", "baseWorldSpeedFactor", "minEngageTiles", "maxEngageTiles");
            }
            else if (defense.site != null && defense.SiteProps is WorldObjectCompProperties_AirDefense site)
            {
                Add(list, "站點防空", defense.site, site, SiteFields);
                AddComps(list, site.fireControlDef, onlyFireControl: true);
                Add(list, "攔截彈", site.interceptorBody, site.interceptorBody, "interceptHitFactor", "baseWorldSpeedFactor", "minEngageTiles", "maxEngageTiles");
            }
            else
            {
                foreach (ThingDefCountClass entry in defense.buildings ?? new List<ThingDefCountClass>()) { AddComps(list, entry.thingDef, onlyFireControl: false); }
                MissileBodyDef body = BVRBenchmarkUtility.BodyOf(defense.interceptor);
                if (body != null) { Add(list, "攔截彈", body, body, "interceptHitFactor", "baseWorldSpeedFactor", "minEngageTiles", "maxEngageTiles"); }
            }
            AirTargetExtension signature = threat.incomingSkyfaller?.GetModExtension<AirTargetExtension>();
            if (signature != null) { Add(list, "威脅特徵", threat.incomingSkyfaller, signature, SignatureFields); }
            Add(list, "威脅彈體", threat, threat, "baseWorldSpeedFactor");
            AirDefenseTuningDef tuning = AirDefenseTuningDef.Current;
            Add(list, "全域（影響所有組合）", tuning, tuning, GlobalFields);
            return list;
        }

        private static void AddComps(List<BVRTunable> list, ThingDef def, bool onlyFireControl)
        {
            if (def == null) { return; }
            foreach (CompProperties comp in def.comps)
            {
                if (comp is CompProperties_FireControlRadar) { Add(list, "火控", def, comp, FireControlFields); }
                if (onlyFireControl) { continue; }
                if (comp is CompProperties_SearchRadar) { Add(list, "搜索", def, comp, SearchFields); }
                if (comp is CompProperties_MissileLauncher launcher && launcher.CanIntercept)
                {
                    Add(list, "發射架", def, comp, "reloadCooldownTicks");
                    MissileRackExtension rack = def.GetModExtension<MissileRackExtension>();
                    if (rack != null) { Add(list, "發射架", def, rack, "capacity"); }
                    if (rack is MissileLauncherExtension { aimTicks: > 0 }) { Add(list, "發射架", def, rack, "aimTicks"); }
                }
                if (comp is CompProperties_TerminalCIWS) { Add(list, "CIWS", def, comp, CiwsFields); }
            }
        }

        private static void Add(List<BVRTunable> list, string kind, Def def, object owner, params string[] names)
        {
            foreach (string name in names)
            {
                if (!all.TryGetValue((owner, name), out BVRTunable t))
                {
                    FieldInfo field = owner.GetType().GetField(name, BindingFlags.Public | BindingFlags.Instance);
                    if (field == null || (field.FieldType != typeof(int) && field.FieldType != typeof(float))) { continue; }
                    t = new BVRTunable
                    {
                        group = kind + "：" + (def.label.NullOrEmpty() ? def.defName : def.LabelCap.ToString()),
                        defName = def.defName,
                        typeName = owner is Def ? null : owner.GetType().Name,
                        field = field,
                        owner = owner,
                    };
                    t.original = t.Value;
                    t.step = StepFor(t);
                    all[(owner, name)] = t;
                }
                if (!list.Contains(t)) { list.Add(t); }
            }
        }

        /// <summary>−／＋ 一次改多少：約原值的 5–10%，取整到好讀的數。</summary>
        private static float StepFor(BVRTunable t)
        {
            float v = Mathf.Abs(t.original);
            if (v < 0.0001f) { return t.IsInt ? 1f : 0.05f; }
            float raw = v * 0.1f;
            float magnitude = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(raw)));
            float lead = raw / magnitude;
            float step = (lead >= 5f ? 5f : lead >= 2f ? 2f : 1f) * magnitude;
            return t.IsInt ? Mathf.Max(1f, Mathf.Round(step)) : step;
        }

        public static void ResetAll()
        {
            foreach (BVRTunable t in all.Values) { t.Value = t.original; }
        }

        /// <summary>改過的數值，依 Def 分組，方便照著改 XML。</summary>
        public static string Export()
        {
            var sb = new StringBuilder();
            foreach (IGrouping<string, BVRTunable> def in Changed.GroupBy(t => t.defName))
            {
                sb.AppendLine(def.Key);
                foreach (BVRTunable t in def)
                {
                    sb.AppendLine($"  <{t.field.Name}>{BVRTunable.Format(t.Value)}</{t.field.Name}>  <!-- {(t.typeName != null ? t.typeName + "，" : "")}原值 {BVRTunable.Format(t.original)} -->");
                }
            }
            return sb.ToString();
        }
    }
}

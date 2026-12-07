using RimWorld;
using UnityEngine;
using Verse;

namespace DMSE
{
    /// <summary>
    /// 冰塊在高於 meltTemperature 的環境中融化：每度每天融掉 meltPerDegreePerDay 個（與堆疊大小無關；冰塊一格一塊時就是一塊的比例），
    /// 融化過程中依融掉的量連續放出煙霧（smokePerUnit）與污物（filths，皆為每融掉 1 個的總量）。物品需要 tickerType Rare。
    /// 只在地圖上（含被小人拿著）且非真空時融化；在商隊或運輸艙裡不處理。
    /// Ice that melts above meltTemperature: meltPerDegreePerDay units per degree per day regardless of stack size,
    /// releasing smokePerUnit blind smoke per unit (the frozen volatiles boil off). Needs tickerType Rare.
    /// Only melts on a map (including when carried) and not in vacuum; caravans and pods are left alone.
    /// </summary>
    public class CompProperties_IceMelt : CompProperties
    {
        public float meltTemperature = 0f;
        public float meltPerDegreePerDay = 6f;
        public int smokePerUnit = 60;
        /// <summary>融化時留下的污物；perUnit 是每融 1 個平均產生的污物層數。Filth left behind; perUnit = expected layers per melted unit.</summary>
        public System.Collections.Generic.List<MeltFilth> filths;

        public CompProperties_IceMelt()
        {
            compClass = typeof(CompIceMelt);
        }

        public override System.Collections.Generic.IEnumerable<StatDrawEntry> SpecialDisplayStats(StatRequest req)
        {
            foreach (StatDrawEntry entry in base.SpecialDisplayStats(req))
            {
                yield return entry;
            }
            yield return new StatDrawEntry(StatCategoryDefOf.BasicsNonPawn, "DMSE_IceMeltTemperature".Translate(),
                meltTemperature.ToStringTemperature("F0"), "DMSE_IceMeltTemperatureDesc".Translate(), 3000);
        }
    }

    public class MeltFilth
    {
        public ThingDef filth;
        public float perUnit = 0.1f;
    }

    public class CompIceMelt : ThingComp
    {
        private const int RareInterval = 250;
        private const float VacuumThreshold = 0.5f;

        private float meltProgress;

        public CompProperties_IceMelt Props => (CompProperties_IceMelt)props;

        private float Excess
        {
            get
            {
                Map map = parent.MapHeld;
                if (map == null)
                {
                    return 0f;
                }
                // 真空中沒有空氣導熱：太空地圖封閉坑道的房間溫度是預設值（約 21°C），不能拿來判斷。
                // No air to carry heat in vacuum; enclosed tunnels on space maps report a default room temperature.
                Room room = parent.PositionHeld.GetRoom(map);
                if (room != null && (room.ExposedToSpace || room.Vacuum >= VacuumThreshold))
                {
                    return 0f;
                }
                return Mathf.Max(0f, parent.AmbientTemperature - Props.meltTemperature);
            }
        }

        public override void CompTickRare()
        {
            base.CompTickRare();
            float excess = Excess;
            if (excess <= 0f)
            {
                return;
            }
            // 這次融掉的量（以「個」計，可小於 1）；煙霧與污物隨融化連續放出，不必等整個融完。
            // Amount melted this interval (in units, may be fractional); smoke and filth follow it continuously.
            float delta = Mathf.Min(excess * Props.meltPerDegreePerDay * RareInterval / GenDate.TicksPerDay,
                parent.stackCount - meltProgress);
            meltProgress += delta;
            Map map = parent.MapHeld;
            IntVec3 cell = parent.PositionHeld;
            if (cell.InBounds(map))
            {
                int smoke = GenMath.RoundRandom(Props.smokePerUnit * delta);
                if (smoke > 0)
                {
                    GasUtility.AddGas(cell, map, GasType.BlindSmoke, smoke);
                }
                if (Props.filths != null)
                {
                    foreach (MeltFilth entry in Props.filths)
                    {
                        int count = entry.filth == null ? 0 : GenMath.RoundRandom(entry.perUnit * delta);
                        if (count > 0)
                        {
                            // shouldPropagate：格子滿了就往鄰格擴散。Spread to neighbours once the cell is full.
                            FilthMaker.TryMakeFilth(cell, map, entry.filth, count, FilthSourceFlags.None, true);
                        }
                    }
                }
            }
            int melted = Mathf.FloorToInt(meltProgress + 0.0001f);
            if (melted <= 0)
            {
                return;
            }
            meltProgress = Mathf.Max(0f, meltProgress - melted);
            if (melted >= parent.stackCount)
            {
                parent.Destroy(DestroyMode.Vanish);
            }
            else
            {
                parent.SplitOff(melted).Destroy(DestroyMode.Vanish);
            }
        }

        public override void PreAbsorbStack(Thing otherStack, int count)
        {
            // 合併時依數量加權保留融化進度。Keep the melt progress weighted by count when stacks merge.
            CompIceMelt other = otherStack.TryGetComp<CompIceMelt>();
            if (other != null && parent.stackCount + count > 0)
            {
                meltProgress = (meltProgress * parent.stackCount + other.meltProgress * count) / (parent.stackCount + count);
            }
        }

        public override string CompInspectStringExtra()
        {
            float excess = Excess;
            if (excess <= 0f)
            {
                return null;
            }
            float perDay = excess * Props.meltPerDegreePerDay;
            int ticksLeft = Mathf.CeilToInt((parent.stackCount - meltProgress) / perDay * GenDate.TicksPerDay);
            return "DMSE_IceMelting".Translate(ticksLeft.ToStringTicksToPeriod());
        }

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Values.Look(ref meltProgress, "meltProgress", 0f);
        }
    }
}

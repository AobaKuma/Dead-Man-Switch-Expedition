using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace DMSE
{
    /// <summary>
    /// 存在存檔裡的撞擊時間線資料（docs/Hellfire撞擊坑_跨周目與回退梳理.md §7 R4）。
    /// 掛在 <see cref="WorldInfo"/> 上存讀，讀檔時比世界 genstep 先讀入（§3.3）。
    /// 地形本身由原版 tile 資料保存，這裡只記「哪些撞擊屬於這條時間線」，供回退偵測與劇情使用。
    /// </summary>
    public class ImpactTimelineData : IExposable
    {
        /// <summary>每次新遊戲唯一的局 ID（Guid）。舊存檔沒有時退回舊格式 seed:persistentRandomValue。</summary>
        public string campaignId;

        /// <summary>campaignId 是否為舊格式後備值（同 seed 不同局會相同）。</summary>
        public bool legacyCampaignId;

        /// <summary>舊存檔的 ownRecordIds 尚未從設定檔推回（需要讀檔完成後的 TicksGame）。</summary>
        public bool legacyOwnPending;

        /// <summary>這條時間線發生過的撞擊。撞擊時加入，隨存檔保存或回退。</summary>
        public List<string> ownRecordIds = new List<string>();

        /// <summary>新局生成時從設定檔繼承的別局撞擊（氣候舊坑）。</summary>
        public List<string> inheritedRecordIds = new List<string>();

        /// <summary>已提示過「時間線被擾動」的記錄，避免重複提示。</summary>
        public List<string> notifiedRecordIds = new List<string>();

        public void ExposeData()
        {
            Scribe_Values.Look(ref campaignId, "campaignId");
            Scribe_Collections.Look(ref ownRecordIds, "ownRecordIds", LookMode.Value);
            Scribe_Collections.Look(ref inheritedRecordIds, "inheritedRecordIds", LookMode.Value);
            Scribe_Collections.Look(ref notifiedRecordIds, "notifiedRecordIds", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.LoadingVars)
            {
                ownRecordIds ??= new List<string>();
                inheritedRecordIds ??= new List<string>();
                notifiedRecordIds ??= new List<string>();
            }
        }
    }

    public static class ImpactTimeline
    {
        private static readonly ConditionalWeakTable<WorldInfo, ImpactTimelineData> table = new ConditionalWeakTable<WorldInfo, ImpactTimelineData>();

        /// <summary>目前世界（含生成中的世界）的時間線資料；沒有世界時為 null。</summary>
        public static ImpactTimelineData Current
        {
            get
            {
                WorldInfo info = Find.World?.info;
                return info == null ? null : For(info);
            }
        }

        /// <summary>取得或建立。新建時視為新局，產生新的 Guid（不經過 Verse.Rand，不影響世界生成確定性）。</summary>
        public static ImpactTimelineData For(WorldInfo info)
        {
            return table.GetValue(info, _ => new ImpactTimelineData { campaignId = Guid.NewGuid().ToString("N") });
        }

        public static string LegacyCampaignId(WorldInfo info)
        {
            return info == null ? string.Empty : info.seedString + ":" + info.persistentRandomValue;
        }

        internal static void Expose(WorldInfo info)
        {
            ImpactTimelineData data = Scribe.mode == LoadSaveMode.Saving ? For(info) : null;
            Scribe_Deep.Look(ref data, "dmseImpactTimeline");
            if (Scribe.mode != LoadSaveMode.LoadingVars)
            {
                return;
            }
            if (data == null)
            {
                data = new ImpactTimelineData();
            }
            if (data.campaignId.NullOrEmpty())
            {
                // 裝 DMSE 這版以前的存檔：沿用舊格式，才對得上設定檔裡的舊記錄
                data.campaignId = LegacyCampaignId(info);
                data.legacyCampaignId = true;
                data.legacyOwnPending = true;
            }
            table.Remove(info);
            table.Add(info, data);
        }

        /// <summary>撞擊時呼叫：記錄屬於這條時間線。</summary>
        public static void RegisterOwnImpact(string recordId)
        {
            ImpactTimelineData data = Current;
            if (data != null && !recordId.NullOrEmpty() && !data.ownRecordIds.Contains(recordId))
            {
                data.ownRecordIds.Add(recordId);
            }
        }

        /// <summary>
        /// 回退偵測（§7 R5、D1：只顯示訊息）。設定檔中同局、但不在本存檔的撞擊：
        /// impactTick 已過 → 確定是回退分支，提示一次；未到 → 可能只是讀了較早的存檔，暫不判定。
        /// </summary>
        public static void CheckRollback()
        {
            ImpactTimelineData data = Current;
            IImpactCraterService service = ImpactCraterUtility.Service;
            if (data == null || service == null || Find.TickManager == null)
            {
                return;
            }
            IReadOnlyList<ImpactCraterRecord> records = service.GetRecords();
            if (records == null)
            {
                return;
            }
            int now = Find.TickManager.TicksGame;

            if (data.legacyOwnPending)
            {
                // 舊存檔沒有清單：同局且已經發生的撞擊視為本時間線（盡力而為）
                data.legacyOwnPending = false;
                for (int i = 0; i < records.Count; i++)
                {
                    ImpactCraterRecord rec = records[i];
                    if (IsSameCampaign(rec, data) && rec.impactTick <= now && !data.ownRecordIds.Contains(rec.recordId))
                    {
                        data.ownRecordIds.Add(rec.recordId);
                    }
                }
            }

            for (int i = 0; i < records.Count; i++)
            {
                ImpactCraterRecord rec = records[i];
                if (!IsSameCampaign(rec, data) || rec.impactTick > now)
                {
                    continue;
                }
                if (data.ownRecordIds.Contains(rec.recordId) || data.notifiedRecordIds.Contains(rec.recordId))
                {
                    continue;
                }
                data.notifiedRecordIds.Add(rec.recordId);
                Messages.Message("DMSE.Impact.TimelineDisturbed".Translate(rec.craterName), MessageTypeDefOf.NeutralEvent, historical: false);
            }
        }

        private static bool IsSameCampaign(ImpactCraterRecord rec, ImpactTimelineData data)
        {
            return rec != null
                && !rec.recordId.NullOrEmpty()
                && !rec.campaignId.NullOrEmpty()
                && string.Equals(rec.campaignId, data.campaignId, StringComparison.Ordinal);
        }
    }

    [HarmonyPatch(typeof(WorldInfo), nameof(WorldInfo.ExposeData))]
    public static class Patch_WorldInfo_ExposeData_ImpactTimeline
    {
        public static void Postfix(WorldInfo __instance)
        {
            ImpactTimeline.Expose(__instance);
        }
    }

    /// <summary>讀檔後與每遊戲日做一次回退偵測。只發訊息，不改遊戲狀態。</summary>
    public class GameComponent_ImpactTimeline : GameComponent
    {
        public GameComponent_ImpactTimeline(Game game)
        {
        }

        public override void LoadedGame()
        {
            ImpactTimeline.CheckRollback();
        }

        public override void GameComponentTick()
        {
            if (Find.TickManager.TicksGame % GenDate.TicksPerDay == 0)
            {
                ImpactTimeline.CheckRollback();
            }
        }
    }
}

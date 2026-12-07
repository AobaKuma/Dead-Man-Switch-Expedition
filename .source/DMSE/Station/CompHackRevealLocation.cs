using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.QuestGen;
using Verse;

namespace DMSE
{
    public class HackRevealOption
    {
        public QuestScriptDef quest;
        public float weight = 1f;
    }

    /// <summary>
    /// 駭入完成時，像軌道掃描儀一樣從清單挑一個機會任務（限時的軌道地點），並把 discoveryMethod 換成「解密的資料」。
    /// When hacked, picks an opportunity quest (a timed orbital location) from the list the way the orbital scanner does,
    /// with discoveryMethod set to the decrypted-data wording.
    /// </summary>
    public class CompProperties_HackRevealLocation : CompProperties
    {
        public List<HackRevealOption> quests = new List<HackRevealOption>();
        /// <summary>Keyed 字串，接在任務描述開頭。Keyed string that opens the quest description.</summary>
        public string discoveryMethodKey = "DMSE_QuestDiscoveredFromStationData";

        public CompProperties_HackRevealLocation()
        {
            compClass = typeof(CompHackRevealLocation);
        }

        public override IEnumerable<string> ConfigErrors(ThingDef parentDef)
        {
            foreach (string e in base.ConfigErrors(parentDef)) yield return e;
            if (quests.NullOrEmpty() || quests.Any(q => q.quest == null)) yield return "quests is empty or has a null quest";
        }
    }

    public class CompHackRevealLocation : ThingComp
    {
        public CompProperties_HackRevealLocation Props => (CompProperties_HackRevealLocation)props;

        public override void Notify_Hacked(Pawn hacker = null)
        {
            base.Notify_Hacked(hacker);
            Reveal();
        }

        /// <summary>
        /// 產生並發布一個任務（forced 指定時只用它）；沒有可用的任務時回傳 null。
        /// Generates and publishes one quest (only forced, if given); null if none can run.
        /// </summary>
        public Quest Reveal(QuestScriptDef forced = null)
        {
            Map map = parent.MapHeld;
            float points = map != null ? StorytellerUtility.DefaultThreatPointsNow(map) : StorytellerUtility.DefaultSiteThreatPointsNow();
            string discovery = Props.discoveryMethodKey.Translate();
            var slate = new Slate();
            slate.Set("points", points);
            slate.Set("discoveryMethod", discovery);

            List<HackRevealOption> options = Props.quests
                .Where(o => o.quest != null && (forced != null ? o.quest == forced : o.weight > 0f) && o.quest.CanRun(slate, map)).ToList();
            if (!options.TryRandomElementByWeight(o => o.weight, out HackRevealOption pick))
            {
                Messages.Message("DMSE_HackRevealNothing".Translate(parent.Named("SUBJECT")), parent, MessageTypeDefOf.NeutralEvent, false);
                return null;
            }

            Quest quest = QuestUtility.GenerateQuestAndMakeAvailable(pick.quest, slate);
            if (!quest.hidden && pick.quest.sendAvailableLetter)
                QuestUtility.SendLetterQuestAvailable(quest, discovery);
            return quest;
        }
    }
}

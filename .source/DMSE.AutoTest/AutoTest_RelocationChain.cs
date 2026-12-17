using Fortified;
using RimWorld;
using System.Collections.Generic;
using System.Linq;
using Verse;
using Verse.AI;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 拖車系統 P4（-Only relocation）：同一台車接著搬下一單，全部搬完才歸位。
    /// Tow carts P4: one cart serves several orders in a row and is parked once at the end.
    /// </summary>
    public static partial class AutoTest
    {
        private static Building chainCart;
        private static List<Building> chainLoads;
        private static Pawn chainPawn;

        private static readonly IntVec3 ChainHome = new IntVec3(-12, 0, 0);

        /// <summary>一台車、三座建築排成一列（由近到遠），各往右搬 12 格。</summary>
        private static void ChainSetup(string loadDef = "AutoTest_LoadRequired")
        {
            RelocReset();
            chainCart = RelocSpawn("AutoTest_TowCart", ChainHome, Rot4.South);
            chainLoads = new[] { 0, 6, -6 }.Select(z => RelocSpawn(loadDef, new IntVec3(-5, 0, z), Rot4.North)).ToList();
            chainPawn = RelocPawn(new IntVec3(-10, 0, 0));
            RelocHelper(chainPawn);
            chainPawn.health.RemoveAllHediffs(); // 隨機生成的人可能自帶要治療的病，那種人不會接下一單
            chainPawn.workSettings.SetPriority(WorkTypeDefOf.Hauling, 0);
        }

        private static IntVec3 ChainTarget(int i) => new IntVec3(7, 0, new[] { 0, 6, -6 }[i]);

        private static void ChainOrder(int i) => chainLoads[i].GetComp<CompRelocatable>().SetOrder(relocOrigin + ChainTarget(i), Rot4.East);

        private static bool ChainDone(int i) => RelocAt(chainLoads[i], ChainTarget(i), Rot4.East);

        private static bool ChainHomeAgain => RelocAt(chainCart, ChainHome, Rot4.South) && !chainCart.GetComp<CompTowCart>().NeedsReturn;

        /// <summary>跑到車落地為止；回傳送達的順序。</summary>
        private static List<int> ChainRun(int max = 15000)
        {
            List<int> order = new List<int>();
            for (int t = 0; t < max && (t < 5 || !chainCart.Spawned || chainPawn.CurJobDef?.defName == "FFF_RelocateBuilding"); t++)
            {
                Find.TickManager.DoSingleTick();
                for (int i = 0; i < chainLoads.Count; i++)
                {
                    if (!order.Contains(i) && ChainDone(i)) { order.Add(i); }
                }
            }
            return order;
        }

        private static void RelocationChain()
        {
            Section("Relocation P4: three orders, one trip");
            ChainSetup();
            for (int i = 0; i < 3; i++) { ChainOrder(i); }
            if (!RelocStart(chainPawn, chainLoads[0], "Chain")) { return; }
            Job first = chainPawn.CurJob;
            TickUntil(() => ChainDone(0), 6000);
            TickFor(5);
            RelocationEntry e = RelocEntryOf(chainPawn);
            Check(chainPawn.CurJob == first && e?.stage == RigStage.Fetching && e.building == chainCart, "After the first building the same job goes on with the empty cart", e?.stage.ToString());
            Info("Colonist: food " + chainPawn.needs.food?.CurCategory + ", rest " + chainPawn.needs.rest?.CurCategory + ", slot " + chainPawn.timetable?.CurrentAssignment + ", queue " + chainPawn.jobs.jobQueue.Count
                + ", medical " + HealthAIUtility.ShouldSeekMedicalRest(chainPawn) + ", hediffs " + string.Join(",", chainPawn.health.hediffSet.hediffs.Select(h => h.def.defName + (h.TendableNow() ? "(tend)" : "")))
                + "; can work " + string.Join(",", relocTransit.Orders.Select(o => o.parent.ToString() + (chainPawn.CanReserve(o.parent) ? "" : " reserved") + (chainPawn.CanReach(o.parent, PathEndMode.Touch, Danger.Deadly) ? "" : " unreachable"))));
            Building second = chainPawn.CurJob?.targetA.Thing as Building;
            Check(second != null && second != chainLoads[0] && !chainPawn.CanReserveAndNothing(second), "It claimed the next building", second?.ToString());
            Info("Report: " + chainPawn.jobs.curDriver.GetReport());
            List<int> order = ChainRun();
            Check(order.Count == 3 && Enumerable.Range(0, 3).All(ChainDone), "All three are delivered before the cart touches the ground", "order " + string.Join(",", order));
            Check(ChainHomeAgain && relocTransit.Entries.Count == 0 && relocTransit.Orders.Count == 0, "The cart went home once, to its first place", RelocPose(chainCart));

            Section("Relocation P4: other orders are left alone");
            ChainSetup();
            ChainOrder(0);
            Building small = RelocSpawn("AutoTest_TowCart", new IntVec3(0, 0, 12), Rot4.North);
            small.SetForbidden(true);
            Building otherCart = RelocSpawn("AutoTest_TowCart", new IntVec3(-12, 0, 12), Rot4.North);
            // 拖車自己的搬移命令（cartUse None）不會被順路接走。
            otherCart.GetComp<CompRelocatable>().SetOrder(relocOrigin + new IntVec3(-9, 0, 12), Rot4.North);
            ChainOrder(1);
            chainLoads[1].SetForbidden(true);
            if (!RelocStart(chainPawn, chainLoads[0], "Unsuitable orders")) { return; }
            ChainRun();
            Check(ChainDone(0) && !ChainDone(1) && ChainHomeAgain, "A forbidden building is not picked up");
            Check(otherCart.GetComp<CompRelocatable>().HasOrder, "An order that needs no cart is not picked up");

            Section("Relocation P4: needs come first");
            ChainSetup();
            ChainOrder(0);
            ChainOrder(1);
            if (!RelocStart(chainPawn, chainLoads[0], "Hungry")) { return; }
            TickUntil(() => RelocEntryOf(chainPawn)?.stage == RigStage.Loaded, 6000);
            chainPawn.needs.food.CurLevelPercentage = 0.02f;
            Check(chainPawn.needs.food.CurCategory >= HungerCategory.UrgentlyHungry, "The colonist is very hungry", chainPawn.needs.food.CurCategory.ToString());
            ChainRun();
            Check(ChainDone(0) && !ChainDone(1) && ChainHomeAgain && chainLoads[1].GetComp<CompRelocatable>().HasOrder, "One delivery, then the cart is put away; the other order stays");

            Section("Relocation P4: a sick colonist");
            ChainSetup();
            ChainOrder(0);
            ChainOrder(1);
            chainPawn.health.AddHediff(HediffDef.Named("Flu"));
            Check(HealthAIUtility.ShouldSeekMedicalRest(chainPawn), "The colonist needs treatment");
            if (!RelocStart(chainPawn, chainLoads[0], "Sick")) { return; }
            ChainRun();
            Check(ChainDone(0) && !ChainDone(1) && ChainHomeAgain, "Same as hungry: one delivery, then the cart is put away");
            List<string> sick = new List<string>();
            for (int i = 0; i < 300; i++)
            {
                Pawn p = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
                if (HealthAIUtility.ShouldSeekMedicalRest(p)) { sick.Add(string.Join("+", p.health.hediffSet.hediffs.Where(h => h.TendableNow()).Select(h => h.def.defName))); }
                p.Destroy();
            }
            Info("Generated colonists that need treatment from the start: " + sick.Count + " of 300 (" + string.Join(", ", sick) + ")");

            Section("Relocation P4: the next order is cancelled on the way");
            ChainSetup();
            for (int i = 0; i < 3; i++) { ChainOrder(i); }
            if (!RelocStart(chainPawn, chainLoads[0], "Cancel next")) { return; }
            TickUntil(() => ChainDone(0), 6000);
            TickFor(10);
            int cancelled = chainLoads.IndexOf(chainPawn.CurJob?.targetA.Thing as Building);
            Check(cancelled > 0, "It is on the way to another building", cancelled.ToString());
            if (cancelled <= 0) { return; }
            chainLoads[cancelled].GetComp<CompRelocatable>().CancelOrder();
            ChainRun();
            Check(!ChainDone(cancelled) && ChainDone(3 - cancelled) && ChainHomeAgain, "It skips to the remaining order, then goes home");

            Section("Relocation P4: two colonists, one cart");
            ChainSetup();
            for (int i = 0; i < 3; i++) { ChainOrder(i); }
            Pawn mate = RelocPawn(new IntVec3(-10, 0, 3));
            RelocHelper(mate);
            chainPawn.workSettings.SetPriority(WorkTypeDefOf.Hauling, 1);
            int ticks = TickUntil(() => Enumerable.Range(0, 3).All(ChainDone) && ChainHomeAgain, 20000);
            Check(Enumerable.Range(0, 3).All(ChainDone) && ChainHomeAgain, "Both hauling on their own: everything is delivered and the cart is home", ticks + " ticks");
            RelocCustody();
        }

        private static bool CanReserveAndNothing(this Pawn p, Thing t) => !uavMap.reservationManager.ReservedBy(t, p);

        /// <summary>接手中斷的搬運後接著搬下一單，在去搬的路上存讀檔：步驟清單讀檔後要一致。</summary>
        private static void RelocationChainSave()
        {
            Section("Relocation P4: taken over, chained, then saved and loaded");
            ChainSetup();
            for (int i = 0; i < 3; i++) { ChainOrder(i); }
            if (!RelocStart(chainPawn, chainLoads[0], "Take over")) { return; }
            TickUntil(() => RelocEntryOf(chainPawn)?.stage == RigStage.Loaded, 6000);
            TickFor(40);
            chainPawn.drafter.Drafted = true;
            TickFor(2);
            chainPawn.drafter.Drafted = false;
            Job resume = RelocGiver.NonScanJob(chainPawn);
            Check(resume != null, "The interrupted move can be taken over");
            if (resume == null) { return; }
            chainPawn.jobs.StartJob(resume, JobCondition.InterruptForced);
            TickUntil(() => ChainDone(0), 6000);
            TickFor(20);
            Check(chainPawn.CurJob == resume && RelocEntryOf(chainPawn)?.stage == RigStage.Fetching, "The one who took over also goes on to the next", RelocEntryOf(chainPawn)?.stage.ToString());
            GameDataSaveLoader.SaveGame(RelocSaveName);
            GameDataSaveLoader.LoadGame(RelocSaveName);
            relocMapId = uavMap.uniqueID;
            uavMap = null;
            waitFrames = 60;
        }

        private static void RelocationChainLoaded()
        {
            uavMap = Find.Maps.Single(m => m.uniqueID == relocMapId);
            Current.Game.CurrentMap = uavMap;
            relocTransit = uavMap.GetComponent<MapComponent_RelocationTransit>();
            chainCart = RelocReload(chainCart);
            chainPawn = RelocReload(chainPawn);
            chainLoads = chainLoads.Select(RelocReload).ToList();
            RelocCustody();
            TickFor(65);
            Check(chainCart.Spawned && relocTransit.Entries.Count == 0 && chainCart.GetComp<CompTowCart>().HomeCell == relocOrigin + ChainHome, "The cart is put down and knows its home", RelocPose(chainCart));
            RelocHelper(chainPawn);
            int t = TickUntil(() => Enumerable.Range(0, 3).All(ChainDone) && ChainHomeAgain, 15000);
            Check(Enumerable.Range(0, 3).All(ChainDone) && ChainHomeAgain, "Everything is finished after loading", t + " ticks, " + RelocPose(chainCart));
            RelocCustody();
        }
    }
}

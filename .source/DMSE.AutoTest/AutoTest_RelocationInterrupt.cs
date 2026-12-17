using Fortified;
using RimWorld;
using System.Collections.Generic;
using System.Linq;
using Verse;
using Verse.AI;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 拖車系統 P3（-Only relocation）：各階段被徵召、擊倒、存讀檔，空車送回，放不下時的冷卻，目標上停著自己的車。
    /// Tow carts P3: drafted, downed and saved in every stage; returning dropped carts; blocked targets; a cart parked on the target.
    /// </summary>
    public static partial class AutoTest
    {
        private static WorkGiver_Scanner ReturnGiver => (WorkGiver_Scanner)DefDatabase<WorkGiverDef>.GetNamed("FFF_ReturnTowCart").Worker;

        /// <summary>一組車、建築與人，各占一列，彼此不干擾。</summary>
        private class RelocRow
        {
            public Building cart, load;
            public Pawn pawn;
            public IntVec3 home, from, to;
            public RigStage stage;
            public CompTowCart Cart => cart.GetComp<CompTowCart>();
            public CompRelocatable Reloc => load.GetComp<CompRelocatable>();
        }

        private static RelocRow RelocMakeRow(int z, string loadDef = "AutoTest_LoadRequired")
        {
            RelocRow r = new RelocRow { home = new IntVec3(-12, 0, z), from = new IntVec3(-4, 0, z), to = new IntVec3(9, 0, z) };
            r.cart = RelocSpawn("AutoTest_TowCart", r.home, Rot4.South);
            r.load = RelocSpawn(loadDef, r.from, Rot4.North);
            r.pawn = RelocPawn(new IntVec3(-10, 0, z));
            return r;
        }

        private static bool RelocBegin(RelocRow r, string what)
        {
            r.Reloc.SetOrder(relocOrigin + r.to, Rot4.East);
            return RelocStart(r.pawn, r.load, what);
        }

        private static bool RelocReach(RelocRow r, RigStage stage)
        {
            r.stage = stage;
            TickUntil(() => RelocEntryOf(r.pawn)?.stage == stage && (stage != RigStage.Returning || RelocEntryOf(r.pawn).targetCell.IsValid), 9000);
            bool ok = RelocEntryOf(r.pawn)?.stage == stage;
            Check(ok, "Reached the stage " + stage);
            return ok;
        }

        private static void RelocHelper(Pawn p)
        {
            foreach (Need n in p.needs.AllNeeds) { n.CurLevelPercentage = 1f; }
            p.workSettings.SetPriority(WorkTypeDefOf.Hauling, 1);
            for (int h = 0; h < 24; h++) { p.timetable.SetAssignment(h, TimeAssignmentDefOf.Work); }
        }

        /// <summary>這一列最後都該變成：建築在目標（出發階段以外）、車回到原位、沒有東西在保管中。</summary>
        private static bool RelocRowDone(RelocRow r) => RelocAt(r.load, r.to, Rot4.East) && RelocAt(r.cart, r.home, Rot4.South) && !r.Cart.NeedsReturn && !r.Reloc.HasOrder;

        private static void RelocCustody()
        {
            List<string> problems = ExclusiveCustody.Problems(out int holders, out int held);
            Check(problems.Count == 0, "No custody problems", held + " held; " + string.Join(" | ", problems));
        }

        private static void RelocationDrop(bool downed)
        {
            string cause = downed ? "downed" : "drafted";
            foreach (RigStage stage in new[] { RigStage.Fetching, RigStage.Loaded, RigStage.Returning })
            {
                Section("Relocation P3: " + cause + " while " + stage);
                RelocReset();
                RelocRow r = RelocMakeRow(0);
                if (!RelocBegin(r, "Start") || !RelocReach(r, stage)) { continue; }
                TickFor(40);
                if (downed) { HealthUtility.TryAnesthetize(r.pawn); } else { r.pawn.drafter.Drafted = true; }
                TickFor(2);
                Check(!downed || r.pawn.Downed, "The colonist is out of action");
                if (stage == RigStage.Loaded)
                {
                    RelocationEntry e = relocTransit.EntryFor(r.load);
                    Check(e != null && e.Interrupted && e.cart == r.cart, "Cart and building stay together");
                }
                else
                {
                    Check(r.cart.Spawned && r.Cart.NeedsReturn && r.Cart.HomeCell == relocOrigin + r.home && relocTransit.Entries.Count == 0, "The empty cart is on the ground and knows its home", RelocPose(r.cart));
                }
                RelocCustody();
                Pawn helper = RelocPawn(new IntVec3(0, 0, 6));
                RelocHelper(helper);
                int t = TickUntil(() => RelocRowDone(r), 15000);
                Check(RelocRowDone(r), "Another colonist finishes everything by themselves", t + " ticks, " + RelocPose(r.load) + " | " + RelocPose(r.cart));
            }
        }

        private static void RelocationDropped()
        {
            RelocationDrop(false);
            RelocationDrop(true);
        }

        private static void RelocationReturn()
        {
            Section("Relocation P3: returning a dropped cart");
            RelocReset();
            RelocRow r = RelocMakeRow(0);
            if (!RelocBegin(r, "Start") || !RelocReach(r, RigStage.Fetching)) { return; }
            TickFor(60);
            r.pawn.drafter.Drafted = true;
            TickFor(1);
            r.pawn.drafter.Drafted = false;
            Check(!ReturnGiver.HasJobOnThing(r.pawn, r.cart), "Not returned at once");
            Check(RelocGiver.HasJobOnThing(r.pawn, r.load) && RelocGiver.JobOnThing(r.pawn, r.load).targetB.Thing == r.cart, "But a move can use it at once");
            r.Reloc.CancelOrder();
            r.pawn.jobs.StartJob(JobMaker.MakeJob(JobDefOf.Wait, 9999), JobCondition.InterruptForced);
            TickFor(310);
            Check(ReturnGiver.HasJobOnThing(r.pawn, r.cart), "A moment later someone can return it");
            r.cart.SetForbidden(true);
            Check(!ReturnGiver.HasJobOnThing(r.pawn, r.cart), "Not while forbidden");
            r.cart.SetForbidden(false);
            r.pawn.jobs.StartJob(ReturnGiver.JobOnThing(r.pawn, r.cart), JobCondition.InterruptForced);
            Info("Report: " + r.pawn.jobs.curDriver.GetReport());
            int t = TickUntil(() => r.cart.Spawned && !r.Cart.NeedsReturn, 5000);
            Check(RelocAt(r.cart, r.home, Rot4.South) && !r.Cart.NeedsReturn, "It goes home", t + " ticks, " + RelocPose(r.cart));
            Check(ReturnGiver.ShouldSkip(r.pawn), "Nothing more to return");
        }

        private static void RelocationBlocked()
        {
            Section("Relocation P3: no room at the target");
            RelocReset();
            RelocRow r = RelocMakeRow(0);
            r.to = new IntVec3(5, 0, 0);
            if (!RelocBegin(r, "Start") || !RelocReach(r, RigStage.Loaded)) { return; }
            // 隔格立柱：人走得過去，3x3 放不下。
            List<Thing> posts = new List<Thing>();
            foreach (IntVec3 c in CellRect.CenteredOn(relocOrigin + r.to, 10).Cells.Where(c => c.x % 2 == 0 && c.z % 2 == 0))
            {
                if (c.GetFirstPawn(uavMap) != null) { continue; }
                posts.Add(GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), c, uavMap));
            }
            TickUntil(() => r.pawn.CurJobDef?.defName != "FFF_RelocateBuilding", 6000);
            RelocationEntry e = relocTransit.EntryFor(r.load);
            Check(e != null && e.Interrupted && e.blocked, "The building waits in custody");
            string text = "FFF.Relocate.NoRoom".Translate(r.load.LabelShort);
            int jobs = 0;
            for (int i = 0; i < 600; i++)
            {
                Find.TickManager.DoSingleTick();
                if (RelocGiver.NonScanJob(r.pawn) != null) { jobs++; }
            }
            Check(jobs == 0, "Nobody is sent again while there is no room", jobs + " offers in 600 ticks");
            Info("Message shown: " + Messages_Recent().Count(m => m == text));
            foreach (Thing p in posts) { p.Destroy(); }
            int t = TickUntil(() => RelocGiver.NonScanJob(r.pawn) != null, 400);
            Job resume = RelocGiver.NonScanJob(r.pawn);
            Check(resume != null, "Someone is sent once there is room", t + " ticks");
            if (resume == null) { return; }
            r.pawn.jobs.StartJob(resume, JobCondition.InterruptForced);
            TickUntil(() => RelocRowDone(r), 9000);
            Check(RelocRowDone(r), "Delivered, cart returned", RelocPose(r.load) + " | " + RelocPose(r.cart));
        }

        private static void RelocationOwnCartOnTarget()
        {
            Section("Relocation P3: the cart is parked on the target");
            RelocReset();
            Building load = RelocSpawn("AutoTest_LoadPreferred", IntVec3.Zero, Rot4.North);
            Building onTarget = RelocSpawn("AutoTest_TowCart", new IntVec3(8, 0, 0), Rot4.North);
            Building closer = RelocSpawn("AutoTest_TowCart", new IntVec3(0, 0, 5), Rot4.North);
            CompRelocatable reloc = load.GetComp<CompRelocatable>();
            IntVec3 target = relocOrigin + new IntVec3(8, 0, 0);
            Pawn p = RelocPawn(new IntVec3(0, 0, 8));
            AcceptanceReport ok = reloc.CanPlaceAt(target, Rot4.North, uavMap);
            Check(ok.Accepted, "The order is allowed", ok.Reason);
            onTarget.SetForbidden(true);
            Check(!reloc.CanPlaceAt(target, Rot4.North, uavMap).Accepted, "Not when that cart may not be used");
            onTarget.SetForbidden(false);
            Building another = RelocSpawn("AutoTest_TowCart", new IntVec3(6, 0, -2), Rot4.North);
            Check(onTarget.Spawned && !reloc.CanPlaceAt(target, Rot4.North, uavMap).Accepted, "Not with two carts in the way");
            another.Destroy();

            reloc.SetOrder(target, Rot4.North);
            Check(TowCartFinder.Decide(p, reloc, out CompTowCart pick) == TowCartDecision.UseCart && pick.parent == onTarget, "It uses that cart although another one is closer", pick?.parent.ToString());
            if (!RelocStart(p, load, "Own cart")) { return; }
            TickUntil(() => !reloc.HasOrder && onTarget.Spawned, 9000);
            Check(RelocAt(load, new IntVec3(8, 0, 0), Rot4.North) && onTarget.Spawned && !onTarget.GetComp<CompTowCart>().NeedsReturn && closer.Spawned, "Set down exactly there, the cart beside it", RelocPose(load) + " | " + RelocPose(onTarget));
        }

        // ── 存讀檔 ─────────────────────────────────────────────────────

        private const string RelocSaveName = "DMSE_AutoTest_Relocation";
        private static List<RelocRow> relocRows;
        private static int relocMapId;

        private static void RelocationSave()
        {
            Section("Relocation P3: save and load, one move in each stage");
            RelocReset();
            RelocRow returning = RelocMakeRow(11), loaded = RelocMakeRow(0), fetching = RelocMakeRow(-11);
            relocRows = new List<RelocRow> { returning, loaded, fetching };
            // 到了要的階段就用暈眩定住（工作不會結束），不受各人速度影響。
            // 還沒輪到的人也先定住：閒晃到別組的車旁邊時，選車規則會（正確地）選那一台。
            foreach (RelocRow r in relocRows) { r.pawn.stances.stunner.StunFor(20000, null, addBattleLog: false); }
            void Hold(RelocRow r, RigStage stage)
            {
                r.pawn.stances.stunner.StopStun();
                if (RelocBegin(r, stage + " row") && RelocReach(r, stage)) { TickFor(20); r.pawn.stances.stunner.StunFor(20000, null, addBattleLog: false); }
            }
            Hold(returning, RigStage.Returning);
            Hold(loaded, RigStage.Loaded);
            Hold(fetching, RigStage.Fetching);
            foreach (RelocRow r in relocRows) { Check(RelocEntryOf(r.pawn)?.stage == r.stage, "Before saving: " + r.stage, RelocEntryOf(r.pawn)?.stage.ToString() ?? "no entry"); }
            Check(relocTransit.Entries.Count == 3, "Three moves in progress");
            GameDataSaveLoader.SaveGame(RelocSaveName);
            GameDataSaveLoader.LoadGame(RelocSaveName);
            relocMapId = uavMap.uniqueID;
            uavMap = null; // 每一步開頭會清野生動物，舊地圖讀檔後不能再碰
            waitFrames = 60;
        }

        private static T RelocReload<T>(T old) where T : Thing
        {
            int id = old.thingIDNumber;
            Thing t = uavMap.listerThings.AllThings.FirstOrDefault(x => x.thingIDNumber == id) ?? relocTransit.GetDirectlyHeldThings().FirstOrDefault(x => x.thingIDNumber == id);
            Check(t != null, "Still there after loading: " + old.def.defName + " " + id);
            return (T)t;
        }

        private static void RelocationLoaded()
        {
            MapComponent_RelocationTransit before = relocTransit;
            uavMap = Find.Maps.Single(m => m.uniqueID == relocMapId);
            Current.Game.CurrentMap = uavMap;
            relocTransit = uavMap.GetComponent<MapComponent_RelocationTransit>();
            Check(relocTransit != before, "The game was really reloaded");
            foreach (RelocRow r in relocRows)
            {
                r.cart = RelocReload(r.cart);
                r.load = RelocReload(r.load);
                r.pawn = RelocReload(r.pawn);
                if (r.cart == null || r.load == null || r.pawn == null) { return; }
            }
            RelocCustody();
            TickFor(65);
            Info("Entries: " + string.Join("; ", relocTransit.Entries.Select(x => x.stage + " " + x.building + " cart " + x.cart + " carrier " + x.carrier + " at " + (x.lastCell - relocOrigin))));
            foreach (RelocRow r in relocRows)
            {
                if (r.stage == RigStage.Loaded)
                {
                    RelocationEntry e = relocTransit.EntryFor(r.load);
                    // 三個人都沒有開搬運工作，所以會停著等人接手。
                    Check(e != null && e.cart == r.cart && e.targetCell == relocOrigin + r.to && e.targetRot == Rot4.East && !r.load.Spawned && !r.cart.Spawned, "Loaded: still together, with its target");
                }
                else
                {
                    Check(r.cart.Spawned && r.Cart.NeedsReturn && r.Cart.HomeCell == relocOrigin + r.home && r.Cart.HomeRot == Rot4.South, r.stage + ": the cart is put down and knows its home", RelocPose(r.cart));
                }
            }
            Check(relocRows[2].Reloc.HasOrder && relocTransit.Orders.Contains(relocRows[2].Reloc), "The unfinished order is still registered");
            Check(relocTransit.Entries.Count == 1, "Only the loaded one is in transit", relocTransit.Entries.Count.ToString());
            foreach (RelocRow r in relocRows) { r.pawn.stances.stunner.StopStun(); RelocHelper(r.pawn); }
            int t = TickUntil(() => relocRows.All(RelocRowDone), 20000);
            foreach (RelocRow r in relocRows) { Check(RelocRowDone(r), r.stage + " row is finished after loading", t + " ticks, " + RelocPose(r.load) + " | " + RelocPose(r.cart)); }
            RelocCustody();
        }
    }
}

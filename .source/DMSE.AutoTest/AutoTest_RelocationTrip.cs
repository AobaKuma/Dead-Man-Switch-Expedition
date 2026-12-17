using Fortified;
using RimWorld;
using System;
using System.Collections.Generic;
using System.Linq;
using Verse;
using Verse.AI;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 拖車系統 P2（-Only relocation）：選車規則、取車 → 載運 → 放下 → 歸位、沒有停放點、中途取消與中斷。
    /// Tow carts P2: picking a cart, the full trip, parking fallbacks, cancelling and interruptions.
    /// </summary>
    public static partial class AutoTest
    {
        private static WorkGiver_Scanner RelocGiver => (WorkGiver_Scanner)DefDatabase<WorkGiverDef>.GetNamed("FFF_Relocate").Worker;

        /// <summary>清掉測試區的建築與人，重新開始。</summary>
        private static void RelocReset()
        {
            CellRect area = CellRect.CenteredOn(relocOrigin, 16);
            foreach (Pawn p in uavMap.mapPawns.AllPawnsSpawned.Where(p => area.Contains(p.Position) || p.Faction == Faction.OfPlayer).ToList()) { p.Destroy(); }
            ClearArea(area);
            foreach (IntVec3 c in area) { uavMap.terrainGrid.SetTerrain(c, TerrainDefOf.Concrete); }
            Check(relocTransit.Carts.Count == 0 && relocTransit.Spots.Count == 0 && relocTransit.Orders.Count == 0 && relocTransit.Entries.Count == 0, "Clean slate",
                relocTransit.Carts.Count + " carts, " + relocTransit.Spots.Count + " spots, " + relocTransit.Orders.Count + " orders, " + relocTransit.Entries.Count + " entries");
        }

        private static Pawn RelocPawn(IntVec3 offset)
        {
            Pawn p = null;
            for (int i = 0; i < 30; i++)
            {
                p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true));
                if (!p.WorkTypeIsDisabled(WorkTypeDefOf.Hauling) && p.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation)) { break; }
            }
            GenSpawn.Spawn(p, relocOrigin + offset, uavMap);
            p.workSettings.EnableAndInitialize();
            foreach (WorkTypeDef wt in DefDatabase<WorkTypeDef>.AllDefsListForReading)
            {
                if (!p.WorkTypeIsDisabled(wt)) { p.workSettings.SetPriority(wt, 0); }
            }
            return p;
        }

        private static bool RelocStart(Pawn p, Building load, string what)
        {
            bool has = RelocGiver.HasJobOnThing(p, load);
            Check(has, what + ": a colonist takes the job", has ? null : JobFailReason.Reason);
            if (has) { p.jobs.StartJob(RelocGiver.JobOnThing(p, load), JobCondition.InterruptForced); }
            return has;
        }

        private static float RelocSpeed(Pawn p)
        {
            IntVec3 next = p.Position + IntVec3.East;
            float loaded = (float)CostToMoveIntoCell.Invoke(null, new object[] { p, next });
            float bare = p.TicksPerMoveCardinal + uavMap.pathing.For(p).pathGrid.CalculatedCostAt(next, false, p.Position);
            return bare / loaded;
        }

        private static string RelocPose(Thing t) => t.Spawned ? (t.Position - relocOrigin) + " " + t.Rotation.ToStringWord() : "not spawned";

        private static bool RelocAt(Thing t, IntVec3 offset, Rot4 rot) => t.Spawned && t.Position == relocOrigin + offset && t.Rotation == rot;

        private static RelocationEntry RelocEntryOf(Pawn p) => relocTransit.EntryCarriedBy(p);

        private static void RelocationFullTrip()
        {
            Section("Relocation P2: full trip to a parking spot");
            RelocReset();
            Building cart = RelocSpawn("AutoTest_TowCart", new IntVec3(-12, 0, -6), Rot4.East);
            Building load = RelocSpawn("AutoTest_LoadPreferred", IntVec3.Zero, Rot4.North);
            Building nearSpot = RelocSpawn("AutoTest_TowCartSpot", new IntVec3(10, 0, -6), Rot4.South);
            Building farSpot = RelocSpawn("AutoTest_TowCartSpot", new IntVec3(-13, 0, 12), Rot4.North);
            CompTowCart cc = cart.GetComp<CompTowCart>();
            CompRelocatable reloc = load.GetComp<CompRelocatable>();
            Pawn p = RelocPawn(new IntVec3(-4, 0, 5));
            Pawn other = RelocPawn(new IntVec3(4, 0, 10));
            reloc.SetOrder(relocOrigin + new IntVec3(10, 0, 2), Rot4.East);
            if (!RelocStart(p, load, "Full trip")) { return; }
            Check(p.CurJob.targetB.Thing == cart, "The job names the cart");
            Info("Report before the cart: " + p.jobs.curDriver.GetReport());

            int t = TickUntil(() => RelocEntryOf(p) != null, 3000);
            RelocationEntry e = RelocEntryOf(p);
            Check(e != null && e.stage == RigStage.Fetching && e.building == cart && !cart.Spawned && load.Spawned, "First the empty cart is fetched", t + " ticks");
            Check(cc.NeedsReturn && cc.HomeCell == relocOrigin + new IntVec3(-12, 0, -6) && cc.HomeRot == Rot4.East, "The cart remembers where it was taken from");
            Info("Report while fetching: " + p.jobs.curDriver.GetReport());
            TickFor(30);
            Check(Math.Abs(RelocSpeed(p) - cc.Props.emptySpeedFactor) < 0.1f, "Empty cart speed applies", RelocSpeed(p).ToString("0.00"));
            bool taken = RelocGiver.HasJobOnThing(other, load);
            Check(!taken, "A second colonist leaves the same building alone");

            t = TickUntil(() => e.stage == RigStage.Loaded, 4000);
            Check(e.stage == RigStage.Loaded && e.building == load && e.cart == cart && !load.Spawned && relocTransit.IsCarrying(load), "Then the building is loaded", t + " ticks");
            Check(reloc.HasOrder, "Its order survives loading");
            TickFor(30);
            Check(Math.Abs(RelocSpeed(p) - cc.Props.loadedSpeedFactor) < 0.1f, "Loaded speed applies", RelocSpeed(p).ToString("0.00"));

            Building second = RelocSpawn("AutoTest_LoadPreferred", new IntVec3(0, 0, 11), Rot4.North);
            second.GetComp<CompRelocatable>().SetOrder(relocOrigin + new IntVec3(5, 0, 11), Rot4.North);
            JobFailReason.Clear();
            Check(!RelocGiver.HasJobOnThing(other, second) && JobFailReason.HaveReason, "Another building waits for the busy cart", JobFailReason.Reason);
            Info("Inspect: " + second.GetInspectString().Replace("\n", " / "));
            second.GetComp<CompRelocatable>().CancelOrder();

            t = TickUntil(() => load.Spawned, 6000);
            Check(RelocAt(load, new IntVec3(10, 0, 2), Rot4.East) && !reloc.HasOrder, "The building is set down at its target, turned", t + " ticks, " + RelocPose(load));
            Check(RelocEntryOf(p)?.stage == RigStage.Returning && !cart.Spawned, "The cart is still in hand");
            Info("Report while returning: " + p.jobs.curDriver.GetReport());
            t = TickUntil(() => cart.Spawned, 4000);
            Check(RelocAt(cart, new IntVec3(10, 0, -6), Rot4.South) && nearSpot.GetComp<CompTowCartSpot>().ParkedCart == cc, "The cart is parked on the nearest spot with its facing", t + " ticks, " + RelocPose(cart));
            Check(farSpot.GetComp<CompTowCartSpot>().ParkedCart == null && !cc.NeedsReturn, "The trip is over for the cart");
            TickFor(5);
            Check(relocTransit.Entries.Count == 0 && p.CurJobDef?.defName != "FFF_RelocateBuilding", "Nothing is left in transit", p.CurJobDef?.defName);
            p.jobs.StartJob(JobMaker.MakeJob(JobDefOf.Wait, 60), JobCondition.InterruptForced);
            Check(Math.Abs(RelocSpeed(p) - 1f) < 0.1f, "The colonist walks at normal speed again", RelocSpeed(p).ToString("0.00"));
        }

        private static void RelocationParkingFallback()
        {
            Section("Relocation P2: where the cart goes without a free spot");
            RelocReset();
            IntVec3 home = new IntVec3(-6, 0, -6), a = IntVec3.Zero, b = new IntVec3(5, 0, 3);
            Building cart = RelocSpawn("AutoTest_TowCart", home, Rot4.West);
            Building load = RelocSpawn("AutoTest_LoadPreferred", a, Rot4.North);
            Building other = RelocSpawn("AutoTest_TowCartSpotOther", new IntVec3(10, 0, 0), Rot4.North);
            CompRelocatable reloc = load.GetComp<CompRelocatable>();
            Pawn p = RelocPawn(new IntVec3(-5, 0, 0));

            reloc.SetOrder(relocOrigin + b, Rot4.North);
            if (!RelocStart(p, load, "No spot")) { return; }
            int t = TickUntil(() => !reloc.HasOrder && cart.Spawned, 12000);
            Check(RelocAt(load, b, Rot4.North) && RelocAt(cart, home, Rot4.West), "Back to where it was taken from, same facing", t + " ticks, " + RelocPose(cart));

            // 出車後原位置被蓋了牆。
            reloc.SetOrder(relocOrigin + a, Rot4.North);
            if (!RelocStart(p, load, "Home blocked")) { return; }
            TickUntil(() => RelocEntryOf(p)?.stage == RigStage.Loaded, 6000);
            GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), relocOrigin + home, uavMap);
            t = TickUntil(() => !reloc.HasOrder && cart.Spawned, 12000);
            Check(RelocAt(load, a, Rot4.North) && cart.Spawned && cart.Rotation == Rot4.West && cart.Position.DistanceTo(relocOrigin + home) <= 8f, "Beside its old place when that is built over", RelocPose(cart));

            // 半路上停放點被占：重新找。
            Building spot = RelocSpawn("AutoTest_TowCartSpot", new IntVec3(10, 0, 8), Rot4.East);
            Building spot2 = RelocSpawn("AutoTest_TowCartSpot", new IntVec3(-8, 0, 9), Rot4.North);
            reloc.SetOrder(relocOrigin + b, Rot4.North);
            if (!RelocStart(p, load, "Spot taken on the way")) { return; }
            TickUntil(() => RelocEntryOf(p)?.stage == RigStage.Returning && RelocEntryOf(p).targetCell.IsValid, 12000);
            Check(RelocEntryOf(p)?.targetCell == spot.Position, "It heads for the nearest spot");
            GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), spot.Position, uavMap);
            t = TickUntil(() => cart.Spawned, 8000);
            Check(RelocAt(cart, new IntVec3(-8, 0, 9), Rot4.North), "A spot that was built over on the way is swapped for the next one", t + " ticks, " + RelocPose(cart));

            // 淨空規則：登記的區域不會被選為停放點。
            CellRect keep = spot2.OccupiedRect();
            Func<Map, CellRect, bool> rule = (m, r) => m == uavMap && r.Overlaps(keep);
            Check(TowCartFinder.KeepClearRules.Count > 0, "The air gate rule is registered");
            TowCartFinder.KeepClearRules.Add(rule);
            reloc.SetOrder(relocOrigin + a, Rot4.North);
            if (RelocStart(p, load, "Keep clear"))
            {
                TickUntil(() => RelocEntryOf(p)?.stage == RigStage.Returning && RelocEntryOf(p).targetCell.IsValid, 12000);
                RelocationEntry e = RelocEntryOf(p);
                // 唯一的空停放點被排除 → 回原位（這趟的原位正好就是那個停放點，所以看的是走「原位」這條路）。
                Check(e != null && !p.Reserved(spot2), "A spot inside a keep-clear area is not claimed");
                TickUntil(() => cart.Spawned, 8000);
            }
            TowCartFinder.KeepClearRules.Remove(rule);

            ThingDef headDef = DefDatabase<ThingDef>.AllDefs.First(d => d.thingClass == typeof(Building_AerocraftRunwayHead) && d.size.x <= 7);
            RelocReset();
            Building head = (Building)ThingMaker.MakeThing(headDef);
            head.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(head, relocOrigin + new IntVec3(0, 0, -12), uavMap, Rot4.North);
            TickFor(1);
            Check(TowCartFinder.ShouldKeepClear(uavMap, CellRect.SingleCell(relocOrigin + new IntVec3(0, 0, -12))), "Runway heads are kept clear");
            Check(TowCartFinder.ShouldKeepClear(uavMap, CellRect.SingleCell(relocOrigin)), "The runway in front of it is kept clear");
            Check(!TowCartFinder.ShouldKeepClear(uavMap, CellRect.SingleCell(relocOrigin + new IntVec3(12, 0, 0))), "Ground beside the runway is free");
        }

        private static bool Reserved(this Pawn p, Thing t) => uavMap.reservationManager.ReservedBy(t, p);

        private static void RelocationDecisions()
        {
            Section("Relocation P2: cart rules (range 15 in the test defs)");
            RelocReset();
            Building pref = RelocSpawn("AutoTest_LoadPreferred", new IntVec3(10, 0, 6), Rot4.North);
            Building req = RelocSpawn("AutoTest_LoadRequired", new IntVec3(10, 0, -6), Rot4.North);
            Pawn p = RelocPawn(new IntVec3(4, 0, 0)), holder = RelocPawn(new IntVec3(6, 0, 0));
            CompRelocatable rp = pref.GetComp<CompRelocatable>(), rr = req.GetComp<CompRelocatable>();
            void Expect(string when, TowCartDecision wantPref, TowCartDecision wantReq)
            {
                TowCartDecision gp = TowCartFinder.Decide(p, rp, out _), gr = TowCartFinder.Decide(p, rr, out _);
                Check(gp == wantPref && gr == wantReq, when, "Preferred " + gp + ", Required " + gr);
            }

            Expect("No cart at all", TowCartDecision.ByHand, TowCartDecision.NoCart);
            rr.SetOrder(relocOrigin + new IntVec3(5, 0, -6), Rot4.North);
            JobFailReason.Clear();
            Check(!RelocGiver.HasJobOnThing(p, req) && JobFailReason.HaveReason, "Required without a cart is not started", JobFailReason.Reason);
            Info("Inspect: " + req.GetInspectString().Replace("\n", " / "));
            rr.CancelOrder();

            Building far = RelocSpawn("AutoTest_TowCart", new IntVec3(-12, 0, 0), Rot4.North);
            Expect("Only a cart out of range", TowCartDecision.ByHand, TowCartDecision.UseCart);
            Job hold = JobMaker.MakeJob(JobDefOf.Wait, 99999);
            holder.jobs.StartJob(hold, JobCondition.InterruptForced);
            holder.Reserve(far, hold);
            Expect("Only a busy cart out of range", TowCartDecision.ByHand, TowCartDecision.WaitBusy);
            Building near = RelocSpawn("AutoTest_TowCart", new IntVec3(2, 0, 0), Rot4.North);
            Expect("A free cart in range", TowCartDecision.UseCart, TowCartDecision.UseCart);
            TowCartFinder.Decide(p, rr, out CompTowCart pick);
            Check(pick?.parent == near, "The near cart is picked");
            holder.Reserve(near, hold);
            uavMap.reservationManager.Release(far, holder, hold);
            Expect("Near cart busy, far cart free", TowCartDecision.WaitBusy, TowCartDecision.WaitBusy);
            uavMap.reservationManager.Release(near, holder, hold);
            near.SetForbidden(true);
            Expect("A forbidden cart does not count", TowCartDecision.ByHand, TowCartDecision.UseCart);
            near.SetForbidden(false);
            uavMap.designationManager.AddDesignation(new Designation(near, DesignationDefOf.Uninstall));
            Expect("A cart about to be uninstalled does not count", TowCartDecision.ByHand, TowCartDecision.UseCart);
            uavMap.designationManager.RemoveAllDesignationsOn(near);

            Section("Relocation P2: by hand when no cart fits");
            near.Destroy();
            far.Destroy();
            rp.SetOrder(relocOrigin + new IntVec3(4, 0, 9), Rot4.South);
            if (RelocStart(p, pref, "By hand"))
            {
                Check(!p.CurJob.targetB.HasThing, "No cart in the job");
                TickUntil(() => relocTransit.IsCarrying(pref), 3000);
                TickFor(20);
                Check(Math.Abs(RelocSpeed(p) - rp.Props.moveSpeedFactor) < 0.1f, "The building's own speed applies", RelocSpeed(p).ToString("0.00"));
                int t = TickUntil(() => pref.Spawned, 6000);
                Check(RelocAt(pref, new IntVec3(4, 0, 9), Rot4.South) && relocTransit.Entries.Count == 0, "Moved by hand", t + " ticks, " + RelocPose(pref) + ", " + relocTransit.Entries.Count + " entries, job " + p.CurJobDef?.defName + ", messages: " + string.Join(" | ", Messages_Recent()));
            }
        }

        private static void RelocationInterrupts()
        {
            Section("Relocation P2: cancel and interrupt");
            RelocReset();
            IntVec3 home = new IntVec3(-12, 0, -8), from = IntVec3.Zero, to = new IntVec3(9, 0, 0);
            Building cart = RelocSpawn("AutoTest_TowCart", home, Rot4.South);
            Building load = RelocSpawn("AutoTest_LoadRequired", from, Rot4.North);
            CompTowCart cc = cart.GetComp<CompTowCart>();
            CompRelocatable reloc = load.GetComp<CompRelocatable>();
            Pawn p = RelocPawn(new IntVec3(-8, 0, 0));

            reloc.SetOrder(relocOrigin + to, Rot4.North);
            if (!RelocStart(p, load, "Cancel while fetching")) { return; }
            TickUntil(() => RelocEntryOf(p) != null, 3000);
            TickFor(30);
            reloc.CancelOrder();
            TickUntil(() => cart.Spawned, 4000);
            Check(RelocAt(load, from, Rot4.North) && RelocAt(cart, home, Rot4.South) && !cc.NeedsReturn, "Cancelling on the way sends the cart home and leaves the building", RelocPose(cart));

            reloc.SetOrder(relocOrigin + to, Rot4.North);
            if (!RelocStart(p, load, "Draft while fetching")) { return; }
            TickUntil(() => RelocEntryOf(p) != null, 3000);
            TickFor(60);
            p.drafter.Drafted = true;
            TickFor(2);
            Check(cart.Spawned && cart.Position != relocOrigin + home && cc.NeedsReturn && cc.HomeCell == relocOrigin + home && relocTransit.Entries.Count == 0, "Drafted with an empty cart: it is put down there and remembers its home", RelocPose(cart));
            Check(reloc.HasOrder && load.Spawned && !new Alert_RelocationInterrupted().GetReport().active, "The order stays; no interrupted-move alert for an empty cart");
            p.drafter.Drafted = false;

            if (!RelocStart(p, load, "Draft while loaded")) { return; }
            TickUntil(() => RelocEntryOf(p)?.stage == RigStage.Loaded, 6000);
            TickFor(60);
            p.drafter.Drafted = true;
            TickFor(2);
            RelocationEntry e = relocTransit.EntryFor(load);
            Check(e != null && e.Interrupted && e.cart == cart && !load.Spawned && !cart.Spawned && new Alert_RelocationInterrupted().GetReport().active, "Drafted with a loaded cart: both wait where they are, with an alert");
            p.drafter.Drafted = false;
            Job resume = RelocGiver.NonScanJob(p);
            Check(resume != null, "It can be taken over");
            if (resume == null) { return; }
            p.jobs.StartJob(resume, JobCondition.InterruptForced);
            TickUntil(() => cart.Spawned, 9000);
            Check(RelocAt(load, to, Rot4.North) && RelocAt(cart, home, Rot4.South) && !cc.NeedsReturn, "Taken over: delivered, and the cart goes to its original home", RelocPose(load) + " | " + RelocPose(cart));

            Section("Relocation P2: the building is destroyed while the cart is on its way");
            reloc.SetOrder(relocOrigin + from, Rot4.North);
            if (!RelocStart(p, load, "Destroyed")) { return; }
            TickUntil(() => RelocEntryOf(p) != null, 3000);
            TickFor(30);
            load.Destroy();
            TickUntil(() => cart.Spawned, 6000);
            Check(cart.Spawned && relocTransit.Entries.Count == 0, "The cart ends up on the ground", RelocPose(cart));

            Section("Relocation P2: colonists do it on their own");
            RelocReset();
            cart = RelocSpawn("AutoTest_TowCart", home, Rot4.South);
            load = RelocSpawn("AutoTest_LoadPreferred", from, Rot4.North);
            Building spot = RelocSpawn("AutoTest_TowCartSpot", new IntVec3(12, 0, 8), Rot4.East);
            p = RelocPawn(new IntVec3(-8, 0, 0));
            foreach (Need n in p.needs.AllNeeds) { n.CurLevelPercentage = 1f; }
            p.workSettings.SetPriority(WorkTypeDefOf.Hauling, 1);
            for (int h = 0; h < 24; h++) { p.timetable.SetAssignment(h, TimeAssignmentDefOf.Work); }
            load.GetComp<CompRelocatable>().SetOrder(relocOrigin + to, Rot4.West);
            int t = TickUntil(() => load.Spawned && cart.Spawned && RelocAt(load, to, Rot4.West), 15000);
            Check(RelocAt(load, to, Rot4.West) && spot.GetComp<CompTowCartSpot>().ParkedCart?.parent == cart, "With hauling enabled the whole trip happens without help", t + " ticks, " + RelocPose(load) + " | " + RelocPose(cart));
        }

        private static IEnumerable<string> Messages_Recent()
            => ((List<Message>)HarmonyLib.AccessTools.Field(typeof(Messages), "liveMessages").GetValue(null)).Select(m => m.text);

        private static Pawn relocLookPawn;

        /// <summary>載運途中停下來截圖。</summary>
        private static void RelocationTripLook()
        {
            Section("Relocation P2: look");
            RelocReset();
            RelocSpawn("AutoTest_TowCart", new IntVec3(-6, 0, 0), Rot4.East);
            RelocSpawn("AutoTest_TowCartSpot", new IntVec3(12, 0, -4), Rot4.South);
            Building load = RelocSpawn("AutoTest_LoadPreferred", IntVec3.Zero, Rot4.North);
            relocLookPawn = RelocPawn(new IntVec3(-8, 0, 0));
            load.GetComp<CompRelocatable>().SetOrder(relocOrigin + new IntVec3(13, 0, 0), Rot4.East);
            RelocStart(relocLookPawn, load, "Look");
            TickUntil(() => RelocEntryOf(relocLookPawn)?.stage == RigStage.Loaded, 6000);
            TickFor(30);
            CloseDialogs();
            // 讓遊戲實際跑幾格，拖行姿態才會更新。
            Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
            Find.CameraDriver.SetRootPosAndSize((relocOrigin + new IntVec3(3, 0, 0)).ToVector3Shifted(), 10f);
            waitFrames = 120;
        }

        private static void RelocationTripEnd()
        {
            TickUntil(() => relocTransit.Entries.Count == 0, 9000);
            Check(relocTransit.Entries.Count == 0, "The pictured move finishes");
            if (!relocLookPawn.Destroyed) { relocLookPawn.Destroy(); }
        }
    }
}

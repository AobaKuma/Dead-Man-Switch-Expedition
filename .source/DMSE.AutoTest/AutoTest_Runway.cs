using Fortified;
using RimWorld;
using RimWorld.Planet;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;
using Verse.AI;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 固定翼 UAV P6b：跑道頭、機庫停機坪、中型無人機的停放規則、加油、砲莢、跑道起飛、反向降落、復飛、迫降，
    /// 以及 X1 推移（命令、搬起、中斷、接手、放下）。
    /// Fixed-wing UAV P6b: runway head, hangar pad, parking rules, refuel, pods, runway take-off, reverse landing, go-around,
    /// emergency landing, and X1 relocation (order, pick-up, interruption, resume, set-down).
    /// </summary>
    public static partial class AutoTest
    {
        private static Building_AerocraftRunwayHead rwHead;
        private static Building_AerocraftHangarPad rwPad;
        private static Building_Aerocraft rwPlane;

        private static ThingDef MediumUavDef => DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_UAV_Medium");
        private static AerocraftExtension MediumUavExt => AerocraftExtension.Of(MediumUavDef);

        private static void AerocraftRunway()
        {
            Section("UAV: runway take-off and landing");
            ThingDef headDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Building_RunwayHead");
            ThingDef padDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Building_HangarPad");
            ThingDef planeDef = MediumUavDef;
            AerocraftWeaponPodDef gunPod = DefDatabase<AerocraftWeaponPodDef>.GetNamedSilentFail("DMSE_Pod_Gun");
            if (uavMap == null || headDef == null || padDef == null || planeDef == null || gunPod == null)
            {
                Check(false, "UAV base and runway defs exist");
                return;
            }
            AerocraftExtension ext = AerocraftExtension.Of(planeDef);
            Check(ext.kind == AerocraftKind.Runway && planeDef.category == ThingCategory.Building, "The medium UAV is a runway building aircraft");
            Check(planeDef.HasComp(typeof(CompRelocatable)) && planeDef.HasComp(typeof(CompRefuelable)), "It can be pushed and has a fuel port");

            // 跑道頭在地圖東南角，淨空區朝北；停機坪在它西邊。Runway head in the south-east, lane to the north; pad to its west.
            IntVec3 headCell = new IntVec3(uavMap.Size.x - 18, 0, 16); // 離邊 10 格內不能建造。No building within 10 cells of the edge.
            IntVec3 padCell = headCell + new IntVec3(-14, 0, 0);
            ClearArea(CellRect.FromLimits(padCell.x - 5, 3, headCell.x + 7, headCell.z + 4 + 46));
            rwHead = (Building_AerocraftRunwayHead)GenSpawn.Spawn(MakeBuilding(headDef), headCell, uavMap, Rot4.North);
            rwPad = (Building_AerocraftHangarPad)GenSpawn.Spawn(MakeBuilding(padDef), padCell, uavMap, Rot4.North);
            Check(rwHead.Gate != null && rwHead.Gate.Kind == AirGateKind.Both, "The runway head is a take-off and landing gate");
            Check(Mathf.Abs(Mathf.DeltaAngle(rwHead.ApproachFrom, 0f)) < 0.5f, "Landings on a north-facing runway come in from the north", rwHead.ApproachFrom.ToString("0"));
            IntVec3 laneCell = rwHead.Gate.Origin + new IntVec3(0, 0, 10);
            Check(uavMap.areaManager.NoRoof[laneCell], "The runway lane is in the no-roof area");

            Check(!GenConstruct.CanPlaceBlueprintAt_NewTemp(planeDef, padCell + new IntVec3(0, 0, 12), Rot4.North, uavMap).Accepted, "The aircraft cannot be built off a pad");
            AcceptanceReport onPadReport = GenConstruct.CanPlaceBlueprintAt_NewTemp(planeDef, padCell, Rot4.North, uavMap);
            Check(onPadReport.Accepted, "It can be built on a hangar pad", onPadReport.Accepted ? null : onPadReport.Reason + "; no support: "
                + string.Join(", ", CellRect.FromLimits(padCell.x - 5, 3, headCell.x + 7, headCell.z + 50).ClipInsideMap(uavMap)
                    .Where(x => !x.SupportsStructureType(uavMap, TerrainAffordanceDefOf.Light)).GroupBy(x => x.GetTerrain(uavMap).defName + " over " + uavMap.terrainGrid.TopTerrainAt(x)?.defName)
                    .Select(g => g.Count() + " " + g.Key + " from " + g.First())));

            rwPlane = (Building_Aerocraft)GenSpawn.Spawn(MakeBuilding(planeDef), headCell, uavMap, Rot4.North);
            CompAerocraft comp = rwPlane.Aerocraft;
            comp.State.faction = Faction.OfPlayer;
            comp.State.home = uavMap.Parent;
            Check(rwHead.ParkedAircraft == rwPlane && rwPlane.RunwayHead == rwHead && rwPlane.BlockedRunway == null, "It stands on the runway head, clear of the lane");

            Pawn walker = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
            GenSpawn.Spawn(walker, laneCell, uavMap);
            Check(!rwHead.CanLaunch(out string pawnWhy), "Someone in the lane holds the take-off", pawnWhy);
            walker.DeSpawn();
            Check(rwHead.CanLaunch(out string launchWhy), "With the lane empty it may take off", launchWhy);

            // 油箱就是機體上的原版燃料元件。The airframe's CompRefuelable is its tank.
            CompRefuelable port = rwPlane.GetComp<CompRefuelable>();
            comp.SetFuel(10f);
            Check(port != null && comp.Tank.Capacity == port.Props.fuelCapacity && System.Math.Abs(port.Fuel - 10f) < 0.01f, "The fuel component is the airframe tank", port?.Fuel.ToString("0.#") + " / " + comp.Tank.Capacity.ToString("0"));
            port.Refuel(30f);
            comp.Tank.Consume(5f);
            Check(System.Math.Abs(comp.Tank.Fuel - 35f) < 0.6f && System.Math.Abs(port.Fuel - comp.Tank.Fuel) < 0.01f, "Chemfuel loaded the vanilla way is airframe fuel, and flight burns it", comp.Tank.Fuel.ToString("0.#"));
            comp.Tank.Refuel(float.MaxValue);

            Check(AerocraftHardpoints.MountPod(comp, gunPod, 0, out string podWhy) && AerocraftHardpoints.PodAt(comp, 0)?.podPasses == gunPod.passes, "A gun pod fits on hardpoint 1", podWhy);
            Check(AerocraftHardpoints.UnmountPod(comp, 0) && AerocraftHardpoints.PodAt(comp, 0) == null, "And comes off again");

            PlanetTile target = TileAtDistance(uavMap.Tile, 2f, 3f);
            WorldObject_Aerocraft craft = null, second = null;
            Thing secondFrame = null;
            try
            {
                craft = AerocraftSortie.Launch(rwHead, rwPlane, target, out string sortieWhy);
                Check(craft != null && !rwPlane.Spawned && rwPlane.ParentHolder == craft, "It takes off from the runway head", sortieWhy);
                if (craft == null) { return; }

                // 起飛動畫：推油門（停在跑道頭）→ 沿跑道滑行 → 離地爬升出圖；全程至少 10 秒。Take-off run.
                int takeoffTicks = 0;
                AerocraftTakeoffRun run = uavMap.listerThings.AllThings.OfType<AerocraftTakeoffRun>().FirstOrDefault(r => r.worldObject == craft);
                Check(run != null && !craft.Spawned, "A take-off run starts on the runway head; the world object waits for it");
                if (run != null)
                {
                    Vector3 start = run.ShadowDrawPos;
                    TickFor(200);
                    Check(run.phase == TakeoffPhase.Spool && (run.ShadowDrawPos - start).MagnitudeHorizontal() < 0.01f, "It first spools up its engines in place", run.phase.ToString());
                    int roll = TickUntil(() => run.phase != TakeoffPhase.Roll && run.phase != TakeoffPhase.Spool, 1200);
                    takeoffTicks = 200 + roll;
                    float rolled = (run.ShadowDrawPos - start).MagnitudeHorizontal();
                    Vector3 lane = MissileMapEntryUtility.HeadingVector(rwHead.Rotation.AsAngle);
                    Check(run.phase == TakeoffPhase.Climb && run.altitude < 0.1f && Vector3.Dot((run.ShadowDrawPos - start).normalized, lane) > 0.99f
                        && rolled >= MediumUavExt.takeoffRunCells - 0.5f,
                        "Then rolls straight down the runway for its take-off run before lifting off", (roll + 200) + " ticks, " + rolled.ToString("0.#") + " cells");
                }
                int t = TickUntil(() => craft.Spawned, 4000) + takeoffTicks;
                Check(craft.Spawned && t >= 600, "The world object is in the air after a take-off of at least 10 s", t + " ticks");
                Check(run == null || run.Destroyed, "The take-off run is gone");

                // 出發方位在跑道後方：飛出地圖後從上空通場。Reversed departure gets an overhead pass.
                var pass = AerocraftTakeoffRun.Begin(MediumUavExt.takeoffRun, uavMap, rwPlane.def, rwHead.Position, rwHead.Rotation, null, rwHead.Rotation.AsAngle + 180f);
                bool passed = false;
                float closest = float.MaxValue;
                TickUntil(() =>
                {
                    if (pass.phase == TakeoffPhase.Pass)
                    {
                        passed = true;
                        closest = Mathf.Min(closest, (pass.ShadowDrawPos - rwHead.TrueCenter()).MagnitudeHorizontal());
                    }
                    return pass.Destroyed;
                }, 6000);
                Check(passed && pass.Destroyed && closest < 2f, "A departure behind the runway ends with an overhead pass over the runway head",
                    "closest " + closest.ToString("0.#") + " cells");
                if (!pass.Destroyed) { pass.Destroy(); }

                // 降落：淨空區有人 → 復飛，人走了自己再降。Go around while someone is in the lane.
                GenSpawn.Spawn(walker, laneCell, uavMap);
                walker.drafter.Drafted = true;   // 站著不走，不然等飛機回來時可能已經走出淨空區
                craft.BeginLeg(uavMap.Tile, AerocraftWorldMode.Returning);
                t = TickUntil(() => craft.Destroyed || craft.WaitingToLand, 6000);
                Check(craft.WaitingToLand && craft.GoArounds == 1 && !craft.Destroyed, "Back home with someone in the lane: it goes around", t + " ticks, go-arounds " + craft.GoArounds);
                walker.DeSpawn();
                t = TickUntil(() => craft.Destroyed, AerocraftTuningDef.Current.landingRetryTicks + 60);
                Projectile_AerocraftLanding landing = uavMap.listerThings.AllThings.OfType<Projectile_AerocraftLanding>().FirstOrDefault(l => l.Airframe == rwPlane);
                Check(craft.Destroyed && landing != null, "Once the lane is clear it lands on its own", t + " ticks");
                Check(landing != null && !landing.emergency && landing.landingRot == Rot4.South && landing.HasEntryHeading
                      && Mathf.Abs(Mathf.DeltaAngle(landing.EntryHeading, rwHead.ApproachFrom)) < 0.5f,
                    "It comes in from the far end of the lane, nose toward the runway head", landing?.landingRot + " " + landing?.EntryHeading.ToString("0"));
                t = TickUntil(() => rwPlane.Spawned, 3000);
                IntVec3 expected = rwHead.LandingCell(planeDef);
                Check(rwPlane.Spawned && rwPlane.Position == expected && rwPlane.Rotation == Rot4.South, "It stops just in front of the runway head facing it",
                    t + " ticks, at " + rwPlane.Position + " (" + rwPlane.Rotation + "), expected " + expected);
                Check(rwPlane.BlockedRunway == rwHead, "Parked there it blocks the runway");
                Alert_AircraftOnRunway alert = new Alert_AircraftOnRunway();
                Check(alert.GetReport().active, "The aircraft-on-runway alert is up");

                // 跑道被擋：第二架迫降。The runway is blocked: a second aircraft makes an emergency landing.
                secondFrame = MakeBuilding(planeDef);
                CompAerocraft secondComp = secondFrame.TryGetComp<CompAerocraft>();
                secondComp.State.faction = Faction.OfPlayer;
                secondComp.State.home = uavMap.Parent;
                second = (WorldObject_Aerocraft)WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("FFF_Aerocraft"));
                second.Setup(uavMap.Tile, Faction.OfPlayer);
                ExclusiveCustody.Transfer(secondFrame, second, out _);
                Find.WorldObjects.Add(second);
                Check(Building_AerocraftRunwayHead.FindFor(uavMap, secondFrame, Faction.OfPlayer, null, out _) == null, "The blocked runway takes no landing");
                Check(second.TryLandHome(), "The second aircraft still comes down");
                Projectile_AerocraftLanding emergency = uavMap.listerThings.AllThings.OfType<Projectile_AerocraftLanding>().FirstOrDefault(l => l.Airframe == secondFrame);
                Check(emergency != null && emergency.emergency, "It makes an emergency landing", emergency?.Position.ToString());
                t = TickUntil(() => secondFrame.Spawned, 3000);
                Check(secondFrame.Spawned && secondFrame.HitPoints < secondFrame.MaxHitPoints, "It is down, damaged",
                    t + " ticks, " + secondFrame.HitPoints + " / " + secondFrame.MaxHitPoints + " at " + secondFrame.Position);
                if (secondFrame.Spawned) { secondFrame.Destroy(); }
            }
            finally
            {
                if (craft != null && !craft.Destroyed) { craft.Lose(); }
                if (second != null && !second.Destroyed) { second.Lose(); }
                if (secondFrame != null && !secondFrame.Destroyed) { secondFrame.Destroy(); }
                if (walker.Spawned) { walker.DeSpawn(); }
                if (!walker.Destroyed) { walker.Destroy(); }
                List<string> problems = ExclusiveCustody.Problems(out int holders, out int held);
                Check(problems.Count == 0, "No custody problems", holders + " holders, " + held + " held; " + string.Join(" | ", problems));
            }
        }

        private static void AerocraftRelocate()
        {
            Section("UAV: pushing the aircraft (relocation)");
            if (rwPlane == null || !rwPlane.Spawned || rwPad == null || rwHead == null) { Check(false, "The landed runway aircraft is on the map"); return; }
            CompRelocatable reloc = rwPlane.GetComp<CompRelocatable>();
            MapComponent_RelocationTransit transit = uavMap.GetComponent<MapComponent_RelocationTransit>();
            WorkGiver_Scanner giver = DefDatabase<WorkGiverDef>.GetNamedSilentFail("FFF_Relocate")?.Worker as WorkGiver_Scanner;
            Check(transit != null && giver != null, "The relocation map component and work giver exist");
            if (transit == null || giver == null) { return; }

            Check(reloc.CanRelocateNow(out string nowWhy), "The aircraft can be moved", nowWhy);
            Check(!reloc.CanPlaceAt(rwPad.Position + new IntVec3(0, 0, 12), Rot4.North, uavMap).Accepted, "It cannot be pushed off the pads");
            AcceptanceReport onPad = reloc.CanPlaceAt(rwPad.Position, Rot4.North, uavMap);
            Check(onPad.Accepted, "It can be pushed onto the hangar pad", onPad.Reason);

            Pawn pusher = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
            for (int i = 0; i < 30 && !pusher.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation); i++)
            {
                Find.WorldPawns.PassToWorld(pusher, PawnDiscardDecideMode.Discard);
                pusher = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
            }
            GenSpawn.Spawn(pusher, rwPlane.Position + new IntVec3(4, 0, 0), uavMap);
            pusher.workSettings.EnableAndInitialize();
            foreach (WorkTypeDef wt in DefDatabase<WorkTypeDef>.AllDefsListForReading)
            {
                if (!pusher.WorkTypeIsDisabled(wt)) { pusher.workSettings.SetPriority(wt, 0); }
            }
            try
            {
                reloc.SetOrder(rwPad.Position, Rot4.North);
                Check(reloc.HasOrder && transit.Orders.Contains(reloc), "The move order is registered");
                Check(giver.HasJobOnThing(pusher, rwPlane), "A colonist will take the move");
                pusher.jobs.StartJob(giver.JobOnThing(pusher, rwPlane), JobCondition.InterruptForced);
                int t = TickUntil(() => transit.IsCarrying(rwPlane), 2500);
                Check(transit.IsCarrying(rwPlane) && !rwPlane.Spawned && rwPlane.ParentHolder == transit, "The colonist picks it up", t + " ticks, job " + pusher.CurJobDef?.defName);
                TickFor(60);

                // 中斷：徵召搬運者，飛機留在路上。Interrupt by drafting the carrier.
                pusher.drafter.Drafted = true;
                TickFor(2);
                RelocationEntry entry = transit.EntryFor(rwPlane);
                Check(entry != null && entry.Interrupted && !rwPlane.Spawned, "Drafting the carrier leaves the move interrupted", entry?.lastCell.ToString());
                Check(new Alert_RelocationInterrupted().GetReport().active, "The interrupted-move alert is up");
                pusher.drafter.Drafted = false;
                Job resume = giver.NonScanJob(pusher);
                Check(resume != null, "A colonist can take over the interrupted move");
                if (resume != null) { pusher.jobs.StartJob(resume, JobCondition.InterruptForced); }
                t = TickUntil(() => rwPlane.Spawned, 6000);
                Check(rwPlane.Spawned && rwPlane.Position == rwPad.Position && rwPlane.Rotation == Rot4.North, "It is set down on the hangar pad, turned around",
                    t + " ticks, at " + rwPlane.Position + " (" + rwPlane.Rotation + ")");
                Check(!reloc.HasOrder && transit.Entries.Count == 0 && rwPlane.BlockedRunway == null && rwPad.ParkedAircraft == rwPlane, "The order is done and the runway is clear");

                // 推回跑道頭。Push it back onto the runway head.
                reloc.SetOrder(rwHead.Position, Rot4.North);
                pusher.jobs.StartJob(giver.JobOnThing(pusher, rwPlane), JobCondition.InterruptForced);
                t = TickUntil(() => !reloc.HasOrder && rwPlane.Spawned, 8000);
                Check(rwHead.ParkedAircraft == rwPlane && rwPlane.Rotation == Rot4.North, "Pushed back onto the runway head", t + " ticks, at " + rwPlane.Position);
                TickFor(1);
                Check(rwHead.CanLaunch(out string why), "It is ready to take off again", why);
            }
            finally
            {
                if (transit.IsCarrying(rwPlane) && pusher.Spawned) { pusher.jobs.EndCurrentJob(JobCondition.InterruptForced); }
                if (pusher.Spawned) { pusher.DeSpawn(); }
                if (!pusher.Destroyed) { pusher.Destroy(); }
                List<string> problems = ExclusiveCustody.Problems(out int holders, out int held);
                Check(problems.Count == 0, "No custody problems", holders + " holders, " + held + " held; " + string.Join(" | ", problems));
            }
        }

        private static ThingDef VtolDef => DefDatabase<ThingDef>.GetNamedSilentFail("AutoTest_VtolUAV");

        private static Building_Aerocraft SpawnVtol(IntVec3 cell, Rot4 rot)
        {
            Building_Aerocraft v = (Building_Aerocraft)GenSpawn.Spawn(MakeBuilding(VtolDef), cell, uavMap, rot);
            v.Aerocraft.State.faction = Faction.OfPlayer;
            v.Aerocraft.State.home = uavMap.Parent;
            v.Aerocraft.Tank.Refuel(float.MaxValue);
            return v;
        }

        private static WorldObject_Aerocraft MakeVtolCraft(out Thing frame)
        {
            frame = MakeBuilding(VtolDef);
            CompAerocraft c = frame.TryGetComp<CompAerocraft>();
            c.State.faction = Faction.OfPlayer;
            c.State.home = uavMap.Parent;
            c.Tank.Refuel(float.MaxValue);
            WorldObject_Aerocraft craft = (WorldObject_Aerocraft)WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("FFF_Aerocraft"));
            craft.Setup(uavMap.Tile, Faction.OfPlayer);
            ExclusiveCustody.Transfer(frame, craft, out _);
            Find.WorldObjects.Add(craft);
            return craft;
        }

        private static void AerocraftVtolPad()
        {
            Section("UAV: VTOL take-off and landing");
            ThingDef padDef = DefDatabase<ThingDef>.GetNamedSilentFail("AutoTest_VtolPad");
            if (uavMap == null || VtolDef == null || padDef == null) { Check(false, "UAV base and test VTOL defs exist"); return; }
            AerocraftExtension ext = AerocraftExtension.Of(VtolDef);
            Check(ext.kind == AerocraftKind.Vtol && ext.vtol != null, "The test VTOL is a vertical take-off aircraft");

            IntVec3 padCell = new IntVec3(22, 0, 70);
            ClearArea(CellRect.FromLimits(padCell.x - 8, padCell.z - 8, padCell.x + 8, padCell.z + 8));
            Building_AerocraftVtolPad pad = (Building_AerocraftVtolPad)GenSpawn.Spawn(MakeBuilding(padDef), padCell, uavMap, Rot4.East);
            Check(pad.Gate != null && pad.Gate.Corridor.vertical && ((IAirGate)pad.Gate).IsVertical, "The pad is a vertical gate");
            Check(GenConstruct.CanPlaceBlueprintAt_NewTemp(VtolDef, padCell, Rot4.North, uavMap).Accepted, "A VTOL can stand on the pad");
            if (MediumUavDef != null)
            {
                Check(!GenConstruct.CanPlaceBlueprintAt_NewTemp(MediumUavDef, padCell, Rot4.North, uavMap).Accepted, "A runway aircraft cannot stand on a VTOL pad");
            }
            IntVec3 roofCell = padCell + new IntVec3(3, 0, 0);
            uavMap.roofGrid.SetRoof(roofCell, RoofDefOf.RoofConstructed);
            Check(!padDef.PlaceWorkers.All(w => w.AllowsPlacing(padDef, padCell, Rot4.North, uavMap).Accepted), "A pad cannot be placed under a roof");

            Building_Aerocraft vtol = SpawnVtol(padCell, Rot4.North);
            AerocraftVtolMount mount = new AerocraftVtolMount(pad, vtol);
            Check(AerocraftVtol.SpotUnder(vtol) == pad && pad.ParkedAircraft == vtol, "The VTOL stands on the pad");
            TickFor(1);
            Check(!mount.CanLaunch(out string roofWhy), "A roof over the pad blocks the take-off", roofWhy);
            uavMap.roofGrid.SetRoof(roofCell, null);
            TickFor(1);
            Check(mount.CanLaunch(out string okWhy), "With the roof gone it may take off", okWhy);

            Pawn walker = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
            GenSpawn.Spawn(walker, padCell + new IntVec3(2, 0, 2), uavMap);
            Check(!mount.CanLaunch(out string pawnWhy), "Someone next to it holds the take-off", pawnWhy);
            walker.DeSpawn();

            List<WorldObject_Aerocraft> crafts = new List<WorldObject_Aerocraft>();
            List<Thing> frames = new List<Thing> { vtol };
            try
            {
                float before = vtol.Aerocraft.Tank.Fuel;
                PlanetTile target = TileAtDistance(uavMap.Tile, 2f, 3f);
                WorldObject_Aerocraft craft = AerocraftSortie.Launch(mount, vtol, target, out string sortieWhy);
                Check(craft != null && !vtol.Spawned, "It takes off vertically from the pad", sortieWhy);
                if (craft == null) { return; }
                crafts.Add(craft);
                Check(vtol.Aerocraft.Tank.Fuel <= before - ext.vtol.verticalFuelCost + 0.01f, "Vertical take-off costs fuel",
                    before.ToString("0.#") + " -> " + vtol.Aerocraft.Tank.Fuel.ToString("0.#"));
                int t = TickUntil(() => craft.Spawned, 1500);
                Check(craft.Spawned, "The world object is in the air", t + " ticks");

                craft.BeginLeg(uavMap.Tile, AerocraftWorldMode.Returning);
                t = TickUntil(() => craft.Destroyed, 6000);
                Projectile_AerocraftLanding landing = uavMap.listerThings.AllThings.OfType<Projectile_AerocraftLanding>().FirstOrDefault(l => l.Airframe == vtol);
                Check(craft.Destroyed && landing != null && landing.Position == pad.Position && landing.landingRot == pad.Rotation,
                    "Back home it comes down onto the pad, parked the way the pad faces", t + " ticks, " + landing?.Position + " " + landing?.landingRot);
                t = TickUntil(() => vtol.Spawned, 3000);
                Check(vtol.Spawned && vtol.Position == pad.Position && vtol.Rotation == Rot4.East, "It is parked on the pad", t + " ticks, at " + vtol.Position + " (" + vtol.Rotation + ")");

                // 起降坪被佔：改降其他位置；全部被佔：野外降落。Pad taken: another spot; everything taken: field landing.
                Building other = AerocraftVtol.FindLandingSpot(uavMap, ThingMaker.MakeThing(VtolDef), Faction.OfPlayer, IntVec3.Invalid, out IntVec3 otherCell, out _, out _);
                Info("Other free landing spot: " + (other?.LabelShort ?? "none") + " at " + otherCell);
                int guard = 0;
                while (other != null && guard++ < 4)
                {
                    WorldObject_Aerocraft c2 = MakeVtolCraft(out Thing f2);
                    crafts.Add(c2);
                    frames.Add(f2);
                    Check(c2.TryLandHome(), "Pad taken: a VTOL lands on " + other.LabelShort);
                    t = TickUntil(() => f2.Spawned, 3000);
                    Check(f2.Spawned && AerocraftVtol.SpotUnder((Building_Aerocraft)f2) == other, "It is parked on " + other.LabelShort, t + " ticks, at " + f2.Position);
                    other = AerocraftVtol.FindLandingSpot(uavMap, ThingMaker.MakeThing(VtolDef), Faction.OfPlayer, IntVec3.Invalid, out otherCell, out _, out _);
                }
                Check(other == null, "Every landing spot is now taken");
                WorldObject_Aerocraft c3 = MakeVtolCraft(out Thing f3);
                crafts.Add(c3);
                frames.Add(f3);
                Check(c3.TryLandHome(), "With no spot free a VTOL still comes down");
                t = TickUntil(() => f3.Spawned, 3000);
                Check(f3.Spawned && AerocraftVtol.SpotUnder((Building_Aerocraft)f3) == null && f3.HitPoints == f3.MaxHitPoints,
                    "It lands in the open, undamaged", t + " ticks, at " + f3.Position + ", " + f3.HitPoints + " / " + f3.MaxHitPoints);
            }
            finally
            {
                foreach (WorldObject_Aerocraft c in crafts) { if (!c.Destroyed) { c.Lose(); } }
                foreach (Thing f in frames) { if (!f.Destroyed) { f.Destroy(); } }
                if (!pad.Destroyed) { pad.Destroy(); }
                if (walker.Spawned) { walker.DeSpawn(); }
                if (!walker.Destroyed) { walker.Destroy(); }
                List<string> problems = ExclusiveCustody.Problems(out int holders, out int held);
                Check(problems.Count == 0, "No custody problems", holders + " holders, " + held + " held; " + string.Join(" | ", problems));
            }
        }
    }
}

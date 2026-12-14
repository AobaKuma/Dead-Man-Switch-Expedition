using Fortified;
using RimWorld;
using RimWorld.Planet;
using System.Collections.Generic;
using System.Linq;
using Verse;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 固定翼 UAV P7b：波次打擊的發射源介面。地面發射架經介面的估算與原本一致；在空 UAV 的掛點飛彈列為候選、
    /// 從 UAV 位置起算、機載解算、被保留後不能單發，指揮台發射後由 UAV 從空中射出並記在任務上。
    /// Fixed-wing UAV P7b: strike launch sources. Ground launchers forward unchanged; an airborne UAV's hardpoint missile is a candidate
    /// timed from the UAV, solved on board, held by the reservation, and fired from the air by the console.
    /// </summary>
    public static partial class AutoTest
    {
        private static void AerocraftStrikePlanner()
        {
            Section("UAV: strike planner launch sources");
            ThingDef maverickDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Missile_Maverick");
            ThingDef termiteDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Missile_Termite");
            ThingDef railDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Building_LoiteringLauncher");
            ThingDef tableDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_StrikePlanningTable");
            if (uavMap == null || maverickDef == null || termiteDef == null || railDef == null || tableDef == null)
            {
                Check(false, "UAV base, Maverick, Termite, missile rail and strike planning table defs exist");
                return;
            }
            if (uavStation == null || !uavStation.Spawned)
            {
                uavStation = (Building)GenSpawn.Spawn(MakeBuilding(DefDatabase<ThingDef>.GetNamed("DMSE_UAVGroundStation")), uavMap.Center + new IntVec3(5, 0, -4), uavMap, Rot4.North);
                PowerUp(uavStation);
            }
            Faction enemy = Find.FactionManager.RandomEnemyFaction(allowHidden: false, allowDefeated: false, allowNonHumanlike: false);
            PlanetTile home = uavMap.Tile;
            PlanetTile siteTile = TileAtDistance(home, 1.5f, 3f);
            Settlement site = null;
            WorldObject_Aerocraft craft = null;
            Building_MissileRack rack = null;
            Thing table = null;
            CompStrikeConsole console = null;
            try
            {
                if (!siteTile.Valid || Find.WorldObjects.MapParentAt(siteTile) != null) { Check(false, "Found an empty tile 1.5-3 tiles away for the strike target"); return; }
                site = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
                site.Tile = siteTile;
                site.SetFaction(enemy);
                site.Name = "UAV strike plan target";
                Find.WorldObjects.Add(site);

                // 地面發射架：經介面的估算與原本的算法一致。Ground launcher forwards unchanged.
                IntVec3 railCell = new IntVec3(22, 0, 30);
                ClearArea(CellRect.FromLimits(railCell.x - 8, railCell.z - 8, railCell.x + 8, railCell.z + 16));
                rack = (Building_MissileRack)GenSpawn.Spawn(MakeBuilding(railDef), railCell, uavMap, Rot4.North);
                Thing termite = ThingMaker.MakeThing(termiteDef);
                Check(rack.GetDirectlyHeldThings().TryAdd(termite), "A Termite loads onto the missile rail");
                CompMissileLauncher_WorldTargeting rail = rack.AllComps.OfType<CompMissileLauncher_WorldTargeting>().FirstOrDefault();
                List<StrikeCandidate> list = StrikeRoundUtility.Candidates(uavMap, siteTile, -1, out _);
                StrikeCandidate ground = list.Find(c => c.round == termite);
                if (rail == null || ground == null) { Check(false, "The rail's Termite is a strike candidate"); }
                else
                {
                    MissileConfig tc = rail.BuildFiringConfig(termite);
                    int oldFlight = rail.AimTicks + rail.DepartureTicksFor(tc, siteTile) + StrikeRoundUtility.FlightTicks(tc, home, siteTile);
                    Check(ground.source == rail && ground.launcher == rail && ((IStrikeLaunchSource)rail).OriginTile == home, "A ground launcher is its own launch source, starting from its map");
                    Check(ground.flightTicks == oldFlight, "Its flight time is the same as before", ground.flightTicks + " vs " + oldFlight);
                    StrikeSlot gs = new StrikeSlot { launcher = rack, round = termite };
                    Check(gs.Source == rail && StrikeRoundUtility.ChannelCost(gs) == (tc?.StrikeChannelCost ?? 1), "It uses the map's fire control channels as before",
                        StrikeRoundUtility.ChannelCost(gs) + " channels");
                }

                // 在空 UAV：候選、時間、機載解算。Airborne UAV as a source.
                craft = MakeCraft(home, Faction.OfPlayer);
                CompAerocraft comp = craft.Airframe.TryGetComp<CompAerocraft>();
                Thing mav = AerocraftHardpoints.Mount(comp, ThingMaker.MakeThing(maverickDef), 0, out string mw);
                Check(mav != null, "A Maverick mounts on the UAV", mw);
                TickFor(130);
                Check(craft.Airborne && !craft.LinkLost, "The UAV is airborne with a data link");
                IStrikeLaunchSource src = comp;
                Check(comp.Craft == craft && src.Active && src.OriginTile == craft.Tile, "The UAV is a launch source at its own position");
                Check(StrikeLaunchSources.OnMap(uavMap, Faction.OfPlayer).Contains(src), "The base with a ground control station lists it");
                list = StrikeRoundUtility.Candidates(uavMap, siteTile, -1, out _);
                StrikeCandidate air = list.Find(c => c.round == mav);
                Check(air != null && air.source == src && air.launcher == null, "The UAV's Maverick is a strike candidate");
                if (air == null) { return; }
                MissileConfig mc = air.config;
                Check(air.Assignable, "It reaches the target", air.issueText);
                Check(air.flightTicks == StrikeRoundUtility.FlightTicks(mc, craft.Tile, siteTile), "Its flight time starts at the UAV, with no climb-out", air.flightTicks + " ticks");
                StrikeSlot slot = new StrikeSlot { launcher = (ThingWithComps)craft.Airframe, round = mav };
                Check(StrikeRoundUtility.ChannelCost(slot) == 0, "It uses no fire control channel of the base");

                table = GenSpawn.Spawn(MakeBuilding(tableDef), uavMap.Center + new IntVec3(-6, 0, -6), uavMap, Rot4.North);
                console = table.TryGetComp<CompStrikeConsole>();
                Check(console != null && console.CannotPlanReason() == null, "The planning table can plan a strike with only a UAV missile", console?.CannotPlanReason());
                var draft = new StrikeMission
                {
                    targetTile = siteTile, targetParent = site, targetedSite = true, state = StrikeMissionState.Planning,
                    createdTick = Find.TickManager.TicksGame, name = "AutoTest UAV strike",
                };
                draft.waves.Add(new StrikeWave { slots = new List<StrikeSlot> { slot } });
                Check(console.Commit(draft, out string commitWhy), "The mission is confirmed", commitWhy);
                StrikeMission mission = console.mission;
                Check(mission != null && slot.solved && mission.state == StrikeMissionState.Ready, "Solved on board: ready without hand computation", mission?.state.ToString());
                Check(StrikeReservation.IsReservedAnywhere(mav), "The Maverick is reserved for the mission");
                Command fire = craft.GetGizmos().OfType<Command>().FirstOrDefault(g => g.defaultLabel == "FFF.Aerocraft.Strike.Fire".Translate());
                Check(fire == null || fire.Disabled, "The UAV cannot single-fire the reserved missile", fire?.disabledReason);
                List<StrikePlanWave> plan = console.PlanTimeline(mission, mission.waves);
                Check(plan.Count == 1 && plan[0].arriveMin > Find.TickManager.TicksGame, "The timeline gives an arrival time");

                string why = console.CannotFireReason(0, partial: false);
                Check(why == null, "The wave can fire", why);
                int id = mission.id;
                Check(console.FireWave(0, partial: false) == 1, "The wave queues the UAV's missile");
                int t = TickUntil(() => slot.state != StrikeSlotState.Queued, 120);
                Check(slot.state == StrikeSlotState.Launched && slot.track != null && !slot.track.Destroyed, "The UAV fires it from the air", t + " ticks, " + slot.state + " " + slot.skipReason);
                if (slot.track != null)
                {
                    Check(slot.track.strikeMissionId == id && slot.track.launchedByLabel == comp.AerocraftName, "The missile belongs to the mission and is launched by the UAV");
                }
                Check(mav.Destroyed && AerocraftHardpoints.LoadedCount(comp) == 0, "The hardpoint is empty");
                Check(console.mission == null && !StrikeReservation.IsReservedAnywhere(mav), "The mission ends and releases the reservation");
            }
            finally
            {
                if (console?.mission != null) { console.CancelMission(null); }
                if (craft != null && !craft.Destroyed) { craft.Lose(); }
                foreach (WorldObject_OutgoingMissile m in Find.WorldObjects.AllWorldObjects.OfType<WorldObject_OutgoingMissile>().Where(m => m.destinationTile == siteTile).ToList()) { m.Destroy(); }
                if (site != null && !site.Destroyed) { site.Destroy(); }
                if (rack != null && !rack.Destroyed) { rack.Destroy(); }
                if (table != null && !table.Destroyed) { table.Destroy(); }
                List<string> problems = ExclusiveCustody.Problems(out int holders, out int held);
                Check(problems.Count == 0, "No custody problems", holders + " holders, " + held + " held; " + string.Join(" | ", problems));
            }
        }

        /// <summary>P7b 出擊編組：停在地上的 UAV 為打擊任務出擊，殖民者搬上發射架、掛預定彈，到位後由指揮台發射，打完返航。</summary>
        private static void AerocraftSortieStep()
        {
            Section("UAV: strike sortie");
            ThingDef maverickDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Missile_Maverick");
            ThingDef railDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Building_UAVLauncher");
            ThingDef tableDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_StrikePlanningTable");
            if (uavMap == null || maverickDef == null || railDef == null || tableDef == null || uavStation == null)
            {
                Check(false, "UAV base, Maverick, UAV rail and strike planning table defs exist");
                return;
            }
            Faction enemy = Find.FactionManager.RandomEnemyFaction(allowHidden: false, allowDefeated: false, allowNonHumanlike: false);
            PlanetTile home = uavMap.Tile;
            PlanetTile siteTile = TileAtDistance(home, 1.5f, 3f);
            IntVec3 railCell = new IntVec3(22, 0, 30);
            ClearArea(CellRect.FromLimits(railCell.x - 8, railCell.z - 8, railCell.x + 8, railCell.z + 16));
            Settlement site = null;
            Building_AerocraftLauncher rail = null;
            Thing table = null, uav = null, mav = null;
            CompStrikeConsole console = null;
            StrikeSortie sortie = null;
            List<Pawn> workers = new List<Pawn>();
            try
            {
                if (!siteTile.Valid || Find.WorldObjects.MapParentAt(siteTile) != null) { Check(false, "Found an empty tile 1.5-3 tiles away for the strike target"); return; }
                site = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
                site.Tile = siteTile;
                site.SetFaction(enemy);
                site.Name = "UAV sortie target";
                Find.WorldObjects.Add(site);

                rail = (Building_AerocraftLauncher)GenSpawn.Spawn(MakeBuilding(railDef), railCell, uavMap, Rot4.North);
                if (rail.GetComp<CompPowerTrader>() != null) { PowerUp(rail); }
                rail.GetComp<CompRefuelable>()?.Refuel(80f);
                uav = GenSpawn.Spawn(ThingMaker.MakeThing(UavDef), railCell + new IntVec3(4, 0, -4), uavMap);
                CompAerocraft comp = uav.TryGetComp<CompAerocraft>();
                comp.State.faction = Faction.OfPlayer;
                comp.State.home = uavMap.Parent;
                comp.State.wear = 0f;
                mav = GenSpawn.Spawn(ThingMaker.MakeThing(maverickDef), railCell + new IntVec3(-4, 0, -4), uavMap);
                table = GenSpawn.Spawn(MakeBuilding(tableDef), uavMap.Center + new IntVec3(-6, 0, -6), uavMap, Rot4.North);
                console = table.TryGetComp<CompStrikeConsole>();
                Check(console.CanPlanSorties && console.CannotPlanReason() == null, "With only a parked UAV and a missile in storage, the console can plan a sortie", console.CannotPlanReason());

                // 規劃。Plan.
                var draft = new StrikeMission
                {
                    targetTile = siteTile, targetParent = site, targetedSite = true, state = StrikeMissionState.Planning,
                    createdTick = Find.TickManager.TicksGame, name = "AutoTest UAV sortie",
                };
                draft.waves.Add(new StrikeWave());
                StrikeSorties.draft = draft;
                Check(SortiePlanning.ParkedAirframes(uavMap).Contains(uav), "The parked UAV can be planned");
                sortie = SortiePlanning.NewSortie(uav, uavMap, draft);
                // 前面步驟可能留下空的發射架與飛彈：預設只要合理，之後固定用這座發射架與這枚 Maverick。Earlier steps may leave spares.
                List<ThingWithComps> gates = SortiePlanning.Gates(uav, uavMap, sortie);
                Check(sortie.gate != null && gates.Contains(sortie.gate) && gates.Contains(rail), "The default launcher is an empty UAV launcher, and the new rail is offered",
                    sortie.gate?.LabelShort + ", " + gates.Count + " offered");
                Check(sortie.loads.Count > 0 && sortie.loads.All(l => l.round != null && SortiePlanning.Fits(comp, l.round, l.slot) && l.round.def == maverickDef),
                    "Empty hardpoints get a fitting Maverick from storage", string.Join(", ", sortie.loads.Select(l => (l.slot + 1) + ": " + l.round?.LabelShort)));
                sortie.gate = rail;
                sortie.loads.Clear();
                sortie.loads.Add(new SortieLoad { slot = 0, round = mav });
                float range = SortiePlanning.PlanRange(sortie);
                float standoff = MissileWorldUtility.RangeDistance(sortie.launchTile, siteTile);
                Check(sortie.launchTile.Valid && (sortie.launchTile == home || standoff <= range * StrikeSorties.StandoffFactor + 1f),
                    "The default launch point puts the target inside the missile range", standoff.ToString("0.#") + " of " + range.ToString("0.#") + " tiles");
                float needed = StrikeSorties.FuelNeeded(comp.Ext, home, sortie.launchTile);
                Check(needed <= comp.Tank.Capacity && StrikeSorties.Validate(sortie, uavMap) == null, "The sortie is valid and its fuel fits the tank",
                    needed.ToString("0") + " / " + comp.Tank.Capacity.ToString("0"));
                PlanetTile farTile = sortie.launchTile;
                sortie.launchTile = TileAtDistance(home, 60f, 90f);
                Check(StrikeSorties.Validate(sortie, uavMap) != null, "A launch point beyond the fuel is refused", StrikeSorties.Validate(sortie, uavMap));
                sortie.launchTile = farTile;
                draft.sorties.Add(sortie);
                StrikeCandidate c = StrikeRoundUtility.Candidates(uavMap, siteTile, -1, out _).Find(x => x.round == mav);
                Check(c != null && c.source == (IStrikeLaunchSource)comp && c.Assignable, "The planned Maverick is a strike candidate of the UAV", c?.issueText);
                if (c == null) { return; }
                StrikeSlot slot = new StrikeSlot { launcher = (ThingWithComps)uav, round = mav };
                draft.waves[0].slots.Add(slot);
                StrikeSorties.draft = null;
                Check(console.Commit(draft, out string commitWhy), "The mission with the sortie is confirmed", commitWhy);
                StrikeMission mission = console.mission;
                Check(StrikeReservation.IsReservedAnywhere(uav) && StrikeReservation.IsReservedAnywhere(mav) && StrikeSorties.For(uav) == sortie,
                    "The UAV and the Maverick are reserved for the mission");
                Check(comp.State.OrderAt(0)?.groupKey == AerocraftHardpoints.GroupKey(mav), "Hardpoint 1 is ordered to carry the Maverick");
                Check(console.CannotFireReason(0, partial: false) != null, "The wave waits for the UAV", console.CannotFireReason(0, partial: false));

                // 整備：殖民者搬上發射架、掛彈。Colonists prepare it.
                Pawn hauler = MakeWorker(railCell + new IntVec3(2, 0, -6), WorkTypeDefOf.Hauling);
                workers.Add(hauler);
                int t = TickUntil(() => sortie.stage != SortieStage.Preparing, 12000);
                Check(rail.Airframe == uav || sortie.stage != SortieStage.Preparing, "A colonist moves the UAV onto the rail", t + " ticks, " + StrikeSorties.StatusLine(sortie) + ", job " + hauler.CurJobDef?.defName);
                Check(sortie.stage != SortieStage.Preparing && AerocraftHardpoints.StoreAt(comp, 0)?.def == maverickDef, "And hangs the planned Maverick", StrikeSorties.StatusLine(sortie));
                Thing mounted = AerocraftHardpoints.StoreAt(comp, 0);
                Check(mounted != null && slot.round == mounted && sortie.loads[0].round == mounted && StrikeReservation.IsReservedAnywhere(mounted),
                    "The mission follows the missile onto the hardpoint");

                // 起飛、到位、發射、返航。Take off, on station, fire, return.
                t = TickUntil(() => sortie.stage == SortieStage.OnStation || !sortie.Live, 6000);
                Check(sortie.stage == SortieStage.OnStation && sortie.craft != null && sortie.craft.Tile == sortie.launchTile, "The UAV takes off by itself and reaches its launch point",
                    t + " ticks, " + StrikeSorties.StatusLine(sortie));
                if (sortie.stage != SortieStage.OnStation) { return; }
                WorldObject_Aerocraft craft = sortie.craft;
                string why = console.CannotFireReason(0, partial: false);
                Check(why == null, "On station, the wave can fire", why);
                Check(console.FireWave(0, partial: false) == 1, "The wave queues the UAV's missile");
                t = TickUntil(() => slot.state != StrikeSlotState.Queued, 120);
                Check(slot.state == StrikeSlotState.Launched && slot.track != null, "The UAV fires from its launch point", t + " ticks, " + slot.state + " " + slot.skipReason);
                Check(console.mission == null && sortie.stage == SortieStage.Released && !StrikeReservation.IsReservedAnywhere(uav), "The mission ends and hands the UAV back");
                Check(craft.Mode == AerocraftWorldMode.Returning, "Afterwards it heads home", craft.Mode.ToString());
                Check(comp.State.OrderAt(0) == null, "Its hardpoint orders are restored");
                craft.Lose();
            }
            finally
            {
                StrikeSorties.draft = null;
                if (console?.mission != null) { console.CancelMission(null); }
                if (sortie?.craft != null && !sortie.craft.Destroyed) { sortie.craft.Lose(); }
                foreach (WorldObject_OutgoingMissile m in Find.WorldObjects.AllWorldObjects.OfType<WorldObject_OutgoingMissile>().Where(m => m.destinationTile == siteTile).ToList()) { m.Destroy(); }
                foreach (Pawn p in workers) { if (!p.Destroyed) { p.Destroy(); } }
                if (uav != null && !uav.Destroyed) { uav.Destroy(); }
                if (mav != null && !mav.Destroyed) { mav.Destroy(); }
                if (site != null && !site.Destroyed) { site.Destroy(); }
                if (rail != null && !rail.Destroyed) { rail.Destroy(); }
                if (table != null && !table.Destroyed) { table.Destroy(); }
                List<string> problems = ExclusiveCustody.Problems(out int holders, out int held);
                Check(problems.Count == 0, "No custody problems", holders + " holders, " + held + " held; " + string.Join(" | ", problems));
            }
        }

        /// <summary>P7b 跑道型出擊編組：停在停機坪的中型機，任務確認後下搬移單推上跑道頭（機頭朝跑道）、掛預定彈、自動起飛到位；取消後返航。</summary>
        private static void AerocraftRunwaySortieStep()
        {
            Section("UAV: runway sortie");
            ThingDef maverickDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Missile_Maverick");
            ThingDef tableDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_StrikePlanningTable");
            if (uavMap == null || maverickDef == null || tableDef == null || rwHead == null || !rwHead.Spawned || rwPlane == null || rwPlane.Destroyed || rwPad == null || !rwPad.Spawned)
            {
                Check(false, "The runway head, hangar pad and medium UAV from the runway steps are on the map");
                return;
            }
            // 垂直起降型只看位置種類。VTOL take-off spots by kind.
            ThingDef vtolPadDef = DefDatabase<ThingDef>.GetNamedSilentFail("AutoTest_VtolPad");
            if (VtolDef != null && vtolPadDef != null)
            {
                Thing vtol = MakeBuilding(VtolDef), vpad = MakeBuilding(vtolPadDef);
                Check(SortiePlanning.GateFits(vtol, vpad) && SortiePlanning.GateFits(vtol, rwHead) && !SortiePlanning.GateFits(rwPlane, vpad) && SortiePlanning.GateFits(rwPlane, rwHead),
                    "VTOL aircraft take off from pads or runway heads; runway aircraft only from runway heads");
            }

            // 飛機先停到停機坪（不在跑道頭上）。Park the plane on the hangar pad first.
            if (!rwPlane.Spawned || SortiePlanning.CurrentMount(rwPlane) != null)
            {
                if (AerocraftVtol.AircraftOn(rwPad) is Building_Aerocraft other && other != rwPlane) { Check(false, "The hangar pad is free"); return; }
                if (rwPlane.Spawned) { rwPlane.DeSpawn(); }
                else if (rwPlane.holdingOwner != null) { rwPlane.holdingOwner.Remove(rwPlane); }
                GenSpawn.Spawn(rwPlane, rwPad.Position, uavMap, Rot4.South);
            }
            Check(rwPlane.Spawned && SortiePlanning.CurrentMount(rwPlane) == null && rwPlane.Rotation != rwHead.Rotation,
                "The medium UAV is parked off the runway, facing away from it", rwPlane.Position + " " + rwPlane.Rotation);
            CompAerocraft comp = rwPlane.Aerocraft;
            comp.State.faction = Faction.OfPlayer;
            comp.State.home = uavMap.Parent;
            comp.State.wear = 0f;
            comp.State.overhaulRequested = false;
            comp.Tank.Refuel(float.MaxValue);

            Faction enemy = Find.FactionManager.RandomEnemyFaction(allowHidden: false, allowDefeated: false, allowNonHumanlike: false);
            PlanetTile home = uavMap.Tile;
            PlanetTile siteTile = TileAtDistance(home, 1.5f, 3f);
            Settlement site = null;
            Thing table = null, mav = null;
            CompStrikeConsole console = null;
            StrikeSortie sortie = null;
            List<Pawn> workers = new List<Pawn>();
            try
            {
                if (!siteTile.Valid || Find.WorldObjects.MapParentAt(siteTile) != null) { Check(false, "Found an empty tile 1.5-3 tiles away for the strike target"); return; }
                site = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
                site.Tile = siteTile;
                site.SetFaction(enemy);
                site.Name = "UAV runway sortie target";
                Find.WorldObjects.Add(site);
                mav = GenSpawn.Spawn(ThingMaker.MakeThing(maverickDef), rwPad.Position + new IntVec3(-5, 0, 0), uavMap);
                table = GenSpawn.Spawn(MakeBuilding(tableDef), uavMap.Center + new IntVec3(-6, 0, -6), uavMap, Rot4.North);
                console = table.TryGetComp<CompStrikeConsole>();

                var draft = new StrikeMission
                {
                    targetTile = siteTile, targetParent = site, targetedSite = true, state = StrikeMissionState.Planning,
                    createdTick = Find.TickManager.TicksGame, name = "AutoTest runway sortie",
                };
                draft.waves.Add(new StrikeWave());
                StrikeSorties.draft = draft;
                Check(SortiePlanning.ParkedAirframes(uavMap).Contains(rwPlane), "The parked runway UAV can be planned");
                sortie = SortiePlanning.NewSortie(rwPlane, uavMap, draft);
                Check(sortie.gate == rwHead && sortie.ParkCell == rwHead.Position && sortie.ParkRot == rwHead.Rotation,
                    "Its take-off spot is the runway head, nose along the runway", sortie.gate?.LabelShort + " " + sortie.ParkRot);
                sortie.loads.Clear();
                sortie.loads.Add(new SortieLoad { slot = 0, round = mav });
                Check(StrikeSorties.Validate(sortie, uavMap) == null, "The runway sortie is valid", StrikeSorties.Validate(sortie, uavMap));
                draft.sorties.Add(sortie);
                StrikeCandidate c = StrikeRoundUtility.Candidates(uavMap, siteTile, -1, out _).Find(x => x.round == mav);
                Check(c != null && c.source == (IStrikeLaunchSource)comp, "The planned Maverick is a strike candidate of the runway UAV", c?.issueText);
                if (c == null) { return; }
                StrikeSlot slot = new StrikeSlot { launcher = rwPlane, round = mav };
                draft.waves[0].slots.Add(slot);
                StrikeSorties.draft = null;
                Check(console.Commit(draft, out string commitWhy), "The mission with the runway sortie is confirmed", commitWhy);

                // 推上跑道頭。Push onto the runway head.
                CompRelocatable reloc = rwPlane.GetComp<CompRelocatable>();
                TickFor(120);
                Check(reloc.HasOrder && reloc.TargetCell == rwHead.Position && reloc.TargetRot == rwHead.Rotation, "The sortie orders the plane pushed onto the runway head",
                    StrikeSorties.StatusLine(sortie));
                // 照遊戲裡常見的順序：先推上跑道頭，之後才掛彈（預定彈先禁用）。Push first, arm afterwards.
                // 前面步驟留下的同型飛彈也禁用，不然殖民者會改拿它們。Leftover missiles too.
                List<Thing> forbidden = AerocraftHardpoints.AvailableOnMap(uavMap).Select(m => m.Spawned ? m : m.ParentHolder as Thing)
                    .Where(x => x != null && x.Spawned && !x.IsForbidden(Faction.OfPlayer)).Distinct().ToList();
                foreach (Thing x in forbidden) { x.SetForbidden(true, warnOnFail: false); }
                Pawn worker = MakeWorker(rwPad.Position + new IntVec3(4, 0, -4), WorkTypeDefOf.Hauling);
                workers.Add(worker);
                int t = TickUntil(() => sortie.InGate, 15000);
                Check(sortie.InGate && rwHead.ParkedAircraft == rwPlane && rwPlane.Rotation == rwHead.Rotation, "A colonist pushes it onto the runway head",
                    t + " ticks, " + StrikeSorties.StatusLine(sortie) + ", job " + worker.CurJobDef?.defName);
                TickFor(300);
                string forbiddenText = "FFF.Aerocraft.Plan.RoundForbidden".Translate(mav.LabelShort);
                Check(sortie.stage == SortieStage.Preparing && sortie.blocked != null && sortie.blocked.Contains(forbiddenText),
                    "With the planned Maverick forbidden, the sortie says why it is not armed", StrikeSorties.StatusLine(sortie));
                foreach (Thing x in forbidden) { if (!x.Destroyed) { x.SetForbidden(false, warnOnFail: false); } }
                t = TickUntil(() => sortie.stage != SortieStage.Preparing, 10000);
                Check(sortie.stage != SortieStage.Preparing && AerocraftHardpoints.StoreAt(comp, 0)?.def == maverickDef, "Once allowed, a colonist hangs it on the plane on the runway head",
                    t + " ticks, " + StrikeSorties.StatusLine(sortie));

                // 起飛到位、取消返航。Take off, on station, cancel and return.
                worker.DeSpawn();
                t = TickUntil(() => sortie.stage != SortieStage.ReadyToLaunch, 600);
                AerocraftTakeoffRun takeoff = uavMap.listerThings.AllThings.OfType<AerocraftTakeoffRun>().FirstOrDefault(r => r.worldObject == sortie.craft);
                Check(sortie.stage == SortieStage.Launched && takeoff != null, "While it is still taking off the sortie is not yet on station", StrikeSorties.StatusLine(sortie));
                t = TickUntil(() => sortie.stage == SortieStage.OnStation || !sortie.Live, 6000);
                Check(sortie.stage == SortieStage.OnStation && sortie.craft != null && sortie.craft.Spawned && !rwPlane.Spawned, "It takes off from the runway and reaches its launch point",
                    t + " ticks, " + StrikeSorties.StatusLine(sortie));
                if (sortie.craft == null) { return; }
                console.CancelMission(null);
                Check(sortie.stage == SortieStage.Released && !StrikeReservation.IsReservedAnywhere(rwPlane) && sortie.craft.Mode == AerocraftWorldMode.Returning,
                    "Cancelling the mission sends it home", sortie.stage + ", " + sortie.craft.Mode);
                sortie.craft.Lose();
            }
            finally
            {
                StrikeSorties.draft = null;
                if (console?.mission != null) { console.CancelMission(null); }
                if (sortie?.craft != null && !sortie.craft.Destroyed) { sortie.craft.Lose(); }
                foreach (Pawn p in workers) { if (!p.Destroyed) { p.Destroy(); } }
                if (mav != null && !mav.Destroyed) { mav.Destroy(); }
                if (site != null && !site.Destroyed) { site.Destroy(); }
                if (table != null && !table.Destroyed) { table.Destroy(); }
                List<string> problems = ExclusiveCustody.Problems(out int holders, out int held);
                Check(problems.Count == 0, "No custody problems", holders + " holders, " + held + " held; " + string.Join(" | ", problems));
            }
        }

        // ---------------------------------------------------------------- 跑道起飛的巡飛彈 Runway-launched loitering munition

        private static void RunwayMunitionStep()
        {
            Section("Runway: loitering munition take-off");
            ThingDef shahedDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Missile_Shahed");
            ThingDef termiteDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Missile_Termite");
            if (uavMap == null || shahedDef == null || rwHead == null || !rwHead.Spawned || MediumUavDef == null)
            {
                Check(false, "The runway head from the runway steps is on the map");
                return;
            }
            CompMissileRackStorage store = rwHead.Munitions;
            CompMissileLauncher_Runway launcher = rwHead.GetComp<CompMissileLauncher_Runway>();
            Check(store != null && launcher != null, "The runway head has a munition store and a runway launcher");
            if (store == null || launcher == null) { return; }
            if (rwHead.ParkedAircraft != null) { Check(false, "The runway head is empty", rwHead.ParkedAircraft.LabelShort); return; }

            // 停著飛機時不能裝彈。No loading while an aircraft is parked.
            Thing plane = GenSpawn.Spawn(MakeBuilding(MediumUavDef), rwHead.Position, uavMap, rwHead.Rotation);
            Thing probe = ThingMaker.MakeThing(shahedDef);
            Check(rwHead.ParkedAircraft == plane && store.Full && !store.Accepts(probe), "With an aircraft parked on it, the runway head takes no munition");
            plane.Destroy();
            Check(!store.Full && store.Accepts(probe) && (termiteDef == null || !store.Accepts(ThingMaker.MakeThing(termiteDef))),
                "Empty, it takes a long-range loitering munition but not munitions without a runway take-off");

            Faction enemy = Find.FactionManager.RandomEnemyFaction(allowHidden: false, allowDefeated: false, allowNonHumanlike: false);
            PlanetTile siteTile = TileAtDistance(uavMap.Tile, 1.5f, 3f);
            Settlement site = null;
            WorldObject_OutgoingMissile wo = null;
            List<Pawn> workers = new List<Pawn>();
            try
            {
                if (!siteTile.Valid || Find.WorldObjects.MapParentAt(siteTile) != null) { Check(false, "Found an empty tile 1.5-3 tiles away for the strike target"); return; }
                site = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
                site.Tile = siteTile;
                site.SetFaction(enemy);
                site.Name = "Runway munition target";
                Find.WorldObjects.Add(site);

                store.HeldContainer.TryAdd(probe);
                Check(launcher.HasAmmo && launcher.Active, "Loaded, the runway head is an active launch platform", launcher.CompInspectStringExtra());
                AcceptanceReport park = new PlaceWorker_AerocraftParking().AllowsPlacing(MediumUavDef, rwHead.Position, rwHead.Rotation, uavMap);
                Check(!park.Accepted && park.Reason == "FFF.Aerocraft.Runway.MunitionOnHead".Translate(), "Aircraft cannot park on a runway head with a munition waiting", park.Reason);
                Check(!rwHead.CanLaunch(out _), "The runway head reports it cannot launch an aircraft");
                StrikeCandidate c = StrikeRoundUtility.Candidates(uavMap, siteTile, -1, out _).Find(x => x.round == probe);
                Check(c != null && c.source == (IStrikeLaunchSource)launcher, "The munition on the runway head is a strike candidate", c?.issueText);
                MissileConfig config = MissileItemExtension.ConfigFor(probe);
                int estimate = launcher.DepartureTicksFor(config, siteTile);
                Check(estimate >= 400, "Its departure estimate covers the take-off run", estimate + " ticks");

                // 淨空區有人：佇列等。A colonist in the lane holds the queued launch.
                IStrikeLaunchSource source = launcher;
                Pawn walker = MakeWorker(rwHead.Gate.Origin + IntVec3.North.RotatedBy(rwHead.Rotation) * 4);
                workers.Add(walker);
                walker.drafter.Drafted = true;
                Check(source.QueuedLaunchBlocked(Find.TickManager.TicksGame, false) && launcher.CompInspectStringExtra()?.Contains(walker.LabelShort) == true,
                    "A colonist on the runway holds the queued launch, and the runway head says why", launcher.CompInspectStringExtra());
                walker.DeSpawn();
                Check(!source.QueuedLaunchBlocked(Find.TickManager.TicksGame, false), "With the runway clear the launch may go");

                wo = source.TryLaunch(new GlobalTargetInfo(site), probe, false, out string why);
                Check(wo != null, "The strike queue launches it", why);
                if (wo == null) { return; }
                AerocraftTakeoffRun run = uavMap.listerThings.AllThings.OfType<AerocraftTakeoffRun>().FirstOrDefault(r => r.worldObject == wo);
                Check(run != null && store.StoredCount == 0 && !Find.WorldObjects.Contains(wo) && AerocraftTakeoffRun.RunwayBusy(uavMap, rwHead.Position),
                    "It starts a take-off run on the runway instead of a vertical launch; it is not on the world map yet");
                if (run == null) { return; }
                Check(rwHead.MunitionLaunchBlockedReason(false) == "FFF.Aerocraft.Runway.TakeoffInProgress".Translate() && !rwHead.CanLaunch(out _),
                    "While it rolls, nothing else takes off from this runway head");
                TickFor(150);
                Check(run.phase == TakeoffPhase.Spool && run.rolled == 0f, "It first spools up in place", run.phase.ToString());
                int t = TickUntil(() => run.phase != TakeoffPhase.Spool && run.phase != TakeoffPhase.Roll, 3000);
                Check(run.rolled >= 11f, "It rolls down the runway before lifting off", run.rolled.ToString("0.0") + " cells, " + (150 + t) + " ticks");
                Check(!AerocraftTakeoffRun.RunwayBusy(uavMap, rwHead.Position), "Once airborne the runway is free again");
                t = TickUntil(() => !run.Spawned, 4000);
                Check(!run.Spawned && Find.WorldObjects.Contains(wo) && wo.destinationTile == siteTile, "After climbing out it continues on the world map toward the target",
                    t + " more ticks");
            }
            finally
            {
                foreach (Pawn p in workers) { if (!p.Destroyed) { p.Destroy(); } }
                foreach (AerocraftTakeoffRun r in uavMap.listerThings.AllThings.OfType<AerocraftTakeoffRun>().ToList()) { r.worldObject = null; r.Destroy(); }
                if (wo != null && !wo.Destroyed && Find.WorldObjects.Contains(wo)) { wo.Destroy(); }
                if (site != null && !site.Destroyed) { site.Destroy(); }
                store.HeldContainer.ClearAndDestroyContents();
            }
        }
    }
}

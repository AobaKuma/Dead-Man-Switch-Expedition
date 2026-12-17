using Fortified;
using RimWorld;
using RimWorld.Planet;
using System.Collections.Generic;
using System.Linq;
using Verse;
using Verse.AI;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 飛機牽引車與出擊計畫（-Only aerocraft，拖車 P6）：車被占用時出擊等待並說明原因，空出來後取車、拖上跑道頭、停回停放點，飛機照常起飛。
    /// 沒有車的情況由 AerocraftRunwaySortieStep 涵蓋（徒手推）。
    /// Aircraft tug in a strike sortie: wait while it is in use, then fetch, tow, park and take off.
    /// </summary>
    public static partial class AutoTest
    {
        private static string TugAircraft()
            => string.Join(", ", uavMap.listerThings.AllThings.Where(t => t is Building_Aerocraft || t is Projectile_AerocraftLanding || t is AerocraftTakeoffRun).Select(t => t.ThingID + " at " + t.Position))
               + " | world: " + string.Join(", ", Find.WorldObjects.AllWorldObjects.OfType<WorldObject_Aerocraft>().Select(w => w.ID + " " + w.Airframe?.ThingID + " " + w.Mode));

        private static void AerocraftTugSortie()
        {
            Section("UAV: runway sortie with an aircraft tug");
            ThingDef tugDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Building_AircraftTug"), spotDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Building_AircraftTugSpot");
            Check(tugDef != null && spotDef != null, "The aircraft tug and its parking spot exist");
            if (tugDef == null || spotDef == null) { return; }
            ResearchProjectDef research = DefDatabase<ResearchProjectDef>.GetNamed("DMSE_RunwayUAV");
            Check(tugDef.costList.Count == 1 && tugDef.costList[0].thingDef == ThingDefOf.Steel && tugDef.costList[0].count == 150 && tugDef.researchPrerequisites.Contains(research) && spotDef.researchPrerequisites.Contains(research),
                "It costs 150 steel and is unlocked with the runway UAV");
            CompProperties_Relocatable props = MediumUavDef.GetCompProperties<CompProperties_Relocatable>();
            CompProperties_TowCart cartProps = tugDef.GetCompProperties<CompProperties_TowCart>();
            Check(props.cartUse == TowCartUse.Preferred && cartProps.mount == TowCartMount.Carry && cartProps.draw.carryAtFront && cartProps.loadedSpeedFactor > props.moveSpeedFactor, "The medium UAV prefers the tug, which is faster than pushing",
                cartProps.loadedSpeedFactor + " vs " + props.moveSpeedFactor);
            if (uavMap == null || rwHead == null || !rwHead.Spawned || rwPad == null || !rwPad.Spawned) { Check(false, "The runway head and hangar pad are on the map"); return; }
            // 前面步驟取消任務後，離家近的飛機會立刻返航落地，停在跑道上擋住起飛。
            // Aircraft recalled by earlier steps may have landed on the runway.
            foreach (Thing x in uavMap.listerThings.AllThings.Where(t => t is Building_Aerocraft || t is Projectile_AerocraftLanding).ToList()) { x.Destroy(); }

            Building_Aerocraft plane = (Building_Aerocraft)GenSpawn.Spawn(MakeBuilding(MediumUavDef), rwPad.Position, uavMap, Rot4.South);
            CompAerocraft comp = plane.Aerocraft;
            comp.State.faction = Faction.OfPlayer;
            comp.State.home = uavMap.Parent;
            comp.Tank.Refuel(float.MaxValue);
            MapComponent_RelocationTransit transit = uavMap.GetComponent<MapComponent_RelocationTransit>();
            CompRelocatable reloc = plane.GetComp<CompRelocatable>();
            Building tug = null, spot = null;
            Settlement site = null;
            Thing table = null, mav = null;
            CompStrikeConsole console = null;
            StrikeSortie sortie = null;
            List<Pawn> pawns = new List<Pawn>();
            try
            {
                // 停放點與車各找一塊不在跑道上的空地。
                IntVec3 Free(ThingDef def) => GenRadial.RadialCellsAround(rwPad.Position, 20f, true).FirstOrDefault(c =>
                {
                    CellRect r = GenAdj.OccupiedRect(c, Rot4.East, def.size);
                    return r.InBounds(uavMap) && !r.Overlaps(rwPad.OccupiedRect().ExpandedBy(1)) && !TowCartFinder.ShouldKeepClear(uavMap, r) && r.Cells.All(x => x.Standable(uavMap) && !x.GetThingList(uavMap).Any(t => t.def.category == ThingCategory.Building))
                        && GenConstruct.CanPlaceBlueprintAt_NewTemp(def, c, Rot4.East, uavMap).Accepted;
                });
                spot = (Building)GenSpawn.Spawn(MakeBuilding(spotDef), Free(spotDef), uavMap, Rot4.East);
                tug = (Building)GenSpawn.Spawn(MakeBuilding(tugDef), Free(tugDef), uavMap, Rot4.East);
                Check(!tug.OccupiedRect().Overlaps(spot.OccupiedRect()), "The tug starts away from its parking spot");

                PlanetTile siteTile = TileAtDistance(uavMap.Tile, 1.5f, 3f);
                if (!siteTile.Valid || Find.WorldObjects.MapParentAt(siteTile) != null) { Check(false, "Found an empty tile for the strike target"); return; }
                site = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
                site.Tile = siteTile;
                site.SetFaction(Find.FactionManager.RandomEnemyFaction(allowHidden: false, allowDefeated: false, allowNonHumanlike: false));
                site.Name = "UAV tug sortie target";
                Find.WorldObjects.Add(site);
                mav = GenSpawn.Spawn(ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("DMSE_Missile_Maverick")), rwPad.Position + new IntVec3(-5, 0, 0), uavMap);
                table = GenSpawn.Spawn(MakeBuilding(DefDatabase<ThingDef>.GetNamed("DMSE_StrikePlanningTable")), uavMap.Center + new IntVec3(-6, 0, -6), uavMap, Rot4.North);
                console = table.TryGetComp<CompStrikeConsole>();
                StrikeMission draft = new StrikeMission
                {
                    targetTile = siteTile, targetParent = site, targetedSite = true, state = StrikeMissionState.Planning, createdTick = Find.TickManager.TicksGame, name = "AutoTest tug sortie",
                };
                draft.waves.Add(new StrikeWave());
                StrikeSorties.draft = draft;
                sortie = SortiePlanning.NewSortie(plane, uavMap, draft);
                sortie.loads.Clear();
                sortie.loads.Add(new SortieLoad { slot = 0, round = mav });
                draft.sorties.Add(sortie);
                draft.waves[0].slots.Add(new StrikeSlot { launcher = plane, round = mav });
                StrikeSorties.draft = null;
                Check(console.Commit(draft, out string commitWhy), "The mission is confirmed", commitWhy);

                // 車被別人占用：出擊等待，狀態列說明原因。
                Pawn holder = MakeWorker(tug.Position + new IntVec3(3, 0, 0), WorkTypeDefOf.Hauling);
                pawns.Add(holder);
                holder.drafter.Drafted = true;
                Job hold = JobMaker.MakeJob(JobDefOf.Wait, 99999);
                holder.jobs.StartJob(hold, JobCondition.InterruptForced);
                Check(holder.Reserve(tug, holder.CurJob), "Someone else is using the tug");
                Pawn worker = MakeWorker(rwPad.Position + new IntVec3(4, 0, -4), WorkTypeDefOf.Hauling);
                pawns.Add(worker);
                TickFor(1500);
                string busy = "FFF.TowCart.WaitBusy".Translate();
                Check(reloc.HasOrder && plane.Spawned && !sortie.InGate && sortie.blocked != null && sortie.blocked.Contains(busy), "The sortie waits and says it is waiting for a tow cart", StrikeSorties.StatusLine(sortie));

                holder.DeSpawn();
                bool towed = false;
                int t = TickUntil(() =>
                {
                    RelocationEntry e = transit.EntryFor(plane);
                    if (e?.cart == tug) { towed = true; }
                    return sortie.InGate;
                }, 15000);
                Check(sortie.InGate && towed && rwHead.ParkedAircraft == plane && plane.Rotation == rwHead.Rotation, "Once it is free, the colonist tows the UAV onto the runway head with it", t + " ticks, " + StrikeSorties.StatusLine(sortie));
                t = TickUntil(() => tug.Spawned && !tug.GetComp<CompTowCart>().NeedsReturn, 6000);
                Check(tug.Spawned && tug.Position == spot.Position && tug.Rotation == spot.Rotation, "The tug is parked on its spot", t + " ticks, " + tug.Position + " " + tug.Rotation);
                t = TickUntil(() => sortie.stage != SortieStage.Preparing, 10000);
                Check(sortie.stage != SortieStage.Preparing, "The UAV is armed", t + " ticks, " + StrikeSorties.StatusLine(sortie));
                worker.DeSpawn();
                List<IntVec3> blockers = new List<IntVec3>();
                string Blockers()
                {
                    GateCorridor.Check(uavMap, rwHead.Gate.Origin, rwHead.Gate.OutboundHeading, rwHead.Gate.Corridor, blockers, null, rwHead);
                    return blockers.Count + " cells: " + string.Join(", ", blockers.SelectMany(c => c.GetThingList(uavMap).Select(x => x.def.defName).Concat(new[] { uavMap.roofGrid.Roofed(c) ? "roof" : "", c.GetTerrain(uavMap).defName })).Where(x => x != "").GroupBy(x => x).Select(g => g.Key + " x" + g.Count()))
                        + (blockers.Count > 0 ? " around " + blockers[0] : "") + "; conditions " + string.Join(",", uavMap.gameConditionManager.ActiveConditions.Select(x => x.def.defName));
                }
                Info("Runway before take-off: " + Blockers() + "; own plane " + plane.ThingID + "; all " + TugAircraft());
                t = TickUntil(() => sortie.stage == SortieStage.OnStation || !sortie.Live, 8000);
                Check(sortie.stage == SortieStage.OnStation && !plane.Spawned, "It takes off and reaches its launch point, the tug is not in the way", "runway " + Blockers() + "; " + t + " ticks, " + StrikeSorties.StatusLine(sortie));
            }
            finally
            {
                StrikeSorties.draft = null;
                if (console?.mission != null) { console.CancelMission(null); }
                if (sortie?.craft != null && !sortie.craft.Destroyed) { sortie.craft.Lose(); }
                foreach (Pawn p in pawns) { if (!p.Destroyed) { p.Destroy(); } }
                TickFor(65);
                foreach (Thing x in new[] { mav, table, tug, spot, plane }) { if (x != null && x.Spawned) { x.Destroy(); } }
                if (site != null && !site.Destroyed) { site.Destroy(); }
                List<string> problems = ExclusiveCustody.Problems(out int holders, out int held);
                Check(problems.Count == 0, "No custody problems", holders + " holders, " + held + " held; " + string.Join(" | ", problems));
            }
        }
    }
}

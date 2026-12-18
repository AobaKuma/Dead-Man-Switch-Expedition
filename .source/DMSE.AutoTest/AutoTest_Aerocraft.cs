using Fortified;
using RimWorld;
using RimWorld.Planet;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 固定翼 UAV P0–P2：在地表新建一個玩家據點，放發射軌、控制站與輕型 UAV，跑完出擊、世界飛行、盤旋、改航、失聯、
    /// 低油返航、傘降回收、發射中止與失聯自毀。
    /// Fixed-wing UAV P0–P2 on a new surface player base: sortie, world flight, loiter, retarget, link loss, bingo return,
    /// parachute recovery, aborted launch and link-loss self-destruct.
    /// </summary>
    public static partial class AutoTest
    {
        private static Map uavMap;
        private static Building_AerocraftLauncher uavRail;
        private static Building uavStation;
        private static Thing uavA;
        private static IntVec3 uavRailCell;

        private static ThingDef UavDef => DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_UAV_Light");

        private static void AerocraftSetup()
        {
            Section("UAV: defs and base");
            ThingDef uav = UavDef;
            ThingDef rail = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Building_UAVLauncher");
            ThingDef station = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_UAVGroundStation");
            Check(uav != null && rail != null && station != null, "UAV, launch rail and ground station defs are loaded");
            if (uav == null || rail == null || station == null) { return; }
            AerocraftExtension ext = AerocraftExtension.Of(uav);
            Check(ext != null && uav.HasComp(typeof(CompAerocraft)), "UAV has AerocraftExtension and CompAerocraft");
            Check(ext?.launchProjectile != null && ext.parachuteProjectile?.thingClass == typeof(Projectile_AerocraftLanding),
                "UAV launch and parachute projectiles are set", ext?.launchProjectile?.defName + " / " + ext?.parachuteProjectile?.defName);
            Check(rail.thingClass == typeof(Building_AerocraftLauncher), "Rail uses Building_AerocraftLauncher", rail.thingClass?.Name);
            Check(FFF_FeatureRegistry.IsEnabled(FFF_AerospaceFeatures.Aerocraft), "FFF aerocraft feature is enabled");

            PlanetTile tile = TileFinder.RandomSettlementTileFor(Find.WorldGrid.Surface, Faction.OfPlayer, false, null);
            Settlement home = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
            home.Tile = tile;
            home.SetFaction(Faction.OfPlayer);
            home.Name = "UAV test base";
            Find.WorldObjects.Add(home);
            uavMap = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(100, 1, 100), null);
            Check(uavMap != null, "Surface base map generated", tile.ToString());
            if (uavMap == null) { return; }
            uavMap.fogGrid.ClearAllFog();
            DebugSettings.unlimitedPower = true;

            IntVec3 c = uavMap.Center;
            ClearArea(CellRect.FromLimits(c.x - 8, c.z - 8, c.x + 8, c.z + 22));
            uavRailCell = c;
            uavRail = (Building_AerocraftLauncher)GenSpawn.Spawn(MakeBuilding(rail), c, uavMap, Rot4.North);
            uavStation = (Building)GenSpawn.Spawn(MakeBuilding(station), c + new IntVec3(5, 0, -4), uavMap, Rot4.North);

            uavA = ThingMaker.MakeThing(uav);
            CompAerocraft comp = uavA.TryGetComp<CompAerocraft>();
            Check(comp != null && comp.Tank.Fuel > 0f, "A new UAV starts fuelled", comp?.Tank.Fuel.ToString("0.#"));
            Check(ExclusiveCustody.Transfer(uavA, uavRail, out string why) && uavRail.Airframe == uavA, "UAV loads onto the rail", why);

            CompAirGate gate = uavRail.GetComp<CompAirGate>();
            AcceptanceReport clear = gate.CheckClear(out List<IntVec3> blockers);
            Check(clear.Accepted, "Rail corridor is clear on open ground", clear.Reason + " " + string.Join(",", blockers ?? new List<IntVec3>()));
            List<IntVec3> roofed = new List<IntVec3>();
            for (int dz = 1; dz <= 8; dz++)
            {
                IntVec3 cell = c + new IntVec3(0, 0, dz);
                if (cell.InBounds(uavMap)) { uavMap.roofGrid.SetRoof(cell, RoofDefOf.RoofConstructed); roofed.Add(cell); }
            }
            TickFor(1); // CheckClear caches per tick.
            AcceptanceReport blocked = gate.CheckClear(out List<IntVec3> roofBlockers);
            Check(!blocked.Accepted, "A roof north of the rail blocks the corridor", blocked.Reason + " " + (roofBlockers?.Count ?? 0) + " blockers");
            foreach (IntVec3 cell in roofed) { uavMap.roofGrid.SetRoof(cell, null); }
            Info("Gate origin " + gate.Origin + ", outbound heading " + gate.OutboundHeading.ToString("0"));

            PowerUp(uavStation);
            Check(uavStation.GetComp<CompAerocraftGroundStation>().Online, "Ground station is online");
            Check(AerocraftLink.ChannelsTotal(Faction.OfPlayer) == 2, "Ground station gives 2 channels", AerocraftLink.ChannelsTotal(Faction.OfPlayer).ToString());
        }

        private static void AerocraftFlight()
        {
            Section("UAV: sortie, flight, link, return");
            if (uavMap == null || uavRail == null || uavA == null) { Check(false, "UAV base exists"); return; }
            AerocraftExtension ext = AerocraftExtension.Of(uavA.def);
            CompAerocraft comp = uavA.TryGetComp<CompAerocraft>();
            PlanetTile home = uavMap.Tile;
            PlanetTile target = TileAtDistance(home, 2.5f, 4f);
            PlanetTile near = TileAtDistance(home, 1f, 2f);
            Check(target.Valid && near.Valid, "Found world tiles 1–4 tiles away", target + " / " + near);
            float dist = MissileWorldUtility.SurfaceTilesBetween(MissileWorldUtility.TileCenter(home), MissileWorldUtility.TileCenter(target));
            Info("Target " + target + " at " + dist.ToString("0.00") + " tiles; fuel " + comp.Tank.Fuel.ToString("0.#") + "/" + comp.Tank.Capacity);

            Settlement far = Find.WorldObjects.Settlements.Where(s => s.Tile.Layer == home.Layer && s.Faction != Faction.OfPlayer)
                .OrderByDescending(s => Find.WorldGrid.ApproxDistanceInTiles(home, s.Tile)).FirstOrDefault();
            if (far != null)
            {
                Check(!AerocraftSortie.CanFlyTo(uavA, home, far.Tile, out string farWhy), "A far settlement is out of range", farWhy);
            }

            WorldObject_Aerocraft craft = AerocraftSortie.Launch(uavRail, uavA, target, out string reason);
            Check(craft != null, "Sortie launches", reason);
            if (craft == null) { return; }
            Check(uavA.ParentHolder == craft && uavRail.Airframe == null, "World object holds the airframe; rail is empty", uavA.ParentHolder?.ToString());
            int t = TickUntil(() => craft.Spawned, 3000);
            Check(craft.Spawned, "World object enters the world after the launch projectile leaves", t + " ticks");
            if (!craft.Spawned) { return; }
            Check(AirTrackRegistry.TryGet(out List<WorldObject> reg) && reg.Contains(craft), "Air track registry has the UAV");
            Check(WorldComponent_AirDefenseNetwork.Current?.Tracks.Contains(craft) == true, "Air defense network sees the UAV as a track");
            Check(craft.Mode == AerocraftWorldMode.Transit && !craft.LinkLost, "UAV is in transit with a link", craft.Mode.ToString());
            Check(AerocraftLink.ChannelsUsed(Faction.OfPlayer) == 1, "One channel in use");

            float fuel0 = comp.Tank.Fuel;
            t = TickUntil(() => craft.Mode == AerocraftWorldMode.Loiter, 8000);
            Check(craft.Mode == AerocraftWorldMode.Loiter && craft.Tile == target, "UAV reaches the waypoint and loiters", t + " ticks, tile " + craft.Tile);
            Info("Fuel used in transit: " + (fuel0 - comp.Tank.Fuel).ToString("0.00") + " (expected about " + (dist * ext.fuelPerTile).ToString("0.00") + ")");

            int rev = craft.RouteRevision;
            Check(craft.Retarget(near, out string rtWhy) && craft.RouteRevision == rev + 1 && craft.Mode == AerocraftWorldMode.Transit,
                "Retarget starts a new leg and bumps the route revision", rtWhy);
            TickFor(150);
            craft.LoiterHere();
            t = TickUntil(() => craft.Mode == AerocraftWorldMode.Loiter, 2000);
            Check(craft.Mode == AerocraftWorldMode.Loiter, "Loiter here stops the leg", t + " ticks");

            // 失聯：拆掉控制站。Link loss: remove the station.
            comp.State.linkLoss = AerocraftLinkLossBehavior.Loiter;
            IntVec3 stationCell = uavStation.Position;
            uavStation.Destroy();
            TickFor(130);
            Check(craft.LinkLost, "Removing the only station cuts the link");
            Command move = craft.GetGizmos().OfType<Command>().FirstOrDefault(g => g.defaultLabel == "FFF.Aerocraft.World.MoveTo".Translate());
            Check(move != null && move.Disabled, "Move order is disabled while the link is down");
            TickFor(AerocraftTuningDef.Current.linkLostGraceTicks + 130);
            Check(craft.Mode == AerocraftWorldMode.Loiter && craft.Airborne, "Link-loss behaviour Loiter keeps it circling", craft.Mode.ToString());
            Info(craft.GetInspectString().Replace("\n", " | "));
            uavStation = (Building)GenSpawn.Spawn(MakeBuilding(DefDatabase<ThingDef>.GetNamed("DMSE_UAVGroundStation")), stationCell, uavMap, Rot4.North);
            PowerUp(uavStation);
            TickFor(130);
            Check(!craft.LinkLost, "Rebuilding the station restores the link");

            // 低油返航。Bingo.
            comp.SetFuel(craft.FuelToReturn() + comp.Tank.Capacity * ext.fuelReserveFactor - 0.3f);
            TickFor(300);
            Check(craft.Mode == AerocraftWorldMode.Returning, "Low fuel turns it for home", craft.Mode.ToString());
            Projectile_AerocraftLanding landing = null;
            t = TickUntil(() =>
            {
                landing ??= uavMap.listerThings.AllThings.OfType<Projectile_AerocraftLanding>().FirstOrDefault();
                return craft.Destroyed;
            }, 9000);
            Check(craft.Destroyed, "World object is removed on arrival home", t + " ticks");
            Check(landing != null, "A parachute landing projectile comes in", landing?.def.defName);
            int hpBefore = uavA.HitPoints;
            t = TickUntil(() => uavA.Spawned, 3000);
            Check(uavA.Spawned && uavA.Map == uavMap && !uavA.Destroyed, "Airframe is back on the home map", t + " ticks at " + uavA.PositionHeld);
            if (uavA.Spawned)
            {
                Info("Landed " + uavA.Position.DistanceTo(uavRailCell).ToString("0.0") + " cells from the rail; HP " + hpBefore + " -> " + uavA.HitPoints + "/" + uavA.MaxHitPoints
                    + "; fuel left " + comp.Tank.Fuel.ToString("0.00") + "; sorties " + comp.State.sorties);
            }
            Check(AerocraftLink.ChannelsUsed(Faction.OfPlayer) == 0, "Channel is free after landing");
        }

        private static void AerocraftAbort()
        {
            Section("UAV: aborted launch and self-destruct");
            if (uavMap == null || uavRail == null || uavA == null || !uavA.Spawned) { Check(false, "UAV is back on the map"); return; }
            CompAerocraft compA = uavA.TryGetComp<CompAerocraft>();
            compA.SetFuel(compA.Tank.Capacity);
            uavA.HitPoints = uavA.MaxHitPoints;
            Thing uavB = ThingMaker.MakeThing(UavDef);
            PlanetTile target = TileAtDistance(uavMap.Tile, 1f, 3f);

            Check(ExclusiveCustody.Transfer(uavA, uavRail, out string w1), "UAV A reloads", w1);
            WorldObject_Aerocraft craftA = AerocraftSortie.Launch(uavRail, uavA, target, out string r1);
            Check(craftA != null, "UAV A launches", r1);
            Check(ExclusiveCustody.Transfer(uavB, uavRail, out string w2), "UAV B loads in the same tick", w2);
            WorldObject_Aerocraft craftB = AerocraftSortie.Launch(uavRail, uavB, target, out string r2);
            Check(craftB != null && MapComponent_MissileLaunchQueue.For(uavMap).PendingDepartures == 1, "UAV B's launch is queued", r2);
            uavRail.Destroy();
            TickFor(40);
            Check(uavB.Spawned && !uavB.Destroyed && craftB.Destroyed, "Destroying the rail while B is queued puts B back on the ground", uavB.PositionHeld + " held by " + uavB.ParentHolder);

            if (craftA == null) { return; }
            TickUntil(() => craftA.Spawned, 3000);
            compA.State.linkLoss = AerocraftLinkLossBehavior.SelfDestruct;
            uavStation.Destroy();
            TickFor(130 + AerocraftTuningDef.Current.linkLostGraceTicks + 130);
            Check(craftA.Destroyed && uavA.Destroyed, "Link-loss behaviour Self-destruct destroys the UAV", "craft " + craftA.Destroyed + ", airframe " + uavA.Destroyed);
            List<string> problems = ExclusiveCustody.Problems(out int holders, out int held);
            Check(problems.Count == 0, "No custody problems", holders + " holders, " + held + " held; " + string.Join(" | ", problems));
        }

        /// <summary>P3：機載感測器、命中與擊毀、停火類別，以及（世界上有敵方防空節點時）敵方防空真的會打 UAV。</summary>
        private static void AerocraftCombat()
        {
            Section("UAV: sensor, hits and enemy air defense");
            if (uavMap == null) { Check(false, "UAV base exists"); return; }
            uavStation = (Building)GenSpawn.Spawn(MakeBuilding(DefDatabase<ThingDef>.GetNamed("DMSE_UAVGroundStation")), uavMap.Center + new IntVec3(5, 0, -4), uavMap, Rot4.North);
            PowerUp(uavStation);
            Faction enemy = Find.FactionManager.RandomEnemyFaction(allowHidden: false, allowDefeated: false, allowNonHumanlike: false);
            Check(enemy != null, "Found an enemy faction", enemy?.Name);
            if (enemy == null) { return; }
            PlanetTile home = uavMap.Tile;

            WorldObject_Aerocraft eye = MakeCraft(home, Faction.OfPlayer);
            TickFor(70);
            Check(eye.SensorActive, "Player UAV over its base has a working sensor", eye.LinkLost ? "link lost" : "");
            Check(eye.HoldFireClass?.defName == "Aerocraft", "UAV uses the Aerocraft hold-fire class", eye.HoldFireClass?.defName);
            Check(eye.TicksToArrival > 0, "A loitering UAV has a positive prediction window", eye.TicksToArrival.ToString());

            PlanetTile near = TileAtDistance(home, 1f, 2f);
            WorldObject_Aerocraft bogey = MakeCraft(near, enemy);
            int t = TickUntil(() => bogey.State.detectedByFaction == Faction.OfPlayer, 600);
            Check(bogey.State.detectedByFaction == Faction.OfPlayer, "Player UAV's sensor detects an enemy aircraft 1–2 tiles away", t + " ticks, seen by " + bogey.State.detectedByFaction?.Name);
            Check(bogey.State.FactionSees(Faction.OfPlayer, Find.TickManager.TicksGame - 100), "The sighting is recorded as player intel");

            PlanetTile far = TileAtDistance(home, 6f, 8f);
            bogey.Retarget(far, out _);
            int leg = bogey.TicksToArrival;
            Check(leg > 0 && leg <= AerocraftTuningDef.Current.predictionHorizonCap, "In transit the prediction window is the remaining leg", leg.ToString());
            TickUntil(() => bogey.Mode == AerocraftWorldMode.Loiter, 6000);
            TickFor(60);
            Check(bogey.State.detectedByFaction != Faction.OfPlayer, "Out of sensor range it is no longer detected", bogey.State.detectedByFaction?.Name ?? "nobody");
            eye.Lose();
            bogey.Retarget(near, out _);
            TickUntil(() => bogey.Mode == AerocraftWorldMode.Loiter, 6000);
            TickFor(60);
            Check(bogey.State.detectedByFaction != Faction.OfPlayer, "Without a player UAV in the air nothing detects it", bogey.State.detectedByFaction?.Name ?? "nobody");

            List<AirHitOutcome> outcomes = new List<AirHitOutcome>();
            int lostEvents = 0;
            System.Action<IAerocraft, AirHit, AirHitOutcome> onHit = (a, h, o) => { if (a == bogey) { outcomes.Add(o); } };
            System.Action<IAerocraft> onLost = a => { if (a == bogey) { lostEvents++; } };
            AerocraftEvents.Hit += onHit;
            AerocraftEvents.Lost += onLost;
            Thing bogeyFrame = bogey.Airframe;
            bogey.Notify_Intercepted(Faction.OfPlayer);
            int hpAfterOne = bogeyFrame.HitPoints;
            bogey.Notify_Intercepted(Faction.OfPlayer);
            AerocraftEvents.Hit -= onHit;
            AerocraftEvents.Lost -= onLost;
            Check(outcomes.Count == 2 && outcomes[0] == AirHitOutcome.Damaged && outcomes[1] == AirHitOutcome.Destroyed,
                "Two interceptor hits: damaged, then destroyed", string.Join(",", outcomes) + "; HP after one hit " + hpAfterOne + "/" + bogeyFrame.MaxHitPoints);
            Check(lostEvents == 1 && bogey.Destroyed && bogeyFrame.Destroyed, "Shot-down aircraft raises Lost once and its airframe is gone");

            WorldObject_Aerocraft victim = MakeCraft(home, Faction.OfPlayer);
            int letters = Find.LetterStack.LettersListForReading.Count;
            victim.ApplyHit(new AirHit(enemy, 100000f));
            Check(victim.Destroyed && Find.LetterStack.LettersListForReading.Count == letters + 1, "A player UAV shot down sends a letter");

            EnemyAirDefense(home, enemy);
        }

        /// <summary>V6：敵方防空節點在航程內時，UAV 飛到它上空盤旋，應被偵測、鎖定並攔截。</summary>
        private static void EnemyAirDefense(PlanetTile home, Faction enemy)
        {
            ResearchProjectDef radarNet = DefDatabase<ResearchProjectDef>.GetNamedSilentFail("DMSE_RadarNetwork");
            if (radarNet != null && !radarNet.IsFinished) { Find.ResearchManager.FinishProject(radarNet); }
            WorldComponent_AirDefenseNetwork net = WorldComponent_AirDefenseNetwork.Current;
            net.MarkNodesDirty();
            Vector3 from = MissileWorldUtility.TileCenter(home);
            AirDefenseNode node = net.Nodes.Where(n => n.parent != null && n.faction != null && n.faction.HostileTo(Faction.OfPlayer) && n.parent.Tile.Layer == home.Layer)
                .OrderBy(n => MissileWorldUtility.SurfaceTilesBetween(from, n.Center)).FirstOrDefault();
            float distance = node == null ? -1f : MissileWorldUtility.SurfaceTilesBetween(from, node.Center);
            Info("Nearest hostile air defense node: " + (node == null ? "none" : node.parent.Label + " (" + node.faction.Name + ") at " + distance.ToString("0.0") + " tiles"));
            if (node == null || distance > 15f)
            {
                Info("No hostile node within 15 tiles on this seed; skipped the live air defense check (V6).");
                return;
            }
            WorldObject_Aerocraft scout = MakeCraft(home, Faction.OfPlayer);
            scout.Comp.State.home = null; // 不要低油返航，讓它一直在敵方上空。
            List<AirHitOutcome> outcomes = new List<AirHitOutcome>();
            System.Action<IAerocraft, AirHit, AirHitOutcome> onHit = (a, h, o) => { if (a == scout) { outcomes.Add(o); } };
            AerocraftEvents.Hit += onHit;
            scout.Retarget(node.parent.Tile, out _);
            bool detected = false, locked = false;
            int ticks = TickUntil(() =>
            {
                scout.Comp.SetFuel(scout.Comp.Tank.Capacity);
                if (scout.State.detectedByFaction == node.faction) { detected = true; }
                if (scout.State.lockUntil >= 0) { locked = true; }
                return outcomes.Count > 0 || scout.Destroyed;
            }, 30000);
            AerocraftEvents.Hit -= onHit;
            Check(detected, "Enemy air defense detects the UAV over its site");
            Check(outcomes.Count > 0, "Enemy air defense fires at the UAV and the hit is resolved", ticks + " ticks, locked " + locked + ", outcomes " + string.Join(",", outcomes));
            if (!scout.Destroyed) { scout.Lose(); }
        }

        /// <summary>P4：掛點相容、殖民者掛彈、從空中發射掛點飛彈打站點（V8：射程起點、進場方向、打擊報告）、導引通道。</summary>
        private static void AerocraftStrike()
        {
            Section("UAV: hardpoints and world strike");
            if (uavMap == null) { Check(false, "UAV base exists"); return; }
            ThingDef maverickDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Missile_Maverick");
            ThingDef stingerDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Missile_Stinger");
            ThingDef oniksDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Missile_Oniks");
            AerocraftExtension ext = AerocraftExtension.Of(UavDef);
            Check(MissileSizeClassDefOf.Light.allowsAirLaunch && !MissileSizeClassDefOf.Ballistic.allowsAirLaunch && !MissileSizeClassDefOf.Medium.allowsAirLaunch,
                "Only light (and loitering) missiles allow air launch");
            Check(DefDatabase<MissileBodyDef>.AllDefsListForReading.All(b => b.AirLaunchable == (!b.releasedInFlight && (b.airLaunchable ?? b.sizeClass?.allowsAirLaunch ?? false)))
                && !DefDatabase<MissileBodyDef>.AllDefsListForReading.Any(b => b.releasedInFlight && b.AirLaunchable),
                "Body AirLaunchable follows the body override, then the size class; released-in-flight bodies never");
            Check(ext.missileWorldObjectDef != null && ext.hardpointResearch == null && ext.HardpointsUnlocked, "UAV has a missile world object and its hardpoints need no research",
                ext.missileWorldObjectDef?.defName + " / " + ext.hardpointResearch?.defName);
            if (maverickDef == null || stingerDef == null || oniksDef == null) { Check(false, "Maverick, Stinger and Oniks defs exist"); return; }

            // 掛點相容。Compatibility.
            Thing probe = ThingMaker.MakeThing(UavDef);
            CompAerocraft probeComp = probe.TryGetComp<CompAerocraft>();
            Thing mav = ThingMaker.MakeThing(maverickDef), stinger = ThingMaker.MakeThing(stingerDef), oniks = ThingMaker.MakeThing(oniksDef);
            Check(AerocraftHardpoints.CanMount(probeComp, mav, 0, out string w0), "A Maverick fits a light hardpoint", w0);
            Check(MissileRoleExtension.CanStrike(mav) && !MissileRoleExtension.CanStrike(stinger), "Maverick is a strike missile, Stinger is not");
            Check(!AerocraftHardpoints.CanMount(probeComp, oniks, 0, out string w1), "An Oniks (medium) does not fit", w1);
            Check(AerocraftHardpoints.FirstFreeSlotFor(probeComp, mav) == 0 && !AerocraftHardpoints.CanMount(probeComp, mav, 2, out _), "Two slots, numbered 0 and 1");
            MissileConfig mavConfig = MissileItemExtension.ConfigFor(mav);
            Info("Maverick: range " + mavConfig.Range + ", guidance " + mavConfig.TargetingLabel + ", channel cost " + mavConfig.StrikeChannelCost
                + ", player picks target " + mavConfig.PlayerChoosesTarget + ", mass " + maverickDef.BaseMass + " kg");
            // 掛載組合。Loadouts: defaults fit, apply sets orders, capture and blueprint XML round-trip.
            Check(!ext.loadouts.NullOrEmpty() && ext.loadouts.All(l => l.slots.All(s => AerocraftLoadouts.Fits(ext, s, out _))), "Every default UAV loadout fits its hardpoints");
            Check(ext.hardpoints.All(h => h.graphicData != null && h.GraphicFor(AerocraftDrawContext.Rack) == h.graphicData) && AerocraftHardpoints.SpecFor(ext, 1) == ext.hardpoints[1],
                "Each UAV hardpoint has its own graphicData, also used on the rail; slot 1 is the second entry");
            if (ext.HardpointsUnlocked && !ext.loadouts.NullOrEmpty())
            {
                AerocraftLoadout first = ext.loadouts[0];
                AerocraftLoadouts.Apply(probeComp, first.slots, out int skipped);
                string mavKey = AerocraftHardpoints.GroupKey(mav);
                Check(skipped == 0 && probeComp.State.OrderAt(0)?.kind == AerocraftSlotOrderKind.Missile && probeComp.State.OrderAt(0)?.groupKey == mavKey,
                    "Applying the ground-attack loadout orders a Maverick with the same group key as a real Maverick", probeComp.State.OrderAt(0)?.groupKey + " / " + mavKey);
                AerocraftLoadoutBlueprint bp = AerocraftLoadoutBlueprint.From(probeComp, "autotest");
                string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dmse_autotest_loadout.xml");
                bp.ToXml().Save(tmp);
                AerocraftLoadoutBlueprint back = AerocraftLoadoutBlueprint.FromXml(tmp);
                System.IO.File.Delete(tmp);
                probeComp.State.orders.Clear();
                AerocraftLoadouts.Apply(probeComp, back.ToSlots(), out int skipped2);
                Check(skipped2 == 0 && back.airframeDefName == UavDef.defName && Enumerable.Range(0, ext.HardpointCount).All(i => probeComp.State.OrderAt(i)?.groupKey == mavKey),
                    "A saved loadout reads back from XML and restores the same orders");
                probeComp.State.orders.Clear();
            }
            probe.Destroy(); mav.Destroy(); stinger.Destroy(); oniks.Destroy();

            // 殖民者掛彈。Colonist arms the UAV on a new rail.
            ClearArea(CellRect.FromLimits(uavRailCell.x - 8, uavRailCell.z - 8, uavRailCell.x + 8, uavRailCell.z + 22));
            Building_AerocraftLauncher rail = (Building_AerocraftLauncher)GenSpawn.Spawn(MakeBuilding(DefDatabase<ThingDef>.GetNamed("DMSE_Building_UAVLauncher")), uavRailCell, uavMap, Rot4.North);
            Thing uav = ThingMaker.MakeThing(UavDef);
            CompAerocraft comp = uav.TryGetComp<CompAerocraft>();
            Check(ExclusiveCustody.Transfer(uav, rail, out string w2), "New UAV loads onto a new rail", w2);
            for (int i = 0; i < 3; i++)
            {
                Thing m = GenSpawn.Spawn(ThingMaker.MakeThing(maverickDef), uavRailCell + new IntVec3(-4 + i, 0, -5), uavMap);
                m.SetForbidden(false, false);
            }
            Thing decoyOniks = GenSpawn.Spawn(ThingMaker.MakeThing(oniksDef), uavRailCell + new IntVec3(3, 0, -5), uavMap);
            decoyOniks.SetForbidden(false, false);
            rail.SetArming(true);
            Check(rail.WantsArming && AerocraftHardpoints.AvailableOnMap(uavMap).Count() == 3, "The rail asks for missiles; three air-launchable strike missiles are on the map",
                AerocraftHardpoints.AvailableOnMap(uavMap).Count().ToString());
            // 隨機殖民者可能不會搬運：重抽到會為止。A random colonist may be incapable of hauling: reroll.
            Pawn hauler = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
            for (int i = 0; i < 30 && hauler.WorkTypeIsDisabled(WorkTypeDefOf.Hauling); i++)
            {
                Find.WorldPawns.PassToWorld(hauler, PawnDiscardDecideMode.Discard);
                hauler = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
            }
            GenSpawn.Spawn(hauler, uavRailCell + new IntVec3(2, 0, -2), uavMap);
            hauler.workSettings.EnableAndInitialize();
            foreach (WorkTypeDef wt in DefDatabase<WorkTypeDef>.AllDefsListForReading)
            {
                if (!hauler.WorkTypeIsDisabled(wt)) { hauler.workSettings.SetPriority(wt, wt == WorkTypeDefOf.Hauling ? 1 : 0); }
            }
            bool canHaul = !hauler.WorkTypeIsDisabled(WorkTypeDefOf.Hauling);
            int t = TickUntil(() => AerocraftHardpoints.LoadedCount(comp) >= 2, 8000);
            Check(AerocraftHardpoints.LoadedCount(comp) == 2, "A colonist loads both hardpoints", t + " ticks, can haul " + canHaul + ", job " + hauler.CurJobDef?.defName);
            Check(!rail.WantsArming && decoyOniks.Spawned && uavMap.listerThings.ThingsOfDef(maverickDef).Count == 1,
                "Full hardpoints stop arming; the Oniks and the third Maverick stay on the ground");
            Check(comp.Stores.Count == 2 && comp.State.hardpoints.All(h => h.store != null && comp.Stores.Contains(h.store)), "Hardpoint missiles are held by the airframe");
            hauler.Destroy();
            if (AerocraftHardpoints.LoadedCount(comp) < 2)
            {
                foreach (Thing m in AerocraftHardpoints.AvailableOnMap(uavMap).ToList())
                {
                    int slot = AerocraftHardpoints.FirstFreeSlotFor(comp, m);
                    if (slot >= 0) { AerocraftHardpoints.Mount(comp, m, slot, out _); }
                }
            }

            // 世界打擊：在附近放一個敵方據點，UAV 在母基地上空發射。World strike at a test enemy site.
            Faction enemy = Find.FactionManager.RandomEnemyFaction(allowHidden: false, allowDefeated: false, allowNonHumanlike: false);
            PlanetTile home = uavMap.Tile;
            PlanetTile siteTile = TileAtDistance(home, 2.5f, 4f);
            Settlement site = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
            site.Tile = siteTile;
            site.SetFaction(enemy);
            site.Name = "UAV strike target";
            Find.WorldObjects.Add(site);
            WorldObject_Aerocraft craft = (WorldObject_Aerocraft)WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("FFF_Aerocraft"));
            craft.Setup(home, Faction.OfPlayer);
            comp.State.faction = Faction.OfPlayer;
            comp.State.home = uavMap.Parent;
            Check(ExclusiveCustody.Transfer(uav, craft, out string w3), "Armed UAV goes into a world object", w3);
            Find.WorldObjects.Add(craft);
            // ClearArea 拆掉了控制站：重建並通電。ClearArea removed the ground station: rebuild it.
            if (uavStation == null || !uavStation.Spawned)
            {
                uavStation = (Building)GenSpawn.Spawn(MakeBuilding(DefDatabase<ThingDef>.GetNamed("DMSE_UAVGroundStation")), uavMap.Center + new IntVec3(5, 0, -4), uavMap, Rot4.North);
                PowerUp(uavStation);
            }
            TickFor(130);
            Check(!craft.LinkLost, "The armed UAV has a data link");
            Thing store = AerocraftHardpoints.Loaded(comp).First().store;
            Check(!craft.CanFireAt(store, home, out string ownWhy), "Cannot fire at our own base", ownWhy);
            Settlement farSite = Find.WorldObjects.Settlements.Where(s => s.Tile.Layer == home.Layer && s.Faction != Faction.OfPlayer)
                .OrderByDescending(s => Find.WorldGrid.ApproxDistanceInTiles(home, s.Tile)).FirstOrDefault();
            if (farSite != null) { Check(!craft.CanFireAt(store, farSite.Tile, out string farWhy), "A far settlement is out of missile range", farWhy); }
            Command fire = craft.GetGizmos().OfType<Command>().FirstOrDefault(g => g.defaultLabel == "FFF.Aerocraft.Strike.Fire".Translate());
            Check(fire != null && !fire.Disabled, "Fire missile order is available");

            Vector3 from = craft.PositionAt(0);
            float expected = MissileMapEntryUtility.EntryHeading(siteTile.Layer, from, MissileWorldUtility.TileCenter(siteTile));
            WorldObject_OutgoingMissile missile = craft.FireStore(store, new GlobalTargetInfo(site), out string fireWhy);
            Check(missile != null && missile.Spawned, "Missile leaves the hardpoint as a world track", fireWhy);
            if (missile == null) { return; }
            Check(store.Destroyed && AerocraftHardpoints.LoadedCount(comp) == 1 && comp.Stores.Count == 1, "One hardpoint is empty after firing");
            float? heading = missile.ArrivalHeading;
            Check(heading != null && Mathf.Abs(Mathf.DeltaAngle(heading.Value, expected)) < 1f, "Missile arrives from the UAV's direction",
                (heading?.ToString("0.0") ?? "none") + " vs " + expected.ToString("0.0"));
            float startGap = TilesApart(missile.PositionAt(0), from);
            Check(startGap < 0.05f, "Missile starts at the UAV's position", startGap.ToString("0.000") + " tiles");
            StrikeReport report = WorldComponent_StrikeReports.Current.ReportFor(missile.strikeMissionId);
            Check(report != null && report.originLabel == craft.Label && report.closed, "Strike report names the UAV as the launcher", report?.originLabel + " / " + report?.Label);
            Check(missile.GetInspectString().Contains(craft.Label), "Missile inspect string names the UAV");

            Thing second = AerocraftHardpoints.Loaded(comp).First().store;
            bool guided = MissileItemExtension.ConfigFor(second).StrikeChannelCost > 0;
            if (guided)
            {
                Check(!craft.CanFireStore(second, out string chWhy), "A second guided missile waits for the guidance channel", chWhy);
                TickFor(AirDefenseTuningDef.Current.strikeGuidanceTicks + 1);
            }
            Check(craft.CanFireStore(second, out string secondWhy), "Second missile can fire" + (guided ? " once the channel frees" : ""), secondWhy);

            int letters = Find.LetterStack.LettersListForReading.Count;
            t = TickUntil(() => missile.Destroyed, 6000);
            Map target = site.Map;
            Check(missile.Destroyed, "Missile reaches the target", t + " ticks; target map " + (target != null ? "generated" : "none") + ", intercept attempts " + missile.State.interceptAttempts);
            if (target != null)
            {
                Thing incoming = target.listerThings.AllThings.FirstOrDefault(x => x is Projectile_MissileIncoming);
                Info("Incoming on target map: " + (incoming == null ? "none (already hit or intercepted)" : incoming.def.defName + " at " + incoming.Position));
            }
            TickUntil(() => WorldComponent_StrikeReports.Current.ReportFor(report.missionId) == null, 6000);
            Check(WorldComponent_StrikeReports.Current.ReportFor(report.missionId) == null && Find.LetterStack.LettersListForReading.Count > letters,
                "Strike report letter is sent");
            craft.Lose();
            List<string> problems = ExclusiveCustody.Problems(out int holders, out int held);
            Check(problems.Count == 0, "No custody problems", holders + " holders, " + held + " held; " + string.Join(" | ", problems));
            if (target != null) { Current.Game.DeinitAndRemoveMap(target, false); }
        }

        private static void AerocraftAirToAir()
        {
            Section("UAV: air-to-air");
            if (uavMap == null) { Check(false, "UAV base exists"); return; }
            ThingDef stingerDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Missile_Stinger");
            ThingDef sparrowDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Missile_Sparrow");
            ThingDef maverickDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Missile_Maverick");
            if (stingerDef == null || sparrowDef == null || maverickDef == null) { Check(false, "Stinger, Sparrow and Maverick defs exist"); return; }
            Thing stingerProbe = ThingMaker.MakeThing(stingerDef), sparrowProbe = ThingMaker.MakeThing(sparrowDef), mavProbe = ThingMaker.MakeThing(maverickDef);
            Check(WorldObject_Aerocraft.CanAirToAir(stingerProbe) && WorldObject_Aerocraft.CanAirToAir(sparrowProbe), "Stinger and Sparrow can be fired air-to-air");
            Check(!WorldObject_Aerocraft.CanAirToAir(mavProbe), "A Maverick (strike only) cannot");
            AirToAirEnvelope env = MissileItemExtension.ConfigFor(stingerProbe).AirToAirEnvelope;
            Info("Stinger envelope: +" + env.climbAbove + " / -" + env.lookDown + ", floor " + env.minAltitude
                + "; air-to-air range " + WorldObject_Aerocraft.AirToAirRange(MissileItemExtension.ConfigFor(stingerProbe)).ToString("0.#") + " tiles");
            Check(env.MinFor(1000f) == Mathf.Max(env.minAltitude, 1000f - env.lookDown) && env.MaxFor(1000f) == 1000f + env.climbAbove, "Envelope is measured from the launch altitude");
            sparrowProbe.Destroy(); mavProbe.Destroy();

            PlanetTile home = uavMap.Tile;
            WorldObject_Aerocraft craft = MakeCraft(home, Faction.OfPlayer);
            CompAerocraft comp = craft.Airframe.TryGetComp<CompAerocraft>();
            Thing store = AerocraftHardpoints.Mount(comp, stingerProbe, 0, out string mw);
            Check(store != null, "A Stinger mounts on a hardpoint", mw);
            if (store == null) { craft.Lose(); return; }
            Thing second = ThingMaker.MakeThing(stingerDef);
            AerocraftHardpoints.Mount(comp, second, 1, out _);
            if (uavStation == null || !uavStation.Spawned)
            {
                uavStation = (Building)GenSpawn.Spawn(MakeBuilding(DefDatabase<ThingDef>.GetNamed("DMSE_UAVGroundStation")), uavMap.Center + new IntVec3(5, 0, -4), uavMap, Rot4.North);
                PowerUp(uavStation);
            }
            TickFor(130);
            Check(!craft.LinkLost, "The air-to-air UAV has a data link");
            Command a2a = craft.GetGizmos().OfType<Command>().FirstOrDefault(g => g.defaultLabel == "FFF.Aerocraft.AirToAir.Label".Translate());
            Check(a2a != null, "Air-to-air order is shown with interceptors on the hardpoints");

            // 敵方導彈從 5–7 格外飛向母基地。Enemy missile inbound to the home base.
            Faction enemy = Find.FactionManager.RandomEnemyFaction(allowHidden: false, allowDefeated: false, allowNonHumanlike: false);
            PlanetTile source = TileAtDistance(home, 5f, 7f);
            Check(source.Valid, "Found a launch tile 5-7 tiles away");
            if (!source.Valid) { craft.Lose(); return; }
            MissileConfig inboundConfig = MissileItemExtension.ConfigFor(ThingMaker.MakeThing(maverickDef));
            WorldObject_IncomingMissile inbound = IncomingMissileUtility.Launch(source, home, inboundConfig, enemy, target: uavMap.Parent);
            WorldComponent_AirDefenseNetwork net = WorldComponent_AirDefenseNetwork.Current;
            IAirDefenseTrack track = net.TrackOf(inbound);
            Check(track != null, "The enemy missile is a world track");
            if (track == null) { craft.Lose(); return; }
            track.State.detectedByFaction = null;
            Check(!craft.IsAirTarget(track, out string undetected), "An undetected track cannot be attacked", undetected);
            track.State.detectedByFaction = Faction.OfPlayer;
            Check(craft.IsAirTarget(track, out string why0), "A detected enemy missile is an air target", why0);
            Check(craft.KnownAirTargets().Contains(track) && a2a != null && !((Command)craft.GetGizmos().OfType<Command>().First(g => g.defaultLabel == "FFF.Aerocraft.AirToAir.Label".Translate())).Disabled,
                "The order is enabled once an enemy track is known");

            WorldObject_IncomingMissile own = IncomingMissileUtility.Launch(home, source, inboundConfig, Faction.OfPlayer);
            IAirDefenseTrack ownTrack = net.TrackOf(own);
            string ownWhy = "no track";
            Check(ownTrack != null && !craft.IsAirTarget(ownTrack, out ownWhy), "Our own missile cannot be attacked", ownWhy);
            own?.Destroy();

            AirToAirSolution sol = craft.SolveAirToAir(store, track);
            Info("Solution: ok " + sol.ok + ", reason " + sol.reason + ", meets in " + sol.ticks + " ticks, chance " + sol.chance.ToStringPercent()
                + ", band " + sol.minAltitude.ToString("0") + "-" + sol.maxAltitude.ToString("0") + " m, UAV at " + craft.AltitudeAt(0).ToString("0")
                + " m, target at " + track.AltitudeAt(sol.ticks).ToString("0") + " m, eta " + track.TicksToArrival);
            Check(sol.ok && sol.chance > 0f && sol.ticks < track.TicksToArrival, "A Stinger solves a meeting point before the missile arrives", sol.reason);
            if (!sol.ok) { inbound.Destroy(); craft.Lose(); return; }

            int attempts = track.State.interceptAttempts;
            WorldObject_Interceptor shot = craft.FireAirToAir(store, track, out string fireWhy);
            Check(shot != null && shot.Spawned && shot.launchAerocraft == craft && shot.launchNode == null && !shot.usesChannel,
                "The interceptor leaves the UAV and takes no site channel", fireWhy);
            if (shot == null) { inbound.Destroy(); craft.Lose(); return; }
            Check(store.Destroyed && AerocraftHardpoints.LoadedCount(comp) == 1 && comp.Stores.Count == 1, "One hardpoint is empty after firing");
            float shotGap = TilesApart(shot.start, craft.PositionAt(0));
            Check(shotGap < 0.05f && shot.Faction == Faction.OfPlayer, "The interceptor starts at the UAV and belongs to the player",
                shotGap.ToString("0.000") + " tiles, " + shot.Faction?.Name);
            Check(track.State.interceptAttempts == attempts + 1, "The track counts the intercept attempt");
            int t = TickUntil(() => shot.Destroyed, sol.ticks + 600);
            bool killed = inbound.Destroyed;
            Check(shot.Destroyed, "The air-to-air interceptor resolves", t + " ticks; " + (killed ? "hit, missile destroyed" : "missed, missile still flying"));
            if (!inbound.Destroyed) { inbound.Destroy(); }
            Check(!craft.Destroyed && craft.Airborne, "The UAV is still airborne");
            craft.Lose();
            List<string> problems = ExclusiveCustody.Problems(out int holders, out int held);
            Check(problems.Count == 0, "No custody problems", holders + " holders, " + held + " held; " + string.Join(" | ", problems));
        }

        private static void AerocraftSiteAttack()
        {
            Section("UAV: site attack");
            if (uavMap == null) { Check(false, "UAV base exists"); return; }
            ThingDef maverickDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Missile_Maverick");
            ThingDef flyBy = DefDatabase<ThingDef>.GetNamedSilentFail("DMS_AirRaidFlyBy");
            ThingDef bullet = DefDatabase<ThingDef>.GetNamedSilentFail("Bullet_CASAC");
            if (maverickDef == null) { Check(false, "Maverick def exists"); return; }
            Info("Fly-by " + (flyBy?.defName ?? "none") + ", pod bullet " + (bullet?.defName ?? "none"));

            // 測試用砲莢：DMSE 的輕型 UAV 不裝砲莢，暫時開放第二個掛點。Test-only pod on the light UAV.
            AerocraftExtension ext = AerocraftExtension.Of(UavDef);
            AerocraftHardpointSpec spec = AerocraftHardpoints.SpecFor(ext, 1); // 砲莢裝在第 1 號掛點。The pod goes on slot 1.
            bool podsBefore = spec.acceptsPods;
            spec.acceptsPods = true;
            AerocraftWeaponPodDef pod = new AerocraftWeaponPodDef
            {
                defName = "DMSE_AutoTest_Pod", label = "test gun pod", projectileDef = bullet, flyByThingDef = flyBy, passes = 2,
                burstCount = 4, burstInterval = 6, spreadRadius = 3f,
            };
            Faction enemy = Find.FactionManager.RandomEnemyFaction(allowHidden: false, allowDefeated: false, allowNonHumanlike: false);
            PlanetTile home = uavMap.Tile;
            PlanetTile siteTile = TileAtDistance(home, 1.5f, 3f);
            Settlement site = null;
            WorldObject_Aerocraft craft = null;
            try
            {
                Check(siteTile.Valid && Find.WorldObjects.MapParentAt(siteTile) == null, "Found an empty tile 1.5-3 tiles away for the test site");
                if (!siteTile.Valid || Find.WorldObjects.MapParentAt(siteTile) != null) { return; }
                site = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
                site.Tile = siteTile;
                site.SetFaction(enemy);
                site.Name = "UAV site attack target";
                Find.WorldObjects.Add(site);

                craft = MakeCraft(home, Faction.OfPlayer);
                CompAerocraft comp = craft.Airframe.TryGetComp<CompAerocraft>();
                Check(craft.Mode == AerocraftWorldMode.Loiter && !craft.HasSiteWeapons, "An unarmed UAV has no site weapons");
                Thing mav = AerocraftHardpoints.Mount(comp, ThingMaker.MakeThing(maverickDef), 0, out string m0);
                Check(mav != null, "A Maverick mounts on hardpoint 0", m0);
                bool podOk = bullet != null && flyBy != null && AerocraftHardpoints.MountPod(comp, pod, 1, out string m1);
                Check(podOk || bullet == null || flyBy == null, "A gun pod mounts on hardpoint 1");
                Check(AerocraftHardpoints.CanMount(comp, ThingMaker.MakeThing(maverickDef), 1, out string taken) == false, "A missile cannot go onto the pod's hardpoint", taken);
                if (uavStation == null || !uavStation.Spawned)
                {
                    uavStation = (Building)GenSpawn.Spawn(MakeBuilding(DefDatabase<ThingDef>.GetNamed("DMSE_UAVGroundStation")), uavMap.Center + new IntVec3(5, 0, -4), uavMap, Rot4.North);
                    PowerUp(uavStation);
                }
                TickFor(130);
                Check(!craft.LinkLost, "The site-attack UAV has a data link");
                Check(!craft.CanAttackSite(home, out _, out string ownWhy), "Cannot attack our own base", ownWhy);
                Check(craft.GetGizmos().OfType<Command>().Any(g => g.defaultLabel == "FFF.Aerocraft.Site.Attack".Translate() && !g.Disabled), "Attack site order is available");

                Vector3 from = craft.PositionAt(0);
                float expected = MissileMapEntryUtility.EntryHeading(siteTile.Layer, from, MissileWorldUtility.TileCenter(siteTile));
                Check(craft.AttackSite(siteTile, out string attackWhy) && craft.Mode == AerocraftWorldMode.Striking && craft.Site == site,
                    "The UAV heads for the site", attackWhy);
                int t = TickUntil(() => craft.Destroyed || craft.OverSite, 6000);
                Map map = site.Map;
                Check(craft.OverSite && map != null, "The UAV arrives over the site and the site map opens", t + " ticks, mode " + craft.Mode);
                if (!craft.OverSite || map == null) { return; }
                Check(GameComponent_StrikeMapTimers.Observing(map), "The site map is kept (strike map timer)");
                Check(Mathf.Abs(Mathf.DeltaAngle(craft.SiteHeading, expected)) < 1f, "The approach heading is the flight direction",
                    craft.SiteHeading.ToString("0.0") + " vs " + expected.ToString("0.0"));
                Check(craft.Tile == siteTile && craft.TicksToArrival > 0, "Over the site, the UAV is still a world track on the site tile");
                List<string> labels = craft.GetGizmos().OfType<Command>().Select(g => g.defaultLabel).ToList();
                Check(labels.Contains(mav.LabelCapNoCount + " ×1"), "Each kind of missile has its own order", string.Join(" / ", labels));
                Check(!podOk || labels.Contains("FFF.Aerocraft.Pod.Strafe".Translate(pod.LabelCap, 2)), "Each kind of pod has its own order");
                AerocraftWeaponPodDef other = new AerocraftWeaponPodDef { defName = "DMSE_AutoTest_Pod2", label = "other pod", projectileDef = bullet, flyByThingDef = flyBy };
                Check(!craft.CanStrafe(out string otherWhy, other) && (!podOk || craft.CanStrafe(out _, pod)), "A pod that is not mounted cannot strafe", otherWhy);
                Check(labels.Contains("FFF.Aerocraft.Site.Leave".Translate())
                    && labels.Contains("FFF.Aerocraft.Site.FreeAttack".Translate()), "Free attack and leave orders are shown");

                // 掛點飛彈射入地圖。Hardpoint missile into the site map.
                Thing incoming = craft.FireIntoSite(mav, map.Center, out string fireWhy);
                Check(incoming != null && incoming.Spawned && incoming.Map == map, "A hardpoint missile enters the site map", fireWhy);
                if (incoming is Projectile_MissileIncoming pm)
                {
                    Check(pm.WorldPhaseDone && pm.Attacker == Faction.OfPlayer && pm.StrikeMissionId >= 0, "It is an ordinary incoming missile from the player with a strike report",
                        "mission " + pm.StrikeMissionId);
                    Check(Mathf.Abs(Mathf.DeltaAngle(pm.EntryHeading, craft.SiteHeading)) < 1f, "It enters from the approach edge",
                        pm.EntryHeading.ToString("0.0") + " vs " + craft.SiteHeading.ToString("0.0"));
                }
                Check(mav.Destroyed && AerocraftHardpoints.LoadedCount(comp) == 0 && comp.Stores.Count == 0, "The hardpoint is empty after firing");
                t = TickUntil(() => incoming == null || incoming.Destroyed, 3000);
                Check(incoming == null || incoming.Destroyed, "The missile lands or is intercepted", t + " ticks");

                // 掃射。Strafing run.
                if (podOk)
                {
                    Check(craft.CanStrafe(out string strafeWhy), "A strafing run can be ordered", strafeWhy);
                    float before = AirDefenseHooks.WorldStat(AirDefenseStat.HitChance, 0.5f, enemy, site, craft);
                    AirSupportData_SpawnFlyBy pass = craft.Strafe(map.Center, out string passWhy);
                    Check(pass != null && comp.State.hardpoints.Find(h => h.pod != null).podPasses == 1, "The run is scheduled and uses one pass of ammo", passWhy);
                    float after = AirDefenseHooks.WorldStat(AirDefenseStat.HitChance, 0.5f, enemy, site, craft);
                    Check(craft.Exposed && after > before, "After a run the site hits the UAV more easily", before.ToString("0.00") + " -> " + after.ToString("0.00"));
                    Check(!craft.CanStrafe(out string cd), "The next run waits for the turn-around", cd);
                    FlyByThing plane = null;
                    t = TickUntil(() => (plane = map.listerThings.AllThings.OfType<FlyByThing>().FirstOrDefault()) != null, 1200);
                    Check(plane != null, "The fly-by appears on the site map", t + " ticks");
                    if (plane != null)
                    {
                        float planeHeading = MissileMapEntryUtility.HeadingOf(plane.vector);
                        Check(Mathf.Abs(Mathf.DeltaAngle(planeHeading, craft.SiteHeading + 180f)) < 5f, "The fly-by flies in along the approach heading",
                            planeHeading.ToString("0.0") + " vs " + ((craft.SiteHeading + 180f) % 360f).ToString("0.0"));
                    }
                    int shots = 0;
                    TickUntil(() =>
                    {
                        shots = Mathf.Max(shots, map.listerThings.AllThings.Count(x => x.def == bullet));
                        return plane == null || plane.Destroyed;
                    }, 1500);
                    Check(shots > 0, "The pass fires on the map", shots + " bullets seen at once");
                    // 重新進場中下令：排隊，之後自動進場。Orders during the turn-around are queued.
                    AerocraftHardpoint gun = comp.State.hardpoints.Find(h => h.pod != null);
                    TickUntil(() => craft.CanStrafe(out _), 900);
                    gun.podPasses = 3;
                    Check(craft.OrderStrafe(map.Center, out string first) && gun.podPasses == 2, "A second run after the turn-around", first);
                    Check(craft.OrderStrafe(map.Center, out string q1) && gun.podPasses == 2, "A run ordered during the turn-around is queued", q1);
                    Check(craft.OrderStrafe(map.Center, out _) && !craft.OrderStrafe(map.Center, out _), "But not more runs than there is ammo for");
                    Check(craft.GetGizmos().OfType<Command>().Any(g => g.defaultLabel == "FFF.Aerocraft.Site.Attack".Translate() && !g.Disabled), "Over a site, another site can still be attacked");
                    t = TickUntil(() => gun.podPasses == 0, 1500);
                    Check(gun.podPasses == 0, "The queued runs fly on their own", t + " ticks");

                    // 自由攻擊：只有砲莢也會自己掃射敵人。Free attack strafes with pods alone.
                    Pawn foe = PawnGenerator.GeneratePawn(enemy.def.basicMemberKind ?? PawnKindDefOf.Villager, enemy);
                    GenSpawn.Spawn(foe, CellFinder.RandomClosewalkCellNear(map.Center, map, 20, c => !c.Roofed(map)), map);
                    gun.podPasses = 1;
                    craft.GetGizmos().OfType<Command_Toggle>().First(g => g.defaultLabel == "FFF.Aerocraft.Site.FreeAttack".Translate()).toggleAction();
                    t = TickUntil(() => gun.podPasses == 0, 2000);
                    Check(gun.podPasses == 0, "Free attack strafes enemies with the pod", t + " ticks, over site " + craft.OverSite);
                    Check(map.listerThings.AllThings.OfType<Projectile>().All(x => !(x.Launcher is Pawn)), "The shots come from the aircraft, not from generated pawns");
                    Check(craft.OverSite, "The UAV stays over the site while the last run is still flying");
                }
                else { Info("No fly-by or bullet def: strafing checks skipped."); }

                t = TickUntil(() => !craft.OverSite, AerocraftTuningDef.Current.passCooldownTicks + 600);
                Check(!craft.OverSite && craft.Site == null && craft.Mode == AerocraftWorldMode.Returning, "Out of weapons, the UAV leaves the site and heads home",
                    t + " ticks, mode " + craft.Mode);
                Check(GameComponent_StrikeMapTimers.Observing(map), "The site map stays open after the UAV leaves");

                // 遠程打垮聚落：地圖上沒有殖民者也不報錯。Remote defeat with no colonist on the map logs no error.
                foreach (Pawn p in map.mapPawns.SpawnedPawnsInFaction(enemy).ToList()) { p.Destroy(); }
                SettlementDefeatUtility.CheckDefeated(site);
                List<string> bad = Log.Messages.Where(x => x.text.Contains("CaravanAssaultSuccessful") || x.text.Contains("random element from empty")).Select(x => x.text).ToList();
                Check(site.Destroyed && map.mapPawns.FreeColonistsCount == 0 && bad.Count == 0, "Defeating a settlement remotely logs no error", string.Join(" | ", bad));
                if (Find.Maps.Contains(map)) { Current.Game.DeinitAndRemoveMap(map, false); }
                foreach (DestroyedSettlement d in Find.WorldObjects.AllWorldObjects.OfType<DestroyedSettlement>().Where(d => d.Tile == siteTile).ToList()) { d.Destroy(); }
            }
            finally
            {
                spec.acceptsPods = podsBefore;
                if (craft != null && !craft.Destroyed) { craft.Lose(); }
                List<string> problems = ExclusiveCustody.Problems(out int holders, out int held);
                Check(problems.Count == 0, "No custody problems", holders + " holders, " + held + " held; " + string.Join(" | ", problems));
                if (site != null)
                {
                    if (!site.Destroyed && site.Map != null) { Current.Game.DeinitAndRemoveMap(site.Map, false); }
                    if (!site.Destroyed) { site.Destroy(); }
                }
            }
        }

        private static void AerocraftRecoveryNet()
        {
            Section("UAV: recovery net");
            ThingDef netDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Building_UAVRecoveryNet");
            if (uavMap == null || netDef == null) { Check(false, "UAV base and recovery net def exist"); return; }
            AerocraftExtension ext = AerocraftExtension.Of(UavDef);
            Check(ext.landingProjectile?.thingClass == typeof(Projectile_AerocraftLanding), "The light UAV has a net landing projectile", ext.landingProjectile?.defName);

            IntVec3 netCell = new IntVec3(Mathf.Max(8, uavMap.Center.x - 30), 0, Mathf.Max(4, uavMap.Center.z - 45));
            ClearArea(new CellRect(netCell.x - 4, netCell.z - 2, 9, 26));
            Building_AerocraftRecovery net = (Building_AerocraftRecovery)GenSpawn.Spawn(MakeBuilding(netDef), netCell, uavMap, Rot4.North);
            WorldObject_Aerocraft craft = null, second = null;
            Thing frame = null;
            try
            {
                Check(net.Gate != null && net.Gate.Kind == AirGateKind.Recover, "The net is a recovery gate");
                foreach (Rot4 rot in new[] { Rot4.North, Rot4.East, Rot4.South, Rot4.West })
                {
                    Texture tex = net.Graphic.MatAt(rot)?.mainTexture;
                    Vector2 size = rot.IsHorizontal ? net.Graphic.drawSize.Rotated() : net.Graphic.drawSize;
                    Check(tex != null && tex != BaseContent.BadTex && Mathf.Abs((float)tex.width / tex.height / (size.x / size.y) - 1f) < 0.02f,
                        "The net texture loads undistorted facing " + rot.ToStringHuman(), tex == null ? "null" : tex.name + " " + tex.width + "x" + tex.height);
                }
                Check(Mathf.Abs(Mathf.DeltaAngle(net.ApproachFrom, 0f)) < 0.5f, "A north-facing net is approached from the north", net.ApproachFrom.ToString("0"));
                Check(net.CanRecover(ThingMaker.MakeThing(UavDef), out string clearWhy), "A clear net can recover the UAV", clearWhy);

                IntVec3 laneCell = netCell + new IntVec3(0, 0, 3);
                uavMap.roofGrid.SetRoof(laneCell, RoofDefOf.RoofConstructed);
                TickFor(1); // 閘門的淨空檢查每 tick 快取一次。The gate caches its clear check per tick.
                Check(!net.CanRecover(null, out string roofWhy), "A roof over the approach lane blocks the net", roofWhy);
                uavMap.roofGrid.SetRoof(laneCell, null);
                TickFor(1);
                Check(net.CanRecover(null, out _), "Clearing the roof frees the net again");

                craft = MakeCraft(uavMap.Tile, Faction.OfPlayer);
                frame = craft.Airframe;
                Check(craft.TryLandHome(), "A UAV over its home lands");
                Projectile_AerocraftLanding landing = uavMap.listerThings.AllThings.OfType<Projectile_AerocraftLanding>().FirstOrDefault(l => l.Airframe == frame);
                Check(landing != null && landing.recovery == net && landing.def == ext.landingProjectile && !landing.parachute,
                    "It flies in with the net landing projectile toward the net", landing?.def.defName + " -> " + landing?.recovery);
                Check(landing != null && landing.HasEntryHeading && Mathf.Abs(Mathf.DeltaAngle(landing.EntryHeading, net.ApproachFrom)) < 0.5f,
                    "It enters from the net's approach side", landing?.EntryHeading.ToString("0.0"));
                Check(net.Reserved && !net.CanRecover(null, out _), "The net is reserved while it comes in");

                second = MakeCraft(uavMap.Tile, Faction.OfPlayer);
                Check(Building_AerocraftRecovery.FindFor(uavMap, second.Airframe, Faction.OfPlayer, null) == null, "A second UAV finds no free net");
                Thing secondFrame = second.Airframe;
                Check(second.TryLandHome(), "The second UAV lands too");
                Projectile_AerocraftLanding chute = uavMap.listerThings.AllThings.OfType<Projectile_AerocraftLanding>().FirstOrDefault(l => l.Airframe == secondFrame);
                Check(chute != null && chute.parachute && chute.recovery == null, "It comes down by parachute instead", chute?.def.defName);

                int t = TickUntil(() => frame.ParentHolder == net, 3000);
                Check(net.Airframe == frame && frame.ParentHolder == net, "The net catches the UAV", t + " ticks");
                Check(!net.Reserved && !net.CanRecover(null, out _), "A full net takes no more UAVs");
                t = TickUntil(() => secondFrame.Spawned, 3000);
                Check(secondFrame.Spawned, "The parachuted UAV is on the ground", t + " ticks");
                if (secondFrame.Spawned) { secondFrame.Destroy(); }
            }
            finally
            {
                if (craft != null && !craft.Destroyed) { craft.Lose(); }
                if (second != null && !second.Destroyed) { second.Lose(); }
                if (!net.Destroyed)
                {
                    net.GetDirectlyHeldThings().ClearAndDestroyContents();
                    net.Destroy();
                }
                if (frame != null && !frame.Destroyed) { frame.Destroy(); }
                List<string> problems = ExclusiveCustody.Problems(out int holders, out int held);
                Check(problems.Count == 0, "No custody problems", holders + " holders, " + held + " held; " + string.Join(" | ", problems));
            }
        }

        private static void AerocraftCrash()
        {
            Section("UAV: shot down over a site");
            if (uavMap == null) { Check(false, "UAV base exists"); return; }
            ThingDef maverickDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Missile_Maverick");
            if (maverickDef == null) { Check(false, "Maverick def exists"); return; }
            Faction enemy = Find.FactionManager.RandomEnemyFaction(allowHidden: false, allowDefeated: false, allowNonHumanlike: false);
            AerocraftTuningDef tuning = AerocraftTuningDef.Current;
            float cookOffBefore = tuning.crashCookOffChance;
            tuning.crashCookOffChance = 1f;
            PlanetTile siteTile = TileAtDistance(uavMap.Tile, 1.5f, 3f);
            Settlement site = null;
            WorldObject_Aerocraft craft = null, lone = null;
            Map crashMap = null;
            IntVec3 crashCell = IntVec3.Invalid;
            bool cookedOff = false;
            int crashes = 0;
            System.Action<IAerocraft, Map, IntVec3, bool> onCrash = (a, m, c, k) => { crashes++; crashMap = m; crashCell = c; cookedOff = k; };
            AerocraftEvents.CrashedOnMap += onCrash;
            try
            {
                Check(siteTile.Valid && Find.WorldObjects.MapParentAt(siteTile) == null, "Found an empty tile for the crash site");
                if (!siteTile.Valid || Find.WorldObjects.MapParentAt(siteTile) != null) { return; }
                site = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
                site.Tile = siteTile;
                site.SetFaction(enemy);
                site.Name = "UAV crash site";
                Find.WorldObjects.Add(site);

                // 沒有地圖的格上被擊落：只在世界上消失。Shot down where there is no map.
                PlanetTile empty = TileAtDistance(uavMap.Tile, 3.5f, 5f);
                lone = MakeCraft(empty.Valid ? empty : siteTile, Faction.OfPlayer);
                Check(lone.ApplyHit(new AirHit(enemy, 99999f)) == AirHitOutcome.Destroyed && lone.Destroyed && crashes == 0,
                    "Shot down where no map is open: it is just lost", "crash events " + crashes);

                craft = MakeCraft(uavMap.Tile, Faction.OfPlayer);
                CompAerocraft comp = craft.Airframe.TryGetComp<CompAerocraft>();
                Thing frame = craft.Airframe;
                Check(AerocraftHardpoints.Mount(comp, ThingMaker.MakeThing(maverickDef), 0, out string m0) != null, "A Maverick is on the hardpoint", m0);
                Check(craft.AttackSite(siteTile, out string why), "The UAV heads for the site", why);
                int t = TickUntil(() => craft.Destroyed || craft.OverSite, 6000);
                Map map = site.Map;
                Check(craft.OverSite && map != null, "It is over the site with the map open", t + " ticks");
                if (!craft.OverSite || map == null) { return; }
                int slagBefore = map.listerThings.ThingsOfDef(ThingDefOf.ChunkSlagSteel).Count;

                Check(craft.ApplyHit(new AirHit(enemy, 99999f)) == AirHitOutcome.Destroyed, "A heavy hit shoots it down");
                Check(crashes == 1 && crashMap == map && crashCell.InBounds(map), "It crashes on the site map", crashes + " events at " + crashCell);
                Check(map.listerThings.ThingsOfDef(ThingDefOf.ChunkSlagSteel).Count > slagBefore, "Wreckage lies on the map");
                Check(cookedOff, "The missile it carried cooks off");
                Check(craft.Destroyed && frame.Destroyed, "The world object and airframe are gone");
                Info("Crash at " + crashCell + " on a " + map.Size.x + "x" + map.Size.z + " map");
            }
            finally
            {
                AerocraftEvents.CrashedOnMap -= onCrash;
                tuning.crashCookOffChance = cookOffBefore;
                if (craft != null && !craft.Destroyed) { craft.Lose(); }
                if (lone != null && !lone.Destroyed) { lone.Lose(); }
                List<string> problems = ExclusiveCustody.Problems(out int holders, out int held);
                Check(problems.Count == 0, "No custody problems", holders + " holders, " + held + " held; " + string.Join(" | ", problems));
                if (site != null)
                {
                    if (!site.Destroyed && site.Map != null) { Current.Game.DeinitAndRemoveMap(site.Map, false); }
                    if (!site.Destroyed) { site.Destroy(); }
                }
            }
        }

        private static WorldObject_Aerocraft MakeCraft(PlanetTile tile, Faction faction)
        {
            WorldObject_Aerocraft craft = (WorldObject_Aerocraft)WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("FFF_Aerocraft"));
            craft.Setup(tile, faction);
            Thing frame = ThingMaker.MakeThing(UavDef);
            CompAerocraft comp = frame.TryGetComp<CompAerocraft>();
            comp.State.faction = faction;
            comp.State.home = faction == Faction.OfPlayer ? uavMap.Parent : null;
            ExclusiveCustody.Transfer(frame, craft, out _);
            Find.WorldObjects.Add(craft);
            return craft;
        }

        // ---------------------------------------------------------------- UAV helpers

        /// <summary>近距離比較用的弦長換算格數；acos 在兩點幾乎重合時有 float 誤差（約 0.07 格或 NaN）。</summary>
        private static float TilesApart(Vector3 a, Vector3 b)
            => (a.normalized - b.normalized).magnitude * Find.WorldGrid.ApproxDistanceInTiles(1f);

        /// <summary>The test station has no conduit, so unlimitedPower never reaches it: switch it on directly.</summary>
        private static void PowerUp(Building b)
        {
            b.GetComp<CompPowerTrader>().PowerOn = true;
            TickFor(2);
        }

        private static Thing MakeBuilding(ThingDef def)
        {
            Thing t = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
            t.SetFaction(Faction.OfPlayer);
            return t;
        }

        /// <summary>移除 UAV 基地地圖上不屬於玩家的動物（跑道與起降坪的淨空檢查會被牠們擋住）。</summary>
        private static void ClearWildAnimals()
        {
            if (uavMap == null) { return; }
            foreach (Pawn p in uavMap.mapPawns.AllPawnsSpawned.Where(p => p.RaceProps.Animal && p.Faction != Faction.OfPlayer).ToList()) { p.Destroy(); }
        }

        private static void ClearArea(CellRect rect)
        {
            rect = rect.ClipInsideMap(uavMap);
            foreach (IntVec3 cell in rect)
            {
                foreach (Thing thing in cell.GetThingList(uavMap).ToList())
                {
                    if (!(thing is Pawn) && thing.def.destroyable && !thing.Destroyed) { thing.Destroy(); }
                }
                uavMap.roofGrid.SetRoof(cell, null);
                if (!cell.GetTerrain(uavMap).affordances.Contains(TerrainAffordanceDefOf.Heavy) || cell.GetTerrain(uavMap).IsWater)
                {
                    uavMap.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
                }
            }
        }

        private static int TickUntil(System.Func<bool> done, int max)
        {
            int i = 0;
            while (i < max && !done())
            {
                Find.TickManager.DoSingleTick();
                i++;
            }
            return i;
        }

        /// <summary>從 <paramref name="from"/> 往外找距離落在 [min, max] 格的地表格。</summary>
        private static PlanetTile TileAtDistance(PlanetTile from, float min, float max)
        {
            Vector3 origin = MissileWorldUtility.TileCenter(from);
            HashSet<PlanetTile> seen = new HashSet<PlanetTile> { from };
            List<PlanetTile> frontier = new List<PlanetTile> { from };
            List<PlanetTile> buffer = new List<PlanetTile>();
            for (int depth = 0; depth < 12 && frontier.Count > 0; depth++)
            {
                List<PlanetTile> next = new List<PlanetTile>();
                foreach (PlanetTile t in frontier)
                {
                    buffer.Clear();
                    Find.WorldGrid.GetTileNeighbors(t, buffer);
                    foreach (PlanetTile n in buffer)
                    {
                        if (!seen.Add(n)) { continue; }
                        float d = MissileWorldUtility.SurfaceTilesBetween(origin, MissileWorldUtility.TileCenter(n));
                        if (d >= min && d <= max) { return n; }
                        next.Add(n);
                    }
                }
                frontier = next;
            }
            return PlanetTile.Invalid;
        }
    }
}

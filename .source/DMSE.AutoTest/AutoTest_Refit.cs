using Fortified;
using RimWorld;
using RimWorld.Planet;
using System.Collections.Generic;
using System.Linq;
using Verse;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 固定翼 UAV P7 整補：發射軌油槽、物品機體維修、大修與磨損故障、每掛點指定（掛彈、卸下不符的）、砲莢物品、補彈藥、拆下還原。
    /// Fixed-wing UAV P7 refit: rail fuel tank, airframe repair, overhaul and wear faults, per-hardpoint orders (arm, unload mismatches),
    /// pod items, pod ammo, unmount restores items.
    /// </summary>
    public static partial class AutoTest
    {
        /// <summary>Reads one thing as a save file holds it, with a def name from an older version.</summary>
        private static Thing LoadOld(string thingClass, string defName, string data)
        {
            string path = System.IO.Path.Combine(GenFilePaths.SaveDataFolderPath, "OldThing.xml");
            System.IO.File.WriteAllText(path, "<save><thing Class=\"" + thingClass + "\"><def>" + defName + "</def><id>" + defName + "1</id><health>80</health><stackCount>1</stackCount>" + data + "</thing></save>");
            Thing thing = null;
            Scribe.loader.InitLoading(path);
            try { Scribe_Deep.Look(ref thing, "thing"); }
            finally { Scribe.loader.FinalizeLoading(); }
            System.IO.File.Delete(path);
            return thing;
        }

        private static Pawn MakeWorker(IntVec3 cell, params WorkTypeDef[] work)
        {
            Pawn p = null;
            for (int i = 0; i < 40; i++)
            {
                if (p != null) { Find.WorldPawns.PassToWorld(p, PawnDiscardDecideMode.Discard); }
                p = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
                if (work.All(w => !p.WorkTypeIsDisabled(w))) { break; }
            }
            GenSpawn.Spawn(p, cell, uavMap);
            p.workSettings.EnableAndInitialize();
            foreach (WorkTypeDef wt in DefDatabase<WorkTypeDef>.AllDefsListForReading)
            {
                if (!p.WorkTypeIsDisabled(wt)) { p.workSettings.SetPriority(wt, work.Contains(wt) ? 1 : 0); }
            }
            return p;
        }

        private static Thing SpawnItem(ThingDef def, int count, IntVec3 cell)
        {
            Thing t = ThingMaker.MakeThing(def);
            t.stackCount = count;
            t = GenSpawn.Spawn(t, cell, uavMap);
            t.SetForbidden(false, false);
            return t;
        }

        private static int CountOnMap(ThingDef def) => uavMap.listerThings.ThingsOfDef(def).Where(t => t.Spawned).Sum(t => t.stackCount);

        private static void AerocraftRefitStep()
        {
            Section("UAV: refit, repair and pods");
            ThingDef railDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Building_UAVLauncher");
            ThingDef padDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Building_HangarPad");
            ThingDef maverickDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Missile_Maverick");
            ThingDef stingerDef = DefDatabase<ThingDef>.GetNamedSilentFail("FFF_Missile_Stinger");
            AerocraftWeaponPodDef gunPod = DefDatabase<AerocraftWeaponPodDef>.GetNamedSilentFail("DMSE_Pod_Gun");
            AerocraftWeaponPodDef rocketPod = DefDatabase<AerocraftWeaponPodDef>.GetNamedSilentFail("DMSE_Pod_Rocket");
            if (uavMap == null || railDef == null || padDef == null || MediumUavDef == null || maverickDef == null || stingerDef == null || gunPod == null || rocketPod == null)
            {
                Check(false, "UAV base, rail, pad, missile and pod defs exist");
                return;
            }
            // The Stinger moved to FFF: names kept as plain strings (loadouts, saved designs) must still find it
            Thing renamed = ThingMaker.MakeThing(stingerDef);
            string currentKey = StrikeRoundUtility.GroupKey(renamed.TryGetComp<CompMissileConfig>()?.config, renamed);
            string oldKey = StrikeRoundUtility.CurrentGroupKey("DMSE_MissileBody_Stinger|DMSE_Light_Guidance_IR|DMSE_Light_Warhead_HE");
            Check(oldKey == currentKey, "A loadout saved with the old Stinger names still matches", oldKey + " / " + currentKey);
            MissileDesignBlueprint oldDesign = new MissileDesignBlueprint { bodyDefName = "ROCA_MissileBody_Stinger", partDefNames = new List<string> { "ROCA_Stinger_Warhead", "ROCA_Stinger_Guidance" } };
            Check(oldDesign.ToConfig()?.parts.Count == 2, "And so does a saved design", oldDesign.unusableReason);
            MissileBodyDef currentBody = renamed.TryGetComp<CompMissileConfig>()?.config?.body;
            renamed.Destroy();
            // Items as they stand in old saves. ROCA's had no assembly data: it must come back with its warhead, not as an empty body.
            const string oldConfig = "<body>DMSE_MissileBody_Stinger</body><parts><li>DMSE_Light_Warhead_HE</li><li>DMSE_Light_Guidance_IR</li></parts>";
            MissileConfig fromRoca = LoadOld("ThingWithComps", "ROCA_Missile_Stinger", "")?.TryGetComp<CompMissileConfig>()?.config;
            Check(fromRoca?.body == currentBody && fromRoca.parts.Count == 2, "A ROCA Stinger from an old save keeps its warhead and seeker", fromRoca?.body?.defName + ", " + fromRoca?.parts.Count + " parts");
            MissileConfig fromDmse = LoadOld("ThingWithComps", "DMSE_Missile_Stinger", "<config>" + oldConfig + "</config><defaultsSeeded>False</defaultsSeeded>")?.TryGetComp<CompMissileConfig>()?.config;
            Check(fromDmse?.body == currentBody && fromDmse.parts.Count == 2 && !fromDmse.parts.Contains(null), "So does DMSE's own", fromDmse?.body?.defName + ", " + fromDmse?.parts.Count + " parts");
            CompManPortableSAM oldLauncher = LoadOld("Apparel", "DMSE_Apparel_SamLauncher", "<remainingCharges>1</remainingCharges><manPortableSamLoadedConfigs><li>" + oldConfig + "</li></manPortableSamLoadedConfigs>")?.TryGetComp<CompManPortableSAM>();
            Check(oldLauncher?.RemainingCharges == 1 && oldLauncher.NextConfig?.body == currentBody && oldLauncher.NextConfig.parts.Count == 2, "And a loaded launcher", oldLauncher?.parent.def.defName + ", " + oldLauncher?.RemainingCharges + " loaded");
            AerocraftExtension lightExt = AerocraftExtension.Of(UavDef);
            Check(railDef.HasComp(typeof(CompRefuelable)) && railDef.inspectorTabs.Contains(typeof(ITab_Aerocraft)), "The rail has a fuel tank and the aircraft tab");
            Check(gunPod.itemDef != null && gunPod.NeedsAmmo && rocketPod.itemDef != null && rocketPod.NeedsAmmo, "Both pods are items that need ammo",
                gunPod.itemDef?.defName + " + " + gunPod.ammoDef?.defName + ", " + rocketPod.itemDef?.defName + " + " + rocketPod.ammoDef?.defName);

            IntVec3 railCell = new IntVec3(22, 0, 30);
            IntVec3 padCell = new IntVec3(50, 0, 82);
            ClearArea(CellRect.FromLimits(railCell.x - 8, railCell.z - 8, railCell.x + 8, railCell.z + 16));
            ClearArea(CellRect.FromLimits(padCell.x - 8, padCell.z - 8, padCell.x + 8, padCell.z + 7));
            Building_AerocraftLauncher rail = (Building_AerocraftLauncher)GenSpawn.Spawn(MakeBuilding(railDef), railCell, uavMap, Rot4.North);
            Thing uav = ThingMaker.MakeThing(UavDef);
            CompAerocraft comp = uav.TryGetComp<CompAerocraft>();
            comp.State.faction = Faction.OfPlayer;
            comp.State.home = uavMap.Parent;
            ExclusiveCustody.Transfer(uav, rail, out _);
            List<Thing> spawned = new List<Thing>();
            List<Pawn> workers = new List<Pawn>();
            Building_AerocraftHangarPad pad = null;
            Building_Aerocraft plane = null;
            AerocraftTuningDef tuning = AerocraftTuningDef.Current;
            float faultAtMax = tuning.wearFaultChanceAtMax;
            try
            {
                // 油槽：化學燃料轉進架上無人機的油箱。Rail tank tops up the UAV.
                comp.SetFuel(5f);
                CompRefuelable tank = rail.GetComp<CompRefuelable>();
                tank.Refuel(30f);
                TickFor(260);
                Check(comp.Tank.Fuel >= 34.9f && tank.Fuel < 0.1f, "Chemfuel in the rail tank moves into the UAV", "5 -> " + comp.Tank.Fuel.ToString("0.#"));

                // 磨損故障：故障率曲線，故障時不出擊並要求大修。Wear faults.
                Check(tuning.WearFaultChance(tuning.wearFaultStart) == 0f && System.Math.Abs(tuning.WearFaultChance(1f) - faultAtMax) < 0.001f,
                    "No faults up to the wear threshold, full fault chance at 100% wear", tuning.wearFaultStart.ToStringPercent() + " / " + faultAtMax.ToStringPercent());
                comp.Tank.Refuel(float.MaxValue);
                comp.State.wear = 1f;
                tuning.wearFaultChanceAtMax = 1f;
                PlanetTile target = TileAtDistance(uavMap.Tile, 1f, 2f);
                WorldObject_Aerocraft craft = AerocraftSortie.Launch(rail, uav, target, out string faultWhy);
                tuning.wearFaultChanceAtMax = faultAtMax;
                Check(craft == null && rail.Airframe == uav && comp.State.overhaulRequested, "A worn-out UAV faults before take-off, stays on the rail and asks for an overhaul", faultWhy);
                craft?.Lose();

                // 維修與大修：殖民者用鋼鐵修、用零件大修。Repair with steel, overhaul with components.
                comp.State.wear = 0.6f;
                uav.HitPoints = uav.MaxHitPoints - 40;
                int cost = AerocraftRefit.RepairCost(uav, comp);
                Check(cost == UnityEngine.Mathf.CeilToInt(40 * lightExt.repairCostPerHP * 1.6f), "Repair cost scales with wear", cost + " steel for 40 HP at 60% wear");
                spawned.Add(SpawnItem(ThingDefOf.Steel, 50, railCell + new IntVec3(-4, 0, -4)));
                spawned.Add(SpawnItem(lightExt.overhaulMaterial, lightExt.overhaulCount, railCell + new IntVec3(-3, 0, -4)));
                int steelBefore = CountOnMap(ThingDefOf.Steel);
                Pawn builder = MakeWorker(railCell + new IntVec3(3, 0, -3), WorkTypeDefOf.Construction);
                workers.Add(builder);
                int t = TickUntil(() => uav.HitPoints == uav.MaxHitPoints && comp.State.wear == 0f, 12000);
                Check(uav.HitPoints == uav.MaxHitPoints, "A colonist repairs the UAV on its rail", t + " ticks, HP " + uav.HitPoints + "/" + uav.MaxHitPoints
                    + ", steel used " + (steelBefore - CountOnMap(ThingDefOf.Steel)) + ", job " + builder.CurJobDef?.defName);
                Check(comp.State.wear == 0f && !comp.State.overhaulRequested && CountOnMap(lightExt.overhaulMaterial) == 0, "And overhauls it: wear cleared, components used",
                    comp.State.wear.ToStringPercent());

                // 每掛點指定：槽 1 指定 Maverick、槽 2 指定卸下（上面掛著刺針）。Per-hardpoint orders.
                rail.SetArming(false);
                Thing stinger = ThingMaker.MakeThing(stingerDef);
                Check(AerocraftHardpoints.Mount(comp, stinger, 1, out string sw) != null, "A Stinger hangs on hardpoint 2", sw);
                Thing mav = SpawnItem(maverickDef, 1, railCell + new IntVec3(4, 0, -5));
                spawned.Add(mav);
                comp.State.SetOrder(0, AerocraftSlotOrderKind.Missile, AerocraftHardpoints.GroupKey(mav), AerocraftHardpoints.GroupLabel(mav));
                comp.State.SetOrder(1, AerocraftSlotOrderKind.Empty);
                Check(rail.WantsArming && AerocraftRefit.Mismatched(comp, 1) && !AerocraftRefit.Mismatched(comp, 0), "Hardpoint 1 wants the Maverick; hardpoint 2 must be unloaded");
                Pawn hauler = MakeWorker(railCell + new IntVec3(2, 0, -2), WorkTypeDefOf.Hauling);
                workers.Add(hauler);
                t = TickUntil(() => AerocraftHardpoints.StoreAt(comp, 0)?.def == maverickDef && AerocraftHardpoints.StoreAt(comp, 1) == null, 8000);
                Check(AerocraftHardpoints.StoreAt(comp, 0)?.def == maverickDef, "A colonist hangs the ordered Maverick on hardpoint 1", t + " ticks, job " + hauler.CurJobDef?.defName);
                Check(AerocraftHardpoints.StoreAt(comp, 1) == null && stinger.Spawned, "And unloads the Stinger onto the ground", stinger.Spawned ? stinger.Position.ToString() : "not spawned");
                spawned.Add(stinger);
                Check(!AerocraftRefit.NeedsUnload(comp) && !rail.WantsArming, "Nothing more to do on the rail");

                // 砲莢：停機坪上的中型機，指定機砲莢 → 裝上（空的）→ 補鋼鐵彈藥。Pods on a parked aircraft.
                pad = (Building_AerocraftHangarPad)GenSpawn.Spawn(MakeBuilding(padDef), padCell, uavMap, Rot4.North);
                plane = (Building_Aerocraft)GenSpawn.Spawn(MakeBuilding(MediumUavDef), padCell, uavMap, Rot4.North);
                CompAerocraft pc = plane.Aerocraft;
                pc.State.faction = Faction.OfPlayer;
                Check(AerocraftRefit.OnHangarPad(plane) && AerocraftRefit.CanOverhaulHere(plane, out _), "The aircraft on a hangar pad can be overhauled there");
                int ammoNeed = gunPod.passes * gunPod.ammoPerPass;
                Thing podItem = SpawnItem(gunPod.itemDef, 1, padCell + new IntVec3(-6, 0, -6));
                spawned.Add(podItem);
                spawned.Add(SpawnItem(gunPod.ammoDef, ammoNeed + 10, padCell + new IntVec3(-5, 0, -6)));
                pc.State.SetOrder(0, AerocraftSlotOrderKind.Pod, pod: gunPod);
                hauler.jobs.StopAll();
                hauler.Position = padCell + new IntVec3(-4, 0, -4);
                hauler.Notify_Teleported();
                int ammoBefore = CountOnMap(gunPod.ammoDef);
                t = TickUntil(() => AerocraftHardpoints.PodAt(pc, 0) is AerocraftHardpoint h && h.podPasses == gunPod.passes, 10000);
                AerocraftHardpoint mounted = AerocraftHardpoints.PodAt(pc, 0);
                Check(mounted?.pod == gunPod && mounted.podItem != null && pc.Stores.Contains(mounted.podItem), "A colonist fits the gun pod item on hardpoint 1",
                    t + " ticks, job " + hauler.CurJobDef?.defName);
                Check(mounted != null && mounted.podPasses == gunPod.passes && ammoBefore - CountOnMap(gunPod.ammoDef) == ammoNeed, "And fills it with ammo",
                    (mounted?.podPasses ?? -1) + " / " + gunPod.passes + " runs, " + (ammoBefore - CountOnMap(gunPod.ammoDef)) + " " + gunPod.ammoDef.label + " used");
                if (mounted != null)
                {
                    mounted.podPasses = 1;
                    AerocraftHardpoints.RefillPods(pc);
                    Check(mounted.podPasses == 1, "A pod that needs ammo is not refilled for free at take-off");
                    mounted.podPasses = gunPod.passes;
                }

                // 改指定：機砲莢與指定不符 → 卸下，砲莢物品與剩餘彈藥還原。Changing the order unloads the pod.
                ammoBefore = CountOnMap(gunPod.ammoDef);
                pc.State.SetOrder(0, AerocraftSlotOrderKind.Empty);
                t = TickUntil(() => AerocraftHardpoints.PodAt(pc, 0) == null, 6000);
                Check(AerocraftHardpoints.PodAt(pc, 0) == null && pc.Stores.Count == 0, "Ordering the hardpoint empty takes the pod off", t + " ticks");
                Check(CountOnMap(gunPod.itemDef) == 1 && CountOnMap(gunPod.ammoDef) - ammoBefore == ammoNeed, "The pod item and its unused ammo are back on the ground",
                    CountOnMap(gunPod.itemDef) + " pod, +" + (CountOnMap(gunPod.ammoDef) - ammoBefore) + " " + gunPod.ammoDef.label);

                // 兩個掛點掛同一種砲莢：各自有自己的物品。Two pods of the same kind each keep their own item.
                foreach (Thing s in uavMap.listerThings.ThingsOfDef(gunPod.ammoDef).ToList()) { s.Destroy(); }
                spawned.Add(SpawnItem(gunPod.ammoDef, gunPod.ammoPerPass - 1, padCell + new IntVec3(-5, 0, -6)));
                spawned.Add(SpawnItem(gunPod.itemDef, 1, padCell + new IntVec3(-7, 0, -6)));
                pc.State.SetOrder(0, AerocraftSlotOrderKind.Pod, pod: gunPod);
                pc.State.SetOrder(1, AerocraftSlotOrderKind.Pod, pod: gunPod);
                t = TickUntil(() => AerocraftHardpoints.Pods(pc).Count() == 2, 10000);
                List<AerocraftHardpoint> pair = AerocraftHardpoints.Pods(pc).ToList();
                Check(pair.Count == 2 && pair[0].podItem != pair[1].podItem && pair.All(h => h.podItem.stackCount == 1 && pc.Stores.Contains(h.podItem)) && CountOnMap(gunPod.itemDef) == 0,
                    "Two pods of the same kind mount on two hardpoints", pair.Count + " mounted in " + t + " ticks, " + CountOnMap(gunPod.itemDef) + " on the ground, " + pc.Stores.Count + " stored");

                // 彈藥不夠一趟：不派工。Less ammo than one run: no job, no loop.
                WorkGiver_ArmAerocraft giver = new WorkGiver_ArmAerocraft();
                TickFor(300);
                Check(giver.JobOnThing(hauler, plane) == null && hauler.CurJobDef != FFF_AerocraftDefOf.FFF_ArmAerocraft, "Too little ammo for one run gives no arming job",
                    CountOnMap(gunPod.ammoDef) + " " + gunPod.ammoDef.label + ", job " + hauler.CurJobDef?.defName);

                // 彈藥散成一堆堆的小堆：湊齊再裝。Scattered small stacks are gathered.
                for (int i = 0; i < 9; i++) { spawned.Add(SpawnItem(gunPod.ammoDef, gunPod.ammoPerPass - 3, padCell + new IntVec3(-7 + i, 0, -7))); }
                t = TickUntil(() => pair.All(h => h.podPasses == gunPod.passes), 12000);
                Check(pair.All(h => h.podPasses == gunPod.passes), "Ammo scattered in stacks smaller than one run still fills both pods",
                    string.Join(" + ", pair.Select(h => h.podPasses)) + " runs in " + t + " ticks, " + CountOnMap(gunPod.ammoDef) + " left");
                Check(CountOnMap(gunPod.ammoDef) == 9 * (gunPod.ammoPerPass - 3) + gunPod.ammoPerPass - 1 - 2 * ammoNeed, "And no ammo is lost", CountOnMap(gunPod.ammoDef).ToString());
            }
            finally
            {
                tuning.wearFaultChanceAtMax = faultAtMax;
                foreach (Pawn p in workers) { if (p.Spawned) { p.DeSpawn(); } if (!p.Destroyed) { p.Destroy(); } }
                foreach (Thing s in spawned) { if (!s.Destroyed) { s.Destroy(); } }
                foreach (Thing s in uavMap.listerThings.ThingsOfDef(gunPod.itemDef).ToList()) { s.Destroy(); }
                if (plane != null && !plane.Destroyed) { plane.Destroy(); }
                if (pad != null && !pad.Destroyed) { pad.Destroy(); }
                if (!uav.Destroyed) { uav.Destroy(); }
                if (!rail.Destroyed) { rail.Destroy(); }
                List<string> problems = ExclusiveCustody.Problems(out int holders, out int held);
                Check(problems.Count == 0, "No custody problems", holders + " holders, " + held + " held; " + string.Join(" | ", problems));
            }
        }

        /// <summary>P7：既有導彈發射軌兼做 UAV 發射點（V25）、中繼莢艙延伸資料鏈。Missile rail as a UAV launch mount; relay pod.</summary>
        private static void AerocraftMountAndRelay()
        {
            Section("UAV: launch rail mount and relay pod");
            ThingDef railDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Building_LoiteringLauncher");
            ThingDef termiteDef = DefDatabase<ThingDef>.GetNamedSilentFail("DMSE_Missile_Termite");
            AerocraftWeaponPodDef relayPod = DefDatabase<AerocraftWeaponPodDef>.GetNamedSilentFail("DMSE_Pod_Relay");
            if (uavMap == null || railDef == null || termiteDef == null || relayPod == null || VtolDef == null || uavStation == null)
            {
                Check(false, "UAV base, missile rail, relay pod and test VTOL defs exist");
                return;
            }
            Check(railDef.HasComp(typeof(CompAerocraftLaunchMount)) && railDef.GetCompProperties<CompProperties_AirGate>() != null, "The missile launch rail is a UAV launch mount with a launch gate");

            IntVec3 railCell = new IntVec3(22, 0, 30);
            ClearArea(CellRect.FromLimits(railCell.x - 8, railCell.z - 8, railCell.x + 8, railCell.z + 16));
            Building_MissileRack rack = (Building_MissileRack)GenSpawn.Spawn(MakeBuilding(railDef), railCell, uavMap, Rot4.North);
            CompAerocraftLaunchMount mount = rack.GetComp<CompAerocraftLaunchMount>();
            Thing uav = ThingMaker.MakeThing(UavDef);
            CompAerocraft comp = uav.TryGetComp<CompAerocraft>();
            comp.State.faction = Faction.OfPlayer;
            Thing termite = ThingMaker.MakeThing(termiteDef);
            WorldObject_Aerocraft craft = null, relayCraft = null, farCraft = null;
            CompAerocraftGroundStation station = uavStation.GetComp<CompAerocraftGroundStation>();
            float stationRange = station.Props.linkRangeTiles;
            try
            {
                Check(!MissileRoleExtension.CanStrike(uav) && !MissileRoleExtension.CanIntercept(uav), "A UAV is never treated as a strike or interceptor round");
                Check(!rack.Accepts(uav), "By default the rail stores munitions, not UAVs");
                rack.GetStoreSettings().filter.SetAllow(UavDef, true);
                Check(rack.Accepts(uav), "Allowed in the storage settings, it takes a UAV");
                Check(ExclusiveCustody.Transfer(uav, rack, out string tw) && mount.Airframe == uav, "The UAV loads onto the missile rail", tw);
                Check(!rack.Accepts(termite), "With a UAV on it the rail takes no munition");
                CompMissileLauncher_Rail strike = rack.AllComps.OfType<CompMissileLauncher_Rail>().FirstOrDefault();
                Check(strike == null || !strike.HasAmmo, "The rail's own launcher does not see the UAV as a round");
                Check(AerocraftRefit.CompOf(rack) == comp && AerocraftRefit.TargetsOn(uavMap).Contains(rack), "Colonists refit a UAV on the missile rail like on a UAV rail");
                Check(mount.CanLaunch(out string cw) && rack.GetComp<CompAirGate>().CheckClear(out _).Accepted, "The rail may launch it", cw);

                PlanetTile target = TileAtDistance(uavMap.Tile, 1f, 2f);
                craft = AerocraftSortie.Launch(mount, uav, target, out string lw);
                Check(craft != null && mount.Airframe == null && !rack.GetDirectlyHeldThings().Contains(uav), "The UAV takes off from the missile rail", lw);
                if (craft != null)
                {
                    int t = TickUntil(() => craft.Spawned, 900);
                    Check(craft.Spawned && craft.Airborne, "And is in the air", t + " ticks");
                }

                // 中繼：控制站範圍暫時縮到 0.5 格；中繼機在母基地上空，遠處的機體經它連線。Relay: shrink ground control for the test.
                station.Props.linkRangeTiles = 0.5f;
                relayCraft = MakeVtolCraft(out Thing relayFrame);
                farCraft = MakeVtolCraft(out _);
                CompAerocraft rc = relayFrame.TryGetComp<CompAerocraft>();
                PlanetTile far = TileAtDistance(uavMap.Tile, 1.5f, 3f);
                UnityEngine.Vector3 farPos = MissileWorldUtility.TileCenter(far);
                AerocraftExtension vext = AerocraftExtension.Of(VtolDef);
                TickFor(1);
                bool direct = AerocraftLink.InRange(Faction.OfPlayer, farPos, vext, out float dd, out float dr);
                Check(!direct, "Before the relay pod, a drone out there is out of ground control range", dd.ToString("0.#") + " / " + dr.ToString("0.#"));
                rc.State.hardpoints.Add(new AerocraftHardpoint { slot = 0, pod = relayPod, podPasses = 3 });
                TickFor(1);
                Check(AerocraftHardpoints.RelayRange(rc) == relayPod.relayRangeTiles && !AerocraftHardpoints.ArmedPods(rc).Any(), "The relay pod gives relay range and is not a strafing weapon",
                    AerocraftHardpoints.RelayRange(rc).ToString("0.#") + " tiles");
                bool viaRelay = AerocraftLink.InRange(Faction.OfPlayer, farPos, vext, farCraft, out float rd, out float rr, out WorldObject_Aerocraft relay);
                Check(viaRelay && relay == relayCraft, "A drone near the relay aircraft stays linked through it", rd.ToString("0.#") + " / " + rr.ToString("0.#") + " tiles");
                Check(!AerocraftLink.InRange(Faction.OfPlayer, farPos, vext, relayCraft, out _, out _, out _), "An aircraft cannot relay for itself");
                AerocraftHardpoints.UnmountPod(rc, 0);
                Check(!AerocraftLink.InRange(Faction.OfPlayer, farPos, vext, farCraft, out _, out _, out _), "Without the relay pod the link is lost");
            }
            finally
            {
                station.Props.linkRangeTiles = stationRange;
                foreach (WorldObject_Aerocraft c in new[] { craft, relayCraft, farCraft }) { if (c != null && !c.Destroyed) { c.Lose(); } }
                if (!uav.Destroyed) { uav.Destroy(); }
                if (!termite.Destroyed) { termite.Destroy(); }
                if (!rack.Destroyed) { rack.Destroy(); }
                List<string> problems = ExclusiveCustody.Problems(out int holders, out int held);
                Check(problems.Count == 0, "No custody problems", holders + " holders, " + held + " held; " + string.Join(" | ", problems));
            }
        }
    }
}

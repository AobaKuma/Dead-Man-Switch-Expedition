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
    /// 建築搬移的拖車系統（-Only relocation；FFF Plans/Relocation_TowCart.md）。P1：拖車、停放點、登記、匹配、手動搬移、小包。
    /// Tow carts for building relocation. P1: cart, parking spot, registry, matching, manual move, minify.
    /// </summary>
    public static partial class AutoTest
    {
        private static IntVec3 relocOrigin;
        private static MapComponent_RelocationTransit relocTransit;
        private static Building relocCart, relocSpot;

        private static void RelocationStep(int n)
        {
            switch (n)
            {
                case 0: RelocationSetup(); break;
                case 1: RelocationSpots(); break;
                case 2: RelocationMatching(); break;
                case 3: RelocationManualMove(); break;
                case 4: RelocationLook(); break;
                case 5: CloseDialogs(); Find.Selector.Select(relocSpot, false, false); waitFrames = 10; break;
                case 6: UiShot("reloc_spots"); break;
                case 7: RelocationMinify(); break;
                case 8: RelocationFullTrip(); break;
                case 9: RelocationParkingFallback(); break;
                case 10: RelocationDecisions(); break;
                case 11: RelocationInterrupts(); break;
                case 12: RelocationTripLook(); break;
                case 13: UiShot("reloc_loaded"); waitFrames = 90; break;
                case 14: RelocationTripEnd(); break;
                case 15: RelocationDropped(); break;
                case 16: RelocationReturn(); break;
                case 17: RelocationBlocked(); break;
                case 18: RelocationOwnCartOnTarget(); break;
                case 19: RelocationSave(); break;
                case 20: RelocationLoaded(); break;
                case 21: RelocationChain(); break;
                case 22: RelocationChainSave(); break;
                case 23: RelocationChainLoaded(); break;
                case 24: if (!RelocationDrawFrame()) { step--; } break;
                case 25: RelocationLog(); break;
                default: Finish(); break;
            }
        }

        private static ThingDef RelocDef(string name) => DefDatabase<ThingDef>.GetNamed(name);

        private static Building RelocSpawn(string def, IntVec3 offset, Rot4 rot)
        {
            ThingDef d = RelocDef(def);
            Building b = (Building)ThingMaker.MakeThing(d);
            b.SetFaction(Faction.OfPlayer);
            return (Building)GenSpawn.Spawn(b, relocOrigin + offset, uavMap, rot);
        }

        private static void RelocationSetup()
        {
            Section("Relocation P1: map and registry");
            PlanetTile tile = TileFinder.RandomSettlementTileFor(Find.WorldGrid.Surface, Faction.OfPlayer, false, null);
            Settlement home = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
            home.Tile = tile;
            home.SetFaction(Faction.OfPlayer);
            home.Name = "Relocation test base";
            Find.WorldObjects.Add(home);
            uavMap = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(80, 1, 80), null);
            uavMap.fogGrid.ClearAllFog();
            uavMap.weatherManager.TransitionTo(WeatherDefOf.Clear);
            Current.Game.CurrentMap = uavMap;
            CameraJumper.TryHideWorld();
            relocOrigin = uavMap.Center;
            CellRect area = CellRect.CenteredOn(relocOrigin, 16);
            ClearArea(area);
            // ClearArea 清不掉不可摧毀的東西（蒸氣噴泉），上面不能放建築，會讓結果隨地圖種子變動。
            foreach (Thing t in area.Cells.SelectMany(c => c.GetThingList(uavMap)).Where(t => !(t is Pawn)).Distinct().ToList())
            {
                Info("Removed from the test area: " + t.def.defName + " at " + (t.Position - relocOrigin));
                t.DeSpawn();
            }
            foreach (IntVec3 c in area)
            {
                // 結冰的湖面是臨時地形，蓋在水泥上面。
                if (uavMap.terrainGrid.TempTerrainAt(c) != null) { uavMap.terrainGrid.RemoveTempTerrain(c); }
                uavMap.terrainGrid.SetTerrain(c, TerrainDefOf.Concrete);
            }
            IntVec3 bad = area.Cells.FirstOrDefault(c => !c.GetAffordances(uavMap).Contains(TerrainAffordanceDefOf.Light));
            Check(bad == default, "The test area can be built on", bad == default ? null : bad.GetTerrain(uavMap).defName);

            relocTransit = uavMap.GetComponent<MapComponent_RelocationTransit>();
            Check(relocTransit != null, "The relocation map component exists");
            Check(ContentFinder<Texture2D>.Get("Things/Building/FFF_TowCartSpot", false) != null, "The spot texture is loaded");

            // 停放點先、拖車後：拖車生成不能清掉停放點。
            relocSpot = RelocSpawn("AutoTest_TowCartSpot", IntVec3.Zero, Rot4.East);
            AcceptanceReport over = GenConstruct.CanPlaceBlueprintAt_NewTemp(RelocDef("AutoTest_TowCart"), relocSpot.Position, Rot4.East, uavMap);
            Check(over.Accepted, "A cart can be built on a spot", over.Reason);
            relocCart = RelocSpawn("AutoTest_TowCart", IntVec3.Zero, Rot4.East);
            Check(relocSpot.Spawned && relocCart.Spawned, "Cart and spot share the cells; neither is wiped");
            Check(relocTransit.Carts.Count == 1 && relocTransit.Carts[0].parent == relocCart, "The cart is registered");
            Check(relocTransit.Spots.Count == 1 && relocTransit.Spots[0].parent == relocSpot, "The spot is registered");
            Check(relocSpot.GetComp<CompTowCartSpot>().ParkedCart?.parent == relocCart, "The spot sees the parked cart");
            Check(relocOrigin.Walkable(uavMap) && !relocOrigin.Standable(uavMap), "The cart can be walked over but not stood on");
            Info("Inspect: " + relocCart.GetInspectString().Replace("\n", " / ") + " | " + relocSpot.GetInspectString().Replace("\n", " / "));
        }

        private static void RelocationSpots()
        {
            Section("Relocation P1: parking rules");
            CompTowCart cart = relocCart.GetComp<CompTowCart>();
            foreach (Rot4 rot in Rot4.AllRotations)
            {
                Building s = RelocSpawn("AutoTest_TowCartSpot", new IntVec3(6, 0, 0), rot);
                bool ok = s.GetComp<CompTowCartSpot>().CanParkNow(cart, out IntVec3 cell);
                Check(ok && GenAdj.OccupiedRect(cell, rot, relocCart.def.size) == s.OccupiedRect(), "Same-size spot facing " + rot.ToStringHuman() + " fits exactly", cell.ToString());
                s.Destroy();
            }
            foreach (Rot4 rot in Rot4.AllRotations)
            {
                Building s = RelocSpawn("AutoTest_TowCartSpotLarge", new IntVec3(6, 0, 0), rot);
                bool ok = s.GetComp<CompTowCartSpot>().CanParkNow(cart, out IntVec3 cell);
                CellRect r = GenAdj.OccupiedRect(cell, rot, relocCart.def.size);
                float off = ok ? (GenThing.TrueCenter(cell, rot, relocCart.def.size, 0f) - s.TrueCenter()).MagnitudeHorizontal() : 99f;
                Check(ok && r.FullyContainedWithin(s.OccupiedRect()) && off < 0.01f, "The cart is centred on a larger spot facing " + rot.ToStringHuman(), "offset " + off.ToString("0.00"));
                s.Destroy();
            }
            Building other = RelocSpawn("AutoTest_TowCartSpotOther", new IntVec3(6, 0, 0), Rot4.North);
            Check(!other.GetComp<CompTowCartSpot>().Accepts(cart), "A spot for other carts refuses this one");
            other.Destroy();

            Building spot = RelocSpawn("AutoTest_TowCartSpot", new IntVec3(6, 0, 0), Rot4.South);
            CompTowCartSpot sc = spot.GetComp<CompTowCartSpot>();
            Building wall = (Building)GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), sc.ParkCellFor(cart), uavMap);
            Check(!sc.CanParkNow(cart, out _), "A spot with a wall on it is not free");
            wall.Destroy();
            Blueprint_Build bp = GenConstruct.PlaceBlueprintForBuild(ThingDefOf.Wall, sc.ParkCellFor(cart), uavMap, Rot4.North, Faction.OfPlayer, ThingDefOf.Steel);
            Check(!sc.CanParkNow(cart, out _), "A spot with a wall blueprint on it is not free");
            bp.Destroy();
            Check(sc.CanParkNow(cart, out _), "It is free again afterwards");
            Building second = RelocSpawn("AutoTest_TowCart", new IntVec3(0, 0, 6), Rot4.North);
            Check(!relocSpot.GetComp<CompTowCartSpot>().CanParkNow(second.GetComp<CompTowCart>(), out _), "A spot with a cart on it refuses a second cart");
            Check(relocSpot.GetComp<CompTowCartSpot>().CanParkNow(cart, out _), "The parked cart does not block itself");
            second.GetComp<CompRelocatable>().SetOrder(sc.ParkCellFor(cart), spot.Rotation);
            Check(!sc.CanParkNow(cart, out _), "A spot targeted by another move order is not free");
            second.GetComp<CompRelocatable>().CancelOrder();
            second.Destroy();
            Check(relocTransit.Carts.Count == 1, "A destroyed cart is deregistered");

            ThingDef sd = RelocDef("AutoTest_TowCartSpot");
            AcceptanceReport overlap = GenConstruct.CanPlaceBlueprintAt_NewTemp(sd, spot.Position + IntVec3.East, spot.Rotation, uavMap);
            Check(!overlap.Accepted, "Spots cannot overlap", overlap.Reason);
            Check(GenConstruct.CanPlaceBlueprintAt_NewTemp(sd, spot.Position + new IntVec3(2, 0, 0), spot.Rotation, uavMap).Accepted, "Spots can sit side by side");
            spot.Destroy();
            Check(relocTransit.Spots.Count == 1, "A removed spot is deregistered");
        }

        private static void RelocationMatching()
        {
            Section("Relocation P1: matching");
            if (LanguageDatabase.activeLanguage.folderName.StartsWith("Chinese"))
            {
                bool Zh(string s) => s != null && s.Any(c => c >= 0x4E00 && c <= 0x9FFF);
                List<string> texts = new List<string>();
                foreach (string n in new[] { "FFF_RelocateBuilding", "FFF_ReturnTowCart" }) { texts.Add(DefDatabase<JobDef>.GetNamed(n).reportString); }
                foreach (string n in new[] { "FFF_Relocate", "FFF_ReturnTowCart" }) { WorkGiverDef w = DefDatabase<WorkGiverDef>.GetNamed(n); texts.AddRange(new[] { w.label, w.verb, w.gerund }); }
                FFF_FeatureDef feature = DefDatabase<FFF_FeatureDef>.GetNamed("FFF_Feature_Relocatable");
                texts.AddRange(new[] { feature.label, feature.description });
                foreach (string n in new[] { "DMSE_Building_AircraftTug", "DMSE_Building_AircraftTugSpot" }) { ThingDef d = DefDatabase<ThingDef>.GetNamed(n); texts.AddRange(new[] { d.label, d.description }); }
                Check(texts.All(Zh), "Every relocation and tow cart text is translated", string.Join(" | ", texts.Select(x => x.Length > 12 ? x.Substring(0, 12) : x)));
            }
            CompTowCart cart = relocCart.GetComp<CompTowCart>();
            CompProperties_Relocatable P(TowCartUse use, int cap, params string[] tags) => new CompProperties_Relocatable { cartUse = use, cartMinCapacity = cap, cartTags = tags.ToList() };
            Check(cart.CanTow(P(TowCartUse.Required, 1, "AutoTest")) && cart.CanTow(P(TowCartUse.Preferred, 2, "X", "AutoTest")), "Tag and grade match");
            Check(!cart.CanTow(P(TowCartUse.Required, 3, "AutoTest")), "Too heavy is refused");
            Check(!cart.CanTow(P(TowCartUse.Required, 1, "X")), "Wrong tag is refused");
            Check(!cart.CanTow(P(TowCartUse.None, 1, "AutoTest")), "Buildings that use no cart are refused");
            Check(P(TowCartUse.Required, 1).ConfigErrors(relocCart.def).Any(e => e.Contains("cartTags")), "cartUse without tags is a config error");
            ThingDef uavDef = DefDatabase<ThingDef>.GetNamed("DMSE_UAV_Medium");
            CompProperties_Relocatable uav = uavDef.GetCompProperties<CompProperties_Relocatable>();
            Check(uav != null && uav.cartUse == TowCartUse.Preferred && uav.maxFetchDistance == 100f
                && DefDatabase<ThingDef>.AllDefs.Where(d => !d.defName.StartsWith("AutoTest_") && d != uavDef).All(d => (d.GetCompProperties<CompProperties_Relocatable>()?.cartUse ?? TowCartUse.None) == TowCartUse.None), "Only the medium UAV uses a cart");
        }

        private static void RelocationManualMove()
        {
            Section("Relocation P1: moving a cart by hand onto a spot");
            Building spot = RelocSpawn("AutoTest_TowCartSpot", new IntVec3(8, 0, 6), Rot4.South);
            WorkGiver_Scanner giver = (WorkGiver_Scanner)DefDatabase<WorkGiverDef>.GetNamed("FFF_Relocate").Worker;
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, mustBeCapableOfViolence: true));
            GenSpawn.Spawn(p, relocOrigin + new IntVec3(-4, 0, 0), uavMap);
            CompRelocatable reloc = relocCart.GetComp<CompRelocatable>();
            AcceptanceReport r = reloc.CanPlaceAt(spot.Position, spot.Rotation, uavMap);
            Check(r.Accepted, "The cart can be ordered onto the spot", r.Reason);
            reloc.SetOrder(spot.Position, spot.Rotation);
            Check(spot.GetComp<CompTowCartSpot>().CanParkNow(relocCart.GetComp<CompTowCart>(), out _), "Its own order does not make the spot taken");
            bool has = giver.HasJobOnThing(p, relocCart);
            Check(has, "A colonist takes the move");
            if (has)
            {
                p.jobs.StartJob(giver.JobOnThing(p, relocCart), JobCondition.InterruptForced);
                TickUntil(() => relocTransit.IsCarrying(relocCart), 2500);
                Check(relocTransit.IsCarrying(relocCart) && relocTransit.Carts.Count == 0, "While moved it is in custody and not on the parked list");
                int t = TickUntil(() => relocCart.Spawned, 4000);
                Check(relocCart.Spawned && relocCart.Position == spot.Position && relocCart.Rotation == spot.Rotation, "It ends on the spot with the spot's facing", t + " ticks");
                Check(spot.Spawned && spot.GetComp<CompTowCartSpot>().ParkedCart?.parent == relocCart && relocTransit.Carts.Count == 1, "The spot survives and the cart is registered again");
            }
            p.Destroy();
        }

        private static void RelocationLook()
        {
            Section("Relocation P1: look");
            for (int i = 0; i < 4; i++)
            {
                RelocSpawn("AutoTest_TowCartSpot", new IntVec3(-6 + i * 3, 0, -5), new Rot4(i));
                RelocSpawn("AutoTest_TowCartSpot", new IntVec3(-6 + i * 3, 0, -8), new Rot4(i));
                RelocSpawn("AutoTest_TowCart", new IntVec3(-6 + i * 3, 0, -8), new Rot4(i));
            }
            CloseDialogs();
            Find.CameraDriver.SetRootPosAndSize((relocOrigin + new IntVec3(0, 0, -3)).ToVector3Shifted(), 12f);
            waitFrames = 60;
        }

        private static void RelocationMinify()
        {
            Section("Relocation P1: minify and reinstall");
            int carts = relocTransit.Carts.Count;
            relocCart.GetComp<CompRelocatable>().SetOrder(relocOrigin, Rot4.North);
            IntVec3 at = relocCart.Position;
            MinifiedThing m = relocCart.MakeMinified();
            Check(m != null && m.InnerThing == relocCart && !relocCart.Spawned, "The cart can be minified");
            Check(relocTransit.Carts.Count == carts - 1 && relocTransit.Orders.Count == 0 && !relocCart.GetComp<CompRelocatable>().HasOrder, "Minifying deregisters it and drops its order");
            GenSpawn.Spawn(m, relocOrigin, uavMap);
            m.DeSpawn();
            m.GetDirectlyHeldThings().Remove(relocCart);
            GenSpawn.Spawn(relocCart, at, uavMap, Rot4.North);
            Check(relocCart.Spawned && relocTransit.Carts.Count == carts, "Reinstalled, it is registered again");
        }

        private static void RelocationLog()
        {
            Section("Relocation: log");
            List<string> problems = ExclusiveCustody.Problems(out int holders, out int held);
            Check(problems.Count == 0, "No custody problems", holders + " holders, " + held + " held; " + string.Join(" | ", problems));
            List<string> bad;
            string[] keys = { "TowCart", "CompRelocatable", "RelocationTransit", "AutoTest_" };
            lock (reportLock) { bad = errors.Concat(warnings).Where(e => keys.Any(e.Contains)).ToList(); }
            Check(bad.Count == 0, "No errors or warnings mention tow carts", string.Join(" | ", bad.Take(5)));
        }
    }
}

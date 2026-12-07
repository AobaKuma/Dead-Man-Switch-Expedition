using System.Collections.Generic;
using System.Linq;
using Fortified.Structures;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace DMSE
{
    /// <summary>
    /// 一個可加入站點的艙段：引用一個 FFF_StructureDef，並可補充自動偵測不到的對接口。
    /// One station section: an FFF_StructureDef plus any docking ports the auto-detection cannot find.
    /// </summary>
    public class StationModule
    {
        public FFF_StructureDef structure;
        public float weight = 1f;
        /// <summary>同一座站最多出現幾次。How many times it may appear in one station.</summary>
        public int maxCount = 2;

        /// <summary>
        /// 額外的對接口（未旋轉的結構座標；facing 是朝外的方向）。門會自動當成對接口，
        /// 這裡只需列出沒有門的開口，例如露天桁架的兩端。
        /// Extra docking ports in unrotated structure coordinates, facing outward. Outer doors are found
        /// automatically; list only openings without a door, such as the ends of an open truss.
        /// </summary>
        public List<StationPort> extraPorts;
    }

    public class StationPort
    {
        public IntVec3 pos;
        public Rot4 facing = Rot4.North;
    }

    /// <summary>
    /// 模組化太空站：以一個核心艙段為起點，把其他艙段逐一對接到尚未使用的對接口上
    /// （門對門形成雙門氣閘；桁架末端直接接門）。艙段之間不重疊，除了對接處以外至少留一格空隙。
    /// 用不到的外門封成船殼。生成後艙室加壓、設定溫度，並可選擇生成守軍與戰利品。
    ///
    /// Modular space station: starts from a core section and docks further sections onto free ports one by one
    /// (door to door makes a two-door airlock; a truss end butts straight onto a door). Sections never overlap and
    /// keep a one-cell gap except around the joint. Unused outer doors are sealed with hull. Afterwards the rooms
    /// are pressurized and warmed, and an optional garrison and loot are added.
    /// </summary>
    public class GenStep_ModularStation : GenStep
    {
        public List<StationModule> cores = new List<StationModule>();
        public List<StationModule> modules = new List<StationModule>();

        /// <summary>核心以外要接上的艙段數。Sections to dock besides the core.</summary>
        public IntRange moduleCount = new IntRange(5, 8);

        /// <summary>某個對接口直接封閉、不接任何艙段的機率（讓外形更多變）。Chance a port is left sealed on purpose.</summary>
        public float portSkipChance = 0.15f;

        /// <summary>對接處周圍這個半徑內允許兩個艙段的外殼貼在一起。Within this radius of a joint, hulls may touch.</summary>
        public int jointRadius = 3;

        /// <summary>依序取第一個世界中存在的派系。The first of these that exists in the world owns the station.</summary>
        public List<FactionDef> factionDefs = new List<FactionDef>();
        /// <summary>門不歸屬任何派系，玩家可直接開門探索；關掉則門屬於站點派系（需破門）。Doors stay unowned so pawns can open them.</summary>
        public bool neutralDoors = true;

        public ThingDef sealDef;
        public ThingDef sealStuff;

        /// <summary>有屋頂的封閉艙室生成後的溫度。Temperature of sealed rooms after generation.</summary>
        public float temperature = 20f;
        public OrbitalDebrisDef orbitalDebrisDef;

        public bool spawnGarrison = true;
        public float garrisonPointsFactor = 0.6f;
        public float defendRadius = 30f;

        /// <summary>
        /// 可駭入的資料終端：每座站至少放 terminalCount.min 台，貼著牆、放在有屋頂的艙室裡（無派系）。
        /// Hackable data terminals: at least terminalCount.min per station, against a wall in roofed rooms (no faction).
        /// </summary>
        public ThingDef terminalDef;
        public IntRange terminalCount = new IntRange(1, 2);
        public int terminalSpacing = 12;

        public ThingSetMakerDef lootMaker;
        public FloatRange lootMarketValue = new FloatRange(800f, 1600f);

        public override int SeedPart => 518273064;

        private const string CoreCenterVar = "DMSE_StationCoreCenter";

        private class Port
        {
            public IntVec3 cell;
            public Rot4 facing;
            public bool isDoor;
            public bool used;
        }

        private class Placement
        {
            public StationModule module;
            public Rot4 rot;
            public IntVec3 offset;
            public IntVec3 center;
            public HashSet<IntVec3> cells;
            public List<Port> ports;
        }

        /// <summary>某艙段在某個旋轉下的形狀（相對座標）。A section's shape under one rotation, relative coordinates.</summary>
        private class Shape
        {
            public IntVec3 sketchCenter;
            public List<IntVec3> cells;
            public List<(IntVec3 cell, Rot4 facing, bool isDoor)> ports;
        }

        private readonly Dictionary<(FFF_StructureDef, int), Shape> shapeCache = new Dictionary<(FFF_StructureDef, int), Shape>();

        public override void Generate(Map map, GenStepParams parms)
        {
            if (cores.NullOrEmpty())
            {
                Log.ErrorOnce("[DMSE] GenStep_ModularStation has no cores.", 518273064);
                return;
            }

            CellRect usable = FFF_StructureUtility.UsableRect(map);
            var placements = new List<Placement>();
            var occupied = new HashSet<IntVec3>();

            // 1. 核心 Core
            StationModule core = cores.Where(m => m.structure != null).RandomElementByWeightWithFallback(m => m.weight);
            if (core == null) return;
            Rot4 coreRot = Rot4.Random;
            Shape coreShape = GetShape(core.structure, coreRot);
            IntVec3 coreOffset = map.Center - coreShape.sketchCenter;
            Placement corePlacement = MakePlacement(core, coreRot, coreShape, coreOffset);
            placements.Add(corePlacement);
            occupied.AddRange(corePlacement.cells);

            // 2. 依廣度優先把艙段接到對接口上 Dock sections breadth-first onto free ports
            var counts = new Dictionary<StationModule, int> { { core, 1 } };
            int budget = moduleCount.RandomInRange;
            var queue = new List<Port>(corePlacement.ports.InRandomOrder());
            while (budget > 0 && queue.Count > 0)
            {
                Port port = queue[0];
                queue.RemoveAt(0);
                if (port.used) continue;
                if (Rand.Chance(portSkipChance)) continue;

                Placement placed = TryDock(port, usable, occupied, counts);
                if (placed == null) continue;

                placements.Add(placed);
                occupied.AddRange(placed.cells);
                counts[placed.module] = counts.TryGetValue(placed.module) + 1;
                budget--;
                queue.AddRange(placed.ports.Where(p => !p.used).InRandomOrder());
            }

            // 3. 生成 Spawn
            Faction faction = ResolveFaction();
            foreach (Placement p in placements)
            {
                FFF_StructureUtility.Generate(p.module.structure, p.center, map, faction, p.rot, reconnectPower: false);
            }

            // 4. 封閉沒用到的外門；門改為無派系 Seal unused outer doors; neutral doors
            foreach (Port port in placements.SelectMany(p => p.ports))
            {
                if (port.used || !port.isDoor || sealDef == null) continue;
                Building door = port.cell.GetEdifice(map);
                if (door == null || !door.def.IsDoor) continue;
                door.Destroy(DestroyMode.Vanish);
                Thing seal = ThingMaker.MakeThing(sealDef, sealDef.MadeFromStuff ? (sealStuff ?? GenStuff.DefaultStuffFor(sealDef)) : null);
                if (faction != null && seal.def.CanHaveFaction) seal.SetFactionDirect(faction);
                GenSpawn.Spawn(seal, port.cell, map, WipeMode.Vanish);
            }

            CellRect bounds = CellRect.FromCellList(occupied);
            if (neutralDoors)
            {
                foreach (IntVec3 c in bounds)
                {
                    if (c.InBounds(map) && c.GetEdifice(map) is Building_Door door && door.Faction != null)
                        door.SetFaction(null);
                }
            }

            MapGenerator.UsedRects.Add(bounds);
            MapGenerator.SetVar(CoreCenterVar, corePlacement.offset + coreShape.sketchCenter);
            if (orbitalDebrisDef != null) map.OrbitalDebris = orbitalDebrisDef;

            // 5. 資料終端與戰利品 Data terminals and loot
            SpawnTerminals(map, occupied);
            SpawnLoot(map, bounds, occupied);

            if (Prefs.DevMode)
            {
                Log.Message($"[DMSE] Modular station: {placements.Count} sections " +
                            $"({string.Join(", ", placements.Select(p => p.module.structure.defName))}), bounds {bounds}.");
            }
        }

        public override void PostMapInitialized(Map map, GenStepParams parms)
        {
            // 太空中生成的艙室預設是全真空；比照原版軌道平台，封閉艙室加壓並設溫度。
            // Rooms generated in space start at full vacuum; like vanilla's orbital platform, pressurize and warm them.
            var done = new HashSet<int>();
            foreach (IntVec3 c in map.AllCells)
            {
                if (c.GetRoof(map) == null) continue;
                Room room = c.GetRoom(map);
                if (room == null || room.ExposedToSpace || !done.Add(room.ID)) continue;
                room.Temperature = temperature;
                if (map.Biome.inVacuum) room.Vacuum = 0f;
            }

            if (spawnGarrison) SpawnGarrison(map, parms);
        }

        private Faction ResolveFaction()
        {
            foreach (FactionDef def in factionDefs)
            {
                Faction f = def != null ? Find.FactionManager.FirstFactionOfDef(def) : null;
                if (f != null) return f;
            }
            return null;
        }

        private Placement TryDock(Port port, CellRect usable, HashSet<IntVec3> occupied, Dictionary<StationModule, int> counts)
        {
            Rot4 needFacing = port.facing.Opposite;
            IntVec3 target = port.cell + port.facing.FacingCell;

            var candidates = modules.Where(m => m.structure != null && counts.TryGetValue(m) < m.maxCount).ToList();
            while (candidates.Count > 0)
            {
                StationModule module = candidates.RandomElementByWeight(m => m.weight);
                candidates.Remove(module);

                foreach (Rot4 rot in Rot4.AllRotations.InRandomOrder())
                {
                    Shape shape = GetShape(module.structure, rot);
                    foreach (var sp in shape.ports.InRandomOrder())
                    {
                        if (sp.facing != needFacing) continue;
                        IntVec3 offset = target - sp.cell;
                        if (!Fits(shape, offset, target, usable, occupied)) continue;

                        Placement placed = MakePlacement(module, rot, shape, offset);
                        port.used = true;
                        Port joint = placed.ports.First(p => p.cell == target && p.facing == needFacing);
                        joint.used = true;
                        return placed;
                    }
                }
            }
            return null;
        }

        private bool Fits(Shape shape, IntVec3 offset, IntVec3 joint, CellRect usable, HashSet<IntVec3> occupied)
        {
            foreach (IntVec3 rel in shape.cells)
            {
                IntVec3 c = rel + offset;
                if (!usable.Contains(c) || occupied.Contains(c)) return false;
                if (c.InHorDistOf(joint, jointRadius)) continue;
                for (int i = 0; i < 8; i++)
                {
                    if (occupied.Contains(c + GenAdj.AdjacentCells[i])) return false;
                }
            }
            return true;
        }

        private static Placement MakePlacement(StationModule module, Rot4 rot, Shape shape, IntVec3 offset)
        {
            var placement = new Placement
            {
                module = module,
                rot = rot,
                offset = offset,
                center = offset + shape.sketchCenter,
                cells = new HashSet<IntVec3>(shape.cells.Select(c => c + offset)),
            };
            placement.ports = shape.ports.Select(p => new Port
            {
                cell = p.cell + offset,
                facing = p.facing,
                isDoor = p.isDoor,
            }).ToList();
            return placement;
        }

        /// <summary>
        /// 旋轉方式與 FFF_StructureUtility.Generate 相同（GetSketch 後 Sketch.Rotate），
        /// 所以這裡算出的相對座標加上 offset，就是 Generate(center = offset + sketchCenter) 實際落下的格子。
        /// Rotates exactly as FFF_StructureUtility.Generate does, so relative cells plus offset are where
        /// Generate(center = offset + sketchCenter) really puts them.
        /// </summary>
        private Shape GetShape(FFF_StructureDef def, Rot4 rot)
        {
            if (shapeCache.TryGetValue((def, rot.AsInt), out Shape cached)) return cached;

            Sketch sketch = def.GetSketch();
            if (rot != Rot4.North) sketch.Rotate(rot);

            var cells = new HashSet<IntVec3>();
            foreach (SketchEntity e in sketch.Things.Cast<SketchEntity>().Concat(sketch.Terrain))
            {
                foreach (IntVec3 c in e.OccupiedRect) cells.Add(c);
            }

            var ports = new List<(IntVec3, Rot4, bool)>();
            foreach (SketchThing t in sketch.Things)
            {
                if (t.def == null || !t.def.IsDoor) continue;
                foreach (Rot4 dir in Rot4.AllRotations)
                {
                    if (!cells.Contains(t.pos + dir.FacingCell)) ports.Add((t.pos, dir, true));
                }
            }

            StationModule module = modules.Concat(cores).FirstOrDefault(m => m.structure == def);
            if (module?.extraPorts != null)
            {
                RotationDirection relative = Rot4.GetRelativeRotation(Rot4.North, rot);
                foreach (StationPort ep in module.extraPorts)
                {
                    ports.Add((ep.pos.RotatedBy(relative), new Rot4((ep.facing.AsInt + rot.AsInt) % 4), false));
                }
            }

            var shape = new Shape
            {
                sketchCenter = sketch.OccupiedRect.CenterCell,
                cells = cells.ToList(),
                ports = ports,
            };
            shapeCache[(def, rot.AsInt)] = shape;
            return shape;
        }

        private void SpawnTerminals(Map map, HashSet<IntVec3> stationCells)
        {
            if (terminalDef == null) return;
            int want = terminalCount.RandomInRange;
            var placed = new List<IntVec3>();
            foreach (IntVec3 c in stationCells.InRandomOrder())
            {
                if (placed.Count >= want) break;
                if (placed.Any(p => p.InHorDistOf(c, terminalSpacing))) continue;
                foreach (Rot4 rot in Rot4.AllRotations.InRandomOrder())
                {
                    if (!TerminalFits(map, c, rot)) continue;
                    Thing t = ThingMaker.MakeThing(terminalDef, terminalDef.MadeFromStuff ? GenStuff.DefaultStuffFor(terminalDef) : null);
                    GenSpawn.Spawn(t, c, map, rot, WipeMode.FullRefund);
                    placed.Add(c);
                    break;
                }
            }
            if (placed.Count < terminalCount.min)
                Log.Warning($"[DMSE] Modular station: placed only {placed.Count} of {terminalCount.min} {terminalDef.defName}.");
        }

        /// <summary>
        /// 佔地與互動格都要在有屋頂、可站立、沒有建築的地板上；背面（朝向那側，互動格在對面）要貼牆，互動格旁不能是門。
        /// Footprint and interaction cell on roofed, standable, empty floor; the back of the footprint against a wall;
        /// no door next to the interaction cell.
        /// </summary>
        private bool TerminalFits(Map map, IntVec3 c, Rot4 rot)
        {
            CellRect rect = GenAdj.OccupiedRect(c, rot, terminalDef.size);
            IntVec3 interact = ThingUtility.InteractionCellWhenAt(terminalDef, c, rot, map);
            foreach (IntVec3 cell in rect.Cells.Append(interact))
            {
                if (!cell.InBounds(map) || !cell.Roofed(map) || !cell.Standable(map) || cell.GetEdifice(map) != null
                    || cell.GetFirstItem(map) != null || cell.GetTerrain(map).passability == Traversability.Impassable)
                    return false;
            }
            foreach (IntVec3 n in GenAdj.CellsAdjacentCardinal(interact, Rot4.North, IntVec2.One))
            {
                if (n.InBounds(map) && n.GetEdifice(map) is Building_Door) return false;
            }
            // 背後一排（遠離互動格那側）全是牆。The row behind the footprint, away from the interaction cell, is all wall.
            IntVec3 back = rot.FacingCell;
            foreach (IntVec3 cell in rect.Cells)
            {
                IntVec3 b = cell + back;
                if (rect.Contains(b)) continue;
                Building e = b.InBounds(map) ? b.GetEdifice(map) : null;
                if (e == null || e.def.passability != Traversability.Impassable || e.def.IsDoor || !e.def.holdsRoof && !e.def.IsWall) return false;
            }
            return true;
        }

        private void SpawnLoot(Map map, CellRect bounds, HashSet<IntVec3> stationCells)
        {
            if (lootMaker == null) return;

            var thingParms = new ThingSetMakerParams { totalMarketValueRange = lootMarketValue };
            List<Thing> loot = lootMaker.root.Generate(thingParms);
            if (loot.NullOrEmpty()) return;

            List<Building_Storage> storages = FFF_StructureUtility.StoragesIn(map, bounds);
            List<IntVec3> floor = stationCells
                .Where(c => c.InBounds(map) && c.Roofed(map) && c.Standable(map) && c.GetEdifice(map) == null)
                .ToList();

            foreach (Thing item in loot)
            {
                if (FFF_StructureUtility.TryPlaceOnStorages(item, storages, map, forbidden: true)) continue;
                if (floor.Count == 0) { item.Destroy(); continue; }
                GenPlace.TryPlaceThing(item, floor.RandomElement(), map, ThingPlaceMode.Near);
                item.SetForbidden(true, warnOnFail: false);
            }
        }

        private void SpawnGarrison(Map map, GenStepParams parms)
        {
            Faction faction = ResolveFaction();
            if (faction == null || !faction.HostileTo(Faction.OfPlayer)) return;

            // 原版位置產生器放的站點沒有 sitePart，用地圖生成當下的威脅點數。
            // Stations from the vanilla location generator have no site part: use the threat points of now.
            float points = parms.sitePart != null ? parms.sitePart.parms.threatPoints : StorytellerUtility.DefaultSiteThreatPointsNow();
            points *= garrisonPointsFactor;
            float min = faction.def.MinPointsToGeneratePawnGroup(PawnGroupKindDefOf.Combat);
            if (points < min) points = min;

            var groupParms = new PawnGroupMakerParms
            {
                groupKind = PawnGroupKindDefOf.Combat,
                tile = map.Tile,
                faction = faction,
                points = points,
                inhabitants = true,
            };
            List<Pawn> pawns = PawnGroupMakerUtility.GeneratePawns(groupParms).ToList();
            if (pawns.Count == 0) return;

            IntVec3 center = MapGenerator.TryGetVar(CoreCenterVar, out IntVec3 v) ? v : map.Center;
            // 只放在有屋頂、已加壓、可到達核心的格子。Only roofed, pressurized cells that can reach the core.
            List<IntVec3> spots = CellRect.CenteredOn(center, Mathf.CeilToInt(defendRadius))
                .Cells.Where(c => c.InBounds(map) && c.Roofed(map) && c.Standable(map)
                                  && c.GetRoom(map) is Room r && !r.ExposedToSpace)
                .ToList();
            if (spots.Count == 0)
            {
                foreach (Pawn p in pawns) p.Destroy();
                return;
            }

            foreach (Pawn pawn in pawns) GenSpawn.Spawn(pawn, spots.RandomElement(), map);
            LordMaker.MakeNewLord(faction, new LordJob_DefendPoint(center, defendRadius, null), map, pawns);
        }
    }
}

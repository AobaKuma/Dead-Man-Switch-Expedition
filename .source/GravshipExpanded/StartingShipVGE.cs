using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Fortified;
using HarmonyLib;
using PipeSystem;
using RimWorld;
using UnityEngine;
using Verse;

namespace DMSE.VGE
{
    /// <summary>
    /// FFF 逆重船開局（<see cref="ScenPart_PlayerPawnsArriveGravship"/>）在 VGE 下的補完，比照 VGE 自己的開局：
    /// FFF 只把 CompRefuelable 加滿，但 VGE 把燃料槽改成 PipeSystem 儲存槽、把原版氧氣泵改成吃氧氣管線，
    /// 所以開局的燃料筒倉全空（推進器顯示沒有 Astrofuel），氧氣泵也沒有氧氣。這裡在開局建築生成後，對每座「島」：
    /// 1. 有氧氣泵但沒有氧氣槽時，在戶外空地放 VGE 大型氧氣槽（數量依室內格數）；
    /// 2. 每種管線（Astrofuel、氧氣）以隱藏管線把島上分散的管網接成一個；
    /// 3. 把 Astrofuel／氧氣儲存槽加滿。
    /// 「島」= 連在一起、可鋪管線的地面，且逆重船底板（substructure）與其他地面分開算：
    /// 隔著太空的結構樁船、停泊的逆重船各自獨立，管線不會跨過去。
    /// Completes FFF's gravship start under VGE the way VGE's own start does. Per island (connected buildable
    /// ground, substructure kept apart from other ground): add oxygen tanks where pumps have none, link each
    /// net with hidden pipes, and fill the astrofuel/oxygen tanks.
    /// </summary>
    [HarmonyPatch]
    public static class StartingShipVGE
    {
        private static readonly PipeNetDef AstrofuelNet = DefDatabase<PipeNetDef>.GetNamedSilentFail("VGE_AstrofuelNet");
        private static readonly PipeNetDef OxygenNet = DefDatabase<PipeNetDef>.GetNamedSilentFail("VGE_OxygenNet");
        private static readonly ThingDef HiddenAstrofuelPipe = DefDatabase<ThingDef>.GetNamedSilentFail("VGE_HiddenAstrofuelPipe");
        private static readonly ThingDef HiddenOxygenPipe = DefDatabase<ThingDef>.GetNamedSilentFail("VGE_HiddenOxygenPipe");
        private static readonly ThingDef OxygenTank = DefDatabase<ThingDef>.GetNamedSilentFail("VGE_LargeOxygenTank");

        /// <summary>
        /// 每座氧氣槽負責的室內格數。氧氣泵把一格從全真空補滿約耗 1 單位氧氣，大型氧氣槽 1200，留些餘裕。
        /// Indoor cells per oxygen tank: refilling a cell from full vacuum costs about 1 oxygen; a large tank holds 1200.
        /// </summary>
        private const int IndoorCellsPerOxygenTank = 800;

        private const int MaxOxygenTanks = 3;

        private static MethodBase TargetMethod()
            => AccessTools.Method(typeof(ScenPart_PlayerPawnsArriveGravship), "PostProcessSpawnedThings");

        private static bool Prepare()
        {
            if (TargetMethod() == null)
            {
                Log.Warning("[DMSE] 找不到 FFF 的 ScenPart_PlayerPawnsArriveGravship.PostProcessSpawnedThings，VGE 開局燃料／氧氣補完未啟用。 " +
                    "FFF's ScenPart_PlayerPawnsArriveGravship.PostProcessSpawnedThings not found; the VGE starting-ship fix is off.");
                return false;
            }
            return true;
        }

        private static void Postfix(List<Thing> spawnedThings)
        {
            if (spawnedThings.NullOrEmpty())
            {
                return;
            }
            try
            {
                Apply(spawnedThings);
            }
            catch (System.Exception ex)
            {
                Log.Error("[DMSE] VGE 開局燃料／氧氣補完失敗。VGE starting-ship fix failed: " + ex);
            }
        }

        private static void Apply(List<Thing> spawnedThings)
        {
            List<Thing> things = spawnedThings.Where(t => t != null && t.Spawned).ToList();
            ThingDef groundProbe = HiddenAstrofuelPipe ?? HiddenOxygenPipe;
            if (things.Count == 0 || groundProbe == null)
            {
                return;
            }
            Map map = things[0].Map;

            CellRect rect = things[0].OccupiedRect();
            foreach (Thing t in things)
            {
                rect = rect.Encapsulate(t.OccupiedRect());
            }
            rect = rect.ClipInsideMap(map);

            Dictionary<IntVec3, int> islands = LabelIslands(map, rect, groundProbe);
            foreach (IGrouping<int, Thing> island in things.GroupBy(t => IslandOf(t, islands)).Where(g => g.Key > 0))
            {
                List<Thing> group = island.ToList();
                if (OxygenNet != null && OxygenTank != null)
                {
                    group.AddRange(AddOxygenTanks(map, rect, islands, island.Key, group));
                }
                if (AstrofuelNet != null && HiddenAstrofuelPipe != null)
                {
                    LinkNet(map, rect, islands, island.Key, group, AstrofuelNet, HiddenAstrofuelPipe);
                }
                if (OxygenNet != null && HiddenOxygenPipe != null)
                {
                    LinkNet(map, rect, islands, island.Key, group, OxygenNet, HiddenOxygenPipe);
                }
                FillStorage(group);
            }

            // 開局的船塢是有人住的站點：密閉房間一開始就有空氣。軌道上新生成的房間是全真空，
            // VGE 的氧氣泵要從氧氣槽補（約每格 1.7 單位），中央轉移船的 683 格會把唯一的氧氣槽抽乾，所以直接加壓，氧氣槽留作漏氣備用。
            // 地圖生成結束後才做，以免房間在生成途中重建。
            // The starting station is lived in: its sealed rooms start pressurized instead of making the oxygen tanks
            // refill them from full vacuum. Done once map generation has finished so the rooms are final.
            List<IntVec3> roofed = islands.Keys.Where(c => c.Roofed(map)).ToList();
            LongEventHandler.ExecuteWhenFinished(() => Pressurize(map, roofed));
        }

        private static void Pressurize(Map map, List<IntVec3> cells)
        {
            if (map == null || map.Disposed || !map.Biome.inVacuum)
            {
                return;
            }
            HashSet<Room> done = new HashSet<Room>();
            foreach (IntVec3 c in cells)
            {
                Room room = c.GetRoom(map);
                if (room != null && done.Add(room) && !room.ExposedToSpace && !room.TouchesMapEdge && !room.IsDoorway)
                {
                    room.Vacuum = 0f;
                }
            }
        }

        // ---------- 島 Islands ----------

        private static bool OnSubstructure(IntVec3 cell, Map map)
            => map.terrainGrid.FoundationAt(cell)?.IsSubstructure ?? false;

        /// <summary>把結構範圍內可鋪管線的地面依連通分區（底板與非底板不相連），編號從 1 開始。</summary>
        private static Dictionary<IntVec3, int> LabelIslands(Map map, CellRect rect, ThingDef groundProbe)
        {
            Dictionary<IntVec3, int> islands = new Dictionary<IntVec3, int>();
            int next = 0;
            Queue<IntVec3> queue = new Queue<IntVec3>();
            foreach (IntVec3 seed in rect)
            {
                if (islands.ContainsKey(seed) || !GenConstruct.CanBuildOnTerrain(groundProbe, seed, map, Rot4.North))
                {
                    continue;
                }
                next++;
                bool sub = OnSubstructure(seed, map);
                islands[seed] = next;
                queue.Enqueue(seed);
                while (queue.Count > 0)
                {
                    IntVec3 cur = queue.Dequeue();
                    for (int i = 0; i < 4; i++)
                    {
                        IntVec3 c = cur + GenAdj.CardinalDirections[i];
                        if (!rect.Contains(c) || islands.ContainsKey(c) || OnSubstructure(c, map) != sub
                            || !GenConstruct.CanBuildOnTerrain(groundProbe, c, map, Rot4.North))
                        {
                            continue;
                        }
                        islands[c] = next;
                        queue.Enqueue(c);
                    }
                }
            }
            return islands;
        }

        private static int IslandOf(Thing thing, Dictionary<IntVec3, int> islands)
        {
            if (islands.TryGetValue(thing.Position, out int id))
            {
                return id;
            }
            foreach (IntVec3 c in thing.OccupiedRect())
            {
                if (islands.TryGetValue(c, out id))
                {
                    return id;
                }
            }
            return 0;
        }

        private static bool InIsland(IntVec3 c, Dictionary<IntVec3, int> islands, int island)
            => islands.TryGetValue(c, out int id) && id == island;

        private static IEnumerable<CompResource> ResourceComps(Thing thing, PipeNetDef net)
        {
            if (thing is ThingWithComps twc && !(thing is Building_Pipe))
            {
                foreach (CompResource comp in twc.GetComps<CompResource>())
                {
                    if (comp.Props?.pipeNet == net)
                    {
                        yield return comp;
                    }
                }
            }
        }

        // ---------- 氧氣槽 Oxygen tanks ----------

        private static List<Thing> AddOxygenTanks(Map map, CellRect rect, Dictionary<IntVec3, int> islands, int island, List<Thing> group)
        {
            List<Thing> added = new List<Thing>();
            List<Thing> users = group.Where(t => ResourceComps(t, OxygenNet).Any()).ToList();
            if (users.Count == 0 || users.Any(t => t is ThingWithComps twc && twc.GetComps<CompResourceStorage>().Any(s => s.Props?.pipeNet == OxygenNet)))
            {
                return added;
            }

            int indoorCells = islands.Count(kv => kv.Value == island && kv.Key.Roofed(map) && kv.Key.GetEdifice(map) == null);
            int wanted = Mathf.Clamp(Mathf.CeilToInt(indoorCells / (float)IndoorCellsPerOxygenTank), 1, MaxOxygenTanks);
            IntVec3 centroid = new IntVec3(
                Mathf.RoundToInt((float)users.Average(t => t.Position.x)), 0, Mathf.RoundToInt((float)users.Average(t => t.Position.z)));

            // 由氧氣設備的重心往外找戶外（無屋頂）空地，外圍留一格，不擋通道。
            // Search outward from the users' centroid for empty unroofed ground with a one-cell clear margin.
            List<IntVec3> candidates = islands.Where(kv => kv.Value == island).Select(kv => kv.Key)
                .OrderBy(c => c.DistanceToSquared(centroid))
                .ToList();
            foreach (IntVec3 center in candidates)
            {
                if (added.Count >= wanted)
                {
                    break;
                }
                CellRect footprint = GenAdj.OccupiedRect(center, Rot4.North, OxygenTank.size);
                if (!TankSpotValid(map, islands, island, footprint))
                {
                    continue;
                }
                Thing tank = ThingMaker.MakeThing(OxygenTank);
                tank.SetFactionDirect(Faction.OfPlayer);
                GenSpawn.Spawn(tank, center, map, Rot4.North);
                added.Add(tank);
            }
            if (added.Count < wanted)
            {
                Log.Warning($"[DMSE] VGE 開局只放得下 {added.Count}/{wanted} 座氧氣槽（{users.Count} 個氧氣設備）。" +
                    $"Only placed {added.Count}/{wanted} oxygen tanks for {users.Count} oxygen users in the VGE start.");
            }
            return added;
        }

        private static bool TankSpotValid(Map map, Dictionary<IntVec3, int> islands, int island, CellRect footprint)
        {
            foreach (IntVec3 c in footprint.ExpandedBy(1))
            {
                if (!InIsland(c, islands, island) || c.Roofed(map))
                {
                    return false;
                }
                if (footprint.Contains(c) && !GenConstruct.CanBuildOnTerrain(OxygenTank, c, map, Rot4.North))
                {
                    return false;
                }
                List<Thing> list = c.GetThingList(map);
                for (int i = 0; i < list.Count; i++)
                {
                    Thing t = list[i];
                    if (t.def.category == ThingCategory.Building || t.def.category == ThingCategory.Item || t is Pawn)
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        // ---------- 管線 Pipes ----------

        /// <summary>
        /// 把島上同一種管網的設備接成一個管網：從已連通的部分做 BFS 找最近的另一個管網，沿路鋪隱藏管線，重複到全部接上。
        /// 隱藏管線可鋪在建築底下；PipeSystem 以同格或上下左右相鄰判定連接。
        /// Grow one net from the first device: BFS to the nearest other net, lay hidden pipe along the path, repeat.
        /// </summary>
        private static void LinkNet(Map map, CellRect rect, Dictionary<IntVec3, int> islands, int island, List<Thing> group, PipeNetDef net, ThingDef pipeDef)
        {
            List<Thing> devices = group.Where(t => t.Spawned && ResourceComps(t, net).Any()).ToList();
            if (devices.Count < 2)
            {
                return;
            }

            HashSet<IntVec3> connected = new HashSet<IntVec3>();
            HashSet<Thing> pending = new HashSet<Thing>(devices);
            MarkConnected(devices[0], net, devices, pending, connected);

            int guard = devices.Count + 1;
            while (pending.Count > 0 && guard-- > 0)
            {
                Dictionary<IntVec3, Thing> targets = new Dictionary<IntVec3, Thing>();
                foreach (Thing t in pending)
                {
                    foreach (IntVec3 c in t.OccupiedRect())
                    {
                        targets[c] = t;
                    }
                }

                List<IntVec3> path = FindPath(map, rect, islands, island, connected, targets, pipeDef, out Thing reached);
                if (reached == null)
                {
                    Log.Warning($"[DMSE] VGE 開局有 {pending.Count} 個 {net.defName} 設備接不上管線。{pending.Count} {net.defName} devices could not be piped in the VGE start.");
                    return;
                }
                foreach (IntVec3 c in path)
                {
                    if (!c.GetThingList(map).Any(t => t.def == pipeDef))
                    {
                        Thing pipe = ThingMaker.MakeThing(pipeDef);
                        pipe.SetFactionDirect(Faction.OfPlayer);
                        GenSpawn.Spawn(pipe, c, map, WipeMode.Vanish);
                    }
                    connected.Add(c);
                }
                MarkConnected(reached, net, devices, pending, connected);
            }
        }

        /// <summary>把與 <paramref name="device"/> 同一管網的設備（含原本就以管線或相鄰連通者）標為已連通。</summary>
        private static void MarkConnected(Thing device, PipeNetDef net, List<Thing> devices, HashSet<Thing> pending, HashSet<IntVec3> connected)
        {
            PipeNet pipeNet = ResourceComps(device, net).FirstOrDefault()?.PipeNet;
            foreach (Thing t in devices)
            {
                if (t != device && (pipeNet == null || ResourceComps(t, net).All(c => c.PipeNet != pipeNet)))
                {
                    continue;
                }
                if (pending.Remove(t))
                {
                    foreach (IntVec3 c in t.OccupiedRect())
                    {
                        connected.Add(c);
                    }
                }
            }
        }

        private static List<IntVec3> FindPath(Map map, CellRect rect, Dictionary<IntVec3, int> islands, int island,
            HashSet<IntVec3> sources, Dictionary<IntVec3, Thing> targets, ThingDef pipeDef, out Thing reached)
        {
            reached = null;
            Dictionary<IntVec3, IntVec3> parent = new Dictionary<IntVec3, IntVec3>();
            Queue<IntVec3> queue = new Queue<IntVec3>();
            foreach (IntVec3 c in sources)
            {
                parent[c] = IntVec3.Invalid;
                queue.Enqueue(c);
            }
            while (queue.Count > 0)
            {
                IntVec3 cur = queue.Dequeue();
                for (int i = 0; i < 4; i++)
                {
                    IntVec3 next = cur + GenAdj.CardinalDirections[i];
                    if (parent.ContainsKey(next) || !rect.Contains(next))
                    {
                        continue;
                    }
                    if (targets.TryGetValue(next, out Thing hit))
                    {
                        // 相鄰即連通：要鋪的是 cur 往回到來源之前的格子（不含來源與目標本身）。
                        // Adjacent is connected: lay pipe on cur back to (not including) the source cells.
                        reached = hit;
                        List<IntVec3> path = new List<IntVec3>();
                        for (IntVec3 c = cur; c.IsValid && !sources.Contains(c); c = parent[c])
                        {
                            path.Add(c);
                        }
                        return path;
                    }
                    if (!InIsland(next, islands, island) || !PipeCellValid(map, next, pipeDef))
                    {
                        continue;
                    }
                    parent[next] = cur;
                    queue.Enqueue(next);
                }
            }
            return null;
        }

        private static bool PipeCellValid(Map map, IntVec3 c, ThingDef pipeDef)
        {
            List<Thing> list = c.GetThingList(map);
            for (int i = 0; i < list.Count; i++)
            {
                Thing t = list[i];
                if (t.def == pipeDef)
                {
                    continue;
                }
                // 不鋪在其他管網的管線上，也不鋪在生成時會被清掉的建築上。
                // Skip other nets' pipes and any building that spawning a pipe here would wipe.
                if (t is Building_Pipe || (t.def.category == ThingCategory.Building && GenSpawn.SpawningWipes(pipeDef, t.def)))
                {
                    return false;
                }
            }
            return true;
        }

        // ---------- 加滿 Fill ----------

        private static void FillStorage(List<Thing> group)
        {
            foreach (Thing t in group)
            {
                if (!(t is ThingWithComps twc) || !t.Spawned)
                {
                    continue;
                }
                foreach (CompResourceStorage storage in twc.GetComps<CompResourceStorage>())
                {
                    PipeNetDef net = storage.Props?.pipeNet;
                    if ((net == AstrofuelNet || net == OxygenNet) && storage.AmountCanAccept > 0f)
                    {
                        storage.AddResource(storage.AmountCanAccept);
                    }
                }
            }
        }
    }
}

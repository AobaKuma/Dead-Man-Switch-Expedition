using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.Noise;

namespace DMSE
{
    /// <summary>
    /// 接在 Odyssey 的 GenStep_Asteroid / GenStep_BasicAsteroid 之後：把寫死的真空石岩體與地表換成別的岩體與地表
    /// （冰小行星用）。Perlin 雜訊高於 inclusionThreshold 的區塊保留原岩體與地表，形成夾層；礦脈等其他建築不動。
    /// Runs after Odyssey's asteroid gen step, whose rock and ground are hard-coded to vacstone, and swaps them for
    /// another rock and terrain (used by the ice asteroid). Cells where Perlin noise exceeds inclusionThreshold keep the
    /// source rock and ground as inclusions; ore lumps and other buildings are left alone.
    /// </summary>
    public class GenStep_ConvertAsteroidRock : GenStep
    {
        public ThingDef sourceRock;
        public ThingDef rock;
        public TerrainDef sourceTerrain;
        public TerrainDef terrain;

        public float inclusionFrequency = 0.035f;
        /// <summary>雜訊值（約 -1..1）高於此值的格子保留原岩體；大於 1 代表不留夾層。</summary>
        public float inclusionThreshold = 0.45f;

        public override int SeedPart => 734190562;

        public override void Generate(Map map, GenStepParams parms)
        {
            if (sourceRock == null || rock == null)
            {
                Log.ErrorOnce("[DMSE] GenStep_ConvertAsteroidRock needs sourceRock and rock.", 734190562);
                return;
            }

            var inclusions = new Perlin(inclusionFrequency, 2.0, 0.5, 4, Rand.Int, QualityMode.Medium);
            var rocks = new List<Thing>();

            using (map.pathing.DisableIncrementalScope())
            {
                foreach (IntVec3 c in map.AllCells)
                {
                    if (inclusions.GetValue(c) > inclusionThreshold)
                    {
                        continue;
                    }

                    if (terrain != null && sourceTerrain != null && map.terrainGrid.TerrainAt(c) == sourceTerrain)
                    {
                        map.terrainGrid.SetTerrain(c, terrain);
                    }

                    Building edifice = c.GetEdifice(map);
                    if (edifice != null && edifice.def == sourceRock)
                    {
                        rocks.Add(edifice);
                    }
                }

                foreach (Thing old in rocks)
                {
                    IntVec3 cell = old.Position;
                    old.Destroy(DestroyMode.Vanish);
                    GenSpawn.Spawn(rock, cell, map);
                }
            }
        }
    }
}

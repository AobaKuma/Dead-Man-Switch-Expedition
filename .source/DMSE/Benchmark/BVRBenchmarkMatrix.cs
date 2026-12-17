using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Fortified;
using UnityEngine;
using Verse;

namespace DMSE
{
    /// <summary>「威脅 × 防禦」矩陣的一格。</summary>
    public class BVRBenchmarkCell
    {
        public BVRBenchmarkResult result;
        /// <summary>突防率 10% 以下擋得住的最大齊射量。</summary>
        public int capacity = -1;
    }

    /// <summary>整張矩陣的計算：可以一次算完（匯出、自動測試），也可以每個畫面更新算幾毫秒（視窗）。</summary>
    public class BVRBenchmarkMatrix
    {
        public readonly BVRBenchmarkDef def;
        public readonly BVRBenchmarkScenario scenario;
        public readonly bool withCapacity;
        public readonly BVRBenchmarkCell[,] cells;
        private int next;

        public BVRBenchmarkMatrix(BVRBenchmarkDef def, BVRBenchmarkScenario scenario, bool withCapacity)
        {
            this.def = def;
            this.scenario = scenario;
            this.withCapacity = withCapacity;
            cells = new BVRBenchmarkCell[def.threats.Count, def.defenses.Count];
        }

        public int Total => def.threats.Count * def.defenses.Count;
        public bool Done => next >= Total;
        public float Progress => Total == 0 ? 1f : (float)next / Total;

        /// <summary>算到 <paramref name="budgetMs"/> 毫秒用完為止；負值 = 全部算完。</summary>
        public void Step(float budgetMs)
        {
            Stopwatch watch = Stopwatch.StartNew();
            while (!Done && (budgetMs < 0f || watch.Elapsed.TotalMilliseconds < budgetMs))
            {
                int t = next / def.defenses.Count, d = next % def.defenses.Count;
                BVRDefenseModel defense = BVRDefenseModel.Build(def.defenses[d]);
                BVRThreatModel threat = BVRThreatModel.Build(def.threats[t]);
                var cell = new BVRBenchmarkCell { result = BVRBenchmarkSim.Run(defense, threat, scenario) };
                if (withCapacity)
                {
                    BVRBenchmarkScenario s = scenario;
                    s.trials = Mathf.Min(s.trials, 100);
                    cell.capacity = BVRBenchmarkSim.Capacity(defense, threat, s);
                }
                cells[t, d] = cell;
                next++;
            }
        }

        public string ToCsv()
        {
            var sb = new StringBuilder();
            sb.AppendLine("threat,defense,salvo,spacingTicks,trials,leak,leakMargin95,samKill,ciwsKill,cleanWave,capacityLeak10,shotsPerTarget,shotsPerKill,costRatio,"
                + "detectionTiles,warningTicks,firstShotChance,ciwsBurstChance,undetected,outOfEnvelope,noChannel,noAmmo,launcherCooldown,noTime,jammed,decoyIgnored,missed");
            for (int t = 0; t < def.threats.Count; t++)
            {
                for (int d = 0; d < def.defenses.Count; d++)
                {
                    BVRBenchmarkResult r = cells[t, d]?.result;
                    if (r == null) { continue; }
                    sb.Append(def.threats[t].defName).Append(',').Append(def.defenses[d].label.Replace(",", "，").Replace("\r", "").Replace("\n", " "));
                    void Num(float v) => sb.Append(',').Append(v.ToString("0.####", CultureInfo.InvariantCulture));
                    Num(r.salvo); Num(scenario.spacingTicks); Num(r.trials);
                    Num(r.LeakRate); Num(r.LeakMargin); Num(r.SamRate); Num(r.CiwsRate); Num(r.CleanRate); Num(cells[t, d].capacity);
                    Num(r.ShotsPerTarget); Num(r.ShotsPerKill); Num(r.CostRatio); Num(r.detectionTiles); Num(r.WarningTicks);
                    Num(r.firstShotChance); Num(r.ciwsChance);
                    foreach (long reason in r.reasons) { Num((float)reason / Mathf.Max(1, r.trials * r.salvo)); }
                    sb.AppendLine();
                }
            }
            return sb.ToString();
        }

        /// <summary>寫到存檔資料夾的 DMSE_BVRBenchmark，回傳完整路徑。帶 BOM，Excel 才會用 UTF-8 開啟。</summary>
        public string SaveCsv(string fileName)
        {
            string folder = Path.Combine(GenFilePaths.SaveDataFolderPath, "DMSE_BVRBenchmark");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, fileName);
            File.WriteAllText(path, ToCsv(), new UTF8Encoding(true));
            return path;
        }
    }
}

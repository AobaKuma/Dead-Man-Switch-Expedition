using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Fortified;
using LudeonTK;
using RimWorld;
using UnityEngine;
using Verse;

namespace DMSE
{
    public static class DebugActions_BVRBenchmark
    {
        [DebugAction("DMSE", "BVR intercept benchmark...", allowedGameStates = AllowedGameStates.Entry | AllowedGameStates.Playing)]
        private static void Open()
        {
            BVRBenchmarkDef def = DefDatabase<BVRBenchmarkDef>.AllDefsListForReading.FirstOrDefault();
            if (def == null) { Messages.Message("No BVRBenchmarkDef loaded.", MessageTypeDefOf.RejectInput, historical: false); return; }
            Find.WindowStack.Add(new Dialog_BVRBenchmark(def));
        }
    }

    /// <summary>
    /// 防空攔截量化視窗（開發者模式）：左邊是「威脅 × 防禦」矩陣，右邊是選取格的漏斗、飽和曲線與可即時調整的數值。
    /// 開發工具，文字不走翻譯檔。
    /// </summary>
    public class Dialog_BVRBenchmark : Window
    {
        private enum Metric { Leak, Sam, Ciws, Clean, Capacity, ShotsPerKill, CostRatio, Warning }

        private static readonly (Metric metric, string label, string tip)[] Metrics =
        {
            (Metric.Leak, "突防率", "落地的導彈比例。越低防守越強。"),
            (Metric.Clean, "全攔機率", "整波一枚都沒落地的機率。"),
            (Metric.Sam, "攔截彈擊落", "世界地圖上被攔截彈擊落的比例。"),
            (Metric.Ciws, "CIWS 擊落", "飛進地圖後被近迫防禦擊落的比例。"),
            (Metric.Capacity, "飽和量", "突防率不超過 10% 時，最多擋得住同時幾枚（上限 32）。"),
            (Metric.ShotsPerKill, "每擊落耗彈", "平均用幾發攔截彈擊落一枚。"),
            (Metric.CostRatio, "成本比", "攔截彈市價 ÷ 擊落導彈市價。小於 1 對防守方划算。"),
            (Metric.Warning, "預警時間", "第一次偵測到抵達的平均時間（遊戲小時）。"),
        };

        private static readonly string[] ReasonLabels =
        {
            "沒被偵測到", "射高或火控距離外", "火力通道不足", "攔截彈用完", "發射架冷卻中", "鎖定／會合來不及", "被箔條拖延", "識破為誘餌放行", "開火但沒命中", "不在接戰距離內",
        };

        private static readonly string[] ReasonAdvice =
        {
            "看：搜索雷達距離、反隱身；威脅的 distanceLevel、隱身、高度",
            "看：火控 min/maxInterceptAltitude、maxRangeTicks",
            "看：火控 maxTargets、lockOnTicks；攔截彈速度",
            "看：發射架 capacity",
            "看：發射架 reloadCooldownTicks，或發射架數量",
            "看：偵測距離、lockOnTicks；威脅速度",
            "看：chaffLockDelayTicks、chaffBreakChance",
            "看：火控 decoyDiscrimination",
            "看：火控 maxHitChance、guidanceAccuracyTime、powerLevel；攔截彈 interceptHitFactor",
            "看：攔截彈 min/maxEngageTiles",
        };

        private readonly BVRBenchmarkDef def;
        private BVRBenchmarkScenario scenario = BVRBenchmarkScenario.Default;
        private Metric metric = Metric.Leak;
        private BVRBenchmarkMatrix matrix;      // 計算中或已完成的最新矩陣
        private BVRBenchmarkMatrix shown;       // 最近一次算完的矩陣
        private BVRBenchmarkMatrix baseline;
        private int selThreat;
        private int selDefense;
        private bool tuneTab;

        /// <summary>切換右側頁籤（自動測試截圖用）。</summary>
        public void SetTab(bool tuning) => tuneTab = tuning;
        private Vector2 tuneScroll;
        private Vector2 matrixScroll;
        private readonly Dictionary<BVRTunable, string> buffers = new Dictionary<BVRTunable, string>();

        private const int CurveMax = 16;
        private List<(int salvo, float leak)> curve;
        private List<(int salvo, float leak)> baseCurve;
        private int curveNext;

        public override Vector2 InitialSize => new Vector2(Mathf.Min(1320f, UI.screenWidth - 20f), Mathf.Min(780f, UI.screenHeight - 60f));

        public Dialog_BVRBenchmark(BVRBenchmarkDef def)
        {
            this.def = def;
            doCloseX = true;
            draggable = true;
            resizeable = true;
            forcePause = false;
            absorbInputAroundWindow = false;
            closeOnClickedOutside = false;
            Recompute();
        }

        private void Recompute()
        {
            matrix = new BVRBenchmarkMatrix(def, scenario, metric == Metric.Capacity);
            RestartCurve();
        }

        private void RestartCurve()
        {
            curve = new List<(int, float)>();
            curveNext = 1;
        }

        public override void WindowUpdate()
        {
            base.WindowUpdate();
            if (!matrix.Done)
            {
                matrix.Step(8f);
                if (!matrix.Done) { return; }
                shown = matrix;
                baseline ??= matrix;
            }
            if (curveNext <= CurveMax)
            {
                BVRBenchmarkScenario s = scenario;
                s.salvo = curveNext;
                BVRBenchmarkResult r = BVRBenchmarkSim.Run(BVRDefenseModel.Build(def.defenses[selDefense]), BVRThreatModel.Build(def.threats[selThreat]), s);
                curve.Add((curveNext, r.LeakRate));
                curveNext++;
                if (curveNext > CurveMax && baseCurve == null) { baseCurve = curve; }
            }
        }

        public override void DoWindowContents(Rect inRect)
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(inRect.x, inRect.y, 400f, 32f), "BVR 攔截能力量化");
            Text.Font = GameFont.Small;
            float y = inRect.y + 36f;
            DrawScenario(new Rect(inRect.x, y, inRect.width, 28f));
            y += 34f;
            DrawMetricButtons(new Rect(inRect.x, y, inRect.width, 28f));
            y += 34f;
            float rightWidth = Mathf.Clamp(inRect.width * 0.36f, 380f, 500f);
            Rect body = new Rect(inRect.x, y, inRect.width, inRect.yMax - y);
            DrawMatrix(new Rect(body.x, body.y, body.width - rightWidth - 12f, body.height));
            DrawSide(new Rect(body.xMax - rightWidth, body.y, rightWidth, body.height));
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Small;
            GUI.color = Color.white;
        }

        // ---- 條件列 ----

        private void DrawScenario(Rect rect)
        {
            float x = rect.x;
            BVRBenchmarkScenario before = scenario;
            scenario.salvo = Stepper(ref x, rect, "齊射", scenario.salvo, 1, 1, 32, "同時打同一目標的導彈數");
            scenario.spacingTicks = Stepper(ref x, rect, "間隔", scenario.spacingTicks, 30, 0, 1200, "相鄰兩枚抵達時間差（ticks）");
            scenario.launchTiles = Stepper(ref x, rect, "發射距離", (int)scenario.launchTiles, 5, 5, 100, "發射點到目標的格數；超過導彈射程時以射程為準");
            scenario.trials = Stepper(ref x, rect, "試驗數", scenario.trials, 100, 100, 2000, "每格模擬幾波。越多越準，也越慢");
            if (!before.Equals(scenario)) { baseline = null; baseCurve = null; Recompute(); }
            if (Widgets.ButtonText(new Rect(x, rect.y, 96f, rect.height), "設為基準"))
            {
                baseline = shown;
                baseCurve = curveNext > CurveMax ? curve : null;
            }
            x += 102f;
            if (Widgets.ButtonText(new Rect(x, rect.y, 96f, rect.height), "匯出 CSV")) { ExportCsv(); }
            x += 102f;
            if (!matrix.Done) { Widgets.Label(new Rect(x, rect.y + 4f, 140f, 24f), "計算中 " + matrix.Progress.ToStringPercent("0")); }
        }

        private static int Stepper(ref float x, Rect rect, string label, int value, int step, int min, int max, string tip)
        {
            float labelWidth = Text.CalcSize(label).x + 6f;
            Rect whole = new Rect(x, rect.y, labelWidth + 24f + 46f + 24f, rect.height);
            TooltipHandler.TipRegion(whole, tip);
            Widgets.Label(new Rect(x, rect.y + 4f, labelWidth, 24f), label);
            x += labelWidth;
            if (Widgets.ButtonText(new Rect(x, rect.y + 2f, 24f, 24f), "-")) { value = Mathf.Max(min, value - step); }
            x += 24f;
            Text.Anchor = TextAnchor.MiddleCenter;
            Widgets.Label(new Rect(x, rect.y, 46f, rect.height), value.ToString());
            Text.Anchor = TextAnchor.UpperLeft;
            x += 46f;
            if (Widgets.ButtonText(new Rect(x, rect.y + 2f, 24f, 24f), "+")) { value = Mathf.Min(max, value == min && min < step ? step : value + step); }
            x += 24f + 16f;
            return value;
        }

        private void ExportCsv()
        {
            var full = new BVRBenchmarkMatrix(def, scenario, withCapacity: true);
            full.Step(-1f);
            string path = full.SaveCsv("bvr_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".csv");
            GUIUtility.systemCopyBuffer = path;
            Messages.Message("已匯出（路徑已複製）：" + path, MessageTypeDefOf.TaskCompletion, historical: false);
        }

        private void DrawMetricButtons(Rect rect)
        {
            float width = Mathf.Min(120f, rect.width / Metrics.Length - 4f);
            for (int i = 0; i < Metrics.Length; i++)
            {
                Rect r = new Rect(rect.x + i * (width + 4f), rect.y, width, rect.height);
                TooltipHandler.TipRegion(r, Metrics[i].tip);
                if (Widgets.ButtonText(r, Metrics[i].label))
                {
                    metric = Metrics[i].metric;
                    if (metric == Metric.Capacity && !matrix.withCapacity) { Recompute(); }
                }
                if (Metrics[i].metric == metric) { Widgets.DrawBox(r, 2); }
            }
        }

        // ---- 矩陣 ----

        private void DrawMatrix(Rect rect)
        {
            const float labelWidth = 150f, headerHeight = 66f, legendHeight = 40f;
            int columns = def.defenses.Count, rows = def.threats.Count;
            float cellWidth = Mathf.Max(64f, (rect.width - labelWidth - 16f) / Mathf.Max(1, columns));
            float cellHeight = Mathf.Clamp((rect.height - headerHeight - legendHeight) / Mathf.Max(1, rows), 28f, 40f);
            Rect outer = new Rect(rect.x, rect.y, rect.width, rect.height - legendHeight);
            Rect view = new Rect(0f, 0f, labelWidth + cellWidth * columns, headerHeight + cellHeight * rows);
            Widgets.BeginScrollView(outer, ref matrixScroll, view);
            Text.Font = GameFont.Tiny;
            for (int d = 0; d < columns; d++)
            {
                Rect header = new Rect(labelWidth + d * cellWidth, 0f, cellWidth - 2f, headerHeight - 4f);
                Text.Anchor = TextAnchor.LowerCenter;
                Widgets.Label(header, def.defenses[d].label);
                TooltipHandler.TipRegion(header, DescribeDefense(def.defenses[d]));
            }
            for (int t = 0; t < rows; t++)
            {
                float y = headerHeight + t * cellHeight;
                Rect label = new Rect(0f, y, labelWidth - 6f, cellHeight - 2f);
                Text.Anchor = TextAnchor.MiddleRight;
                Widgets.Label(label, BVRBenchmarkUtility.LabelOf(def.threats[t]));
                TooltipHandler.TipRegion(label, DescribeThreat(def.threats[t]));
                for (int d = 0; d < columns; d++)
                {
                    Rect cell = new Rect(labelWidth + d * cellWidth, y, cellWidth - 2f, cellHeight - 2f);
                    DrawCell(cell, t, d);
                }
            }
            Text.Anchor = TextAnchor.UpperLeft;
            Widgets.EndScrollView();
            GUI.color = Color.gray;
            Widgets.Label(new Rect(rect.x, rect.yMax - legendHeight + 6f, rect.width, legendHeight - 6f),
                "藍 = 防守有利，橘 = 進攻有利。括號內是和基準的差。點一格看原因並調整數值。");
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
        }

        private void DrawCell(Rect rect, int t, int d)
        {
            BVRBenchmarkCell cell = shown?.cells[t, d];
            if (cell == null) { Widgets.DrawBoxSolid(rect, new Color(0.15f, 0.15f, 0.15f)); return; }
            float? value = ValueOf(cell);
            Widgets.DrawBoxSolid(rect, value.HasValue ? HeatColor(Advantage(value.Value)) : new Color(0.2f, 0.2f, 0.2f));
            string text = value.HasValue ? Format(value.Value) : "—";
            BVRBenchmarkCell old = baseline != null && baseline != shown ? baseline.cells[t, d] : null;
            float? before = old != null ? ValueOf(old) : null;
            if (value.HasValue && before.HasValue && Format(value.Value) != Format(before.Value))
            {
                float delta = value.Value - before.Value;
                text += " (" + (delta > 0f ? "+" : "-") + Format(Mathf.Abs(delta)) + ")";
            }
            Text.Anchor = TextAnchor.MiddleCenter;
            Widgets.Label(rect, text);
            if (t == selThreat && d == selDefense) { Widgets.DrawBox(rect, 2); }
            Widgets.DrawHighlightIfMouseover(rect);
            if (Widgets.ButtonInvisible(rect) && (t != selThreat || d != selDefense))
            {
                selThreat = t;
                selDefense = d;
                baseCurve = null;
                buffers.Clear();
                RestartCurve();
            }
        }

        private float? ValueOf(BVRBenchmarkCell cell)
        {
            BVRBenchmarkResult r = cell.result;
            switch (metric)
            {
                case Metric.Leak: return r.LeakRate;
                case Metric.Clean: return r.CleanRate;
                case Metric.Sam: return r.SamRate;
                case Metric.Ciws: return r.CiwsRate;
                case Metric.Capacity: return cell.capacity >= 0 ? cell.capacity : (float?)null;
                case Metric.ShotsPerKill: return r.ShotsPerKill >= 0f ? r.ShotsPerKill : (float?)null;
                case Metric.CostRatio: return r.CostRatio >= 0f ? r.CostRatio : (float?)null;
                default: return r.detected > 0 ? r.WarningTicks / GenDate.TicksPerHour : (float?)null;
            }
        }

        private string Format(float v)
        {
            switch (metric)
            {
                case Metric.Capacity: return v.ToString("0");
                case Metric.ShotsPerKill:
                case Metric.CostRatio: return v.ToString("0.00");
                case Metric.Warning: return v.ToString("0.0") + "h";
                default: return v.ToStringPercent("0");
            }
        }

        /// <summary>0 = 進攻有利，1 = 防守有利。</summary>
        private float Advantage(float v)
        {
            switch (metric)
            {
                case Metric.Leak: return 1f - v;
                case Metric.Capacity: return Mathf.Clamp01(v / 12f);
                case Metric.ShotsPerKill: return Mathf.Clamp01(1f - (v - 1f) / 4f);
                case Metric.CostRatio: return Mathf.Clamp01(1f - v / 2f);
                case Metric.Warning: return Mathf.Clamp01(v / 2f);
                default: return v;
            }
        }

        // 藍—灰—橘的發散色階（紅綠色弱也分得出來）；底色壓暗讓白字可讀。
        private static Color HeatColor(float advantage)
        {
            Color attack = new Color(0.62f, 0.30f, 0.08f), middle = new Color(0.30f, 0.30f, 0.32f), defend = new Color(0.10f, 0.36f, 0.62f);
            return advantage < 0.5f ? Color.Lerp(attack, middle, advantage * 2f) : Color.Lerp(middle, defend, advantage * 2f - 1f);
        }

        private static string DescribeDefense(BVRBenchmarkDefense d)
        {
            if (d.doctrine != null) { return "抽象據點：" + d.doctrine.defName; }
            if (d.site != null) { return "抽象站點：" + d.site.defName; }
            return string.Join("\n", d.buildings.Select(b => b.thingDef.LabelCap + " x" + b.count))
                + (d.interceptor != null ? "\n攔截彈：" + d.interceptor.LabelCap : "");
        }

        private static string DescribeThreat(MissileBodyDef body)
        {
            BVRThreatModel t = BVRThreatModel.Build(body);
            return body.defName + $"\n世界速度 {t.speed:0.##}，射程 {t.range} 格\n截面 {t.signature.distanceLevel:0.##}，隱身 {t.signature.stealthLevel}，速度值 {t.signature.speed:0}，高度 {MissileWorldMotion.AltitudeLabel(t.signature.altitude)}\nCIWS 倍率 {t.signature.terminalInterceptFactor:0.##}";
        }

        // ---- 右側 ----

        private void DrawSide(Rect rect)
        {
            Widgets.DrawMenuSection(rect);
            Rect inner = rect.ContractedBy(10f);
            BVRBenchmarkDefense defense = def.defenses[selDefense];
            MissileBodyDef threat = def.threats[selThreat];
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(inner.x, inner.y, inner.width, 24f), BVRBenchmarkUtility.LabelOf(threat) + "  →  " + defense.label);
            float y = inner.y + 28f;
            float half = inner.width / 2f - 3f;
            if (Widgets.ButtonText(new Rect(inner.x, y, half, 26f), "結果與原因")) { tuneTab = false; }
            if (Widgets.ButtonText(new Rect(inner.x + half + 6f, y, half, 26f), "調整數值（" + BVRBenchmarkTuning.Changed.Count() + " 項已改）")) { tuneTab = true; }
            Widgets.DrawBox(new Rect(tuneTab ? inner.x + half + 6f : inner.x, y, half, 26f), 2);
            y += 34f;
            Rect content = new Rect(inner.x, y, inner.width, inner.yMax - y);
            if (tuneTab) { DrawTuning(content, defense, threat); } else { DrawDetail(content); }
        }

        private void DrawDetail(Rect rect)
        {
            BVRBenchmarkResult r = shown?.cells[selThreat, selDefense]?.result;
            if (r == null) { return; }
            float y = rect.y;
            void Line(string label, string value, string tip = null)
            {
                Rect row = new Rect(rect.x, y, rect.width, 22f);
                Widgets.Label(new Rect(row.x, y, rect.width * 0.48f, 22f), label);
                Widgets.Label(new Rect(row.x + rect.width * 0.48f, y, rect.width * 0.52f, 22f), value);
                if (tip != null) { TooltipHandler.TipRegion(row, tip); }
                y += 21f;
            }
            Line("突防率", r.LeakRate.ToStringPercent("0.0") + " ± " + r.LeakMargin.ToStringPercent("0.0"), "± 是 95% 信賴區間");
            Line("攔截彈 / CIWS 擊落", r.SamRate.ToStringPercent("0") + " / " + r.CiwsRate.ToStringPercent("0"));
            Line("整波全攔", r.CleanRate.ToStringPercent("0"));
            Line("偵測距離 / 預警", r.detectionTiles.ToString("0.0") + " 格 / " + (r.WarningTicks / GenDate.TicksPerHour).ToString("0.0") + " h");
            Line("首發命中率 / CIWS 每輪", (r.firstShotChance >= 0f ? r.firstShotChance.ToStringPercent("0") : "—") + " / " + r.ciwsChance.ToStringPercent("0"));
            Line("末端窗口", r.terminalWindow > 0 ? r.terminalWindow + " ticks（" + (r.terminalWindow / 60f).ToString("0.#") + " 秒）" : "—");
            Line("每枚耗彈 / 每擊落耗彈", r.ShotsPerTarget.ToString("0.00") + " / " + (r.ShotsPerKill >= 0f ? r.ShotsPerKill.ToString("0.00") : "—"));
            Line("成本比", r.CostRatio >= 0f ? r.CostRatio.ToString("0.00") : "—", "攔截彈市價 ÷ 擊落導彈市價。井內組裝的彈道導彈沒有市價，無法計算。");
            y += 6f;
            Widgets.Label(new Rect(rect.x, y, rect.width, 22f), "漏過攔截彈的原因（占全部來襲）");
            y += 24f;
            float total = Mathf.Max(1f, (float)r.trials * r.salvo);
            foreach (int i in Enumerable.Range(0, r.reasons.Length).Where(i => r.reasons[i] > 0).OrderByDescending(i => r.reasons[i]))
            {
                float share = r.reasons[i] / total;
                Rect row = new Rect(rect.x, y, rect.width, 20f);
                Rect bar = new Rect(rect.x + 130f, y + 3f, rect.width - 180f, 14f);
                Text.Font = GameFont.Tiny;
                Widgets.Label(new Rect(rect.x, y + 1f, 128f, 20f), ReasonLabels[i]);
                Widgets.DrawBoxSolid(bar, new Color(1f, 1f, 1f, 0.08f));
                Widgets.DrawBoxSolid(new Rect(bar.x, bar.y, bar.width * share, bar.height), new Color(0.80f, 0.45f, 0.15f));
                Widgets.Label(new Rect(bar.xMax + 6f, y + 1f, 44f, 20f), share.ToStringPercent("0"));
                TooltipHandler.TipRegion(row, ReasonAdvice[i]);
                y += 20f;
            }
            Text.Font = GameFont.Small;
            y += 8f;
            DrawCurve(new Rect(rect.x, y, rect.width, Mathf.Max(120f, rect.yMax - y)));
        }

        /// <summary>飽和曲線：齊射量 1–16 的突防率。灰線是基準。</summary>
        private void DrawCurve(Rect rect)
        {
            Widgets.Label(new Rect(rect.x, rect.y, rect.width, 22f), "飽和曲線：齊射量 → 突防率");
            Rect plot = new Rect(rect.x + 36f, rect.y + 28f, rect.width - 44f, rect.height - 50f);
            if (plot.height < 40f) { return; }
            Text.Font = GameFont.Tiny;
            for (int i = 0; i <= 4; i++)
            {
                float yy = plot.yMax - plot.height * i / 4f;
                Widgets.DrawBoxSolid(new Rect(plot.x, yy, plot.width, 1f), new Color(1f, 1f, 1f, 0.1f));
                Text.Anchor = TextAnchor.MiddleRight;
                Widgets.Label(new Rect(rect.x, yy - 9f, 32f, 18f), (i * 25) + "%");
            }
            Text.Anchor = TextAnchor.UpperCenter;
            foreach (int n in new[] { 1, 4, 8, 12, 16 }) { Widgets.Label(new Rect(Point(plot, n, 0f).x - 15f, plot.yMax + 2f, 30f, 18f), n.ToString()); }
            Text.Anchor = TextAnchor.UpperLeft;
            if (baseCurve != null && baseCurve != curve) { DrawLine(plot, baseCurve, new Color(0.6f, 0.6f, 0.6f)); }
            DrawLine(plot, curve, new Color(0.35f, 0.65f, 1f));
            foreach ((int salvo, float leak) in curve)
            {
                Vector2 p = Point(plot, salvo, leak);
                Rect dot = new Rect(p.x - 2.5f, p.y - 2.5f, 5f, 5f);
                Widgets.DrawBoxSolid(dot, new Color(0.35f, 0.65f, 1f));
                TooltipHandler.TipRegion(dot.ExpandedBy(6f), salvo + " 枚：突防 " + leak.ToStringPercent("0.0"));
            }
            Text.Font = GameFont.Small;
        }

        private static Vector2 Point(Rect plot, int salvo, float leak)
            => new Vector2(plot.x + plot.width * (salvo - 1) / (CurveMax - 1f), plot.yMax - plot.height * leak);

        private static void DrawLine(Rect plot, List<(int salvo, float leak)> points, Color color)
        {
            for (int i = 1; i < points.Count; i++)
            {
                Widgets.DrawLine(Point(plot, points[i - 1].salvo, points[i - 1].leak), Point(plot, points[i].salvo, points[i].leak), color, 2f);
            }
        }

        // ---- 調整 ----

        private void DrawTuning(Rect rect, BVRBenchmarkDefense defense, MissileBodyDef threat)
        {
            float third = (rect.width - 12f) / 2f;
            if (Widgets.ButtonText(new Rect(rect.x, rect.y, third, 26f), "複製改過的數值"))
            {
                string text = BVRBenchmarkTuning.Export();
                GUIUtility.systemCopyBuffer = text;
                Messages.Message(text.NullOrEmpty() ? "沒有改過的數值。" : "已複製到剪貼簿，可照著改 XML。", MessageTypeDefOf.TaskCompletion, historical: false);
            }
            if (Widgets.ButtonText(new Rect(rect.x + third + 12f, rect.y, third, 26f), "全部還原"))
            {
                BVRBenchmarkTuning.ResetAll();
                buffers.Clear();
                Recompute();
            }
            Text.Font = GameFont.Tiny;
            GUI.color = Color.gray;
            Widgets.Label(new Rect(rect.x, rect.y + 30f, rect.width, 34f), "會立即改到目前這局遊戲的 Def，重開遊戲即還原。");
            GUI.color = Color.white;
            Text.Font = GameFont.Small;

            List<BVRTunable> fields = BVRBenchmarkTuning.For(defense, threat);
            const float rowHeight = 26f, headerHeight = 28f;
            float height = fields.Count * rowHeight + fields.Select(f => f.group).Distinct().Count() * headerHeight;
            Rect outer = new Rect(rect.x, rect.y + 54f, rect.width, rect.height - 54f);
            Rect view = new Rect(0f, 0f, outer.width - 18f, height);
            Widgets.BeginScrollView(outer, ref tuneScroll, view);
            float y = 0f;
            string group = null;
            bool changed = false;
            foreach (BVRTunable f in fields)
            {
                if (f.group != group)
                {
                    group = f.group;
                    GUI.color = new Color(0.75f, 0.85f, 1f);
                    Widgets.Label(new Rect(0f, y + 5f, view.width, 22f), group);
                    GUI.color = Color.white;
                    y += headerHeight;
                }
                changed |= DrawTunable(new Rect(0f, y, view.width, rowHeight), f);
                y += rowHeight;
            }
            Widgets.EndScrollView();
            if (changed) { Recompute(); }
        }

        private bool DrawTunable(Rect row, BVRTunable f)
        {
            float before = f.Value;
            if (f.Changed) { GUI.color = new Color(1f, 0.8f, 0.4f); }
            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(row.x + 6f, row.y, row.width - 190f, row.height), f.field.Name + (f.Changed ? "（原 " + BVRTunable.Format(f.original) + "）" : ""));
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Small;
            GUI.color = Color.white;
            TooltipHandler.TipRegion(new Rect(row.x, row.y, row.width - 190f, row.height), f.defName + (f.typeName != null ? " / " + f.typeName : "") + " / " + f.field.Name);
            float x = row.xMax - 182f;
            bool stepped = false;
            if (Widgets.ButtonText(new Rect(x, row.y + 1f, 26f, 24f), "-")) { f.Value = before - f.step; stepped = true; }
            string text = buffers.TryGetValue(f, out string buffer) ? buffer : BVRTunable.Format(before);
            string typed = Widgets.TextField(new Rect(x + 28f, row.y + 1f, 70f, 24f), text);
            if (Widgets.ButtonText(new Rect(x + 100f, row.y + 1f, 26f, 24f), "+")) { f.Value = before + f.step; stepped = true; }
            if (f.Changed && Widgets.ButtonText(new Rect(x + 130f, row.y + 1f, 50f, 24f), "還原")) { f.Value = f.original; stepped = true; }
            if (stepped) { buffers.Remove(f); }
            else if (typed != text)
            {
                buffers[f] = typed;
                if (float.TryParse(typed, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)) { f.Value = parsed; }
            }
            return Mathf.Abs(f.Value - before) > 0.00001f;
        }
    }
}

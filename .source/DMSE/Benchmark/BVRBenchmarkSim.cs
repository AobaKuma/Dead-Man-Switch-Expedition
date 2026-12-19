using System;
using System.Collections.Generic;
using Fortified;
using UnityEngine;

namespace DMSE
{
    /// <summary>一次量測的條件。</summary>
    public struct BVRBenchmarkScenario
    {
        /// <summary>同一目標的來襲導彈數。</summary>
        public int salvo;
        /// <summary>相鄰兩枚抵達時間的間隔（ticks）。</summary>
        public int spacingTicks;
        /// <summary>發射點距離（格）；超過導彈射程時以射程為準。</summary>
        public float launchTiles;
        public int trials;
        public int seed;

        public static BVRBenchmarkScenario Default => new BVRBenchmarkScenario { salvo = 4, spacingTicks = 30, launchTiles = 40f, trials = 300, seed = 1 };
    }

    /// <summary>導彈沒被世界層攔下的主因：指出該調哪一類數值。</summary>
    public enum BVRLeakReason
    {
        /// <summary>從頭到尾沒被雷達看到。</summary>
        Undetected,
        /// <summary>沒有火控能打：高度在射高外，或一直在火控距離外。</summary>
        OutOfEnvelope,
        /// <summary>火力通道全滿。</summary>
        NoChannel,
        /// <summary>攔截彈用完，或沒有發射架。</summary>
        NoAmmo,
        /// <summary>鎖定完成，但發射架都在冷卻。</summary>
        LauncherCooldown,
        /// <summary>鎖定或會合來不及。</summary>
        NoTime,
        /// <summary>被箔條拖到來不及。</summary>
        Jammed,
        /// <summary>識破為誘餌，主動放行。</summary>
        DecoyIgnored,
        /// <summary>打過，但都沒命中。</summary>
        Missed,
        /// <summary>會合點一直不在攔截彈的接戰距離內。</summary>
        OutOfRange,
        Count,
    }

    public class BVRBenchmarkResult
    {
        public int trials;
        public int salvo;
        public int cleanTrials;
        public long samKills;
        public long ciwsKills;
        public long leaks;
        public long shots;
        public double leakSquares;
        public long detected;
        public double warningTicks;
        public readonly long[] reasons = new long[(int)BVRLeakReason.Count];
        public float detectionTiles;
        /// <summary>第一發攔截彈的命中率；沒開過火時為 -1。</summary>
        public float firstShotChance = -1f;
        /// <summary>第一座 CIWS 每輪連射的命中率。</summary>
        public float ciwsChance;
        /// <summary>單枚來襲時的末端窗口（ticks，已依速度縮短）；沒有 CIWS 時為 0。</summary>
        public int terminalWindow;
        public float threatCost;
        public float interceptorCost;

        private double Targets => Math.Max(1.0, (double)trials * salvo);
        /// <summary>突防率：落地的導彈比例。</summary>
        public float LeakRate => (float)(leaks / Targets);
        public float SamRate => (float)(samKills / Targets);
        public float CiwsRate => (float)(ciwsKills / Targets);
        /// <summary>整波全部攔下的機率。</summary>
        public float CleanRate => trials > 0 ? (float)cleanTrials / trials : 0f;
        public float ShotsPerTarget => (float)(shots / Targets);
        /// <summary>每擊落一枚平均用幾發攔截彈；世界層沒有擊落時為 -1。</summary>
        public float ShotsPerKill => samKills > 0 ? (float)shots / samKills : -1f;
        /// <summary>平均預警時間（ticks）：第一次看到到抵達。</summary>
        public float WarningTicks => detected > 0 ? (float)(warningTicks / detected) : 0f;
        /// <summary>防守方花的攔截彈市價 ÷ 擊落導彈的市價；小於 1 對防守方划算。-1 = 無法計算。</summary>
        public float CostRatio => samKills > 0 && threatCost > 0f && interceptorCost > 0f ? shots * interceptorCost / (samKills * threatCost) : -1f;

        /// <summary>突防率的 95% 信賴區間半寬（以每次試驗為單位：同一波的導彈並不獨立）。</summary>
        public float LeakMargin
        {
            get
            {
                if (trials < 2) { return 1f; }
                double mean = (double)leaks / trials;
                double variance = Math.Max(0.0, (leakSquares - trials * mean * mean) / (trials - 1));
                return (float)(1.96 * Math.Sqrt(variance / trials) / salvo);
            }
        }
    }

    /// <summary>
    /// 攔截流程的快速模擬：重演 WorldComponent_AirDefenseNetwork 的掃描（偵測→鎖定→發射→結算）與 CompTerminalCIWS 的連射。
    /// 命中率、鎖定時間、偵測距離與誘餌識別一律呼叫 FFF 的正式公式，不另抄一份；不生成任何世界物件。
    /// 沒有模擬的部分見 docs/防空攔截量化工具.md §5。
    /// </summary>
    public class BVRBenchmarkSim
    {
        private struct Missile
        {
            public int arrive;
            public bool dead;
            public bool seen;
            public int lockUntil;
            public int lockDelay;
            public int chaffLeft;
            public int resolveTick;
            public float chance;
            public float meetTiles;
            public int shots;
            public bool decoyRolled;
            public bool decoyKnown;
            public int aimLauncher;   // 人工瞄準中的發射架編號 + 1；0 = 沒有
            public int aimUntil;
            public int aimLast;
            public BVRLeakReason blocked;
        }

        private struct Gun
        {
            public int cooldownUntil;
            public int shotsLeft;
            public int nextShot;
            public int target;
            public float fuel;
        }

        private sealed class Wave
        {
            public int impact;
            public readonly List<int> targets = new List<int>();
        }

        private readonly BVRDefenseModel defense;
        private readonly BVRThreatModel threat;
        private readonly BVRBenchmarkScenario scenario;
        private readonly AirDefenseTuningDef tuning = AirDefenseTuningDef.Current;
        private readonly Missile[] missiles;
        private readonly int[] stock;
        private readonly int[] launcherReady;
        private readonly int[] launcherHeld;   // 操作員正在瞄準別枚，到這個 tick 為止
        private readonly Gun[] guns;
        private readonly List<int> leakers = new List<int>();
        private readonly List<Wave> waves = new List<Wave>();
        private readonly float ticksPerTile;
        private readonly float detectionTiles;
        private readonly int travelTicks;
        private readonly float closingPerTick;
        private readonly float ciwsMultiplier;
        private readonly bool anyEnvelope;
        private ulong rng;

        public readonly BVRBenchmarkResult result;

        public BVRBenchmarkSim(BVRDefenseModel defense, BVRThreatModel threat, BVRBenchmarkScenario scenario)
        {
            this.defense = defense;
            this.threat = threat;
            this.scenario = scenario;
            missiles = new Missile[Mathf.Max(1, scenario.salvo)];
            stock = new int[defense.launchers.Count];
            launcherReady = new int[defense.launchers.Count];
            launcherHeld = new int[defense.launchers.Count];
            guns = new Gun[defense.ciws.Count];
            ticksPerTile = tuning.ticksPerTileAtSpeed1 / Mathf.Max(0.01f, threat.speed);
            detectionTiles = defense.DetectionRange(threat.signature);
            float launch = threat.range > 0 ? Mathf.Min(scenario.launchTiles, threat.range) : scenario.launchTiles;
            travelTicks = Mathf.Max(1, Mathf.CeilToInt(launch * ticksPerTile));
            closingPerTick = (threat.speed + defense.interceptorSpeed * tuning.interceptorSpeedMultiplier) / tuning.ticksPerTileAtSpeed1;
            ciwsMultiplier = Mathf.Max(0f, threat.signature.terminalInterceptFactor) * Mathf.Max(0f, FFF_AerospaceMod.Settings?.ciwsInterceptMultiplier ?? 1f);
            foreach (CompProperties_FireControlRadar fc in defense.fireControls)
            {
                if (fc.InAltitudeEnvelope(threat.signature.altitude)) { anyEnvelope = true; }
            }
            result = new BVRBenchmarkResult
            {
                salvo = missiles.Length,
                detectionTiles = detectionTiles,
                threatCost = threat.cost,
                interceptorCost = defense.interceptorCost,
                ciwsChance = defense.ciws.Count > 0 ? GunChance(0) : 0f,
                terminalWindow = TerminalWindow(),
            };
        }

        public static BVRBenchmarkResult Run(BVRDefenseModel defense, BVRThreatModel threat, BVRBenchmarkScenario scenario)
        {
            var sim = new BVRBenchmarkSim(defense, threat, scenario);
            for (int i = 0; i < scenario.trials; i++) { sim.Trial(i); }
            return sim.result;
        }

        /// <summary>突防率不超過 <paramref name="maxLeak"/> 的最大齊射量（0 = 一枚都擋不住；到上限時回傳 <paramref name="limit"/>）。</summary>
        public static int Capacity(BVRDefenseModel defense, BVRThreatModel threat, BVRBenchmarkScenario scenario, float maxLeak = 0.1f, int limit = 32)
        {
            bool Holds(int salvo)
            {
                BVRBenchmarkScenario s = scenario;
                s.salvo = salvo;
                return Run(defense, threat, s).LeakRate <= maxLeak;
            }
            if (!Holds(1)) { return 0; }
            int lo = 1, hi = 2;
            while (hi < limit && Holds(hi)) { lo = hi; hi *= 2; }
            if (hi >= limit)
            {
                if (Holds(limit)) { return limit; }
                hi = limit;
            }
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (Holds(mid)) { lo = mid; } else { hi = mid; }
            }
            return lo;
        }

        // ---- 亂數：第 n 次試驗永遠用同一個種子，調數值前後的差異不會被抽樣雜訊蓋掉 ----

        private float Next()
        {
            rng ^= rng << 13;
            rng ^= rng >> 7;
            rng ^= rng << 17;
            return (rng >> 40) / (float)(1 << 24);
        }

        private bool Roll(float chance) => Next() < chance;

        public void Trial(int index)
        {
            rng = (((ulong)(uint)scenario.seed << 32) | (uint)(index + 1)) * 0x9E3779B97F4A7C15UL | 1UL;
            for (int i = 0; i < 4; i++) { Next(); }
            int scan = Mathf.Max(1, tuning.scanIntervalTicks);
            // 掃描相位隨機：導彈進入偵測圈的時刻不會剛好對齊掃描。
            int first = travelTicks + (int)(Next() * scan);
            for (int i = 0; i < missiles.Length; i++)
            {
                missiles[i] = new Missile { arrive = first + i * scenario.spacingTicks, lockUntil = -1, resolveTick = -1, chaffLeft = threat.chaff, blocked = BVRLeakReason.Undetected };
            }
            for (int i = 0; i < stock.Length; i++) { stock[i] = defense.launchers[i].stock; launcherReady[i] = 0; launcherHeld[i] = -1; }

            WorldPhase(scan, first);
            leakers.Clear();
            for (int i = 0; i < missiles.Length; i++) { if (!missiles[i].dead) { leakers.Add(i); } }
            int leaked = TerminalPhase();
            result.trials++;
            result.leaks += leaked;
            result.leakSquares += (double)leaked * leaked;
            if (leaked == 0) { result.cleanTrials++; }
        }

        // ---- 世界層 ----

        private void WorldPhase(int scan, int first)
        {
            if (detectionTiles > 0f)
            {
                int last = missiles[missiles.Length - 1].arrive;
                // 第一枚進入偵測圈之前什麼都不會發生。
                int start = Mathf.Max(0, first - Mathf.CeilToInt(detectionTiles * ticksPerTile));
                start -= start % scan;
                for (int now = start; now <= last; now += scan)
                {
                    ResolveDue(now);
                    bool live = false;
                    for (int i = 0; i < missiles.Length; i++)
                    {
                        if (missiles[i].dead || missiles[i].arrive <= now) { continue; }
                        live = true;
                        if (now >= missiles[i].arrive - travelTicks) { Scan(ref missiles[i], now); }
                    }
                    if (!live) { break; }
                }
                ResolveDue(int.MaxValue);
            }
            for (int i = 0; i < missiles.Length; i++)
            {
                if (missiles[i].dead) { continue; }
                result.reasons[(int)(missiles[i].shots > 0 ? BVRLeakReason.Missed : missiles[i].blocked)]++;
            }
        }

        private void ResolveDue(int now)
        {
            while (true)
            {
                int next = -1;
                for (int i = 0; i < missiles.Length; i++)
                {
                    if (missiles[i].resolveTick >= 0 && missiles[i].resolveTick <= now
                        && (next < 0 || missiles[i].resolveTick < missiles[next].resolveTick)) { next = i; }
                }
                if (next < 0) { return; }
                int tick = missiles[next].resolveTick;
                missiles[next].resolveTick = -1;
                if (missiles[next].dead) { continue; }
                float chance = missiles[next].chance;
                if (Roll(chance)) { Kill(ref missiles[next]); }
                // 空爆：會合點附近、飛往同一目標的其他導彈各擲一次。
                int rolls = defense.extraRolls;
                for (int j = 0; j < missiles.Length && rolls > 0; j++)
                {
                    if (j == next || missiles[j].dead || missiles[j].arrive <= tick || tick < missiles[j].arrive - travelTicks) { continue; }
                    if (Mathf.Abs((missiles[j].arrive - tick) / ticksPerTile - missiles[next].meetTiles) > tuning.airburstRadiusTiles) { continue; }
                    rolls--;
                    if (Roll(chance)) { Kill(ref missiles[j]); }
                }
            }
        }

        private void Kill(ref Missile m)
        {
            m.dead = true;
            m.lockUntil = -1;
            result.samKills++;
        }

        private int ChannelsInUse()
        {
            int n = 0;
            for (int i = 0; i < missiles.Length; i++)
            {
                // 主目標被別發空爆擊落時，自己的攔截彈仍占用通道直到結算。
                if (missiles[i].resolveTick >= 0 || (!missiles[i].dead && missiles[i].lockUntil >= 0)) { n++; }
            }
            return n;
        }

        private bool Armed()
        {
            for (int i = 0; i < stock.Length; i++) { if (stock[i] > 0) { return true; } }
            return false;
        }

        private static void Block(ref Missile m, BVRLeakReason reason)
        {
            m.lockUntil = -1;
            m.blocked = reason;
        }

        private void Scan(ref Missile m, int now)
        {
            if (now < m.lockDelay) { return; }
            int eta = m.arrive - now;
            float tiles = eta / ticksPerTile;
            if (tiles > detectionTiles) { m.lockUntil = -1; return; }
            if (!m.seen)
            {
                m.seen = true;
                m.blocked = BVRLeakReason.NoTime;
                result.detected++;
                result.warningTicks += eta;
            }
            // 箔條：斷鎖後引擎在同一次掃描就重新鎖定，再等延遲期過去。
            if (m.chaffLeft > 0 && m.lockUntil >= 0 && threat.jam > 0f)
            {
                m.chaffLeft--;
                if (Roll(Mathf.Clamp01(tuning.chaffBreakChance * threat.jam)))
                {
                    Block(ref m, BVRLeakReason.Jammed);
                    m.lockDelay = now + tuning.chaffLockDelayTicks;
                }
            }
            if (m.resolveTick >= 0) { return; }
            if (!anyEnvelope) { Block(ref m, BVRLeakReason.OutOfEnvelope); return; }
            if (m.decoyKnown) { Block(ref m, BVRLeakReason.DecoyIgnored); return; }

            CompProperties_FireControlRadar radar = null;
            float radarChance = -1f;
            foreach (CompProperties_FireControlRadar fc in defense.fireControls)
            {
                if (eta > fc.maxRangeTicks || !fc.InAltitudeEnvelope(threat.target.altitude) || !fc.Covers(threat.target.domain)) { continue; }
                float c = CompFireControlRadar.ComputeHitChance(fc, threat.target, eta);
                if (c > radarChance) { radar = fc; radarChance = c; }
            }
            if (radar == null) { Block(ref m, BVRLeakReason.OutOfEnvelope); return; }
            if (!Armed()) { Block(ref m, BVRLeakReason.NoAmmo); return; }
            // 接戰距離：還沒鎖定時看鎖定完成時發射的會合點，已鎖完看現在；鎖定中不重判（同引擎的 WithinReach）。
            if (m.lockUntil <= now && !(m.lockUntil >= 0 && InReach(eta))
                && !InReach(eta - CompFireControlRadar.LockOnTicksFor(radar, threat.target)))
            {
                // 卡在冷卻、通道或箔條時主因不變；會合不了是來不及，其餘才是距離不合。
                bool earlier = m.blocked == BVRLeakReason.LauncherCooldown || m.blocked == BVRLeakReason.NoChannel || m.blocked == BVRLeakReason.Jammed;
                Block(ref m, earlier ? m.blocked : Solvable(eta - CompFireControlRadar.LockOnTicksFor(radar, threat.target)) ? BVRLeakReason.OutOfRange : BVRLeakReason.NoTime);
                return;
            }
            if (m.lockUntil < 0)
            {
                if (ChannelsInUse() >= defense.channels) { m.blocked = BVRLeakReason.NoChannel; return; }
                m.lockUntil = now + CompFireControlRadar.LockOnTicksFor(radar, threat.target);
                if (m.blocked != BVRLeakReason.Jammed) { m.blocked = BVRLeakReason.NoTime; }
                return;
            }
            if (m.lockUntil > now) { return; }
            if (threat.decoy && !m.decoyRolled)
            {
                m.decoyRolled = true;
                m.decoyKnown = Roll(DecoyDiscrimination.BaseChance(radar, threat.fidelity));
                if (m.decoyKnown) { Block(ref m, BVRLeakReason.DecoyIgnored); return; }
            }
            int launcher = -1;
            for (int i = 0; i < stock.Length; i++)
            {
                if (stock[i] <= 0 || now < launcherReady[i]) { continue; }
                if (now <= launcherHeld[i] && m.aimLauncher != i + 1) { continue; }
                if (launcher < 0 || launcherReady[i] < launcherReady[launcher]) { launcher = i; }
            }
            if (launcher < 0) { m.blocked = BVRLeakReason.LauncherCooldown; return; } // 鎖定保留，通道也一直占著
            int flight = Mathf.Max(1, Mathf.CeilToInt(tiles / closingPerTick));
            if (flight >= eta - tuning.minInterceptMarginTicks)
            {
                // 等發射架等到來不及，主因仍是冷卻。
                Block(ref m, m.blocked == BVRLeakReason.LauncherCooldown ? BVRLeakReason.LauncherCooldown : BVRLeakReason.NoTime);
                return;
            }
            if (!InReach(eta)) { return; } // 鎖定完成但還沒進入接戰距離：保留鎖定
            // 人工瞄準：持續追蹤滿 aimTicks 才發射（砲頭轉向的 1–2 秒不計）。
            int aim = defense.launchers[launcher].aim;
            if (aim > 0)
            {
                int scan = Mathf.Max(1, tuning.scanIntervalTicks);
                if (m.aimLauncher != launcher + 1 || now - m.aimLast > scan) { m.aimLauncher = launcher + 1; m.aimUntil = now + aim; }
                m.aimLast = now;
                launcherHeld[launcher] = now + scan;
                if (now < m.aimUntil) { return; }
                m.aimLauncher = 0;
            }
            stock[launcher]--;
            launcherReady[launcher] = now + defense.launchers[launcher].cooldown;
            m.lockUntil = -1;
            m.chance = Mathf.Clamp01(radarChance * defense.hitFactor + defense.hitBonus);
            m.resolveTick = now + flight;
            m.meetTiles = (eta - flight) / ticksPerTile;
            m.shots++;
            result.shots++;
            if (result.firstShotChance < 0f) { result.firstShotChance = m.chance; }
        }

        /// <summary>目標還剩 <paramref name="eta"/> ticks 抵達時發射，會合點是否在攔截彈的接戰距離內。</summary>
        private bool InReach(int eta)
        {
            if (defense.minEngageTiles <= 0f && defense.maxEngageTiles <= 0f) { return true; }
            if (!Solvable(eta)) { return false; }
            float meet = (eta - FlightTicks(eta)) / ticksPerTile;
            return meet >= defense.minEngageTiles && (defense.maxEngageTiles <= 0f || meet <= defense.maxEngageTiles);
        }

        private int FlightTicks(int eta) => Mathf.Max(1, Mathf.CeilToInt(eta / ticksPerTile / closingPerTick));

        private bool Solvable(int eta) => FlightTicks(eta) < eta - tuning.minInterceptMarginTicks;

        // ---- 末端（地圖層 CIWS） ----

        /// <summary>取最大的 CIWS 窗口再依速度縮短，與 MapComponent_AirDefense.TerminalWindowTicks 相同（單兵防空不算）。</summary>
        private int TerminalWindow()
        {
            int max = 0;
            foreach (BVRDefenseModel.Ciws gun in defense.ciws) { max = Mathf.Max(max, gun.props.terminalWindowTicks); }
            return TerminalTiming.CiwsWindow(max, threat.signature.speed);
        }

        private float GunChance(int gun) => Mathf.Clamp01(defense.ciws[gun].props.interceptChance * ciwsMultiplier);

        private int TerminalPhase()
        {
            if (leakers.Count == 0 || guns.Length == 0) { return leakers.Count; }
            int window = result.terminalWindow;
            for (int i = 0; i < guns.Length; i++)
            {
                guns[i] = new Gun { fuel = defense.ciws[i].fuel, target = -1 };
            }
            waves.Clear();
            int nextLeaker = 0, hits = 0;
            int now = missiles[leakers[0]].arrive;
            while (nextLeaker < leakers.Count || waves.Count > 0)
            {
                while (nextLeaker < leakers.Count && missiles[leakers[nextLeaker]].arrive <= now) { Register(leakers[nextLeaker++], now, window); }
                for (int i = waves.Count - 1; i >= 0; i--)
                {
                    if (waves[i].impact <= now) { hits += waves[i].targets.Count; waves.RemoveAt(i); }
                }
                for (int i = 0; i < guns.Length; i++) { Fire(ref guns[i], i, now); }
                waves.RemoveAll(w => w.targets.Count == 0);

                // 跳到下一個會有事發生的 tick。
                int next = int.MaxValue;
                if (nextLeaker < leakers.Count) { next = missiles[leakers[nextLeaker]].arrive; }
                foreach (Wave w in waves) { next = Mathf.Min(next, w.impact); }
                for (int i = 0; i < guns.Length; i++)
                {
                    if (guns[i].shotsLeft > 0) { next = Mathf.Min(next, guns[i].nextShot); }
                    else if (waves.Count > 0 && guns[i].fuel >= defense.ciws[i].props.fuelPerShot) { next = Mathf.Min(next, guns[i].cooldownUntil); }
                }
                if (next == int.MaxValue) { break; }
                now = Mathf.Max(now + 1, next);
            }
            return hits;
        }

        private void Register(int id, int now, int window)
        {
            int impact = now + window;
            Wave wave = waves.Find(w => Mathf.Abs(w.impact - impact) <= tuning.waveMergeTicks);
            if (wave == null)
            {
                wave = new Wave { impact = impact };
                waves.Add(wave);
            }
            else
            {
                wave.impact = Mathf.Max(now + 1, Mathf.Min(wave.impact, impact) - tuning.windowPenaltyPerExtraTarget);
            }
            wave.targets.Add(id);
        }

        private void Fire(ref Gun gun, int index, int now)
        {
            CompProperties_TerminalCIWS props = defense.ciws[index].props;
            if (gun.shotsLeft <= 0)
            {
                if (now < gun.cooldownUntil || gun.fuel < props.fuelPerShot) { return; }
                Wave soonest = null;
                foreach (Wave w in waves)
                {
                    if (w.targets.Count > 0 && (soonest == null || w.impact < soonest.impact)) { soonest = w; }
                }
                if (soonest == null) { return; }
                gun.shotsLeft = Mathf.Max(1, props.shotsPerBurst);
                gun.target = soonest.targets[0];
            }
            else if (now < gun.nextShot) { return; }

            int target = gun.target;
            Wave wave = waves.Find(w => w.targets.Contains(target));
            if (wave == null || gun.fuel < props.fuelPerShot) { EndBurst(ref gun, props, now); return; }
            gun.fuel -= props.fuelPerShot;
            gun.shotsLeft--;
            gun.nextShot = now + Mathf.Max(1, props.ticksBetweenShots);
            if (gun.shotsLeft > 0) { return; }
            if (Roll(GunChance(index)))
            {
                wave.targets.Remove(target);
                result.ciwsKills++;
            }
            EndBurst(ref gun, props, now);
        }

        private static void EndBurst(ref Gun gun, CompProperties_TerminalCIWS props, int now)
        {
            gun.shotsLeft = 0;
            gun.target = -1;
            gun.cooldownUntil = now + props.cooldownTicks;
        }
    }
}

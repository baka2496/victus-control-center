using System;

namespace VictusQuiet
{
    public sealed class FanSample
    {
        public readonly double ZoneC, GpuC, CpuLoad, GpuLoad;
        public readonly int Fan1, Fan2;
        public FanSample(double zone, double gpu, double cpuLoad, double gpuLoad, int fan1, int fan2)
        { ZoneC = zone; GpuC = gpu; CpuLoad = cpuLoad; GpuLoad = gpuLoad; Fan1 = fan1; Fan2 = fan2; }
        public bool Valid
        {
            get { return ZoneC >= 10 && ZoneC <= 115 && GpuC >= 10 && GpuC <= 110
                && Fan1 >= 0 && Fan1 <= 80 && Fan2 >= 0 && Fan2 <= 80; }
        }
    }
    public interface IQuietDevice : IDisposable
    {
        FanSample Read();
        // Level is in BIOS units of about 100 RPM; only levels that pass FanLevels.Writable are accepted.
        void ApplyLevel(int level);
        void RestoreAutomatic();
    }
    public interface IRecoveryGuard : IDisposable
    {
        bool WasRecovered { get; }
        void Begin();
        // limitSeconds 0 = no time limit (boost); otherwise the guard restores after that many seconds.
        void Arm(int limitSeconds);
        void Pulse();
        void Complete();
    }
    public enum CoolingMode { Automatic, Quiet, RecoveryFailed }
    public enum CurvePreset { Balanced = 0, Silent = 1, Cool = 2 }

    public static class FanLevels
    {
        // The fastest choice is what these fans really reach. Every settled boost in the user's log
        // (2026-11-21 to 2026-12-23) ran at 4500-4800 RPM, usually 4600/4700, although 5000 was ordered.
        public const int Minimum = 18, Maximum = 47, Quiet = 18;
        // The order for full speed stays what it always was, so strong cooling is not weakened.
        public const int FullSpeed = 50;
        public static int Order(int level) { return level >= Maximum ? FullSpeed : level; }
        public static bool Writable(int order) { return order >= Minimum && order <= FullSpeed; }
        // At or above this level the fans run faster than the firmware's hand-off speed: no temperature,
        // load or time limits apply, because the change can only add cooling.
        public const int BoostFrom = 33;
        public const int LowSpeedSeconds = 300;
        public static bool IsBoost(int level) { return level >= BoostFrom; }
        public static int Rpm(int level) { return level * 100; }

        // Quiet curve: while a low speed runs, warmth raises the fans a little instead of handing the whole
        // machine back to the louder firmware control. Only these hard limits end low speed for temperature.
        public const int HandBackZone = 85, HandBackGpu = 78;
        // Immediate hard limit without debounce for sudden severe heat.
        public const int InstantHandBackZone = 90, InstantHandBackGpu = 82;
        // Starting (and renewing a five-minute round) needs a little margin below the hard limits.
        // Only temperature matters: load is shown in the panel but never blocks or ends a low speed.
        public const int StartZone = 82, StartGpu = 75;
        // Auto-resume threshold after a temporary thermal hand-back.
        public const int ResumeZone = 72, ResumeGpu = 67;
        // The quiet curve never goes above this; faster than that is boost territory.
        public const int LowCeiling = 32;
        // Quiet curve timing, chosen by replaying 216.8 hours of the user's own log (docs/fan-calm.md):
        // the curve follows the average of the last 90 seconds, so short bursts no longer move the fans,
        // and it slows down only after 60 seconds of staying at least 3°C below the current step.
        // The hard limits above never use the average, and the hottest step still answers in 6 seconds.
        public const int AverageSeconds = 90, CoolDownSeconds = 60, RiseSeconds = 6;
        public const double CoolDownMargin = 3;
        public static double EffectiveTemp(double zone, double gpu) { return Math.Max(zone, gpu + 5); }
        public static int[] CurveThresholds(CurvePreset preset)
        {
            if (preset == CurvePreset.Silent) return new int[] { 68, 73, 77, 80 };
            if (preset == CurvePreset.Cool) return new int[] { 60, 65, 70, 75 };
            return new int[] { 65, 70, 74, 78 };
        }
        public static int[] CurveSteps { get { return new int[] { 22, 26, 29, 32 }; } }
        public static string PresetName(CurvePreset preset)
        {
            if (preset == CurvePreset.Silent) return "最安靜";
            if (preset == CurvePreset.Cool) return "涼一點";
            return "平衡";
        }
        // Lowest level the temperature allows right now (0 = no floor). GPU counts 5°C hotter than ACPI.
        public static int CurveFloor(double zone, double gpu) { return CurveFloor(zone, gpu, CurvePreset.Balanced); }
        public static int CurveFloor(double zone, double gpu, CurvePreset preset) { return CurveFloorAt(EffectiveTemp(zone, gpu), preset); }
        public static int CurveFloorAt(double t, CurvePreset preset)
        {
            int[] steps = CurveThresholds(preset);
            if (t >= steps[3]) return 32;
            if (t >= steps[2]) return 29;
            if (t >= steps[1]) return 26;
            if (t >= steps[0]) return 22;
            return 0;
        }
        // Why a low-speed level cannot start now, or null when it can.
        public static string LowSpeedBlocker(FanSample sample)
        {
            if (sample == null || !sample.Valid) return "還讀不到溫度，暫時不能用安靜模式。";
            if (sample.ZoneC >= StartZone) return "主機 " + sample.ZoneC.ToString("0") + "°C 太熱，降到 " + StartZone + "°C 以下才能安靜。";
            if (sample.GpuC >= StartGpu) return "顯示卡 " + sample.GpuC.ToString("0") + "°C 太熱，降到 " + StartGpu + "°C 以下才能安靜。";
            return null;
        }
    }

    // Average temperature over the last few seconds of polls.
    public sealed class RecentAverage
    {
        readonly System.Collections.Generic.Queue<double[]> samples = new System.Collections.Generic.Queue<double[]>();
        readonly double window;
        double sum;
        public RecentAverage(double windowSeconds) { window = windowSeconds; }
        public void Clear() { samples.Clear(); sum = 0; }
        public double Add(double now, double value)
        {
            samples.Enqueue(new double[] { now, value }); sum += value;
            while (samples.Peek()[0] <= now - window) sum -= samples.Dequeue()[1];
            return sum / samples.Count;
        }
    }

    public sealed class QuietSession
    {
        readonly IQuietDevice device;
        readonly IRecoveryGuard recovery;
        readonly Func<double> seconds;
        double began, lastWrite, levelSince, lastPulse;
        double hotSince = -1, curveRiseSince = -1, topRiseSince = -1, coolSince = -1;
        readonly RecentAverage recent = new RecentAverage(FanLevels.AverageSeconds);
        int thermalFloor;
        int autoResumeLevel;
        // Level actually written to the fans: TargetLevel, raised by the quiet curve when warm.
        public int Level { get; private set; }
        public CoolingMode Mode { get; private set; }
        public bool NeedsRecovery { get; private set; }
        public FanSample Latest { get; private set; }
        public string Status { get; private set; }
        public int TargetLevel { get; private set; }
        public bool AutoQuiet { get; set; }
        // Set when the user picks automatic themselves; only another explicit choice (Enable) clears it.
        public bool StayAutomatic { get; private set; }
        // Automatic only for now: quiet comes back by itself once it is cool enough.
        public bool WaitingToResume { get { return Mode == CoolingMode.Automatic && AutoQuiet && !StayAutomatic; } }
        public CurvePreset Preset { get; set; }
        // 1 for the first five-minute low-speed round, +1 each time it renews automatically.
        public int Round { get; private set; }
        public bool TimeLimited { get { return Mode == CoolingMode.Quiet && !FanLevels.IsBoost(TargetLevel); } }
        public int RemainingSeconds { get { return TimeLimited ? Math.Max(0, FanLevels.LowSpeedSeconds - (int)(seconds() - began)) : 0; } }
        public QuietSession(IQuietDevice device, IRecoveryGuard recovery, Func<double> monotonicSeconds)
        {
            this.device = device; this.recovery = recovery; seconds = monotonicSeconds;
            Mode = CoolingMode.Automatic; Status = "風扇由筆電自動管理。";
        }

        public void Enable() { Enable(FanLevels.Quiet); }

        // Starts manual control, or changes the level of an active manual session.
        public void Enable(int level)
        {
            if (level < FanLevels.Minimum || level > FanLevels.Maximum)
                throw new InvalidOperationException("轉速只能選 " + FanLevels.Rpm(FanLevels.Minimum) + "～" + FanLevels.Rpm(FanLevels.Maximum) + " 轉。");
            if (Mode == CoolingMode.RecoveryFailed) throw new InvalidOperationException("請先按「自動」，把風扇交回筆電。");
            Latest = device.Read();
            if (Latest == null || !Latest.Valid)
                throw new InvalidOperationException("還讀不到溫度，暫時不能改風扇。");
            bool boost = FanLevels.IsBoost(level);
            if (!boost)
            {
                string blocker = FanLevels.LowSpeedBlocker(Latest);
                if (blocker != null) throw new InvalidOperationException(blocker + "可以先用「強力散熱」。");
            }
            bool changing = Mode == CoolingMode.Quiet && NeedsRecovery;
            try
            {
                if (!changing) { recovery.Begin(); NeedsRecovery = true; }
                // Re-arming restarts the guard's clock, so switching levels starts a fresh low-speed round.
                recovery.Arm(boost ? 0 : FanLevels.LowSpeedSeconds + 7);
                int floor = boost ? 0 : FanLevels.CurveFloor(Latest.ZoneC, Latest.GpuC, Preset);
                int write = boost ? level : Math.Min(FanLevels.LowCeiling, Math.Max(level, floor));
                device.ApplyLevel(FanLevels.Order(write));
                TargetLevel = level; Level = write; thermalFloor = floor; Mode = CoolingMode.Quiet; Round = 1;
                autoResumeLevel = boost ? 0 : level; StayAutomatic = false;
                began = lastWrite = levelSince = lastPulse = seconds();
                hotSince = curveRiseSince = topRiseSince = coolSince = -1;
                recent.Clear(); recent.Add(began, FanLevels.EffectiveTemp(Latest.ZoneC, Latest.GpuC));
                Status = boost
                    ? "已開始強力散熱，風扇會加快到約 " + FanLevels.Rpm(level) + " 轉。"
                    : write > level
                        ? "已開始安靜；現在有點熱，先用約 " + FanLevels.Rpm(write) + " 轉，降溫後會自己降到 " + FanLevels.Rpm(level) + " 轉。"
                        : "已開始安靜，風扇會慢慢降到約 " + FanLevels.Rpm(level) + " 轉。";
            }
            catch (Exception error)
            {
                if (NeedsRecovery) Restore("設定沒有成功，已交回筆電自動管理。");
                throw new InvalidOperationException("風扇設定沒有成功：" + error.Message, error);
            }
        }

        public void Restore(string reason) { Restore(reason, false); }

        // The user asked for automatic: hand back and do not resume quiet mode behind their back.
        public void ChooseAutomatic(string reason) { StayAutomatic = true; Restore(reason); }

        public void Restore(string reason, bool keepAutoResume)
        {
            if (!keepAutoResume) autoResumeLevel = 0;
            if (!NeedsRecovery) { Mode = CoolingMode.Automatic; TargetLevel = 0; Level = 0; Status = reason; return; }
            try
            {
                device.RestoreAutomatic();
                NeedsRecovery = false;
                Mode = CoolingMode.Automatic; TargetLevel = 0; Level = 0;
                recovery.Complete();
                Status = reason;
            }
            catch (Exception error)
            {
                Mode = CoolingMode.RecoveryFailed;
                Status = "還沒確認風扇已交回筆電，保護程式仍在運作。請按「自動」再試一次。";
                throw new InvalidOperationException(Status + " " + error.Message, error);
            }
        }

        // True when manual control ended because the independent guard acted (or stopped working).
        bool FollowGuard()
        {
            bool taken;
            try { taken = NeedsRecovery && recovery.WasRecovered; }
            catch (Exception) { Restore("保護程式中斷，已交回筆電自動管理。"); return true; }
            // Hand back once more from here: a write already on its way could have followed the guard's.
            if (taken) Restore("讀溫度卡住約 " + Math.Max(0, seconds() - lastPulse).ToString("0") + " 秒，保護程式先把風扇交回筆電了。", AutoQuiet);
            return taken;
        }

        // Decides the lowest speed the recent temperatures allow (thermalFloor).
        void UpdateCurve(double now, double effective, double average)
        {
            // Real heat at the hottest step does not wait for the average.
            if (FanLevels.CurveFloorAt(effective, Preset) >= FanLevels.LowCeiling)
            {
                if (topRiseSince < 0) topRiseSince = now;
                if (thermalFloor < FanLevels.LowCeiling && now - topRiseSince >= FanLevels.RiseSeconds)
                { thermalFloor = FanLevels.LowCeiling; curveRiseSince = coolSince = -1; return; }
            }
            else topRiseSince = -1;

            int wanted = FanLevels.CurveFloorAt(average, Preset);
            if (wanted > thermalFloor)
            {
                coolSince = -1;
                if (curveRiseSince < 0) curveRiseSince = now;
                if (now - curveRiseSince >= FanLevels.RiseSeconds) { thermalFloor = wanted; curveRiseSince = -1; }
                return;
            }
            curveRiseSince = -1;
            // Staying at the hottest step is not cooling down, even while the average lags behind; a short burst does not count.
            int lower = FanLevels.CurveFloorAt(average + FanLevels.CoolDownMargin, Preset);
            if (lower >= thermalFloor || (topRiseSince >= 0 && now - topRiseSince >= FanLevels.RiseSeconds)) { coolSince = -1; return; }
            if (coolSince < 0) coolSince = now;
            if (now - coolSince >= FanLevels.CoolDownSeconds) { thermalFloor = lower; coolSince = now; }
        }

        public void Poll()
        {
            FollowGuard();
            try { Latest = device.Read(); }
            catch (Exception error)
            {
                Latest = null;
                if (NeedsRecovery) Restore("讀不到溫度，已交回筆電自動管理。");
                else Status = "讀取溫度失敗：" + error.Message;
                return;
            }
            // The guard may have taken over while this reading was stuck: never write a speed after that.
            if (FollowGuard()) return;
            if (NeedsRecovery && (Latest == null || !Latest.Valid))
            { Restore("溫度讀值不正常，已交回筆電自動管理。"); return; }
            if (Mode != CoolingMode.Quiet)
            {
                int resume = autoResumeLevel > 0 ? autoResumeLevel : AutoQuiet ? FanLevels.Quiet : 0;
                if (WaitingToResume && resume > 0 && Latest != null && Latest.Valid
                    && Latest.ZoneC <= FanLevels.ResumeZone && Latest.GpuC <= FanLevels.ResumeGpu)
                {
                    try { Enable(resume); } catch (Exception) { }
                }
                return;
            }
            bool boost = FanLevels.IsBoost(TargetLevel);
            if (!boost)
            {
                double now = seconds();
                // Severe temperature (>= 90C ACPI or >= 82C GPU) hands back immediately;
                // borderline 85-89C ACPI / 78-81C GPU requires 4 seconds sustained to filter brief CPU turbo spikes.
                if (Latest.ZoneC >= FanLevels.InstantHandBackZone || Latest.GpuC >= FanLevels.InstantHandBackGpu)
                { hotSince = -1; Restore("太熱了（" + Words.Temperatures(Latest) + "），已立刻交給筆電散熱。", AutoQuiet); return; }
                if (Latest.ZoneC >= FanLevels.HandBackZone || Latest.GpuC >= FanLevels.HandBackGpu)
                {
                    if (hotSince < 0) hotSince = now;
                    if (now - hotSince >= 4)
                    { hotSince = -1; Restore("持續太熱（" + Words.Temperatures(Latest) + "），先交給筆電散熱。", AutoQuiet); return; }
                }
                else { hotSince = -1; }

                double effective = FanLevels.EffectiveTemp(Latest.ZoneC, Latest.GpuC);
                double average = recent.Add(now, effective);
                if (now - began >= FanLevels.LowSpeedSeconds)
                {
                    // End of a five-minute round: keep going only if the start conditions still hold.
                    string blocker = FanLevels.LowSpeedBlocker(Latest);
                    if (blocker != null) { Restore(blocker + "先交給筆電散熱。", AutoQuiet); return; }
                    try
                    {
                        recovery.Arm(FanLevels.LowSpeedSeconds + 7);
                        device.ApplyLevel(FanLevels.Order(Level));
                        began = lastWrite = lastPulse = now; Round++;
                    }
                    catch (Exception) { Restore("風扇設定沒有成功，已交回筆電自動管理。"); }
                    return;
                }
                UpdateCurve(now, effective, average);
                int want = Math.Min(FanLevels.LowCeiling, Math.Max(TargetLevel, thermalFloor));
                if (want != Level)
                {
                    try
                    {
                        device.ApplyLevel(FanLevels.Order(want));
                        string why = want <= Level ? "已降溫，風扇降回約 "
                            : (topRiseSince >= 0 ? "溫度升高（" : "這陣子偏熱（現在") + Words.Temperatures(Latest) + "），風扇稍微加快到約 ";
                        Level = want; levelSince = lastWrite = now;
                        Status = why + FanLevels.Rpm(want) + " 轉。";
                    }
                    catch (Exception) { Restore("風扇設定沒有成功，已交回筆電自動管理。"); return; }
                }
                else if (now - levelSince >= 20 && (Latest.Fan1 < Level - 3 || Latest.Fan2 < Level - 3 || Latest.Fan1 > Level + 3 || Latest.Fan2 > Level + 3))
                { Restore("風扇沒有維持在設定的轉速（實際 " + FanLevels.Rpm(Latest.Fan1) + "／" + FanLevels.Rpm(Latest.Fan2) + "，設定 " + FanLevels.Rpm(Level) + "），已交回筆電自動管理。", AutoQuiet); return; }
            }
            else if (seconds() - began >= 15 &&(Latest.Fan1 < TargetLevel - 5 || Latest.Fan2 < TargetLevel - 5))
            { Restore("風扇沒有加快到設定的轉速，已交回筆電自動管理。"); return; }
            try
            {
                if (seconds() - lastWrite >= 30) { device.ApplyLevel(FanLevels.Order(Level)); lastWrite = seconds(); }
                recovery.Pulse(); lastPulse = seconds();
            }
            catch (Exception) { Restore("風扇控制中斷，已交回筆電自動管理。"); }
        }
    }
}

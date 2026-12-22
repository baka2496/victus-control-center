using System;
using VictusQuiet;

sealed class FirmwareSimulator : IQuietDevice
{
    public FanSample Sample = new FanSample(54, 47, 10, 8, 18, 18);
    public bool QuietApplied;
    public int AppliedLevel;
    public bool FailRead;
    public bool FailRestore;
    public Action DuringRead;
    public FanSample Read() { if (DuringRead != null) DuringRead(); if (FailRead) throw new Exception("Sensor unavailable"); return Sample; }
    public readonly System.Collections.Generic.List<int> Writes = new System.Collections.Generic.List<int>();
    public void ApplyLevel(int level) { QuietApplied = true; AppliedLevel = level; Writes.Add(level); }
    public void RestoreAutomatic() { if (FailRestore) throw new Exception("Firmware refused restoration"); QuietApplied = false; AppliedLevel = 0; }
    public void Dispose() { }
}
sealed class RecoverySimulator : IRecoveryGuard
{
    public bool WasRecovered { get; set; }
    public int Limit = -1;
    public void Begin() { }
    public void Arm(int limitSeconds) { Limit = limitSeconds; }
    public void Pulse() { }
    public void Complete() { }
    public void Dispose() { }
}
static class QuietTests
{
    static void MustReject(Action action)
    {
        try { action(); } catch (InvalidOperationException) { return; }
        throw new Exception("Expected a refusal");
    }
    // Holds one temperature for some seconds, polling every 2 seconds like the panel, with fans that follow orders.
    static void Feed(QuietSession session, FirmwareSimulator device, ref double clock, double zone, double seconds)
    {
        for (double end = clock + seconds; clock < end; )
        {
            clock += 2; int fan = Math.Max(FanLevels.Minimum, device.AppliedLevel);
            device.Sample = new FanSample(zone, 47, 10, 8, fan, fan); session.Poll();
        }
    }
    static int Main()
    {
        try
        {
            FirmwareSimulator device = new FirmwareSimulator();
            device.Sample = new FanSample(Double.NaN, 47, 10, 8, 18, 18);
            QuietSession session = new QuietSession(device, new RecoverySimulator(), () => 0);
            MustReject(() => session.Enable());
            if (device.QuietApplied || session.NeedsRecovery) throw new Exception("Missing temperature must not enable quiet mode");
            Console.WriteLine("PASS: missing thermal data prevents low-speed control");
            device = new FirmwareSimulator();
            session = new QuietSession(device, new RecoverySimulator(), () => 0);
            session.Enable();
            device.FailRead = true;
            session.Poll();
            if (device.QuietApplied || session.NeedsRecovery || session.Mode != CoolingMode.Automatic)
                throw new Exception("Lost telemetry must restore automatic cooling");
            Console.WriteLine("PASS: missing telemetry restores automatic cooling");
            double clock = 0;
            device = new FirmwareSimulator();
            session = new QuietSession(device, new RecoverySimulator(), () => clock);
            session.Enable();
            // Brief 1-poll spike at 85C should NOT immediately hand back (4s debounce),
            // but sustained >= 4s at 85C MUST hand back, and >= 90C MUST hand back immediately.
            device.Sample = new FanSample(85, 47, 10, 8, 18, 18);
            clock = 2; session.Poll();
            if (!session.NeedsRecovery) throw new Exception("A brief 1-poll 85°C spike must be filtered by 4s debounce");
            clock = 6; session.Poll();
            if (device.QuietApplied || session.NeedsRecovery) throw new Exception("Sustained 85°C thermal zone must restore automatic cooling");
            clock = 0; device = new FirmwareSimulator();
            session = new QuietSession(device, new RecoverySimulator(), () => clock);
            session.Enable(); device.Sample = new FanSample(90, 47, 10, 8, 18, 18); clock = 2; session.Poll();
            if (session.NeedsRecovery) throw new Exception("Severe 90°C heat must restore automatic cooling immediately");
            clock = 0; device = new FirmwareSimulator();
            session = new QuietSession(device, new RecoverySimulator(), () => clock);
            session.Enable(); device.Sample = new FanSample(54, 78, 10, 8, 18, 18); clock = 2; session.Poll();
            clock = 6; session.Poll();
            if (session.NeedsRecovery) throw new Exception("A GPU sustained at 78°C must restore automatic cooling");
            Console.WriteLine("PASS: sustained ACPI 85°C / GPU 78°C or instant 90°C restores automatic cooling; brief spikes are filtered");
            clock = 0;
            device = new FirmwareSimulator();
            session = new QuietSession(device, new RecoverySimulator(), () => clock);
            session.Enable();
            Feed(session, device, ref clock, 54, 120);
            Feed(session, device, ref clock, 66, 40);
            if (device.AppliedLevel != 18) throw new Exception("40 seconds of slight warmth must not move the fans yet");
            Feed(session, device, ref clock, 66, 80);
            if (!session.NeedsRecovery || device.AppliedLevel != 22 || session.Level != 22) throw new Exception("Lasting warmth must raise the fans a little, not end low speed");
            Feed(session, device, ref clock, 71, 120);
            if (device.AppliedLevel != 26) throw new Exception("More lasting warmth must step the curve up");
            Feed(session, device, ref clock, 68, 400);
            if (device.AppliedLevel != 26) throw new Exception("The curve must not drop until 3°C cooler (hysteresis)");
            Feed(session, device, ref clock, 64, 50);
            if (device.AppliedLevel != 26) throw new Exception("Slowing down must wait");
            Feed(session, device, ref clock, 64, 150);
            if (device.AppliedLevel != 22) throw new Exception("Lasting cooling must step back one band");
            Feed(session, device, ref clock, 56, 200);
            if (device.AppliedLevel != 18 || session.Level != 18) throw new Exception("Cooling down must return to the chosen low speed");
            Feed(session, device, ref clock, 80, 4);
            if (device.AppliedLevel != 18) throw new Exception("A 4 second burst must not move the fans");
            Feed(session, device, ref clock, 80, 6);
            if (device.AppliedLevel != FanLevels.LowCeiling || !session.NeedsRecovery) throw new Exception("The hottest step must still answer within about 6 seconds and cap below boost");
            Feed(session, device, ref clock, 56, 56);
            if (device.AppliedLevel != FanLevels.LowCeiling) throw new Exception("After heat the fans must hold for 60 seconds");
            Feed(session, device, ref clock, 56, 120);
            if (device.AppliedLevel != 18) throw new Exception("The hold must end");
            Feed(session, device, ref clock, 50, 200); device.Writes.Clear();
            Feed(session, device, ref clock, 80, 280);
            foreach (int written in device.Writes) if (written != 18 && written != FanLevels.LowCeiling) throw new Exception("Lasting heat must not dip to " + written);
            if (device.Writes.LastIndexOf(18) > device.Writes.IndexOf(FanLevels.LowCeiling)) throw new Exception("Lasting heat must keep the fans up");
            // Short bursts at the hottest step (2 seconds every 40) must not keep restarting the 60 second wait.
            Feed(session, device, ref clock, 60, 300); Feed(session, device, ref clock, 71, 120);
            if (device.AppliedLevel != 26) throw new Exception("The burst test must start at 2600 RPM");
            for (int n = 0; n < 4; n++) { Feed(session, device, ref clock, 58, 38); Feed(session, device, ref clock, 80, 2); }
            if (device.AppliedLevel != 18) throw new Exception("2 second bursts kept the fans at " + device.AppliedLevel);
            Console.WriteLine("PASS: lasting warmth steps the fans up, 78°C+ still answers in 6 seconds, slowing down waits 60 seconds");

            // The user's complaint: the fans kept changing (34 times an hour in the real log, 2026-12-12 to 12-23).
            // Same kind of short bursts as in that log: 10 to 40 seconds of warmth, 25 to 90 seconds apart, for one hour.
            clock = 0; device = new FirmwareSimulator(); device.Sample = new FanSample(57, 47, 10, 8, 18, 18);
            session = new QuietSession(device, new RecoverySimulator(), () => clock);
            session.Enable(); device.Writes.Clear();
            int[] burst = { 10, 26, 8, 40, 14, 10, 30 }, rest = { 60, 24, 86, 90, 40, 74 }, warm = { 72, 69, 77, 71, 75 };
            for (int n = 0; clock < 3600; n++)
            {
                Feed(session, device, ref clock, warm[n % warm.Length], burst[n % burst.Length]);
                Feed(session, device, ref clock, 57, rest[n % rest.Length]);
            }
            int changes = 0; for (int n = 1; n < device.Writes.Count; n++) if (device.Writes[n] != device.Writes[n - 1]) changes++;
            if (!session.NeedsRecovery || changes > 15) throw new Exception("Short bursts changed the fan speed " + changes + " times in an hour (15 allowed)");
            Console.WriteLine("PASS: an hour of short bursts like the real log changes the fan speed " + changes + " times (15 allowed)");

            // A long cool average must never hide real heat, for every preset.
            foreach (CurvePreset preset in new[] { CurvePreset.Balanced, CurvePreset.Silent, CurvePreset.Cool })
                foreach (double[] heat in new[] { new double[] { 90, 47, 2 }, new double[] { 54, 82, 2 }, new double[] { 85, 47, 6 }, new double[] { 54, 78, 6 } })
                {
                    clock = 0; device = new FirmwareSimulator();
                    session = new QuietSession(device, new RecoverySimulator(), () => clock) { Preset = preset };
                    session.Enable(); Feed(session, device, ref clock, 50, 280);
                    device.Sample = new FanSample(heat[0], heat[1], 10, 8, 18, 18);
                    double until = clock + heat[2]; while (clock < until) { clock += 2; session.Poll(); }
                    if (session.NeedsRecovery || device.QuietApplied) throw new Exception("ACPI " + heat[0] + " / GPU " + heat[1] + " must hand back within " + heat[2] + " s after a cool period");
                }
            Console.WriteLine("PASS: hard limits use the raw reading: 90/82°C at once and 85/78°C after 4 seconds, whatever the average");
            clock = 0; device = new FirmwareSimulator(); device.Sample = new FanSample(71, 47, 10, 8, 26, 26);
            session = new QuietSession(device, new RecoverySimulator(), () => clock);
            session.Enable();
            if (device.AppliedLevel != 26 || session.TargetLevel != 18) throw new Exception("Starting warm must begin at the curve level");
            MustReject(() => new QuietSession(new FirmwareSimulator { Sample = new FanSample(82, 47, 10, 8, 18, 18) }, new RecoverySimulator(), () => 0).Enable());
            Console.WriteLine("PASS: quiet mode can start at 71°C (at 2600 RPM) but not at 82°C");
            clock = 0;
            device = new FirmwareSimulator();
            session = new QuietSession(device, new RecoverySimulator(), () => clock);
            session.Enable();
            device.Sample = new FanSample(83, 47, 10, 8, 18, 18);
            clock = 301;
            session.Poll();
            if (device.QuietApplied || session.NeedsRecovery) throw new Exception("A round ending at 83°C (above the 82°C start rule) must restore automatic cooling");
            Console.WriteLine("PASS: five-minute round ends low speed when it is too warm to start again");
            clock = 0; device = new FirmwareSimulator(); RecoverySimulator renewGuard = new RecoverySimulator();
            session = new QuietSession(device, renewGuard, () => clock);
            session.Enable(); renewGuard.Limit = -1;
            clock = 301; session.Poll();
            if (!session.NeedsRecovery || session.Mode != CoolingMode.Quiet || session.Round != 2 || renewGuard.Limit != 307 || session.RemainingSeconds != 300)
                throw new Exception("A cool, idle machine must renew low speed and re-arm the guard");
            clock = 602; session.Poll();
            if (session.Round != 3 || !session.NeedsRecovery) throw new Exception("Low speed must keep renewing while conditions hold");
            device.Sample = new FanSample(86, 47, 10, 8, 18, 18); clock = 610; session.Poll();
            clock = 615; session.Poll();
            if (session.NeedsRecovery) throw new Exception("Sustained heat must still end a renewed round");
            Console.WriteLine("PASS: cool and idle renews low speed every five minutes; heat still ends it at once");
            device = new FirmwareSimulator();
            session = new QuietSession(device, new RecoverySimulator(), () => 0);
            session.Enable();
            device.Sample = new FanSample(54, 47, 95, 90, 18, 18);
            session.Poll();
            if (!session.NeedsRecovery || device.AppliedLevel != 18) throw new Exception("Load alone must not end or speed up low speed");
            device = new FirmwareSimulator(); device.Sample = new FanSample(54, 47, 90, 37, 18, 18);
            session = new QuietSession(device, new RecoverySimulator(), () => 0);
            session.Enable();
            if (!session.NeedsRecovery) throw new Exception("Load alone must not block starting low speed");
            if (FanLevels.LowSpeedBlocker(new FanSample(54, 47, 21, 37, 18, 18)) != null) throw new Exception("CPU 21% / GPU 37% must not block low speed");
            if (!new FanSample(54, 47, Double.NaN, Double.NaN, 18, 18).Valid) throw new Exception("A missing load reading must not invalidate temperatures");
            Console.WriteLine("PASS: CPU/GPU load never blocks, ends or changes low speed; only temperature counts");
            device = new FirmwareSimulator();
            session = new QuietSession(device, new RecoverySimulator(), () => 0);
            session.Enable();
            device.FailRestore = true;
            MustReject(() => session.Restore("Close"));
            if (!session.NeedsRecovery || session.Mode != CoolingMode.RecoveryFailed)
                throw new Exception("Failed restoration must remain visible and armed");
            device.FailRestore = false;
            session.Restore("Retry");
            if (session.NeedsRecovery || device.QuietApplied) throw new Exception("Restoration retry failed");
            Console.WriteLine("PASS: failed restoration stays armed and supports retry");
            device = new FirmwareSimulator();
            RecoverySimulator recovery = new RecoverySimulator();
            session = new QuietSession(device, recovery, () => 0);
            session.Enable();
            recovery.WasRecovered = true;
            device.QuietApplied = false;
            session.Poll();
            if (session.NeedsRecovery || session.Mode != CoolingMode.Automatic)
                throw new Exception("An independent recovery must end quiet mode");
            Console.WriteLine("PASS: independent recovery ends the low-speed session");

            // Real log, 2026-12-21 22:02:52: a reading got stuck, the guard handed the fans back meanwhile, and the
            // finished reading then still wrote a low speed. The last word must always be automatic.
            foreach (double stuck in new double[] { 12, 301 })   // an ordinary poll, and one that would renew the round
            {
                clock = 0; device = new FirmwareSimulator(); recovery = new RecoverySimulator(); RecoverySimulator acting = recovery; FirmwareSimulator fans = device;
                session = new QuietSession(device, recovery, () => clock) { AutoQuiet = true };
                session.Enable(); device.Sample = new FanSample(80, 47, 10, 8, 18, 18); device.Writes.Clear();
                device.DuringRead = delegate { clock = stuck; acting.WasRecovered = true; fans.QuietApplied = false; fans.AppliedLevel = 0; };
                session.Poll(); device.DuringRead = null;
                if (device.Writes.Count > 0 || device.QuietApplied || session.NeedsRecovery || session.Mode != CoolingMode.Automatic) throw new Exception("A late reading must not write a speed after the guard acted");
                if (!session.Status.Contains("卡住約 " + stuck + " 秒")) throw new Exception("The log must say how long the reading was stuck: " + session.Status);
                if (!session.WaitingToResume) throw new Exception("Quiet must come back by itself after a guard hand-back");
            }
            Console.WriteLine("PASS: a reading that finishes after the guard acted never writes a speed, and the log says how long it was stuck");
            clock = 0;
            device = new FirmwareSimulator();
            session = new QuietSession(device, new RecoverySimulator(), () => clock);
            session.Enable();
            device.Sample = new FanSample(54, 47, 95, 95, 18, 18);
            for (clock = 1; clock <= 60; clock += 2) session.Poll();
            if (!session.NeedsRecovery || device.AppliedLevel != 18) throw new Exception("A minute of full load at a cool temperature must keep the chosen low speed");
            Console.WriteLine("PASS: a minute of 95% load while cool keeps 1800 RPM");
            clock = 0;
            device = new FirmwareSimulator();
            session = new QuietSession(device, new RecoverySimulator(), () => clock);
            session.Enable();
            device.Sample = new FanSample(54, 47, 10, 8, 0, 0);
            clock = 16; session.Poll();
            if (!session.NeedsRecovery) throw new Exception("Fans must get 20 seconds to settle");
            clock = 21; session.Poll();
            if (device.QuietApplied || session.NeedsRecovery) throw new Exception("Unresponsive fans must end low speed");
            Console.WriteLine("PASS: stalled or overridden fans end low speed");

            // Adjustable speed.
            device = new FirmwareSimulator();
            session = new QuietSession(device, new RecoverySimulator(), () => 0);
            MustReject(() => session.Enable(17)); MustReject(() => session.Enable(48)); MustReject(() => session.Enable(51)); MustReject(() => session.Enable(0));
            if (device.QuietApplied || session.NeedsRecovery) throw new Exception("Out-of-range levels must never be written");
            Console.WriteLine("PASS: levels outside 1800-4700 RPM are refused before any write");

            // Real readings from the log: full speed settles at 4500-4800 RPM. On 2026-11-22 and 2026-12-11 strong cooling
            // was cancelled at 4600/4400 because the program waited for 5000.
            clock = 0; device = new FirmwareSimulator(); device.Sample = new FanSample(69, 39, 36, 0, 20, 21);
            session = new QuietSession(device, new RecoverySimulator(), () => clock);
            session.Enable(FanLevels.Maximum);
            if (device.AppliedLevel != 50) throw new Exception("Strong cooling must still order full speed");
            if (!session.Status.Contains("4700") || session.Status.Contains("5000")) throw new Exception("The message must give the speed the fans really reach");
            device.Sample = new FanSample(69, 39, 36, 0, 46, 44); clock = 17; session.Poll();
            if (session.Mode != CoolingMode.Quiet) throw new Exception("4600/4400 RPM is full speed and must not cancel strong cooling");
            clock = 60; session.Poll();
            if (device.Writes.Count < 2 || device.Writes.Exists(w => w != 50)) throw new Exception("The regular repeat must keep ordering full speed");
            device.Sample = new FanSample(69, 39, 36, 0, 46, 41); clock = 62; session.Poll();
            if (session.NeedsRecovery) throw new Exception("A fan that stays well below full speed must still hand back");
            if (!FanLevels.Writable(FanLevels.FullSpeed) || FanLevels.Writable(51) || FanLevels.Writable(17) || FanLevels.Writable(0)) throw new Exception("The emergency needs full speed, and nothing outside the range may be written");
            Console.WriteLine("PASS: strong cooling says 4700, still orders full speed and is not cancelled at 4600/4400");

            device = new FirmwareSimulator(); device.Sample = new FanSample(83, 56, 38, 2, 28, 31);
            session = new QuietSession(device, new RecoverySimulator(), () => 0);
            MustReject(() => session.Enable(25));
            if (device.QuietApplied) throw new Exception("A hot machine must not get a low speed");
            Console.WriteLine("PASS: low speeds are refused at 83°C");

            clock = 0; device = new FirmwareSimulator(); device.Sample = new FanSample(83, 56, 38, 2, 42, 42);
            recovery = new RecoverySimulator();
            session = new QuietSession(device, recovery, () => clock);
            session.Enable(42);
            if (device.AppliedLevel != 42 || recovery.Limit != 0 || session.TimeLimited) throw new Exception("Boost must apply without a time limit");
            clock = 400; session.Poll();
            if (session.Mode != CoolingMode.Quiet || device.AppliedLevel != 42) throw new Exception("Boost must survive heat and the five-minute mark");
            Console.WriteLine("PASS: boost works while hot and has no time limit");

            clock = 0; device = new FirmwareSimulator(); device.Sample = new FanSample(54, 47, 10, 8, 25, 25);
            recovery = new RecoverySimulator();
            session = new QuietSession(device, recovery, () => clock);
            session.Enable(25);
            if (recovery.Limit != 307 || !session.TimeLimited) throw new Exception("Low speed must arm the timed guard");
            device.Sample = new FanSample(86, 47, 10, 8, 25, 25); clock = 5; session.Poll();
            clock = 10; session.Poll();
            if (session.NeedsRecovery) throw new Exception("Sustained heat must end a 2500 RPM low speed");
            Console.WriteLine("PASS: 2500 RPM keeps the low-speed protections");

            clock = 0; device = new FirmwareSimulator();
            session = new QuietSession(device, new RecoverySimulator(), () => clock) { AutoQuiet = true };
            session.Enable(18);
            device.Sample = new FanSample(86, 47, 10, 8, 18, 18); clock = 10; session.Poll();
            clock = 15; session.Poll();
            if (session.Mode != CoolingMode.Automatic) throw new Exception("Sustained overheat must hand back to automatic");
            device.Sample = new FanSample(60, 47, 10, 8, 18, 18); clock = 20; session.Poll();
            if (session.Mode != CoolingMode.Quiet || device.AppliedLevel != 18) throw new Exception("AutoQuiet must re-enable low speed after cooling down");
            Console.WriteLine("PASS: AutoQuiet automatically resumes low speed once temperatures cool down");

            clock = 0; device = new FirmwareSimulator(); device.Sample = new FanSample(54, 47, 10, 8, 18, 18);
            recovery = new RecoverySimulator();
            session = new QuietSession(device, recovery, () => clock);
            session.Enable(18); clock = 100; device.Sample = new FanSample(54, 47, 10, 8, 46, 47);
            session.Enable(FanLevels.Maximum);
            if (device.AppliedLevel != 50 || recovery.Limit != 0 || !session.NeedsRecovery) throw new Exception("Switching level must keep one session and drop the limit");
            clock = 500; session.Poll();
            if (session.Mode != CoolingMode.Quiet) throw new Exception("Switched boost must not inherit the old timer");
            Console.WriteLine("PASS: switching from quiet to full speed keeps one session");

            clock = 0; device = new FirmwareSimulator(); device.Sample = new FanSample(54, 47, 10, 8, 30, 30);
            session = new QuietSession(device, new RecoverySimulator(), () => clock);
            session.Enable(45); clock = 16; session.Poll();
            if (session.NeedsRecovery) throw new Exception("Fans far below a boost target must hand back to automatic");
            Console.WriteLine("PASS: fans that never reach a boost target end manual control");

            if (FanLevels.LowSpeedBlocker(new FanSample(54, 47, 10, 8, 18, 18)) != null || FanLevels.LowSpeedBlocker(new FanSample(83, 47, 10, 8, 18, 18)) == null)
                throw new Exception("The panel's low-speed check must match the session's rule");
            Console.WriteLine("PASS: the panel uses the same low-speed rule as the controller");

            // Curve presets: Silent, Balanced, Cool.
            if (FanLevels.CurveFloor(66, 47, CurvePreset.Silent) != 0 || FanLevels.CurveFloor(69, 47, CurvePreset.Silent) != 22)
                throw new Exception("Silent curve preset must wait until 68°C before raising speed");
            if (FanLevels.CurveFloor(61, 47, CurvePreset.Cool) != 22 || FanLevels.CurveFloor(66, 47, CurvePreset.Cool) != 26)
                throw new Exception("Cool curve preset must step up earlier at 60°C and 65°C");
            clock = 0; device = new FirmwareSimulator();
            session = new QuietSession(device, new RecoverySimulator(), () => clock) { Preset = CurvePreset.Cool };
            session.Enable(18);
            if (device.AppliedLevel != 18) throw new Exception("54°C must stay at 1800 RPM even in Cool preset");
            Feed(session, device, ref clock, 61, 120);
            if (device.AppliedLevel != 22) throw new Exception("Cool preset must raise to 2200 RPM when 61°C lasts");
            Console.WriteLine("PASS: Silent, Balanced, and Cool curve presets step speeds at their configured temperatures");

            // Real log, 2026-12-12: the user chose automatic and quiet mode came back one second later.
            clock = 0; device = new FirmwareSimulator();
            session = new QuietSession(device, new RecoverySimulator(), () => clock) { AutoQuiet = true };
            session.Enable(18); clock = 10; session.ChooseAutomatic("test");
            for (clock = 12; clock <= 1200; clock += 2) session.Poll();
            if (session.Mode != CoolingMode.Automatic || device.QuietApplied || session.WaitingToResume) throw new Exception("Choosing automatic must stay automatic");
            session.Enable(18);
            if (session.Mode != CoolingMode.Quiet || session.StayAutomatic) throw new Exception("Choosing quiet again must work");
            device.Sample = new FanSample(91, 47, 10, 8, 18, 18); clock += 2; session.Poll();
            if (!session.WaitingToResume) throw new Exception("After overheating, quiet must still be waiting to come back");
            session.ChooseAutomatic("test"); device.Sample = new FanSample(54, 47, 10, 8, 18, 18); clock += 2; session.Poll();
            if (session.Mode != CoolingMode.Automatic) throw new Exception("Choosing automatic while waiting must cancel the return to quiet");
            Console.WriteLine("PASS: choosing automatic stays automatic for 20 minutes and cancels a pending return to quiet");

            // The home page sentence for every mode, temperature and fan speed: plain words, short, never empty.
            int sentences = 0; System.Collections.Generic.HashSet<string> headlines = new System.Collections.Generic.HashSet<string>();
            foreach (double z in new double[] { 45, 65, 72, 81, 86, 95 }) foreach (double g in new double[] { 40, 66, 74, 80 }) foreach (int fan in new[] { 0, 18, 26, 32, 40, 50 })
                foreach (CoolingMode mode in new[] { CoolingMode.Automatic, CoolingMode.Quiet, CoolingMode.RecoveryFailed }) foreach (int target in new[] { 18, 25, 42, FanLevels.Maximum }) foreach (bool waiting in new[] { false, true })
                {
                    FanSample s = new FanSample(z, g, 10, 8, fan, fan);
                    int running = FanLevels.IsBoost(target) ? target : Math.Max(target, FanLevels.CurveFloor(z, g));
                    PlainStatus plain = PlainStatus.Describe(true, s, mode, mode == CoolingMode.Quiet ? target : 0, mode == CoolingMode.Quiet ? running : 0, mode == CoolingMode.Automatic && waiting, "");
                    if (plain.Headline.Length == 0 || plain.Detail.Length == 0 || plain.Headline.Length > 12 || Words.Jargon(plain.Headline + plain.Detail) != null) throw new Exception("Bad sentence: " + plain.Headline + " / " + plain.Detail);
                    if (z >= 81 && plain.Headline.Contains("溫度正常")) throw new Exception("81°C or more must never be called normal");
                    if (fan >= 40 && plain.Headline.Contains("安靜，")) throw new Exception("4000 RPM must never be called quiet");
                    headlines.Add(plain.Headline); sentences++;
                }
            if (PlainStatus.Describe(true, new FanSample(54, 47, 10, 8, 18, 18), CoolingMode.Quiet, 18, 18, false, "").Headline != "現在很安靜，溫度正常") throw new Exception("The everyday case must read naturally");
            if (PlainStatus.Describe(false, null, CoolingMode.Automatic, 0, 0, false, "").Headline != "還不能控制風扇") throw new Exception("Missing permission must be explained first");
            Console.WriteLine("PASS: " + sentences + " combinations give a short plain sentence (" + headlines.Count + " different ones)");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}

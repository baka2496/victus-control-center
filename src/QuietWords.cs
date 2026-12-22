using System;

namespace VictusQuiet
{
    // How the current state should feel at a glance; the panel picks colour and icon from this.
    public enum Feeling { Calm, Warm, Hot, Loud, Neutral, Working, Problem }

    // Everyday words shared by the home page, the tray menu and the log.
    public static class Words
    {
        public const string Quiet = "安靜", Auto = "自動", Boost = "強力散熱";

        public static string Rpm(int level) { return FanLevels.Rpm(level) + " 轉"; }
        public static string Degrees(double value) { return Double.IsNaN(value) ? "—" : value.ToString("0") + "°C"; }
        public static string Temperatures(FanSample s) { return "主機 " + Degrees(s.ZoneC) + "、顯示卡 " + Degrees(s.GpuC); }

        // 0 normal, 1 a little warm, 2 very warm, 3 at the limit where low speed ends.
        public static int HeatLevel(FanSample s)
        {
            if (s.ZoneC >= FanLevels.HandBackZone || s.GpuC >= FanLevels.HandBackGpu) return 3;
            if (s.ZoneC >= FanLevels.HandBackZone - 5 || s.GpuC >= FanLevels.HandBackGpu - 5) return 2;
            if (s.ZoneC >= FanLevels.HandBackZone - 15 || s.GpuC >= FanLevels.HandBackGpu - 13) return 1;
            return 0;
        }
        public static string Heat(FanSample s) { return new[] { "溫度正常", "有點熱", "很熱", "太熱" }[HeatLevel(s)]; }

        // Judged from reported fan speed, not from a microphone.
        public static string Noise(FanSample s)
        {
            int fan = Math.Max(s.Fan1, s.Fan2);
            return fan <= 20 ? "很安靜" : fan <= 27 ? "安靜" : fan <= 33 ? "有一點風聲" : "風扇聲較大";
        }

        // Engineering terms that must not reach the screen. DDC/CI stays allowed inside 「」 because
        // it is the literal name of the option people have to find in their monitor's own menu.
        static readonly string[] banned = { "ACPI", "BIOS", "RPM", "UAC", "WMI", "CPU", "GPU", "DDC", "韌體", "系統匣", "熱區", "備援", "低速", "等效", "續轉", "回報等級" };
        public static string Jargon(string text)
        {
            if (String.IsNullOrEmpty(text)) return null;
            string shown = text.Replace("「DDC/CI」", "");
            foreach (string word in banned) if (shown.IndexOf(word, StringComparison.Ordinal) >= 0) return word;
            return null;
        }
    }

    // One sentence that answers "is it quiet, is it hot, and what happens next".
    public sealed class PlainStatus
    {
        public readonly string Headline, Detail;
        public readonly Feeling Feeling;
        PlainStatus(Feeling feeling, string headline, string detail) { Feeling = feeling; Headline = headline; Detail = detail; }

        public static PlainStatus Describe(bool connected, FanSample data, CoolingMode mode, int target, int running, bool waitingToResume, string error)
        {
            if (!connected) return new PlainStatus(Feeling.Neutral, "還不能控制風扇", (String.IsNullOrEmpty(error) ? "" : error) + "按右上角的「允許控制風扇」，Windows 會請你確認一次。在那之前，風扇由筆電自己管理。");
            if (mode == CoolingMode.RecoveryFailed) return new PlainStatus(Feeling.Problem, "還沒確認風扇已交回筆電", "請按「自動」再試一次。保護程式仍在運作。");
            if (!String.IsNullOrEmpty(error)) return new PlainStatus(Feeling.Problem, "剛才的操作沒有成功", error);
            if (data == null || !data.Valid) return new PlainStatus(Feeling.Working, "正在讀取溫度", "讀到溫度後就能切換模式。");

            int fan = Math.Max(data.Fan1, data.Fan2), heat = Words.HeatLevel(data);
            string speed = "風扇約 " + Words.Rpm(fan) + "。";
            if (mode == CoolingMode.Quiet && FanLevels.IsBoost(target))
                return Math.Min(data.Fan1, data.Fan2) < target - 5
                    ? new PlainStatus(Feeling.Working, "風扇正在加快", "從約 " + Words.Rpm(fan) + "加快到 " + Words.Rpm(target) + "。")
                    : new PlainStatus(Feeling.Loud, "強力散熱中，聲音較大", speed + "會一直維持，直到你換成別的模式。");

            if (mode == CoolingMode.Quiet)
            {
                string custom = target == FanLevels.Quiet ? "" : "你選的是 " + Words.Rpm(target) + "。";
                if (heat < 2 && fan >= running + 4)
                    return new PlainStatus(Feeling.Working, "風扇正在慢下來", "從約 " + Words.Rpm(fan) + "降到 " + Words.Rpm(running) + "，再等一下就會變安靜。");
                if (heat >= 2)
                    return running > target
                        ? new PlainStatus(Feeling.Hot, Words.Heat(data) + "，風扇已經加快", speed + "降溫後會自己慢下來；再熱下去會先交給筆電散熱。")
                        : new PlainStatus(Feeling.Hot, "溫度突然升高", speed + "如果持續這麼熱，風扇會自己加快。");
                if (heat == 1 && running > target)
                    return new PlainStatus(Feeling.Warm, "有點熱，風扇稍微加快", speed + "降溫後會自己慢下來。");
                return new PlainStatus(heat == 0 ? Feeling.Calm : Feeling.Warm, "現在" + Words.Noise(data) + "，" + Words.Heat(data), speed + custom + "變熱時會自己稍微加快。");
            }

            if (waitingToResume)
                return data.ZoneC > FanLevels.ResumeZone || data.GpuC > FanLevels.ResumeGpu
                    ? new PlainStatus(Feeling.Hot, "先讓筆電自己降溫", "主機降到 " + FanLevels.ResumeZone + "°C、顯示卡降到 " + FanLevels.ResumeGpu + "°C 以下，就會自動回到安靜。")
                    : new PlainStatus(Feeling.Working, "馬上回到安靜", speed + "溫度已經降下來了。");
            return new PlainStatus(heat == 0 ? Feeling.Neutral : heat == 1 ? Feeling.Warm : Feeling.Hot, "自動模式，" + Words.Heat(data), speed + "轉速由筆電自己決定；想安靜一點就按「安靜」。");
        }
    }
}

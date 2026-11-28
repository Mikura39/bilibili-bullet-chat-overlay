using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

sealed class OverlayPreferences
{
    public bool On = true, Bold = true, HideTop, HideBottom, HideScroll, HideColor, SpeedSync, SubtitleMargin;
    public double Opacity = 1, Size = 1, Speed = 1, Area = 0.48;
    public string Font = "Microsoft YaHei UI";
    public int Stroke;
    public double BasePixels = 22;
    readonly List<string> words = new List<string>();
    readonly List<Regex> patterns = new List<Regex>();
    readonly HashSet<string> users = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public static OverlayPreferences From(Dictionary<string, object> data)
    {
        var p = new OverlayPreferences {
            On = (bool)data["on"], Bold = (bool)data["bold"], HideTop = (bool)data["hideTop"],
            HideBottom = (bool)data["hideBottom"], HideScroll = (bool)data["hideScroll"],
            HideColor = (bool)data["hideColor"], SpeedSync = (bool)data["speedSync"],
            SubtitleMargin = (bool)data["subtitleMargin"], Opacity = Convert.ToDouble(data["opacity"]),
            Size = Convert.ToDouble(data["size"]), Speed = Convert.ToDouble(data["speed"]),
            Area = Convert.ToDouble(data["area"]), Stroke = Convert.ToInt32(data["stroke"])
        };
        if (data.ContainsKey("basePixels")) p.BasePixels = Math.Max(8, Math.Min(260, Convert.ToDouble(data["basePixels"])));
        string font = (string)data["font"];
        if (!String.IsNullOrWhiteSpace(font)) p.Font = font;
        foreach (object entry in (object[])data["rules"])
        {
            var rule = (Dictionary<string, object>)entry;
            string type = (string)rule["type"], value = (string)rule["text"];
            if (type == "word") p.words.Add(value);
            if (type == "user") p.users.Add(value);
            if (type == "regex" && p.patterns.Count < 15)
            {
                try { p.patterns.Add(new Regex(value, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(4))); }
                catch (ArgumentException) { }
            }
        }
        return p;
    }

    public bool Visible(int mode, int color, string text, string user)
    {
        if ((mode == 5 && HideTop) || (mode == 4 && HideBottom) ||
            ((mode <= 3 || mode == 6) && HideScroll) || (color != 0xffffff && HideColor)) return false;
        if (users.Contains(user)) return false;
        foreach (string word in words)
            if (text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return false;
        for (int i = patterns.Count - 1; i >= 0; i--)
        {
            try { if (patterns[i].IsMatch(text)) return false; }
            catch (RegexMatchTimeoutException) { patterns.RemoveAt(i); }
        }
        return true;
    }
}


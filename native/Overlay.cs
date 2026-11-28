using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

static class Program
{
    static readonly object OutputLock = new object();
    [STAThread]
    static void Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var overlay = new Overlay();
        var reader = new Thread(() => ReadMessages(app, overlay)) { IsBackground = true };
        reader.Start();
        Reply("ok", "弹幕程序已连接");
        app.Run();
    }

    static void ReadMessages(Application app, Overlay overlay)
    {
        var json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
        try
        {
            using (var input = new BinaryReader(Console.OpenStandardInput(), Encoding.UTF8))
            {
                while (true)
                {
                    int length = input.ReadInt32();
                    if (length <= 0 || length > json.MaxJsonLength) break;
                    byte[] body = input.ReadBytes(length);
                    if (body.Length != length) break;
                    var message = json.DeserializeObject(Encoding.UTF8.GetString(body))
                        as Dictionary<string, object>;
                    if (message != null)
                        app.Dispatcher.BeginInvoke(new Action(() => overlay.Receive(message)));
                }
            }
        }
        catch (EndOfStreamException) { }
        catch (Exception error) { Reply("error", error.Message); }
        finally { app.Dispatcher.BeginInvoke(new Action(() => app.Shutdown())); }
    }

    public static void Reply(string level, string text)
    {
        Send(new { level, text });
    }

    public static void Send(object message)
    {
        byte[] body = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(message));
        lock (OutputLock)
        {
            try
            {
                using (var output = new BinaryWriter(Console.OpenStandardOutput(), Encoding.UTF8, true))
                {
                    output.Write(body.Length);
                    output.Write(body);
                    output.Flush();
                }
            }
            catch (IOException) { }
        }
    }
}

sealed class Overlay
{
    readonly Window window;
    readonly DanmakuView view = new DanmakuView();
    readonly PlayerControls controls;
    Win.Rect controlBounds;
    readonly DispatcherTimer timer;
    readonly Stopwatch clock = Stopwatch.StartNew();
    IntPtr handle, source, monitor;
    double received = -100;
    double position, rate = 1, animationRate = 1, delay;
    bool moving, marker, affinityAttempted;
    int visibilityTicks;

    public Overlay()
    {
        controls = new PlayerControls(view);
        window = new Window {
            Content = view, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, Focusable = false, Width = 1, Height = 1
        };
        window.SourceInitialized += (sender, args) =>
        {
            handle = new WindowInteropHelper(window).Handle;
            Win.SetWindowLong(handle, -20, Win.GetWindowLong(handle, -20) | 0x20 | 0x80 | 0x08000000);
        };
        timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(75) };
        timer.Tick += (sender, args) => UpdateWindow();
        timer.Start();
        CompositionTarget.Rendering += (sender, args) =>
        {
            if (!window.IsVisible) return;
            double now = clock.Elapsed.TotalSeconds;
            double time = Math.Max(0, position + (moving ? (now - received) * animationRate - delay * rate : 0));
            view.Draw(time, marker ? now : -1);
        };
    }

    public void Receive(Dictionary<string, object> message)
    {
        string kind = (string)message["kind"];
        if (kind == "quality-options")
        {
            controls.UpdateQuality((object[])message["options"]);
            return;
        }
        if (kind == "preferences")
        {
            view.ApplyPreferences(OverlayPreferences.From(message));
            controls.Refresh();
            controls.ShowRules(message.ContainsKey("siteRuleCount") && Convert.ToInt32(message["siteRuleCount"]) > 0);
            Program.Reply("ok", (bool)message["profileFound"]
                ? ((bool)message["ruleSourceFound"] ? "已读取 B 站弹幕设置及可识别屏蔽规则" : "已读取 B 站弹幕设置；未找到可读取的站内屏蔽列表")
                : "未读取到 B 站的弹幕设置，使用默认样式和补充屏蔽词");
            return;
        }
        if (kind == "reset") { view.Clear(); return; }
        if (kind == "items")
        {
            view.AddSegment(Convert.ToInt32(message["segment"]), (object[])message["items"]);
            return;
        }
        if (kind != "state") return;
        double now = clock.Elapsed.TotalSeconds;
        double next = Convert.ToDouble(message["time"]);
        double estimated = position + (moving ? (now - received) * animationRate : 0);
        bool nextMoving = (bool)message["moving"];
        double nextRate = Convert.ToDouble(message["rate"]);
        bool reset = (bool)message["reset"] || Math.Abs(next - estimated) > 0.6;
        if (reset) view.Restart();
        // Slew the animation clock between browser updates without jumping the text.
        bool continuous = !reset && moving && nextMoving && rate == nextRate;
        position = continuous ? estimated : next;
        double adjustment = continuous ? (next - estimated) / 0.65 : 0;
        animationRate = nextRate + Math.Max(-nextRate * 0.12, Math.Min(nextRate * 0.12, adjustment));
        received = now;
        rate = nextRate;
        view.SetRate(rate);
        controls.Update(message);
        moving = nextMoving;
        delay = Convert.ToDouble(message["delay"]);
        marker = (bool)message["marker"];
        view.VideoAspect = Convert.ToDouble(message["aspect"]);
        if (source == IntPtr.Zero) UpdateWindow();
    }

    void UpdateWindow()
    {
        IntPtr foreground = Win.GetForegroundWindow();
        string process = Win.ProcessName(foreground);
        bool fresh = clock.Elapsed.TotalSeconds - received < 8;
        if (fresh && source == IntPtr.Zero && process == "chrome") source = foreground;
        bool show = fresh && source != IntPtr.Zero && Win.IsWindow(source) && !Win.IsIconic(source)
            && (foreground == source || process.StartsWith("losslessscaling", StringComparison.Ordinal));
        if (!show)
        {
            controls.Hide();
            if (window.IsVisible) window.Hide();
            return;
        }
        if (!window.IsVisible)
        {
            window.Show();
            visibilityTicks = 0;
            monitor = IntPtr.Zero;
        }
        if (!affinityAttempted)
        {
            affinityAttempted = true;
            bool excluded = Win.SetWindowDisplayAffinity(handle, 0x11);
            Program.Reply(excluded ? "ok" : "warning", excluded
                ? "弹幕窗口已启用捕获排除"
                : "Windows 未接受捕获排除，请确认使用 WGC 单窗口捕获");
        }
        IntPtr nextMonitor = Win.MonitorFromWindow(source, 2);
        if (nextMonitor != monitor || visibilityTicks++ % 4 == 0)
        {
            var info = new Win.MonitorInfo { Size = Marshal.SizeOf(typeof(Win.MonitorInfo)) };
            if (Win.GetMonitorInfo(nextMonitor, ref info))
            {
                Win.Rect bounds = info.Monitor;
                controlBounds = bounds;
                Win.SetWindowPos(handle, new IntPtr(-1), bounds.Left, bounds.Top,
                    bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, 0x10);
                monitor = nextMonitor;
            }
        }
        if (controlBounds.Right > controlBounds.Left) controls.Track(controlBounds);
    }
}

sealed class DanmakuView : FrameworkElement
{
    sealed class Comment
    {
        public double Time, Size;
        public int Mode, Color;
        public string Text, User;
        public bool Fixed { get { return Mode == 4 || Mode == 5; } }
        public int Group { get { return Mode >= 4 ? Mode : 1; } }
    }

    sealed class Sprite
    {
        public Comment Comment;
        public int Lane;
        public double Width, Height;
        public DrawingVisual Visual;
        public TranslateTransform Offset;
    }

    const int MaximumRolling = 12;
    const int MaximumFixed = 4;
    const int MaximumRollingLanes = 4;
    const int MaximumCandidatesPerFrame = 8;
    static readonly CultureInfo DanmakuCulture = CultureInfo.GetCultureInfo("zh-CN");
    double playbackRate = 1;
    int rollingCount, fixedCount;
    double renderedOpacity = -1;
    public OverlayPreferences Preferences = new OverlayPreferences();
    double ScrollTime { get { return 12.5 * (Preferences.SpeedSync ? 1 : playbackRate) / Preferences.Speed; } }
    double Lifetime(Comment comment) { return comment.Fixed ? 4 : ScrollTime; }
    readonly ContainerVisual visual = new ContainerVisual();
    readonly ContainerVisual textLayer = new ContainerVisual();
    readonly DrawingVisual diagnosticLayer = new DrawingVisual();
    bool diagnosticVisible;
    readonly Dictionary<int, List<Comment>> segments = new Dictionary<int, List<Comment>>();
    readonly List<Comment> comments = new List<Comment>();
    readonly List<Sprite> active = new List<Sprite>();
    Typeface font = DanmakuFont("Microsoft YaHei UI", true);
    FormattedText marker;
    double last = double.NegativeInfinity;
    Rect previousBounds;
    int next;
    public double VideoAspect = 16.0 / 9;

    public DanmakuView()
    {
        visual.Children.Add(textLayer);
        visual.Children.Add(diagnosticLayer);
        AddVisualChild(visual);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        IsHitTestVisible = false;
    }
    protected override int VisualChildrenCount { get { return 1; } }
    protected override Visual GetVisualChild(int index)
    {
        if (index != 0) throw new ArgumentOutOfRangeException("index");
        return visual;
    }

    public void ApplyPreferences(OverlayPreferences preferences)
    {
        Preferences = preferences;
        font = DanmakuFont(preferences.Font, preferences.Bold);
        Restart();
    }
    static Typeface DanmakuFont(string requested, bool bold)
    {
        var families = new List<string>();
        foreach (string name in (requested ?? "").Split(','))
        {
            string candidate = name.Trim();
            if (candidate == "黑体") candidate = "SimHei";
            if (candidate == "宋体") candidate = "SimSun";
            if (candidate == "微软雅黑") candidate = "Microsoft YaHei";
            if (candidate.Length == 0 || candidate[0] == '-' ||
                candidate.Equals("sans-serif", StringComparison.OrdinalIgnoreCase) ||
                candidate.Equals("serif", StringComparison.OrdinalIgnoreCase) ||
                candidate.Equals("system-ui", StringComparison.OrdinalIgnoreCase) ||
                candidate.Equals("monospace", StringComparison.OrdinalIgnoreCase)) continue;
            // Ignore browser-only font aliases before falling back to installed CJK sans families.
            foreach (FontFamily installed in Fonts.SystemFontFamilies)
            {
                if (!String.Equals(installed.Source, candidate, StringComparison.OrdinalIgnoreCase)) continue;
                if (!families.Contains(installed.Source)) families.Add(installed.Source);
                break;
            }
        }
        families.Add("Microsoft YaHei UI");
        families.Add("Microsoft YaHei");
        families.Add("SimHei");
        return new Typeface(new FontFamily(String.Join(", ", families)), FontStyles.Normal,
            bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
    }

    public void SetRate(double rate)
    {
        if (rate <= 0 || playbackRate == rate) return;
        playbackRate = rate;
        if (!Preferences.SpeedSync) Restart();
    }

    public void Clear() { segments.Clear(); comments.Clear(); Restart(); }
    public void Restart() { last = double.NegativeInfinity; ResetSprites(); }

    void ResetSprites()
    {
        active.Clear();
        rollingCount = fixedCount = 0;
        textLayer.Children.Clear();
    }

    void RemoveExpired(double time)
    {
        for (int index = active.Count - 1; index >= 0; index--)
        {
            var item = active[index];
            if (item.Comment.Time + Lifetime(item.Comment) > time) continue;
            if (item.Comment.Fixed) fixedCount--; else rollingCount--;
            textLayer.Children.Remove(item.Visual);
            active.RemoveAt(index);
        }
    }

    public void AddSegment(int index, object[] entries)
    {
        var list = new List<Comment>(entries.Length);
        foreach (object entry in entries)
        {
            var data = (Dictionary<string, object>)entry;
            list.Add(new Comment {
                Time = Convert.ToDouble(data["time"]), Size = Convert.ToDouble(data["size"]),
                Mode = Convert.ToInt32(data["mode"]), Color = Convert.ToInt32(data["color"]),
                Text = (string)data["text"], User = data.ContainsKey("user") ? (string)data["user"] : ""
            });
        }
        segments[index] = list;
        comments.Clear();
        foreach (var segment in segments.Values) comments.AddRange(segment);
        comments.Sort((left, right) => left.Time.CompareTo(right.Time));
        if (!double.IsNegativeInfinity(last))
        {
            if (active.Count == 0 && list.Exists(item => item.Time >= last - 0.5 && item.Time <= last)) Restart();
            else next = StartAt(last + 0.000001);
        }
    }

    int StartAt(double time)
    {
        int low = 0, high = comments.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (comments[mid].Time < time) low = mid + 1;
            else high = mid;
        }
        return low;
    }

    FormattedText Text(string text, double size, Brush brush)
    {
        return new FormattedText(text, DanmakuCulture, FlowDirection.LeftToRight,
            font, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }

    double Travel(Sprite item, double time, double width)
    {
        return (width + item.Width) * (time - item.Comment.Time) / ScrollTime;
    }

    int FindLane(Sprite item, int lanes, double width)
    {
        Comment comment = item.Comment;
        for (int lane = 0; lane < lanes; lane++)
        {
            bool occupied = false;
            foreach (var old in active)
            {
                if (old.Lane != lane || old.Comment.Group != comment.Group) continue;
                if (comment.Fixed) { occupied = true; break; }
                double beforeExit = old.Comment.Time + ScrollTime - comment.Time;
                double gap = Travel(old, comment.Time, width) - old.Width;
                double closing = Math.Max(0, (item.Width - old.Width) / ScrollTime);
                if (gap - closing * beforeExit < 18) { occupied = true; break; }
            }
            if (!occupied) return lane;
        }
        return -1;
    }

    void Spawn(Comment comment, double width, double scale, int lanes)
    {
        if ((comment.Fixed ? fixedCount >= MaximumFixed : rollingCount >= MaximumRolling) ||
            !Preferences.Visible(comment.Mode, comment.Color, comment.Text, comment.User)) return;
        int color = comment.Color;
        var brush = new SolidColorBrush(Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color));
        brush.Freeze();
        double size = Math.Min(36, comment.Size) * scale * Preferences.Size;
        var text = Text(comment.Text, size, brush);
        var item = new Sprite { Comment = comment, Width = text.WidthIncludingTrailingWhitespace, Height = text.Height };
        item.Lane = FindLane(item, lanes, width);
        if (item.Lane < 0) return;

        var shadow = Text(comment.Text, size, Brushes.Black);
        item.Offset = new TranslateTransform();
        item.Visual = new DrawingVisual { Transform = item.Offset };
        using (DrawingContext draw = item.Visual.RenderOpen())
        {
            if (Preferences.Stroke == 2)
                draw.DrawText(shadow, new Point(1.1, 1.1));
            else
            {
                double edge = Preferences.Stroke == 1 ? 0.65 : 0.9;
                draw.DrawText(shadow, new Point(-edge, 0));
                draw.DrawText(shadow, new Point(edge, edge));
            }
            draw.DrawText(text, new Point(0, 0));
        }
        if (comment.Fixed) fixedCount++; else rollingCount++;
        active.Add(item);
        textLayer.Children.Add(item.Visual);
    }

    public void Draw(double time, double diagnosticTime)
    {
        if (ActualWidth < 2 || ActualHeight < 2) return;
        double width = Math.Min(ActualWidth, ActualHeight * VideoAspect);
        double height = width / VideoAspect;
        Rect bounds = new Rect((ActualWidth - width) / 2, (ActualHeight - height) / 2, width, height);
        if (bounds != previousBounds)
        {
            previousBounds = bounds;
            var clip = new RectangleGeometry(bounds);
            clip.Freeze();
            visual.Clip = clip;
            Restart();
        }
        double scale = Preferences.BasePixels / 25 / VisualTreeHelper.GetDpi(this).DpiScaleY;
        double line = 35 * scale * Preferences.Size;
        double bottomMargin = Preferences.SubtitleMargin ? height * 0.15 : 0;
        int rollingLanes = Math.Min(MaximumRollingLanes,
            Math.Max(1, (int)(Math.Min(height * Preferences.Area, height - bottomMargin) / line)));
        int fixedLanes = Math.Min(2, Math.Max(1, (int)(height * 0.20 / line)));
        double opacity = Preferences.On ? Preferences.Opacity : 0;
        if (renderedOpacity != opacity)
        {
            textLayer.Opacity = opacity;
            renderedOpacity = opacity;
        }
        if (opacity <= 0)
        {
            if (active.Count != 0 || !double.IsNegativeInfinity(last)) Restart();
        }
        else if (time != last)
        {
            bool reset = double.IsNegativeInfinity(last) || time < last - 0.09 || time - last > 1;
            if (reset)
            {
                ResetSprites();
                next = StartAt(time - 0.45);
            }

            // For a dense burst, skip stale comments instead of making the UI catch up.
            int latest = StartAt(time + 0.000001);
            next = Math.Max(next, latest - MaximumCandidatesPerFrame);
            RemoveExpired(time);
            if (next < latest)
            {
                long budgetEnd = Stopwatch.GetTimestamp() + Math.Max(1, Stopwatch.Frequency / 500);
                do
                {
                    Comment comment = comments[next++];
                    if (comment.Time + Lifetime(comment) > time)
                        Spawn(comment, width, scale, comment.Fixed ? fixedLanes : rollingLanes);
                } while (next < latest && Stopwatch.GetTimestamp() < budgetEnd);
                next = latest;
            }
            last = time;

            foreach (var item in active)
            {
                double x = (width - item.Width) / 2;
                if (!item.Comment.Fixed) x = item.Comment.Mode == 6
                    ? Travel(item, time, width) - item.Width : width - Travel(item, time, width);
                double y = 8 + line * item.Lane;
                if (item.Comment.Mode == 4) y = height - bottomMargin - 8 - line * item.Lane - item.Height;
                item.Offset.X = bounds.Left + x;
                item.Offset.Y = bounds.Top + y;
            }
        }

        if (diagnosticTime >= 0 || diagnosticVisible)
        {
            using (DrawingContext draw = diagnosticLayer.RenderOpen())
            {
                if (diagnosticTime >= 0)
                {
                    if (marker == null) marker = Text("WGC OVERLAY TEST", 38, Brushes.Magenta);
                    double x = width - ((diagnosticTime * 400) % (width + marker.Width));
                    draw.DrawText(marker, new Point(bounds.Left + x, bounds.Top + height * 0.62));
                }
            }
            diagnosticVisible = diagnosticTime >= 0;
        }
    }
}

static class Win
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    public struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X, Y; }
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr handle);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle, out uint process);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] public static extern int GetWindowLong(IntPtr handle, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] public static extern int SetWindowLong(IntPtr handle, int index, int value);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr handle, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] public static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowDisplayAffinity(IntPtr handle, uint affinity);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int width, int height, uint flags);

    public static string ProcessName(IntPtr handle)
    {
        uint id;
        GetWindowThreadProcessId(handle, out id);
        if (id == 0) return "";
        try { using (var process = Process.GetProcessById((int)id)) return process.ProcessName.ToLowerInvariant().Replace(" ", ""); }
        catch (ArgumentException) { return ""; }
        catch (InvalidOperationException) { return ""; }
    }
}




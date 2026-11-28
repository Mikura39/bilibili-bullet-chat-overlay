using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

sealed class PlayerControls
{
    readonly Window window;
    readonly Slider seek, volume, opacity, size, scrollSpeed;
    readonly TextBlock time, ruleNotice;
    readonly Button qualityButton, fontButton, boldButton;
    readonly WrapPanel qualityChoices = new WrapPanel { Visibility = Visibility.Collapsed };
    readonly Polygon pointer;
    readonly string[] fonts = { "Microsoft YaHei UI", "SimHei", "SimSun", "Microsoft JhengHei UI", "Arial" };
    readonly Button play, mute, rateButton, comments, scroll, fixedComments, color;
    readonly StackPanel settings = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
    readonly DanmakuView view;
    readonly double[] speeds = { 0.5, 0.75, 1, 1.25, 1.5, 2, 3 };
    IntPtr handle;
    bool updating, pendingSeek, positioned;
    double duration, rate = 1, requestedTime;
    DateTime seekStarted, lastInside;
    Win.Rect lastBounds;
    Win.Point previousCursor;
    bool cursorPositionKnown;

    public PlayerControls(DanmakuView view)
    {
        this.view = view;
        var layout = new StackPanel { Margin = new Thickness(18, 3, 18, 9) };
        var background = new SolidColorBrush(Color.FromArgb(245, 23, 27, 34));
        var layers = new Grid();
        layers.Children.Add(new Border { Background = background, Child = layout });
        var cursorLayer = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        layers.Children.Add(cursorLayer);
        pointer = new Polygon {
            Points = new PointCollection { new Point(1, 1), new Point(1, 17), new Point(5.6, 12.8),
                new Point(9, 19), new Point(12, 17.5), new Point(8.9, 11.6), new Point(15, 11.6) },
            Fill = Brushes.White, Stroke = Brushes.Black, StrokeThickness = 1.3,
            Visibility = Visibility.Collapsed, IsHitTestVisible = false
        };
        cursorLayer.Children.Add(pointer);
        window = new Window { Content = layers, Cursor = Cursors.None, ForceCursor = true,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, Focusable = false, Width = 1, Height = 1 };
        window.SourceInitialized += (sender, args) =>
        {
            var source = (HwndSource)PresentationSource.FromVisual(window);
            handle = source.Handle;
            Win.SetWindowLong(handle, -20, Win.GetWindowLong(handle, -20) | 0x80 | 0x08000000);
            source.AddHook(DoNotActivate);
            if (!Win.SetWindowDisplayAffinity(handle, 0x11))
                Program.Reply("warning", "Windows 未接受控制栏捕获排除，请确认小黄鸭使用 WGC 单窗口捕获。");
        };

        CompositionTarget.Rendering += (sender, args) => DrawPointer();
        seek = MakeSlider(0, 1, 0, "播放进度");
        seek.AddHandler(UIElement.MouseLeftButtonUpEvent, new MouseButtonEventHandler((sender, args) =>
        {
            if (duration <= 0) return;
            pendingSeek = true;
            requestedTime = seek.Value;
            seekStarted = DateTime.UtcNow;
            Send("seek", requestedTime);
        }), true);
        seek.ValueChanged += (sender, args) => { if (!updating) ShowTime(args.NewValue); };
        layout.Children.Add(seek);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var commands = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 2, 0, 2) };
        var menus = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(menus, Dock.Right);
        commands.Children.Add(menus);
        commands.Children.Add(row);
        layout.Children.Add(commands);
        Add(row, "−10 秒", () => Send("seek", Math.Max(0, seek.Value - 10)));
        play = Add(row, "播放", () => Send("toggle"));
        Add(row, "+10 秒", () => Send("seek", Math.Min(duration, seek.Value + 10)));
        time = Label("00:00 / 00:00");
        row.Children.Add(time);
        mute = Add(row, "静音", () => Send("mute"));
        volume = MakeSlider(0, 1, 1, "音量");
        volume.Width = 80;
        volume.ValueChanged += (sender, args) => { if (!updating) Send("volume", args.NewValue); };
        row.Children.Add(volume);
        rateButton = Add(row, "1×", () =>
        {
            int index = Array.FindIndex(speeds, speed => speed > rate);
            rate = speeds[Math.Max(0, index)];
            rateButton.Content = rate.ToString("0.##", CultureInfo.InvariantCulture) + "×";
            Send("rate", rate);
        });
        qualityButton = Add(menus, "清晰度", () =>
        {
            qualityChoices.Visibility = qualityChoices.IsVisible ? Visibility.Collapsed : Visibility.Visible;
            settings.Visibility = Visibility.Collapsed;
            if (qualityChoices.IsVisible) Send("quality-list");
        });
        comments = Add(menus, "弹幕", () => { view.Preferences.On = !view.Preferences.On; Changed("on", view.Preferences.On); });
        Add(menus, "弹幕设置", () =>
        {
            settings.Visibility = settings.IsVisible ? Visibility.Collapsed : Visibility.Visible;
            qualityChoices.Visibility = Visibility.Collapsed;
        });
        Add(menus, "退出全屏", () => Send("exit"));

        layout.Children.Add(settings);
        layout.Children.Add(qualityChoices);
        opacity = AddSlider("不透明度", 0, 1, v => { view.Preferences.Opacity = v; Remember("opacity", v); });
        size = AddSlider("字号", 0.4, 2, v => { view.Preferences.Size = v; view.Restart(); Remember("size", v); });
        scrollSpeed = AddSlider("滚动速度", 0.4, 2, v =>
        {
            view.Preferences.Speed = v;
            view.Restart();
            Remember("speed", v);
        });
        scroll = Add(settings, "滚动", () => { view.Preferences.HideScroll = !view.Preferences.HideScroll; Changed("hideScroll", view.Preferences.HideScroll); });
        fixedComments = Add(settings, "固定", () =>
        {
            bool hide = !view.Preferences.HideTop || !view.Preferences.HideBottom;
            view.Preferences.HideTop = view.Preferences.HideBottom = hide;
            Changed("fixed", hide);
        });
        color = Add(settings, "彩色", () => { view.Preferences.HideColor = !view.Preferences.HideColor; Changed("hideColor", view.Preferences.HideColor); });
        fontButton = Add(settings, "字体", () =>
        {
            int index = Array.IndexOf(fonts, view.Preferences.Font);
            view.Preferences.Font = fonts[(index + 1) % fonts.Length];
            view.ApplyPreferences(view.Preferences);
            Changed("font", view.Preferences.Font);
        });
        boldButton = Add(settings, "粗体", () =>
        {
            view.Preferences.Bold = !view.Preferences.Bold;
            view.ApplyPreferences(view.Preferences);
            Changed("bold", view.Preferences.Bold);
        });
        Add(settings, "恢复站内设置", () => Send("reset-appearance"));
        ruleNotice = Label("");
        settings.Children.Add(ruleNotice);
        Refresh();
    }

    void DrawPointer()
    {
        if (!window.IsVisible) return;
        CursorPoint();
    }

    void CursorPoint()
    {
        Win.Point screen;
        if (!Win.GetCursorPos(out screen)) return;
        if (cursorPositionKnown && screen.X == previousCursor.X && screen.Y == previousCursor.Y) return;
        cursorPositionKnown = true;
        previousCursor = screen;
        Point point = window.PointFromScreen(new Point(screen.X, screen.Y));
        bool inside = point.X >= 0 && point.Y >= 0 && point.X < window.ActualWidth && point.Y < window.ActualHeight;
        pointer.Visibility = inside ? Visibility.Visible : Visibility.Collapsed;
        if (!inside) return;
        Canvas.SetLeft(pointer, point.X - 1);
        Canvas.SetTop(pointer, point.Y - 1);
    }

    public void ShowRules(bool found)
    {
        ruleNotice.Text = found ? "已经成功读取屏蔽词" : "未找到可读取的 B 站屏蔽列表";
        ruleNotice.Background = (Brush)new BrushConverter().ConvertFromString(found ? "#166534" : "#991B1B");
        ruleNotice.Padding = new Thickness(6, 3, 6, 3);
    }

    public void UpdateQuality(object[] options)
    {
        qualityChoices.Children.Clear();
        qualityButton.Content = "清晰度";
        if (options.Length == 0)
        {
            qualityChoices.Children.Add(Label("当前页面未提供可读取的清晰度选项"));
            return;
        }
        foreach (object option in options)
        {
            var info = (Dictionary<string, object>)option;
            int id = Convert.ToInt32(info["id"]);
            string label = (string)info["label"];
            bool current = (bool)info["current"];
            var button = Add(qualityChoices, current ? "✓ " + label : label, () =>
            {
                Send("quality", id);
            });
            button.IsEnabled = (bool)info["enabled"];
            if (current) qualityButton.Content = label;
        }
    }

    static IntPtr DoNotActivate(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message != 0x21) return IntPtr.Zero;
        handled = true;
        return new IntPtr(3);
    }

    public void Hide()
    {
        if (window.IsVisible) window.Hide();
        pointer.Visibility = Visibility.Collapsed;
        positioned = false;
        cursorPositionKnown = false;
    }

    public void Track(Win.Rect bounds)
    {
        Win.Point point;
        if (!Win.GetCursorPos(out point)) return;
        int height = qualityChoices.Visibility == Visibility.Visible ? 150 : settings.Visibility == Visibility.Visible ? 110 : 75;
        if (handle != IntPtr.Zero)
            height = (int)Math.Ceiling(height * VisualTreeHelper.GetDpi(window).DpiScaleY);
        int threshold = window.IsVisible ? height : 16;
        DateTime now = DateTime.UtcNow;
        bool inside = point.X >= bounds.Left && point.X < bounds.Right &&
            point.Y >= bounds.Bottom - threshold && point.Y < bounds.Bottom;
        if (inside || (window.IsVisible && window.IsMouseCaptureWithin)) lastInside = now;
        if ((now - lastInside).TotalMilliseconds > 650) { Hide(); return; }
        if (!window.IsVisible) window.Show();
        if (!positioned || lastBounds.Left != bounds.Left || lastBounds.Right != bounds.Right ||
            lastBounds.Bottom != bounds.Bottom || lastBounds.Top != height)
        {
            Win.SetWindowPos(handle, new IntPtr(-1), bounds.Left, bounds.Bottom - height,
                bounds.Right - bounds.Left, height, 0x10);
            cursorPositionKnown = false;
            lastBounds = bounds;
            lastBounds.Top = height;
            positioned = true;
        }
        else Win.SetWindowPos(handle, new IntPtr(-1), 0, 0, 0, 0, 0x13);
    }

    public void Update(Dictionary<string, object> state)
    {
        duration = Convert.ToDouble(state["duration"]);
        double current = Convert.ToDouble(state["time"]);
        rate = Convert.ToDouble(state["rate"]);
        bool muted = (bool)state["muted"];
        updating = true;
        if (!seek.IsMouseCaptureWithin)
        {
            if (pendingSeek && (Math.Abs(current - requestedTime) < 1 ||
                (DateTime.UtcNow - seekStarted).TotalSeconds > 2)) pendingSeek = false;
            seek.IsEnabled = duration > 0;
            seek.Maximum = Math.Max(1, duration);
            seek.Value = Math.Min(duration, pendingSeek ? requestedTime : current);
            ShowTime(seek.Value);
        }
        if (!volume.IsMouseCaptureWithin) volume.Value = muted ? 0 : Convert.ToDouble(state["volume"]);
        play.Content = (bool)state["paused"] ? "播放" : "暂停";
        mute.Content = muted ? "取消静音" : "静音";
        rateButton.Content = rate.ToString("0.##", CultureInfo.InvariantCulture) + "×";
        updating = false;
    }

    public void Refresh()
    {
        updating = true;
        var p = view.Preferences;
        opacity.Value = p.Opacity;
        size.Value = p.Size;
        scrollSpeed.Value = p.Speed;
        comments.Content = p.On ? "弹幕：开" : "弹幕：关";
        scroll.Content = p.HideScroll ? "滚动：关" : "滚动：开";
        fixedComments.Content = p.HideTop && p.HideBottom ? "固定：关" : "固定：开";
        color.Content = p.HideColor ? "彩色：关" : "彩色：开";
        fontButton.Content = "字体：" + p.Font;
        boldButton.Content = p.Bold ? "粗体：开" : "粗体：关";
        updating = false;
    }

    void Changed(string field, object value) { view.Restart(); Refresh(); Remember(field, value); }
    static void Remember(string field, object value)
    {
        Program.Send(new { kind = "control", action = "appearance", field, value });
    }
    void ShowTime(double seconds) { time.Text = Format(seconds) + " / " + Format(duration); }
    static string Format(double seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, Math.Min(359999, seconds)));
        return span.TotalHours < 1 ? span.ToString(@"mm\:ss") : span.ToString(@"hh\:mm\:ss");
    }
    static void Send(string action, double value = 0) { Program.Send(new { kind = "control", action, value }); }
    static TextBlock Label(string text)
    {
        return new TextBlock { Text = text, Foreground = new SolidColorBrush(Color.FromRgb(226, 234, 244)), Margin = new Thickness(6),
            VerticalAlignment = VerticalAlignment.Center };
    }
    static Button Add(Panel panel, string text, Action action)
    {
        var button = new Button { Content = text, Foreground = new SolidColorBrush(Color.FromRgb(226, 234, 244)),
            Background = new SolidColorBrush(Color.FromRgb(44, 52, 64)),
            BorderBrush = Brushes.Transparent, Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(4, 2, 4, 2), Focusable = false };
        button.Click += (sender, args) => action();
        panel.Children.Add(button);
        return button;
    }
    static Slider MakeSlider(double low, double high, double value, string tooltip)
    {
        return new Slider { Minimum = low, Maximum = high, Value = value, IsMoveToPointEnabled = true,
            Focusable = false, ToolTip = tooltip, Foreground = new SolidColorBrush(Color.FromRgb(100, 203, 233)) };
    }
    Slider AddSlider(string label, double min, double max, Action<double> update)
    {
        var slider = MakeSlider(min, max, 1, label);
        slider.Width = 80;
        settings.Children.Add(Label(label));
        settings.Children.Add(slider);
        slider.ValueChanged += (sender, args) => { if (!updating) update(args.NewValue); };
        return slider;
    }
}


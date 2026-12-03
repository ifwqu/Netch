using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.UI.Xaml.Navigation;
using Netch.App.Helpers;
using Netch.Enums;
using Netch.Models;
using Netch.Services;
using Netch.Utils;
using Windows.Foundation;
using Windows.UI;
using static Netch.App.Helpers.Ui;
using AppSession = Netch.App.Services.Session;

namespace Netch.App.Pages;

/// <summary>
///     First screen: what is running right now, which scene is active, how fast it moves.
///     Everything here reads live session state, nothing is hard-coded.
/// </summary>
public sealed partial class OverviewPage : Page
{
    private const int MaxConnectionRows = 6;
    private const int MaxGroupRows = 6;

    private bool _connectionsPending;
    private string _sceneSignature = string.Empty;
    private bool? _narrow;
    private int _lastActiveCount = -1;

    public OverviewPage()
    {
        InitializeComponent();
        CurveHost.SizeChanged += (_, _) => DrawCurve();
        DownSparkHost.SizeChanged += (_, _) => RefreshTraffic();
        UpSparkHost.SizeChanged += (_, _) => RefreshTraffic();
        SizeChanged += (_, e) => ApplyLayout(e.NewSize.Width);
        // 内容不足一屏时让 body 撑满视口，避免 * 行塌成 0；超出则交给外层滚动
        PageScroll.SizeChanged += (_, e) => PageBody.MinHeight = Math.Max(0, e.NewSize.Height);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private static AppSession Session => AppSession.Current;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Session.PropertyChanged += OnSessionChanged;
        ConnectionTrackerService.Instance.ConnectionsUpdated += OnConnectionsUpdated;
        RefreshAll();
        ApplyLayout(ActualWidth);
    }

    /// <summary>
    ///     Below roughly 760px of page width the 328px side column squeezes the table past readability,
    ///     so it drops under the connection list instead of shrinking further.
    /// </summary>
    private void ApplyLayout(double width)
    {
        if (width <= 0)
            return;

        var narrow = width < 760;
        if (_narrow == narrow)
            return;

        _narrow = narrow;
        if (narrow)
        {
            MainRightCol.Width = new GridLength(0);
            MainStackRow.Height = GridLength.Auto;
            Grid.SetRow(SideStack, 1);
            Grid.SetColumn(SideStack, 0);
            Grid.SetColumnSpan(SideStack, 2);
            SideStack.Margin = new Thickness(0, 15, 0, 0);
        }
        else
        {
            MainRightCol.Width = new GridLength(328);
            MainStackRow.Height = new GridLength(0);
            Grid.SetRow(SideStack, 0);
            Grid.SetColumn(SideStack, 1);
            Grid.SetColumnSpan(SideStack, 1);
            SideStack.Margin = new Thickness(0);
        }

        DrawCurve();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Session.PropertyChanged -= OnSessionChanged;
        ConnectionTrackerService.Instance.ConnectionsUpdated -= OnConnectionsUpdated;
    }

    private void OnSessionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppSession.RateHistory):
                DrawCurve();
                RefreshTraffic();
                break;
            case nameof(AppSession.Elapsed):
                RefreshService();
                break;
            case nameof(AppSession.State):
            case nameof(AppSession.ActiveScene):
            case nameof(AppSession.Progress):
            case nameof(AppSession.ErrorMessage):
            case nameof(AppSession.Latency):
            case nameof(AppSession.LatencyTesting):
            case nameof(AppSession.NatResult):
            case nameof(AppSession.NatTesting):
                RefreshAll();
                break;
            case nameof(AppSession.TotalBytes):
            case nameof(AppSession.BytesPerSecond):
            case nameof(AppSession.UploadBytesPerSecond):
                RefreshTraffic();
                break;
        }
    }

    private void OnConnectionsUpdated()
    {
        if (_connectionsPending)
            return;

        _connectionsPending = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _connectionsPending = false;
            RefreshConnections();
            RefreshDiagnostics();
        });
    }

    private void RefreshAll()
    {
        RefreshService();
        RefreshTraffic();
        RefreshScenes();
        RefreshDiagnostics();
        RefreshConnections();
        RefreshGroups();
    }

    private void RefreshService()
    {
        var session = Session;
        var scene = session.ActiveScene;
        var running = session.IsRunning;

        StatusDot.Fill = running ? SuccessProbe.Background : MutedProbe.Background;
        StatusText.Text = running ? "正在加速" : session.IsBusy ? "正在切换" : "未连接";
        StatusText.Foreground = Resource<Brush>(running ? "AccentTextFillColorPrimaryBrush" : "TextFillColorTertiaryBrush");
        StatusPill.Background = Resource<Brush>("NetchSurface");

        // 场景名是「进程名 / 模式 / 节点」拼出来的长串，不适合做 28px 大标题。
        // 状态词做主标题，场景名交给副行（那里本就是描述场景的位置）。
        HeadlineText.Text = running
            ? "网络已加速"
            : session.IsBusy ? session.Progress ?? "正在切换…" : "未连接";

        SublineText.Text = (running, scene) switch
        {
            (true, not null) => Shorten(scene.Name, 42),
            (false, _) when SceneService.Scenes.Count == 0 => "还没有场景，去「场景」页新建一个",
            _ => "点选下方场景即可开始加速"
        };

        PowerText.Text = running ? "停止加速" : "启动加速";
        PowerButton.Background = Resource<Brush>(running ? "NetchSurface" : "AccentFillColorDefaultBrush");
        PowerButton.BorderThickness = running ? new Thickness(1) : new Thickness(0);
        PowerText.Foreground = Resource<Brush>(running ? "TextFillColorPrimaryBrush" : "TextOnAccentFillColorPrimaryBrush");

        RunTimeValue.Text = running ? $"已运行 {Format.Elapsed(session.Elapsed)}" : string.Empty;

        var latency = session.LatencyTesting
            ? "…"
            : session.Latency is { } ms ? $"{ms} ms" : running ? "超时" : "—";
        var latencyOk = session.Latency is { } latencyMs && latencyMs < 300;
        // 第二通道：✓ / · / ! 让状态在色弱与灰度下也能区分，颜色只是辅助。
        DiagLatency.Text = (latencyOk ? "✓ " : session.Latency.HasValue && !session.LatencyTesting ? "! " : "· ") + latency;
        DiagLatencyBadge.Background = Resource<Brush>(latencyOk ? "NetchSuccessFill" : "NetchInnerFill");
        DiagLatency.Foreground = Resource<Brush>(latencyOk ? "NetchSuccess" : "NetchText2");

        var nat = session.NatTesting ? "…" : running ? Format.Nat(session.NatResult) : "—";
        var natOk = running && session.NatResult is { Length: > 0 } natResult &&
                    !natResult.Contains("Fail", StringComparison.OrdinalIgnoreCase);
        NatValue.Text = (natOk ? "✓ " : running && !session.NatTesting ? "! " : "· ") + nat;
        NatBadge.Background = Resource<Brush>(natOk ? "NetchSuccessFill" : "NetchInnerFill");
        NatValue.Foreground = Resource<Brush>(natOk ? "NetchSuccess" : "NetchText2");

        ExitText.Text = running && scene != null && SceneService.FindServer(scene) is { } server
            ? Format.NodeName(server)
            : "—";

        if (session.ErrorMessage is { Length: > 0 } error)
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
        }
        else
        {
            ErrorText.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>长进程场景名单行展示时从中段折叠，保留开头与结尾的可识别部分。</summary>
    private static string Shorten(string value, int max)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= max)
            return value;
        var head = max / 2;
        var tail = max - head - 1;
        return string.Concat(value.AsSpan(0, head), "…", value.AsSpan(value.Length - tail));
    }

    private static string DescribeScene(Scene scene)
    {
        var modes = SceneService.FindModes(scene);
        var server = SceneService.FindServer(scene);
        var modeText = modes.Count == 0 ? "—" : Format.ModeTypesSummary(modes, longName: modes.Count == 1);
        return server == null ? modeText : $"{modeText} · {Format.NodeName(server)}";
    }

    private void RefreshTraffic()
    {
        var session = Session;
        var (downValue, downUnit) = SplitRate(session.BytesPerSecond);
        var (upValue, upUnit) = SplitRate(session.UploadBytesPerSecond);
        DownValueText.Text = downValue;
        DownUnitText.Text = downUnit;
        UpValueText.Text = upValue;
        UpUnitText.Text = upUnit;

        TotalText.Text = Format.Bytes(session.TotalBytes);
        TotalFootText.Text = Format.Bytes(session.TotalBytes);

        var downHistory = session.RateHistory;
        var upHistory = session.UploadRateHistory;
        var peak = Math.Max(
            downHistory.Count == 0 ? 0 : downHistory.Max(),
            upHistory.Count == 0 ? 0 : upHistory.Max());
        var peakText = peak <= 0 ? "—" : Format.Rate((ulong)peak);
        PeakText.Text = peakText;
        DownPeakText.Text = $"峰值 {peakText}";
        UpPeakText.Text = $"峰值 {(upHistory.Count == 0 ? "—" : Format.Rate((ulong)upHistory.Max()))}";

        DrawSparks(downHistory.ToArray(), DownSpark, DownSparkHost);
        DrawSparks(upHistory.ToArray(), UpSpark, UpSparkHost);
    }

    /// <summary>把速率拆成数值与单位，让 KPI 的大数字保持同一字重层级。</summary>
    private static (string Value, string Unit) SplitRate(ulong bytesPerSecond)
    {
        var rate = Format.Rate(bytesPerSecond);
        var split = rate.IndexOf('/');
        return split < 0 ? (rate, string.Empty) : (rate[..split], rate[split..]);
    }

    private static void DrawSparks(IReadOnlyList<double> series, Polyline line, Canvas host)
    {
        var width = host.ActualWidth;
        var height = host.ActualHeight;
        if (width < 4 || height < 4 || series.Count < 2)
        {
            line.Points = new PointCollection();
            return;
        }

        var tail = series.TakeLast(24).ToArray();
        var peak = Math.Max(tail.Max(), 1024);
        var points = new PointCollection();
        for (var i = 0; i < tail.Length; i++)
        {
            var x = i * width / (tail.Length - 1);
            var y = height - Math.Clamp(tail[i] / peak, 0, 1) * (height - 3) - 1;
            points.Add(new Point(x, y));
        }
        line.Points = points;
    }

    private void DrawCurve()
    {
        // Canvas 自身不参与布局测量，ActualHeight 常为 0；用其父容器（固定 104 的 Grid）的高度。
        var width = CurveHost.ActualWidth;
        var height = PlotArea.ActualHeight;
        if (width < 4 || height < 60)
            return;

        var down = Session.RateHistory.ToArray();
        var up = Session.UploadRateHistory.ToArray();
        var plotHeight = height - 26; // 底部给图例留白
        var baseline = plotHeight - 1;

        if (down.Length < 2)
        {
            ClearCurves();
            PlotArea.Visibility = Visibility.Collapsed;
            CurveLegend.Visibility = Visibility.Collapsed;
            CurveEmpty.Visibility = Visibility.Visible;
            return;
        }

        PlotArea.Visibility = Visibility.Visible;
        CurveLegend.Visibility = Visibility.Visible;
        CurveEmpty.Visibility = Visibility.Collapsed;

        var scale = NiceScale(Math.Max(down.Max(), up.Max()));
        ScaleTop.Text = Format.Rate((ulong)scale);
        ScaleMid.Text = Format.Rate((ulong)(scale / 2));

        var downPoints = Project(down, width, baseline, scale);
        DownCurve.Points = downPoints;
        UpCurve.Points = Project(up, width, baseline, scale);
        DownArea.Points = Fill(downPoints, width, baseline);
    }

    private void ClearCurves()
    {
        DownCurve.Points = new PointCollection();
        UpCurve.Points = new PointCollection();
        DownArea.Points = new PointCollection();
        ScaleTop.Text = "—";
        ScaleMid.Text = "—";
    }

    private static PointCollection Project(IReadOnlyList<double> series, double width, double baseline, double scale)
    {
        var points = new PointCollection();
        if (series.Count < 2)
            return points;

        var plot = baseline - 3;
        // 只绘制真实样本并铺满宽度：启动 10 秒就是 10 个点均匀铺开，不再被 59 个假 0 压成孤峰。
        for (var i = 0; i < series.Count; i++)
        {
            var x = i * width / (series.Count - 1);
            var y = baseline - Math.Clamp(series[i] / scale, 0, 1) * plot;
            points.Add(new Point(x, y));
        }

        return points;
    }

    private static PointCollection Fill(PointCollection line, double width, double baseline)
    {
        if (line.Count == 0)
            return new PointCollection();

        var area = new PointCollection { new(line[0].X, baseline) };
        foreach (var point in line)
            area.Add(point);
        area.Add(new Point(line[^1].X, baseline));
        return area;
    }

    /// <summary>
    ///     Snap the axis to 1/2/5 × 10^n. Scaling to the sample maximum would reshape the same traffic
    ///     differently every second, which makes the curve impossible to compare across time.
    /// </summary>
    private static double NiceScale(double peak)
    {
        var target = Math.Max(peak * 1.15, 1024);
        var exp = Math.Pow(10, Math.Floor(Math.Log10(target)));
        var n = target / exp;
        var step = n <= 1 ? 1d : n <= 2 ? 2d : n <= 5 ? 5d : 10d;
        return step * exp;
    }

    private void RefreshScenes()
    {
        var scenes = SceneService.Scenes;
        var signature = string.Join('|', scenes.Select(s => $"{s.Id}:{s.Name}")) + "#" + Session.ActiveScene?.Id;
        if (signature == _sceneSignature)
            return;

        _sceneSignature = signature;
        SceneHost.Children.Clear();
        SceneHint.Text = scenes.Count == 0 ? "尚未创建场景" : $"{scenes.Count} 个场景";

        var active = Session.ActiveScene;
        foreach (var scene in scenes)
        {
            var isActive = Session.IsRunning && active?.Id == scene.Id;
            var button = new Button
            {
                Content = new TextBlock
                {
                    Text = scene.Name,
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 220
                },
                Tag = scene,
                Style = Resource<Style>(isActive ? "NetchChipActive" : "NetchChip")
            };
            ToolTipService.SetToolTip(button, DescribeScene(scene));
            button.Click += Scene_Click;
            SceneHost.Children.Add(button);
        }

        if (scenes.Count == 0)
        {
            var create = new Button { Content = "新建场景", Style = Resource<Style>("NetchChipActive") };
            create.Click += (_, _) => App.MainWindow?.Navigate("Scenes");
            SceneHost.Children.Add(create);
        }
    }

    private async void Scene_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Scene scene })
            return;

        try
        {
            await Session.ToggleAsync(scene);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to toggle scene from overview");
        }
    }

    private void RefreshDiagnostics()
    {
        var settings = Global.Settings;
        PortText.Text = $"{settings.HTTPLocalPort} / {settings.Socks5LocalPort}";

        var connections = ConnectionTrackerService.Instance.ActiveConnections;
        var count = connections.Count;
        var processes = connections
            .Select(c => c.ProcessName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        ActiveText.Text = count.ToString();
        ProcessText.Text = processes.ToString();
        ConnCountText.Text = count.ToString();
        ActiveFootText.Text = count.ToString();
        KpiConnValue.Text = count.ToString();
        KpiProcessText.Text = $"涉及 {processes} 个进程";
    }

    private void RefreshConnections()
    {
        ConnectionHost.Children.Clear();
        var rows = ConnectionTrackerService.Instance.ActiveConnections
            .OrderByDescending(c => c.DownSpeedBps + c.UpSpeedBps)
            .Take(MaxConnectionRows)
            .ToArray();

        ConnectionEmpty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (rows.Length == 0)
        {
            ConnectionEmptyHint.Text = Session.IsRunning
                ? "加速已开启，尚无进程流量经过；访问网页后会自动出现在这里"
                : "启动场景后，这里会按进程显示每条流量的走向";
            return;
        }

        foreach (var row in rows)
        {
            var grid = new Grid
            {
                ColumnSpacing = 12,
                Height = 42,
                Padding = new Thickness(15, 0, 15, 0)
            };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });

            var name = string.IsNullOrEmpty(row.ProcessName) ? $"PID {row.Pid}" : row.ProcessName;

            var icon = new Border
            {
                Width = 21,
                Height = 21,
                CornerRadius = new CornerRadius(6),
                Background = ProcBrush(name),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = name[..1].ToUpperInvariant(),
                    FontSize = 11.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
            nameStack.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 11.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            nameStack.Children.Add(new TextBlock
            {
                Text = $"PID {row.Pid}",
                FontSize = 11.5,
                Foreground = MutedProbe.Background
            });

            var proc = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 9,
                VerticalAlignment = VerticalAlignment.Center
            };
            proc.Children.Add(icon);
            proc.Children.Add(nameStack);

            var target = new TextBlock
            {
                Text = row.Endpoint,
                FontSize = 11.5,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = SecondaryProbe.Background
            };

            var protocol = new Border
            {
                MinWidth = 34,
                Padding = new Thickness(0, 2, 0, 2),
                CornerRadius = new CornerRadius(3),
                Background = Resource<Brush>("NetchInnerFill"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock
                {
                    Text = row.Protocol,
                    FontSize = 11.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = SecondaryProbe.Background
                }
            };

            var up = new TextBlock
            {
                Text = Format.Rate(row.UpSpeedBps),
                FontSize = 11.5,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = SecondaryProbe.Background
            };

            var down = new TextBlock
            {
                Text = Format.Rate(row.DownSpeedBps),
                FontSize = 11.5,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = SecondaryProbe.Background
            };

            Grid.SetColumn(target, 1);
            Grid.SetColumn(protocol, 2);
            Grid.SetColumn(up, 3);
            Grid.SetColumn(down, 4);

            grid.Children.Add(proc);
            grid.Children.Add(target);
            grid.Children.Add(protocol);
            grid.Children.Add(up);
            grid.Children.Add(down);
            ConnectionHost.Children.Add(grid);
        }
    }

    private static readonly string[] ProcPalette =
    [
        "#3B5BDB", "#0CA678", "#E8590C", "#7048E8", "#1971C2", "#C2255C", "#2F9E44", "#D9480F"
    ];

    private static Brush ProcBrush(string name)
    {
        var hash = 0;
        foreach (var ch in name)
            hash = (hash * 31 + ch) & 0x7FFFFFFF;

        var hex = ProcPalette[hash % ProcPalette.Length];
        return new SolidColorBrush(Windows.UI.Color.FromArgb(
            255,
            Convert.ToByte(hex.Substring(1, 2), 16),
            Convert.ToByte(hex.Substring(3, 2), 16),
            Convert.ToByte(hex.Substring(5, 2), 16)));
    }

    private void RefreshGroups()
    {
        GroupHost.Children.Clear();
        var servers = Global.Settings.Server;

        var groups = servers
            .GroupBy(s => string.IsNullOrWhiteSpace(s.Group) ? Constants.DefaultGroup : s.Group)
            .OrderByDescending(g => g.Count())
            .Take(MaxGroupRows)
            .ToArray();

        NodeTotalText.Text = $"{groups.Length} 组 · {servers.Count} 节点";

        if (groups.Length == 0)
        {
            GroupHost.Children.Add(new TextBlock
            {
                Text = "尚未导入节点",
                FontSize = 11.5,
                Margin = new Thickness(15, 12, 15, 12),
                Foreground = MutedProbe.Background
            });
            return;
        }

        foreach (var group in groups)
        {
            var tested = group.Where(s => s.Delay > 0).Select(s => s.Delay).ToArray();
            var best = tested.Length == 0 ? 0 : tested.Min();
            var ok = best > 0 && best < 300;

            var row = new StackPanel { Padding = new Thickness(15, 6, 15, 6), Spacing = 6 };

            var line = new Grid { ColumnSpacing = 10 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });

            var dot = new Ellipse
            {
                Width = 5,
                Height = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = Resource<Brush>(tested.Length == 0 ? "TextFillColorTertiaryBrush" : ok ? "SystemFillColorSuccessBrush" : "AccentFillColorDefaultBrush")
            };

            var label = new TextBlock
            {
                Text = group.Key,
                FontSize = 11.5,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };

            var count = new TextBlock
            {
                Text = group.Count().ToString(),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = MutedProbe.Background
            };

            var latencyGlyph = tested.Length == 0 ? "· " : ok ? "✓ " : "! ";
            var latency = new TextBlock
            {
                Text = latencyGlyph + (tested.Length == 0 ? "未测速" : $"{best} ms"),
                FontSize = 11.5,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Resource<Brush>(tested.Length == 0 ? "NetchText3" : ok ? "NetchSuccess" : "NetchWarning")
            };

            Grid.SetColumn(label, 1);
            Grid.SetColumn(count, 2);
            Grid.SetColumn(latency, 3);
            line.Children.Add(dot);
            line.Children.Add(label);
            line.Children.Add(count);
            line.Children.Add(latency);

            var track = new Border
            {
                Height = 3,
                Background = Resource<Brush>("NetchInnerFill"),
                CornerRadius = new CornerRadius(2)
            };
            // 延迟越低条越长，未测速留 8% 作为占位提示。
            var fillRatio = tested.Length == 0 ? 0.08 : Math.Clamp(1.0 - best / 600.0, 0.12, 1.0);
            var fill = new Border
            {
                Width = 0,
                Height = 3,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = Resource<Brush>(ok ? "SystemFillColorSuccessBrush" : "AccentFillColorDefaultBrush"),
                CornerRadius = new CornerRadius(2)
            };
            track.Loaded += (_, _) => fill.Width = Math.Max(4, track.ActualWidth * fillRatio);
            track.Child = fill;

            row.Children.Add(line);
            row.Children.Add(track);
            GroupHost.Children.Add(row);
        }
    }

    private async void Power_Click(object sender, RoutedEventArgs e)
    {
        var scene = Session.ActiveScene ?? SceneService.Scenes.FirstOrDefault();
        if (scene == null)
        {
            App.MainWindow?.Navigate("Scenes");
            return;
        }

        try
        {
            await Session.ToggleAsync(scene);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to toggle session from overview");
        }
    }

    private async void Retest_Click(object sender, RoutedEventArgs e)
    {
        RetestButton.IsEnabled = false;
        try
        {
            await Session.RetestLatencyAsync();
            await Session.RetestNatAsync();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to retest from overview");
        }
        finally
        {
            RetestButton.IsEnabled = true;
            RefreshService();
        }
    }

    private void AllConnections_Click(object sender, RoutedEventArgs e) => App.MainWindow?.Navigate("Connections");
}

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

    public OverviewPage()
    {
        InitializeComponent();
        CurveHost.SizeChanged += (_, _) => DrawCurve();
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
        LatencyValue.Text = latency;
        DiagLatency.Text = latency;

        NatValue.Text = session.NatTesting ? "…" : running ? Format.Nat(session.NatResult) : "—";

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
        UpRateText.Text = Format.Rate(session.UploadBytesPerSecond);
        DownRateText.Text = Format.Rate(session.BytesPerSecond);
        TotalText.Text = Format.Bytes(session.TotalBytes);
        TotalFootText.Text = Format.Bytes(session.TotalBytes);
        var history = session.RateHistory;
        PeakText.Text = history.Count == 0 ? "—" : Format.Rate((ulong)history.Max());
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
            return;
        }

        var scale = NiceScale(Math.Max(down.Max(), up.Max()));
        ScaleText.Text = Format.Rate((ulong)scale);

        DownCurve.Points = Project(down, width, baseline, scale);
        UpCurve.Points = Project(up, width, baseline, scale);
        DownArea.Points = Fill(Project(down, width, baseline, scale), width, baseline);
    }

    private void ClearCurves()
    {
        DownCurve.Points = new PointCollection();
        UpCurve.Points = new PointCollection();
        DownArea.Points = new PointCollection();
        ScaleText.Text = "—";
    }

    private static PointCollection Project(IReadOnlyList<double> series, double width, double baseline, double scale)
    {
        var points = new PointCollection();
        if (series.Count < 2)
            return points;

        var plot = baseline - 3;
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
        var area = new PointCollection { new(0, baseline) };
        foreach (var point in line)
            area.Add(point);
        area.Add(new Point(width, baseline));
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
            return;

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
                    FontSize = 10,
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
                FontSize = 10.5,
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
                    FontSize = 10,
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

            var grid = new Grid
            {
                ColumnSpacing = 10,
                Height = 35,
                Padding = new Thickness(15, 0, 15, 0)
            };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });

            var dot = new Ellipse
            {
                Width = 5,
                Height = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = Resource<Brush>(tested.Length == 0 ? "TextFillColorTertiaryBrush" : "AccentFillColorDefaultBrush")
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
                FontSize = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = MutedProbe.Background
            };

            var latency = new TextBlock
            {
                Text = tested.Length == 0 ? "未测速" : $"{tested.Min()} ms",
                FontSize = 10.5,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Resource<Brush>(tested.Length == 0 ? "TextFillColorTertiaryBrush" : "SystemFillColorSuccessBrush")
            };

            Grid.SetColumn(label, 1);
            Grid.SetColumn(count, 2);
            Grid.SetColumn(latency, 3);

            grid.Children.Add(dot);
            grid.Children.Add(label);
            grid.Children.Add(count);
            grid.Children.Add(latency);
            GroupHost.Children.Add(grid);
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

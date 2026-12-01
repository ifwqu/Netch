using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Netch.App.Helpers;
using Netch.Enums;
using Netch.Models;
using Netch.Services;
using Netch.Utils;
using Windows.Foundation;
using static Netch.App.Helpers.Ui;
using AppSession = Netch.App.Services.Session;

namespace Netch.App.Pages;

/// <summary>
///     First screen: what is running right now, which scene is active, how fast it moves.
///     Everything here reads live session state, nothing is hard-coded.
/// </summary>
public sealed partial class OverviewPage : Page
{
    private const int MaxConnectionRows = 5;
    private const int MaxGroupRows = 5;

    private bool _connectionsPending;
    private string _sceneSignature = string.Empty;

    public OverviewPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private static AppSession Session => AppSession.Current;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Session.PropertyChanged += OnSessionChanged;
        ConnectionTrackerService.Instance.ConnectionsUpdated += OnConnectionsUpdated;
        RefreshAll();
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

        StatusDot.Fill = running
            ? SuccessProbe.Background
            : MutedProbe.Background;
        StatusText.Text = running ? "运行中" : session.IsBusy ? "切换中" : "未连接";
        StatusPill.Background = running ? PillActiveProbe.Background : PillIdleProbe.Background;

        HeadlineText.Text = running && scene != null
            ? scene.Name
            : session.IsBusy ? session.Progress ?? "正在切换…" : "未连接";

        SublineText.Text = (running, scene) switch
        {
            (true, not null) => DescribeScene(scene),
            (false, _) when SceneService.Scenes.Count == 0 => "还没有场景，去「场景」页新建一个",
            _ => "点选下方场景即可开始加速"
        };

        PowerButton.Content = running ? "停止" : "启动";
        PowerButton.Style = Resource<Style>(running ? "NetchChip" : "NetchChipActive");

        RunTimeValue.Text = running ? Format.Elapsed(session.Elapsed) : "—";
        LatencyValue.Text = session.LatencyTesting
            ? "…"
            : session.Latency is { } ms ? $"{ms} ms" : running ? "超时" : "—";
        NatValue.Text = session.NatTesting ? "…" : running ? Format.Nat(session.NatResult) : "—";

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
        var history = session.RateHistory;
        PeakText.Text = history.Count == 0 ? "峰值 —" : $"峰值 {Format.Rate((ulong)history.Max())}";
    }

    private void DrawCurve()
    {
        var history = Session.RateHistory.ToArray();
        if (history.Length < 2)
        {
            Curve.Points = new PointCollection();
            return;
        }

        var max = history.Max();
        if (max < 1)
        {
            Curve.Points = new PointCollection { new(0, 99.4), new(1000, 99.4) };
            return;
        }

        var points = new PointCollection();
        for (var i = 0; i < history.Length; i++)
        {
            var x = i * 1000.0 / (history.Length - 1);
            var y = 100 - history[i] / max * 94;
            points.Add(new Point(x, y));
        }

        Curve.Points = points;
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
        PortText.Text = $"HTTP {settings.HTTPLocalPort} · SOCKS {settings.Socks5LocalPort}";

        var connections = ConnectionTrackerService.Instance.ActiveConnections;
        ActiveText.Text = connections.Count.ToString();
        ProcessText.Text = connections.Select(c => c.ProcessName).Distinct(StringComparer.OrdinalIgnoreCase).Count().ToString();
    }

    private void RefreshConnections()
    {
        ConnectionHost.Children.Clear();
        var rows = ConnectionTrackerService.Instance.ActiveConnections
            .OrderByDescending(c => c.DownSpeedBps + c.UpSpeedBps)
            .Take(MaxConnectionRows)
            .ToArray();

        if (rows.Length == 0)
        {
            ConnectionHost.Children.Add(new TextBlock
            {
                Text = Session.IsRunning ? "当前没有活跃连接" : "连接尚未建立",
                FontSize = 12,
                Margin = new Thickness(0, 14, 0, 14),
                Foreground = MutedProbe.Background
            });
            return;
        }

        foreach (var row in rows)
        {
            var grid = new Grid { ColumnSpacing = 8, Height = 27 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });

            var name = new TextBlock
            {
                Text = string.IsNullOrEmpty(row.ProcessName) ? $"PID {row.Pid}" : row.ProcessName,
                FontSize = 12,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            var target = new TextBlock
            {
                Text = row.Endpoint,
                FontSize = 12,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = SecondaryProbe.Background
            };
            var protocol = new TextBlock
            {
                Text = row.Protocol,
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = MutedProbe.Background
            };
            var rate = new TextBlock
            {
                Text = Format.Rate(row.DownSpeedBps + row.UpSpeedBps),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = SecondaryProbe.Background
            };

            Grid.SetColumn(target, 1);
            Grid.SetColumn(protocol, 2);
            Grid.SetColumn(rate, 3);
            grid.Children.Add(name);
            grid.Children.Add(target);
            grid.Children.Add(protocol);
            grid.Children.Add(rate);
            ConnectionHost.Children.Add(grid);
        }
    }

    private void RefreshGroups()
    {
        GroupHost.Children.Clear();
        var servers = Global.Settings.Server;
        NodeTotalText.Text = $"{servers.Count} 个节点";

        var groups = servers
            .GroupBy(s => string.IsNullOrWhiteSpace(s.Group) ? Constants.DefaultGroup : s.Group)
            .OrderByDescending(g => g.Count())
            .Take(MaxGroupRows)
            .ToArray();

        if (groups.Length == 0)
        {
            GroupHost.Children.Add(new TextBlock
            {
                Text = "尚未导入节点",
                FontSize = 12,
                Margin = new Thickness(0, 12, 0, 12),
                Foreground = MutedProbe.Background
            });
            return;
        }

        foreach (var group in groups)
        {
            var tested = group.Where(s => s.Delay > 0).Select(s => s.Delay).ToArray();
            var grid = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 2, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = group.Key,
                FontSize = 12.5,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            var detail = new TextBlock
            {
                Text = tested.Length == 0 ? $"{group.Count()} 节点" : $"{group.Count()} 节点 · {tested.Min()} ms",
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Resource<Brush>(tested.Length == 0 ? "TextFillColorTertiaryBrush" : "SystemFillColorSuccessBrush")
            };

            Grid.SetColumn(detail, 1);
            grid.Children.Add(label);
            grid.Children.Add(detail);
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

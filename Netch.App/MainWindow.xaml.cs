using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Netch.App.Pages;
using Netch.App.Helpers;
using Netch.Controllers;
using Netch.Enums;
using Windows.Graphics;
using Windows.UI;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace Netch.App;

public sealed partial class MainWindow : Window
{
    private const int DefaultWidth = 1180;
    private const int DefaultHeight = 800;
    private const int MinimumWidth = 800;
    private const int MinimumHeight = 600;

    private static readonly Dictionary<string, Type> PageTypes = new()
    {
        ["Overview"] = typeof(OverviewPage),
        ["Scenes"] = typeof(ScenesPage),
        ["Nodes"] = typeof(NodesPage),
        ["Modes"] = typeof(ModesPage),
        ["Connections"] = typeof(ConnectionsPage),
        ["Downloads"] = typeof(DownloadsPage),
        ["Logs"] = typeof(LogsPage),
        ["About"] = typeof(AboutPage),
        ["Settings"] = typeof(SettingsPage)
    };

    private readonly HWND _hwnd;
    private readonly Dictionary<string, RadioButton> _navItems = new();
    private double _minimumSizeScale;
    private object? _navigationParameter;
    private string _currentTag = "Overview";
    private bool _forceReload;
    private bool _navReady;

    public MainWindow()
    {
        InitializeComponent();
        _hwnd = new HWND(Win32Interop.GetWindowFromWindowId(AppWindow.Id));

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Netch.ico"));
        BrandVersion.Text = UpdateChecker.Version;
        Title = $"Netch {UpdateChecker.Version}";

        var scale = PInvoke.GetDpiForWindow(_hwnd) / 96.0;
        WindowSize.Center(this, this, (int)(DefaultWidth * scale), (int)(DefaultHeight * scale));
        RootGrid.Loaded += (_, _) =>
        {
            ApplyNavVisuals();
            var root = RootGrid.XamlRoot;
            WindowSize.Center(this, this, (int)(DefaultWidth * root.RasterizationScale), (int)(DefaultHeight * root.RasterizationScale));
            ApplyMinimumSize(root.RasterizationScale);
            root.Changed += (_, _) => ApplyMinimumSize(root.RasterizationScale);
        };

        ApplyTheme(Global.Settings.Theme);
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            UpdateCaptionButtons();
            ApplyNavVisuals();
        };
        AppWindow.Closing += AppWindow_Closing;

        _navItems["Overview"] = NavOverview;
        _navItems["Scenes"] = NavScenes;
        _navItems["Nodes"] = NavNodes;
        _navItems["Modes"] = NavModes;
        _navItems["Connections"] = NavConnections;
        _navItems["Downloads"] = NavDownloads;
        _navItems["Logs"] = NavLogs;
        _navItems["About"] = NavAbout;
        _navItems["Settings"] = NavSettings;
        _navReady = true;
        NavOverview.IsChecked = true;

        Services.Downloads.Changed += UpdateDownloadBadge;
        Services.Session.Current.DependencyCheckFailed += OnDependencyCheckFailed;
        Services.Session.Current.PropertyChanged += OnSessionChanged;
        UpdateSessionStatus();
        Closed += (_, _) =>
        {
            Services.Downloads.Changed -= UpdateDownloadBadge;
            Services.Session.Current.DependencyCheckFailed -= OnDependencyCheckFailed;
            Services.Session.Current.PropertyChanged -= OnSessionChanged;
        };
    }

    private async void OnDependencyCheckFailed(Models.Scene scene, string scopeTitle, IReadOnlyList<Models.DependencyIssue> issues)
    {
        try
        {
            BringToFront();
            if (RootGrid.XamlRoot is not { } root)
            {
                Services.Session.Current.ErrorMessage = new Models.DependencyException(scopeTitle, issues).Message;
                return;
            }

            if (!await Dialogs.DependencyDialog.ShowAsync(root, scene, scopeTitle, issues, () => Services.Session.Current.StartAsync(scene)))
                Services.Session.Current.ErrorMessage = new Models.DependencyException(scopeTitle, issues).Message;
        }
        catch (Exception e)
        {
            Log.Warning(e, "Failed to show dependency dialog");
            Services.Session.Current.ErrorMessage = new Models.DependencyException(scopeTitle, issues).Message;
        }
    }

    private void OnSessionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Services.Session.State) or nameof(Services.Session.ActiveScene) or nameof(Services.Session.Latency) or "Progress")
            UpdateSessionStatus();
    }

    /// <summary>侧栏底部那行状态：内核是否在跑，跑的是哪个场景。</summary>
    private void UpdateSessionStatus()
    {
        var session = Services.Session.Current;
        var running = session.IsRunning;
        KernelDot.Fill = running ? AccentProbe.Background : NavFgProbe.Background;
        KernelDot.Opacity = running ? 1 : 0.45;
        KernelTitle.Text = running && session.ActiveScene is { } scene
            ? $"运行中 · {scene.Name}"
            : session.IsBusy ? "正在切换…" : "未连接";
        KernelDetail.Text = running
            ? session.Latency is >= 0 ? $"延迟 {session.Latency} ms" : "延迟测试中…"
            : "本地内核";
    }

    private void UpdateDownloadBadge()
    {
        var count = Services.Downloads.PendingCount;
        DownloadBadgeText.Text = count.ToString();
        DownloadBadgeHost.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Selects the navigation item with this tag, e.g. "Nodes".</summary>
    public void Navigate(string tag, object? parameter = null, bool force = false)
    {
        if (!PageTypes.ContainsKey(tag))
            return;

        if (!force && parameter == null && _currentTag == tag)
            return;

        _forceReload = force;
        var item = _navItems[tag];
        if (item.IsChecked == true)
        {
            _navigationParameter = null;
            _currentTag = tag;
            ApplyNavVisuals();
            GoTo(tag, parameter, force);
            _forceReload = false;
        }
        else
        {
            _navigationParameter = parameter;
            _currentTag = tag;
            item.IsChecked = true;
        }
    }

    public void ReloadLanguage()
    {
        Services.Tray.Current.ReloadLanguage();
        foreach (var (tag, item) in _navItems)
        {
            var label = Utils.i18N.Translate(tag);
            AutomationProperties.SetName(item, label);
            foreach (var text in Descendants(item).OfType<TextBlock>().Where(t => t.Tag is not "keep"))
                text.Text = label;
        }

        Navigate(_currentTag, force: true);
    }

    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (App.IsExiting)
            return;

        args.Cancel = true;
        if (Global.Settings.ExitWhenClosed)
            await App.ExitAsync();
        else
            App.HideToTray();
    }

    public ElementTheme Theme => RootGrid.RequestedTheme;

    internal ElementTheme ActualTheme => RootGrid.ActualTheme;

    public void ApplyTheme(AppTheme theme)
    {
        RootGrid.RequestedTheme = theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        UpdateCaptionButtons();
    }

    public void BringToFront()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();

        AppWindow.Show();
        Activate();
        PInvoke.SetForegroundWindow(_hwnd);
    }

    /// <summary>
    ///     The presenter takes physical pixels and keeps them when the window moves to a display with another
    ///     scale, so the 800×600 minimum is applied again for each scale.
    /// </summary>
    private void ApplyMinimumSize(double scale)
    {
        if (scale == _minimumSizeScale || AppWindow.Presenter is not OverlappedPresenter presenter)
            return;

        _minimumSizeScale = scale;
        var border = WindowSize.InvisibleBorder(this);
        presenter.PreferredMinimumWidth = (int)(MinimumWidth * scale) + border.Width;
        presenter.PreferredMinimumHeight = (int)(MinimumHeight * scale) + border.Height;
    }

    /// <summary>The system draws the caption buttons, so they do not follow RequestedTheme on their own.</summary>
    private void UpdateCaptionButtons()
    {
        var dark = RootGrid.ActualTheme == ElementTheme.Dark;
        var titleBar = AppWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = dark ? Colors.White : Color.FromArgb(0xE4, 0, 0, 0);
        titleBar.ButtonHoverForegroundColor = titleBar.ButtonForegroundColor;
        titleBar.ButtonPressedForegroundColor = titleBar.ButtonForegroundColor;
        titleBar.ButtonInactiveForegroundColor = dark ? Color.FromArgb(0x5D, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x5C, 0, 0, 0);
        titleBar.ButtonHoverBackgroundColor = dark ? Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x09, 0, 0, 0);
        titleBar.ButtonPressedBackgroundColor = dark ? Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x06, 0, 0, 0);
    }

    private void NavItem_Checked(object sender, RoutedEventArgs e)
    {
        if (!_navReady || sender is not RadioButton { Tag: string tag })
            return;

        var parameter = _navigationParameter;
        _navigationParameter = null;
        _currentTag = tag;
        ApplyNavVisuals();
        GoTo(tag, parameter, _forceReload);
        _forceReload = false;
    }

    private void NavItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: "Modes" } && ContentFrame.Content is ModesPage modes)
            modes.ReturnToList();
    }

    private void GoTo(string tag, object? parameter, bool reload)
    {
        var pageType = PageTypes[tag];
        if (!reload && ContentFrame.CurrentSourcePageType == pageType && parameter == null)
            return;

        ContentFrame.Navigate(pageType, parameter, new EntranceNavigationTransitionInfo());
        ContentFrame.BackStack.Clear();
    }

    /// <summary>选中态改不了模板里已生成的文字颜色，这里直接刷一遍前景色。</summary>
    private void ApplyNavVisuals()
    {
        var normal = NavFgProbe.Background;
        var selected = NavSelFgProbe.Background;
        var accent = AccentProbe.Background;
        foreach (var (tag, item) in _navItems)
            Recolor(item, tag == _currentTag ? selected : normal, tag == _currentTag ? accent : null);
    }

    private static void Recolor(DependencyObject root, Brush brush, Brush? iconBrush = null)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            switch (child)
            {
                case TextBlock { Tag: "keep" }:
                    break;
                case TextBlock text:
                    text.Foreground = brush;
                    break;
                case FontIcon icon:
                    icon.Foreground = iconBrush ?? brush;
                    break;
            }

            Recolor(child, brush);
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child))
                yield return nested;
        }
    }
}

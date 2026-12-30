using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using QuickTranslate.Services;
using WpfBorder = System.Windows.Controls.Border;
using WpfButton = System.Windows.Controls.Button;
using WpfKey = System.Windows.Input.Key;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfTextBlock = System.Windows.Controls.TextBlock;

namespace QuickTranslate.Windows;

public partial class UpdateWindow : Window
{
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _downloadCts;
    private string? _releaseUrl;
    private string? _installerName;
    private string? _installerUrl;
    private string? _downloadedPath;

    /// <summary>由 App 注入：启动安装包后优雅退出当前进程。</summary>
    public Action? RequestExit { get; set; }

    public UpdateWindow()
    {
        InitializeComponent();
        MaxHeight = Math.Min(600, SystemParameters.WorkArea.Height);
        Closed += (_, _) =>
        {
            CancelCheck();
            CancelDownload();
            StatusIconRotation.BeginAnimation(RotateTransform.AngleProperty, null);
        };
    }

    private async void Window_OnLoaded(object sender, RoutedEventArgs e) => await RunCheckAsync();

    private async Task RunCheckAsync()
    {
        CancelCheck();
        using var cts = new CancellationTokenSource();
        _cts = cts;
        try
        {
            SetChecking();
            var result = await UpdateService.CheckAsync(cts.Token);
            if (!cts.IsCancellationRequested) Apply(result);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            LogService.Error("更新窗口：检查流程异常", ex);
            if (!cts.IsCancellationRequested)
            {
                Apply(new UpdateCheckResult(UpdateStatus.Failed,
                    "检查更新失败：程序遇到意外错误，详情已写入日志。", AppVersion.Value));
            }
        }
        finally
        {
            if (ReferenceEquals(_cts, cts)) _cts = null;
        }
    }

    private void SetChecking()
    {
        SetStatusHeader("正在检查更新", "↻", "AccentTextBrush", "HighlightBrush");
        SetDetail("正在连接 GitHub…");
        if (SystemParameters.ClientAreaAnimation)
        {
            StatusIconRotation.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.2)) { RepeatBehavior = RepeatBehavior.Forever });
        }
        CurrentVersionText.Text = AppVersion.Display;
        LatestVersionPanel.Visibility = Visibility.Collapsed;
        NotesPanel.Visibility = Visibility.Collapsed;
        NotesText.Text = string.Empty;
        DownloadProgressPanel.Visibility = Visibility.Collapsed;
        DownloadProgressBar.IsIndeterminate = false;
        DownloadProgressBar.Value = 0;
        DownloadProgressText.Text = string.Empty;
        CheckedAtText.Text = string.Empty;
        _releaseUrl = null;
        _installerName = null;
        _installerUrl = null;
        _downloadedPath = null;
        ReleasePageButton.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        DownloadButton.Visibility = Visibility.Collapsed;
        DownloadButton.IsEnabled = true;
    }

    private void Apply(UpdateCheckResult result)
    {
        _releaseUrl = result.ReleaseUrl;
        _installerName = result.InstallerName;
        _installerUrl = result.InstallerUrl;
        _downloadedPath = null;
        StatusIconRotation.BeginAnimation(RotateTransform.AngleProperty, null);
        CurrentVersionText.Text = UpdateService.Format(result.CurrentVersion);
        LatestVersionText.Text = result.LatestVersion is { } latest ? UpdateService.Format(latest) : string.Empty;
        LatestVersionPanel.Visibility = result.LatestVersion is null ? Visibility.Collapsed : Visibility.Visible;

        string detail;
        switch (result.Status)
        {
            case UpdateStatus.Available:
                SetStatusHeader("发现新版本", "↑", "AccentTextBrush", "HighlightBrush");
                if (result.InstallerName is { } installer)
                {
                    detail = $"已匹配当前{UpdateService.CurrentEditionLabel}：\n{installer}";
                    if (result.Notes is null) detail += "\n（GitHub API 受限，暂未拉取发布说明）";
                }
                else
                {
                    detail = result.Message;
                }
                break;
            case UpdateStatus.UpToDate:
                SetStatusHeader("已是最新版本", "✓", "SuccessBrush", "UpdateSuccessTint");
                detail = string.Empty;
                break;
            default:
                SetStatusHeader("检查更新失败", "!", "ErrorBrush", "UpdateErrorTint");
                detail = result.Message;
                break;
        }

        SetDetail(detail);
        bool available = result.Status == UpdateStatus.Available;
        bool failed = result.Status == UpdateStatus.Failed;
        bool canDirectDownload = available && !string.IsNullOrEmpty(_installerName) && !string.IsNullOrEmpty(_installerUrl);
        LatestVersionText.SetResourceReference(WpfTextBlock.ForegroundProperty, available ? "AccentTextBrush" : "TextBrush");
        NotesText.Text = result.Notes ?? string.Empty;
        NotesPanel.Visibility = NotesText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (NotesPanel.Visibility == Visibility.Visible) NotesScroll.ScrollToTop();
        CheckedAtText.Text = $"检查于 {DateTime.Now:HH:mm:ss}";
        RetryButton.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        ReleasePageButton.Visibility = canDirectDownload ? Visibility.Visible : Visibility.Collapsed;
        DownloadButton.Content = canDirectDownload
            ? "下载更新"
            : (available ? "打开下载页面" : "查看发布页面");
        DownloadButton.SetResourceReference(WpfButton.StyleProperty, available ? "PrimaryButton" : "ActionButton");
        DownloadButton.IsEnabled = true;
        DownloadButton.Visibility = Visibility.Visible;
    }

    private void SetStatusHeader(string title, string icon, string foreground, string background)
    {
        TitleText.Text = title;
        StatusIcon.Text = icon;
        StatusIcon.SetResourceReference(WpfTextBlock.ForegroundProperty, foreground);
        StatusTile.SetResourceReference(WpfBorder.BackgroundProperty, background);
    }

    private void SetDetail(string detail, bool isError = false)
    {
        StatusText.Text = detail;
        StatusText.Visibility = detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        StatusText.SetResourceReference(WpfTextBlock.ForegroundProperty, isError ? "ErrorBrush" : "MutedBrush");
    }

    private async void Download_OnClick(object sender, RoutedEventArgs e)
    {
        if (_downloadedPath is { } readyPath && File.Exists(readyPath))
        {
            LaunchInstaller(readyPath);
            return;
        }

        if (_downloadCts is not null)
        {
            CancelDownload();
            return;
        }

        if (string.IsNullOrEmpty(_installerUrl) || string.IsNullOrEmpty(_installerName))
        {
            OpenReleasePage();
            return;
        }

        await RunDownloadAsync(_installerUrl, _installerName);
    }

    private async Task RunDownloadAsync(string url, string fileName)
    {
        CancelDownload();
        using var cts = new CancellationTokenSource();
        _downloadCts = cts;

        DownloadProgressPanel.Visibility = Visibility.Visible;
        DownloadProgressBar.IsIndeterminate = true;
        DownloadProgressBar.Value = 0;
        DownloadProgressText.Text = "正在连接 GitHub…";
        DownloadButton.Content = "取消下载";
        DownloadButton.SetResourceReference(WpfButton.StyleProperty, "ActionButton");
        SetDetail($"正在下载 {fileName}");

        var progress = new Progress<(long Received, long? Total)>(p =>
        {
            if (!ReferenceEquals(_downloadCts, cts) || cts.IsCancellationRequested) return;
            if (p.Total is > 0 and long total)
            {
                double percent = Math.Clamp(p.Received * 100.0 / total, 0, 100);
                DownloadProgressBar.IsIndeterminate = false;
                DownloadProgressBar.Value = percent;
                DownloadProgressText.Text = $"{FormatSize(p.Received)} / {FormatSize(total)}（{percent:0}%）";
            }
            else
            {
                DownloadProgressBar.IsIndeterminate = true;
                DownloadProgressText.Text = $"已下载 {FormatSize(p.Received)}…";
            }
        });

        try
        {
            string path = await UpdateService.DownloadInstallerAsync(url, fileName, progress, cts.Token);
            if (!ReferenceEquals(_downloadCts, cts) || cts.IsCancellationRequested) return;

            _downloadedPath = path;
            DownloadProgressBar.IsIndeterminate = false;
            DownloadProgressBar.Value = 100;
            DownloadProgressText.Text = "下载完成，点击「立即安装」开始更新";
            SetDetail($"已下载至：{path}");
            DownloadButton.Content = "立即安装";
            DownloadButton.SetResourceReference(WpfButton.StyleProperty, "PrimaryButton");
            LogService.Info($"检查更新：安装包下载完成（{fileName}）");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            DownloadProgressPanel.Visibility = Visibility.Collapsed;
            SetDetail("已取消下载。");
            DownloadButton.Content = "下载更新";
            DownloadButton.SetResourceReference(WpfButton.StyleProperty, "PrimaryButton");
        }
        catch (Exception ex)
        {
            LogService.Error("检查更新：下载安装包失败", ex);
            DownloadProgressPanel.Visibility = Visibility.Collapsed;
            SetDetail("下载失败，请检查网络或代理后重试，也可以点「发布页」手动下载。", isError: true);
            DownloadButton.Content = "重试下载";
            DownloadButton.SetResourceReference(WpfButton.StyleProperty, "PrimaryButton");
        }
        finally
        {
            if (ReferenceEquals(_downloadCts, cts)) _downloadCts = null;
        }
    }

    private void LaunchInstaller(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            LogService.Info("检查更新：已启动安装程序并准备退出");
            RequestExit?.Invoke();
        }
        catch (Exception ex)
        {
            LogService.Error("检查更新：启动安装程序失败", ex);
            SetDetail($"无法启动安装程序，请手动运行：{path}", isError: true);
        }
    }

    private void ReleasePage_OnClick(object sender, RoutedEventArgs e) => OpenReleasePage();

    private void OpenReleasePage()
    {
        string url = UpdateService.IsSafeGitHubUrl(_releaseUrl) ? _releaseUrl! : UpdateService.ReleasesPageUrl;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            LogService.Info("检查更新：已打开发布页面");
        }
        catch (Exception ex)
        {
            LogService.Error("检查更新：打开发布页面失败", ex);
            SetDetail("无法自动打开浏览器，请手动访问：" + url, isError: true);
        }
    }

    private static string FormatSize(long bytes) =>
        bytes >= 1024 * 1024
            ? $"{bytes / (1024.0 * 1024.0):0.0} MB"
            : $"{Math.Max(1, bytes / 1024.0):0} KB";

    private async void Retry_OnClick(object sender, RoutedEventArgs e) => await RunCheckAsync();

    private void Close_OnClick(object sender, RoutedEventArgs e) => Close();

    private void Window_OnPreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == WpfKey.Escape) Close();
    }

    private void CancelCheck()
    {
        var cts = _cts;
        _cts = null;
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (Exception ex) { LogService.Warn("检查更新：取消在途请求失败", ex); }
    }

    private void CancelDownload()
    {
        var cts = _downloadCts;
        _downloadCts = null;
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (Exception ex) { LogService.Warn("检查更新：取消下载失败", ex); }
    }
}

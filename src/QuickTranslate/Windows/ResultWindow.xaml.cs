using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using QuickTranslate.Models;
using QuickTranslate.Native;
using QuickTranslate.Services;
using Cursors = System.Windows.Input.Cursors;
using Button = System.Windows.Controls.Button;
using WpfTextBlock = System.Windows.Controls.TextBlock;

namespace QuickTranslate.Windows;

public partial class ResultWindow : Window
{
    private readonly DispatcherTimer _presenceTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(60),
    };

    private string? _copyText;
    private readonly object _textPanel;
    private ScreenshotTranslationView? _screenshot;
    private System.Drawing.Point _anchor;
    private Action? _switchAction;
    private bool _forceClose;
    private bool _lButtonWasDown;
    private bool _clickArmed;

    /// <summary>窗口被隐藏时通知 App 取消在途的翻译/识别请求，避免迟到的结果把窗口弹回来。</summary>
    public event Action? Hidden;

    public ResultWindow()
    {
        InitializeComponent();
        _textPanel = Content;
        PronounceSourceButton.FeedbackChanged += message =>
        {
            PronunciationStatus.Text = message ?? string.Empty;
            PronunciationStatus.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        };

        // 未激活的窗口通过轮询检测外部点击。
        _presenceTimer.Tick += OnPresenceTick;

        Closing += (_, e) =>
        {
            if (_forceClose) return;
            e.Cancel = true;
            HideWindow();
        };
    }

    public void HideWindow()
    {
        _presenceTimer.Stop();
        if (!IsVisible) return;
        Hide();
        ResetScreenshot();
        SetSource(null, null);
        Hidden?.Invoke();
    }

    public void ForceClose()
    {
        _presenceTimer.Stop();
        _forceClose = true;
        Close();
    }

    public void ShowLoading(string message, string? pronunciationSource = null)
    {
        SetDefinitionLines(null);
        HeaderText.Text = "QuickTranslate";
        SetSource(pronunciationSource, pronunciationSource);
        ResultText.Text = message;
        ResultText.SetResourceReference(WpfTextBlock.ForegroundProperty, "MutedBrush");
        ResultBorder.Cursor = Cursors.Arrow;
        SetAction(null, null);
        SetHint(string.Empty);
        _copyText = null;
        ShowNearCursor();
    }

    public void ShowResult(string source, string translated, string? pronunciationSource = null)
    {
        SetDefinitionLines(null);
        HeaderText.Text = "译文";
        SetSource(source, pronunciationSource);
        ResultText.Text = translated;
        ResultText.SetResourceReference(WpfTextBlock.ForegroundProperty, "TextBrush");
        ResultBorder.Cursor = Cursors.Hand;
        SetAction(null, null);
        SetHint("点击译文复制");
        _copyText = translated;
        ShowNearCursor();
    }

    internal void ShowScreenshot(Bitmap bitmap, System.Drawing.Rectangle bounds, RecognizedText recognition,
        BaiduTranslator.ScreenshotTranslation translation)
    {
        _screenshot = new ScreenshotTranslationView(bitmap, recognition, translation);
        SizeToContent = SizeToContent.Manual;
        MinWidth = 0;
        MaxWidth = double.PositiveInfinity;
        Content = _screenshot;

        // 截图和窗口都用 Win32 物理像素定位，包括副屏和负坐标。
        var handle = new WindowInteropHelper(this).EnsureHandle();
        NativeMethods.PositionWindow(handle, bounds);
        if (!IsVisible) Show();
        StartPresenceWatch();
    }

    private void ResetScreenshot()
    {
        if (_screenshot is null) return;
        _screenshot.ContextMenu.IsOpen = false;
        _screenshot = null;
        Content = _textPanel;
        Width = double.NaN;
        Height = double.NaN;
        MinWidth = 280;
        MaxWidth = 520;
        SizeToContent = SizeToContent.WidthAndHeight;
    }

    public void ShowDefinitions(string source, IReadOnlyList<string> definitions)
    {
        HeaderText.Text = "词典释义";
        SetDefinitionLines(definitions);
        SetSource(source, EnglishChineseDictionary.NormalizeWord(source));
        SetAction(null, null);
        SetHint("点击任一条释义复制");
        _copyText = null;
        ShowNearCursor();
    }

    public void ShowError(
        string message, string? switchLabel = null, Action? switchAction = null, bool keepPronunciation = false)
    {
        SetDefinitionLines(null);
        HeaderText.Text = "处理失败";
        string? pronunciationSource = keepPronunciation ? PronounceSourceButton.SpeechText : null;
        SetSource(pronunciationSource, pronunciationSource);
        ResultText.Text = message;
        ResultText.SetResourceReference(WpfTextBlock.ForegroundProperty, "ErrorBrush");
        ResultBorder.Cursor = Cursors.Arrow;
        SetAction(switchLabel, switchAction);
        SetHint(string.Empty);
        _copyText = null;
        ShowNearCursor();
    }

    private void SetDefinitionLines(IReadOnlyList<string>? definitions)
    {
        DefinitionItems.ItemsSource = definitions;
        DefinitionsScroll.Visibility = definitions is null ? Visibility.Collapsed : Visibility.Visible;
        ResultScroll.Visibility = definitions is null ? Visibility.Visible : Visibility.Collapsed;
        if (definitions is null) ResultScroll.ScrollToTop();
        else DefinitionsScroll.ScrollToTop();
    }

    private void SetSource(string? source, string? pronunciationSource)
    {
        SourceText.Text = source?.Replace('\r', ' ').Replace('\n', ' ') ?? string.Empty;
        PronounceSourceButton.SpeechText = pronunciationSource;
        PronounceSourceButton.Visibility = pronunciationSource is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetAction(string? label, Action? action)
    {
        _switchAction = action;
        SwitchButton.Content = label ?? string.Empty;
        SwitchButton.Visibility = action is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetHint(string text, bool isError = false)
    {
        HintText.Text = text;
        HintText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        HintText.SetResourceReference(WpfTextBlock.ForegroundProperty, isError ? "ErrorBrush" : "MutedBrush");
    }

    /// <summary>
    /// 每次显示重置点击状态：显示瞬间左键若已按下（刚拖完选区），那次抬升不算新点击，
    /// 必须观察到完整的「按下 → 抬起」周期才判定，否则译文会被自己刚松开的那一下立刻关掉。
    /// </summary>
    private void StartPresenceWatch()
    {
        _presenceTimer.Stop();
        _lButtonWasDown = NativeMethods.IsLeftButtonDown();
        _clickArmed = false;
        _presenceTimer.Start();
    }

    private void OnPresenceTick(object? sender, EventArgs e)
    {
        if (!IsVisible)
        {
            _presenceTimer.Stop();
            return;
        }

        // 只处理悬浮窗出现后的完整点击。
        bool down = NativeMethods.IsLeftButtonDown();
        if (_screenshot?.ContextMenu.IsOpen == true)
        {
            _lButtonWasDown = down;
            _clickArmed = false;
            return;
        }
        if (!_lButtonWasDown && down) _clickArmed = true;
        if (_clickArmed && _lButtonWasDown && !down)
        {
            _clickArmed = false;
            if (!IsCursorInsideWindow())
            {
                HideWindow();
                return;
            }
        }
        _lButtonWasDown = down;
    }

    /// <summary>
    /// 用窗口的物理屏幕矩形判断光标是否在窗内。PointToScreen 与 GetCursorPos 都是物理像素，
    /// 不需要 DIP 换算；TransformFromDevice 返回的是屏幕坐标而非窗口坐标，用它会把窗内点误判成窗外。
    /// </summary>
    private bool IsCursorInsideWindow()
    {
        if (PresentationSource.FromVisual(this) is null) return false;
        try
        {
            var physical = NativeMethods.GetCursorPosition();
            var topLeft = PointToScreen(new System.Windows.Point(0, 0));
            var bottomRight = PointToScreen(new System.Windows.Point(ActualWidth, ActualHeight));
            return physical.X >= topLeft.X && physical.X <= bottomRight.X
                && physical.Y >= topLeft.Y && physical.Y <= bottomRight.Y;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void ShowNearCursor()
    {
        ResetScreenshot();
        // 翻译完成时沿用最初的锚点，避免用户点发音后悬浮窗追着鼠标跳动。
        bool opening = !IsVisible;
        if (opening) _anchor = NativeMethods.GetCursorPosition();

        var cursor = _anchor;
        double scale = NativeMethods.GetMonitorScale(cursor);
        var screen = System.Windows.Forms.Screen.FromPoint(cursor);
        var handle = new WindowInteropHelper(this).EnsureHandle();
        int offsetPx = (int)Math.Round(16 * scale);
        int marginPx = (int)Math.Round(12 * scale);

        void PositionNearCursor()
        {
            var size = NativeMethods.GetWindowSize(handle);
            int widthPx = size.Width > 0 ? size.Width : (int)Math.Round(ActualWidth * scale);
            int heightPx = size.Height > 0 ? size.Height : (int)Math.Round(ActualHeight * scale);
            int minX = screen.Bounds.Left + marginPx;
            int minY = screen.Bounds.Top + marginPx;
            int maxX = Math.Max(minX, screen.Bounds.Right - marginPx - widthPx);
            int maxY = Math.Max(minY, screen.Bounds.Bottom - marginPx - heightPx);
            int x = Math.Clamp(cursor.X + offsetPx, minX, maxX);
            int y = Math.Clamp(cursor.Y + offsetPx, minY, maxY);
            NativeMethods.MoveWindow(handle, x, y);
        }

        if (opening)
        {
            // ShowActivated=False：只显示，不激活、不抢走正在打字的焦点。
            // 先把隐藏窗口移入目标显示器以匹配 DPI，再透明完成显示与布局，消除二次弹出闪跳。
            int preX = Math.Clamp(cursor.X + offsetPx, screen.Bounds.Left, Math.Max(screen.Bounds.Left, screen.Bounds.Right - 1));
            int preY = Math.Clamp(cursor.Y + offsetPx, screen.Bounds.Top, Math.Max(screen.Bounds.Top, screen.Bounds.Bottom - 1));
            NativeMethods.MoveWindow(handle, preX, preY);
            Opacity = 0;
            try
            {
                Show();
                UpdateLayout();
                PositionNearCursor();
                // 若显示后发生 DPI 切换导致物理尺寸变化，再校正一次。
                UpdateLayout();
                PositionNearCursor();
            }
            finally
            {
                Opacity = 1;
            }
            StartPresenceWatch();
        }
        else
        {
            UpdateLayout();
            PositionNearCursor();
        }
    }

    private void ResultBorder_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (string.IsNullOrEmpty(_copyText)) return;
        if (ClipboardService.Copy(_copyText))
        {
            SetHint("已复制译文");
            _copyText = null;
            ResultBorder.Cursor = Cursors.Arrow;
        }
        else
        {
            SetHint("剪贴板被占用，请再点一次译文。", isError: true);
        }
    }

    private void SwitchButton_OnClick(object sender, RoutedEventArgs e)
    {
        var action = _switchAction;
        HideWindow();
        action?.Invoke();
    }

    private void DefinitionButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: string definition }) return;
        bool copied = ClipboardService.Copy(definition);
        SetHint(copied ? "已复制释义" : "剪贴板被占用，请再点一次释义。", isError: !copied);
    }
}

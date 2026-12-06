using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickTranslate.Models;
using QuickTranslate.Services;
using Brushes = System.Windows.Media.Brushes;
using Cursors = System.Windows.Input.Cursors;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;
using MenuItem = System.Windows.Controls.MenuItem;
using WpfSize = System.Windows.Size;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace QuickTranslate.Windows;

public partial class ScreenshotTranslationView : WpfUserControl
{
    private readonly string _translation;

    internal ScreenshotTranslationView(Bitmap bitmap, RecognizedText recognition,
        BaiduTranslator.ScreenshotTranslation translation)
    {
        InitializeComponent();
        _translation = translation.Text;
        OriginalImage.Source = CreateImageSource(bitmap);
        ScreenshotPixels.Width = bitmap.Width;
        ScreenshotPixels.Height = bitmap.Height;

        if (translation.Lines is not { } lines)
        {
            FullTranslationPanel.Visibility = Visibility.Visible;
            FullTranslationText.Text = _translation;
            return;
        }

        var background = (System.Windows.Media.Brush)FindResource("TranslationBackground");
        var imageBounds = new Rect(0, 0, bitmap.Width, bitmap.Height);
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length == 0) continue;
            RectangleF relative = recognition.Lines[i].RelativeBounds;
            var box = new Rect(relative.X * bitmap.Width, relative.Y * bitmap.Height,
                relative.Width * bitmap.Width, relative.Height * bitmap.Height);
            box.Inflate(2, 1);
            box.Intersect(imageBounds);
            if (box.IsEmpty || box.Width < 1 || box.Height < 1) continue;

            TextBlock text = CreateLineText(lines[i], box.Size);
            var label = new Border
            {
                Background = background,
                Width = box.Width,
                Height = box.Height,
                ClipToBounds = true,
                Padding = new Thickness(2, 0, 2, 0),
                Cursor = Cursors.Hand,
                ToolTip = lines[i],
                Child = text,
            };
            label.MouseLeftButtonUp += CopyTranslation_OnClick;
            Canvas.SetLeft(label, box.X);
            Canvas.SetTop(label, box.Y);
            TranslationLines.Children.Add(label);
        }
    }

    private static BitmapSource CreateImageSource(Bitmap bitmap)
    {
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
            ImageLockMode.ReadOnly, DrawingPixelFormat.Format32bppArgb);
        try
        {
            // 屏幕截图的 Alpha 通道可能为空，按不透明的 BGR 像素显示。
            var image = BitmapSource.Create(bitmap.Width, bitmap.Height, 96, 96, PixelFormats.Bgr32, null,
                data.Scan0, data.Stride * data.Height, data.Stride);
            image.Freeze();
            return image;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static TextBlock CreateLineText(string translation, WpfSize size)
    {
        var text = new TextBlock
        {
            Text = translation,
            Foreground = Brushes.White,
            FontSize = Math.Max(1, size.Height * 0.8),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        text.Measure(new WpfSize(double.PositiveInfinity, double.PositiveInfinity));

        double width = Math.Max(1, size.Width - 4);
        double scale = Math.Min(1, Math.Min(width / text.DesiredSize.Width, size.Height / text.DesiredSize.Height));
        double minimumFontSize = Math.Min(9, text.FontSize);
        text.FontSize = Math.Max(minimumFontSize, text.FontSize * scale);
        if (size.Height >= 2.5 * text.FontSize) text.TextWrapping = TextWrapping.Wrap;
        return text;
    }

    private void ToggleTranslation_OnClick(object sender, RoutedEventArgs e)
    {
        TranslationLayer.Visibility = ((MenuItem)sender).IsChecked ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CopyTranslation_OnClick(object sender, RoutedEventArgs e)
    {
        CopyMenuItem.Header = ClipboardService.Copy(_translation) ? "已复制 · 再次复制" : "剪贴板被占用 · 重试复制";
    }
}

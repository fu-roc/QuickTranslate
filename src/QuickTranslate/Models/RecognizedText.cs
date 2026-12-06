namespace QuickTranslate.Models;

// 坐标相对于整张截图，缩放和对比度预处理不会改变译文在截图上的位置。
internal readonly record struct RecognizedLine(string Text, RectangleF RelativeBounds);

internal sealed record RecognizedText(string Text, IReadOnlyList<RecognizedLine> Lines);

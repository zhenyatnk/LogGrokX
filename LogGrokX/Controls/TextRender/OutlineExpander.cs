using System;
using System.Windows;
using System.Windows.Media;

namespace LogGrokX.Controls.TextRender;

public enum OutlineExpanderState
{
    Collapsed,
    ExpandedUpper,
    ExpandedLower
}

public static class OutlineExpander
{
    public static void Draw(DrawingContext drawingContext, Rect rect, OutlineExpanderState state, Pen pen,
        float pixelsPerDip)
    {
        var size = state switch
        {
            OutlineExpanderState.Collapsed => new Size(1, 1),
            OutlineExpanderState.ExpandedLower => new Size(3, 4),
            OutlineExpanderState.ExpandedUpper => new Size(3, 4),
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unexpected state value")
        };

        var normalizedByWidth = new Size(rect.Width, rect.Width / size.Width * size.Height);
        var currentSize = normalizedByWidth.Height <= rect.Height
            ? normalizedByWidth
            : new Size(rect.Height / size.Height * size.Width, rect.Height);
        var width = currentSize.Width;
        var height = currentSize.Height;
        var xOffset = rect.X + (rect.Width - width) / 2;
        var yOffset = rect.Y + (rect.Height - height) / 2;

        double Round(double value) => Math.Round(value * pixelsPerDip, MidpointRounding.ToEven) / pixelsPerDip;

        void DrawLine(double x1, double y1, double x2, double y2)
        {
            drawingContext.DrawLine(pen,
                new Point(Round(x1 + xOffset), Round(y1 + yOffset)),
                new Point(Round(x2 + xOffset), Round(y2 + yOffset)));
        }

        const double halfPixel = 0.5;
        var guidelines = new GuidelineSet();
        guidelines.GuidelinesX.Add(halfPixel);
        guidelines.GuidelinesX.Add(width + halfPixel);
        guidelines.GuidelinesX.Add(Round(width / 2) + halfPixel);
        guidelines.GuidelinesX.Add(Round(width / 6) + halfPixel);
        guidelines.GuidelinesX.Add(Round(width * 5 / 6) + halfPixel);
        guidelines.GuidelinesY.Add(halfPixel);

        switch (state)
        {
            case OutlineExpanderState.Collapsed:
                guidelines.GuidelinesY.Add(height - halfPixel);
                drawingContext.PushGuidelineSet(guidelines);
                DrawLine(0, 0, width, 0);
                DrawLine(width, 0, width, height);
                DrawLine(width, height, 0, height);
                DrawLine(0, height, 0, 0);
                DrawLine(width / 2, height / 6, width / 2, height * 5 / 6);
                DrawLine(width / 6, height / 2, width * 5 / 6, height / 2);
                break;
            case OutlineExpanderState.ExpandedUpper:
                guidelines.GuidelinesY.Add(Round(height / 2 - height / 12) + halfPixel);
                guidelines.GuidelinesY.Add(height + halfPixel);
                drawingContext.PushGuidelineSet(guidelines);
                DrawLine(0, 0, width, 0);
                DrawLine(width, 0, width, height * 7.5 / 12);
                DrawLine(width, height * 7.5 / 12, width / 2, height);
                DrawLine(width / 2, height, 0, height * 7.5 / 12);
                DrawLine(0, height * 7.5 / 12, 0, 0);
                DrawLine(width / 6, height / 2 - height / 12, width * 5 / 6, height / 2 - height / 12);
                break;
            case OutlineExpanderState.ExpandedLower:
                guidelines.GuidelinesY.Add(Round(height / 2 + height / 12) + halfPixel);
                guidelines.GuidelinesY.Add(height + halfPixel);
                drawingContext.PushGuidelineSet(guidelines);
                DrawLine(0, height, width, height);
                DrawLine(width, height, width, height * 4.5 / 12);
                DrawLine(width, height * 4.5 / 12, width / 2, 0);
                DrawLine(width / 2, 0, 0, height * 4.5 / 12);
                DrawLine(0, height * 4.5 / 12, 0, height);
                DrawLine(width / 6, height / 2 + height / 12, width * 5 / 6, height / 2 + height / 12);
                break;
        }

        drawingContext.Pop();
    }
}

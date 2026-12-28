using System;
using System.Windows;
using System.Windows.Controls.Primitives;

namespace WolfDeck;

internal sealed class AdaptiveDeckPanel : UniformGrid
{
    internal bool Automatic { get; init; }
    internal bool Rectangular { get; init; }
    internal int Gap { get; init; }

    internal static int RowCount(int count, double width, double height, double gap, bool rectangular)
    {
        int best = 1;
        double score = -1;
        for (int rows = 1; rows <= count; rows++)
        {
            int columns = (count + rows - 1) / rows;
            double w = (width - (columns - 1) * gap) / columns;
            double h = (height - (rows - 1) * gap) / rows;
            double fit = Math.Min(w / (rectangular ? 1.65 : 1), h);
            if (fit <= score) continue;
            best = rows;
            score = fit;
        }
        return best;
    }

    internal Rect TileBounds(int index, Size size)
    {
        int count = InternalChildren.Count;
        double gap = Math.Min(Gap, Math.Min(size.Width, size.Height) / Math.Max(1, count) / 2);
        int rows = RowCount(count, size.Width, size.Height, gap, Rectangular);
        double rowHeight = (size.Height - (rows - 1) * gap) / rows;
        for (int row = 0; row < rows; row++)
        {
            int columns = count / rows + (row < count % rows ? 1 : 0);
            if (index < columns)
            {
                double width = (size.Width - (columns - 1) * gap) / columns;
                return new Rect(index * (width + gap), row * (rowHeight + gap), width, rowHeight);
            }
            index -= columns;
        }
        return Rect.Empty;
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (!Automatic) return base.MeasureOverride(constraint);
        var size = new Size(double.IsFinite(constraint.Width) ? constraint.Width : 0,
            double.IsFinite(constraint.Height) ? constraint.Height : 0);
        for (int index = 0; index < InternalChildren.Count; index++)
            InternalChildren[index].Measure(TileBounds(index, size).Size);
        return size;
    }

    protected override Size ArrangeOverride(Size size)
    {
        if (!Automatic) return base.ArrangeOverride(size);
        for (int index = 0; index < InternalChildren.Count; index++)
            InternalChildren[index].Arrange(TileBounds(index, size));
        return size;
    }
}

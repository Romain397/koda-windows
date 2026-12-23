using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Koda.Helpers;

internal static class CollectionLayout
{
    internal static void Attach(Grid header, Border cover, TextBlock title, Viewbox actions)
    {
        header.SizeChanged += (_, e) =>
        {
            var width = e.NewSize.Width;
            if (width <= 0 || width == e.PreviousSize.Width) return;
            var narrow = width < 670;
            cover.Width = cover.Height = narrow ? 114 : width < 760 ? 152 : 182;
            title.FontSize = narrow ? 26 : 36;
            Grid.SetRowSpan(cover, narrow ? 1 : 2);
            Grid.SetColumn(actions, narrow ? 0 : 1);
            Grid.SetColumnSpan(actions, narrow ? 2 : 1);
            if (e.PreviousSize.Width == 0) GlassMotion.Scale(cover, 0.92f, 1, 360);
        };
    }
}

using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Koda.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace Koda.Helpers;

// Capture on the viewport, not a recycled row. A short click still opens the
// song or pin. Touch scrolling, keyboard activation and context menus stay native.
public static class PlaylistDrag
{
    private sealed record Binding(Func<ObservableCollection<TrackRow>> Rows, Func<bool> CanEdit,
        Action<int[]> Save, Action<TrackRow> Play);

    private static readonly ConditionalWeakTable<ListView, Binding> Bindings = new();

    internal static void Attach(ListView list, Func<ObservableCollection<TrackRow>> rows, Func<bool> canEdit,
        Action<int[]> save, Action<TrackRow> play) => Bindings.Add(list, new(rows, canEdit, save, play));

    public static readonly DependencyProperty HandleProperty = DependencyProperty.RegisterAttached(
        "Handle", typeof(bool), typeof(PlaylistDrag), new PropertyMetadata(false, (sender, args) =>
        {
            if (sender is not Grid grid) return;
            if ((bool)args.NewValue) grid.PointerPressed += OnPressed;
            else grid.PointerPressed -= OnPressed;
        }));
    public static bool GetHandle(DependencyObject d) => (bool)d.GetValue(HandleProperty);
    public static void SetHandle(DependencyObject d, bool value) => d.SetValue(HandleProperty, value);

    private static T? Parent<T>(DependencyObject child) where T : DependencyObject
    {
        for (var node = VisualTreeHelper.GetParent(child); node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is T result) return result;
        return null;
    }

    private static void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Grid { DataContext: TrackRow row } grid || Parent<ListView>(grid) is not { } list
            || !Bindings.TryGetValue(list, out var binding) || !binding.CanEdit()
            || list.ItemsPanelRoot is not ItemsStackPanel panel) return;
        var rows = binding.Rows();
        var from = row.Number - 1;
        if (rows.Count < 2 || (uint)from >= rows.Count || rows[from] != row) return;
        IEnumerable<(FrameworkElement, int)> Visible()
        {
            for (int i = Math.Max(0, panel.FirstVisibleIndex); i <= panel.LastVisibleIndex; i++)
                if (list.ContainerFromIndex(i) is ListViewItem item) yield return (item, i);
        }
        Begin(e, list, Parent<ScrollViewer>(grid), from, Visible,
            () => binding.CanEdit() && binding.Rows() == rows && from < rows.Count && rows[from] == row,
            () => binding.Play(row), (index, after) =>
            {
                var to = Koda.Core.PlaylistOrder.Destination(from, index, after);
                if ((uint)to >= rows.Count || from == to) return;
                rows.Move(from, to);
                var order = rows.Select(item => item.Number - 1).ToArray();
                for (int i = Math.Min(from, to); i <= Math.Max(from, to); i++) rows[i].Renumber(i + 1);
                binding.Save(order);
            });
    }

    internal static void Pin(PointerRoutedEventArgs e, FrameworkElement label, NavigationView nav,
        int from, IEnumerable<NavigationViewItem> pins, Func<bool> valid, Action click, Action<int, bool> move) =>
        Begin(e, nav, Parent<ScrollViewer>(label), from,
            () => pins.Select((item, index) => ((FrameworkElement)item, index)), valid, click, move);

    private static void Begin(PointerRoutedEventArgs e, FrameworkElement host, ScrollViewer? scroll, int from,
        Func<IEnumerable<(FrameworkElement Row, int Index)>> visible, Func<bool> valid, Action click, Action<int, bool> move)
    {
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse || Profiles.IsSwitching
            || !e.GetCurrentPoint(host).Properties.IsLeftButtonPressed || !valid() || !host.CapturePointer(e.Pointer)) return;
        e.Handled = true;
        var pointer = e.Pointer;
        var profile = Profiles.ActiveKey;
        var start = e.GetCurrentPoint(host).Position;
        var position = start;
        var dragging = false;
        var done = false;
        var target = -1;
        var after = false;
        var speed = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(32) };
        var root = host.XamlRoot.Content;
        PointerEventHandler moved = null!, released = null!;
        KeyEventHandler onKey = null!;
        onKey = Key;
        moved = Moved;
        released = Released;
        timer.Tick += Tick;
        host.AddHandler(UIElement.PointerMovedEvent, moved, true);
        host.AddHandler(UIElement.PointerReleasedEvent, released, true);
        host.PointerCanceled += Lost;
        host.PointerCaptureLost += Lost;
        host.Unloaded += Unloaded;
        root.AddHandler(UIElement.PreviewKeyDownEvent, onKey, true);

        bool Current() => !Profiles.IsSwitching && profile == Profiles.ActiveKey && valid();
        void Key(object sender, KeyRoutedEventArgs args)
        {
            if (args.Key == VirtualKey.Escape) { args.Handled = true; End(); }
        }
        void Lost(object sender, PointerRoutedEventArgs args) { if (args.Pointer.PointerId == pointer.PointerId) End(); }
        void Unloaded(object sender, RoutedEventArgs args) => End();
        void End()
        {
            if (done) return;
            done = true;
            timer.Stop();
            timer.Tick -= Tick;
            host.RemoveHandler(UIElement.PointerMovedEvent, moved);
            host.RemoveHandler(UIElement.PointerReleasedEvent, released);
            host.PointerCanceled -= Lost;
            host.PointerCaptureLost -= Lost;
            host.Unloaded -= Unloaded;
            root.RemoveHandler(UIElement.PreviewKeyDownEvent, onKey);
            App.Shell?.ShowInsertion(null, false);
            host.ReleasePointerCapture(pointer);
        }
        void Moved(object sender, PointerRoutedEventArgs args)
        {
            if (args.Pointer.PointerId != pointer.PointerId) return;
            var point = args.GetCurrentPoint(host);
            if (!point.Properties.IsLeftButtonPressed || !Current()) { End(); return; }
            position = point.Position;
            if (!dragging && Math.Abs(position.Y - start.Y) < 5 && Math.Abs(position.X - start.X) < 6) return;
            dragging = true;
            args.Handled = true;
            Locate();
        }
        void Tick(object? sender, object args)
        {
            if (scroll is null || !Current()) { End(); return; }
            scroll.ChangeView(null, Math.Clamp(scroll.VerticalOffset + speed, 0, scroll.ScrollableHeight), null, true);
            Locate();
        }
        void Locate()
        {
            target = -1;
            FrameworkElement? anchor = null;
            speed = 0;
            if (position.Y >= 0 && position.Y <= host.ActualHeight)
            {
                foreach (var (row, index) in visible())
                {
                    if (!row.IsLoaded || row.ActualHeight <= 0) continue;
                    var bounds = row.TransformToVisual(host).TransformBounds(new Rect(0, 0, row.ActualWidth, row.ActualHeight));
                    if (position.X < bounds.Left || position.X > bounds.Right
                        || position.Y < bounds.Top - 3 || position.Y > bounds.Bottom + 3) continue;
                    after = position.Y >= bounds.Top + bounds.Height / 2;
                    target = index;
                    anchor = row;
                    break;
                }
                if (scroll is not null && position.X >= 0 && position.X <= host.ActualWidth)
                {
                    var y = host.TransformToVisual(scroll).TransformPoint(position).Y;
                    if (y >= 0 && y < 36 && scroll.VerticalOffset > 0) speed = -14;
                    if (y > scroll.ActualHeight - 36 && y <= scroll.ActualHeight && scroll.VerticalOffset < scroll.ScrollableHeight) speed = 14;
                }
            }
            if (speed == 0) timer.Stop();
            else if (!timer.IsEnabled) timer.Start();
            if (target >= 0 && Koda.Core.PlaylistOrder.Destination(from, target, after) == from) anchor = null;
            App.Shell?.ShowInsertion(anchor, after);
        }
        void Released(object sender, PointerRoutedEventArgs args)
        {
            if (args.Pointer.PointerId != pointer.PointerId) return;
            args.Handled = true;
            position = args.GetCurrentPoint(host).Position;
            dragging |= Math.Abs(position.Y - start.Y) >= 5 || Math.Abs(position.X - start.X) >= 6;
            if (dragging && Current()) Locate();
            End();
            if (!Current()) return;
            if (!dragging && position.X >= 0 && position.X < host.ActualWidth && position.Y >= 0 && position.Y < host.ActualHeight) click();
            else if (target >= 0 && Koda.Core.PlaylistOrder.Destination(from, target, after) != from) move(target, after);
        }
    }
}

using System.Numerics;
using Koda.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI.ViewManagement;

namespace Koda.Helpers;

public static class GlassMotion
{
    private static readonly UISettings Preferences = new();
    public static bool Enabled => !EnergySaver.IsOn && Preferences.AnimationsEnabled;

    public static readonly DependencyProperty LiftProperty = DependencyProperty.RegisterAttached(
        "Lift", typeof(bool), typeof(GlassMotion), new PropertyMetadata(false, OnLiftChanged));

    public static bool GetLift(DependencyObject target) => (bool)target.GetValue(LiftProperty);
    public static void SetLift(DependencyObject target, bool value) => target.SetValue(LiftProperty, value);

    private static void OnLiftChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement item) return;
        if ((bool)args.NewValue)
        {
            item.PointerEntered += Enter;
            item.PointerExited += Exit;
            item.Unloaded += Reset;
        }
        else
        {
            item.PointerEntered -= Enter;
            item.PointerExited -= Exit;
            item.Unloaded -= Reset;
        }
    }

    private static void Enter(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args) =>
        Scale((FrameworkElement)sender, 0, 1.025f, 170);

    private static void Exit(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args) =>
        Scale((FrameworkElement)sender, 0, 1, 160);

    private static void Reset(object sender, RoutedEventArgs args)
    {
        var visual = ElementCompositionPreview.GetElementVisual((FrameworkElement)sender);
        visual.StopAnimation("Scale");
        visual.Scale = Vector3.One;
    }

    // Composition works independently of layout. Nothing runs while the pointer is idle.
    internal static void Scale(FrameworkElement element, float from, float to, int milliseconds)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (!Enabled || element.ActualWidth <= 0)
        {
            visual.StopAnimation("Scale");
            visual.Scale = Vector3.One;
            return;
        }
        visual.CenterPoint = new Vector3((float)element.ActualWidth / 2, (float)element.ActualHeight / 2, 0);
        var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
        animation.Duration = TimeSpan.FromMilliseconds(milliseconds);
        if (from > 0) animation.InsertKeyFrame(0, new Vector3(from, from, 1));
        animation.InsertKeyFrame(1, new Vector3(to, to, 1));
        visual.StartAnimation("Scale", animation);
    }
}

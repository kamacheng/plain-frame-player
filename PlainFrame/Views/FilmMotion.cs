using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace PlainFrame.Views;

/// <summary>Animate presentation only. Authored XAML bounds and input coordinates stay fixed.</summary>
internal static class FilmMotion
{
    internal static void Reveal(UIElement element, int milliseconds, float x = 0, float y = 0, float from = 0)
    {
        element.Opacity = 1;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var duration = TimeSpan.FromMilliseconds(milliseconds);
        using var curve = compositor.CreateCubicBezierEasingFunction(new Vector2(.19f, .78f), new Vector2(.26f, 1));
        using var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.Duration = duration;
        opacity.InsertKeyFrame(0, from);
        opacity.InsertKeyFrame(1, 1, curve);
        opacity.StopBehavior = AnimationStopBehavior.SetToFinalValue;
        visual.StartAnimation("Opacity", opacity);
        if (x == 0 && y == 0) return;
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        using var move = compositor.CreateVector3KeyFrameAnimation();
        move.Duration = duration;
        move.InsertKeyFrame(0, new Vector3(x, y, 0));
        move.InsertKeyFrame(1, Vector3.Zero, curve);
        move.StopBehavior = AnimationStopBehavior.SetToFinalValue;
        visual.StartAnimation("Translation", move);
    }
}

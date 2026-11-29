using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace XCL2.App.Services;

/// <summary>Animate a bubble once, including in recycled containers. Token updates never replay entrance.</summary>
public static class AiMessageMotion
{
    private static readonly ConditionalWeakTable<object, object> Seen = new();
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(AiMessageMotion), new PropertyMetadata(false, Changed));
    public static bool GetEnabled(DependencyObject value) => (bool)value.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject value, bool enabled) => value.SetValue(EnabledProperty, enabled);
    private static void Changed(DependencyObject value, DependencyPropertyChangedEventArgs e)
    {
        if(value is not FrameworkElement element)return;
        if(e.NewValue is true){element.Loaded+=Loaded;element.Unloaded+=Unloaded;element.DataContextChanged+=ContextChanged;}
        else{element.Loaded-=Loaded;element.Unloaded-=Unloaded;element.DataContextChanged-=ContextChanged;Reset(element);}
    }
    private static void Loaded(object sender,RoutedEventArgs e){if(sender is FrameworkElement element)Play(element);}
    private static void Unloaded(object sender,RoutedEventArgs e){if(sender is FrameworkElement element)Reset(element);}
    private static void ContextChanged(object sender,DependencyPropertyChangedEventArgs e)
    {if(sender is FrameworkElement element){Reset(element);if(element.IsLoaded)Play(element);}}
    private static void Reset(FrameworkElement element)
    {
        element.BeginAnimation(UIElement.OpacityProperty,null);element.Opacity=1;
        if(element.RenderTransform is TranslateTransform move){move.BeginAnimation(TranslateTransform.YProperty,null);move.Y=0;}
    }
    private static void Play(FrameworkElement element)
    {
        Reset(element);if(element.DataContext is not { } model||Seen.TryGetValue(model,out _))return;
        Seen.Add(model,new object());var strength=AnimationSettingsService.Intensity(AnimationKind.Popup);
        var duration=AnimationSettingsService.Duration(200,AnimationKind.Popup);if(strength<=0||duration<=TimeSpan.Zero)return;
        var move=new TranslateTransform();element.RenderTransform=move;
        element.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(1-.6*strength,1,duration){FillBehavior=FillBehavior.Stop});
        move.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(8*strength,0,duration)
        {FillBehavior=FillBehavior.Stop,EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}});
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class AiAssistantPanel
{
    private Grid? _toolSettingsOverlay;
    private IInputElement? _toolSettingsReturnFocus;
    private void OpenToolSettings_Click(object sender,RoutedEventArgs e)=>OpenToolSettings();
    private void OpenToolSettings()
    {
        if(_toolSettingsOverlay!=null)return;
        CloseCompactPopups();
        _toolSettingsReturnFocus=Keyboard.FocusedElement;
        var view=new AiToolSettingsView(_config);
        var overlay=_toolSettingsOverlay=new Grid {Background=new SolidColorBrush(Color.FromArgb(110,0,0,0))};
        var card=new Border {Child=view,Padding=new Thickness(16),Margin=new Thickness(12),CornerRadius=new CornerRadius(12),
            BorderThickness=new Thickness(1),MaxWidth=900,MaxHeight=820,HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch};
        card.SetResourceReference(Border.BackgroundProperty,"PopupSurfaceBrush");card.SetResourceReference(Border.BorderBrushProperty,"BorderHoverBrush");
        overlay.Children.Add(card);Grid.SetRowSpan(overlay,3);Panel.SetZIndex(overlay,100);PanelRoot.Children.Add(overlay);
        PageTransitionBehavior.SetAnimateOnVisible(card,true);
        view.CancelRequested+=CloseToolSettings;
        view.ApplyRequested+=preferences=>{_config.ToolPreferences=preferences;_service?.UpdateConfig(_config);PersistQuickConfig();CloseToolSettings();};
        // The embedded dialog consumes keyboard focus while open; the conversation can keep generating.
        KeyboardNavigation.SetTabNavigation(overlay,KeyboardNavigationMode.Cycle);
        FocusManager.SetIsFocusScope(overlay,true);
    }
    private void CloseToolSettings()
    {
        if(_toolSettingsOverlay==null)return;
        PanelRoot.Children.Remove(_toolSettingsOverlay);_toolSettingsOverlay=null;
        if(_toolSettingsReturnFocus is UIElement {IsVisible:true} target)target.Focus();
        _toolSettingsReturnFocus=null;
    }
}

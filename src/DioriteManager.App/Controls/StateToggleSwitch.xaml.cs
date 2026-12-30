using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace DioriteManager.App.Controls;

/// <summary>
/// Native <see cref="ToggleSwitch"/> with its "开 / 关" state text rendered to the
/// left of the switch. The stock WinUI template puts OnContent / OffContent to the
/// right of the switch; mirroring via FlowDirection breaks the knob animation, and
/// swapping the template columns would fork the native template. Instead this
/// wrapper keeps the unmodified native control and places the state text beside it.
/// </summary>
public sealed partial class StateToggleSwitch : UserControl
{
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(
        nameof(IsOn),
        typeof(bool),
        typeof(StateToggleSwitch),
        new PropertyMetadata(false, OnIsOnChanged));

    public StateToggleSwitch()
    {
        InitializeComponent();
        IsEnabledChanged += (_, _) => UpdateStateText();
        Loaded += OnLoaded;
        UpdateStateText();
    }

    public bool IsOn
    {
        get => (bool)GetValue(IsOnProperty);
        set => SetValue(IsOnProperty, value);
    }

    private static void OnIsOnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (StateToggleSwitch)d;
        var value = (bool)e.NewValue;
        if (control.Toggle.IsOn != value)
        {
            control.Toggle.IsOn = value;
        }
        control.UpdateStateText();
    }

    private void OnToggleToggled(object sender, RoutedEventArgs e)
    {
        if (IsOn != Toggle.IsOn)
        {
            IsOn = Toggle.IsOn;
        }
        UpdateStateText();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Forward the accessible name to the inner native ToggleSwitch so UI
        // Automation and screen readers still see a toggle control with that name.
        var name = AutomationProperties.GetName(this);
        if (!string.IsNullOrEmpty(name))
        {
            AutomationProperties.SetName(Toggle, name);
            AutomationProperties.SetName(this, string.Empty);
        }
    }

    private void UpdateStateText()
    {
        var text = IsOn ? "开" : "关";
        EnabledStateText.Text = text;
        DisabledStateText.Text = text;
        EnabledStateText.Visibility = IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        DisabledStateText.Visibility = IsEnabled ? Visibility.Collapsed : Visibility.Visible;
    }
}

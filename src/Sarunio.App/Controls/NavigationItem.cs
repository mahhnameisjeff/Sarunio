using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;
using Wpf.Ui.Controls;

namespace Sarunio.App.Controls;

/// <summary>An entry of the navigation that screen readers can press. The one of WPF UI has no action for them.</summary>
public sealed class NavigationItem : NavigationViewItem
{
    /// <summary>Styles are found by the exact class, so it has to ask for the look of the original.</summary>
    public NavigationItem() => SetResourceReference(StyleProperty, typeof(NavigationViewItem));

    /// <summary>
    /// WPF UI gives the entry its own template in code, one that moves the icon and hides the name of the open screen.
    /// Ours keeps them still; see SarunioNavigationItemTemplate.
    /// </summary>
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == TemplateProperty && TryFindResource("SarunioNavigationItemTemplate") is System.Windows.Controls.ControlTemplate still && !ReferenceEquals(e.NewValue, still))
        {
            Template = still;
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new EntryPeer(this);

    /// <summary>
    /// The list around the entries shows screen readers a wrapper of its own, which hides the actions of an entry but not
    /// what is inside. So the button is the only thing inside.
    /// </summary>
    private sealed class EntryPeer(NavigationItem item) : FrameworkElementAutomationPeer(item)
    {
        private ButtonPeer? _button;

        protected override List<AutomationPeer> GetChildrenCore()
        {
            if (_button is null && VisualTreeHelper.GetChildrenCount(item) > 0 && VisualTreeHelper.GetChild(item, 0) is FrameworkElement inside)
            {
                _button = new ButtonPeer(item, inside);
            }

            return _button is null ? [] : [_button];
        }
    }

    private sealed class ButtonPeer(NavigationItem item, FrameworkElement inside) : FrameworkElementAutomationPeer(inside), IInvokeProvider
    {
        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Invoke ? this : base.GetPattern(patternInterface);

        public void Invoke()
        {
            if (!IsEnabled())
            {
                throw new ElementNotEnabledException();
            }

            Dispatcher.InvokeAsync(item.OnClick);
        }

        protected override List<AutomationPeer> GetChildrenCore() => [];

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;

        protected override string GetClassNameCore() => nameof(NavigationItem);

        protected override string GetNameCore() => item.Content as string ?? "";

        protected override string GetHelpTextCore() => item.ToolTip as string ?? "";

        protected override bool IsControlElementCore() => true;
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using Wpf.Ui.Controls;

namespace Sarunio.App.Controls;

/// <summary>A message that screen readers can find and read out when it appears. The bar of WPF UI shows them nothing.</summary>
public sealed class MessageBar : InfoBar
{
    /// <summary>Styles are found by the exact class, so it has to ask for the look of the original.</summary>
    public MessageBar()
    {
        SetResourceReference(StyleProperty, typeof(InfoBar));
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Assertive);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (IsOpen && (e.Property == IsOpenProperty || e.Property == MessageProperty))
        {
            UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private sealed class Peer(MessageBar bar) : FrameworkElementAutomationPeer(bar)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;

        protected override string GetClassNameCore() => nameof(MessageBar);

        protected override string GetNameCore() => bar.IsOpen ? $"{bar.Title}: {bar.Message}" : "";

        protected override bool IsControlElementCore() => bar.IsOpen;
    }
}

using Wpf.Ui.Controls;

namespace Sarunio.App.Controls;

/// <summary>
/// The navigation without a hold on the screens the user has left. The one of WPF UI remembers every page it ever showed,
/// for headers that do not exist here. So none was ever freed, and all of them went on following the conversation.
/// </summary>
public sealed class ScreenNavigation : NavigationView
{
    /// <summary>Styles are found by the exact class, so it has to ask for the look of the original.</summary>
    public ScreenNavigation() => SetResourceReference(StyleProperty, typeof(NavigationView));

    /// <summary>Comes before the new page is remembered, so what is forgotten here are the pages before it.</summary>
    protected override void OnNavigated(object page)
    {
        PageToNavigationItemDictionary.Clear();
        base.OnNavigated(page);
    }
}

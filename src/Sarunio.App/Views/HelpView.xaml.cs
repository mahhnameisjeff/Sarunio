using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sarunio.App.Services;
using Sarunio.Core.Content;
using Sarunio.Core.Speech;

namespace Sarunio.App.Views;

/// <summary>The first steps, answers to common questions, privacy, and about the app.</summary>
public partial class HelpView : Page
{
    public HelpView()
    {
        InitializeComponent();
        About.Text = $"Sarunio {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}";
        Terms.DataContext = App.Terms;
        TermsLanguages.Text = string.Join(", ", UsageTerms.Languages.Select(Languages.NameOf).Order(StringComparer.Ordinal));
        Loaded += async (_, _) => await App.Terms.LoadAsync();
    }

    /// <summary>The terms count as read once their end was on the screen. Closed, they have no height.</summary>
    private void OnTermsScrolled(object sender, ScrollChangedEventArgs e) =>
        App.Terms.HasRead |= TermsText.ViewportHeight > 0 && TermsText.ExtentHeight > 0 && TermsText.VerticalOffset >= TermsText.ScrollableHeight - 1;

    /// <summary>At its end, the wheel goes on with the page around it.</summary>
    private void OnTermsWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta > 0 ? TermsText.VerticalOffset <= 0 : TermsText.VerticalOffset >= TermsText.ScrollableHeight)
        {
            e.Handled = true;
            Terms.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
        }
    }

    private MainWindow? Main => Window.GetWindow(this) as MainWindow;

    private void OnOpenChat(object sender, RoutedEventArgs e) => Main?.OpenChat();

    private void OnOpenCharacters(object sender, RoutedEventArgs e) => Main?.OpenCharacters();

    private void OnOpenSettings(object sender, RoutedEventArgs e) => Main?.OpenSettings();

    private void OnOpenSetup(object sender, RoutedEventArgs e) => Main?.OpenSetup();

    private async void OnOpenModels(object sender, RoutedEventArgs e)
    {
        if (Main is not { } window)
        {
            return;
        }

        if (Mode.Current.IsSimple)
        {
            window.OpenModels();
            return;
        }

        await window.OpenModelsAsync();
    }
}

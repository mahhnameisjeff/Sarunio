using System.Windows;
using System.Windows.Controls;

namespace Sarunio.App.Views;

/// <summary>The earlier conversations with the character of the chat.</summary>
public partial class PastConversationsView : Page
{
    public PastConversationsView()
    {
        InitializeComponent();
        DataContext = App.PastConversations;
        Loaded += (_, _) =>
        {
            App.PastConversations.Opened += StartChat;
            App.PastConversations.LoadCommand.Execute(null);
        };
        Unloaded += (_, _) => App.PastConversations.Opened -= StartChat;
    }

    private void OnBack(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.OpenChat();

    private void StartChat() => (Window.GetWindow(this) as MainWindow)?.StartChat();
}

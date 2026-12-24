using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using Sarunio.Core.Conversation;

namespace Sarunio.App.Controls;

/// <summary>A message in the chat. What the character does stands on lines of its own, in softer italics.</summary>
public sealed class MessageText : StackPanel
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(MessageText), new PropertyMetadata("", (d, _) => ((MessageText)d).Show()));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public static readonly DependencyProperty TextSizeProperty =
        DependencyProperty.Register(nameof(TextSize), typeof(double), typeof(MessageText), new PropertyMetadata(14d, (d, _) => ((MessageText)d).Show()));

    public static readonly DependencyProperty LineHeightProperty =
        DependencyProperty.Register(nameof(LineHeight), typeof(double), typeof(MessageText), new PropertyMetadata(20d, (d, _) => ((MessageText)d).Show()));

    public static readonly DependencyProperty SpokenTimeProperty =
        DependencyProperty.Register(nameof(SpokenTime), typeof(string), typeof(MessageText), new PropertyMetadata(""));

    /// <summary>The size of the letters, in pixels.</summary>
    public double TextSize
    {
        get => (double)GetValue(TextSizeProperty);
        set => SetValue(TextSizeProperty, value);
    }

    /// <summary>From one line to the next, in pixels.</summary>
    public double LineHeight
    {
        get => (double)GetValue(LineHeightProperty);
        set => SetValue(LineHeightProperty, value);
    }

    /// <summary>When it was said, for screen readers, which read it after the message; empty for none.</summary>
    public string SpokenTime
    {
        get => (string)GetValue(SpokenTimeProperty);
        set => SetValue(SpokenTimeProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new MessagePeer(this);

    /// <summary>
    /// One text for screen readers. They do not notice lines that are replaced in a panel, and would find nothing.
    /// </summary>
    private sealed class MessagePeer(MessageText message) : FrameworkElementAutomationPeer(message)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;

        protected override string GetClassNameCore() => nameof(MessageText);

        protected override string GetNameCore()
        {
            var text = string.Concat(Narration.Split(message.Text ?? "").Select(p => p.Text));
            return message.SpokenTime is { Length: > 0 } time ? $"{text} ({time})" : text;
        }

        protected override List<AutomationPeer> GetChildrenCore() => [];

        protected override bool IsControlElementCore() => true;

        protected override bool IsContentElementCore() => true;
    }

    private void Show()
    {
        Children.Clear();
        foreach (var block in Narration.SplitBlocks(Text ?? ""))
        {
            var isNarration = block is [{ IsNarration: true }];
            var line = new TextBlock
            {
                FontSize = TextSize,
                LineHeight = LineHeight,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, Children.Count > 0 ? Math.Round(LineHeight * 0.4) : 0, 0, 0),

                // The secondary text colour of WPF UI is too faint in the light theme.
                Opacity = isNarration ? 0.72 : 1,
            };
            line.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            foreach (var part in block)
            {
                line.Inlines.Add(new Run(part.Text) { FontStyle = part.IsNarration ? FontStyles.Italic : FontStyles.Normal });
            }

            Children.Add(line);
        }
    }
}

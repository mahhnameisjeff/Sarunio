using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Sarunio.Core.Conversation;

namespace Sarunio.App.Controls;

/// <summary>The big round button: held to talk, and showing what the conversation is doing.</summary>
public partial class TalkButton : UserControl
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(ConversationState), typeof(TalkButton),
        new PropertyMetadata(ConversationState.Idle, (d, _) => ((TalkButton)d).ShowState()));

    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level), typeof(double), typeof(TalkButton), new PropertyMetadata(0.0, (d, _) => ((TalkButton)d).ShowLevel()));

    public static readonly DependencyProperty IdleNameProperty = DependencyProperty.Register(
        nameof(IdleName), typeof(string), typeof(TalkButton), new PropertyMetadata("Hold to talk", (d, _) => ((TalkButton)d).ShowName()));

    private static readonly double[] RestingBars = [0.4, 0.7, 1, 0.7, 0.4];

    /// <summary>Shorter than this, the user clicked and did not mean to hold.</summary>
    private static readonly TimeSpan Click = TimeSpan.FromMilliseconds(300);

    private double _glowStrength;
    private long _pressedAt;

    public TalkButton() => InitializeComponent();

    public event EventHandler? Pressed;

    public event EventHandler? Released;

    /// <summary>Pressed and let go at once.</summary>
    public event EventHandler? Clicked;

    public ConversationState State
    {
        get => (ConversationState)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    /// <summary>Loudness of the microphone, from 0 to 1.</summary>
    public double Level
    {
        get => (double)GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    /// <summary>What screen readers call it while nobody speaks.</summary>
    public string IdleName
    {
        get => (string)GetValue(IdleNameProperty);
        set => SetValue(IdleNameProperty, value);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);

        // Keeps the button down when the pointer slips off it.
        if (CaptureMouse())
        {
            _pressedAt = Environment.TickCount64;
            Pressed?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
    }

    /// <summary>Also raised when Windows takes the mouse away, so the button can never get stuck.</summary>
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        Released?.Invoke(this, EventArgs.Empty);
        if (Environment.TickCount64 - _pressedAt < Click.TotalMilliseconds)
        {
            Clicked?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ShowState()
    {
        static Visibility When(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;
        var isSpeaking = State == ConversationState.Speaking;
        Wave.Visibility = When(isSpeaking);
        Mic.Visibility = When(!isSpeaking);
        AnimateWave(isSpeaking);
        AnimateGlow();
        ShowName();
        ShowLevel();
    }

    private void ShowName() => System.Windows.Automation.AutomationProperties.SetName(this, State switch
    {
        ConversationState.Listening => "Listening, let go to send",
        ConversationState.Transcribing or ConversationState.Thinking => "Thinking, hold to talk",
        ConversationState.Speaking => "Speaking, hold to interrupt",
        _ => IdleName,
    });

    /// <summary>
    /// Follows the voice. The level comes about 30 times a second, so moving part of the way each time is smooth;
    /// an animation would be restarted before it got anywhere.
    /// </summary>
    private void ShowLevel()
    {
        if (State != ConversationState.Listening)
        {
            _glowStrength = 0;
            return;
        }

        // Loudness is heard logarithmically, so a quiet voice lights the glow as well.
        var strength = Math.Clamp(1 + (Math.Log10(Math.Max(Level, 0.001)) / 2), 0, 1);
        _glowStrength += (strength - _glowStrength) * 0.4;

        // Brightness is feedback, so it follows the voice even when Windows animations are off; growing is motion.
        Glow.Opacity = 0.2 + (_glowStrength * 0.7);
        GlowScale.ScaleX = GlowScale.ScaleY = SystemParameters.ClientAreaAnimation ? 1.0 + (_glowStrength * 0.7) : 1.3;
    }

    /// <summary>Lit while listening, breathing slowly while thinking, a calm steady light while speaking.</summary>
    private void AnimateGlow()
    {
        Glow.BeginAnimation(OpacityProperty, null);
        GlowScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        GlowScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

        var (low, high, scaleLow, scaleHigh, seconds) = State switch
        {
            ConversationState.Thinking or ConversationState.Transcribing => (0.15, 0.55, 1.0, 1.3, 1.2),
            ConversationState.Speaking => (0.35, 0.55, 1.1, 1.25, 2.0),
            _ => (0.0, 0.0, 1.0, 1.0, 0.0),
        };
        if (State == ConversationState.Listening)
        {
            return; // ShowLevel drives it.
        }

        Glow.Opacity = SystemParameters.ClientAreaAnimation ? low : (low + high) / 2;
        GlowScale.ScaleX = GlowScale.ScaleY = scaleHigh;
        if (seconds == 0 || !SystemParameters.ClientAreaAnimation)
        {
            return;
        }

        Animation(Glow, OpacityProperty, low, high, seconds);
        Animation(GlowScale, ScaleTransform.ScaleXProperty, scaleLow, scaleHigh, seconds);
        Animation(GlowScale, ScaleTransform.ScaleYProperty, scaleLow, scaleHigh, seconds);
    }

    private static void Animation(IAnimatable target, DependencyProperty property, double from, double to, double seconds) =>
        target.BeginAnimation(property, new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        });

    private void AnimateWave(bool isSpeaking)
    {
        for (var i = 0; i < Wave.Children.Count; i++)
        {
            var scale = new ScaleTransform(1, RestingBars[i]);
            ((Rectangle)Wave.Children[i]).RenderTransform = scale;
            if (isSpeaking && SystemParameters.ClientAreaAnimation)
            {
                // Different lengths keep the bars from moving in step.
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(240 + (i * 70 % 160)))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                });
            }
        }
    }
}

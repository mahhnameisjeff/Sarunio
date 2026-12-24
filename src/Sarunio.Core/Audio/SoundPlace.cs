namespace Sarunio.Core.Audio;

/// <summary>From where a voice is heard, for a character who stands somewhere in a game. May change at any time, also while it speaks.</summary>
public sealed class SoundPlace
{
    /// <summary>What the ear on the other side still hears. In real life it is never nothing, and with headphones a voice in one ear only is unpleasant.</summary>
    private const float FarEar = 0.3f;

    private volatile Ears _ears = new(1, 1);

    /// <summary>How loud each ear hears it, from 0 to 1.</summary>
    internal Ears Heard => _ears;

    /// <param name="volume">From 0, not to be heard, to 1, close by.</param>
    /// <param name="side">From -1, all the way to the left, over 0, in the middle, to 1, all the way to the right.</param>
    public void Move(double volume, double side)
    {
        var (loud, right) = ((float)Math.Clamp(volume, 0, 1), (float)Math.Clamp(side, -1, 1));
        _ears = new(loud * Turned(right), loud * Turned(-right));
    }

    /// <summary>An ear on the side of the voice hears all of it.</summary>
    private static float Turned(float away) => 1 - ((1 - FarEar) * Math.Max(0, away));

    internal sealed record Ears(float Left, float Right);
}

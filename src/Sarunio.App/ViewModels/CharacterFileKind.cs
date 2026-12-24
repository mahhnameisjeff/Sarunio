namespace Sarunio.App.ViewModels;

/// <summary>What a file of a character has in it.</summary>
public enum CharacterFileKind
{
    /// <summary>The texts and the portrait, which other programs read as well.</summary>
    Card,

    /// <summary>For Sarunio, with all pictures and the character's own voice. Nothing about the user is in it.</summary>
    Whole,

    /// <summary>The same, with every conversation and what the character remembers.</summary>
    WithConversations,
}

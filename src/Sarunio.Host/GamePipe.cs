using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Sarunio.Host;

/// <summary>The end of the pipe that waits for a game.</summary>
internal static class GamePipe
{
    /// <summary>In bytes. Without it every message would wait until the game has read it, and the last one would be lost when it reads late.</summary>
    private const int Buffer = 1 << 16;

    /// <summary>Only for the same Windows user, and not over the network: Windows would otherwise let that user in from another PC.</summary>
    /// <exception cref="IOException">Somebody else has a pipe with this name.</exception>
    /// <exception cref="UnauthorizedAccessException">As above, and it is another user.</exception>
    public static NamedPipeServerStream Create(string name)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User!;
        var security = new PipeSecurity();

        // The game looks at the owner to know that it talks to a program of the same user. Whatever an administrator makes belongs to
        // all administrators, and the game expects it like that.
        security.SetOwner(identity.Owner!);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, maxNumberOfServerInstances: 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, Buffer, Buffer, security);
    }
}

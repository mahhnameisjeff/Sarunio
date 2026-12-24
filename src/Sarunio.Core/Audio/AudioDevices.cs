using NAudio.CoreAudioApi;

namespace Sarunio.Core.Audio;

public sealed record AudioDevice(string Id, string Name, bool IsDefault);

/// <summary>The microphones, speakers and headphones that are connected right now.</summary>
public static class AudioDevices
{
    public static IReadOnlyList<AudioDevice> ListMicrophones() => List(DataFlow.Capture);

    public static IReadOnlyList<AudioDevice> ListSpeakers() => List(DataFlow.Render);

    /// <summary>Finds a device by its whole name or a part of it. The whole name counts more: "CABLE" is also a part of "CABLE 2".</summary>
    public static AudioDevice? Find(IReadOnlyList<AudioDevice> devices, string name) =>
        devices.FirstOrDefault(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        ?? devices.FirstOrDefault(d => d.Name.Contains(name, StringComparison.OrdinalIgnoreCase));

    /// <param name="name">Part of a device's name, or null for the Windows default.</param>
    /// <param name="kind">What to call it in the debug log, for example "microphone".</param>
    /// <returns>
    /// The device's id, or null for the default. A device that is not connected, such as earbuds in their case, gets the
    /// default meanwhile: the choice stays stored, and the device is used again as soon as it is back.
    /// </returns>
    internal static string? FindId(IReadOnlyList<AudioDevice> devices, string? name, string kind)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        if (Find(devices, name) is { } device)
        {
            return device.Id;
        }

        DebugLog.Write("Sound", $"The {kind} '{name}' is not connected, so the Windows default is used.");
        return null;
    }

    /// <summary>For the user: chosen devices that are not connected now, and what is used instead.</summary>
    public static IReadOnlyList<string> ExplainMissing(string? microphone, string? speaker) => ExplainMissing(microphone, speaker, ListMicrophones(), ListSpeakers());

    internal static IReadOnlyList<string> ExplainMissing(string? microphone, string? speaker, IReadOnlyList<AudioDevice> microphones, IReadOnlyList<AudioDevice> speakers)
    {
        var missing = new List<string>();
        if (!string.IsNullOrWhiteSpace(microphone) && Find(microphones, microphone) is null)
        {
            missing.Add($"Your microphone, {microphone}, is not connected, so the Windows default microphone listens until it is back. Your choice stays.");
        }

        if (!string.IsNullOrWhiteSpace(speaker) && Find(speakers, speaker) is null)
        {
            missing.Add($"{speaker} is not connected, so the characters speak through the Windows default until it is back. Your choice stays.");
        }

        return missing;
    }

    private static IReadOnlyList<AudioDevice> List(DataFlow flow)
    {
        using var enumerator = new MMDeviceEnumerator();
        var defaultId = enumerator.HasDefaultAudioEndpoint(flow, Role.Console) ? enumerator.GetDefaultAudioEndpoint(flow, Role.Console).ID : null;
        return [.. enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active).Select(d => new AudioDevice(d.ID, d.FriendlyName, d.ID == defaultId))];
    }
}

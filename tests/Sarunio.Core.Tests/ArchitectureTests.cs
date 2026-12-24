using System.Text;
using Sarunio.Core.Models;

namespace Sarunio.Core.Tests;

public class ArchitectureTests
{
    [Fact]
    public void Core_ReferencesNoBackendAndNoWpf()
    {
        string[] banned = ["Sarunio.", "PresentationCore", "PresentationFramework", "WindowsBase", "Wpf.Ui", "LLama",
            "Whisper", "Kokoro", "StableDiffusion", "Microsoft.ML.OnnxRuntime"];
        var references = typeof(BackendRegistry).Assembly.GetReferencedAssemblies().Select(a => a.Name!);

        Assert.DoesNotContain(references, r => banned.Any(b => r.StartsWith(b, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>MisakiSharp has work under the GPL in it. Inside the app, the whole app would have to be under the GPL.</summary>
    [Fact]
    public void PronunciationOfKokoro_StaysAProgramOfItsOwn()
    {
        // Lists what this project and every backend it references bring along.
        var parts = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Sarunio.Core.Tests.deps.json"));

        Assert.Contains("Sarunio.Backends.Kokoro", parts);
        Assert.DoesNotContain("MisakiSharp", parts, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("KokoroSharp", parts, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("kokoro-pronunciation", parts, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The app promises no telemetry. That of ONNX Runtime is on until OnnxModel turns it off.</summary>
    [Fact]
    public void ModelsForOnnxRuntime_AreOnlyOpenedWhereItsTelemetryIsTurnedOff()
    {
        var source = Path.Combine(AppFolders.Program, "src");
        var built = new[] { "bin", "obj" };
        var places = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(source, f).Split(Path.DirectorySeparatorChar).Any(built.Contains))
            .Where(f => File.ReadAllText(f).Contains("new InferenceSession(", StringComparison.Ordinal))
            .Select(Path.GetFileName);

        Assert.Equal(["OnnxModel.cs"], places);
        Assert.Contains("DisableTelemetryEvents()", File.ReadAllText(Path.Combine(source, "Sarunio.Onnx", "OnnxModel.cs")));
    }

    /// <summary>
    /// Its Privacy.md tells of builds that send telemetry over the internet themselves, and begin before OnnxModel can turn it off.
    /// The one in use has nothing to do that with. When this fails after an update, set ORT_DISABLE_TELEMETRY=1 before it starts.
    /// </summary>
    [Fact]
    public void OnnxRuntime_CannotGoOnlineItself()
    {
        var library = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "onnxruntime.dll"));
        string[] signs = ["winhttp", "wininet", "ws2_32", "events.data.microsoft.com", "ORT_DISABLE_TELEMETRY"];

        Assert.All(new[] { Encoding.Latin1, Encoding.Unicode }, encoding =>
        {
            var text = encoding.GetString(library);
            Assert.DoesNotContain(signs, s => text.Contains(s, StringComparison.OrdinalIgnoreCase));
        });
    }
}

using Sarunio.Core.Models;
using Sarunio.Core.Models.Probes;
using Sarunio.Core.Setup;

namespace Sarunio.Core.Tests;

/// <summary>What others get to read must help them, and must say nothing about the user.</summary>
public class PcReportTests
{
    [Theory]
    [InlineData(@"error loading model 'C:\Users\Jo Smith\my secret model.gguf'", "error loading model '(a file)'")]
    [InlineData(@"failed to open D:\Games\Jo Smith\a.gguf for reading", "failed to open (a file)")]
    [InlineData(@"no such file: \\server\jo\a.bin", "no such file: (a file)")]
    [InlineData("loading model 'models/Secret Love-12B.Q4_K_M.gguf'", "loading model '(a file)'")]
    [InlineData("loading models/Secret-12B.gguf now", "loading (a file) now")]
    [InlineData("D:/a/llama.cpp/llama.cpp/ggml/src/ggml-cuda/ggml-cuda.cu:98: CUDA error", "ggml-cuda.cu:98: CUDA error")]
    [InlineData("/home/runner/work/src/ggml-vulkan.cpp:2741: GGML_ASSERT(x) failed", "ggml-vulkan.cpp:2741: GGML_ASSERT(x) failed")]
    [InlineData("listening on http://127.0.0.1:18733", "listening on http://127.0.0.1:18733")]
    [InlineData("user JoSmith on JOS-PC", "user (a name) on (a name)")]
    [InlineData("Vulkan0: AMD Radeon RX 6700 XT (12272 MiB, 11474 MiB free)", "Vulkan0: AMD Radeon RX 6700 XT (12272 MiB, 11474 MiB free)")]
    public void FoldersFilesAndNames_AreTakenOut_AndTheRestStays(string line, string expected) =>
        Assert.Equal(expected, PrivateWords.Remove(line, "josmith", "jos-pc", "AM"));

    [Fact]
    public void FailedStart_KeepsWhatWentWrong_WithoutTimesAndFiles()
    {
        RunNotes.AddFailedStart("Test engine A",
        [
            "0.00.112.149 I srv    load_model: loading model 'D:/me/a.gguf'",
            "0.00.210.857 E ggml_cuda_init: failed to initialize CUDA: no CUDA-capable device is detected",
            "0.00.300.000 E load_model: failed to load model, 'D:/me/a.gguf'",
            "0.00.300.001 E load_model: failed to load model, 'D:/me/a.gguf'",
        ]);
        RunNotes.AddFailedStart("Test engine B", ["The program went away."]);

        Assert.Equal(
            ["E ggml_cuda_init: failed to initialize CUDA: no CUDA-capable device is detected", "E load_model: failed to load model, '(a file)'"],
            LogOf("Test engine A did not start"));
        Assert.Equal(["The program went away."], LogOf("Test engine B did not start"));
    }

    [Fact]
    public void Breakdown_InTheMiddleOfAConversation_KeepsNothingThatWasSaid()
    {
        RunNotes.AddBreakdown("Test engine C",
        [
            "0.10.000.001 E srv send_error: error: Failed to parse input at pos 5: My sister Vera has an error in her Vulkan homework",
            "I told her about vk::Device and ggml_vulkan: yesterday",
            "0.10.000.002 E ggml_vulkan: Device memory allocation of size 1024 failed.",
            "D:/a/llama.cpp/ggml/src/ggml-vulkan/ggml-vulkan.cpp:2741: GGML_ASSERT(fence) failed",
            "vk::Queue::submit: ErrorDeviceLost",
        ]);

        Assert.Equal(
            ["E ggml_vulkan: Device memory allocation of size 1024 failed.", "ggml-vulkan.cpp:2741: GGML_ASSERT(fence) failed", "vk::Queue::submit: ErrorDeviceLost"],
            LogOf("Test engine C ended by itself"));
    }

    private static IReadOnlyList<string> LogOf(string what) => RunNotes.Read().Problems.Single(p => p.What == what).Log;

    [Fact]
    public void Speed_IsTheMiddleOfWhatWasMeasured()
    {
        var chat = new ModelRun(ModelRole.Chat, "llama Q4_K_M, 7.0 GB", "on the graphics card");
        Assert.Equal("nothing measured", chat.Describe());
        chat.Loaded(TimeSpan.FromSeconds(3.21));
        chat.Answered(TimeSpan.FromSeconds(9), 101, TimeSpan.FromSeconds(50));
        chat.Answered(TimeSpan.FromSeconds(0.5), 101, TimeSpan.FromSeconds(2));
        chat.Answered(TimeSpan.FromSeconds(0.4), 101, TimeSpan.FromSeconds(2.5));

        // Too short to say how fast it writes.
        chat.Answered(TimeSpan.FromSeconds(0.5), 2, TimeSpan.FromSeconds(0.001));
        Assert.Equal("loaded in 3.2 s; first word after 0.50 s; writes 40 tokens per second; measured 4 times", chat.Describe());

        var voice = new ModelRun(ModelRole.Tts, "Kokoro, 0.2 GB", "on the processor");
        voice.Handled(TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(1.5));
        Assert.Equal("4.0 s of speech per second; measured 1 time", voice.Describe());
        var pictures = new ModelRun(ModelRole.Image, "Flux2, 5.0 GB", "on the graphics card");
        pictures.Drew(TimeSpan.FromSeconds(12.4));
        pictures.Failed(@"No room for C:\Users\me\a.gguf");
        Assert.Equal("a picture in 12 s; measured 1 time; did not load: No room for (a file)", pictures.Describe());
    }

    [Fact]
    public void Report_SaysWhatSomeoneElseNeedsToHelp()
    {
        const ulong gb = 1UL << 30;
        var hardware = new HardwareInfo("Intel Core i7", 20, 32 * gb, 20 * gb,
        [
            new("NVIDIA GeForce RTX 4060 Laptop GPU", 2, new(1, 4, 303), new(12, 8), 8 * gb, 7 * gb) { VulkanIndex = 1, DriverVersion = new(32, 0, 15, 7680) },
            new("Intel(R) Iris(R) Xe Graphics", 1, new(1, 3), null, gb / 8, null) { VulkanIndex = 0, IsIntegrated = true },
        ]);
        var run = new ModelRun(ModelRole.Chat, "qwen35 Q5_K_M, 6.1 GB", "33 of 33 layers on the graphics card, context 8192");
        run.Loaded(TimeSpan.FromSeconds(4));
        var facts = new ReportFacts("1.2.3", new(2026, 12, 24), 26100, false, GraphicsCard.Choose(hardware, null),
            ["cuda: ended with code 0xC0000135", "vulkan: Vulkan0: NVIDIA GeForce RTX 4060 Laptop GPU (8188 MiB, 7000 MiB free)"], [run],
            [new(new DateTimeOffset(2026, 12, 24, 18, 30, 0, TimeSpan.Zero), "The chat engine (cuda) did not start", ["no such device"])],
            [new(new DateTimeOffset(2026, 12, 24, 18, 31, 5, TimeSpan.Zero), "The microphone delivered nothing for 3.1 s")]);

        Assert.Equal("""
            Sarunio 1.2.3, report about a PC, 2026-12-24

            PC
              Windows build 26100, the app runs from its own folder
              Intel Core i7, 20 threads
              RAM 32.0 GB, 20.0 GB free

            Graphics cards
              NVIDIA GeForce RTX 4060 Laptop GPU, used for models
                8.0 GB, 7.0 GB free, separate card
                Vulkan 1.4.303, CUDA 12.8, driver 32.0.15.7680
              Intel(R) Iris(R) Xe Graphics
                0.1 GB, free memory unknown, part of the processor
                Vulkan 1.3, no CUDA, driver unknown

            What the chat engine sees
              cuda: ended with code 0xC0000135
              vulkan: Vulkan0: NVIDIA GeForce RTX 4060 Laptop GPU (8188 MiB, 7000 MiB free)

            Models since the app was started
              Chat: qwen35 Q5_K_M, 6.1 GB, 33 of 33 layers on the graphics card, context 8192
                loaded in 4.0 s

            Problems since the app was started
              18:30 The chat engine (cuda) did not start
                no such device

            Long waits since the app was started
              18:31:05 The microphone delivered nothing for 3.1 s

            """.ReplaceLineEndings("\n"), PcReport.Write(facts));

        // The folder may have a name in it, so it stays out.
        var radeon = new HardwareInfo("CPU", 16, 32 * gb, 20 * gb, [new("AMD Radeon RX 9070 XT", 1, new(1, 4), null, 16 * gb, null) { IsRdna4 = true }]) { RocmFolder = @"C:\Vera\bin" };
        var toolkit = PcReport.Write(facts with { Hardware = radeon });
        Assert.Contains("driver unknown, AMD's toolkit is installed\n", toolkit);
        Assert.DoesNotContain("Vera", toolkit);

        var none = PcReport.Write(facts with { Hardware = hardware with { Gpus = [] }, Engines = [], Runs = [], Problems = [], Waits = [] });
        Assert.Contains("None, so the processor does the work", none);
        Assert.Contains("It is not installed", none);
        Assert.EndsWith("Long waits since the app was started\n  None\n", none);
    }

    [Fact]
    public void DriverVersion_IsUnpacked() => Assert.Equal(new Version(32, 0, 15, 7680), DxgiProbe.DecodeDriver((32L << 48) | (15L << 16) | 7680));
}

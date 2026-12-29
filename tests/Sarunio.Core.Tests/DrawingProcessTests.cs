using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Sarunio.Backends.StableDiffusion;
using Sarunio.Drawing;

namespace Sarunio.Core.Tests;

public sealed class DrawingProcessTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "sarunio-drawing");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Options_ArriveAsTheyWereSent()
    {
        var picture = new Picture(2, 1, [1, 2, 3, 4, 5, 6]);
        var options = new Dictionary<string, object>
        {
            ["prompt"] = "a cat, \"Sarunas\", 猫", ["seed"] = long.MaxValue, ["strength"] = 0.7, ["hires.enabled"] = true, ["init_image"] = picture, ["ref_images"] = new[] { picture, picture },
            ["loras"] = new[] { new AddOn("D:/Größe/ink.safetensors", -0.5), new AddOn("b", 1) },
            ["sample.sigmas"] = new[] { 1, 0.5, 0 },
        };
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.WriteOptions(options);
            Assert.Throws<ArgumentException>(() => writer.WriteOptions(new Dictionary<string, object> { ["steps"] = 4 }));
        }

        stream.Position = 0;
        var read = new BinaryReader(stream).ReadOptions();
        Assert.Equal(options.Keys, read.Keys);
        Assert.Equal([options["prompt"], options["seed"], options["strength"], options["hires.enabled"]], read.Values.Take(4));
        Assert.Equal((double[])options["sample.sigmas"], Assert.IsAssignableFrom<IReadOnlyList<double>>(read["sample.sigmas"]));
        Assert.Equal((AddOn[])options["loras"], Assert.IsAssignableFrom<IReadOnlyList<AddOn>>(read["loras"]));
        Assert.All(Assert.IsAssignableFrom<IReadOnlyList<Picture>>(read["ref_images"]).Append(Assert.IsType<Picture>(read["init_image"])), p =>
        {
            Assert.Equal((2, 1), (p.Width, p.Height));
            Assert.Equal(picture.Pixels, p.Pixels);
        });
    }

    /// <summary>Some models also say how much of each pixel is there. A portrait has no use for that.</summary>
    [Fact]
    public void Picture_WithHoles_IsLaidOnWhite() =>
        Assert.Equal([10, 20, 30, 255, 255, 255, 127, 127, 255], Picture.OnWhite([10, 20, 30, 255, 0, 0, 0, 0, 0, 0, 255, 128]));

    [Theory]
    [InlineData(0, 5)]
    [InlineData(5, 100_000)]
    public void Picture_OfAnImpossibleSize_IsRefused(int width, int height)
    {
        var bytes = BitConverter.GetBytes(width).Concat(BitConverter.GetBytes(height)).ToArray();
        Assert.Throws<InvalidDataException>(() => new BinaryReader(new MemoryStream(bytes)).ReadPicture());
    }

    [Theory]
    [InlineData("ggml_vulkan: Device memory allocation of size 4294967296 failed.", true)]
    [InlineData("vk::Queue::submit: ErrorOutOfDeviceMemory", true)]
    [InlineData("vk::Device::waitForFences: ErrorDeviceLost", false)]
    [InlineData("allocated 5 MB\nfailed to read the file", false)]
    public void Memory_IsRecognisedInWhatTheLibrarySays(string said, bool expected) => Assert.Equal(expected, Protocol.IsAboutMemory(said));

    [Fact]
    public async Task WithoutTheLibrary_TheProgramSaysSo_AndGoesOn()
    {
        using var empty = new TestModelFiles();
        var folder = Path.GetDirectoryName(empty.PathOf("x"))!;
        using var process = new DrawingProcess(Folder, folder);

        var failure = await Assert.ThrowsAsync<DrawingFailedException>(() => process.LoadAsync(folder, null, new Dictionary<string, object>(), Ct));
        Assert.Contains("stable-diffusion.dll", failure.Message);
        Assert.False(failure.IsOutOfMemory);
        Assert.True(process.IsAlive);
        Assert.Contains("No model was loaded", (await Assert.ThrowsAsync<DrawingFailedException>(() => process.DrawAsync(new Dictionary<string, object>(), null, Ct))).Message);
    }

    [Fact]
    public async Task ProgramThatStops_IsAFailure_AndNotTheEndOfTheApp()
    {
        using var process = new DrawingProcess(Folder, Folder);
        using (var program = Process.GetProcessById(process.Id))
        {
            program.Kill();
            await program.WaitForExitAsync(Ct);
        }

        Assert.False(process.IsAlive);
        Assert.Contains("has stopped", (await Assert.ThrowsAsync<DrawingFailedException>(() => process.DrawAsync(new Dictionary<string, object>(), null, Ct))).Message);
    }

    [Fact]
    public async Task Program_EndsWithItsOwner_AndWhenCancelled()
    {
        var process = new DrawingProcess(Folder, Folder);
        using var program = Process.GetProcessById(process.Id);
        process.Dispose();
        await program.WaitForExitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        using var other = new DrawingProcess(Folder, Folder);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => other.DrawAsync(new Dictionary<string, object>(), null, cancelled.Token));

        Assert.Throws<Win32Exception>(() => new DrawingProcess(Path.Combine(Folder, "gone"), Folder));
    }
}

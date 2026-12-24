namespace Sarunio.Core.Tests;

public sealed class JsonStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sarunio-" + Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string FilePath => Path.Combine(_folder, "some.json");

    public JsonStoreTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Long enough that a half-written file would be noticed.</summary>
    private static Content Numbered(int number) => new(number, new string('x', 20_000), number);

    private Task SaveAsync(int number, CancellationToken? ct = null) => JsonStore.SaveAsync(FilePath, Numbered(number), ct ?? Ct);

    private async Task<int> LoadAsync()
    {
        var content = await JsonStore.LoadAsync<Content>(FilePath, Ct);
        Assert.Equal(Numbered(content!.First), content);
        return content.First;
    }

    private void AssertNothingIsLeftBehind() => Assert.Equal([FilePath], Directory.GetFiles(_folder));

    [Fact]
    public async Task EverySave_Succeeds_WhileOthersKeepReading()
    {
        const int last = 100;
        await SaveAsync(0);
        using var saved = new CancellationTokenSource();
        async Task SaveAllAsync()
        {
            try
            {
                for (var number = 1; number <= last; number++)
                {
                    await SaveAsync(number);
                }
            }
            finally
            {
                await saved.CancelAsync();
            }
        }

        // Each read finds a whole file, and never an older one than the read before.
        async Task ReadAllAsync()
        {
            for (var read = 0; !saved.IsCancellationRequested;)
            {
                var next = await LoadAsync();
                Assert.InRange(next, read, last);
                read = next;
            }
        }

        await Task.WhenAll(Task.Run(SaveAllAsync, Ct), Task.Run(ReadAllAsync, Ct));
        Assert.Equal(last, await LoadAsync());
        AssertNothingIsLeftBehind();
    }

    /// <summary>As a virus scanner or OneDrive does.</summary>
    [Fact]
    public async Task FileThatIsHeldForAMoment_IsSavedAndRead_OnceItIsFree()
    {
        await SaveAsync(1);
        Task saving;
        await using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            saving = SaveAsync(2);
            await Task.Delay(50, Ct);
            Assert.False(saving.IsCompleted);
            Assert.Equal(1, await LoadAsync());
        }

        await saving;
        Task<int> loading;
        await using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            loading = LoadAsync();
            await Task.Delay(50, Ct);
            Assert.False(loading.IsCompleted);
        }

        Assert.Equal(2, await loading);
        AssertNothingIsLeftBehind();
    }

    [Fact]
    public async Task FileThatStaysBusy_KeepsWhatItHas_AndNothingIsLeftBehind()
    {
        await SaveAsync(1);
        await using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SaveAsync(2));
            AssertNothingIsLeftBehind();

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var saving = SaveAsync(3, stop.Token);
            await Task.Delay(50, Ct);
            Assert.False(saving.IsCompleted);
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => saving);
            AssertNothingIsLeftBehind();
        }

        Assert.Equal(1, await LoadAsync());
    }

    private sealed record Content(int First, string Text, int Last);
}

using Sarunio.Core.Setup;

namespace Sarunio.Core.Tests;

public sealed class ModelsFolderTests : IDisposable
{
    private readonly TestModelFiles _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Data => _files.PathOf("app/data");

    private string SettingsFile => Path.Combine(Data, "settings.json");

    public void Dispose() => _files.Dispose();

    private string Make(string name) => Directory.CreateDirectory(_files.PathOf(name)).FullName;

    /// <summary>A drive letter nothing is connected to.</summary>
    private static string MissingDrive() => $@"{"ZYXWVUTSRQPONMLKJIHGFED".First(l => !Directory.Exists($@"{l}:\") && DriveInfo.GetDrives().All(d => d.Name[0] != l))}:\";

    [Fact]
    public async Task WithoutAChoice_ItIsNextToTheData_AndNeedNotExist()
    {
        var folder = await ModelsFolder.LoadAsync(Data, Ct);

        Assert.Equal((Path.GetFullPath(_files.PathOf("app/models")), false, null), (folder.FullPath, folder.IsChosen, folder.FindProblem()));
        Assert.False(Directory.Exists(folder.FullPath));
        Assert.Equal(AppFolders.Models, ModelsFolder.DefaultFor(AppFolders.Data).FullPath);
    }

    [Fact]
    public async Task AChosenFolder_IsKept_AndCanBeGivenUpAgain()
    {
        var large = Make("large drive/ķēdes modeļi");
        await AppSettings.UpdateAsync(Data, s => s with { UserName = "Myra" }, Ct);

        Assert.Equal(new ModelsFolder(large, true), await ModelsFolder.ChooseAsync(Data, large + @"\", Ct));
        Assert.Equal(new ModelsFolder(large, true), await ModelsFolder.LoadAsync(Data, Ct));
        Assert.Equal("Myra", (await AppSettings.LoadAsync(Data, Ct)).UserName);
        Assert.Empty(Directory.GetFileSystemEntries(large));

        await ModelsFolder.ChooseAsync(Data, null, Ct);
        Assert.Equal("", (await AppSettings.LoadAsync(Data, Ct)).ModelsFolder);

        // The folder of the app is no choice, also when someone picks it by hand.
        Assert.False((await ModelsFolder.ChooseAsync(Data, _files.PathOf("APP/Models"), Ct)).IsChosen);
        Assert.Equal("", (await AppSettings.LoadAsync(Data, Ct)).ModelsFolder);
    }

    [Fact]
    public async Task AFolderInsideTheApp_MovesWithIt()
    {
        await ModelsFolder.ChooseAsync(Data, Make("app/my models"), Ct);
        Assert.Contains("\"../my models\"", await File.ReadAllTextAsync(SettingsFile, Ct));

        Directory.Move(_files.PathOf("app"), _files.PathOf("moved"));

        var folder = await ModelsFolder.LoadAsync(_files.PathOf("moved/data"), Ct);
        Assert.Equal((Path.GetFullPath(_files.PathOf("moved/my models")), null), (folder.FullPath, folder.FindProblem()));
    }

    [Theory]
    [InlineData("""{ "modelsFolder": null }""")]
    [InlineData("""{ "modelsFolder": "  " }""")]
    [InlineData("""{ "modelsFolder": "../models" }""")]
    public async Task HandWrittenSettings_CanSayTheUsualFolder(string json)
    {
        Directory.CreateDirectory(Data);
        await File.WriteAllTextAsync(SettingsFile, json, Ct);
        Assert.Equal(ModelsFolder.DefaultFor(Data), await ModelsFolder.LoadAsync(Data, Ct));
    }

    /// <summary>Removing a part deletes its whole folder, and would take the models along.</summary>
    [Theory]
    [InlineData("app/tools/stable-diffusion")]
    [InlineData("app/tools")]
    [InlineData("app/downloads")]
    [InlineData("app/data/models")]
    public async Task FoldersInWhichTheAppDeletesThings_AreRefused(string name)
    {
        var error = await Assert.ThrowsAsync<IOException>(() => ModelsFolder.ChooseAsync(Data, Make(name), Ct));

        Assert.Contains("own files", error.Message);
        Assert.False(File.Exists(SettingsFile));
    }

    [Fact]
    public async Task ADriveThatIsNotConnected_IsOneSentence_AndChangesNothing()
    {
        var folder = Path.Combine(MissingDrive(), "Models");
        await ModelsFolder.ChooseAsync(Data, Make("before"), Ct);
        var before = await File.ReadAllTextAsync(SettingsFile, Ct);

        var error = await Assert.ThrowsAsync<IOException>(() => ModelsFolder.ChooseAsync(Data, folder, Ct));

        Assert.Contains(folder, error.Message);
        Assert.DoesNotContain(". ", error.Message);
        Assert.EndsWith(".", error.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(SettingsFile, Ct));

        // It was there when it was chosen, and is gone later.
        var gone = await ModelsFolder.LoadAsync(Data, Ct);
        Directory.Delete(gone.FullPath);
        Assert.NotNull(gone.FindProblem());
        Assert.True(gone.Holds(Path.Combine(gone.FullPath, "a.gguf")));
        Assert.False(gone.Holds(gone.FullPath + "2/a.gguf") || gone.Holds(null));
        Assert.Equal((folder[..3], null), (DriveSpace.Of(folder).Root, DriveSpace.Of(folder).FreeBytes));
    }

    [Fact]
    public void Space_IsMeasured_AlsoWhereNoFolderIsYet_AndOnNetworkPaths()
    {
        var here = DriveSpace.Of(_files.Folder);
        Assert.True(here.FreeBytes > 0);
        Assert.Equal($"drive {Path.GetPathRoot(_files.Folder)![0]}:", here.Name, ignoreCase: true);
        Assert.Equal(here.Root, DriveSpace.Of(_files.PathOf("not/there/yet")).Root);

        // Every PC shares its drives with its administrators, so this is a network path without a network.
        var share = $@"\\localhost\{Path.GetPathRoot(_files.Folder)![0]}$";
        Assert.SkipUnless(Directory.Exists(share), "The administrative share cannot be reached.");
        var remote = DriveSpace.Of(Path.Combine(share, Path.GetRelativePath(Path.GetPathRoot(_files.Folder)!, _files.Folder)));
        Assert.True(remote.FreeBytes > 0);
        Assert.Equal(share, remote.Name, ignoreCase: true);
    }

    [Fact]
    public void Space_IsSharedOnOneDrive_AndCountedForEachOfTwo()
    {
        const long gb = 1L << 30;
        var (large, small) = (new DriveSpace(@"E:\", 10 * gb), new DriveSpace(@"D:\", 2 * gb));
        var needs = new SpaceNeeds(6 * gb, gb);

        Assert.Null(new FreeSpace(large, small).FindShortage(needs));
        Assert.Equal((small, 7 * gb), new FreeSpace(small, small).FindShortage(needs));
        Assert.Equal((small, 6 * gb), new FreeSpace(small, large).FindShortage(needs));
        Assert.Equal((small, 3 * gb), new FreeSpace(large, small).FindShortage(needs with { PartBytes = 3 * gb }));

        // A full drive is no problem for what does not go there, and one nobody can measure is given a try.
        Assert.Null(new FreeSpace(new DriveSpace(@"E:\", 0), small).FindShortage(new SpaceNeeds(0, gb)));
        Assert.Null(new FreeSpace(new DriveSpace(@"\\nas\share\", null), small).FindShortage(needs));
        Assert.Contains(@"\\nas\share", new DriveSpace(@"\\nas\share\", null).Name);
        Assert.Contains("drive D:", Assert.Throws<IOException>(() => small.Check(2 * gb)).Message);
    }
}

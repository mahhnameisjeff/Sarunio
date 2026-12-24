using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sarunio.Core.Models;

namespace Sarunio.App.ViewModels;

/// <summary>What a file could be for, when it does not say so itself.</summary>
public sealed record ModelUseOption(IBackendFactory Backend, string Name)
{
    /// <summary>What screen readers announce for it in a list.</summary>
    public override string ToString() => Name;
}

/// <summary>Asks what the user's own files are for, one at a time, when they do not say so themselves. Used from the UI thread only.</summary>
/// <param name="run">Runs an answer the way the screen runs everything else, with its errors and its busy sign.</param>
/// <param name="add">Adds a file for the use the user chose.</param>
public sealed partial class FileQuestionViewModel(Func<Func<Task>, Task> run, Func<string, IBackendFactory, Task> add) : ObservableObject
{
    private readonly Queue<(string Path, IReadOnlyList<IBackendFactory> Choices)> _pending = [];

    /// <summary>The uses to choose from; empty when there is nothing to ask.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    public partial IReadOnlyList<ModelUseOption> Choices { get; private set; } = [];

    public bool IsOpen => Choices.Count > 0;

    [ObservableProperty]
    public partial string Text { get; private set; } = "";

    public void Ask(string path, IReadOnlyList<IBackendFactory> choices)
    {
        _pending.Enqueue((path, choices));
        AskNext();
    }

    /// <param name="option">What the file is for; null leaves it out.</param>
    [RelayCommand]
    private Task ChooseAsync(ModelUseOption? option) => run(async () =>
    {
        if (_pending.TryDequeue(out var file))
        {
            AskNext();
            if (option is not null)
            {
                await add(file.Path, option.Backend);
            }
        }
    });

    /// <summary>One question at a time, until every file has its answer.</summary>
    private void AskNext()
    {
        if (_pending.TryPeek(out var file))
        {
            Text = $"What is {Path.GetFileName(file.Path)} for?";
            Choices = [.. file.Choices.Select(b => new ModelUseOption(b, $"{ModelItemViewModel.NameOf(b.Role)} ({b.DisplayName})"))];
        }
        else
        {
            Choices = [];
        }
    }
}

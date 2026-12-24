namespace Sarunio.Core.Models;

/// <param name="Talking">How the chat model, speech recognition, voice and embedding model fit together; null when the profile has none of them.</param>
/// <param name="TalkingGpuBytes">What talking takes on the GPU.</param>
/// <param name="Drawing">How the image model fits next to the voice; null when the profile has none.</param>
public sealed record ProfileFitResult(FitLevel? Talking, long TalkingGpuBytes, FitLevel? Drawing);

/// <summary>
/// Estimates a profile the way the app loads it: talking uses the chat model, speech recognition and voice at once,
/// while drawing a portrait first unloads the chat model and speech recognition, so only the voice stays beside it.
/// </summary>
public static class ProfileFit
{
    public static ProfileFitResult Estimate(IReadOnlyList<(ModelLoad Load, ModelRole Role)> models, MemoryBudget budget)
    {
        var talking = models.Where(m => m.Role is ModelRole.Chat or ModelRole.Stt or ModelRole.Tts or ModelRole.Embedding).Select(m => m.Load).ToList();
        var talkFits = FitEstimator.EstimateTogether(talking, budget);

        FitLevel? drawing = null;
        if (models.FirstOrDefault(m => m.Role == ModelRole.Image).Load is { } image)
        {
            var beside = models.Where(m => m.Role == ModelRole.Tts).Select(m => m.Load).Append(image).ToList();
            drawing = FitEstimator.EstimateTogether(beside, budget)[^1].Level;
        }

        return new ProfileFitResult(talkFits.Count == 0 ? null : talkFits.Max(f => f.Level), talkFits.Sum(f => f.GpuBytes), drawing);
    }
}

using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Sarunio.Core;

namespace Sarunio.Backends.Piper;

/// <summary>
/// Turns text into phonemes with the espeak-ng program. It runs as a separate process, both because a crash there
/// cannot take the app down and because its GPL licence does not allow linking it into the app.
/// </summary>
/// <param name="folder">The folder with the program and its data.</param>
internal sealed partial class EspeakPhonemizer(string folder)
{
    public const string FileName = "espeak-ng.exe";

    /// <summary>Starts right away, so a missing program is noticed while loading and not in mid-conversation.</summary>
    /// <exception cref="EngineException">espeak-ng is missing or does not know the language.</exception>
    public async Task CheckAsync(string voice, CancellationToken ct)
    {
        if (!ValidVoice().IsMatch(voice) || (await PhonemizeAsync(["a"], voice, ct).ConfigureAwait(false))[0].Length == 0)
        {
            throw new EngineException($"espeak-ng does not know the language '{voice}' of this Piper voice.");
        }
    }

    /// <param name="clauses">Parts of a sentence without their punctuation, which espeak-ng would drop.</param>
    /// <returns>The phonemes of each clause.</returns>
    public async Task<IReadOnlyList<string>> PhonemizeAsync(IReadOnlyList<string> clauses, string voice, CancellationToken ct)
    {
        // A blank line ends a clause, and every clause comes back as one line.
        var lines = await RunAsync(string.Join("\n\n", clauses), voice, ct).ConfigureAwait(false);
        if (lines.Count == clauses.Count)
        {
            return lines;
        }

        // A very long clause comes back in several lines. Ask for each one alone to know which belong together.
        var phonemes = new List<string>(clauses.Count);
        foreach (var clause in clauses)
        {
            phonemes.Add(string.Join(' ', await RunAsync(clause, voice, ct).ConfigureAwait(false)));
        }

        return phonemes;
    }

    private async Task<IReadOnlyList<string>> RunAsync(string text, string voice, CancellationToken ct)
    {
        using var process = new Process
        {
            // The data folder is given as ".", because espeak-ng cannot open paths with letters like "ķ".
            StartInfo = new ProcessStartInfo(Path.Combine(folder, FileName), ["--path=.", "-q", "--ipa", "-b", "1", "-v", voice, "--stdin"])
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                StandardOutputEncoding = Encoding.UTF8,
            },
        };
        try
        {
            process.Start();
        }
        catch (Win32Exception e)
        {
            throw new EngineException($"Piper voices need espeak-ng, which is missing from {folder}.", e);
        }

        try
        {
            ChildProcessJob.Add(process);
        }
        catch (Win32Exception)
        {
            // It may be done already.
        }

        try
        {
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var errors = process.StandardError.ReadToEndAsync(ct);
            await process.StandardInput.WriteAsync((text + "\n").AsMemory(), ct).ConfigureAwait(false);
            process.StandardInput.Close();
            var lines = await output.ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            DetailLog.Write("Voice", "Pronunciation", $">> {voice} {text}\n<< {lines.Trim()}");

            // "(en)" marks a word espeak-ng pronounces in another language; it is not a sound.
            return [.. LanguageMark().Replace(lines, "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)];
        }
        catch (IOException e)
        {
            throw new EngineException("espeak-ng stopped unexpectedly.", e);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }

    [GeneratedRegex(@"\([a-z-]+\)")]
    private static partial Regex LanguageMark();

    /// <summary>The name comes from a downloaded file, so it must not be able to pass for another option.</summary>
    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_+-]*\z")]
    private static partial Regex ValidVoice();
}

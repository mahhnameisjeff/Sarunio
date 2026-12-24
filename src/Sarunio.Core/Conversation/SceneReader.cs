using System.Runtime.CompilerServices;
using System.Text;
using Sarunio.Core.Characters;

namespace Sarunio.Core.Conversation;

/// <summary>A piece of what somebody in a scene says.</summary>
public readonly record struct SceneLine(Character Speaker, string Text);

/// <summary>
/// Reads what the chat model writes for a scene, lines such as "Emma: Come in.", and says whose words they are while they
/// are being written. The reply ends where the model goes on for the user, or after everybody had their turn. Somebody who
/// speaks without being asked is left out.
/// </summary>
/// <param name="speakers">Who is to speak, one after another; see <see cref="SceneTurns"/>.</param>
/// <param name="maxSentences">For each of them; see <see cref="ReplyGuard"/>.</param>
public sealed class SceneReader(Cast cast, IReadOnlyList<Character> speakers, string userName, int? maxSentences)
{
    private enum LineStart
    {
        Unclear,
        Words,
        Label,
    }

    /// <summary>Who a line can begin with; null is the user.</summary>
    private readonly IReadOnlyList<(string Name, Character? Member)> _labels =
        [.. cast.CallNames.Select(n => (n.Name, (Character?)n.Member)), .. new[] { userName, "User", "You", "{{user}}" }.Select(n => (n, (Character?)null))];

    private readonly List<Character> _waiting = [.. speakers];
    private readonly List<SceneLine> _said = [];
    private string _pending = "";
    private Character? _current;
    private ReplyGuard? _guard;
    private bool _hasSpoken;
    private bool _isFull;
    private bool _isOver;
    private bool _atLineStart = true;
    private bool _afterLabel;
    private bool _hasStars;

    /// <summary>Who speaks now without having been asked.</summary>
    private Character? _leftOut;

    /// <summary>The first of them, who counts when nobody who was asked says anything.</summary>
    private Character? _standIn;
    private readonly StringBuilder _standInWords = new();

    /// <summary>Passes the words on until everybody had their turn. Stopping ends the stream it reads, so the model stops writing.</summary>
    public async IAsyncEnumerable<SceneLine> ReadAsync(IAsyncEnumerable<string> pieces, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var piece in pieces.WithCancellation(ct).ConfigureAwait(false))
        {
            _pending += piece;
            foreach (var line in Take(isLast: false))
            {
                yield return line;
            }

            if (_isOver)
            {
                yield break;
            }
        }

        foreach (var line in Take(isLast: true))
        {
            yield return line;
        }
    }

    private List<SceneLine> Take(bool isLast)
    {
        _said.Clear();
        while (_pending.Length > 0 && !_isOver && (_atLineStart ? BeginLine(isLast) : _afterLabel ? SkipLabelEnd(isLast) : TakeWords()))
        {
        }

        if (isLast)
        {
            FinishSpeaker();

            if (_current is null && _standIn is { } speaker && _standInWords.ToString().Trim() is { Length: > 0 } words)
            {
                _said.Add(new SceneLine(speaker, words));
            }
        }

        return _said;
    }

    /// <returns>False when more has to be written before it is clear whose line it is.</returns>
    private bool BeginLine(bool isLast)
    {
        _pending = _pending.TrimStart();
        if (_pending.Length == 0)
        {
            return false;
        }

        var (start, speaker, length) = LookAt(_pending, isLast);
        if (start == LineStart.Unclear)
        {
            return false;
        }

        _atLineStart = false;
        if (start == LineStart.Label)
        {
            (_afterLabel, _hasStars) = (true, _pending[0] == '*');
            _pending = _pending[length..];
            if (speaker is null)
            {
                FinishSpeaker();
                _isOver = true;
                return false;
            }

            Begin(speaker);
        }
        else if (FindInNarration(_pending) is { } next)
        {
            Begin(next);
        }
        else if (_current is null && _leftOut is null)
        {
            // Without a name it is the one who was asked.
            Begin(_waiting[0]);
        }
        else
        {
            Say("\n");
        }

        return true;
    }

    /// <summary>"**Emma:** Hello" leaves two stars behind the colon, and one alone would begin a narration.</summary>
    private bool SkipLabelEnd(bool isLast)
    {
        _pending = _pending.TrimStart(' ', '\t');
        if (!isLast && _pending is "" or "*")
        {
            return false;
        }

        _pending = _hasStars && _pending.StartsWith("**", StringComparison.Ordinal) ? _pending[2..].TrimStart(' ', '\t') : _pending;
        _afterLabel = false;
        return true;
    }

    private bool TakeWords()
    {
        var end = _pending.IndexOf('\n', StringComparison.Ordinal);
        var words = end < 0 ? _pending : _pending[..end];
        (_pending, _atLineStart) = end < 0 ? ("", false) : (_pending[(end + 1)..], true);
        Say(words);
        return true;
    }

    private void Begin(Character speaker)
    {
        if (speaker == _current)
        {
            _leftOut = null;
            Say("\n");
            return;
        }

        FinishSpeaker();
        if (_waiting.Remove(speaker))
        {
            (_current, _guard) = (speaker, new ReplyGuard(speaker.Name, userName, maxSentences));
            (_hasSpoken, _isFull, _leftOut) = (false, false, null);
        }
        else if (_waiting.Count == 0)
        {
            _isOver = true;
        }
        else
        {
            (_leftOut, _standIn) = (speaker, _standIn ?? speaker);
        }
    }

    private void Say(string words)
    {
        if (_leftOut is not null)
        {
            _standInWords.Append(_leftOut == _standIn ? words : "");
            return;
        }

        if (_isFull || _guard is null || (!_hasSpoken && string.IsNullOrWhiteSpace(words)))
        {
            return;
        }

        // The guard may hold back the first words for a while, so this is about what it got.
        _hasSpoken = true;
        Pass(_guard.Add(words));
    }

    private void FinishSpeaker()
    {
        if (!_isFull && _leftOut is null && _guard is not null)
        {
            Pass(_guard.Finish());
        }
    }

    private void Pass((string Text, bool Stop) words)
    {
        if (words.Text.Length > 0)
        {
            _said.Add(new SceneLine(_current!, words.Text));
        }

        if (words.Stop)
        {
            _isFull = true;
            _isOver = _waiting.Count == 0;
        }
    }

    private (LineStart Start, Character? Speaker, int Length) LookAt(string line, bool isLast)
    {
        var rest = line.TrimStart('*', ' ', '\t');
        var isUnclear = !isLast && rest.Length == 0;
        foreach (var (name, member) in _labels)
        {
            if (!rest.StartsWith(name, StringComparison.OrdinalIgnoreCase))
            {
                isUnclear |= !isLast && name.StartsWith(rest, StringComparison.OrdinalIgnoreCase);
                continue;
            }

            var after = rest[name.Length..].TrimStart('*', ' ', '\t');
            if (after.StartsWith(':') || after.StartsWith('：'))
            {
                return (LineStart.Label, member, line.Length - after.Length + 1);
            }

            isUnclear |= !isLast && after.Length == 0;
        }

        return (isUnclear ? LineStart.Unclear : LineStart.Words, null, 0);
    }

    /// <summary>Some models leave out the name when the line begins with what the next one does: "*Mira leans back.* No."</summary>
    private Character? FindInNarration(string line)
    {
        if (_current is null || line[0] != '*')
        {
            return null;
        }

        var words = line.TrimStart('*');
        return cast.CallNames.FirstOrDefault(n => _waiting.Contains(n.Member) && words.StartsWith(n.Name, StringComparison.OrdinalIgnoreCase)
            && !char.IsLetter(words.ElementAtOrDefault(n.Name.Length))).Member;
    }
}

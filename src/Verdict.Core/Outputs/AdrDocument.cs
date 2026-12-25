using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Verdict.Core.Outputs;

/// <summary>
/// The MADR-style Markdown text of a decision record, its file name and number (pure; no file access). Peer text is
/// cleaned before it is written: single-line fields lose line breaks and control characters, so they cannot add a
/// heading, list item or front-matter key; the context keeps its line breaks. Layout: docs/outputs.md.
/// </summary>
public static partial class AdrDocument
{
    /// <summary>The front-matter key that names the request an ADR was written for.</summary>
    public const string RequestKey = "verdict-request";

    /// <summary>The front-matter key that names the decision round of an ADR (only written for round 2 or more; an
    /// ADR without it is round 1).</summary>
    public const string RoundKey = "verdict-round";

    /// <summary>The front-matter key that names the file of the ADR this one supersedes.</summary>
    public const string SupersedesKey = "supersedes";

    private const int MaxSlugLength = 50;

    /// <summary>The ADR text for the record with the given number. With <paramref name="supersededFile"/> (the file
    /// name of the superseded ADR, <c>NNNN-slug.md</c>) it gets <c>supersedes:</c> in the front matter and a
    /// "Supersedes" link under the title. <paramref name="names"/> gives a participant's display name (or null) for
    /// the <c>deciders</c> and <c>consulted</c> lines; without it they hold the short ids only. A participant whose
    /// short id equals that of a different participant (deciders and consulted together) is written with its full
    /// id instead.</summary>
    public static string Render(
        DecisionRecord record,
        int number,
        string? supersededFile = null,
        Func<ParticipantId, string?>? names = null)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(number);
        int? supersededNumber = null;
        if (supersededFile is not null)
        {
            supersededNumber = NumberOf(supersededFile);
            if (supersededNumber is null || !IsPlainFileName(supersededFile))
            {
                throw new ArgumentException("The superseded file is not an ADR file name.", nameof(supersededFile));
            }
        }

        HashSet<ParticipantId> colliding = Colliding(record.Deciders.Concat(record.Consulted));
        StringBuilder text = new();
        text.Append("---\n");
        text.Append("status: accepted\n");
        text.Append("date: ").Append(record.DecidedAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .Append('\n');
        text.Append("deciders: ").Append(Participants(record.Deciders, names, colliding)).Append('\n');
        if (record.Consulted.Count > 0)
        {
            text.Append("consulted: ").Append(Participants(record.Consulted, names, colliding)).Append('\n');
        }

        text.Append(RequestKey).Append(": ").Append(SingleLine(record.Id)).Append('\n');
        if (record.Round >= 2)
        {
            text.Append(RoundKey).Append(": ").Append(record.Round.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        if (supersededFile is not null)
        {
            text.Append(SupersedesKey).Append(": ").Append(supersededFile).Append('\n');
        }

        text.Append("---\n\n");
        text.Append("# ").Append(SingleLine(record.Question)).Append("\n\n");
        if (supersededFile is not null)
        {
            text.Append(LinkLine("Supersedes", supersededNumber!.Value, supersededFile)).Append("\n\n");
        }

        text.Append("## Context and Problem Statement\n\n");
        string context = MultiLine(record.Context).Trim('\n');
        text.Append(context.Length == 0 ? "No context was given." : context).Append("\n\n");

        text.Append("## Considered Options\n\n");
        foreach (DecisionOption option in record.Options)
        {
            text.Append("* ").Append(SingleLine(option.Title));
            if (string.Equals(option.Id, record.Recommendation, StringComparison.Ordinal))
            {
                text.Append(" (recommended)");
            }

            text.Append('\n');
        }

        text.Append('\n');
        text.Append("## Decision Outcome\n\n");
        text.Append("Chosen option: \"").Append(SingleLine(record.DecidedOption.Title)).Append("\"\n\n");
        text.Append("Rule: ").Append(RuleText(record.Rule)).Append(".\n\n");
        foreach (Verdict verdict in record.Verdicts)
        {
            DecisionOption? chosen = record.Options.FirstOrDefault(
                option => string.Equals(option.Id, verdict.OptionId, StringComparison.Ordinal));
            text.Append("* ").Append(SingleLine(verdict.Decider.Value)).Append(": \"")
                .Append(SingleLine(chosen?.Title ?? verdict.OptionId)).Append('"');
            string reason = SingleLine(verdict.Reason ?? "").Trim();
            if (reason.Length > 0)
            {
                text.Append(", because ").Append(reason);
            }

            text.Append('\n');
        }

        text.Append('\n');
        text.Append("## Pros and Cons of the Options\n");
        foreach (DecisionOption option in record.Options)
        {
            text.Append("\n### ").Append(SingleLine(option.Title)).Append("\n\n");
            foreach (string pro in option.Pros)
            {
                text.Append("* Good, because ").Append(SingleLine(pro)).Append('\n');
            }

            foreach (string con in option.Cons)
            {
                text.Append("* Bad, because ").Append(SingleLine(con)).Append('\n');
            }

            if (option.Pros.Count == 0 && option.Cons.Count == 0)
            {
                text.Append("No pros or cons were given.\n");
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// Text for one line: CR, LF, CRLF and the Unicode line and paragraph separators become a space, other control
    /// characters and Unicode format characters are removed.
    /// </summary>
    public static string SingleLine(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        StringBuilder clean = new(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                continue;
            }

            if (c is '\r' or '\n' or '\u2028' or '\u2029')
            {
                clean.Append(' ');
            }
            else if (!Removed(c))
            {
                clean.Append(c);
            }
        }

        return clean.ToString();
    }

    /// <summary>
    /// Text over several lines: CRLF, CR and the Unicode separators become LF; other control characters and Unicode
    /// format characters are removed.
    /// </summary>
    public static string MultiLine(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        StringBuilder clean = new(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                continue;
            }

            if (c is '\r' or '\n' or '\u2028' or '\u2029')
            {
                clean.Append('\n');
            }
            else if (!Removed(c))
            {
                clean.Append(c);
            }
        }

        return clean.ToString();
    }

    /// <summary>
    /// The question lowercased; runs of anything but a-z and 0-9 become one '-', trimmed of '-', at most 50
    /// characters; "decision" when nothing is left.
    /// </summary>
    public static string Slug(string question)
    {
        ArgumentNullException.ThrowIfNull(question);
        string slug = NotSlugCharacters().Replace(question.ToLowerInvariant(), "-").Trim('-');
        if (slug.Length > MaxSlugLength)
        {
            slug = slug[..MaxSlugLength].TrimEnd('-');
        }

        return slug.Length == 0 ? "decision" : slug;
    }

    /// <summary>The file name <c>NNNN-slug.md</c>.</summary>
    public static string FileName(int number, string question)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(number);
        return number.ToString("D4", CultureInfo.InvariantCulture) + "-" + Slug(question) + ".md";
    }

    /// <summary>One more than the highest 4-digit prefix (<c>NNNN-</c>) among the file names; 1 when none.</summary>
    public static int NextNumber(IEnumerable<string> fileNames)
    {
        ArgumentNullException.ThrowIfNull(fileNames);
        int highest = 0;
        foreach (string name in fileNames)
        {
            int? number = NumberOf(name);
            if (number is { } found && found > highest)
            {
                highest = found;
            }
        }

        return highest + 1;
    }

    /// <summary>The 4-digit prefix of an ADR file name, or null when it has none.</summary>
    public static int? NumberOf(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        Match match = NumberedFile().Match(fileName);
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>True when the request id can be written into an ADR: 1 to 100 of A-Z, a-z, 0-9, '.', '_', ':'
    /// or '-'.</summary>
    public static bool IsUsableRequestId(string requestId)
    {
        ArgumentNullException.ThrowIfNull(requestId);
        return UsableRequestId().IsMatch(requestId);
    }

    /// <summary>True when the publication id (<see cref="DecisionRecord.PublicationId"/>) can be used: a usable
    /// request id (<see cref="IsUsableRequestId"/>), optionally followed by '@' and a round of 2 or more.</summary>
    public static bool IsUsablePublicationId(string publicationId)
    {
        ArgumentNullException.ThrowIfNull(publicationId);
        return UsablePublicationId().IsMatch(publicationId);
    }

    /// <summary>
    /// The <c>verdict-request</c> value in the front matter of an ADR's leading lines, or null when there is none.
    /// </summary>
    public static string? RequestIdOf(IEnumerable<string> lines)
    {
        return FrontMatterValue(lines, RequestKey);
    }

    /// <summary>The <c>verdict-round</c> of an ADR's leading lines: 1 when there is none, 0 when it is not a round
    /// (so it matches no record).</summary>
    public static int RoundOf(IEnumerable<string> lines)
    {
        string? value = FrontMatterValue(lines, RoundKey);
        if (value is null)
        {
            return 1;
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int round) && round >= 1
            ? round
            : 0;
    }

    /// <summary>The <c>supersedes</c> file name in the front matter of an ADR's leading lines, or null.</summary>
    public static string? SupersedesOf(IEnumerable<string> lines)
    {
        return FrontMatterValue(lines, SupersedesKey);
    }

    /// <summary>
    /// The superseded ADR <paramref name="text"/> with its front-matter <c>status:</c> line changed to
    /// <c>status: superseded by &lt;new file&gt;</c> and the line <c>Superseded by [ADR MMMM](&lt;new file&gt;).</c>
    /// (and a blank line) inserted after the blank line under its title; nothing else changes (line ends are kept).
    /// The same text when it is marked already; null when it has no front matter with a <c>status:</c> line or no
    /// <c># </c> title after it.
    /// </summary>
    public static string? MarkSuperseded(string text, string newFile)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(newFile);
        int? newNumber = NumberOf(newFile);
        if (newNumber is null || !IsPlainFileName(newFile))
        {
            throw new ArgumentException("The new file is not an ADR file name.", nameof(newFile));
        }

        List<string> lines = [.. text.Split('\n')];
        if (lines.Count == 0 || lines[0].TrimEnd('\r') != "---")
        {
            return null;
        }

        int end = -1;
        int status = -1;
        for (int i = 1; i < lines.Count; i++)
        {
            string line = lines[i].TrimEnd('\r');
            if (line == "---")
            {
                end = i;
                break;
            }

            if (status < 0 && line.StartsWith("status:", StringComparison.Ordinal))
            {
                status = i;
            }
        }

        int title = end < 0 ? -1 : lines.FindIndex(end + 1, line => line.StartsWith("# ", StringComparison.Ordinal));
        if (status < 0 || title < 0)
        {
            return null;
        }

        string statusLine = "status: superseded by " + newFile;
        string link = LinkLine("Superseded by", newNumber.Value, newFile);
        string eol = lines[status].EndsWith('\r') ? "\r" : "";
        lines[status] = statusLine + eol;
        if (!lines.Any(line => line.TrimEnd('\r') == link))
        {
            string titleEol = lines[title].EndsWith('\r') ? "\r" : "";
            lines.InsertRange(title + 1, [titleEol, link + titleEol]);
        }

        return string.Join('\n', lines);
    }

    private static string LinkLine(string verb, int number, string fileName)
    {
        return verb + " [ADR " + number.ToString("D4", CultureInfo.InvariantCulture) + "](" + fileName + ").";
    }

    /// <summary>True for a file name with no folder part (no '/', '\\' or '..').</summary>
    private static bool IsPlainFileName(string fileName)
    {
        return fileName.Length > 0
            && fileName.IndexOfAny(['/', '\\']) < 0
            && fileName != "."
            && fileName != ".."
            && !fileName.Any(char.IsControl);
    }

    /// <summary>The value of a key in the front matter of an ADR's leading lines, or null.</summary>
    private static string? FrontMatterValue(IEnumerable<string> lines, string key)
    {
        ArgumentNullException.ThrowIfNull(lines);
        bool first = true;
        foreach (string line in lines)
        {
            if (first)
            {
                if (line != "---")
                {
                    return null;
                }

                first = false;
                continue;
            }

            if (line == "---")
            {
                return null;
            }

            string prefix = key + ": ";
            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                return line[prefix.Length..].Trim();
            }
        }

        return null;
    }

    /// <summary>Control characters and Unicode format characters (bidi overrides, zero-width marks, BOM), which
    /// could make the shown text differ from the stored one.</summary>
    private static bool Removed(char c)
    {
        return char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format;
    }

    /// <summary>
    /// One participant as the front matter names it, unquoted: <c>&lt;name&gt; (&lt;short id&gt;)</c> when
    /// <paramref name="name"/> is non-blank after <see cref="SingleLine"/> and trimming, else the short id
    /// (<see cref="ShortId"/>).
    /// </summary>
    public static string Person(ParticipantId id, string? name)
    {
        return Person(id, name, false);
    }

    /// <summary>
    /// One participant as <see cref="Person(ParticipantId, string?)"/> writes it, but with the full
    /// <see cref="SingleLine"/> id in place of the short id when <paramref name="fullId"/> is true (for ids whose
    /// short ids collide).
    /// </summary>
    public static string Person(ParticipantId id, string? name, bool fullId)
    {
        ArgumentNullException.ThrowIfNull(id);
        string shown = fullId ? SingleLine(id.Value) : ShortId(id.Value);
        string cleanName = SingleLine(name ?? "").Trim();
        return cleanName.Length == 0 ? shown : cleanName + " (" + shown + ")";
    }

    /// <summary>The distinct participants (by value) whose <see cref="ShortId"/> equals the short id of a different
    /// participant among <paramref name="participants"/>.</summary>
    private static HashSet<ParticipantId> Colliding(IEnumerable<ParticipantId> participants)
    {
        Dictionary<string, List<ParticipantId>> byShortId = new(StringComparer.Ordinal);
        foreach (ParticipantId participant in participants.Distinct())
        {
            string shortId = ShortId(participant.Value);
            if (!byShortId.TryGetValue(shortId, out List<ParticipantId>? group))
            {
                group = [];
                byShortId[shortId] = group;
            }

            group.Add(participant);
        }

        return [.. byShortId.Values.Where(group => group.Count > 1).SelectMany(group => group)];
    }

    /// <summary>
    /// The <see cref="SingleLine"/> id in full when it has 9 or fewer Unicode scalar values, else its first 4 and
    /// last 4 scalar values joined by <c>..</c> (a surrogate pair is never split).
    /// </summary>
    public static string ShortId(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        string clean = SingleLine(id);
        Rune[] runes = [.. clean.EnumerateRunes()];
        if (runes.Length <= 9)
        {
            return clean;
        }

        StringBuilder text = new();
        foreach (Rune rune in runes[..4])
        {
            text.Append(rune.ToString());
        }

        text.Append("..");
        foreach (Rune rune in runes[^4..])
        {
            text.Append(rune.ToString());
        }

        return text.ToString();
    }

    /// <summary>A YAML flow list of double-quoted entries (only <c>\\</c> and <c>\"</c> escapes, so it is JSON
    /// too), one per participant in the given order; a participant in <paramref name="colliding"/> shows its full
    /// id.</summary>
    private static string Participants(
        IEnumerable<ParticipantId> participants,
        Func<ParticipantId, string?>? names,
        HashSet<ParticipantId> colliding)
    {
        IEnumerable<string> entries = participants.Select(
            participant => Quoted(Person(
                participant, names?.Invoke(participant), colliding.Contains(participant))));
        return "[" + string.Join(", ", entries) + "]";
    }

    private static string Quoted(string text)
    {
        return "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    /// <summary>The rule as the ADR and the Context decision text name it ("single owner", "consult, then
    /// owner").</summary>
    internal static string RuleText(DecisionRule rule)
    {
        return rule switch
        {
            DecisionRule.SingleOwner => "single owner",
            DecisionRule.AllAgree => "all agree",
            DecisionRule.Majority => "majority",
            DecisionRule.ConsultThenOwner => "consult, then owner",
            _ => "unknown",
        };
    }

    [GeneratedRegex("[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NotSlugCharacters();

    [GeneratedRegex(@"^([0-9]{4})-.*\.md\z", RegexOptions.CultureInvariant)]
    private static partial Regex NumberedFile();

    [GeneratedRegex(@"\A[A-Za-z0-9._:-]{1,100}\z", RegexOptions.CultureInvariant)]
    private static partial Regex UsableRequestId();

    [GeneratedRegex(@"\A[A-Za-z0-9._:-]{1,100}(@[1-9][0-9]{0,9})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex UsablePublicationId();
}

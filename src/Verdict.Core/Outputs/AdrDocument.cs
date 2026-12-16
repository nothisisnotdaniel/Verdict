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

    private const int MaxSlugLength = 50;

    /// <summary>The ADR text for the record with the given number.</summary>
    public static string Render(DecisionRecord record, int number)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(number);
        StringBuilder text = new();
        text.Append("---\n");
        text.Append("status: accepted\n");
        text.Append("date: ").Append(record.DecidedAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .Append('\n');
        text.Append("deciders: ").Append(Participants(record.Deciders)).Append('\n');
        if (record.Consulted.Count > 0)
        {
            text.Append("consulted: ").Append(Participants(record.Consulted)).Append('\n');
        }

        text.Append(RequestKey).Append(": ").Append(SingleLine(record.Id)).Append('\n');
        text.Append("---\n\n");
        text.Append("# ").Append(SingleLine(record.Question)).Append("\n\n");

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

    /// <summary>
    /// The <c>verdict-request</c> value in the front matter of an ADR's leading lines, or null when there is none.
    /// </summary>
    public static string? RequestIdOf(IEnumerable<string> lines)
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

            string prefix = RequestKey + ": ";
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

    private static string Participants(IEnumerable<ParticipantId> participants)
    {
        return string.Join(", ", participants.Select(participant => SingleLine(participant.Value)));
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
}

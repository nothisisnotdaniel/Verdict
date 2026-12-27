using System.Globalization;
using System.Text;

namespace Verdict.Core.Outputs;

/// <summary>
/// The <c>!d</c> paragraph Context inserts for a decision (pure; Context's import calls it). One paragraph with LF
/// line ends and no blank line. Every peer field goes through <see cref="AdrDocument.SingleLine"/>, so peer text
/// never starts a line and the only line that starts with <c>!d</c> is the first. Layout: docs/outputs.md.
/// </summary>
public static class ContextDecisionText
{
    public static string Render(DecisionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        string chosen = Clean(record.DecidedOption.Title);
        StringBuilder text = new();
        text.Append("!d ").Append(Clean(record.Question)).Append(": ").Append(chosen).Append('\n');
        text.Append("Chosen: \"").Append(chosen).Append("\" (rule: ").Append(AdrDocument.RuleText(record.Rule))
            .Append(").\n");
        foreach (Verdict verdict in record.Verdicts)
        {
            DecisionOption? option = record.Options.FirstOrDefault(
                candidate => string.Equals(candidate.Id, verdict.OptionId, StringComparison.Ordinal));
            text.Append("- ").Append(Clean(verdict.Decider.Value)).Append(": \"")
                .Append(Clean(option?.Title ?? verdict.OptionId)).Append('"');
            string reason = Clean(verdict.Reason ?? "");
            if (reason.Length > 0)
            {
                text.Append(", because ").Append(reason);
            }

            text.Append('\n');
        }

        text.Append("Verdict request ").Append(Clean(record.Id));
        if (record.Round >= 2)
        {
            text.Append(" (round ").Append(record.Round.ToString(CultureInfo.InvariantCulture)).Append(')');
        }

        text.Append(", decided ")
            .Append(record.DecidedAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(".\n");
        if (record.Supersedes is { } old)
        {
            text.Append("Supersedes verdict request ").Append(Clean(old.RequestId)).Append(" (round ")
                .Append(old.Round.ToString(CultureInfo.InvariantCulture)).Append(").\n");
        }

        return text.ToString();
    }

    private static string Clean(string text)
    {
        return AdrDocument.SingleLine(text).Trim();
    }
}

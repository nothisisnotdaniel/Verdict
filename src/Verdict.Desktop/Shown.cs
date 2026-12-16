using System.Globalization;
using Verdict.Core;

namespace Verdict.Desktop;

/// <summary>Fixed labels and local times the pages show.</summary>
internal static class Shown
{
    public static string Time(DateTimeOffset at, TimeProvider time)
    {
        return TimeZoneInfo.ConvertTime(at, time.LocalTimeZone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    public static string Status(RequestStatus status)
    {
        return status switch
        {
            RequestStatus.Draft => "Draft",
            RequestStatus.Open => "Open",
            RequestStatus.Decided => "Decided",
            RequestStatus.Undecided => "Undecided",
            _ => "Withdrawn",
        };
    }

    /// <summary>The status a list or page shows: "Decided: &lt;option&gt;" once decided, "Escalated" for an open
    /// escalated request, otherwise the status.</summary>
    public static string Status(RequestView view)
    {
        if (view.DecidedTitle is { } title)
        {
            return "Decided: " + SafeText.OneLine(title);
        }

        return view.Escalated && view.Status == RequestStatus.Open ? "Escalated" : Status(view.Status);
    }

    /// <summary>The pill of an Inbox row (docs/desktop.md, "Look"): Decided, Undecided, Escalated, Reminder (the
    /// reminder note came), Open (this instance decides and has sent no verdict), else Waiting.</summary>
    public static Pill InboxPill(RequestView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (view.Status != RequestStatus.Open)
        {
            return Closed(view);
        }

        if (view.Escalated)
        {
            return new Pill(PillKind.Escalated, "Escalated");
        }

        if (view.ReminderDue)
        {
            return new Pill(PillKind.Reminder, "Reminder");
        }

        return view.IsDecider && view.OwnVerdictId is null
            ? new Pill(PillKind.Open, "Open")
            : new Pill(PillKind.Waiting, "Waiting");
    }

    /// <summary>The pill of a Sent row and of the Request page: Decided, Undecided, Escalated, else Open.</summary>
    public static Pill SentPill(RequestView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (view.Status != RequestStatus.Open)
        {
            return Closed(view);
        }

        return view.Escalated ? new Pill(PillKind.Escalated, "Escalated") : new Pill(PillKind.Open, "Open");
    }

    /// <summary>The CSS class of a pill: <c>status-pill status-&lt;kind&gt;</c>.</summary>
    public static string PillClass(PillKind kind)
    {
        return "status-pill status-" + kind.ToString().ToLowerInvariant();
    }

    /// <summary>One line on what a rule means (docs/model.md, "Decision rules").</summary>
    public static string RuleExplanation(DecisionRule rule)
    {
        return rule switch
        {
            DecisionRule.SingleOwner => "The one decider decides at once with their verdict.",
            DecisionRule.AllAgree => "Decided once every decider has chosen the same option.",
            DecisionRule.Majority => "Decided once one option has the verdicts of more than half of all deciders.",
            _ => "The one decider decides once every consulted person has commented or the deadline has passed.",
        };
    }

    /// <summary>"N of M deciders answered".</summary>
    public static string Answered(int answered, int deciders)
    {
        return answered.ToString(CultureInfo.InvariantCulture) + " of "
            + deciders.ToString(CultureInfo.InvariantCulture) + " deciders answered";
    }

    /// <summary>"N of M deciders answered" for a request.</summary>
    public static string Answered(RequestView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        List<ParticipantView> deciders = view.Participants.Where(person => person.Role == "Decider").ToList();
        return Answered(deciders.Count(person => person.HasAnswered), deciders.Count);
    }

    /// <summary>"1 comment", "N comments".</summary>
    public static string Comments(int count)
    {
        return count == 1 ? "1 comment" : count.ToString(CultureInfo.InvariantCulture) + " comments";
    }

    /// <summary>The first letter of a name (cleaned, upper case), or "?" for a blank one.</summary>
    public static string Initial(string? name)
    {
        string clean = SafeText.OneLine(name).Trim();
        if (clean.Length == 0)
        {
            return "?";
        }

        int length = char.IsSurrogatePair(clean, 0) ? 2 : 1;
        return clean[..length].ToUpperInvariant();
    }

    private static Pill Closed(RequestView view)
    {
        return view.Status switch
        {
            RequestStatus.Decided => new Pill(PillKind.Decided, Status(view)),
            RequestStatus.Undecided => new Pill(PillKind.Undecided, "Undecided"),
            _ => new Pill(PillKind.Undecided, Status(view.Status)),
        };
    }

    public static string Rule(DecisionRule rule)
    {
        return rule switch
        {
            DecisionRule.SingleOwner => "Single owner",
            DecisionRule.AllAgree => "All agree",
            DecisionRule.Majority => "Majority",
            _ => "Consult, then owner",
        };
    }

    public static string Delivery(DeliveryState state)
    {
        return state switch
        {
            DeliveryState.NotYetDelivered => "not yet delivered",
            DeliveryState.Delivered => "delivered",
            DeliveryState.Failed => "failed",
            _ => "",
        };
    }

    /// <summary>Parses a <c>datetime-local</c> value as local time of <paramref name="time"/>; null when blank or not
    /// a time.</summary>
    public static DateTimeOffset? LocalInput(string text, TimeProvider time)
    {
        if (!DateTime.TryParseExact(text, ["yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateTime local))
        {
            return null;
        }

        TimeZoneInfo zone = time.LocalTimeZone;
        if (zone.IsInvalidTime(local))
        {
            return null;
        }

        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }
}

/// <summary>What a status pill says; its colour comes from <see cref="Shown.PillClass"/> and the pill always
/// carries its text (never colour alone). Public because it is a component parameter.</summary>
public enum PillKind
{
    Open,
    Waiting,
    Decided,
    Undecided,
    Escalated,
    Reminder,
}

/// <summary>A status pill: its kind and text (the text may hold a cleaned option title). Public because it is a
/// component parameter.</summary>
public sealed class Pill
{
    public Pill(PillKind kind, string text)
    {
        Kind = kind;
        Text = text;
    }

    public PillKind Kind { get; }

    public string Text { get; }
}

/// <summary>The pages of the window; <see cref="Request"/> is the one request opened from a list. Public because it
/// is a component parameter.</summary>
public enum NavPage
{
    Inbox,
    Sent,
    Drafts,
    Propose,
    Request,
    Peers,
    Settings,
}

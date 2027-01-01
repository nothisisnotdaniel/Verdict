using System.Globalization;
using Verdict.Core;

namespace Verdict.Desktop;

/// <summary>Fixed labels the pages show, in the language of the <see cref="Texts"/> passed in (docs/desktop.md,
/// "Language"); dates come from <see cref="Texts.Date"/>.</summary>
internal static class Shown
{
    public static string Status(RequestStatus status, Texts texts)
    {
        return texts.Get(status switch
        {
            RequestStatus.Draft => "StatusDraft",
            RequestStatus.Open => "StatusOpen",
            RequestStatus.Decided => "StatusDecided",
            RequestStatus.Undecided => "StatusUndecided",
            _ => "StatusWithdrawn",
        });
    }

    /// <summary>The status a list or page shows: "Decided: &lt;option&gt;" once decided, "Escalated" for an open
    /// escalated request, otherwise the status.</summary>
    public static string Status(RequestView view, Texts texts)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (view.DecidedTitle is { } title)
        {
            return texts.Format("StatusDecidedOption", SafeText.OneLine(title));
        }

        return view.Escalated && view.Status == RequestStatus.Open
            ? texts.Get("StatusEscalated")
            : Status(view.Status, texts);
    }

    /// <summary>The pill of an Inbox row (docs/desktop.md, "Look"): Decided, Undecided, Ended, Escalated, Reminder
    /// (the reminder note came), Open (this instance decides and has sent no verdict), else Waiting.</summary>
    public static Pill InboxPill(RequestView view, Texts texts)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (view.Status != RequestStatus.Open)
        {
            return Closed(view, texts);
        }

        if (view.Ended)
        {
            return new Pill(PillKind.Undecided, texts.Get("StatusEnded"));
        }

        if (view.Escalated)
        {
            return new Pill(PillKind.Escalated, texts.Get("StatusEscalated"));
        }

        if (view.ReminderDue)
        {
            return new Pill(PillKind.Reminder, texts.Get("StatusReminder"));
        }

        return view.IsDecider && view.OwnVerdictId is null
            ? new Pill(PillKind.Open, texts.Get("StatusOpen"))
            : new Pill(PillKind.Waiting, texts.Get("Waiting"));
    }

    /// <summary>The pill of a Sent row and of the Request page: Decided, Undecided, Ended, Escalated, else
    /// Open.</summary>
    public static Pill SentPill(RequestView view, Texts texts)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (view.Status != RequestStatus.Open)
        {
            return Closed(view, texts);
        }

        if (view.Ended)
        {
            return new Pill(PillKind.Undecided, texts.Get("StatusEnded"));
        }

        return view.Escalated
            ? new Pill(PillKind.Escalated, texts.Get("StatusEscalated"))
            : new Pill(PillKind.Open, texts.Get("StatusOpen"));
    }

    /// <summary>The CSS class of a pill: <c>status-pill status-&lt;kind&gt;</c>.</summary>
    public static string PillClass(PillKind kind)
    {
        return "status-pill status-" + kind.ToString().ToLowerInvariant();
    }

    /// <summary>One line on what a rule means (docs/model.md, "Decision rules"), in English.</summary>
    public static string RuleExplanation(DecisionRule rule)
    {
        return RuleExplanation(rule, Texts.English);
    }

    /// <summary>One line on what a rule means (docs/model.md, "Decision rules").</summary>
    public static string RuleExplanation(DecisionRule rule, Texts texts)
    {
        return texts.Get(rule switch
        {
            DecisionRule.SingleOwner => "RuleExplainSingleOwner",
            DecisionRule.AllAgree => "RuleExplainAllAgree",
            DecisionRule.Majority => "RuleExplainMajority",
            _ => "RuleExplainConsultThenOwner",
        });
    }

    /// <summary>"N of M deciders answered", in English.</summary>
    public static string Answered(int answered, int deciders)
    {
        return Answered(answered, deciders, Texts.English);
    }

    /// <summary>"N of M deciders answered" (German: singular or plural verb by N).</summary>
    public static string Answered(int answered, int deciders, Texts texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        return texts.Format(
            answered == 1 ? "AnsweredOne" : "AnsweredMany", texts.Number(answered), texts.Number(deciders));
    }

    /// <summary>"N of M deciders answered" for a request.</summary>
    public static string Answered(RequestView view, Texts texts)
    {
        ArgumentNullException.ThrowIfNull(view);
        List<ParticipantView> deciders = view.Participants.Where(person => person.Role == "Decider").ToList();
        return Answered(deciders.Count(person => person.HasAnswered), deciders.Count, texts);
    }

    /// <summary>"1 comment", "N comments", in English.</summary>
    public static string Comments(int count)
    {
        return Comments(count, Texts.English);
    }

    /// <summary>"1 comment", "N comments".</summary>
    public static string Comments(int count, Texts texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        return texts.Count(count, "CommentsOne", "CommentsMany");
    }

    /// <summary>A participant's name, cleaned, with " (me)" for this instance.</summary>
    public static string PersonName(ParticipantView person, Texts texts)
    {
        ArgumentNullException.ThrowIfNull(person);
        ArgumentNullException.ThrowIfNull(texts);
        string name = SafeText.OneLine(person.Name);
        return person.IsMe ? texts.Format("NameMe", name) : name;
    }

    /// <summary>"Decider" or "Consulted" for a participant's role (<see cref="ParticipantView.Role"/>).</summary>
    public static string Role(string role, Texts texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        return texts.Get(role == "Decider" ? "RoleDecider" : "RoleConsulted");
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

    private static Pill Closed(RequestView view, Texts texts)
    {
        return view.Status switch
        {
            RequestStatus.Decided => new Pill(PillKind.Decided, Status(view, texts)),
            RequestStatus.Undecided => new Pill(PillKind.Undecided, texts.Get("StatusUndecided")),
            _ => new Pill(PillKind.Undecided, Status(view.Status, texts)),
        };
    }

    public static string Rule(DecisionRule rule, Texts texts)
    {
        return texts.Get(rule switch
        {
            DecisionRule.SingleOwner => "RuleSingleOwner",
            DecisionRule.AllAgree => "RuleAllAgree",
            DecisionRule.Majority => "RuleMajority",
            _ => "RuleConsultThenOwner",
        });
    }

    public static string Delivery(DeliveryState state, Texts texts)
    {
        return state switch
        {
            DeliveryState.NotYetDelivered => texts.Get("DeliveryNotYet"),
            DeliveryState.Delivered => texts.Get("DeliveryDelivered"),
            DeliveryState.Failed => texts.Get("DeliveryFailed"),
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

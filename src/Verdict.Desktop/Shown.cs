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

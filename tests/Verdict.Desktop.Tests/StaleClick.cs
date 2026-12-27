using System.Diagnostics;
using AngleSharp.Dom;
using Bunit;
using Bunit.Rendering;
using Microsoft.AspNetCore.Components;

namespace Verdict.Desktop.Tests;

/// <summary>Job 983: the one find-then-act of the page tests. It finds the element and acts on it in one step on the
/// renderer's dispatcher, so no render replaces the element in between; a stale event handler (directly, as an
/// inner exception or inside an <see cref="AggregateException"/>) finds the element again until
/// <see cref="Wait.Limit"/>, and any other exception, or a stale handler after the limit, is thrown unchanged.
/// </summary>
internal static class StaleClick
{
    /// <summary>Waits (bounded by <see cref="Wait.Limit"/>) until <paramref name="find"/> returns an element, then
    /// runs <paramref name="find"/> and <paramref name="act"/> inside one <c>cut.InvokeAsync</c>.</summary>
    public static void Act(IRenderedComponent<IComponent> cut, Func<IElement?> find, Action<IElement> act)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                cut.WaitForAssertion(() => Assert.NotNull(find()), Wait.Limit);
                cut.InvokeAsync(() => act(find()!)).GetAwaiter().GetResult();
                return;
            }
            catch (Exception exception) when (IsStaleHandler(exception) && watch.Elapsed < Wait.Limit)
            {
            }
        }
    }

    /// <summary><see cref="Act"/> with a click.</summary>
    public static void Click(IRenderedComponent<IComponent> cut, Func<IElement?> find)
    {
        Act(cut, find, element => element.Click());
    }

    /// <summary><see cref="Act"/> with a change to <paramref name="value"/>.</summary>
    public static void Change(IRenderedComponent<IComponent> cut, Func<IElement?> find, string value)
    {
        Act(cut, find, element => element.Change(value));
    }

    private static bool IsStaleHandler(Exception? exception)
    {
        for (Exception? current = exception; current != null; current = current.InnerException)
        {
            if (current is UnknownEventHandlerIdException)
            {
                return true;
            }

            if (current is AggregateException aggregate && aggregate.InnerExceptions.Any(IsStaleHandler))
            {
                return true;
            }
        }

        return false;
    }
}

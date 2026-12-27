using Bunit;
using Bunit.Rendering;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.RenderTree;

namespace Verdict.Desktop.Tests;

/// <summary>Job 983 AC-1, AC-6: the shared find-then-click helper on a one-button component. A stale event handler
/// (bare, inside an AggregateException or as an inner exception) finds the button again and clicks it; any other
/// exception is thrown once with no retry; a stale handler that never goes is thrown after Wait.Limit.</summary>
public sealed class StaleClickTests : IDisposable
{
    private readonly BunitContext context = new();

    public void Dispose()
    {
        context.Dispose();
    }

    public static TheoryData<string> StaleShapes => new() { "bare", "aggregate", "inner" };

    [Theory]
    [MemberData(nameof(StaleShapes))]
    public void StaleHandler_FindsAgainAndClicks(string shape)
    {
        IRenderedComponent<ClickTarget> cut = context.Render<ClickTarget>();
        int finds = 0;
        int acts = 0;

        StaleClick.Act(
            cut,
            () =>
            {
                finds++;
                return cut.Find("button.target");
            },
            element =>
            {
                acts++;
                if (acts == 1)
                {
                    throw Stale(shape);
                }

                element.Click();
            });

        Assert.Equal(2, acts);
        Assert.True(finds >= 4, "the button is found before and inside each try");
        Assert.Equal(1, cut.Instance.Clicks);
    }

    [Fact]
    public void Click_ClicksOnce()
    {
        IRenderedComponent<ClickTarget> cut = context.Render<ClickTarget>();

        StaleClick.Click(cut, () => cut.Find("button.target"));

        Assert.Equal(1, cut.Instance.Clicks);
    }

    [Fact]
    public void OtherException_ThrownOnce_NoRetry()
    {
        IRenderedComponent<ClickTarget> cut = context.Render<ClickTarget>();
        InvalidOperationException thrown = new("not stale");
        int acts = 0;

        InvalidOperationException seen = Assert.Throws<InvalidOperationException>(() => StaleClick.Act(
            cut,
            () => cut.Find("button.target"),
            element =>
            {
                acts++;
                throw thrown;
            }));

        Assert.Same(thrown, seen);
        Assert.Equal(1, acts);
        Assert.Equal(0, cut.Instance.Clicks);
    }

    [Fact]
    public void StaleAfterLimit_Thrown()
    {
        IRenderedComponent<ClickTarget> cut = context.Render<ClickTarget>();
        int acts = 0;

        Assert.Throws<UnknownEventHandlerIdException>(() => StaleClick.Act(
            cut,
            () => cut.Find("button.target"),
            element =>
            {
                acts++;
                throw Stale("bare");
            }));

        Assert.True(acts >= 1);
        Assert.Equal(0, cut.Instance.Clicks);
    }

    private static Exception Stale(string shape)
    {
        // The exception's message needs an EventFieldInfo; a test may build one (BL0006 warns against framework
        // render-tree types in app code).
#pragma warning disable BL0006
        EventFieldInfo field = new() { ComponentId = 0 };
#pragma warning restore BL0006
        UnknownEventHandlerIdException stale = new(7, field, new ArgumentException("no handler"));
        return shape switch
        {
            "aggregate" => new AggregateException(new InvalidOperationException("other"), stale),
            "inner" => new InvalidOperationException("wrapped", stale),
            _ => stale,
        };
    }
}

/// <summary>One button with an onclick handler that counts its clicks.</summary>
internal sealed class ClickTarget : ComponentBase
{
    public int Clicks { get; private set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "button");
        builder.AddAttribute(1, "class", "target");
        builder.AddAttribute(2, "onclick", EventCallback.Factory.Create(this, () => Clicks++));
        builder.CloseElement();
    }
}

using FsCheck.Xunit;
using MensaStudio.Core;
using Xunit;

namespace MensaStudio.Core.Tests.Unit;

public class PreloadSchedulerTests
{
    private static HashSet<int> Set(params int[] values) => new(values);

    [Fact]
    public void Empty_state_queues_the_whole_window_in_order()
    {
        var plan = PreloadScheduler.Plan(new[] { 5, 6, 7, 8, 4, 3 }, Set(), Set(), Set(), Set());

        Assert.Equal(new[] { 5, 6, 7, 8, 4, 3 }, plan.NewQueue);
        Assert.Empty(plan.ToTouch);
        Assert.Empty(plan.ToCancel);
    }

    [Fact]
    public void Held_positions_are_touched_not_queued()
    {
        var plan = PreloadScheduler.Plan(new[] { 5, 6, 7, 8, 4, 3 }, Set(4, 6, 20), Set(), Set(), Set());

        Assert.Equal(new[] { 5, 7, 8, 3 }, plan.NewQueue);
        Assert.Equal(new[] { 6, 4 }, plan.ToTouch);
    }

    [Fact]
    public void In_flight_and_failed_positions_are_skipped()
    {
        var plan = PreloadScheduler.Plan(new[] { 5, 6, 7, 8, 4, 3 }, Set(), Set(5), Set(), Set(7, 3));

        Assert.Equal(new[] { 6, 8, 4 }, plan.NewQueue);
        Assert.Empty(plan.ToTouch);
    }

    [Fact]
    public void Queued_positions_inside_the_window_stay_and_outside_are_cancelled()
    {
        var plan = PreloadScheduler.Plan(new[] { 6, 7, 8, 9, 5, 4 }, Set(), Set(), Set(9, 3, 7, 1), Set());

        Assert.Equal(new[] { 6, 7, 8, 9, 5, 4 }, plan.NewQueue);
        Assert.Equal(new[] { 1, 3 }, plan.ToCancel);
    }

    [Fact]
    public void In_flight_positions_outside_the_window_are_not_cancelled()
    {
        var plan = PreloadScheduler.Plan(new[] { 0, 1 }, Set(), Set(10), Set(), Set());

        Assert.Empty(plan.ToCancel);
    }

    [Fact]
    public void Empty_window_cancels_every_queued_position()
    {
        var plan = PreloadScheduler.Plan(Array.Empty<int>(), Set(1), Set(2), Set(3, 4), Set(5));

        Assert.Empty(plan.NewQueue);
        Assert.Empty(plan.ToTouch);
        Assert.Equal(new[] { 3, 4 }, plan.ToCancel);
    }

    // Property 7: Preload plan schedules, touches and cancels correctly (Req 5.1, 5.4, 5.8).
    [Property(MaxTest = 300)]
    public void Plan_schedules_touches_and_cancels_correctly(
        byte position, byte count, byte[] heldSeeds, byte[] inFlightSeeds, byte[] queuedSeeds, byte[] failedSeeds)
    {
        int n = count % 30;
        int p = n == 0 ? 0 : position % n;
        var window = PreloadWindow.Compute(p, n);

        // Positions range a little past the window so that state outside it is exercised too.
        HashSet<int> ToSet(byte[]? seeds) => (seeds ?? Array.Empty<byte>()).Select(b => b % 40).ToHashSet();
        var held = ToSet(heldSeeds);
        var inFlight = ToSet(inFlightSeeds);
        var queued = ToSet(queuedSeeds);
        var failed = ToSet(failedSeeds);

        var plan = PreloadScheduler.Plan(window, held, inFlight, queued, failed);

        var expectedQueue = window.Where(w => !held.Contains(w) && !inFlight.Contains(w) && !failed.Contains(w));
        var expectedTouch = window.Where(held.Contains);
        var expectedCancel = queued.Where(q => !window.Contains(q)).Order();

        Assert.Equal(expectedQueue, plan.NewQueue);
        Assert.Equal(expectedTouch, plan.ToTouch);
        Assert.Equal(expectedCancel, plan.ToCancel);
        Assert.DoesNotContain(plan.NewQueue, failed.Contains);
    }
}

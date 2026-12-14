namespace MensaStudio.Core;

/// <summary>
/// What the preload cache must do after the Current_Position changes (Req 5.1, 5.4, 5.8).
/// </summary>
/// <param name="NewQueue">Positions to decode, in window order; replaces the pending queue.</param>
/// <param name="ToTouch">Window positions already held in the cache; mark them most recently used.</param>
/// <param name="ToCancel">Previously queued positions that left the window, in ascending order.</param>
public sealed record PreloadPlan(IReadOnlyList<int> NewQueue, IReadOnlyList<int> ToTouch, IReadOnlyList<int> ToCancel);

/// <summary>
/// Pure planning step for photo preloading. In-flight decodes are never cancelled:
/// Req 5.4 covers only requests that have not started.
/// </summary>
public static class PreloadScheduler
{
    /// <summary>
    /// Given the new window and the current cache state, decides what to enqueue (in order), touch and cancel.
    /// </summary>
    /// <param name="window">Positions from <see cref="PreloadWindow.Compute"/>, in decode order.</param>
    /// <param name="held">Positions whose decoded image is in the cache.</param>
    /// <param name="inFlight">Positions currently being decoded.</param>
    /// <param name="queued">Positions in the pending queue before this plan.</param>
    /// <param name="failed">Positions whose decode failed; they are never retried (Req 5.8).</param>
    public static PreloadPlan Plan(IReadOnlyList<int> window,
                                   IReadOnlySet<int> held, IReadOnlySet<int> inFlight,
                                   IReadOnlySet<int> queued, IReadOnlySet<int> failed)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(inFlight);
        ArgumentNullException.ThrowIfNull(queued);
        ArgumentNullException.ThrowIfNull(failed);

        var seen = new HashSet<int>();
        var newQueue = new List<int>(window.Count);
        var toTouch = new List<int>();

        foreach (int position in window)
        {
            if (!seen.Add(position))
            {
                continue;
            }

            if (held.Contains(position))
            {
                toTouch.Add(position);
            }
            else if (!inFlight.Contains(position) && !failed.Contains(position))
            {
                newQueue.Add(position);
            }
        }

        var toCancel = queued.Where(position => !seen.Contains(position)).Order().ToList();

        return new PreloadPlan(newQueue, toTouch, toCancel);
    }
}

namespace MensaStudio.Core;

/// <summary>Result of <see cref="SessionCommands.AssignSlot"/>.</summary>
public enum AssignSlotOutcome
{
    /// <summary>The current photo now has the slot's folder and the position moved forward (Req 7.1, 7.2, 7.10).</summary>
    Assigned,

    /// <summary>The slot has no folder; nothing changed and the caller shows a notice (Req 7.4).</summary>
    UnmappedKey,

    /// <summary>The session has no photos; nothing changed (Req 6.9).</summary>
    NoPhoto,
}

/// <summary>
/// Folder and rating commands on the current photo. <c>MainViewModel</c> delegates to this class
/// so the command semantics stay in Core and can be tested without WPF.
/// </summary>
public static class SessionCommands
{
    /// <summary>
    /// Assigns the folder mapped to numpad <paramref name="slot"/> to the current photo, replacing any previous
    /// assignment, then moves to the next photo, staying on the last one (Req 7.1, 7.2, 7.7, 7.10).
    /// An unmapped slot changes nothing (Req 7.4).
    /// </summary>
    /// <param name="slot">Numpad key, 1 to 9.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is not between 1 and 9.</exception>
    public static AssignSlotOutcome AssignSlot(Session session, FolderMapping mapping, int slot)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(mapping);

        string? folder = mapping[slot];
        if (session.Count == 0)
        {
            return AssignSlotOutcome.NoPhoto;
        }

        if (folder is null)
        {
            return AssignSlotOutcome.UnmappedKey;
        }

        session.SetFolder(folder);
        session.MoveTo(Navigation.Next(session.CurrentIndex, session.Count));
        return AssignSlotOutcome.Assigned;
    }

    /// <summary>
    /// Removes the current photo's Folder_Assignment without moving (Req 7.3).
    /// Returns true if anything changed; false for an empty session or an unassigned photo.
    /// </summary>
    public static bool ClearFolder(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.ClearFolder();
    }

    /// <summary>
    /// Sets (1 to 5) or clears (<c>null</c>) the current photo's Rating without moving (Req 8.1–8.4).
    /// Returns true if anything changed; false for an empty session or an unchanged rating.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="rating"/> is not null and not 1 to 5.</exception>
    public static bool Rate(Session session, int? rating)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.SetRating(rating);
    }
}

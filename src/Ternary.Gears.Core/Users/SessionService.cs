using Ternary.Data;
using Ternary.Gears.Records;

namespace Ternary.Gears.Users;

/// <summary>
/// Signed-in Studio sessions (<see cref="GearsSession"/>): listing and ending them. The server's
/// ticket store creates and reads them.
/// </summary>
public sealed class SessionService(IDataSourceProvider<IGearsRecord, Key> db, TimeProvider clock)
{
    /// <summary>A user's sessions, newest first.</summary>
    public IReadOnlyList<GearsSession> List(Key userId)
        => [.. db.Find<GearsSession>(q => q.Where(s => s.UserId == userId).ToList()).OrderByDescending(s => s.Created)];

    /// <summary>A session by id, or <see langword="null"/>.</summary>
    public GearsSession? Find(Key id) => db.Find<GearsSession>(q => q.FirstOrDefault(s => s.Id == id));

    /// <summary>Ends one of a user's sessions.</summary>
    /// <exception cref="GearsException"><see cref="GearsError.NotFound"/>: no such session of the user's.</exception>
    public void End(Key userId, Key sessionId)
    {
        var session = Find(sessionId);
        if (session is null || session.UserId != userId)
            throw new GearsException(GearsError.NotFound, "No such session.");
        db.Delete(session);
    }

    /// <summary>Ends all of a user's sessions, except <paramref name="keep"/>.</summary>
    /// <returns>How many were ended.</returns>
    public int EndAll(Key userId, Key? keep = null)
    {
        var ended = List(userId).Where(s => s.Id != keep).ToList();
        if (ended.Count > 0)
            db.Delete<GearsSession>(ended);
        return ended.Count;
    }

    /// <summary>
    /// Ends the sessions an identity provider's logout names (AU5): those with its session id, or,
    /// when it sends none, all of its subject's sessions through it. With both, both must match.
    /// </summary>
    /// <returns>The sessions ended.</returns>
    public IReadOnlyList<GearsSession> EndForProvider(string providerId, string? sessionId, string? subject)
    {
        if (string.IsNullOrEmpty(sessionId) && string.IsNullOrEmpty(subject))
            return [];
        var ended = db.Find<GearsSession>(q => q.Where(s => s.Provider == providerId).ToList())
            .Where(s => (string.IsNullOrEmpty(sessionId) || s.ProviderSessionId == sessionId)
                && (string.IsNullOrEmpty(subject) || s.ProviderSubject == subject))
            .ToList();
        if (ended.Count > 0)
            db.Delete<GearsSession>(ended);
        return ended;
    }

    /// <summary>Deletes sessions past their absolute expiry, or idle longer than <paramref name="idle"/>.</summary>
    /// <returns>How many were deleted.</returns>
    public int Prune(TimeSpan idle)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var lastSeen = now - idle;
        var old = db.Find<GearsSession>(q => q.Where(s => s.AbsoluteExpiry < now || s.LastSeen < lastSeen).ToList()).ToList();
        if (old.Count > 0)
            db.Delete<GearsSession>(old);
        return old.Count;
    }
}

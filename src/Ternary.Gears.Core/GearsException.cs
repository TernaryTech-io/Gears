namespace Ternary.Gears;

/// <summary>What went wrong, so hosts can map it to a status code.</summary>
public enum GearsError
{
    /// <summary>The input is invalid.</summary>
    Validation,
    /// <summary>The thing doesn't exist, or the caller can't see it.</summary>
    NotFound,
    /// <summary>It conflicts with existing state (a duplicate, the last owner, ...).</summary>
    Conflict,
    /// <summary>The caller isn't allowed to do this.</summary>
    Forbidden,
    /// <summary>The caller isn't signed in, or the credentials are wrong.</summary>
    Unauthorized,
    /// <summary>The license's limits don't allow it.</summary>
    LicenseLimit,
    /// <summary>The license has expired or doesn't verify.</summary>
    LicenseExpired,
    /// <summary>Setup hasn't run yet.</summary>
    SetupRequired,
    /// <summary>The Ternary platform couldn't be reached or refused.</summary>
    Platform,
    /// <summary>Something it needs isn't running (a project's app).</summary>
    Unavailable,
    /// <summary>Too much is running already (a project's workflow queue is full): try again later.</summary>
    Busy,
    /// <summary>It was there and isn't any more (a Missing file: its storage no longer has it).</summary>
    Gone
}

/// <summary>An expected failure of a Gears operation, with a message safe to show users.</summary>
public sealed class GearsException(GearsError error, string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>What went wrong.</summary>
    public GearsError Error { get; } = error;
}

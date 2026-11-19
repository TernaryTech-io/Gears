namespace Ternary.Gears.Pipelines.Data;

/// <summary>
/// The environment's Vault, as nodes read it: a secret's value by its name (each environment has
/// its own). Node settings hold the names, never the values.
/// </summary>
public interface IGearsSecrets
{
    /// <summary>The secret's value; null when it has none.</summary>
    /// <exception cref="GearsException">The Vault has no secret by that name.</exception>
    string? Reveal(string name);
}

/// <summary>How a run is going: whether it's an Execute step, which writes and sends nothing that can't be taken back.</summary>
public sealed class NodeRunOptions
{
    /// <summary>An Execute step: nothing is written, and only requests that change nothing (GET, HEAD) are sent.</summary>
    public bool DryRun { get; init; }
}

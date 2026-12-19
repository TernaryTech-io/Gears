namespace Ternary.Gears.Server.Auth;

/// <summary>Sign-in settings, section <c>Gears:SignIn</c>.</summary>
public sealed class SignInOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Gears:SignIn";

    /// <summary>A session ends after this long without a request.</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromHours(8);

    /// <summary>A session ends this long after signing in, however active.</summary>
    public TimeSpan AbsoluteTimeout { get; set; } = TimeSpan.FromDays(7);

    /// <summary>Failed password sign-ins in a row, for one email from one address, before it's locked out.</summary>
    public int MaxFailures { get; set; } = 10;

    /// <summary>How long a lockout lasts (and how long failures are remembered).</summary>
    public TimeSpan Lockout { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Requests a minute to the sign-in, setup and recovery endpoints, from one address.</summary>
    public int RequestsPerMinute { get; set; } = 30;

    /// <summary>
    /// Accept identity providers at <c>http://</c> addresses. Only for trying a provider on one
    /// machine and for tests: a token fetched over HTTP can be changed on the way. Always on in
    /// the Development environment.
    /// </summary>
    public bool AllowHttpIdentityProviders { get; set; }

    /// <summary>
    /// Microsoft Graph's address, where Entra users' groups are read when Entra leaves them out of
    /// the token (AU7). Changed only by tests.
    /// </summary>
    public string GraphUrl { get; set; } = "https://graph.microsoft.com";

    /// <summary>How long the code <c>gears login</c> gets in the browser stays good (AU8).</summary>
    public TimeSpan CliCodeLifetime { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How long a device code from <c>gears login --device</c> waits for approval (AU8).</summary>
    public TimeSpan CliDeviceLifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How often the CLI may ask whether a device code was approved (AU8).</summary>
    public TimeSpan CliPollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long the right password waits for the second factor's code (AU10).</summary>
    public TimeSpan SecondFactorLifetime { get; set; } = TimeSpan.FromMinutes(5);
}

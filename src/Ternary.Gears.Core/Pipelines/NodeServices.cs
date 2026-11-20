using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ternary.Gears.Pipelines;

/// <summary>
/// Registers the services a node package's node types take in their constructors. The Worker
/// finds each public class implementing it in a node package, creates it, and calls
/// <see cref="Register"/> before it runs anything.
/// </summary>
public interface IGearsNodeServices
{
    /// <param name="services">The Worker's services.</param>
    /// <param name="configuration">The Worker's configuration in the environment.</param>
    void Register(IServiceCollection services, IConfiguration configuration);
}

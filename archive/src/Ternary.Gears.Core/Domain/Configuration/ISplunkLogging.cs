using Microsoft.Extensions.Logging;

namespace Ternary.Gears.Configuration;

public interface ISplunkLogging
{
    string SplunkUrl { get; set; }
    string SplunkToken { get; set; }
    LogLevel MinimumLevel { get; set; }
}

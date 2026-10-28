using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Ternary.Gears.Configuration;
public class FileLogging : IFileLogging
{
    [ConfigurationKeyName("LogPath")]
    public string LogPath { get; set; }
    [ConfigurationKeyName("LogLevel")]
    [JsonConverter(typeof(JsonStringEnumConverter<LogLevel>))]
    [DefaultValue(LogLevel.Information)]
    public LogLevel LogLevel { get; set; } = LogLevel.Information;
}

public interface IFileLogging
{
    string LogPath { get; set; }
    LogLevel LogLevel { get; set; }
}

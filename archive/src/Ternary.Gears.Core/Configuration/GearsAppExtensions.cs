using Ternary.Cmd;
using Ternary.Gears.CommandLine;

namespace Ternary.Gears.Worker;

internal static class GearsAppExtensions
{
    internal static GearsApp RegisterCancelEvents(this GearsApp _this)
    {
        Console.CancelKeyPress += _this.ConsoleCancelHandeler;
        AppDomain.CurrentDomain.ProcessExit += _this.ProcessExitHandler;
        return _this;
    }   

    internal static CmdApp RegisterGearsCommands(this CmdApp _this, IReadOnlyList<CommandSet> commands)
    {
        _this.AddSubCommand("database", (c) =>
        {
            c.AddCommands<DatabaseCommands>();
        });
        //foreach (var c in commands)
        //{
        //    if (c.GetType() == typeof(CommandSet<>))
        //        _this.AddCommand(c.Name, c.CommandBody)
        //        .WithDescription(c.Description ?? string.Empty);
        //    else
        //        _this.AddCommand(c.Name, c.CommandBody)
        //            .WithDescription(c.Description ?? string.Empty);
        //}
        return _this;
    }
    
}


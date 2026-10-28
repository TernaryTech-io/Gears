using System.Text;
using Ternary.Cmd;
using Ternary.Gears.Cli;

// UTF-8 before anything is written, so tables and symbols survive pipes and redirects too.
Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
CmdApp.Run(args, [typeof(GearsCommands)]);

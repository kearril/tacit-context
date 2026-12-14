using System.Text;
using TacitContext.Cli;
using TacitContext.Core;

// The only place the process's streams and environment are read; everything else gets them through CommandLine.
// UTF-8 output whatever the platform's code page so non-English CLI output is not garbled.
Console.OutputEncoding = Encoding.UTF8;
var console = new CliConsole(
    Console.Out,
    Console.Error,
    OutColor: TerminalStyle.AllowsColor(!Console.IsOutputRedirected),
    ErrorColor: TerminalStyle.AllowsColor(!Console.IsErrorRedirected),
    Width: TerminalStyle.TerminalWidth());
return await CommandLine.RunAsync(args, TacitOptions.FromEnvironment(), console);

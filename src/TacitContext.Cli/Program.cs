using System.Text;
using TacitContext.Cli;
using TacitContext.Core;

// The only place the process's streams and environment are read; everything else gets them through CommandLine.
// Probe the terminal's original encoding before switching stdout to UTF-8 so non-UTF-8 consoles fall back to ASCII.
var unicode = TerminalStyle.SupportsUnicode();
Console.OutputEncoding = Encoding.UTF8;
var outInteractive = TerminalStyle.IsInteractive(!Console.IsOutputRedirected);
var errorInteractive = TerminalStyle.IsInteractive(!Console.IsErrorRedirected);
var console = new CliConsole(
    Console.Out,
    Console.Error,
    OutColor: TerminalStyle.AllowsColor(outInteractive),
    ErrorColor: TerminalStyle.AllowsColor(errorInteractive),
    Width: TerminalStyle.TerminalWidth(),
    OutInteractive: outInteractive,
    ErrorInteractive: errorInteractive,
    Unicode: unicode);
return await CommandLine.RunAsync(args, TacitOptions.FromEnvironment(), console);

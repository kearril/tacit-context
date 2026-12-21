using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Extensions.Logging;
using TacitContext.Core.Logging;

namespace TacitContext.Cli;

internal sealed class ServeLog : IDisposable
{
    private readonly Serilog.Core.Logger _logger;

    public ServeLog(string tacitHome)
    {
        _logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                ServiceLogFiles.RollingPathOf(tacitHome),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: ServiceLogFiles.RetainedDays,
                // Shared, so a second serve that fails on the port can still write its own line.
                shared: true,
                outputTemplate: ServiceLogFiles.OutputTemplate)
            .CreateLogger();
        Factory = new SerilogLoggerFactory(_logger);
        Provider = new SerilogLoggerProvider(_logger);
        Output = Factory.CreateLogger("TacitContext.Serve");
    }

    public ILoggerFactory Factory { get; }

    public ILoggerProvider Provider { get; }

    public Microsoft.Extensions.Logging.ILogger Output { get; }

    public void Dispose()
    {
        Factory.Dispose();
        Provider.Dispose();
        _logger.Dispose();
    }
}

using System.Globalization;

namespace TacitContext.Cli;

/// <summary>
/// Ephemeral stderr progress spinner for slow CLI commands. Only draws on an interactive terminal after a short
/// debounce delay, shows elapsed time after 1s, and erases its line cleanly before the command prints its output.
/// </summary>
internal sealed class TerminalSpinner : IAsyncDisposable
{
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromMilliseconds(120);
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan ElapsedThreshold = TimeSpan.FromSeconds(1);

    private static readonly string[] UnicodeFrames = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];
    private static readonly string[] AsciiFrames = ["|", "/", "-", "\\"];

    private readonly TextWriter _error;
    private readonly TerminalStyle _style;
    private readonly string _label;
    private readonly TimeSpan _initialDelay;
    private readonly TimeSpan _frameInterval;
    private readonly TimeProvider _time;
    private readonly DateTimeOffset _started;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private bool _drew;
    private bool _disposed;

    private TerminalSpinner(
        TextWriter error,
        TerminalStyle style,
        string label,
        TimeSpan initialDelay,
        TimeSpan frameInterval,
        TimeProvider time)
    {
        _error = error;
        _style = style;
        _label = label;
        _initialDelay = initialDelay;
        _frameInterval = frameInterval;
        _time = time;
        _started = time.GetUtcNow();
        _loop = RunAsync(_stop.Token);
    }

    public static TerminalSpinner? Start(
        CliConsole console,
        string label,
        bool enabled,
        TimeSpan? initialDelay = null,
        TimeSpan? frameInterval = null,
        TimeProvider? time = null)
    {
        if (!enabled || !console.IsErrorInteractive)
            return null;

        return new TerminalSpinner(
            console.Error,
            console.ErrorStyle,
            label,
            initialDelay ?? DefaultDelay,
            frameInterval ?? DefaultInterval,
            time ?? TimeProvider.System);
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var frames = _style.Unicode ? UnicodeFrames : AsciiFrames;
        var frame = 0;
        try
        {
            if (_initialDelay > TimeSpan.Zero)
                await Task.Delay(_initialDelay, _time, cancellationToken);

            while (!cancellationToken.IsCancellationRequested)
            {
                var elapsed = _time.GetUtcNow() - _started;
                var glyph = _style.Accent(frames[frame++ % frames.Length]);
                var suffix = elapsed >= ElapsedThreshold
                    ? " " + _style.Dim(string.Create(CultureInfo.InvariantCulture, $"{elapsed.TotalSeconds:F1}s"))
                    : "";
                var line = $"\r\x1b[2K{glyph} {_label}{suffix}";
                _error.Write(line);
                _error.Flush();
                _drew = true;

                await Task.Delay(_frameInterval, _time, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;

        await _stop.CancelAsync();
        try
        {
            await _loop;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (_drew)
            {
                try
                {
                    _error.Write("\r\x1b[2K");
                    _error.Flush();
                }
                catch (IOException)
                {
                }
            }
            _stop.Dispose();
        }
    }
}

using TacitContext.Core.Configuration;
using TacitContext.Core.Documents;
using TacitContext.Core.Injection;
using TacitContext.Core.Logging;
using TacitContext.Core.Settings;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Service;

internal sealed partial class TacitService
{
    public TacitStatus Status()
    {
        var restart = _restart;
        var pagesDir = Path.Combine(_settings.ContextPath, "pages");
        var pages = Directory.Exists(pagesDir)
            ? Directory.EnumerateFiles(pagesDir, "*.md").Count(file => Markdown.IsSlug(Path.GetFileNameWithoutExtension(file)))
            : 0;
        var workstreams = Reads.Workstreams();
        var localTranscripts = 0;
        var totalTranscripts = 0;
        if (Directory.Exists(_settings.RawPath))
        {
            var machinePrefix = Path.TrimEndingDirectorySeparator(Path.Combine(_settings.RawPath, _settings.Machine.Name)) + Path.DirectorySeparatorChar;
            var pathComparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            foreach (var file in Directory.EnumerateFiles(_settings.RawPath, "*.jsonl", SearchOption.AllDirectories))
            {
                totalTranscripts++;
                if (file.StartsWith(machinePrefix, pathComparison))
                    localTranscripts++;
            }
        }
        var (embeddedChunks, totalChunks) = Index.ChunkStats();
        var captureRuns = _collector.Marks.ReadRuns();
        return new TacitStatus(
            ProductVersion.Current,
            new TacitFiles(
                _settings.TacitHome, SettingsLoader.PathOf(_settings.TacitHome), ServiceLogFiles.DirectoryOf(_settings.TacitHome)),
            _settings.Machine.Name,
            _settings.Machine.Description,
            [Context.Status, Raw.Status],
            ModelStatusOf(_settings.Embedding),
            ModelStatusOf(_settings.Decision),
            localTranscripts,
            new ContextStatus(
                pages,
                workstreams.Count(workstream => workstream.Status == "active"),
                workstreams.Count,
                totalTranscripts,
                embeddedChunks,
                totalChunks),
            _settings.Clients.Select(client =>
            {
                var captured = client.Capture is { Count: > 0 };
                var capture = captured
                    ? (captureRuns.TryGetValue(client.Name, out var run) ? run : CaptureRunStatus.Empty)
                    : null;
                return new ClientStatus(client.Name, client.ContextFile, HasBlock(client.ContextFile), captured, capture);
            }).ToList(),
            _settings.ScanMinutes,
            ListenerProblem,
            RestartNeeded(),
            restart.Problem,
            restart.Generation,
            Environment.ProcessId,
            _managed);
    }

    private static ModelStatus? ModelStatusOf(ModelConfig? model) =>
        model is null ? null : new ModelStatus(model.Url.ToString(), model.Model, model.ApiKey?.Source);

    /// <summary>Whether saved settings wait for a restart: config.yaml differs from the text the service started from.</summary>
    public bool RestartNeeded()
    {
        try
        {
            return ContentHash.Of(SettingsLoader.Text(SettingsLoader.PathOf(_settings.TacitHome))) != _settings.ConfigHash;
        }
        catch (Exception e) when (e is IOException or TacitException)
        {
            return false;
        }
    }

    private static bool HasBlock(string contextFile) =>
        File.Exists(contextFile) && TextFile.Read(contextFile)?.Text.Contains(ResidentBlock.BeginMarker, StringComparison.Ordinal) == true;
}

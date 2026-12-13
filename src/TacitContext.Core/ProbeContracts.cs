using System.Text.Json.Serialization;

namespace TacitContext.Core;

internal enum ModelRole
{
    Embedding,
    Decision,
}

internal enum ProbeOutcome
{
    Succeeded,

    Failed,

    NotConfigured,
}

internal enum ProbeFailure
{
    HttpStatus,

    WrongFormat,

    Network,

    Timeout,
}

internal sealed record ProbeResult(
    ModelRole Role,
    string? Model,
    ProbeOutcome Outcome,
    ProbeFailure? Failure,
    int? StatusCode,
    string? ResponseBody,
    [property: JsonIgnore] TimeSpan Elapsed)
{
    public long ElapsedMilliseconds => (long)Math.Round(Elapsed.TotalMilliseconds);
}

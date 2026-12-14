namespace TacitContext.Core.Injection;

/// <summary>The markers around the managed block in a client's context file.</summary>
internal static class ResidentBlock
{
    public const string BeginMarkerPrefix = "<!-- tacit:begin";
    public const string EndMarker = "<!-- tacit:end -->";

    public const string BeginMarker = "<!-- tacit:begin managed by TacitContext; do not edit here (see `tacit guide`) -->";
}

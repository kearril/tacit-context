namespace TacitContext.Core.Tests;

internal sealed partial class TestHome
{
    /// <summary>
    /// Where the services opened here ask for the latest release. Nothing listens at the default, so no test reaches
    /// GitHub; a test that checks for updates sets a <c>ReleaseDouble</c>'s address.
    /// </summary>
    public Uri ReleaseAddress { get; set; } = new("http://127.0.0.1:9/releases/latest");

    partial void WithReleaseAddress(ref TacitOptions options) => options = options with { LatestReleaseAddress = ReleaseAddress };
}

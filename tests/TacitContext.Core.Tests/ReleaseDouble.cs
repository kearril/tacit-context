using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace TacitContext.Core.Tests;

/// <summary>
/// GitHub's latest-release page on 127.0.0.1: every request is answered with <see cref="Status"/> and, when set,
/// <see cref="Location"/>.
/// </summary>
internal sealed class ReleaseDouble : IDisposable
{
    private readonly WebApplication _app;

    public ReleaseDouble()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        _app = builder.Build();
        _app.Run(HandleAsync);
        _app.StartAsync().GetAwaiter().GetResult();
        Address = new Uri($"http://127.0.0.1:{new Uri(_app.Urls.Single()).Port}/kearril/tacit-context/releases/latest");
    }

    public Uri Address { get; }

    public int Status { get; set; } = StatusCodes.Status302Found;

    public string? Location { get; set; }

    /// <summary>Answers as GitHub does when <paramref name="tag"/> is the latest release.</summary>
    public void Latest(string tag)
    {
        Status = StatusCodes.Status302Found;
        Location = "https://github.com/kearril/tacit-context/releases/tag/" + tag;
    }

    private Task HandleAsync(HttpContext context)
    {
        context.Response.StatusCode = Status;
        if (Location is not null)
            context.Response.Headers.Location = Location;
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _app.StopAsync().GetAwaiter().GetResult();
        _app.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

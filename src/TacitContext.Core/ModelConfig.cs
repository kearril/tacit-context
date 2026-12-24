namespace TacitContext.Core;

internal sealed record ModelConfig(Uri Url, string Model, SecretValue? ApiKey, ModelProvider Provider, string? QueryPrefix = null);

internal enum ModelProvider
{
    Generic,

    Cloudflare,
}

internal sealed record MachineConfig(string Name, string? Description);

internal enum SecretSource
{
    Environment,
    ConfigFile,
}

internal sealed record SecretValue(string Value, SecretSource Source)
{
    // Never include the secret value; config records may be printed or logged.
    public override string ToString() => $"secret from {Source}";
}

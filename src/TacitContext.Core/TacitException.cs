namespace TacitContext.Core;

internal enum TacitError
{
    ContextDirectoryNotEmpty,

    ConflictsWithConfig,

    NotInitialized,

    ConfigInvalid,

    MarkersBroken,

    FileNotUtf8,

    GitFailed,

    RequestInvalid,

    FileSystemFailed,

    InternalFailure,

    ConfigChanged,

    LogDateNotFound,

    ContextNotFound,

    RawIdAmbiguous,

    ApiOriginRefused,

    ApiHostRefused,

    ApiContentTypeRefused,

    ApiSourceRefused,

    SettingNotEditable,

    ModelsNotConfigured,

    UpdateCheckUnreachable,

    UpdateCheckRefused,

    UpdateCheckUnrecognized,
}

internal sealed class TacitException(TacitError error, string message, Exception? inner = null) : Exception(message, inner)
{
    public TacitError Error { get; } = error;
}

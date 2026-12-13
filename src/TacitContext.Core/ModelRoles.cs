namespace TacitContext.Core;

internal static class ModelRoles
{
    public static string Name(ModelRole role) => role switch
    {
        ModelRole.Embedding => "embedding",
        ModelRole.Decision => "decision",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };
}

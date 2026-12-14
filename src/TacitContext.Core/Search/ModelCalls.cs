namespace TacitContext.Core.Search;

/// <summary>The embedding model: a vector per text, or null when the model does not answer.</summary>
internal delegate Task<float[][]?> Embed(IReadOnlyList<string> texts, CancellationToken cancellationToken);

/// <summary>The decision model's choice question: a probability per option key, or null when the model does not answer.</summary>
internal delegate Task<IReadOnlyDictionary<string, double>?> Decide(
    string state, string instructions, IReadOnlyDictionary<string, string> options, CancellationToken cancellationToken);

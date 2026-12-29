using MongoDB.Bson;
using Simplic.OxS.ABAC.Policy;

namespace Simplic.OxS.Data.MongoDB.Abac;

/// <summary>
/// ABAC read filter for code that does not go through <c>MongoOrganizationRepositoryBase.ApplyAbacReadFilterAsync</c>,
/// e.g. aggregation pipelines and <c>$lookup</c> sub-pipelines on other collections. Same semantics as the repository
/// filter: no provider, no action or a suppressed scope (<see cref="AbacDataScope"/>) → no filter; complete deny →
/// <see cref="AbacAccessDeniedException"/> (403).
/// <code>
/// var stages = await AbacPipelineFilter.PrependMatchAsync(pipeline, AbacReadFilterProvider, "oxs:logistics.tour:read", ct);
/// var lookupMatch = await AbacPipelineFilter.GetMatchAsync(AbacReadFilterProvider, "oxs:logistics.resource:read", ct);
/// </code>
/// </summary>
public static class AbacPipelineFilter
{
    /// <summary>
    /// Returns the ABAC filter of <paramref name="action"/> as a MongoDB filter document, or <c>null</c> when no
    /// restriction applies.
    /// </summary>
    /// <param name="provider">Read filter provider; <c>null</c> = ABAC not active.</param>
    /// <param name="action">Read action, e.g. <c>oxs:logistics.tour:read</c>; empty = not ABAC-protected.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <exception cref="AbacAccessDeniedException">The action is denied entirely.</exception>
    public static async Task<BsonDocument?> GetMatchAsync(IAbacReadFilterProvider? provider, string? action, CancellationToken ct = default)
    {
        var json = await GetFilterJsonAsync(provider, action, ct);
        return json == null ? null : BsonDocument.Parse(json);
    }

    /// <summary>
    /// Returns <paramref name="pipeline"/> with a leading <c>$match</c> stage holding the ABAC filter of
    /// <paramref name="action"/>, or the unchanged pipeline when no restriction applies.
    /// </summary>
    /// <exception cref="AbacAccessDeniedException">The action is denied entirely.</exception>
    public static async Task<BsonDocument[]> PrependMatchAsync(IEnumerable<BsonDocument> pipeline, IAbacReadFilterProvider? provider, string? action, CancellationToken ct = default)
    {
        var match = await GetMatchAsync(provider, action, ct);
        if (match == null)
            return pipeline.ToArray();

        return new[] { new BsonDocument("$match", match) }.Concat(pipeline).ToArray();
    }

    /// <summary>
    /// Returns the ABAC filter JSON of <paramref name="action"/>, or <c>null</c> when no restriction applies.
    /// Shared by the repository filter and the pipeline helpers.
    /// </summary>
    /// <exception cref="AbacAccessDeniedException">The action is denied entirely.</exception>
    internal static async Task<string?> GetFilterJsonAsync(IAbacReadFilterProvider? provider, string? action, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(action) || provider == null || AbacDataScope.IsReadFilterSuppressed)
            return null;

        var decision = await provider.GetReadFilterAsync(action, ct);
        if (decision == null || decision.Decision != AbacDecision.Allow)
            throw new AbacAccessDeniedException(action);

        return string.IsNullOrWhiteSpace(decision.MongoDbFilterJson) ? null : decision.MongoDbFilterJson;
    }
}

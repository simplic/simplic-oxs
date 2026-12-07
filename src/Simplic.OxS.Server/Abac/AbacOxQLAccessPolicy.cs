using Microsoft.AspNetCore.Http;
using OxQL.AspNetCore.Scope;
using OxQL.Core.Engine;
using Simplic.OxS.ABAC.Policy;
using Simplic.OxS.ABAC.Runtime;

namespace Simplic.OxS.Server.Abac;

/// <summary>
/// ABAC for OxQL queries: the engine asks here what the caller may read of each entity a query reads or joins.
/// The action is derived from the entity id (<c>logistics.tour</c> → <c>oxs:logistics.tour:read</c>), the same action
/// the repositories use. Registered by <c>AddAbacRuntime</c>.
/// <para>
/// Unlike <see cref="AbacReadFilterProvider"/>, internal-key requests are <b>not</b> exempt: on the internal OxQL routes
/// another service joins data into an answer for a user, so the forwarded user is evaluated. Without a user nothing
/// is readable. Organizations without a policy are not restricted (rollout fallback <c>AllowAllWhenEmpty</c>).
/// </para>
/// </summary>
public sealed class AbacOxQLAccessPolicy : IEntityAccessPolicy, IDisposable
{
    private readonly IAbacEvaluator _evaluator;
    private readonly IAbacPolicyReader _policyReader;
    private readonly IOxQLScopeProvider _scope;
    private readonly IHttpContextAccessor _httpContextAccessor;

    // The queries of a batch ask side by side, the ABAC services are scoped: one evaluation at a time, each action once.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, EntityAccess> _answers = new(StringComparer.Ordinal);
    private bool? _unrestricted;

    /// <summary>Initializes a new instance of <see cref="AbacOxQLAccessPolicy"/>.</summary>
    public AbacOxQLAccessPolicy(IAbacEvaluator evaluator, IAbacPolicyReader policyReader, IOxQLScopeProvider scope, IHttpContextAccessor httpContextAccessor)
    {
        _evaluator = evaluator;
        _policyReader = policyReader;
        _scope = scope;
        _httpContextAccessor = httpContextAccessor;
    }

    /// <inheritdoc/>
    public ValueTask<EntityAccess> EntityAsync(string entityId, CancellationToken cancellationToken)
        => AccessAsync($"oxs:{entityId}:read", cancellationToken);

    /// <inheritdoc/>
    /// <remarks>
    /// A collection without an OxQL type has no action a deny rule could name, so it is readable only while the
    /// organization has no policy.
    /// </remarks>
    public ValueTask<EntityAccess> CollectionAsync(string collection, CancellationToken cancellationToken)
        => AccessAsync(null, cancellationToken);

    private async ValueTask<EntityAccess> AccessAsync(string? action, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var httpContext = _httpContextAccessor.HttpContext;
            if (httpContext == null)
                return EntityAccess.All; // Background work, see AbacReadFilterProvider.IsSystemPath

            if (await _scope.OrganisationAsync(httpContext, ct) is not { } organizationId)
                return EntityAccess.None;

            _unrestricted ??= await _policyReader.GetSnapshotAsync(organizationId, ct)
                is { Status: AbacPolicySnapshotStatus.ConfirmedEmpty, AllowAllWhenEmpty: true };

            if (_unrestricted.Value)
                return EntityAccess.All;

            if (action == null)
                return EntityAccess.None;

            if (_answers.TryGetValue(action, out var known))
                return known;

            var decision = await _evaluator.BuildListFilterAsync(organizationId, action, ct);

            return _answers[action] = decision is { Decision: AbacDecision.Allow }
                ? new EntityAccess(true, decision.MongoDbFilterJson)
                : EntityAccess.None;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _gate.Dispose();
}

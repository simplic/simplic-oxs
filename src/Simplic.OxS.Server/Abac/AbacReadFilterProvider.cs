using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;
using Simplic.OxS.ABAC.Policy;
using Simplic.OxS.ABAC.Runtime;
using Simplic.OxS.Data.MongoDB.Abac;

namespace Simplic.OxS.Server.Abac;

/// <summary>
/// Server implementation of <see cref="IAbacReadFilterProvider"/> (§7.6 egress): resolves the organization
/// from <see cref="IRequestContext"/> and delegates to <see cref="IAbacEvaluator.BuildListFilterAsync"/>.
/// Without an organization in the request context the read is denied.
/// <para>
/// Trusted system paths are not filtered (see <see cref="IsSystemPath"/>):
/// <list type="bullet">
///   <item>No HTTP context: bus consumers, scheduled jobs and other background work. They have no user subject
///   and would be denied entirely once an organization has a policy (zero trust).</item>
///   <item>Requests admitted by <see cref="AuthorizeInternalApiKeyAttribute"/>: service-to-service calls.</item>
/// </list>
/// Data that leaves the service on these paths is covered by the egress guards (bus, SignalR), not by the
/// repository filter (concept §7.6). The exemption needs an <see cref="IHttpContextAccessor"/>; the constructor
/// without one evaluates every read.
/// </para>
/// </summary>
public class AbacReadFilterProvider : IAbacReadFilterProvider
{
    private readonly IAbacEvaluator _evaluator;
    private readonly IRequestContext _requestContext;
    private readonly IHttpContextAccessor? _httpContextAccessor;

    /// <summary>Initializes a new instance of <see cref="AbacReadFilterProvider"/> without the system-path exemption.</summary>
    public AbacReadFilterProvider(IAbacEvaluator evaluator, IRequestContext requestContext)
    {
        _evaluator = evaluator;
        _requestContext = requestContext;
    }

    /// <summary>Initializes a new instance of <see cref="AbacReadFilterProvider"/> that exempts trusted system paths.</summary>
    public AbacReadFilterProvider(IAbacEvaluator evaluator, IRequestContext requestContext, IHttpContextAccessor httpContextAccessor)
        : this(evaluator, requestContext)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    /// <summary>
    /// Returns <c>true</c> for trusted system paths: background work (no HTTP context) and requests admitted by
    /// <see cref="AuthorizeInternalApiKeyAttribute"/>.
    /// </summary>
    public static bool IsSystemPath(HttpContext? httpContext)
        => httpContext == null || AuthorizeInternalApiKeyAttribute.IsAdmitted(httpContext);

    /// <inheritdoc/>
    public Task<AbacDecisionResult> GetReadFilterAsync(string action, CancellationToken ct = default)
    {
        if (_httpContextAccessor != null && IsSystemPath(_httpContextAccessor.HttpContext))
            return Task.FromResult(new AbacDecisionResult { Decision = AbacDecision.Allow });

        var organizationId = _requestContext.OrganizationId;
        if (organizationId == null || organizationId == Guid.Empty)
            return Task.FromResult(new AbacDecisionResult { Decision = AbacDecision.Deny });

        return _evaluator.BuildListFilterAsync(organizationId.Value, action, ct);
    }
}

/// <summary>
/// MVC exception filter mapping <see cref="AbacAccessDeniedException"/> (thrown by ABAC-enabled repositories on
/// list reads) to <c>403 Forbidden</c>. Registered globally by <c>AddAbacRuntime</c>.
/// </summary>
public class AbacAccessDeniedExceptionFilter : IExceptionFilter
{
    private readonly ILogger<AbacAccessDeniedExceptionFilter> _logger;

    /// <summary>Initializes a new instance of <see cref="AbacAccessDeniedExceptionFilter"/>.</summary>
    public AbacAccessDeniedExceptionFilter(ILogger<AbacAccessDeniedExceptionFilter> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc/>
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is not AbacAccessDeniedException denied)
            return;

        _logger.LogInformation("ABAC: Access denied for action '{Action}'.", denied.Action);
        context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
        context.ExceptionHandled = true;
    }
}

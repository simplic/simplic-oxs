using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Simplic.OxS.Data.MongoDB.Abac;
using Simplic.OxS.Server.Controller;

namespace Simplic.OxS.Server.Abac;

/// <summary>
/// Checks the <see cref="AbacWriteAttribute"/> of an endpoint before the action runs, so a denied request (→ 403) has
/// changed nothing. Resource conditions of the matching rules are handed to the repositories
/// (<see cref="AbacWriteScope"/>). Requests with a checked internal key are exempt, like for reads
/// (<see cref="AbacReadFilterProvider.IsSystemPath"/>). Registered globally by <c>AddAbacRuntime</c>.
/// </summary>
public sealed class AbacWriteFilter : IAsyncActionFilter, IOrderedFilter
{
    private readonly IAbacReadFilterProvider filterProvider;

    /// <summary>Initializes a new instance of <see cref="AbacWriteFilter"/>.</summary>
    public AbacWriteFilter(IAbacReadFilterProvider filterProvider)
    {
        this.filterProvider = filterProvider;
    }

    /// <summary>Runs last: the request context and the internal key must have been read before.</summary>
    public int Order => int.MaxValue;

    /// <inheritdoc/>
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        // Attributes of the action come after those of the controller.
        var action = context.ActionDescriptor.EndpointMetadata.OfType<IAbacWriteMetadata>().LastOrDefault()?.Action;

        if (action == null || IsRead(context.HttpContext.Request.Method))
        {
            await next();
            return;
        }

        var conditions = await AbacPipelineFilter.GetMatchAsync(filterProvider, action, context.HttpContext.RequestAborted);

        using (AbacWriteScope.Begin(action, conditions))
            await next();
    }

    /// <summary>
    /// Returns the writing endpoints of <paramref name="assembly"/> that declare neither <see cref="AbacWriteAttribute"/>
    /// nor <see cref="AbacNoWriteAttribute"/>. For the guard test of a service: the result must be empty.
    /// Internal controllers (<see cref="OxSInternalController"/>) are exempt.
    /// </summary>
    /// <param name="assembly">The server assembly of the service</param>
    /// <returns>The endpoints as <c>Controller.Method</c></returns>
    public static IReadOnlyList<string> FindUnprotectedEndpoints(Assembly assembly)
        => assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(ControllerBase).IsAssignableFrom(t)
                        && !typeof(OxSInternalController).IsAssignableFrom(t)
                        && !IsDeclared(t))
            .SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .Where(m => CanWrite(m) && !IsDeclared(m))
                .Select(m => $"{t.Name}.{m.Name}"))
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>A route without HTTP methods answers all of them.</summary>
    private static bool CanWrite(MethodInfo method)
    {
        var attributes = method.GetCustomAttributes(true);
        var verbs = attributes.OfType<IActionHttpMethodProvider>().SelectMany(a => a.HttpMethods).ToList();

        return verbs.Count > 0 ? verbs.Any(v => !IsRead(v)) : attributes.OfType<IRouteTemplateProvider>().Any();
    }

    private static bool IsDeclared(MemberInfo member)
        => member.GetCustomAttributes(true).OfType<IAbacWriteMetadata>().Any();

    private static bool IsRead(string method)
        => HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);
}

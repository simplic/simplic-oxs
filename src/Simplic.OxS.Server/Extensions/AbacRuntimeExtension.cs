using System.Reflection;
using MassTransit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OxQL.Core.Engine;
using Simplic.OxS.ABAC.Runtime;
using Simplic.OxS.Data.MongoDB;
using Simplic.OxS.Data.MongoDB.Abac;
using Simplic.OxS.Server.Abac;
using Simplic.OxS.Server.Abac.Sync;

namespace Simplic.OxS.Server.Extensions;

/// <summary>
/// Extension methods for registering the runtime ABAC services with the DI container.
/// </summary>
public static class AbacRuntimeExtension
{
    /// <summary>
    /// Registers the runtime ABAC services. Options are bound from the configuration section <c>Abac</c>
    /// (<see cref="AbacRuntimeOptions"/>) of the <see cref="IConfiguration"/> registered in DI.
    /// <list type="bullet">
    ///   <item><see cref="IAbacSubjectFactory"/> → <see cref="AbacSubjectFactory"/> (scoped; <c>Id</c>/<c>OId</c> from claims, roles/teams via
    ///   <see cref="IAbacSubjectAttributeProvider"/> → <see cref="AbacSubjectAttributeProvider"/> (scoped, L1 + Redis, TTL <c>Abac:Subject:Ttl</c>)
    ///   on top of <see cref="IAbacSubjectAttributeClient"/> → <see cref="AbacSubjectAttributeHttpClient"/> (typed HttpClient))</item>
    ///   <item><see cref="IAbacPolicyReader"/> → <see cref="AbacPolicyReader"/> (scoped; Redis → local store → pull → unavailable)</item>
    ///   <item><see cref="IAbacEvaluator"/> → <see cref="AbacEvaluator"/> (scoped; L1 cache via <c>IMemoryCache</c>)</item>
    ///   <item><see cref="IAbacRuleSetClient"/> → <see cref="AbacRuleSetHttpClient"/> (typed HttpClient), <see cref="IAbacRuleSyncService"/> → <see cref="AbacRuleSyncService"/> (scoped)</item>
    ///   <item><see cref="IAbacRuleStore"/> → <see cref="MongoAbacRuleStore"/> and the <see cref="AbacRuleSyncBackgroundService"/> — only when <see cref="IMongoContext"/> is registered</item>
    ///   <item><see cref="IAbacReadFilterProvider"/> → <see cref="AbacReadFilterProvider"/> (exempts background work and
    ///   internal-key requests), <see cref="AbacBusGuard"/>, <see cref="IAbacSignalRFilter"/> → <see cref="AbacSignalRBroadcastFilter"/> (scoped)</item>
    ///   <item><see cref="IEntityAccessPolicy"/> → <see cref="AbacOxQLAccessPolicy"/> (scoped; OxQL queries and their joins, internal OxQL routes included)</item>
    ///   <item><see cref="AbacAccessDeniedExceptionFilter"/> as global MVC filter (→ 403)</item>
    ///   <item><see cref="AbacWriteFilter"/> as global MVC filter (checks <see cref="AbacWriteAttribute"/>)</item>
    /// </list>
    /// <para>
    /// Preferred: override <c>UseAbac => true</c> in the service's Bootstrap. It calls this method and also registers the
    /// <see cref="AbacPolicySetActivatedConsumer"/> (<see cref="AddAbacConsumers"/>). Calling this method directly
    /// (e.g. from <c>RegisterServices</c>) still works, but then the consumer must be activated by the service
    /// (see its documentation).
    /// </para>
    /// </summary>
    public static IServiceCollection AddAbacRuntime(this IServiceCollection services)
    {
        services.AddOptions<AbacRuntimeOptions>()
            .BindConfiguration(AbacRuntimeOptions.SectionName)
            .Configure<IConfiguration>(ApplyScalarActionPrefixes);

        return services.AddAbacRuntimeCore(registerStore: services.Any(d => d.ServiceType == typeof(IMongoContext)));
    }

    /// <summary>
    /// Registers the runtime ABAC services (see <see cref="AddAbacRuntime(IServiceCollection)"/>) binding
    /// <see cref="AbacRuntimeOptions"/> from <paramref name="configuration"/>. The local rule store is registered
    /// when <see cref="IMongoContext"/> is registered and <c>MongoDB:ConnectionString</c> is configured.
    /// </summary>
    public static IServiceCollection AddAbacRuntime(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AbacRuntimeOptions>()
            .Bind(configuration.GetSection(AbacRuntimeOptions.SectionName))
            .Configure(o => ApplyScalarActionPrefixes(o, configuration));

        var registerStore = services.Any(d => d.ServiceType == typeof(IMongoContext))
            && !string.IsNullOrWhiteSpace(configuration["MongoDB:ConnectionString"]);

        return services.AddAbacRuntimeCore(registerStore);
    }

    private static IServiceCollection AddAbacRuntimeCore(this IServiceCollection services, bool registerStore)
    {
        services.AddHttpContextAccessor();
        services.AddMemoryCache();
        services.AddMetrics();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<AbacRuntimeMetrics>();
        services.TryAddSingleton<AbacSyncBackoff>();

        services.TryAddScoped<IAbacSubjectFactory, AbacSubjectFactory>();
        services.AddHttpClient<IAbacSubjectAttributeClient, AbacSubjectAttributeHttpClient>();
        services.TryAddScoped<IAbacSubjectAttributeProvider, AbacSubjectAttributeProvider>();
        services.TryAddScoped<IAbacPolicyReader, AbacPolicyReader>();
        services.TryAddScoped<IAbacEvaluator, AbacEvaluator>();

        services.AddHttpClient<IAbacRuleSetClient, AbacRuleSetHttpClient>();
        services.TryAddScoped<IAbacRuleSyncService, AbacRuleSyncService>();

        if (registerStore && !services.Any(d => d.ServiceType == typeof(IAbacRuleStore)))
        {
            services.AddScoped<IAbacRuleStore, MongoAbacRuleStore>();
            services.AddHostedService<AbacRuleSyncBackgroundService>();
        }

        services.TryAddScoped<IAbacReadFilterProvider, AbacReadFilterProvider>();
        services.TryAddScoped<IEntityAccessPolicy, AbacOxQLAccessPolicy>();
        services.TryAddScoped<AbacBusGuard>();
        services.TryAddScoped<IAbacSignalRFilter, AbacSignalRBroadcastFilter>();

        services.Configure<MvcOptions>(o =>
        {
            if (!o.Filters.OfType<TypeFilterAttribute>().Any(f => f.ImplementationType == typeof(AbacAccessDeniedExceptionFilter)))
                o.Filters.Add<AbacAccessDeniedExceptionFilter>();

            if (!o.Filters.OfType<TypeFilterAttribute>().Any(f => f.ImplementationType == typeof(AbacWriteFilter)))
                // Added by type, a filter takes its order from here, not from its own IOrderedFilter.
                o.Filters.Add<AbacWriteFilter>(AbacWriteFilter.FilterOrder);
        });

        return services;
    }

    /// <summary>
    /// Registers the framework ABAC consumers with MassTransit: the <see cref="AbacPolicySetActivatedConsumer"/> on a
    /// service-specific endpoint (<see cref="PolicySetActivatedEndpointName"/>), unless the entry assembly already
    /// declares a subclass of it (legacy activation, see its documentation) — registering both would sync every
    /// policy change twice. Used by <c>Bootstrap</c> when <c>UseAbac</c> is set.
    /// <para>
    /// The endpoint must be service-specific: with MassTransit's default name every service would share one queue,
    /// and each policy change would reach only one of them.
    /// </para>
    /// </summary>
    /// <param name="configurator">The bus registration</param>
    /// <param name="serviceName">The service name (<c>Bootstrap.ServiceName</c>)</param>
    /// <param name="apiVersion">The api version (<c>Bootstrap.ApiVersion</c>)</param>
    public static void AddAbacConsumers(IBusRegistrationConfigurator configurator, string serviceName, string apiVersion)
    {
        if (HasEntryAssemblySubclass(typeof(AbacPolicySetActivatedConsumer)))
            return;

        var endpointName = PolicySetActivatedEndpointName(serviceName, apiVersion);
        configurator.AddConsumer<AbacPolicySetActivatedConsumer>().Endpoint(e => e.Name = endpointName);
    }

    /// <summary>
    /// The queue of the <see cref="AbacPolicySetActivatedConsumer"/> of one service, e.g.
    /// <c>simplic.oxs.logistics-v2.abac-policy-set-activated</c> — the name logistics-v2 already uses.
    /// </summary>
    /// <param name="serviceName">The service name</param>
    /// <param name="apiVersion">The api version</param>
    /// <returns>The endpoint name</returns>
    public static string PolicySetActivatedEndpointName(string serviceName, string apiVersion)
        => $"simplic.oxs.{serviceName.Trim().ToLowerInvariant()}-{apiVersion.Trim().ToLowerInvariant()}.abac-policy-set-activated";

    /// <summary>Whether the entry assembly declares a non-abstract subclass of <paramref name="baseType"/>.</summary>
    internal static bool HasEntryAssemblySubclass(Type baseType)
    {
        var entryAssembly = Assembly.GetEntryAssembly();
        if (entryAssembly == null)
            return false;

        Type?[] types;
        try
        {
            types = entryAssembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types;
        }

        return types.Any(t => t is { IsAbstract: false } && t != baseType && baseType.IsAssignableFrom(t));
    }

    /// <summary>Supports <c>Abac:Sync:ActionPrefixes</c> given as a comma-separated scalar string.</summary>
    private static void ApplyScalarActionPrefixes(AbacRuntimeOptions options, IConfiguration configuration)
    {
        var scalar = configuration[$"{AbacRuntimeOptions.SectionName}:Sync:ActionPrefixes"];
        if (!string.IsNullOrWhiteSpace(scalar))
            options.Sync.ActionPrefixes = scalar.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}

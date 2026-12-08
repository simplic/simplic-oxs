using Microsoft.Extensions.DependencyInjection;
using OxQL.AspNetCore;
using OxQL.Model.Dynamic;

namespace Simplic.OxS.Server.OxQL;

/// <summary>
/// What a service says of its dynamic entities in <c>Bootstrap.ConfigureDynamicEntities</c>:
/// the entities its users define at run time, per organisation, which a query reads like the
/// ones the service declares in code. A service that names a source has dynamic entities; one
/// that names none has not, whatever it says of the namespace.
/// </summary>
public sealed class DynamicEntityOptionsBuilder
{
    private Action<IServiceCollection, string>? register;

    internal DynamicEntityOptionsBuilder(string @namespace) => Namespace = @namespace;

    /// <summary>
    /// The first segment of every dynamic entity id of this service (<c>analytics</c> in
    /// <c>analytics.kpi_daily</c>): a lower-case letter followed by lower-case letters, digits
    /// and <c>_</c>. The service name in lower case unless the service says otherwise; a service
    /// whose name is no such segment has to.
    /// </summary>
    public string Namespace { get; set; }

    /// <summary>The type that reads an organisation's dynamic entities; null while the service names none.</summary>
    public Type? Source { get; private set; }

    /// <summary>
    /// Names the source of the dynamic entities. It is created once per request, from the
    /// request's services, and asked for its cache key on every contract 2 query of an
    /// organisation, so the key has to be cheap.
    /// </summary>
    /// <typeparam name="TSource">The service's implementation of <see cref="IDynamicEntitySource"/>.</typeparam>
    public DynamicEntityOptionsBuilder UseSource<TSource>()
        where TSource : class, IDynamicEntitySource
    {
        Source = typeof(TSource);
        register = static (services, @namespace) => services.AddOxQLDynamicEntities<TSource>(@namespace);

        return this;
    }

    /// <summary>Registers the source and the engine's part; nothing on a service without a source.</summary>
    internal void Register(IServiceCollection services) => register?.Invoke(services, Namespace);
}

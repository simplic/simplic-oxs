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
    private readonly Func<string> byDefault;
    private string? named;
    private Action<IServiceCollection, string>? register;

    /// <param name="byDefault">Answers the namespace of a service that names none; asked when the namespace is first read.</param>
    internal DynamicEntityOptionsBuilder(Func<string> byDefault) => this.byDefault = byDefault;

    /// <summary>
    /// The first segment of every dynamic entity id of this service (<c>analytics</c> in
    /// <c>analytics.kpi_daily</c>): a lower-case letter followed by lower-case letters, digits
    /// and <c>_</c>.
    /// <para>
    /// It is the namespace of the entities the service declares in code, where it declares any:
    /// that is what it is unless the service says otherwise, and a service that has entities of
    /// its own and names another namespace does not start. A service without entities of its
    /// own has the service name in lower case unless it names another, and has to name one
    /// where its name is no such segment.
    /// </para>
    /// </summary>
    public string Namespace
    {
        get => named ??= byDefault();
        set => named = value;
    }

    /// <summary>The type that reads an organisation's dynamic entities; null while the service names none.</summary>
    public Type? Source { get; private set; }

    /// <summary>
    /// Names the source of the dynamic entities. It is created once per request, from the
    /// request's services, and asked for its cache key once on every contract 2 request of an
    /// organisation (a batch is one request), so the key has to be cheap. It answers within
    /// <c>OxQL:Dynamic:ReadTimeoutMs</c>, for the key and for the set each, or the request fails
    /// as it does when the source throws. The host registers it: a service that also
    /// registers an <see cref="IDynamicEntitySource"/> itself (or calls the query engine's
    /// <c>AddOxQLDynamicEntities</c>) does not start.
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

using Microsoft.Extensions.DependencyInjection;
using OxQL.AspNetCore;
using OxQL.Model.Dynamic;

namespace Simplic.OxS.Server.OxQL;

/// <summary>
/// What a service says of its dynamic entities in <c>Bootstrap.ConfigureDynamicEntities</c>:
/// the entities its users define at run time, per organisation, which a query reads like the
/// ones the service declares in code. A service that names a source has dynamic entities; one
/// that names none has not, whatever it says of the namespace. An id of theirs is
/// <c>&lt;namespace&gt;.&lt;prefix&gt;&lt;rest&gt;</c> (<c>analytics.ds_trip_cost</c>): the namespace is the
/// service's own, and the prefix is named with the source.
/// </summary>
public sealed class DynamicEntityOptionsBuilder
{
    private readonly Func<string> byDefault;
    private string? named;
    private Action<IServiceCollection, string, string>? register;

    /// <param name="byDefault">Answers the namespace of a service that names none; asked when the namespace is first read.</param>
    internal DynamicEntityOptionsBuilder(Func<string> byDefault) => this.byDefault = byDefault;

    /// <summary>
    /// The first segment of every dynamic entity id of this service (<c>analytics</c> in
    /// <c>analytics.ds_trip_cost</c>): a lower-case letter followed by lower-case letters, digits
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
    /// What the name of every dynamic entity of this service starts with (<c>ds_</c> in
    /// <c>analytics.ds_trip_cost</c>), as <see cref="UseSource{TSource}"/> was given it; null
    /// while the service names no source. No entity the service declares in code is named
    /// with it, so an id says which of the two it is.
    /// </summary>
    public string? Prefix { get; private set; }

    /// <summary>
    /// Names the source of the dynamic entities and the prefix of their names:
    /// <c>entities.UseSource&lt;KpiDefinitions&gt;(prefix: "ds_")</c>. A service that names none, or
    /// one that is no prefix, does not start, and neither does one that declares an entity in
    /// code under the namespace whose name starts with the prefix.
    /// <para>
    /// The source is created once per request, from the
    /// request's services, and asked for its cache key once on every contract 2 request of an
    /// organisation (a batch is one request), so the key has to be cheap. It answers within
    /// <c>OxQL:Dynamic:ReadTimeoutMs</c>, for the key and for the set each, or the request fails
    /// as it does when the source throws. The host registers it: a service that also
    /// registers an <see cref="IDynamicEntitySource"/> itself (or calls the query engine's
    /// <c>AddOxQLDynamicEntities</c>) does not start.
    /// </para>
    /// </summary>
    /// <typeparam name="TSource">The service's implementation of <see cref="IDynamicEntitySource"/>.</typeparam>
    /// <param name="prefix">
    /// What the name of every dynamic entity starts with: a lower-case letter followed by
    /// lower-case letters, digits and <c>_</c>, at most
    /// <see cref="DynamicEntityComposer.MaxPrefixLength"/> characters, for example <c>ds_</c>.
    /// It is checked when the host reads the hook, where the message can say what to write.
    /// </param>
    public DynamicEntityOptionsBuilder UseSource<TSource>(string prefix)
        where TSource : class, IDynamicEntitySource
    {
        Source = typeof(TSource);
        Prefix = prefix;
        register = static (services, @namespace, prefix) => services.AddOxQLDynamicEntities<TSource>(@namespace, prefix);

        return this;
    }

    /// <summary>Registers the source and the engine's part; nothing on a service without a source.</summary>
    internal void Register(IServiceCollection services) => register?.Invoke(services, Namespace, Prefix!);
}

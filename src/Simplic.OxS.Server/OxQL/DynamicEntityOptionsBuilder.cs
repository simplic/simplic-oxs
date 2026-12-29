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
    private bool closed;

    /// <param name="byDefault">Answers the namespace of a service that names none; asked when the namespace is first read.</param>
    internal DynamicEntityOptionsBuilder(Func<string> byDefault) => this.byDefault = byDefault;

    /// <summary>
    /// The first segment of every dynamic entity id of this service (<c>analytics</c> in
    /// <c>analytics.ds_trip_cost</c>): a lower-case letter followed by lower-case letters, digits
    /// and <c>_</c>.
    /// <para>
    /// It is the namespace of the entities the service declares in code, where it declares any.
    /// A service whose entities are under one namespace has that one without setting it; a
    /// service whose entities are under several sets the one of them its dynamic entities are
    /// under; a service that sets a namespace none of its entities is under does not start. A
    /// service without entities of its own has the service name in lower case unless it names
    /// another, and has to name one where its name is no such segment.
    /// </para>
    /// </summary>
    /// <exception cref="InvalidOperationException">It is set after the hook returned and the host read what it declared.</exception>
    public string Namespace
    {
        get => named ??= byDefault();
        set
        {
            RefuseAfterTheHook();
            named = value;
        }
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
    /// organisation (a batch is one request) and on every <c>GET /schema/entities</c>, and once
    /// more after every set it reads (the engine keeps a set only where the key is the one it
    /// asked before the read), so the key has to be cheap. It answers within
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
    /// <exception cref="InvalidOperationException">It is called after the hook returned and the host read what it declared.</exception>
    public DynamicEntityOptionsBuilder UseSource<TSource>(string prefix)
        where TSource : class, IDynamicEntitySource
    {
        RefuseAfterTheHook();

        Source = typeof(TSource);
        Prefix = prefix;
        register = static (services, @namespace, prefix) => services.AddOxQLDynamicEntities<TSource>(@namespace, prefix);

        return this;
    }

    /// <summary>
    /// Ends what a service can say: the host has read the hook, and the schema document, the
    /// registration of the query engine, the check of the retired ids and the line the start
    /// writes are all made from what it read. A service that kept the builder and changes it
    /// later would make them disagree, so the change is refused.
    /// </summary>
    internal void Close() => closed = true;

    private void RefuseAfterTheHook()
    {
        if (closed)
            throw new InvalidOperationException(
                "The host has read what ConfigureDynamicEntities declared: the namespace, the prefix and the source of a service's dynamic entities cannot be changed after the hook returned, "
                + "because the schema document, the registration of the query engine and the line the start writes are made from what it declared then. "
                + "Say all of it inside ConfigureDynamicEntities.");
    }

    /// <summary>Registers the source and the engine's part; nothing on a service without a source.</summary>
    internal void Register(IServiceCollection services) => register?.Invoke(services, Namespace, Prefix!);
}

using System.Text.Json;
using OxQL.Model;
using OxQL.AspNetCore.Dynamic;
using OxQL.Model.Build;
using OxQL.Model.Dynamic;

namespace Simplic.OxS.Server.OxSchema
{
    /// <summary>
    /// Builds what an <see cref="IDynamicEntitySource"/> answers for one organisation: the pool
    /// entries of its dynamic entities, written from the records of the schema document, and
    /// where each entity's rows are stored. Every member is written with its storage name and
    /// with whether it can be null, which the query engine requires of a dynamic entity; an
    /// entity gets its key (<c>id</c>, stored as <c>_id</c>) and its organisation scope
    /// (<c>organizationId</c>) without being asked.
    /// <para>
    /// The builder knows the namespace and the name prefix of the service's dynamic entities,
    /// and makes the id: a service hands <see cref="Entity"/> the name it keeps of a definition
    /// (<c>trip_cost</c>) and the entity is <c>analytics.ds_trip_cost</c>, which
    /// <see cref="IdOf"/> answers wherever else the service needs it. An id written by hand is
    /// the one way to forget the prefix, and the engine leaves an entity without it out.
    /// </para>
    /// <para>
    /// The builder writes; it does not judge. What the engine does not accept of a set (a kind a
    /// dynamic entity cannot have, a name that is no member name, a storage name that starts
    /// with <c>__</c>, a type that holds itself) it leaves out with a finding when it composes
    /// the set, and a service that composes when a definition is saved refuses there:
    /// <see cref="DynamicEntityModels.Compose"/>, on the singleton of the host, composes a set
    /// as a request of the service would, with the service's model, namespace, prefix and
    /// configured limits, and keeps nothing.
    /// </para>
    /// </summary>
    public sealed class DynamicEntitySetBuilder
    {
        private readonly SortedDictionary<string, DynamicTypeBuilder> entries = new(StringComparer.Ordinal);
        private readonly Dictionary<string, EntityStorage> storage = new(StringComparer.Ordinal);

        /// <summary>
        /// A set of the host's dynamic entities: under the namespace and with the prefix the
        /// service named in <c>Bootstrap.ConfigureDynamicEntities</c>, read from the singleton
        /// the host registered, which a source takes in its constructor. A source that builds
        /// its sets so cannot name another prefix than the host's.
        /// </summary>
        /// <param name="host">The models of the host's dynamic entities.</param>
        public DynamicEntitySetBuilder(DynamicEntityModels host)
            : this((host ?? throw new ArgumentNullException(nameof(host))).Namespace, host.Prefix)
        {
        }

        /// <summary>
        /// A set under a namespace and a prefix written out: the ones the service named in
        /// <c>Bootstrap.ConfigureDynamicEntities</c>, or the engine leaves every entity out.
        /// </summary>
        /// <param name="namespace">The first segment of every entity id of the set: a lower-case letter followed by lower-case letters, digits and <c>_</c>.</param>
        /// <param name="prefix">What the name of every entity of the set starts with: a lower-case letter followed by lower-case letters, digits and <c>_</c>, at most 16 characters.</param>
        /// <exception cref="ArgumentException">The namespace is not the first segment of an entity id, or the prefix is missing or none.</exception>
        public DynamicEntitySetBuilder(string @namespace, string prefix)
        {
            if (!DynamicEntityComposer.IsNamespace(@namespace))
                throw new ArgumentException(
                    $"'{@namespace}' cannot be the namespace of dynamic entities: the first segment of an entity id is a lower-case letter followed by lower-case letters, digits and '_'.",
                    nameof(@namespace));

            if (!DynamicEntityComposer.IsPrefix(prefix))
                throw new ArgumentException(
                    $"'{prefix}' cannot be the name prefix of dynamic entities: a prefix is a lower-case letter followed by lower-case letters, digits and '_', "
                    + $"at most {DynamicEntityComposer.MaxPrefixLength} characters, like 'ds_'.",
                    nameof(prefix));

            Namespace = @namespace;
            Prefix = prefix;
        }

        /// <summary>The first segment of every entity id of the set.</summary>
        public string Namespace { get; }

        /// <summary>What the name of every entity of the set starts with.</summary>
        public string Prefix { get; }

        /// <summary>
        /// The id of the dynamic entity a service keeps under <paramref name="name"/>:
        /// <c>&lt;namespace&gt;.&lt;prefix&gt;&lt;name&gt;</c>, <c>analytics.ds_trip_cost</c> for
        /// <c>trip_cost</c>. It is the id <see cref="Entity"/> gives the entity, the one a query
        /// names and the one in the action a policy grants (<c>oxs:&lt;id&gt;:read</c>).
        /// </summary>
        /// <param name="name">The name without the prefix. The prefix is always put before it: a name that starts with the prefix already has it twice afterwards.</param>
        public string IdOf(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);

            return $"{Namespace}.{Prefix}{name}";
        }

        /// <summary>
        /// Adds the entity <c>&lt;namespace&gt;.&lt;prefix&gt;&lt;name&gt;</c> (<see cref="IdOf"/>) with its
        /// key and its scope, and answers the builder of its further members.
        /// </summary>
        /// <param name="name">The name the service keeps of the entity, without the prefix: lower-case letters, digits and <c>_</c>, further segments separated by <c>.</c>.</param>
        /// <param name="collection">The collection the entity's rows are stored in: not blank, without <c>$</c>, and not one that starts with <c>system.</c>. It is no part of what is published, nor of the revision.</param>
        /// <param name="displayName">What a user reads for the entity.</param>
        /// <param name="description">What the entity is.</param>
        /// <param name="scopeStorageName">The stored name of the organisation id of a row.</param>
        /// <param name="database">The database of the collection, where it is not the service's own: a name without <c>/</c>, <c>\</c>, <c>.</c>, <c>"</c>, <c>$</c> and a space. The engine leaves an entity out whose collection or database is none of that.</param>
        /// <exception cref="ArgumentException">The set already has an entity of that name.</exception>
        public DynamicTypeBuilder Entity(string name, string collection, string? displayName = null, string? description = null, string scopeStorageName = "OrganizationId", string? database = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);

            return EntityWithId(IdOf(name), collection, displayName, description, scopeStorageName, database);
        }

        /// <summary>
        /// Adds an entity under an id written out, for a service that keeps the whole id of a
        /// definition; everything else is as in <see cref="Entity"/>. The id is taken as it is:
        /// the engine leaves an entity out whose id is not under the service's namespace
        /// (<c>dynamic-id-invalid</c>) or whose name does not start with the prefix
        /// (<c>dynamic-entity-prefix-missing</c>), so a service that can hand over the name
        /// uses <see cref="Entity"/>.
        /// </summary>
        /// <param name="id">The whole id, <c>&lt;namespace&gt;.&lt;prefix&gt;&lt;rest&gt;</c>.</param>
        /// <param name="collection">The collection the entity's rows are stored in.</param>
        /// <param name="displayName">What a user reads for the entity.</param>
        /// <param name="description">What the entity is.</param>
        /// <param name="scopeStorageName">The stored name of the organisation id of a row.</param>
        /// <param name="database">The database of the collection, where it is not the service's own.</param>
        /// <exception cref="ArgumentException">The set already has an entity of that id.</exception>
        public DynamicTypeBuilder EntityWithId(string id, string collection, string? displayName = null, string? description = null, string scopeStorageName = "OrganizationId", string? database = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
            ArgumentException.ThrowIfNullOrWhiteSpace(collection);

            var entity = Add(new DynamicTypeBuilder(id, entity: true, displayName, description));

            storage[entity.Id] = new EntityStorage(collection, database);

            return entity
                .Member("id", Kind.Guid, storageName: "_id", nullable: false)
                .Member("organizationId", Kind.Guid, storageName: scopeStorageName, nullable: false);
        }

        /// <summary>
        /// Adds the structural type <c>t_&lt;name&gt;</c>, which an entity of the set holds as an
        /// object or as the element of an array, and answers the builder of its members.
        /// </summary>
        /// <param name="name">The part of the id after <c>t_</c>.</param>
        /// <param name="description">What the type is.</param>
        /// <exception cref="ArgumentException">The set already has a type of that name.</exception>
        public DynamicTypeBuilder Type(string name, string? description = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);

            return Add(new DynamicTypeBuilder("t_" + name, entity: false, displayName: null, description));
        }

        /// <summary>The set as the source answers it.</summary>
        public DynamicEntitySet Build()
        {
            var types = new SortedDictionary<string, OxSchemaType>(StringComparer.Ordinal);

            foreach (var (id, entry) in entries)
                types[id] = entry.Build();

            return new DynamicEntitySet(
                JsonSerializer.SerializeToElement(types, OxSchemaJson.Canonical),
                new Dictionary<string, EntityStorage>(storage, StringComparer.Ordinal));
        }

        private DynamicTypeBuilder Add(DynamicTypeBuilder entry)
        {
            if (!entries.TryAdd(entry.Id, entry))
                throw new ArgumentException($"The set already has an entry '{entry.Id}'.", nameof(entry));

            return entry;
        }
    }

    /// <summary>
    /// The members of one entry of a <see cref="DynamicEntitySetBuilder"/>: an entity or a
    /// structural type. They are written in the order they are added, the query engine keeps
    /// that order (it is the order a reader shows them in), and it is part of the revision of
    /// the set like every storage name: a source adds the members of an entry in the same order
    /// every time it reads the set, or the same definitions answer another revision.
    /// </summary>
    public sealed class DynamicTypeBuilder
    {
        private readonly bool entity;
        private readonly string? displayName;
        private readonly string? description;
        private readonly List<OxSchemaProperty> members = [];

        internal DynamicTypeBuilder(string id, bool entity, string? displayName, string? description)
        {
            Id = id;
            this.entity = entity;
            this.displayName = displayName;
            this.description = description;
        }

        /// <summary>The id of the entry in the set: an entity id, or <c>t_&lt;name&gt;</c>.</summary>
        public string Id { get; }

        /// <summary>
        /// Adds a member of a kind that needs no type: <c>string</c>, <c>long</c>, <c>decimal</c>,
        /// <c>bool</c>, <c>date</c>, <c>dateTime</c>, <c>guid</c> or <c>unknown</c>.
        /// <para>
        /// A <c>date</c> is a day of the calendar, and the engine reads it as a BSON date at
        /// 00:00:00.000 UTC of that day: whatever writes the rows stores it so, or the member is
        /// a <c>dateTime</c>. A row stored at another time of day is not matched by its day.
        /// </para>
        /// </summary>
        /// <param name="name">The member as a query names it.</param>
        /// <param name="kind">The kind of its value.</param>
        /// <param name="storageName">The member as it is stored; the name itself when null. Without <c>.</c>, <c>$</c>, <c>*</c> and <c>#</c>, and not starting with <c>__</c>, under which the engine keeps fields of its own.</param>
        /// <param name="nullable">Whether a row may be without a value.</param>
        /// <param name="displayName">What a user reads for the member.</param>
        /// <param name="description">What the member is.</param>
        /// <param name="deprecated">Set for a member that stays declared and should no longer be used; a reader is told what replaces it.</param>
        public DynamicTypeBuilder Member(string name, Kind kind, string? storageName = null, bool nullable = true, string? displayName = null, string? description = null, OxSchemaDeprecation? deprecated = null) =>
            Add(name, storageName, nullable, displayName, description, deprecated, Kinds.NameOf(kind), type: null, of: null);

        /// <summary>Adds a member that holds one object of a structural type of the same set.</summary>
        /// <param name="name">The member as a query names it.</param>
        /// <param name="type">The structural type, from <see cref="DynamicEntitySetBuilder.Type"/>.</param>
        /// <param name="storageName">The member as it is stored; the name itself when null.</param>
        /// <param name="nullable">Whether a row may be without a value.</param>
        /// <param name="displayName">What a user reads for the member.</param>
        /// <param name="description">What the member is.</param>
        /// <param name="deprecated">Set for a member that stays declared and should no longer be used; a reader is told what replaces it.</param>
        public DynamicTypeBuilder Object(string name, DynamicTypeBuilder type, string? storageName = null, bool nullable = true, string? displayName = null, string? description = null, OxSchemaDeprecation? deprecated = null)
        {
            ArgumentNullException.ThrowIfNull(type);

            return Add(name, storageName, nullable, displayName, description, deprecated, Kinds.NameOf(Kind.Object), Pointer(type), of: null);
        }

        /// <summary>Adds a member that holds a list of values of one kind that needs no type; a <c>date</c> element is stored like a <c>date</c> member.</summary>
        /// <param name="name">The member as a query names it.</param>
        /// <param name="of">The kind of an element.</param>
        /// <param name="storageName">The member as it is stored; the name itself when null.</param>
        /// <param name="nullable">Whether a row may be without the list.</param>
        /// <param name="displayName">What a user reads for the member.</param>
        /// <param name="description">What the member is.</param>
        /// <param name="deprecated">Set for a member that stays declared and should no longer be used; a reader is told what replaces it.</param>
        public DynamicTypeBuilder Array(string name, Kind of, string? storageName = null, bool nullable = true, string? displayName = null, string? description = null, OxSchemaDeprecation? deprecated = null) =>
            Add(name, storageName, nullable, displayName, description, deprecated, Kinds.NameOf(Kind.Array), type: null, new OxSchemaProperty { Kind = Kinds.NameOf(of) });

        /// <summary>Adds a member that holds a list of objects of a structural type of the same set.</summary>
        /// <param name="name">The member as a query names it.</param>
        /// <param name="of">The structural type of an element, from <see cref="DynamicEntitySetBuilder.Type"/>.</param>
        /// <param name="storageName">The member as it is stored; the name itself when null.</param>
        /// <param name="nullable">Whether a row may be without the list.</param>
        /// <param name="displayName">What a user reads for the member.</param>
        /// <param name="description">What the member is.</param>
        /// <param name="deprecated">Set for a member that stays declared and should no longer be used; a reader is told what replaces it.</param>
        public DynamicTypeBuilder Array(string name, DynamicTypeBuilder of, string? storageName = null, bool nullable = true, string? displayName = null, string? description = null, OxSchemaDeprecation? deprecated = null)
        {
            ArgumentNullException.ThrowIfNull(of);

            return Add(name, storageName, nullable, displayName, description, deprecated, Kinds.NameOf(Kind.Array), type: null, new OxSchemaProperty { Kind = Kinds.NameOf(Kind.Object), Type = Pointer(of) });
        }

        internal OxSchemaType Build() => new()
        {
            DisplayName = displayName,
            Description = description,
            Entity = entity,
            Properties = [.. members],
        };

        private static string Pointer(DynamicTypeBuilder type) => "#/types/" + type.Id;

        private DynamicTypeBuilder Add(string name, string? storageName, bool nullable, string? displayName, string? description, OxSchemaDeprecation? deprecated, string kind, string? type, OxSchemaProperty? of)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);

            members.Add(new OxSchemaProperty
            {
                Name = name,
                StorageName = storageName ?? name,
                Kind = kind,
                Type = type,
                Of = of,
                Nullable = nullable,
                DisplayName = displayName,
                Description = description,
                Deprecated = deprecated,
            });

            return this;
        }
    }
}

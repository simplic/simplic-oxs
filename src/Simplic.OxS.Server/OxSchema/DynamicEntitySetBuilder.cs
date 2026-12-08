using System.Text.Json;
using OxQL.Model;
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
    /// The builder writes; it does not judge. What the engine does not accept of a set (a kind a
    /// dynamic entity cannot have, a name that is no member name, a type that holds itself) it
    /// leaves out with a finding when it composes the set
    /// (<see cref="DynamicEntityComposer.Compose"/>), and a service that composes when a
    /// definition is saved refuses there.
    /// </para>
    /// </summary>
    public sealed class DynamicEntitySetBuilder
    {
        private readonly string @namespace;
        private readonly SortedDictionary<string, DynamicTypeBuilder> entries = new(StringComparer.Ordinal);
        private readonly Dictionary<string, EntityStorage> storage = new(StringComparer.Ordinal);

        /// <summary>A set under the service's namespace (<c>Bootstrap.ConfigureDynamicEntities</c>).</summary>
        /// <param name="namespace">The first segment of every entity id of the set.</param>
        public DynamicEntitySetBuilder(string @namespace)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(@namespace);

            this.@namespace = @namespace;
        }

        /// <summary>
        /// Adds the entity <c>&lt;namespace&gt;.&lt;name&gt;</c> with its key and its scope, and
        /// answers the builder of its further members.
        /// </summary>
        /// <param name="name">The part of the id after the namespace: lower-case letters, digits and <c>_</c>, segments separated by <c>.</c>.</param>
        /// <param name="collection">The collection the entity's rows are stored in.</param>
        /// <param name="displayName">What a user reads for the entity.</param>
        /// <param name="description">What the entity is.</param>
        /// <param name="scopeStorageName">The stored name of the organisation id of a row.</param>
        /// <param name="database">The database of the collection, where it is not the service's own.</param>
        /// <exception cref="ArgumentException">The set already has an entity of that name.</exception>
        public DynamicTypeBuilder Entity(string name, string collection, string? displayName = null, string? description = null, string scopeStorageName = "OrganizationId", string? database = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentException.ThrowIfNullOrWhiteSpace(collection);

            var entity = Add(new DynamicTypeBuilder($"{@namespace}.{name}", entity: true, displayName, description));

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

    /// <summary>The members of one entry of a <see cref="DynamicEntitySetBuilder"/>: an entity or a structural type.</summary>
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
        /// <c>bool</c>, <c>dateTime</c>, <c>guid</c> or <c>unknown</c>.
        /// </summary>
        /// <param name="name">The member as a query names it.</param>
        /// <param name="kind">The kind of its value.</param>
        /// <param name="storageName">The member as it is stored; the name itself when null.</param>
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

        /// <summary>Adds a member that holds a list of values of one kind that needs no type.</summary>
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

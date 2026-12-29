using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Simplic.OxS.Server.OxSchema
{
    /// <summary>
    /// What the schema document says of a service that has dynamic entities: entities its users
    /// define at run time, per organisation. Their ids are
    /// <c>&lt;namespace&gt;.&lt;prefix&gt;&lt;rest&gt;</c>, which no entity the service declares in code
    /// has. They are not in the document's <c>types</c>; <c>GET /schema/entities</c> answers the
    /// calling organisation's.
    /// </summary>
    public sealed record OxSchemaDynamicEntities
    {
        /// <summary>The first segment of every dynamic entity id of the service, e.g. <c>analytics</c> in <c>analytics.ds_trip_cost</c>.</summary>
        [JsonPropertyOrder(0)]
        public required string Namespace { get; init; }

        /// <summary>
        /// What the name of every dynamic entity of the service starts with, e.g. <c>ds_</c> in <c>analytics.ds_trip_cost</c>: a lower-case
        /// letter followed by lower-case letters, digits and <c>_</c>, at most 16 characters. No entity the service declares in code has a
        /// name under the namespace that starts with it, so an id that starts with <c>&lt;namespace&gt;.&lt;prefix&gt;</c> is a dynamic entity's.
        /// </summary>
        [JsonPropertyOrder(1)]
        public required string Prefix { get; init; }
    }

    /// <summary>
    /// The dynamic entities of one organisation, as <c>GET /schema/entities</c> answers them: pool
    /// entries in the format of the schema document, for the entities the organisation's users
    /// defined and the structural types those hold.
    /// </summary>
    public sealed record OxSchemaEntitySet
    {
        /// <summary>The format version of the entries: the schema document's.</summary>
        [JsonPropertyOrder(0)]
        public string SchemaVersion { get; init; } = OxSchemaDocument.CurrentSchemaVersion;

        /// <summary><c>sha256:</c> plus the digest of the value of <c>types</c> as it is served. An explain answer names it as <c>revision.entities</c>.</summary>
        [JsonPropertyOrder(1)]
        public required string Revision { get; init; }

        /// <summary>The entries keyed by id, ordinally sorted: an entity under the service's namespace with the prefix of its dynamic entities (<c>&lt;namespace&gt;.&lt;prefix&gt;&lt;rest&gt;</c>), a structural type as <c>t_&lt;name&gt;</c>. Empty for an organisation that defines none.</summary>
        [JsonPropertyOrder(2)]
        public required ImmutableSortedDictionary<string, OxSchemaType> Types { get; init; }
    }
}

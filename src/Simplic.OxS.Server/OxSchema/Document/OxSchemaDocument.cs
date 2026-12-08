using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Simplic.OxS.Server.OxSchema
{
    /// <summary>
    /// The schema document a service publishes under <c>GET /schema</c>: the entities a query can
    /// read, every type reachable from them, and the limits a query is checked against.
    /// </summary>
    /// <remarks>
    /// Member order is inside <see cref="Revision"/>, so every record in this folder orders its
    /// members explicitly. The summaries of these records are the descriptions of the models in a
    /// service's OpenAPI document: they speak of the wire, not of this code.
    /// </remarks>
    public sealed record OxSchemaDocument
    {
        /// <summary>
        /// The format version this package produces. An additive change bumps the minor; a change
        /// a consumer could read wrong bumps the major, which consumers refuse.
        /// </summary>
        public const string CurrentSchemaVersion = "1.1";

        /// <summary>The format version of this document.</summary>
        [JsonPropertyOrder(0)]
        public string SchemaVersion { get; init; } = CurrentSchemaVersion;

        /// <summary>The service name, lower-case.</summary>
        [JsonPropertyOrder(1)]
        public required string Service { get; init; }

        /// <summary>The two segments of the service's API base path.</summary>
        [JsonPropertyOrder(2)]
        public required OxSchemaApi Api { get; init; }

        /// <summary><c>sha256:</c> plus the digest of the canonical form with this member absent. It names the content of the document.</summary>
        /// <remarks>Null only during the build.</remarks>
        [JsonPropertyOrder(3)]
        public string? Revision { get; init; }

        /// <summary>The limits the query engine enforces on a request.</summary>
        [JsonPropertyOrder(4)]
        public required OxSchemaLimits Limits { get; init; }

        /// <summary>
        /// Present on a service that has dynamic entities, which its users define at run time per organisation, and absent on
        /// every other. Those entities are not in <c>types</c>: <c>GET /schema/entities</c> answers the calling organisation's.
        /// </summary>
        [JsonPropertyOrder(5)]
        public OxSchemaDynamicEntities? DynamicEntities { get; init; }

        /// <summary>What the build could not describe. Absent on a clean build, so an incomplete document is distinguishable from an empty service.</summary>
        [JsonPropertyOrder(6)]
        public IReadOnlyList<OxSchemaDiagnostic>? Diagnostics { get; init; }

        /// <summary>The type pool, entities and structural types in one map keyed by id. The ordinal sort is a rule of the canonical form.</summary>
        [JsonPropertyOrder(7)]
        public required ImmutableSortedDictionary<string, OxSchemaType> Types { get; init; }
    }

    /// <summary>The API base path of a service, as the two segments it is composed from: <c>/&lt;name&gt;/&lt;version&gt;</c>.</summary>
    public sealed record OxSchemaApi
    {
        /// <summary>The first segment, e.g. <c>vehicle-api</c>.</summary>
        [JsonPropertyOrder(0)]
        public required string Name { get; init; }

        /// <summary>The second segment verbatim, e.g. <c>v2</c>.</summary>
        [JsonPropertyOrder(1)]
        public required string Version { get; init; }
    }

    /// <summary>The limits a request has to respect before it is submitted, each read from the query engine that enforces it.</summary>
    public sealed record OxSchemaLimits
    {
        /// <summary>The largest page a request may ask for.</summary>
        [JsonPropertyOrder(0)]
        public required int MaxPageSize { get; init; }

        /// <summary>The page size a request that names none gets.</summary>
        [JsonPropertyOrder(1)]
        public required int DefaultPageSize { get; init; }

        /// <summary>The longest pipeline the engine accepts, counting every stage.</summary>
        [JsonPropertyOrder(2)]
        public required int MaxPipelineStages { get; init; }

        /// <summary>How many lookup stages one pipeline may carry.</summary>
        [JsonPropertyOrder(3)]
        public required int MaxLookupStages { get; init; }

        /// <summary>How many unwind stages one pipeline may carry.</summary>
        [JsonPropertyOrder(4)]
        public required int MaxUnwindStages { get; init; }

        /// <summary>How many fields one group stage may carry.</summary>
        [JsonPropertyOrder(5)]
        public required int MaxGroupFields { get; init; }

        /// <summary>How many fields one projection may name.</summary>
        [JsonPropertyOrder(6)]
        public required int MaxProjectionFields { get; init; }

        /// <summary>The longest regex pattern a filter operand may carry, in characters.</summary>
        [JsonPropertyOrder(7)]
        public required int RegexMaxLength { get; init; }

        /// <summary>
        /// The largest <c>offset</c> a page may skip to; beyond it the caller pages by cursor.
        /// A grid decides where its jump stops on this.
        /// </summary>
        [JsonPropertyOrder(8)]
        public required int MaxOffset { get; init; }

        /// <summary>How many resolve stages one pipeline may carry.</summary>
        [JsonPropertyOrder(9)]
        public required int MaxResolveStages { get; init; }

        /// <summary>The most queries one batch may carry.</summary>
        [JsonPropertyOrder(10)]
        public required int MaxBatchQueries { get; init; }

        /// <summary>The most rows one lookup returns per parent.</summary>
        [JsonPropertyOrder(11)]
        public required int MaxLookupLimit { get; init; }

        /// <summary>How many stages a keyed fetch may continue on the service that owns its target (format 1.1).</summary>
        [JsonPropertyOrder(12)]
        public required int MaxContinuedStages { get; init; }

        /// <summary>How many levels an unwind's <c>flatten</c> descends below the unwound element (format 1.1).</summary>
        [JsonPropertyOrder(13)]
        public required int MaxFlattenDepth { get; init; }

        /// <summary>
        /// The page size of a strict report request, which names neither a cursor nor an offset
        /// (format 1.1). Such a request may ask for the larger of this and <see cref="MaxPageSize"/>.
        /// </summary>
        [JsonPropertyOrder(14)]
        public required int MaxReportPageSize { get; init; }
    }

    /// <summary>One thing the build could not describe. Only findings that removed an entity or the whole pool are published; none names a type of the service's code.</summary>
    public sealed record OxSchemaDiagnostic
    {
        /// <summary>A stable kebab-case code, e.g. <c>duplicate-entity-id</c>.</summary>
        [JsonPropertyOrder(0)]
        public required string Code { get; init; }

        /// <summary>What the finding is about, in wire terms: an entity id, a pool id, or <c>entityId#path</c>.</summary>
        [JsonPropertyOrder(1)]
        public required string Target { get; init; }

        /// <summary>One sentence, including what was dropped as a result.</summary>
        [JsonPropertyOrder(2)]
        public required string Detail { get; init; }
    }
}

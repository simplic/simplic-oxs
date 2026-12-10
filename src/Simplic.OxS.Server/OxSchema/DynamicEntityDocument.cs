using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OxQL.Model.Dynamic;

namespace Simplic.OxS.Server.OxSchema
{
    /// <summary>
    /// The answer of <c>GET /schema/entities</c>: the dynamic entities the query engine accepted
    /// for one organisation, as <c>{ "schemaVersion", "revision", "types" }</c>. <c>types</c> is
    /// the engine's canonical text of the accepted set, byte for byte, and <c>revision</c> the
    /// digest of that text: the value an explain answer names under <c>revision.entities</c>.
    /// </summary>
    public static class DynamicEntityDocument
    {
        /// <summary>The <c>types</c> of an organisation that has no dynamic entity.</summary>
        public const string NoTypes = "{}";

        /// <summary>The revision of an organisation that has no dynamic entity: the digest of <see cref="NoTypes"/>.</summary>
        public static readonly string NoTypesRevision = RevisionOf(NoTypes);

        /// <summary>The body, its entity tag and the revision it carries.</summary>
        public sealed record Result(byte[] Body, string ETag, string Revision);

        /// <summary><c>sha256:</c> plus the digest of a <c>types</c> text, as the query engine names an accepted set.</summary>
        public static string RevisionOf(string types) =>
            "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(types)));

        /// <summary>
        /// Builds the body from what the engine composed for the organisation; from nothing
        /// (<paramref name="composition"/> null) for an organisation that defines no entity.
        /// </summary>
        public static Result Build(DynamicEntityComposition? composition)
        {
            var types = composition?.Types ?? NoTypes;
            var revision = composition?.Revision ?? NoTypesRevision;

            using var buffer = new MemoryStream(types.Length + 128);

            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                writer.WriteString("schemaVersion", OxSchemaDocument.CurrentSchemaVersion);
                writer.WriteString("revision", revision);
                writer.WritePropertyName("types");

                // The engine's text as it is: the revision is the digest of exactly these bytes.
                writer.WriteRawValue(types, skipInputValidation: true);
                writer.WriteEndObject();
            }

            var body = buffer.ToArray();

            return new Result(body, "\"" + Convert.ToHexStringLower(SHA256.HashData(body)) + "\"", revision);
        }
    }
}

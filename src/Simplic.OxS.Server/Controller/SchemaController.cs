using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using OxQL.AspNetCore.Dynamic;
using OxQL.Model.Addon;
using OxQL.Model.Dynamic;
using Simplic.OxS.Server.Extensions;
using Simplic.OxS.Server.OxQL;
using Simplic.OxS.Server.OxSchema;

namespace Simplic.OxS.Server.Controller
{
    /// <summary>
    /// Serves the schema document under <c>GET /schema</c>, the organisation's addon
    /// definitions under <c>GET /schema/addons</c> and, on a service that has dynamic entities,
    /// the organisation's under <c>GET /schema/entities</c>. The document is
    /// organisation-independent and anonymous unless the host requires authorization for it
    /// (<see cref="OxSchemaBuildOptions.RequireAuthorization"/>); the definitions and the
    /// dynamic entities are per organisation and need the caller's.
    /// <para>
    /// Both bodies are written in the content coding the caller accepts (<c>Accept-Encoding</c>:
    /// Brotli, else gzip; none without the header), the document from a body coded once.
    /// </para>
    /// <para>
    /// What the OpenAPI document shows of a route is what its attributes say: the summary, the
    /// description, every status it answers (<see cref="DescribedRouteAttribute"/>). The format
    /// of the document is described in one place, which the descriptions point to.
    /// </para>
    /// <para>
    /// The document needs no database, so the controller asks for the addon definitions only
    /// where they are served. A host that is configured with none (no <c>MongoDB</c> section)
    /// serves the document and answers the definitions 404 with a problem that says so.
    /// </para>
    /// </summary>
    [ApiController]
    [Route("/schema")]
    public sealed class SchemaController : OxSController
    {
        /// <summary>What the problem of <c>GET /schema/addons</c> says on a host that is configured with no database.</summary>
        internal const string NoDatabase = "This service holds no addon definitions: it is configured with no database (the MongoDB section).";

        /// <summary>What the problem of <c>GET /schema/entities</c> says where the route is mapped on a host that has no dynamic entities.</summary>
        internal const string NoDynamicEntities = "This service has no dynamic entities.";

        private readonly OxSchemaRegistry registry;
        private readonly IAddonDefinitionSource? addons;
        private readonly IRequestContext requestContext;

        /// <summary>The controller as a host creates it: the addon definitions are asked of the request's services, by the route that serves them.</summary>
        /// <param name="registry">The schema of the host.</param>
        /// <param name="requestContext">The request's context.</param>
        [ActivatorUtilitiesConstructor]
        public SchemaController(OxSchemaRegistry registry, IRequestContext requestContext)
        {
            this.registry = registry;
            this.requestContext = requestContext;
        }

        /// <summary>The controller over a given source of addon definitions.</summary>
        /// <param name="registry">The schema of the host.</param>
        /// <param name="addons">The addon definitions <c>GET /schema/addons</c> serves.</param>
        /// <param name="requestContext">The request's context.</param>
        public SchemaController(OxSchemaRegistry registry, IAddonDefinitionSource addons, IRequestContext requestContext)
            : this(registry, requestContext)
        {
            this.addons = addons;
        }

        /// <summary>The address of the description of the schema document's format.</summary>
        internal const string Documentation = "https://github.com/simplic/simplic-oxs/blob/master/OX_SCHEMA.md";

        private const string Json = "application/json";

        private const string ProblemJson = "application/problem+json";

        /// <summary>The Ox schema document of this service.</summary>
        /// <param name="ct">Ends the request when the caller gives up.</param>
        [HttpGet]
        [AllowAnonymous]
        [OxSchemaAuthorization]
        [EndpointSummary("The Ox schema document of this service.")]
        [EndpointDescription(
            "Describes the entities of this service a query can read: their types, keys, references and REST operations, and the limits a query is checked against. "
            + "The document is the same for every organisation and does not change while the service runs; `revision` and the `ETag` name its content. "
            + "Anonymous unless the service requires authorization for it. The format is described in " + Documentation + ".")]
        [DescribedRoute(Conditional = true, AnswerExample = DescribedRouteExamples.Schema)]
        [ProducesResponseType(typeof(OxSchemaDocument), StatusCodes.Status200OK, Json, Description = "The document.")]
        [ProducesResponseType(StatusCodes.Status304NotModified, Description = "The document the caller holds (`If-None-Match`) is the current one.")]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, ProblemJson, Description = "The service requires authorization for the document and the request carries no credentials.")]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, ProblemJson, Description = "The service requires authorization for the document and the caller may not read it.")]
        public IActionResult Get(CancellationToken ct) =>
            Serve(registry.Body, registry.ETag, Revalidated, registry.Coded);

        /// <summary>The addon definitions of the caller's organisation, per entity that takes them.</summary>
        /// <param name="ct">Ends the request when the caller gives up.</param>
        [HttpGet("addons")]
        [Authorize]
        [EndpointSummary("The addon definitions of the caller's organisation, per entity that takes them.")]
        [EndpointDescription(
            "Answers one list per entity of this service that takes addon definitions, keyed by entity id: an entity that is declared extendable and has an `addon` member. "
            + "A list holds the organisation's addon definitions as property descriptors in the schema document's format, "
            + "which are the properties of the entity's `addon` member. An entity without definitions has an empty list. The format is described in " + Documentation + ".")]
        [DescribedRoute(Conditional = true, AnswerExample = DescribedRouteExamples.SchemaAddons)]
        [ProducesResponseType(typeof(IDictionary<string, IReadOnlyList<OxSchemaProperty>>), StatusCodes.Status200OK, Json, Description = "The definitions per entity id.")]
        [ProducesResponseType(StatusCodes.Status304NotModified, Description = "The lists the caller holds (`If-None-Match`) are the current ones.")]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, ProblemJson, Description = "The request carries no credentials.")]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, ProblemJson, Description = "The request belongs to no organisation.")]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, ProblemJson, Description = "The service is configured with no database, so it holds no addon definitions.")]
        public async Task<IActionResult> GetAddonsAsync(CancellationToken ct)
        {
            if (requestContext.OrganizationId is not { } organisation)
                return StatusCode(StatusCodes.Status403Forbidden);

            if (AddonDefinitions() is not { } source)
                return Problem(detail: NoDatabase, statusCode: StatusCodes.Status404NotFound, title: "Not Found");

            var result = await AddonDescriptors.BuildAsync(registry.Model, source, organisation, ct);

            return Serve(result.Body, result.ETag, AskedEveryTime);
        }

        /// <summary>The dynamic entities of the caller's organisation.</summary>
        /// <param name="ct">Ends the request when the caller gives up.</param>
        [HttpGet("entities")]
        [Authorize]
        [EndpointSummary("The dynamic entities of the caller's organisation.")]
        [EndpointDescription(
            "Answers the entities the users of the caller's organisation defined at run time, and the structural types those entities hold, as pool entries in the schema document's format: "
            + "what a query can read of them, under the ids a query names them by. They are not in the schema document, which is the same for every organisation; "
            + "an organisation that defines none gets an empty `types`. `revision` names the content of `types`, and an explain answer names the same value as `revision.entities`, "
            + "so a caller that holds another revision reads the route again. The route exists on a service whose schema document carries `dynamicEntities`. The format is described in " + Documentation + ".")]
        [DescribedRoute(Conditional = true, AnswerExample = DescribedRouteExamples.SchemaEntities)]
        [ProducesResponseType(typeof(OxSchemaEntitySet), StatusCodes.Status200OK, Json, Description = "The organisation's dynamic entities.")]
        [ProducesResponseType(StatusCodes.Status304NotModified, Description = "The answer the caller holds (`If-None-Match`) is the current one.")]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, ProblemJson, Description = "The request carries no credentials.")]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, ProblemJson, Description = "The request belongs to no organisation.")]
        public async Task<IActionResult> GetEntitiesAsync(CancellationToken ct)
        {
            if (requestContext.OrganizationId is not { } organisation)
                return StatusCode(StatusCodes.Status403Forbidden);

            // A host maps the route only where it registered both (Bootstrap.ConfigureDynamicEntities).
            if (HttpContext.RequestServices.GetService<DynamicEntityModels>() is not { } models
                || HttpContext.RequestServices.GetService<IDynamicEntitySource>() is not { } source)
                return Problem(detail: NoDynamicEntities, statusCode: StatusCodes.Status404NotFound, title: "Not Found");

            // The composition the organisation's queries bind against, so the revision here is the one explain names.
            var result = DynamicEntityDocument.Build(await models.ForAsync(source, organisation, ct));

            return Serve(result.Body, result.ETag, AskedEveryTime);
        }

        /// <summary>
        /// The source of the addon definitions, or null on a host that is configured with no
        /// database: there the host registers <see cref="NoDatabaseAddonDefinitionSource"/>.
        /// </summary>
        private IAddonDefinitionSource? AddonDefinitions() =>
            (addons ?? HttpContext.RequestServices.GetRequiredService<IAddonDefinitionSource>()) is var source and not NoDatabaseAddonDefinitionSource
                ? source
                : null;

        /// <summary>
        /// What a cache may do with the document, which does not change while the service
        /// runs: keep it for its caller, and ask once it holds it to be stale.
        /// </summary>
        private const string Revalidated = "private, must-revalidate";

        /// <summary>
        /// What a cache may do with an answer that is an organisation's and changes while the
        /// service runs (the addon definitions, the dynamic entities): keep it, and never reuse
        /// it without asking. <c>must-revalidate</c> alone binds a cache only once the answer is
        /// stale, and an answer without a lifetime is fresh for as long as the cache guesses.
        /// </summary>
        private const string AskedEveryTime = "private, no-cache";

        /// <summary>Answers a finished body, or 304 to a caller that holds it (<c>If-None-Match</c>).</summary>
        /// <param name="body">The body.</param>
        /// <param name="etag">Its entity tag, quoted.</param>
        /// <param name="cacheControl">What a cache may do with the answer.</param>
        /// <param name="coded">The body in a content coding, where it is held coded.</param>
        private IActionResult Serve(byte[] body, string etag, string cacheControl, Func<string, byte[]>? coded = null)
        {
            var tag = new EntityTagHeaderValue(etag);

            Response.Headers.CacheControl = cacheControl;
            Response.Headers.ETag = etag;

            // Weak comparison, as If-None-Match requires: a proxy may weaken the tag and it must still match.
            if (Request.GetTypedHeaders().IfNoneMatch.Any(candidate => candidate.Equals(EntityTagHeaderValue.Any) || candidate.Compare(tag, useStrongComparison: false)))
            {
                // What the 200 would carry: the body is written in the coding the caller accepts,
                // and a cache that stores the answer per coding has to hear it here as well.
                Response.Headers.Append(HeaderNames.Vary, HeaderNames.AcceptEncoding);

                return StatusCode(StatusCodes.Status304NotModified);
            }

            return new CodedJson(body, coded);
        }

        /// <summary>
        /// A finished JSON body, written in the content coding the caller accepts
        /// (<c>Accept-Encoding</c>: Brotli, else gzip; as it is without the header or below a kilobyte).
        /// </summary>
        private sealed class CodedJson(byte[] body, Func<string, byte[]>? coded) : FileContentResult(body, "application/json")
        {
            public override Task ExecuteResultAsync(ActionContext context)
            {
                context.HttpContext.Response.StatusCode = StatusCodes.Status200OK;

                return global::OxQL.AspNetCore.Models.WireCompression.WriteJsonAsync(context.HttpContext.Response, FileContents, coded);
            }
        }
    }
}

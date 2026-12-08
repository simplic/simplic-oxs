using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OxQL.Core.Binding;
using OxQL.Core.Engine;
using OxQL.Core.Models;
using OxQL.Model.Dynamic;
using Simplic.OxS.Server.Abac;
using Simplic.OxS.Server.Extensions;
using Simplic.OxS.Server.Hosting.Test.Fixtures;
using Simplic.OxS.Server.OxSchema;

namespace Simplic.OxS.Server.Hosting.Test
{
    /// <summary>
    /// A service with dynamic entities (<c>Bootstrap.ConfigureDynamicEntities</c>): its schema
    /// document says so, <c>GET /schema/entities</c> answers an organisation's, and a contract 2
    /// query reaches the engine with the model composed for the caller's organisation. A service
    /// that names no source has neither the member nor the route.
    /// </summary>
    public sealed class BootstrapDynamicEntityTests
    {
        private const string Entities = "/gauge-api/v1/schema/entities";

        private static readonly Guid Other = Guid.Parse("b7f3c1d2-4e5a-4f60-8a9b-1c2d3e4f5a6b");

        /// <summary>Keeps the context of every query that reached the engine and answers a row.</summary>
        private sealed class ContextEngine : IQueryEngine
        {
            public List<RequestContext> Contexts { get; } = [];

            public Task<QueryOutcome> ExecuteAsync(QueryRequest request, RequestContext context, CancellationToken cancellationToken = default)
            {
                Contexts.Add(context);

                return Task.FromResult(QueryOutcome.Of(new QueryResult { Items = [new JsonObject { ["entity"] = request.EntityType }], PageInfo = new PageInfo { HasNextPage = false } }));
            }

            public Task<ExplainOutcome> ExplainAsync(ExplainRequest request, RequestContext context, CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();
        }

        private static async Task<IHost> StartAsync<TStartup>(GaugeDefinitions definitions, CapturedLog? log = null, IQueryEngine? engine = null, bool abac = false)
            where TStartup : Bootstrap
        {
            var host = BootstrapHost.Build<TStartup>(log, "Production", services =>
            {
                new AnsweringEngine().Register(services);
                services.AddSingleton(definitions);

                if (engine is not null)
                    services.AddSingleton(engine);

                if (abac)
                    services.AddAbacRuntime(new ConfigurationBuilder().Build());
            });

            await host.StartAsync();

            return host;
        }

        private static HttpRequestMessage AsUser(HttpRequestMessage message, Guid? organisation)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Callers.Bearer(organisation));

            return message;
        }

        private static HttpRequestMessage Get(string path, Guid? organisation = null, bool anyOrganisation = true) =>
            AsUser(new HttpRequestMessage(HttpMethod.Get, path), anyOrganisation ? organisation ?? Callers.Organisation : null);

        private static string Digest(string text) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        /// <summary>The value of <c>types</c> as the bytes of an answer of the route carry it.</summary>
        private static string TypesOf(string body, string revision)
        {
            var head = $$"""{"schemaVersion":"{{OxSchemaDocument.CurrentSchemaVersion}}","revision":"{{revision}}","types":""";

            body.Should().StartWith(head).And.EndWith("}");

            return body[head.Length..^1];
        }

        private static async Task<(string Body, string Revision, string ETag)> ReadAsync(HttpClient client, Guid? organisation = null)
        {
            using var answer = await client.SendAsync(Get(Entities, organisation));

            var body = await answer.Content.ReadAsStringAsync();

            answer.StatusCode.Should().Be(HttpStatusCode.OK, body);
            answer.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
            answer.Headers.CacheControl!.ToString().Should().Be("must-revalidate, private");

            return (body, JsonNode.Parse(body)!["revision"]!.GetValue<string>(), answer.Headers.ETag!.Tag);
        }

        [Fact]
        public async Task TheDocument_SaysThatTheServiceHasDynamicEntities_AndKeepsThemOutOfItsTypes()
        {
            var definitions = new GaugeDefinitions().Define(Callers.Organisation, "v1", GaugeDefinitions.Readings());

            using var host = await StartAsync<GaugeStartup>(definitions);
            using var client = host.GetTestClient();

            var text = await client.GetStringAsync("/gauge-api/v1/schema");
            var document = JsonNode.Parse(text)!.AsObject();

            document.Select(member => member.Key).Should().Equal("schemaVersion", "service", "api", "revision", "limits", "dynamicEntities", "types");
            document["dynamicEntities"]!.ToJsonString().Should().Be("""{"namespace":"gauge"}""");
            document["types"]!.AsObject().Select(type => type.Key).Should().Contain("gauge.station").And.NotContain("gauge.reading");

            // The member is inside the revision, which is verified as section 1.2 says: on the text.
            var revision = document["revision"]!.GetValue<string>();

            Digest(text.Replace($"\"revision\":\"{revision}\",", "", StringComparison.Ordinal)).Should().Be(revision);
            definitions.Reads.Should().Be(0, "the document is the same for every organisation and reads no set");
        }

        [Fact]
        public async Task TheDocumentOfAServiceWithoutDynamicEntities_HasNoSuchMember_AndTheServiceNoSuchRoute()
        {
            using var host = await BootstrapHost.StartAsync<ParcelStartup>(services => new AnsweringEngine().Register(services));
            using var client = host.GetTestClient();

            var document = JsonNode.Parse(await client.GetStringAsync("/parcel-api/v1/schema"))!.AsObject();

            document.Select(member => member.Key).Should().Equal("schemaVersion", "service", "api", "revision", "limits", "types");

            using var answer = await client.SendAsync(Get("/parcel-api/v1/schema/entities"));

            answer.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await OpenApiDocumentTests.DocumentAsync(host))["paths"]!.AsObject().ContainsKey("/schema/entities").Should().BeFalse();
        }

        [Fact]
        public async Task AServiceThatNamesANamespaceAndNoSource_HasNoDynamicEntities()
        {
            using var host = await StartAsync<SourcelessGaugeStartup>(new GaugeDefinitions());
            using var client = host.GetTestClient();

            JsonNode.Parse(await client.GetStringAsync("/gauge-api/v1/schema"))!.AsObject().ContainsKey("dynamicEntities").Should().BeFalse();

            using var answer = await client.SendAsync(Get(Entities));

            answer.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        [Fact]
        public async Task TheEntitiesRoute_AnswersTheOrganisationsSet_InTheEnginesCanonicalText_NamedByItsDigest()
        {
            var definitions = new GaugeDefinitions().Define(Callers.Organisation, "v1", GaugeDefinitions.Readings());

            using var host = await StartAsync<GaugeStartup>(definitions);
            using var client = host.GetTestClient();

            var (body, revision, etag) = await ReadAsync(client);
            var types = TypesOf(body, revision);

            Digest(types).Should().Be(revision, "the revision is the digest of the value of types as it is served");
            etag.Should().Be("\"" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body))) + "\"");
            body.Should().NotContain("gauge_readings", "where the rows are stored is no part of the answer");

            // Every member the format does not have would fail here, and every entry is one of the format.
            var strict = new JsonSerializerOptions(OxSchemaJson.Canonical) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
            var read = JsonSerializer.Deserialize<OxSchemaEntitySet>(body, strict)!;

            read.SchemaVersion.Should().Be(OxSchemaDocument.CurrentSchemaVersion);
            read.Types.Keys.Should().Equal("gauge.reading", "t_position", "t_sample");

            var reading = read.Types["gauge.reading"];

            reading.Entity.Should().BeTrue();
            reading.Queryable.Should().BeTrue();
            reading.Key.Should().Equal("id");
            reading.DisplayName.Should().Be("Reading");

            // As in the document, a storage name is written where it is not the one a reader derives (_id, OrganizationId).
            reading.Properties!.Select(member => $"{member.Name}:{member.StorageName}:{member.Kind}:{member.Nullable}").Should().Equal(
                "id::guid:False", "organizationId::guid:False", "station:station:string:True", "level:level_cm:decimal:True", "count:count:long:True",
                "valid:valid:bool:True", "day:day:dateTime:True", "stationId:station_id:guid:True", "raw:raw:unknown:True", "position:position:object:True",
                "tags:tags:array:True", "samples:samples:array:True");
            reading.Properties!.Single(member => member.Name == "position").Type.Should().Be("#/types/t_position");
            reading.Properties!.Single(member => member.Name == "samples").Of!.Type.Should().Be("#/types/t_sample");
            read.Types["t_sample"].Properties!.Select(member => member.StorageName).Should().Equal("at_utc", "level");

            // Nothing of the set was left out: the builder writes what the engine accepts.
            var log = new CapturedLog();

            using var logged = await StartAsync<GaugeStartup>(definitions, log);
            using var second = logged.GetTestClient();

            (await ReadAsync(second)).Revision.Should().Be(revision, "the same set has the same revision on every instance");
            log.Entries.Should().NotContain(entry => entry.Level >= LogLevel.Warning && entry.Message.Contains("dynamic", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task TheEntitiesRoute_IsAConditionalRead_ThatFollowsTheSet()
        {
            var definitions = new GaugeDefinitions().Define(Callers.Organisation, "v1", GaugeDefinitions.Readings());

            using var host = await StartAsync<GaugeStartup>(definitions);
            using var client = host.GetTestClient();

            var first = await ReadAsync(client);

            using (var held = Get(Entities))
            {
                held.Headers.TryAddWithoutValidation("If-None-Match", first.ETag);

                using var unchanged = await client.SendAsync(held);

                unchanged.StatusCode.Should().Be(HttpStatusCode.NotModified);
                unchanged.Headers.ETag!.Tag.Should().Be(first.ETag);
                (await unchanged.Content.ReadAsByteArrayAsync()).Should().BeEmpty();
            }

            definitions.Reads.Should().Be(1, "the set is read once for as long as its cache key stays");

            // Stored elsewhere: another key, the same entities, the same revision and tag.
            definitions.Define(Callers.Organisation, "v2", GaugeDefinitions.Readings(collection: "gauge_readings_2"));

            (await ReadAsync(client)).Should().Be(first);

            // A member more: another revision, and the tag the caller holds no longer matches.
            definitions.Define(Callers.Organisation, "v3", GaugeDefinitions.Readings(withNote: true));

            using var stale = Get(Entities);

            stale.Headers.TryAddWithoutValidation("If-None-Match", first.ETag);

            using var changed = await client.SendAsync(stale);

            changed.StatusCode.Should().Be(HttpStatusCode.OK);

            var third = JsonNode.Parse(await changed.Content.ReadAsStringAsync())!;

            third["revision"]!.GetValue<string>().Should().NotBe(first.Revision);
            third["types"]!["gauge.reading"]!["properties"]!.AsArray().Select(member => member!["name"]!.GetValue<string>()).Should().Contain("note");
        }

        [Fact]
        public async Task TheEntitiesRoute_AnswersEachOrganisationItsOwn_AndAnEmptySetWhereNoneIsDefined()
        {
            var definitions = new GaugeDefinitions().Define(Callers.Organisation, "v1", GaugeDefinitions.Readings());

            using var host = await StartAsync<GaugeStartup>(definitions);
            using var client = host.GetTestClient();

            var (body, revision, _) = await ReadAsync(client, Other);

            body.Should().Be("{\"schemaVersion\":\"" + OxSchemaDocument.CurrentSchemaVersion + "\",\"revision\":\"" + DynamicEntityDocument.NoTypesRevision + "\",\"types\":{}}");
            revision.Should().Be(Digest("{}"));
            definitions.Reads.Should().Be(0, "an organisation without a cache key has no set to read");

            (await ReadAsync(client)).Revision.Should().NotBe(revision);
        }

        [Fact]
        public async Task TheEntitiesRoute_NeedsACallerOfAnOrganisation()
        {
            using var host = await StartAsync<GaugeStartup>(new GaugeDefinitions());
            using var client = host.GetTestClient();
            using var anonymous = await client.GetAsync(Entities);

            anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

            using var stateless = await client.SendAsync(Get(Entities, anyOrganisation: false));

            stateless.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        [Fact]
        public async Task TheEntitiesRoute_IsDescribedAsAnAuthorizedConditionalRead_WithAnExampleOfItsFormat()
        {
            using var host = await StartAsync<GaugeStartup>(new GaugeDefinitions());

            var document = await OpenApiDocumentTests.DocumentAsync(host, "gauge-api");
            var route = document["paths"]!["/schema/entities"]!.AsObject();

            OpenApiDocumentTests.Keys(route).Should().Equal("get");

            var get = route["get"]!;

            get["summary"]!.GetValue<string>().Should().Be("The dynamic entities of the caller's organisation.");
            get["description"]!.GetValue<string>().Should().Contain("https://github.com/simplic/simplic-oxs/blob/master/OX_SCHEMA.md").And.Contain("`revision.entities`");
            get["parameters"]!.AsArray().Select(parameter => $"{parameter!["in"]!.GetValue<string>()} {parameter["name"]!.GetValue<string>()}").Should().Equal("header If-None-Match");
            get["security"].Should().BeNull("it needs what the document requires of every route");
            OpenApiDocumentTests.Keys(get["responses"]).Should().Equal("200", "304", "401", "403");
            get["responses"]!["200"]!["headers"]!["ETag"].Should().NotBeNull();

            var answer = get["responses"]!["200"]!["content"]!["application/json"]!;

            OpenApiDocumentTests.Reference(answer["schema"]).Should().Be(nameof(OxSchemaEntitySet));

            foreach (var refused in new[] { "401", "403" })
                OpenApiDocumentTests.Keys(get["responses"]![refused]!["content"]).Should().Equal("application/problem+json");

            // The model of the answer is described like the models of the document, member by member.
            var model = document["components"]!["schemas"]![nameof(OxSchemaEntitySet)]!;

            model["description"]!.GetValue<string>().Should().StartWith("The dynamic entities of one organisation, as `GET /schema/entities` answers them");
            OpenApiDocumentTests.Keys(model["properties"]).Should().Equal("schemaVersion", "revision", "types");
            model["properties"]!.AsObject().Where(member => member.Value!["description"] is null).Select(member => member.Key).Should().BeEmpty();

            // The example is a body of the format, in the form the engine writes.
            var strict = new JsonSerializerOptions(OxSchemaJson.Canonical) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
            var example = answer["example"].Deserialize<OxSchemaEntitySet>(strict)!;

            example.Revision.Should().MatchRegex("^sha256:[0-9a-f]{64}$");
            example.Types.Keys.Should().Equal("parcel.route_load", "t_heaviest");
            example.Types["parcel.route_load"].Properties!.Should().OnlyContain(member => member.Nullable != null);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task AContract2Query_ReachesTheEngineWithTheModelOfTheCallersOrganisation(bool abac)
        {
            var definitions = new GaugeDefinitions().Define(Callers.Organisation, "v1", GaugeDefinitions.Readings());
            var engine = new ContextEngine();

            using var host = await StartAsync<GaugeStartup>(definitions, engine: engine, abac: abac);
            using var client = host.GetTestClient();

            async Task QueryAsync(Guid organisation, string? contract)
            {
                using var message = AsUser(new HttpRequestMessage(HttpMethod.Post, "/gauge-api/v1/OxQL/query")
                {
                    Content = new StringContent("""{"entityType":"gauge.reading","pipeline":[]}""", Encoding.UTF8, "application/json"),
                }, organisation);

                if (contract is not null)
                    message.Headers.Add("X-OxQL-Contract", contract);

                using var answer = await client.SendAsync(message);

                answer.StatusCode.Should().Be(HttpStatusCode.OK, await answer.Content.ReadAsStringAsync());
            }

            await QueryAsync(Callers.Organisation, "2");
            await QueryAsync(Other, "2");
            await QueryAsync(Callers.Organisation, null);

            engine.Contexts.Should().HaveCount(3);

            var composed = engine.Contexts[0].Dynamic!;

            composed.Entities.Should().Equal("gauge.reading");
            composed.Model.Entities.Keys.Should().Contain(["gauge.reading", "gauge.station"]);
            composed.Model.Entities["gauge.reading"].Collection.Should().Be("gauge_readings");
            composed.Findings.Should().BeEmpty();
            composed.Revision.Should().Be((await ReadAsync(client)).Revision, "the route publishes the composition the query was bound against");

            engine.Contexts[1].Dynamic.Should().BeNull("another organisation has none of it");
            engine.Contexts[2].Dynamic.Should().BeNull("contract 1 does not see a dynamic entity");
            definitions.Reads.Should().Be(1);

            // With ABAC the engine asks the same policy for a dynamic entity as for any other, by its id.
            (engine.Contexts[0].Access is AbacOxQLAccessPolicy).Should().Be(abac);
        }

        [Fact]
        public async Task TheNamespace_IsTheServicesNameUnlessItNamesAnother()
        {
            var definitions = new GaugeDefinitions().Define(Callers.Organisation, "v1", GaugeDefinitions.Readings("readings"));

            using var host = await StartAsync<NamedGaugeStartup>(definitions);
            using var client = host.GetTestClient();

            JsonNode.Parse(await client.GetStringAsync("/gauge-api/v1/schema"))!["dynamicEntities"]!["namespace"]!.GetValue<string>().Should().Be("readings");
            JsonNode.Parse((await ReadAsync(client)).Body)!["types"]!.AsObject().Select(type => type.Key).Should().Equal("readings.reading", "t_position", "t_sample");
        }

        [Fact]
        public void AServiceWhoseNameIsNoIdSegment_AndThatNamesNoNamespace_DoesNotStart()
        {
            var build = () => BootstrapHost.Build<GaugeHubStartup>();

            build.Should().Throw<InvalidOperationException>()
                .WithMessage("'gauge-hub' cannot be the namespace of the dynamic entities of GaugeHubStartup:*Set DynamicEntityOptionsBuilder.Namespace in ConfigureDynamicEntities.");
        }

        [Fact]
        public async Task TheStart_SaysOnceThatTheServiceHasDynamicEntities()
        {
            var log = new CapturedLog();

            using var host = await StartAsync<GaugeStartup>(new GaugeDefinitions(), log);

            log.Entries.Where(entry => entry.Message.StartsWith("OxQL dynamic entities", StringComparison.Ordinal)).Should().ContainSingle().Which.Should().Be((
                LogLevel.Information,
                $"OxQL dynamic entities: namespace gauge, read per organisation by {typeof(GaugeSource).FullName}; GET /schema/entities publishes them"));

            var without = new CapturedLog();

            using var parcel = await BootstrapHost.StartAsync<ParcelStartup>(without);

            without.Entries.Should().NotContain(entry => entry.Message.Contains("dynamic entities", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void TheSchemaCheck_BuildsTheDocumentWithTheMember()
        {
            var result = OxSchemaCheck.Build<GaugeStartup>();

            result.Document.DynamicEntities!.Namespace.Should().Be("gauge");
            OxSchemaCheck.Build<ParcelStartup>().Document.DynamicEntities.Should().BeNull();
        }

        [Fact]
        public void TheBuilder_WritesASetTheEngineAcceptsWhole_AndRefusesAnEntryTwice()
        {
            var model = OxSchemaCheck.Build<GaugeStartup>().Registry.Model;
            var composition = DynamicEntityComposer.Compose(model, GaugeDefinitions.Readings(), new DynamicEntityOptions { Namespace = "gauge" });

            composition.Findings.Should().BeEmpty();
            composition.Entities.Should().Equal("gauge.reading");

            var set = new DynamicEntitySetBuilder("gauge");

            set.Entity("reading", "gauge_readings");
            set.Type("position");

            FluentActions.Invoking(() => set.Entity("reading", "elsewhere")).Should().Throw<ArgumentException>().WithMessage("*'gauge.reading'*");
            FluentActions.Invoking(() => set.Type("position")).Should().Throw<ArgumentException>().WithMessage("*'t_position'*");

            // What the builder does not judge, the engine names: the entry is left out with a finding.
            var odd = new DynamicEntitySetBuilder("gauge");

            odd.Entity("reading", "gauge_readings").Member("span", global::OxQL.Model.Kind.TimeSpan);

            DynamicEntityComposer.Compose(model, odd.Build(), new DynamicEntityOptions { Namespace = "gauge" })
                .Findings.Should().ContainSingle().Which.Code.Should().Be(global::OxQL.Model.BuildCodes.DynamicKindUnsupported);
        }

        [Fact]
        public void TheBuilder_MarksAMemberDeprecated_AndTheEngineTellsAReader()
        {
            var model = OxSchemaCheck.Build<GaugeStartup>().Registry.Model;
            var set = new DynamicEntitySetBuilder("gauge");

            var written = set.Type("written").Member("at", global::OxQL.Model.Kind.DateTime, storageName: "at");

            set.Entity("reading", "gauge_readings")
                .Member("level", global::OxQL.Model.Kind.Decimal)
                .Member("height", global::OxQL.Model.Kind.Decimal, deprecated: new OxSchemaDeprecation { ReplacedBy = "level", Note = "Renamed." })
                .Object("written", written, storageName: "_meta");

            var composition = DynamicEntityComposer.Compose(model, set.Build(), new DynamicEntityOptions { Namespace = "gauge" });

            composition.Findings.Should().BeEmpty();
            composition.Types.Should().Contain("\"deprecated\":{\"replacedBy\":\"level\",\"note\":\"Renamed.\"}");
            composition.Types.Should().Contain("\"storageName\":\"_meta\"");
        }
    }
}

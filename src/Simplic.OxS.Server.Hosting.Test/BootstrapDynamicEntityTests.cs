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
using OxQL.AspNetCore.Dynamic;
using OxQL.Core.Binding;
using OxQL.Core.Engine;
using OxQL.Core.Models;
using OxQL.Model;
using OxQL.Model.Addon;
using OxQL.Model.Build;
using OxQL.Model.Dynamic;
using Simplic.OxS.ABAC.Compiled;
using Simplic.OxS.ABAC.Policy;
using Simplic.OxS.ABAC.Runtime;
using Simplic.OxS.ABAC.Subject;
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

        private static async Task<IHost> StartAsync<TStartup>(GaugeDefinitions definitions, CapturedLog? log = null, IQueryEngine? engine = null, bool abac = false, string environment = "Production", params (string Key, string Value)[] settings)
            where TStartup : Bootstrap
        {
            var host = BootstrapHost.Build<TStartup>(log, environment, services =>
            {
                new AnsweringEngine().Register(services);
                services.AddSingleton(definitions);

                if (engine is not null)
                    services.AddSingleton(engine);

                if (abac)
                    services.AddAbacRuntime(new ConfigurationBuilder().Build());
            }, settings);

            await host.StartAsync();

            return host;
        }

        /// <summary>
        /// A host with the query engine itself and a database nothing listens at: what the engine
        /// does before it reads a row (it binds, asks the access policy, explains) is the engine's.
        /// </summary>
        private static async Task<IHost> StartWithTheEngineAsync<TStartup>(GaugeDefinitions definitions, Action<IServiceCollection>? services = null, CapturedLog? log = null)
            where TStartup : Bootstrap
        {
            var host = BootstrapHost.Build<TStartup>(log, "Production", collection =>
            {
                collection.AddScoped<IAddonDefinitionSource>(_ => EmptyAddonDefinitionSource.Instance);
                collection.AddDistributedMemoryCache();
                collection.AddSingleton(definitions);
                services?.Invoke(collection);
            }, ("MongoDB:ConnectionString", "mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=300&connectTimeoutMS=300"), ("MongoDB:Database", "gauge"));

            await host.StartAsync();

            return host;
        }

        private static HttpRequestMessage Ask(string route, string entity, Guid? organisation = null, string? contract = "2", string pipeline = "[]", int queries = 1)
        {
            var query = $$"""{"entityType":"{{entity}}","pipeline":{{pipeline}}}""";

            var message = AsUser(new HttpRequestMessage(HttpMethod.Post, "/gauge-api/v1/OxQL/" + route)
            {
                Content = new StringContent(
                    route == "batch" ? $$"""{"queries":[{{string.Join(",", Enumerable.Repeat(query, queries))}}]}""" : query,
                    Encoding.UTF8,
                    "application/json"),
            }, organisation ?? Callers.Organisation);

            if (contract is not null)
                message.Headers.Add("X-OxQL-Contract", contract);

            return message;
        }

        /// <summary>The policy of one organisation, as the ABAC runtime reads it; every other organisation has none.</summary>
        private sealed class GivenPolicy(Guid organisation, params string[] allowed) : IAbacPolicyReader, IAbacSubjectFactory
        {
            public Task<IReadOnlyList<CompiledPolicy>> GetPoliciesAsync(Guid organizationId, CancellationToken ct = default) =>
                Task.FromResult(GetSnapshot(organizationId).Policies);

            public Task<AbacPolicySnapshot> GetSnapshotAsync(Guid organizationId, CancellationToken ct = default) => Task.FromResult(GetSnapshot(organizationId));

            public Task<AbacSubject?> BuildSubjectAsync(CancellationToken ct = default) =>
                Task.FromResult<AbacSubject?>(new AbacSubject { OrganizationId = organisation, User = new AbacSubjectUser { Id = Callers.User }, Roles = ["viewer"] });

            private AbacPolicySnapshot GetSnapshot(Guid organizationId) => organizationId != organisation
                ? new AbacPolicySnapshot { Status = AbacPolicySnapshotStatus.ConfirmedEmpty, AllowAllWhenEmpty = true }
                : new AbacPolicySnapshot
                {
                    Status = AbacPolicySnapshotStatus.Loaded,
                    Source = AbacPolicySource.Redis,
                    SetId = "set-1",
                    Policies =
                    [
                        new CompiledPolicy
                        {
                            PolicyId = "p",
                            OrganizationId = organisation,
                            CompilerVersion = "1",
                            SetId = "set-1",
                            CompiledRules =
                            [
                                new CompiledRule
                                {
                                    RuleId = "r",
                                    Effect = AbacEffect.Allow,
                                    ActionPatterns = allowed,
                                    SubjectConditions = new RuleConditions(),
                                    ResourceConditions = new RuleConditions(),
                                    Metadata = new RuleMetadata(),
                                },
                            ],
                        },
                    ],
                };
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

            // An organisation's answer that changes while the service runs: kept only to be asked for again.
            answer.Headers.CacheControl!.ToString().Should().Be("no-cache, private");
            answer.Headers.Vary.Should().Equal("Accept-Encoding");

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
            document["dynamicEntities"]!.ToJsonString().Should().Be("""{"namespace":"gauge","prefix":"rt_"}""");
            document["types"]!.AsObject().Select(type => type.Key).Should().Contain("gauge.station").And.NotContain("gauge.rt_reading");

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
            read.Types.Keys.Should().Equal("gauge.rt_reading", "t_position", "t_sample");

            var reading = read.Types["gauge.rt_reading"];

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

                // What the 200 carries, so a cache that keeps the answer per coding hears it here too.
                unchanged.Headers.CacheControl!.ToString().Should().Be("no-cache, private");
                unchanged.Headers.Vary.Should().Equal("Accept-Encoding");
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
            third["types"]!["gauge.rt_reading"]!["properties"]!.AsArray().Select(member => member!["name"]!.GetValue<string>()).Should().Contain("note");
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

            // The example is a body of the format.
            var strict = new JsonSerializerOptions(OxSchemaJson.Canonical) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
            var example = answer["example"].Deserialize<OxSchemaEntitySet>(strict)!;

            example.Types.Keys.Should().Equal("parcel.ds_route_load", "t_heaviest");

            // And it is one the engine writes, member for member: the engine is handed the
            // example's own types (with the two storage names a set states and an answer leaves
            // out as derived) and answers the text of the example, under the example's revision.
            var types = answer["example"]!["types"]!.ToJsonString();
            var handed = types
                .Replace("""{"name":"id",""", """{"name":"id","storageName":"_id",""", StringComparison.Ordinal)
                .Replace("""{"name":"organizationId",""", """{"name":"organizationId","storageName":"OrganizationId",""", StringComparison.Ordinal);

            using var set = JsonDocument.Parse(handed);

            var composition = DynamicEntityComposer.Compose(
                OxSchemaCheck.Build<ParcelStartup>().Registry.Model,
                new DynamicEntitySet(set.RootElement, new Dictionary<string, EntityStorage> { ["parcel.ds_route_load"] = new EntityStorage("route_load", null) }),
                new DynamicEntityOptions { Namespace = "parcel", Prefix = "ds_" });

            composition.Findings.Should().BeEmpty();

            // Compared as a condition: a failure message that quotes JSON is no format string.
            (composition.Types == types).Should().BeTrue("the example is in the engine's canonical form, and the engine wrote: " + composition.Types);
            example.Revision.Should().Be(composition.Revision, "the example's revision is the digest of its types");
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
                    Content = new StringContent("""{"entityType":"gauge.rt_reading","pipeline":[]}""", Encoding.UTF8, "application/json"),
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

            composed.Entities.Should().Equal("gauge.rt_reading");
            composed.Model.Entities.Keys.Should().Contain(["gauge.rt_reading", "gauge.station"]);
            composed.Model.Entities["gauge.rt_reading"].Collection.Should().Be("gauge_readings");
            composed.Findings.Should().BeEmpty();
            composed.Revision.Should().Be((await ReadAsync(client)).Revision, "the route publishes the composition the query was bound against");

            engine.Contexts[1].Dynamic.Should().BeNull("another organisation has none of it");
            engine.Contexts[2].Dynamic.Should().BeNull("contract 1 does not see a dynamic entity");
            definitions.Reads.Should().Be(1);

            // With ABAC the engine asks the same policy for a dynamic entity as for any other, by its id.
            (engine.Contexts[0].Access is AbacOxQLAccessPolicy).Should().Be(abac);
        }

        [Fact]
        public async Task TheNamespace_IsTheOneOfTheServicesOwnEntities_WhateverTheServiceIsCalled()
        {
            // Gauge-Hub is no first segment of an id, and its own entity is gauge.station.
            var definitions = new GaugeDefinitions().Define(Callers.Organisation, "v1", GaugeDefinitions.Readings());

            using var host = await StartAsync<GaugeHubStartup>(definitions);
            using var client = host.GetTestClient();

            JsonNode.Parse(await client.GetStringAsync("/gauge-hub-api/v1/schema"))!["dynamicEntities"]!["namespace"]!.GetValue<string>().Should().Be("gauge");
            host.Services.GetRequiredService<DynamicEntityModels>().Namespace.Should().Be("gauge", "the engine composes under the namespace the document announces");

            using var listed = await client.SendAsync(Get("/gauge-hub-api/v1/schema/entities"));

            JsonNode.Parse(await listed.Content.ReadAsStringAsync())!["types"]!.AsObject().Select(type => type.Key).Should().Equal("gauge.rt_reading", "t_position", "t_sample");

            // Saying what it is anyway changes nothing.
            OxSchemaCheck.Build<OwnNamespaceGaugeStartup>().Document.DynamicEntities!.Namespace.Should().Be("gauge");
        }

        [Fact]
        public async Task AServiceWithoutEntitiesOfItsOwn_NamesTheNamespace_OrHasItsName()
        {
            var definitions = new GaugeDefinitions().Define(Callers.Organisation, "v1", GaugeDefinitions.Readings("readings"));

            using var host = await StartAsync<NamedGaugeStartup>(definitions);
            using var client = host.GetTestClient();

            JsonNode.Parse(await client.GetStringAsync("/gauge-api/v1/schema"))!["dynamicEntities"]!["namespace"]!.GetValue<string>().Should().Be("readings");
            host.Services.GetRequiredService<DynamicEntityModels>().Namespace.Should().Be("readings");
            JsonNode.Parse((await ReadAsync(client)).Body)!["types"]!.AsObject().Select(type => type.Key).Should().Equal("readings.rt_reading", "t_position", "t_sample");
        }

        [Theory]
        [InlineData("Production")]
        [InlineData("Development")]
        public void AServiceWithEntitiesOfItsOwn_ThatNamesAnotherNamespace_DoesNotStart(string environment)
        {
            var build = () => BootstrapHost.Build<ForeignNamespaceGaugeStartup>(null, environment);

            build.Should().Throw<InvalidOperationException>().WithMessage(
                "'readings' cannot be the namespace of the dynamic entities of ForeignNamespaceGaugeStartup: the service declares its own entities under 'gauge', "
                + "and the dynamic entities of a service are under the namespace of its own. "
                + "Do not set DynamicEntityOptionsBuilder.Namespace in ConfigureDynamicEntities: it is 'gauge' without it.");

            // The check a service runs in its tests says it before a host does.
            FluentActions.Invoking(() => OxSchemaCheck.Build<ForeignNamespaceGaugeStartup>()).Should().Throw<InvalidOperationException>().WithMessage("'readings' cannot be the namespace*");
        }

        [Fact]
        public void AServiceWhoseOwnEntitiesAreUnderTwoNamespaces_NamesTheOneOfThem()
        {
            var build = () => BootstrapHost.Build<TwoNamespaceGaugeStartup>();

            build.Should().Throw<InvalidOperationException>().WithMessage(
                "'water' cannot be the namespace of the dynamic entities of TwoNamespaceGaugeStartup: the service declares its own entities under 'basin', 'gauge', "
                + "and the dynamic entities of a service are under the namespace of its own. "
                + "Set DynamicEntityOptionsBuilder.Namespace in ConfigureDynamicEntities to the one of them the dynamic entities are under.");

            OxSchemaCheck.Build<TwoNamespaceNamedGaugeStartup>().Document.DynamicEntities!.Namespace.Should().Be("basin");
        }

        [Fact]
        public async Task TheNamespaceOfAServicesOwnEntities_IsReadAsTheQueryEngineReadsIt()
        {
            // The engine refuses a host whose own entities are all under another namespace than
            // its dynamic ones, at start and before it composes a set. It reads the namespace of
            // an entity as the first segment of its id, the whole id where it has one segment;
            // the package reads it the same way, so its message is the one a service sees.
            using var host = await StartWithTheEngineAsync<OneSegmentGaugeStartup>(new GaugeDefinitions());

            host.Services.GetRequiredService<OxSchemaRegistry>().Document.DynamicEntities!.Namespace.Should().Be("flume");
            host.Services.GetRequiredService<DynamicEntityModels>().Namespace.Should().Be("flume");
            FluentActions.Invoking(() => host.Services.GetRequiredService<DynamicEntityModels>().Verify()).Should().NotThrow();

            // A first segment no dynamic entity can be under leaves the service nothing to name.
            var build = () => BootstrapHost.Build<UnusableNamespaceGaugeStartup>();

            build.Should().Throw<InvalidOperationException>().WithMessage(
                "'gauge-hub' cannot be the namespace of the dynamic entities of UnusableNamespaceGaugeStartup: the service declares its own entities under 'gauge-hub', "
                + "and the dynamic entities of a service are under the namespace of its own. "
                + "None of that is the first segment of an entity id (a lower-case letter followed by lower-case letters, digits and '_'), so no dynamic entity can be under it: "
                + "declare the service's entities as <namespace>.<entity> in [OxQLType] first.");
        }

        [Fact]
        public void AServiceWithoutEntitiesOfItsOwn_WhoseNameIsNoIdSegment_AndThatNamesNoNamespace_DoesNotStart()
        {
            var build = () => BootstrapHost.Build<EntitylessGaugeHubStartup>();

            build.Should().Throw<InvalidOperationException>()
                .WithMessage("'gauge-hub' cannot be the namespace of the dynamic entities of EntitylessGaugeHubStartup:*Set DynamicEntityOptionsBuilder.Namespace in ConfigureDynamicEntities.");
        }

        private static void DoesNotStart<TStartup>(string registered, string environment = "Production")
            where TStartup : Bootstrap
        {
            var build = () => BootstrapHost.Build<TStartup>(null, environment);

            build.Should().Throw<InvalidOperationException>().WithMessage(
                $"{typeof(TStartup).Name} registered {registered} itself (services.AddOxQLDynamicEntities, or a registration of its own). "
                + "On this host the source of a service's dynamic entities is named in ConfigureDynamicEntities and nowhere else (entities.UseSource<TSource>(prefix)): "
                + "the host registers it, and the schema document, GET /schema/entities, the line the start writes and the query engine then name the same source, the same namespace and the same prefix. "
                + "Remove the registration and override ConfigureDynamicEntities.");
        }

        [Fact]
        public void AServiceThatRegistersASourceItself_DoesNotStart_InAnyEnvironment_AndIsToldTheHook()
        {
            // The engine registers with TryAdd: a registration of the service's own would stand
            // beside the hook's or instead of it, and the document, the route, the line of the
            // start and the engine would no longer speak of the same source and namespace.

            // The engine's own call and no hook: queryable, and neither announced nor listed.
            DoesNotStart<SideRegisteredGaugeStartup>("IDynamicEntitySource and DynamicEntityModels");
            DoesNotStart<SideRegisteredGaugeStartup>("IDynamicEntitySource and DynamicEntityModels", "Development");

            // The engine's own call and the hook: the first registration would be the one in use, the hook's the one named.
            DoesNotStart<TwiceRegisteredGaugeStartup>("IDynamicEntitySource and DynamicEntityModels");

            // A source of the service's own beside the hook's.
            DoesNotStart<OwnSourceGaugeStartup>("IDynamicEntitySource");

            // Registered after the host's, in the last hook that can: it is what a request would resolve.
            DoesNotStart<LateRegisteredGaugeStartup>("IDynamicEntitySource");
        }

        [Fact]
        public void AServiceThatRemovesWhatTheHostRegisteredForTheHook_DoesNotStart()
        {
            // The document would announce dynamic entities, and the route would answer 404 for them.
            static string Told(string startup, string removed) =>
                $"{startup} removed the registration of {removed} that the host made for ConfigureDynamicEntities (services.RemoveAll, or a removal of its own). "
                + "On this host what the hook names is what is registered: the schema document announces the service's dynamic entities and the start writes its line from the hook, "
                + "and without the registration GET /schema/entities and the query engine have none of them. "
                + "Leave the registration as the host made it; a service without dynamic entities names no source in ConfigureDynamicEntities.";

            FluentActions.Invoking(() => BootstrapHost.Build<RemovedSourceGaugeStartup>()).Should().Throw<InvalidOperationException>()
                .WithMessage(Told(nameof(RemovedSourceGaugeStartup), "IDynamicEntitySource"));
            FluentActions.Invoking(() => BootstrapHost.Build<RemovedRegistrationGaugeStartup>(null, "Development")).Should().Throw<InvalidOperationException>()
                .WithMessage(Told(nameof(RemovedRegistrationGaugeStartup), "IDynamicEntitySource and DynamicEntityModels"));

            // A service that names no source registered nothing the check could miss.
            using var without = BootstrapHost.Build<SourcelessGaugeStartup>();
        }

        [Fact]
        public void AServiceThatChangesWhatTheHookDeclared_AfterTheHostReadIt_DoesNotStart()
        {
            // The document, the engine's registration, the check of the retired ids and the line of
            // the start are made from what the hook declared; a later change would reach only some of them.
            const string told =
                "The host has read what ConfigureDynamicEntities declared: the namespace, the prefix and the source of a service's dynamic entities cannot be changed after the hook returned, "
                + "because the schema document, the registration of the query engine and the line the start writes are made from what it declared then. "
                + "Say all of it inside ConfigureDynamicEntities.";

            FluentActions.Invoking(() => BootstrapHost.Build<LateNamespaceGaugeStartup>()).Should().Throw<InvalidOperationException>().WithMessage(told);
            FluentActions.Invoking(() => BootstrapHost.Build<LateSourceGaugeStartup>()).Should().Throw<InvalidOperationException>().WithMessage(told);
        }

        [Fact]
        public async Task WhatTheDocumentAnnounces_TheStartSays_AndTheEngineBinds_IsTheHooksRegistration()
        {
            var log = new CapturedLog();

            using var host = await StartAsync<GaugeStartup>(new GaugeDefinitions(), log);
            using var client = host.GetTestClient();
            using var scope = host.Services.CreateScope();

            var announced = JsonNode.Parse(await client.GetStringAsync("/gauge-api/v1/schema"))!["dynamicEntities"]!["namespace"]!.GetValue<string>();

            host.Services.GetRequiredService<DynamicEntityModels>().Namespace.Should().Be(announced);
            scope.ServiceProvider.GetServices<IDynamicEntitySource>().Should().ContainSingle().Which.Should().BeOfType<GaugeSource>();
            log.Entries.Single(entry => entry.Message.StartsWith("OxQL dynamic entities", StringComparison.Ordinal)).Message.Should().Contain($"namespace {announced}, ").And.Contain(typeof(GaugeSource).FullName);
        }

        [Fact]
        public void TheAnnouncedNamespace_IsTheHostsToSet_NotAServices()
        {
            // ConfigureOxSchema once could clear the member of a service with a source, or write
            // it for a service without one: a client asks the route only where the document
            // carries the member. A service's code no longer compiles against a setter.
            var announced = typeof(OxSchemaOptionsBuilder).GetProperty(nameof(OxSchemaOptionsBuilder.DynamicEntities))!;

            announced.GetMethod!.IsPublic.Should().BeTrue();
            announced.SetMethod!.IsAssembly.Should().BeTrue("only the host's wiring sets it, from the source the service names in ConfigureDynamicEntities");
        }

        [Fact]
        public async Task TheStart_SaysOnceThatTheServiceHasDynamicEntities()
        {
            var log = new CapturedLog();

            using var host = await StartAsync<GaugeStartup>(new GaugeDefinitions(), log);

            log.Entries.Where(entry => entry.Message.StartsWith("OxQL dynamic entities", StringComparison.Ordinal)).Should().ContainSingle().Which.Should().Be((
                LogLevel.Information,
                $"OxQL dynamic entities: namespace gauge, name prefix rt_, read per organisation by {typeof(GaugeSource).FullName}; GET /schema/entities publishes them"));

            var without = new CapturedLog();

            using var parcel = await BootstrapHost.StartAsync<ParcelStartup>(without);

            without.Entries.Should().NotContain(entry => entry.Message.Contains("dynamic entities", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task TheDocumentAnnouncesThePrefix_TheEngineComposesWithIt_AndASourceReadsBothFromTheHost()
        {
            using var host = await StartAsync<HostNamedGaugeStartup>(new GaugeDefinitions());
            using var client = host.GetTestClient();

            // namespace, then prefix: the two members a reader refuses the announcement without.
            JsonNode.Parse(await client.GetStringAsync("/gauge-api/v1/schema"))!["dynamicEntities"]!.ToJsonString().Should().Be("""{"namespace":"gauge","prefix":"live_"}""");

            var models = host.Services.GetRequiredService<DynamicEntityModels>();

            models.Namespace.Should().Be("gauge");
            models.Prefix.Should().Be("live_", "the engine composes with the prefix the document announces");

            // The source wrote neither out: it built its set from the singleton of the host.
            JsonNode.Parse((await ReadAsync(client)).Body)!["types"]!.AsObject().Select(type => type.Key).Should().Equal("gauge.live_reading");

            OxSchemaCheck.Build<HostNamedGaugeStartup>().Document.DynamicEntities.Should().Be(new OxSchemaDynamicEntities { Namespace = "gauge", Prefix = "live_" });
        }

        [Theory]
        [InlineData("Production")]
        [InlineData("Development")]
        public void AServiceThatNamesNoPrefix_DoesNotStart_AndIsToldWhatToWrite(string environment)
        {
            const string told =
                " names the source of its dynamic entities without a name prefix. The id of a dynamic entity is <namespace>.<prefix><name>, "
                + "and the prefix (a lower-case letter followed by lower-case letters, digits and '_', at most 16 characters) is what no entity the service declares in code is named with. "
                + "Name it with the source in ConfigureDynamicEntities: entities.UseSource<GaugeSource>(prefix: \"ds_\") makes 'gauge.ds_<name>' of every dynamic entity.";

            FluentActions.Invoking(() => BootstrapHost.Build<NoPrefixGaugeStartup>(null, environment)).Should().Throw<InvalidOperationException>().WithMessage(nameof(NoPrefixGaugeStartup) + told);
            FluentActions.Invoking(() => BootstrapHost.Build<EmptyPrefixGaugeStartup>(null, environment)).Should().Throw<InvalidOperationException>().WithMessage(nameof(EmptyPrefixGaugeStartup) + told);

            // The check a service runs in its tests says it before a host does.
            FluentActions.Invoking(() => OxSchemaCheck.Build<NoPrefixGaugeStartup>()).Should().Throw<InvalidOperationException>().WithMessage(nameof(NoPrefixGaugeStartup) + told);
        }

        [Fact]
        public void AServiceWhosePrefixIsNone_DoesNotStart_AndIsToldWhatAPrefixIs()
        {
            const string told =
                ": a prefix is a lower-case letter followed by lower-case letters, digits and '_', at most 16 characters. "
                + "Name one with the source in ConfigureDynamicEntities, for example entities.UseSource<GaugeSource>(prefix: \"ds_\"), which makes 'gauge.ds_<name>' of every dynamic entity.";

            FluentActions.Invoking(() => BootstrapHost.Build<CapitalPrefixGaugeStartup>()).Should().Throw<InvalidOperationException>()
                .WithMessage("'Rt_' cannot be the name prefix of the dynamic entities of CapitalPrefixGaugeStartup" + told);
            FluentActions.Invoking(() => BootstrapHost.Build<LongPrefixGaugeStartup>()).Should().Throw<InvalidOperationException>()
                .WithMessage("'rt_45678901234567' cannot be the name prefix of the dynamic entities of LongPrefixGaugeStartup" + told);
            FluentActions.Invoking(() => OxSchemaCheck.Build<CapitalPrefixGaugeStartup>()).Should().Throw<InvalidOperationException>().WithMessage("'Rt_' cannot be the name prefix*");

            // Sixteen characters are a prefix.
            using var longest = BootstrapHost.Build<LongestPrefixGaugeStartup>();

            longest.Services.GetRequiredService<DynamicEntityModels>().Prefix.Should().Be("rt_4567890123456");
        }

        [Fact]
        public async Task AServiceThatDeclaresAnEntityWhereItsDynamicOnesAreNamed_DoesNotStart()
        {
            const string told =
                "PrefixedOwnEntityGaugeStartup declares 'gauge.rt_gate' in code, and 'gauge.rt_' is what the id of every dynamic entity of the service starts with "
                + "(the prefix 'rt_' it names in ConfigureDynamicEntities): an id that starts so is a dynamic entity's and never one the service declares. "
                + "Rename the entity in [OxQLType], or name another prefix in entities.UseSource<GaugeSource>(prefix: …).";

            FluentActions.Invoking(() => BootstrapHost.Build<PrefixedOwnEntityGaugeStartup>()).Should().Throw<InvalidOperationException>().WithMessage(told);
            FluentActions.Invoking(() => OxSchemaCheck.Build<PrefixedOwnEntityGaugeStartup>()).Should().Throw<InvalidOperationException>().WithMessage(told);

            // The same name under another namespace is no dynamic entity's: the package and the engine both let the host start.
            using var host = await StartWithTheEngineAsync<PrefixedElsewhereGaugeStartup>(new GaugeDefinitions());

            FluentActions.Invoking(() => host.Services.GetRequiredService<DynamicEntityModels>().Verify()).Should().NotThrow();
            host.Services.GetRequiredService<OxSchemaRegistry>().Document.Types.Keys.Should().Contain("basin.rt_lock");
        }

        [Fact]
        public async Task AServiceThatRetiredAnIdWhereItsDynamicEntitiesAreNamed_DoesNotStart()
        {
            // A retired id still resolves to the entity that had it, so it is the service's own like a current one.
            const string told =
                "PrefixedRetiredIdGaugeStartup retires 'gauge.rt_post' in ConfigureOxSchema, and 'gauge.rt_' is what the id of every dynamic entity of the service starts with "
                + "(the prefix 'rt_' it names in ConfigureDynamicEntities): a retired id still resolves to the entity that had it, so an id that starts so could be either. "
                + "Name another prefix in entities.UseSource<GaugeSource>(prefix: …).";

            FluentActions.Invoking(() => OxSchemaCheck.Build<PrefixedRetiredIdGaugeStartup>()).Should().Throw<InvalidOperationException>().WithMessage(told);

            await FluentActions.Awaiting(() => StartWithTheEngineAsync<PrefixedRetiredIdGaugeStartup>(new GaugeDefinitions())).Should().ThrowAsync<InvalidOperationException>().WithMessage(told);
        }

        [Fact]
        public void TheBuilder_NamesAnEntityWithThePrefix_AndTheEngineLeavesOutAnIdWrittenWithoutIt()
        {
            var model = OxSchemaCheck.Build<GaugeStartup>().Registry.Model;
            var set = new DynamicEntitySetBuilder("gauge", "rt_");

            set.Namespace.Should().Be("gauge");
            set.Prefix.Should().Be("rt_");

            // A service hands over the name it keeps, and reads the id where it needs it.
            set.IdOf("reading").Should().Be("gauge.rt_reading");
            set.Entity("reading", "gauge_readings").Id.Should().Be("gauge.rt_reading");

            // The prefix is put before the name whatever the name is: the builder does not guess whether a name has it already.
            set.IdOf("rt_alarm").Should().Be("gauge.rt_rt_alarm");

            // A whole id is taken as it is written: with the prefix it is an entity, without it the engine leaves it out.
            set.EntityWithId("gauge.rt_alarm", "gauge_alarms").Id.Should().Be("gauge.rt_alarm");
            set.EntityWithId("gauge.inspection", "gauge_inspections");
            set.EntityWithId("gauge.rt_", "gauge_nothing");

            FluentActions.Invoking(() => set.EntityWithId("gauge.rt_reading", "elsewhere")).Should().Throw<ArgumentException>().WithMessage("*'gauge.rt_reading'*");

            var composition = DynamicEntityComposer.Compose(model, set.Build(), new DynamicEntityOptions { Namespace = "gauge", Prefix = "rt_" });

            composition.Entities.Should().Equal("gauge.rt_alarm", "gauge.rt_reading");
            composition.Findings.Select(finding => (finding.Code, finding.Target, finding.Detail)).Should().BeEquivalentTo(
            [
                (global::OxQL.Model.BuildCodes.DynamicEntityPrefixMissing, "gauge.inspection", (string?)"rt_"),
                (global::OxQL.Model.BuildCodes.DynamicEntityPrefixMissing, "gauge.rt_", (string?)"rt_"),
            ]);

            // A namespace or a prefix that is none is a mistake of the code, and is said where it is written.
            FluentActions.Invoking(() => new DynamicEntitySetBuilder("Gauge", "rt_")).Should().Throw<ArgumentException>().WithMessage("'Gauge' cannot be the namespace of dynamic entities*");
            FluentActions.Invoking(() => new DynamicEntitySetBuilder("gauge", null!)).Should().Throw<ArgumentException>().WithMessage("*cannot be the name prefix of dynamic entities*");
            FluentActions.Invoking(() => new DynamicEntitySetBuilder("gauge", "")).Should().Throw<ArgumentException>().WithMessage("*cannot be the name prefix of dynamic entities*");
            FluentActions.Invoking(() => new DynamicEntitySetBuilder("gauge", "Rt_")).Should().Throw<ArgumentException>().WithMessage("'Rt_' cannot be the name prefix of dynamic entities*");
            FluentActions.Invoking(() => new DynamicEntitySetBuilder("gauge", "rt_45678901234567")).Should().Throw<ArgumentException>().WithMessage("*at most 16 characters*");
        }

        [Fact]
        public void TheSchemaCheck_BuildsTheDocumentWithTheMember()
        {
            var result = OxSchemaCheck.Build<GaugeStartup>();

            result.Document.DynamicEntities.Should().Be(new OxSchemaDynamicEntities { Namespace = "gauge", Prefix = GaugeDefinitions.Prefix });
            OxSchemaCheck.Build<ParcelStartup>().Document.DynamicEntities.Should().BeNull();
        }

        [Fact]
        public void TheBuilder_WritesASetTheEngineAcceptsWhole_AndRefusesAnEntryTwice()
        {
            var model = OxSchemaCheck.Build<GaugeStartup>().Registry.Model;
            var composition = DynamicEntityComposer.Compose(model, GaugeDefinitions.Readings(), new DynamicEntityOptions { Namespace = "gauge", Prefix = GaugeDefinitions.Prefix });

            composition.Findings.Should().BeEmpty();
            composition.Entities.Should().Equal("gauge.rt_reading");

            var set = new DynamicEntitySetBuilder("gauge", GaugeDefinitions.Prefix);

            set.Entity("reading", "gauge_readings");
            set.Type("position");

            FluentActions.Invoking(() => set.Entity("reading", "elsewhere")).Should().Throw<ArgumentException>().WithMessage("*'gauge.rt_reading'*");
            FluentActions.Invoking(() => set.Type("position")).Should().Throw<ArgumentException>().WithMessage("*'t_position'*");

            // What the builder does not judge, the engine names: the entry is left out with a finding.
            var odd = new DynamicEntitySetBuilder("gauge", GaugeDefinitions.Prefix);

            odd.Entity("reading", "gauge_readings").Member("span", global::OxQL.Model.Kind.TimeSpan);

            DynamicEntityComposer.Compose(model, odd.Build(), new DynamicEntityOptions { Namespace = "gauge", Prefix = GaugeDefinitions.Prefix })
                .Findings.Should().ContainSingle().Which.Code.Should().Be(global::OxQL.Model.BuildCodes.DynamicKindUnsupported);
        }

        [Fact]
        public void TheBuilder_MarksAMemberDeprecated_AndTheEngineTellsAReader()
        {
            var model = OxSchemaCheck.Build<GaugeStartup>().Registry.Model;
            var set = new DynamicEntitySetBuilder("gauge", GaugeDefinitions.Prefix);

            var written = set.Type("written").Member("at", global::OxQL.Model.Kind.DateTime, storageName: "at");

            set.Entity("reading", "gauge_readings")
                .Member("level", global::OxQL.Model.Kind.Decimal)
                .Member("height", global::OxQL.Model.Kind.Decimal, deprecated: new OxSchemaDeprecation { ReplacedBy = "level", Note = "Renamed." })
                .Object("written", written, storageName: "_meta");

            var composition = DynamicEntityComposer.Compose(model, set.Build(), new DynamicEntityOptions { Namespace = "gauge", Prefix = GaugeDefinitions.Prefix });

            composition.Findings.Should().BeEmpty();
            composition.Types.Should().Contain("\"deprecated\":{\"replacedBy\":\"level\",\"note\":\"Renamed.\"}");
            composition.Types.Should().Contain("\"storageName\":\"_meta\"");
        }

        [Theory]
        [InlineData("weak", HttpStatusCode.NotModified)]
        [InlineData("list", HttpStatusCode.NotModified)]
        [InlineData("any", HttpStatusCode.NotModified)]
        [InlineData("unquoted", HttpStatusCode.OK)]
        [InlineData("other", HttpStatusCode.OK)]
        public async Task TheEntitiesRoute_HonoursIfNoneMatch_AsSection13Says(string form, HttpStatusCode answered)
        {
            var definitions = new GaugeDefinitions().Define(Callers.Organisation, "v1", GaugeDefinitions.Readings());

            using var host = await StartAsync<GaugeStartup>(definitions);
            using var client = host.GetTestClient();

            var tag = (await ReadAsync(client)).ETag;

            using var held = Get(Entities);

            held.Headers.TryAddWithoutValidation("If-None-Match", form switch
            {
                "weak" => "W/" + tag,
                "list" => "\"abc\", W/\"def\", " + tag,
                "any" => "*",
                "unquoted" => tag.Trim('"'),
                _ => "\"0000\"",
            });

            using var answer = await client.SendAsync(held);

            answer.StatusCode.Should().Be(answered);
            answer.Headers.ETag!.Tag.Should().Be(tag);
            answer.Headers.Vary.Should().Equal("Accept-Encoding");
            (await answer.Content.ReadAsByteArrayAsync()).Length.Should().Be(answered == HttpStatusCode.NotModified ? 0 : (await ReadAsync(client)).Body.Length);
        }

        [Theory]
        [InlineData("br")]
        [InlineData("gzip")]
        public async Task TheEntitiesRoute_WritesTheCodingTheCallerAccepts_AndA304SaysVaryLikeIts200(string coding)
        {
            var definitions = new GaugeDefinitions().Define(Callers.Organisation, "v1", GaugeDefinitions.Readings());

            using var host = await StartAsync<GaugeStartup>(definitions);
            using var client = host.GetTestClient();
            using var asking = Get(Entities);

            asking.Headers.TryAddWithoutValidation("Accept-Encoding", coding);

            using var coded = await client.SendAsync(asking);

            coded.StatusCode.Should().Be(HttpStatusCode.OK);
            coded.Content.Headers.ContentEncoding.Should().Equal(coding);
            coded.Headers.Vary.Should().Equal("Accept-Encoding");

            using var held = Get(Entities);

            held.Headers.TryAddWithoutValidation("Accept-Encoding", coding);
            held.Headers.TryAddWithoutValidation("If-None-Match", coded.Headers.ETag!.Tag);

            using var unchanged = await client.SendAsync(held);

            unchanged.StatusCode.Should().Be(HttpStatusCode.NotModified);
            unchanged.Headers.Vary.Should().Equal(coded.Headers.Vary);
            unchanged.Headers.CacheControl!.ToString().Should().Be(coded.Headers.CacheControl!.ToString());
        }

        [Fact]
        public async Task TheRevision_NamesWhatTypesHolds_AStorageNameAndTheOrderOfTheMembersIncluded()
        {
            static DynamicEntitySet Set(string storedAs = "level_cm", bool reversed = false, string collection = "gauge_readings", string? database = null)
            {
                var set = new DynamicEntitySetBuilder("gauge", GaugeDefinitions.Prefix);
                var entity = set.Entity("reading", collection, database: database);

                if (reversed)
                    entity.Member("station", Kind.String).Member("level", Kind.Decimal, storageName: storedAs);
                else
                    entity.Member("level", Kind.Decimal, storageName: storedAs).Member("station", Kind.String);

                return set.Build();
            }

            var definitions = new GaugeDefinitions().Define(Callers.Organisation, "v1", Set());

            using var host = await StartAsync<GaugeStartup>(definitions);
            using var client = host.GetTestClient();

            var first = (await ReadAsync(client)).Revision;

            async Task<string> AfterAsync(string key, DynamicEntitySet set)
            {
                definitions.Define(Callers.Organisation, key, set);

                return (await ReadAsync(client)).Revision;
            }

            // Where the rows are is no part of the answer, so it is none of the revision.
            (await AfterAsync("v2", Set(collection: "gauge_readings_2", database: "archive"))).Should().Be(first);

            // A storage name is published (section 1.6), so a client hears of another one.
            (await AfterAsync("v3", Set(storedAs: "level_mm"))).Should().NotBe(first);

            // The engine keeps the order the source wrote, which is the order a reader shows. It is
            // therefore the source's duty to write it the same every time (OX_SCHEMA.md 2.5): a
            // source that does not answers another revision for the same definitions, on another
            // instance or after a restart, and every client reads the set again each time.
            (await AfterAsync("v4", Set(reversed: true))).Should().NotBe(first);
            (await AfterAsync("v5", Set())).Should().Be(first, "the same set written the same way has the same revision");
        }

        [Theory]
        [InlineData("Production")]
        [InlineData("Development")]
        public async Task ASourceThatThrows_FailsTheRoute_AndEveryContract2Read_OfTheServicesOwnEntitiesToo(string environment)
        {
            // The engine asks the source before it binds a contract 2 request, whatever the
            // request names: the store behind the source is a dependency of the service's reads.
            var log = new CapturedLog();
            var engine = new ContextEngine();

            using var host = await StartAsync<FailingGaugeStartup>(new GaugeDefinitions(), log, engine, environment: environment);
            using var client = host.GetTestClient();
            using var listed = await client.SendAsync(Get(Entities));

            var problem = await listed.Content.ReadAsStringAsync();

            listed.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            listed.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
            listed.Headers.ETag.Should().BeNull("a failure is no answer to keep");

            if (environment == "Production")
                problem.Should().NotContain(FailingGaugeSource.Detail);

            // A query is answered 500; a batch answers, and every query of it is that refusal.
            using var queried = await client.SendAsync(Ask("query", "gauge.station"));

            var refusal = await queried.Content.ReadAsStringAsync();

            queried.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            refusal.Should().Contain("INTERNAL_ERROR").And.NotContain(FailingGaugeSource.Detail);

            using var batched = await client.SendAsync(Ask("batch", "gauge.station"));

            var results = JsonNode.Parse(await batched.Content.ReadAsStringAsync())!["results"]!.AsArray();

            batched.StatusCode.Should().Be(HttpStatusCode.OK);
            results.Should().ContainSingle().Which!["errors"]![0]!["code"]!.GetValue<string>().Should().Be("INTERNAL_ERROR");
            results.ToJsonString().Should().NotContain(FailingGaugeSource.Detail);

            engine.Contexts.Should().BeEmpty("no contract 2 request reached the engine");

            // Contract 1 sees no dynamic entity and asks no source.
            using var first = await client.SendAsync(Ask("query", "gauge.station", contract: null));

            first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
            engine.Contexts.Should().ContainSingle();

            // Explain is the engine's own, and fails the same way.
            using var real = await StartWithTheEngineAsync<FailingGaugeStartup>(new GaugeDefinitions());
            using var asking = real.GetTestClient();
            using var explained = await asking.SendAsync(Ask("explain", "gauge.station"));

            explained.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            (await explained.Content.ReadAsStringAsync()).Should().Contain("INTERNAL_ERROR").And.NotContain(FailingGaugeSource.Detail);
        }

        [Fact]
        public async Task ASetTheEngineRefusesWhole_IsAnsweredAsNoEntities_AndTheInstanceLogsWhy()
        {
            // An id that is no id of the namespace: the only entity of the set is left out.
            var odd = new DynamicEntitySetBuilder("gauge", GaugeDefinitions.Prefix);

            odd.Entity("Reading", "gauge_readings");

            var log = new CapturedLog();
            var engine = new ContextEngine();

            using var host = await StartAsync<GaugeStartup>(new GaugeDefinitions().Define(Callers.Organisation, "v1", odd.Build()), log, engine);
            using var client = host.GetTestClient();

            var (body, revision, _) = await ReadAsync(client);

            body.Should().EndWith("\"types\":{}}");
            revision.Should().Be(DynamicEntityDocument.NoTypesRevision);

            var said = log.Entries.Where(entry => entry.Level == LogLevel.Warning && entry.Message.Contains("dynamic", StringComparison.OrdinalIgnoreCase)).Select(entry => entry.Message).ToList();

            said.Should().Contain(message => message.Contains(Callers.Organisation.ToString(), StringComparison.Ordinal));
            said.Should().Contain(message => message.Contains(global::OxQL.Model.BuildCodes.DynamicIdInvalid, StringComparison.Ordinal));

            // The service's own entities answer as before.
            using var asked = await client.SendAsync(Ask("query", "gauge.station"));

            asked.StatusCode.Should().Be(HttpStatusCode.OK, await asked.Content.ReadAsStringAsync());
            engine.Contexts.Should().ContainSingle().Which.Dynamic?.Entities.Should().BeNullOrEmpty();
        }

        [Fact]
        public async Task TheLimitsOfASet_AreTheHostsOxQLDynamicSection()
        {
            static DynamicEntitySet Two()
            {
                var set = new DynamicEntitySetBuilder("gauge", GaugeDefinitions.Prefix);

                set.Entity("a", "gauge_a").Member("one", Kind.String);
                set.Entity("b", "gauge_b").Member("one", Kind.String).Member("two", Kind.String);

                return set.Build();
            }

            async Task<string[]> ListedAsync(GaugeDefinitions definitions, params (string Key, string Value)[] settings)
            {
                using var host = await StartAsync<GaugeStartup>(definitions, settings: settings);
                using var client = host.GetTestClient();

                return [.. JsonNode.Parse((await ReadAsync(client)).Body)!["types"]!.AsObject().Select(type => type.Key)];
            }

            (await ListedAsync(new GaugeDefinitions().Define(Callers.Organisation, "v1", Two()))).Should().Equal("gauge.rt_a", "gauge.rt_b");

            // The entities past the limit, in the order of their ids, are left out.
            (await ListedAsync(new GaugeDefinitions().Define(Callers.Organisation, "v1", Two()), ("OxQL:Dynamic:MaxEntities", "1"))).Should().Equal("gauge.rt_a");

            // gauge.rt_a has three paths (id, organizationId, one), gauge.rt_b four.
            (await ListedAsync(new GaugeDefinitions().Define(Callers.Organisation, "v1", Two()), ("OxQL:Dynamic:MaxPaths", "3"))).Should().Equal("gauge.rt_a");

            // The limit counts the entities that are accepted: one that is left out for its paths takes no place.
            static DynamicEntitySet Three()
            {
                var set = new DynamicEntitySetBuilder("gauge", GaugeDefinitions.Prefix);

                set.Entity("a", "gauge_a").Member("one", Kind.String).Member("two", Kind.String);
                set.Entity("b", "gauge_b").Member("one", Kind.String);
                set.Entity("c", "gauge_c").Member("one", Kind.String);
                set.Entity("d", "gauge_d").Member("one", Kind.String);

                return set.Build();
            }

            (await ListedAsync(new GaugeDefinitions().Define(Callers.Organisation, "v1", Three()), ("OxQL:Dynamic:MaxPaths", "3"), ("OxQL:Dynamic:MaxEntities", "2"))).Should().Equal("gauge.rt_b", "gauge.rt_c");

            // One organisation kept: the first is composed again after the second was read.
            var kept = new GaugeDefinitions().Define(Callers.Organisation, "v1", Two()).Define(Other, "v1", Two());

            using var small = await StartAsync<GaugeStartup>(kept, settings: ("OxQL:Dynamic:CachedOrganisations", "1"));
            using var asking = small.GetTestClient();

            await ReadAsync(asking);
            await ReadAsync(asking, Other);
            await ReadAsync(asking);

            kept.Reads.Should().Be(3);
        }

        [Fact]
        public async Task Explain_NamesTheRevisionOfTheRoute_UnderTheNamespaceTheDocumentAnnounces()
        {
            var definitions = new GaugeDefinitions().Define(Callers.Organisation, "v1", GaugeDefinitions.Readings());

            using var host = await StartWithTheEngineAsync<GaugeStartup>(definitions);
            using var client = host.GetTestClient();

            var document = JsonNode.Parse(await client.GetStringAsync("/gauge-api/v1/schema"))!;
            var announced = document["dynamicEntities"]!["namespace"]!.GetValue<string>();
            var published = (await ReadAsync(client)).Revision;

            async Task<JsonNode> ExplainAsync(string entity, Guid? organisation = null)
            {
                using var answer = await client.SendAsync(Ask("explain", entity, organisation));

                var body = await answer.Content.ReadAsStringAsync();

                answer.StatusCode.Should().Be(HttpStatusCode.OK, body);

                return JsonNode.Parse(body)!;
            }

            // A dynamic entity: the revision of the route, and the type reference names it.
            var dynamic = await ExplainAsync("gauge.rt_reading");

            dynamic["valid"]!.GetValue<bool>().Should().BeTrue();
            dynamic["revision"]!["entities"]!.ToJsonString().Should().Be($$"""{"{{announced}}":"{{published}}"}""");
            dynamic["types"]!["t:gauge.rt_reading"]!["entitiesRevision"]!.GetValue<string>().Should().Be(published);
            dynamic["types"]!["t:gauge.rt_reading"]!.AsObject().ContainsKey("schemaRevision").Should().BeFalse();

            // An entity of the service's own, for the same organisation: the same member, and its reference names the document.
            var declared = await ExplainAsync("gauge.station");

            declared["revision"]!["entities"]!.ToJsonString().Should().Be($$"""{"{{announced}}":"{{published}}"}""");
            declared["types"]!["t:gauge.station"]!["schemaRevision"]!.GetValue<string>().Should().Be(document["revision"]!.GetValue<string>());
            declared["types"]!["t:gauge.station"]!.AsObject().ContainsKey("entitiesRevision").Should().BeFalse();

            // An organisation without dynamic entities: no member. A reader that holds a set with
            // entities takes the absence for a change and reads the route again (OX_SCHEMA.md 1.16).
            (await ExplainAsync("gauge.station", Other))["revision"]!["entities"].Should().BeNull();

            // The set changes: the next explain names the new revision, which is the route's.
            definitions.Define(Callers.Organisation, "v2", GaugeDefinitions.Readings(withNote: true));

            var changed = (await ExplainAsync("gauge.rt_reading"))["revision"]!["entities"]![announced]!.GetValue<string>();

            changed.Should().NotBe(published).And.Be((await ReadAsync(client)).Revision);
        }

        [Fact]
        public async Task WithAbac_TheEngineRefusesADynamicEntityNoRuleAllows_AndAsksForTheOthers()
        {
            var set = new DynamicEntitySetBuilder("gauge", GaugeDefinitions.Prefix);

            set.Entity("reading", "gauge_readings").Member("level", Kind.Decimal);
            set.Entity("alarm", "gauge_alarms").Member("level", Kind.Decimal);

            var definitions = new GaugeDefinitions().Define(Callers.Organisation, "v1", set.Build()).Define(Other, "v1", set.Build());
            var policy = new GivenPolicy(Callers.Organisation, "oxs:gauge.rt_reading:read");

            var log = new CapturedLog();

            using var host = await StartWithTheEngineAsync<GaugeStartup>(definitions, services =>
            {
                services.AddSingleton<IAbacPolicyReader>(policy);
                services.AddSingleton<IAbacSubjectFactory>(policy);
                services.AddAbacRuntime(new ConfigurationBuilder().Build());
            }, log);

            using var client = host.GetTestClient();

            // The route lists both to every user of the organisation, as the document lists every entity.
            JsonNode.Parse((await ReadAsync(client)).Body)!["types"]!.AsObject().Select(type => type.Key).Should().Equal("gauge.rt_alarm", "gauge.rt_reading");

            // No allow rule matches oxs:gauge.rt_alarm:read.
            using var denied = await client.SendAsync(Ask("query", "gauge.rt_alarm"));

            var refusal = await denied.Content.ReadAsStringAsync();

            denied.StatusCode.Should().Be(HttpStatusCode.Forbidden, refusal);
            refusal.Should().Contain("ACCESS_DENIED").And.Contain("gauge.rt_alarm");

            log.Exceptions.Should().BeEmpty("a refusal is an answer, and the engine asked no database for it");

            // oxs:gauge.rt_reading:read is allowed. A query that does not bind is answered 400 and
            // one that is denied 403; this one passes both and ends where the engine asks the
            // database for the rows, which nothing answers in this host: the driver finds no
            // server, and the engine answers 500 INTERNAL_ERROR.
            using var allowed = await client.SendAsync(Ask("query", "gauge.rt_reading"));

            var reached = await allowed.Content.ReadAsStringAsync();

            allowed.StatusCode.Should().Be(HttpStatusCode.InternalServerError, reached);
            JsonNode.Parse(reached)!["errors"]![0]!["code"]!.GetValue<string>().Should().Be("INTERNAL_ERROR");
            log.Exceptions.Should().ContainSingle().Which.Should().BeOfType<TimeoutException>()
                .Which.StackTrace.Should().Contain("MongoDB.Driver", "the query was bound and allowed, and failed at the database");

            // An organisation without a policy is not restricted: its query ends at the database as well.
            using var free = await client.SendAsync(Ask("query", "gauge.rt_alarm", Other));

            free.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            log.Exceptions.Should().HaveCount(2).And.AllBeOfType<TimeoutException>();
        }

        [Fact]
        public async Task ADateMember_IsADayOfTheCalendar_FromTheBuilderThroughTheEngineToTheRoute()
        {
            var set = new DynamicEntitySetBuilder("gauge", GaugeDefinitions.Prefix);

            set.Entity("inspection", "gauge_inspections")
                .Member("day", Kind.Date, storageName: "inspected_on", nullable: false)
                .Member("at", Kind.DateTime)
                .Array("holidays", Kind.Date);

            // The engine accepts what the builder writes of the kind, for a member and for the element of a list.
            var composition = DynamicEntityComposer.Compose(OxSchemaCheck.Build<GaugeStartup>().Registry.Model, set.Build(), new DynamicEntityOptions { Namespace = "gauge", Prefix = GaugeDefinitions.Prefix });

            composition.Findings.Should().BeEmpty();
            composition.Types.Should()
                .Contain("""{"name":"day","storageName":"inspected_on","kind":"date","nullable":false}""")
                .And.Contain("""{"name":"holidays","storageName":"holidays","kind":"array","of":{"kind":"date"},"nullable":true}""");

            using var host = await StartWithTheEngineAsync<GaugeStartup>(new GaugeDefinitions().Define(Callers.Organisation, "v1", set.Build()));
            using var client = host.GetTestClient();

            // The route publishes the kind in the format's own model.
            var published = JsonSerializer.Deserialize<OxSchemaEntitySet>((await ReadAsync(client)).Body, OxSchemaJson.Canonical)!.Types["gauge.rt_inspection"].Properties!;

            published.Single(member => member.Name == "day").Kind.Should().Be("date");
            published.Single(member => member.Name == "holidays").Of!.Kind.Should().Be("date");

            async Task<JsonNode> ExplainAsync(string pipeline)
            {
                using var answer = await client.SendAsync(Ask("explain", "gauge.rt_inspection", pipeline: pipeline));

                return JsonNode.Parse(await answer.Content.ReadAsStringAsync())!;
            }

            // The engine binds the member as a date: a day is its operand, an instant is not.
            var day = await ExplainAsync("""[{"match":{"day":{"gte":"2026-03-01"},"holidays":{"eq":"2026-12-25"}}}]""");

            day["valid"]!.GetValue<bool>().Should().BeTrue(day.ToJsonString());
            day["result"]!["columns"]!.AsArray().Single(column => column!["path"]!.GetValue<string>() == "day")!["kind"]!.GetValue<string>().Should().Be("date");

            var instant = await ExplainAsync("""[{"match":{"day":{"gte":"2026-03-01T08:00:00Z"}}}]""");

            instant["valid"]!.GetValue<bool>().Should().BeFalse();
            instant["errors"]!.ToJsonString().Should().Contain("INVALID_OPERAND");

            // The other way round, an instant is the operand of a dateTime.
            (await ExplainAsync("""[{"match":{"at":{"gte":"2026-03-01T08:00:00Z"}}}]"""))["valid"]!.GetValue<bool>().Should().BeTrue();
        }

        [Fact]
        public void AStorageNameOfTheCompilersOwn_IsRefusedByTheEngine_NotByTheBuilder()
        {
            // The engine keeps fields of its own under names that start with "__" while a pipeline runs.
            var set = new DynamicEntitySetBuilder("gauge", GaugeDefinitions.Prefix);

            set.Entity("reading", "gauge_readings").Member("level", Kind.Decimal, storageName: "__level");
            set.Entity("alarm", "gauge_alarms").Member("level", Kind.Decimal, storageName: "_level");

            var composition = DynamicEntityComposer.Compose(OxSchemaCheck.Build<GaugeStartup>().Registry.Model, set.Build(), new DynamicEntityOptions { Namespace = "gauge", Prefix = GaugeDefinitions.Prefix });

            composition.Entities.Should().Equal("gauge.rt_alarm");
            composition.Findings.Should().ContainSingle().Which.Code.Should().Be(global::OxQL.Model.BuildCodes.DynamicMemberInvalid);
        }

        [Fact]
        public async Task ABatch_AsksForTheCacheKeyOnce_AndBindsEveryQueryAgainstOneComposition()
        {
            var definitions = new GaugeDefinitions().Define(Callers.Organisation, "v1", GaugeDefinitions.Readings());
            var engine = new ContextEngine();

            using var host = await StartAsync<GaugeStartup>(definitions, engine: engine);
            using var client = host.GetTestClient();
            using var answer = await client.SendAsync(Ask("batch", "gauge.rt_reading", queries: 3));

            answer.StatusCode.Should().Be(HttpStatusCode.OK, await answer.Content.ReadAsStringAsync());

            // Once for the batch, which is one request, and once more for the set it then read: the engine keeps a set
            // only when the key is still the one it read the set for.
            definitions.Keys.Should().Be(2, "a batch is one request, and the set it read is confirmed by its key");
            definitions.Reads.Should().Be(1);
            engine.Contexts.Should().HaveCount(3);
            engine.Contexts.Select(context => context.Dynamic).Distinct().Should().ContainSingle().Which.Should().NotBeNull();

            // And a query is one request.
            using var single = await client.SendAsync(Ask("query", "gauge.rt_reading"));

            definitions.Keys.Should().Be(3);
            definitions.Reads.Should().Be(1);
        }

        [Fact]
        public async Task ASourceThatDoesNotAnswerWithinOxQLDynamicReadTimeoutMs_FailsTheRequestLikeOneThatThrows()
        {
            var log = new CapturedLog();
            var engine = new ContextEngine();

            using var host = await StartAsync<StalledGaugeStartup>(new GaugeDefinitions(), log, engine, settings: ("OxQL:Dynamic:ReadTimeoutMs", "50"));
            using var client = host.GetTestClient();
            using var listed = await client.SendAsync(Get(Entities));

            listed.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            listed.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

            using var queried = await client.SendAsync(Ask("query", "gauge.station"));

            queried.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            (await queried.Content.ReadAsStringAsync()).Should().Contain("INTERNAL_ERROR");
            engine.Contexts.Should().BeEmpty();

            // Contract 1 asks no source.
            using var first = await client.SendAsync(Ask("query", "gauge.station", contract: null));

            first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task ASetThatCannotBeReadAtAll_IsRefusedWhole_AndAnEntryThatCannotBeRead_IsLeftOut_NeitherFailsARequest()
        {
            static DynamicEntitySet Of(string types)
            {
                using var document = JsonDocument.Parse(types);

                return new DynamicEntitySet(document.RootElement.Clone(), new Dictionary<string, EntityStorage>
                {
                    ["gauge.rt_reading"] = new EntityStorage("gauge_readings", null),
                    ["gauge.rt_alarm"] = new EntityStorage("gauge_alarms", null),
                });
            }

            const string Members = """
                "properties":[{"name":"id","storageName":"_id","kind":"guid","nullable":false},{"name":"organizationId","storageName":"OrganizationId","kind":"guid","nullable":false}]
                """;

            var definitions = new GaugeDefinitions()

                // Not an object of entries.
                .Define(Callers.Organisation, "v1", Of("""["gauge.rt_reading"]"""))

                // One entry holds a text that is none: half of a surrogate pair.
                .Define(Other, "v1", Of($$$"""{"gauge.rt_alarm":{"entity":true,{{{Members}}}},"gauge.rt_reading":{"displayName":"\ud800","entity":true,{{{Members}}}}}"""));

            var log = new CapturedLog();
            var engine = new ContextEngine();

            using var host = await StartAsync<GaugeStartup>(definitions, log, engine);
            using var client = host.GetTestClient();

            var whole = await ReadAsync(client);

            whole.Body.Should().EndWith("\"types\":{}}");
            whole.Revision.Should().Be(DynamicEntityDocument.NoTypesRevision);
            log.Entries.Should().Contain(entry => entry.Level == LogLevel.Warning && entry.Message.Contains(global::OxQL.Model.BuildCodes.DynamicSetUnreadable, StringComparison.Ordinal));

            JsonNode.Parse((await ReadAsync(client, Other)).Body)!["types"]!.AsObject().Select(type => type.Key).Should().Equal("gauge.rt_alarm");

            // The service's own entities answer for both organisations.
            foreach (var organisation in new[] { Callers.Organisation, Other })
            {
                using var asked = await client.SendAsync(Ask("query", "gauge.station", organisation));

                asked.StatusCode.Should().Be(HttpStatusCode.OK, await asked.Content.ReadAsStringAsync());
            }

            engine.Contexts.Should().HaveCount(2);
            engine.Contexts[0].Dynamic?.Entities.Should().BeNullOrEmpty();
            engine.Contexts[1].Dynamic!.Entities.Should().Equal("gauge.rt_alarm");
        }

        [Fact]
        public async Task AServiceThatChecksADefinitionWhenItIsSaved_ComposesItAsARequestWould_WithoutASourceAndWithoutTheCache()
        {
            static DynamicEntitySet Set(params string[] entities)
            {
                var set = new DynamicEntitySetBuilder("gauge", GaugeDefinitions.Prefix);

                foreach (var entity in entities)
                    set.Entity(entity, "gauge_" + entity).Member("level", Kind.Decimal);

                return set.Build();
            }

            var definitions = new GaugeDefinitions().Define(Callers.Organisation, "v1", Set("reading"));

            using var host = await StartAsync<GaugeStartup>(definitions, settings: ("OxQL:Dynamic:MaxEntities", "2"));
            using var client = host.GetTestClient();

            // The singleton the hook registered: the host's model, its namespace and its configured limits.
            var models = host.Services.GetRequiredService<DynamicEntityModels>();

            models.Compose(Set("reading", "alarm")).Findings.Should().BeEmpty();

            var refused = models.Compose(Set("reading", "alarm", "weir"));

            refused.Entities.Should().Equal("gauge.rt_alarm", "gauge.rt_reading");
            refused.Findings.Should().ContainSingle().Which.Should().Match<BuildFinding>(finding =>
                finding.Code == global::OxQL.Model.BuildCodes.DynamicLimitExceeded && finding.Target == "gauge.rt_weir");

            // The id of an entity the service declares in code, written out: it is without the prefix, as every id of the service's own is.
            var own = new DynamicEntitySetBuilder(models);

            own.EntityWithId("gauge.station", "gauge_stations");

            models.Compose(own.Build()).Findings.Should().ContainSingle().Which.Should().Match<BuildFinding>(finding =>
                finding.Code == global::OxQL.Model.BuildCodes.DynamicEntityPrefixMissing && finding.Target == "gauge.station");

            // Nothing was asked of the source and nothing is kept: the route answers what the source has.
            definitions.Keys.Should().Be(0);
            definitions.Reads.Should().Be(0);
            JsonNode.Parse((await ReadAsync(client)).Body)!["types"]!.AsObject().Select(type => type.Key).Should().Equal("gauge.rt_reading");
        }
    }
}

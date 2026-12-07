using FluentAssertions;
using MassTransit;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Moq;
using Simplic.OxS.ABAC.Policy;
using Simplic.OxS.ABAC.Runtime;
using Simplic.OxS.Data;
using Simplic.OxS.Data.MongoDB;
using Simplic.OxS.Data.MongoDB.Abac;
using Simplic.OxS.Server.Abac;
using Simplic.OxS.Server.Abac.Sync;
using Simplic.OxS.Server.Extensions;
using Xunit;

namespace Simplic.OxS.Server.Test.Abac;

/// <summary>
/// Tests for the shared ABAC building blocks every service uses: the system-path exemption of
/// <see cref="AbacReadFilterProvider"/>, the pipeline filter and the automatic consumer registration.
/// </summary>
public class AbacFrameworkBuildingBlocksTest
{
    private const string Action = "oxs:contact.contact:read";
    private static readonly Guid OrgId = Guid.NewGuid();

    private readonly Mock<IAbacEvaluator> evaluator = new();
    private readonly Mock<IHttpContextAccessor> httpContextAccessor = new();

    public AbacFrameworkBuildingBlocksTest()
    {
        evaluator
            .Setup(x => x.BuildListFilterAsync(OrgId, Action, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbacDecisionResult { Decision = AbacDecision.Deny });
    }

    private static IRequestContext RequestContext()
    {
        var requestContext = new Mock<IRequestContext>();
        requestContext.SetupGet(x => x.OrganizationId).Returns(OrgId);
        return requestContext.Object;
    }

    private AbacReadFilterProvider CreateProvider()
        => new(evaluator.Object, RequestContext(), httpContextAccessor.Object);

    // ── System-path exemption ────────────────────────────────────────────────

    [Fact]
    public async Task GetReadFilterAsync_WithoutHttpContext_IsUnrestricted()
    {
        httpContextAccessor.SetupGet(x => x.HttpContext).Returns((HttpContext?)null);

        var result = await CreateProvider().GetReadFilterAsync(Action);

        result.Decision.Should().Be(AbacDecision.Allow);
        result.MongoDbFilterJson.Should().BeNull();
        evaluator.Verify(x => x.BuildListFilterAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetReadFilterAsync_InternalKeyRequest_IsUnrestricted()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Items[AuthorizeInternalApiKeyAttribute.AdmittedItemKey] = true;
        httpContextAccessor.SetupGet(x => x.HttpContext).Returns(httpContext);

        var result = await CreateProvider().GetReadFilterAsync(Action);

        result.Decision.Should().Be(AbacDecision.Allow);
        evaluator.Verify(x => x.BuildListFilterAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetReadFilterAsync_UserRequest_IsEvaluated()
    {
        httpContextAccessor.SetupGet(x => x.HttpContext).Returns(new DefaultHttpContext());

        var result = await CreateProvider().GetReadFilterAsync(Action);

        result.Decision.Should().Be(AbacDecision.Deny);
        evaluator.Verify(x => x.BuildListFilterAsync(OrgId, Action, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetReadFilterAsync_WithoutAccessor_EvaluatesEveryRead()
    {
        var result = await new AbacReadFilterProvider(evaluator.Object, RequestContext()).GetReadFilterAsync(Action);

        result.Decision.Should().Be(AbacDecision.Deny);
        evaluator.Verify(x => x.BuildListFilterAsync(OrgId, Action, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AddAbacRuntime_ResolvesProviderWithSystemPathExemption()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAbacRuntime(new ConfigurationBuilder().Build());
        services.AddScoped(_ => RequestContext());
        services.AddScoped(_ => evaluator.Object);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        // No HTTP request is active, so only the exempting constructor yields Allow.
        var result = await scope.ServiceProvider.GetRequiredService<IAbacReadFilterProvider>().GetReadFilterAsync(Action);

        result.Decision.Should().Be(AbacDecision.Allow);
    }

    [Fact]
    public void IsAdmitted_WithoutHttpContext_IsFalse()
        => AuthorizeInternalApiKeyAttribute.IsAdmitted(null).Should().BeFalse();

    // ── Pipeline filter ──────────────────────────────────────────────────────

    private static Mock<IAbacReadFilterProvider> FilterProvider(AbacDecision decision, string? filter = null)
    {
        var provider = new Mock<IAbacReadFilterProvider>();
        provider.Setup(p => p.GetReadFilterAsync(Action, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbacDecisionResult { Decision = decision, MongoDbFilterJson = filter });
        return provider;
    }

    private static readonly BsonDocument[] Pipeline = [new BsonDocument("$sort", new BsonDocument("Name", 1))];

    [Fact]
    public async Task PrependMatchAsync_AllowWithFilter_PrependsMatchStage()
    {
        var result = await AbacPipelineFilter.PrependMatchAsync(Pipeline, FilterProvider(AbacDecision.Allow, "{\"Name\":\"x\"}").Object, Action);

        result.Should().HaveCount(2);
        result[0].ToJson().Should().Be(new BsonDocument("$match", new BsonDocument("Name", "x")).ToJson());
        result[1].ToJson().Should().Be(Pipeline[0].ToJson());
    }

    [Fact]
    public async Task PrependMatchAsync_AllowWithoutFilter_PipelineUnchanged()
        => (await AbacPipelineFilter.PrependMatchAsync(Pipeline, FilterProvider(AbacDecision.Allow).Object, Action)).Should().Equal(Pipeline);

    [Fact]
    public async Task PrependMatchAsync_NoProvider_PipelineUnchanged()
        => (await AbacPipelineFilter.PrependMatchAsync(Pipeline, null, Action)).Should().Equal(Pipeline);

    [Fact]
    public async Task GetMatchAsync_Deny_ThrowsAccessDenied()
    {
        var act = () => AbacPipelineFilter.GetMatchAsync(FilterProvider(AbacDecision.Deny).Object, Action);

        (await act.Should().ThrowAsync<AbacAccessDeniedException>()).Which.Action.Should().Be(Action);
    }

    [Fact]
    public async Task GetMatchAsync_SuppressedScope_ProviderNotCalled()
    {
        var provider = FilterProvider(AbacDecision.Deny);

        using (AbacDataScope.SuppressReadFilter())
            (await AbacPipelineFilter.GetMatchAsync(provider.Object, Action)).Should().BeNull();

        provider.Verify(p => p.GetReadFilterAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RepositoryPipeline_UsesAbacReadAction()
    {
        var repository = new PipelineRepository(FilterProvider(AbacDecision.Allow, "{\"Name\":\"x\"}").Object);

        var result = await repository.Apply(Pipeline);

        result[0].ToJson().Should().Be(new BsonDocument("$match", new BsonDocument("Name", "x")).ToJson());
    }

    private sealed class PipelineRepository : MongoOrganizationRepositoryBase<PipelineDocument, OrganizationFilterBase>
    {
        public PipelineRepository(IAbacReadFilterProvider provider)
            : base(Mock.Of<IMongoContext>(), Mock.Of<IRequestContext>(), provider) { }

        protected override string? AbacReadAction => Action;

        protected override string GetCollectionName() => "pipeline";

        public Task<BsonDocument[]> Apply(IEnumerable<BsonDocument> pipeline) => ApplyAbacReadFilterAsync(pipeline);
    }

    public class PipelineDocument : OrganizationDocumentBase
    {
        public string Name { get; set; } = string.Empty;
    }

    // ── Consumer registration ────────────────────────────────────────────────

    [Fact]
    public void AddAbacConsumers_RegistersPolicySetActivatedConsumer()
    {
        var services = new ServiceCollection();

        services.AddMassTransit(c => AbacRuntimeExtension.AddAbacConsumers(c, "Contact", "v1"));

        services.Should().Contain(d => d.ServiceType == typeof(AbacPolicySetActivatedConsumer));
    }

    [Theory]
    [InlineData("Logistics", "v2", "simplic.oxs.logistics-v2.abac-policy-set-activated")]
    [InlineData("Contact", "v1", "simplic.oxs.contact-v1.abac-policy-set-activated")]
    public void PolicySetActivatedEndpointName_IsServiceSpecific(string serviceName, string apiVersion, string expected)
        => AbacRuntimeExtension.PolicySetActivatedEndpointName(serviceName, apiVersion).Should().Be(expected);
}

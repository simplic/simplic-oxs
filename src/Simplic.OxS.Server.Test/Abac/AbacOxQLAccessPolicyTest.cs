using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OxQL.AspNetCore.Scope;
using OxQL.Core.Engine;
using Simplic.OxS.ABAC.Policy;
using Simplic.OxS.ABAC.Runtime;
using Simplic.OxS.ABAC.Sync;
using Simplic.OxS.Server.Abac;
using Xunit;

namespace Simplic.OxS.Server.Test.Abac;

/// <summary>Tests for ABAC on OxQL queries, including the subject of the internal OxQL routes.</summary>
public class AbacOxQLAccessPolicyTest
{
    private static readonly Guid OrgId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly Mock<IAbacEvaluator> evaluator = new();
    private readonly Mock<IAbacPolicyReader> policyReader = new();
    private readonly HttpContextAccessor http = new() { HttpContext = new DefaultHttpContext() };

    private void Snapshot(AbacPolicySnapshotStatus status, bool allowAllWhenEmpty = false)
        => policyReader.Setup(x => x.GetSnapshotAsync(OrgId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbacPolicySnapshot { Status = status, AllowAllWhenEmpty = allowAllWhenEmpty });

    private void Decide(AbacDecision decision, string? filter = null)
        => evaluator.Setup(x => x.BuildListFilterAsync(OrgId, "oxs:logistics.tour:read", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbacDecisionResult { Decision = decision, MongoDbFilterJson = filter });

    private AbacOxQLAccessPolicy Policy(Guid? organization = null)
        => new(evaluator.Object, policyReader.Object, new DelegateOxQLScopeProvider(_ => organization ?? OrgId), http);

    [Fact]
    public async Task Entity_UsesRepositoryAction_AndPassesFilter()
    {
        Snapshot(AbacPolicySnapshotStatus.Loaded);
        Decide(AbacDecision.Allow, "{\"Name\":\"x\"}");

        (await Policy().EntityAsync("logistics.tour", default)).Should().Be(new EntityAccess(true, "{\"Name\":\"x\"}"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Entity_Denied_AlsoOnInternalKeyRequests(bool internalKey)
    {
        Snapshot(AbacPolicySnapshotStatus.Loaded);
        Decide(AbacDecision.Deny);
        if (internalKey)
            http.HttpContext!.Items[AuthorizeInternalApiKeyAttribute.AdmittedItemKey] = true;

        (await Policy().EntityAsync("logistics.tour", default)).Allowed.Should().BeFalse();
    }

    [Fact]
    public async Task Entity_AskedConcurrently_IsEvaluatedOnce()
    {
        Snapshot(AbacPolicySnapshotStatus.Loaded);
        Decide(AbacDecision.Allow);
        var policy = Policy();

        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => policy.EntityAsync("logistics.tour", default).AsTask())));

        evaluator.Verify(x => x.BuildListFilterAsync(OrgId, "oxs:logistics.tour:read", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task OrganizationWithoutPolicy_IsUnrestricted_WithoutSubject()
    {
        Snapshot(AbacPolicySnapshotStatus.ConfirmedEmpty, allowAllWhenEmpty: true);

        (await Policy().EntityAsync("logistics.tour", default)).Should().Be(EntityAccess.All);
        (await Policy().CollectionAsync("anything", default)).Should().Be(EntityAccess.All);
        evaluator.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(AbacPolicySnapshotStatus.Loaded)]
    [InlineData(AbacPolicySnapshotStatus.Unavailable)]
    [InlineData(AbacPolicySnapshotStatus.ConfirmedEmpty)]
    public async Task CollectionWithoutType_IsDenied(AbacPolicySnapshotStatus status)
    {
        Snapshot(status);

        (await Policy().CollectionAsync("anything", default)).Should().Be(EntityAccess.None);
    }

    [Fact]
    public async Task WithoutHttpContext_IsUnrestricted()
    {
        http.HttpContext = null;

        (await Policy().EntityAsync("logistics.tour", default)).Should().Be(EntityAccess.All);
    }

    // ── Subject of internal requests ─────────────────────────────────────────

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task SubjectFactory_UsesForwardedUser_OnlyWhenInternalKeyWasChecked(bool admitted, bool expected)
    {
        var provider = new Mock<IAbacSubjectAttributeProvider>();
        provider.Setup(p => p.GetAttributesAsync(UserId, OrgId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbacSubjectAttributes { Roles = ["viewer"] });

        http.HttpContext!.Request.Headers.Authorization = $"{Constants.HttpAuthorizationSchemeInternalKey} key";
        http.HttpContext.Request.Headers[Constants.HttpHeaderUserIdKey] = UserId.ToString();
        http.HttpContext.Request.Headers[Constants.HttpHeaderOrganizationIdKey] = OrgId.ToString();
        if (admitted)
            http.HttpContext.Items[AuthorizeInternalApiKeyAttribute.AdmittedItemKey] = true;

        var subject = await new AbacSubjectFactory(http, provider.Object, NullLogger<AbacSubjectFactory>.Instance).BuildSubjectAsync();

        (subject?.User.Id == UserId && subject.OrganizationId == OrgId).Should().Be(expected);
    }
}

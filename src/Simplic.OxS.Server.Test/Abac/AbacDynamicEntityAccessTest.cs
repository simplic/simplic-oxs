using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Moq;
using OxQL.AspNetCore.Scope;
using OxQL.Core.Engine;
using Simplic.OxS.ABAC.Compiled;
using Simplic.OxS.ABAC.Policy;
using Simplic.OxS.ABAC.Runtime;
using Simplic.OxS.Server.Abac;
using Xunit;

namespace Simplic.OxS.Server.Test.Abac;

/// <summary>
/// ABAC on a dynamic entity, an entity a service's users define at run time: the engine asks for
/// it by its id like for every other entity, so the action is <c>oxs:&lt;id&gt;:read</c>. The ids
/// are made at run time, which is why a policy names them by prefix. The policy and the evaluator
/// are the real ones; only the rule set and the subject are given.
/// </summary>
public class AbacDynamicEntityAccessTest
{
    private const string Daily = "analytics.kpi_daily";
    private const string Weekly = "analytics.kpi_weekly";

    private static readonly Guid OrgId = Guid.NewGuid();

    private static AbacOxQLAccessPolicy Policy(AbacPolicySnapshot snapshot)
    {
        var reader = new Mock<IAbacPolicyReader>();
        reader.Setup(x => x.GetSnapshotAsync(OrgId, It.IsAny<CancellationToken>())).ReturnsAsync(snapshot);

        var subjects = new Mock<IAbacSubjectFactory>();
        subjects.Setup(x => x.BuildSubjectAsync(It.IsAny<CancellationToken>())).ReturnsAsync(AbacTestData.Subject(OrgId));

        return new AbacOxQLAccessPolicy(
            new AbacEvaluator(reader.Object, subjects.Object, Mock.Of<ILogger<AbacEvaluator>>()),
            reader.Object,
            new DelegateOxQLScopeProvider(_ => OrgId),
            new HttpContextAccessor { HttpContext = new DefaultHttpContext() });
    }

    private static AbacPolicySnapshot Rules(params CompiledRule[] rules) => new()
    {
        Status = AbacPolicySnapshotStatus.Loaded,
        Source = AbacPolicySource.Redis,
        SetId = "set-1",
        Policies = [AbacTestData.Policy(OrgId, "p", rules)],
    };

    [Fact]
    public async Task APrefixRuleForTheNamespace_AllowsEveryDynamicEntityOfIt()
    {
        var policy = Policy(Rules(AbacTestData.Rule(AbacEffect.Allow, ["oxs:analytics.*"])));

        (await policy.EntityAsync(Daily, default)).Should().Be(EntityAccess.All);
        (await policy.EntityAsync(Weekly, default)).Should().Be(EntityAccess.All);
        (await policy.EntityAsync("logistics.tour", default)).Allowed.Should().BeFalse("the prefix is the namespace's");
    }

    [Fact]
    public async Task APolicyWithoutAMatchingAllowRule_DeniesADynamicEntity()
    {
        var policy = Policy(Rules(AbacTestData.Rule(AbacEffect.Allow, ["oxs:logistics.tour:read"])));

        (await policy.EntityAsync(Daily, default)).Should().Be(EntityAccess.None);
    }

    [Fact]
    public async Task ARuleForOneId_AllowsThatEntityAndNoOther()
    {
        var policy = Policy(Rules(AbacTestData.Rule(AbacEffect.Allow, [$"oxs:{Daily}:read"], mongoFilter: "{\"region\":\"north\"}")));

        (await policy.EntityAsync(Daily, default)).Should().Be(new EntityAccess(true, "{\"region\":\"north\"}"));
        (await policy.EntityAsync(Weekly, default)).Allowed.Should().BeFalse();
    }

    [Fact]
    public async Task ADenyRuleForOneId_StandsAgainstThePrefixRule()
    {
        var policy = Policy(Rules(
            AbacTestData.Rule(AbacEffect.Allow, ["oxs:analytics.*"], ruleId: "allow"),
            AbacTestData.Rule(AbacEffect.Deny, [$"oxs:{Weekly}:read"], ruleId: "deny")));

        (await policy.EntityAsync(Daily, default)).Allowed.Should().BeTrue();
        (await policy.EntityAsync(Weekly, default)).Allowed.Should().BeFalse();
    }

    [Fact]
    public async Task AnOrganisationWithoutAPolicy_ReadsEveryDynamicEntity()
    {
        var policy = Policy(new AbacPolicySnapshot { Status = AbacPolicySnapshotStatus.ConfirmedEmpty, AllowAllWhenEmpty = true });

        (await policy.EntityAsync(Daily, default)).Should().Be(EntityAccess.All);
    }
}

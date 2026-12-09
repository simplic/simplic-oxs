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
using Simplic.OxS.Server.Abac.Sync;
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

    private static AbacEvaluator Evaluator(AbacPolicySnapshot snapshot)
    {
        var reader = new Mock<IAbacPolicyReader>();
        reader.Setup(x => x.GetSnapshotAsync(OrgId, It.IsAny<CancellationToken>())).ReturnsAsync(snapshot);

        var subjects = new Mock<IAbacSubjectFactory>();
        subjects.Setup(x => x.BuildSubjectAsync(It.IsAny<CancellationToken>())).ReturnsAsync(AbacTestData.Subject(OrgId));

        return new AbacEvaluator(reader.Object, subjects.Object, Mock.Of<ILogger<AbacEvaluator>>());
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
    public async Task APrefixRuleForTheNamespace_IsNoReadOnlyGrant_ItAllowsTheWritesOfTheNamespaceToo()
    {
        // Why it matters: a dynamic entity that does not exist yet can only be named by prefix,
        // and the one prefix the matcher has is the trailing '*'. Whoever writes
        // 'oxs:analytics.*' to let users read the dynamic entities of the namespace also allows
        // every other action under it: the read of the service's own entities, and their writes
        // (AbacWriteFilter asks for 'oxs:<entity id>:write' through the same evaluator).
        // A read-only grant for all dynamic entities of a namespace cannot be expressed with
        // the matcher as it is; OX_SCHEMA.md section 1.16 says so and lists it as open. This
        // test states what happens, so that a change to the matcher is a decision and not an accident.
        var evaluator = Evaluator(Rules(AbacTestData.Rule(AbacEffect.Allow, ["oxs:analytics.*"])));

        (await evaluator.BuildListFilterAsync(OrgId, $"oxs:{Daily}:read")).Decision.Should().Be(AbacDecision.Allow);
        (await evaluator.BuildListFilterAsync(OrgId, "oxs:analytics.data_structure:read")).Decision.Should().Be(AbacDecision.Allow);
        (await evaluator.BuildListFilterAsync(OrgId, "oxs:analytics.data_structure:write")).Decision.Should().Be(AbacDecision.Allow);

        // A rule that names an entity in full grants its read and nothing else.
        var narrow = Evaluator(Rules(AbacTestData.Rule(AbacEffect.Allow, [$"oxs:{Daily}:read"])));

        (await narrow.BuildListFilterAsync(OrgId, $"oxs:{Daily}:read")).Decision.Should().Be(AbacDecision.Allow);
        (await narrow.BuildListFilterAsync(OrgId, $"oxs:{Daily}:write")).Decision.Should().Be(AbacDecision.Deny);
        (await narrow.BuildListFilterAsync(OrgId, "oxs:analytics.data_structure:write")).Decision.Should().Be(AbacDecision.Deny);
    }

    [Fact]
    public async Task AServiceThatListsActionPrefixes_DropsTheNamespaceRule_UnlessItListsTheNamespace()
    {
        // Why it matters: Abac:Sync:ActionPrefixes keeps the rules a service serves and drops the
        // rest when the policy is read. A service whose name is not the namespace of its
        // entities (data-analytics, entities under analytics) and that lists only the prefix of
        // its name loses 'oxs:analytics.*', and with it every dynamic entity for an
        // organisation that has a policy: the policy is loaded, and no allow rule is left.
        CompiledPolicy[] policies = [AbacTestData.Policy(OrgId, "p", AbacTestData.Rule(AbacEffect.Allow, ["oxs:analytics.*"]))];

        AbacActionPrefixFilter.IsRelevant(["oxs:analytics.*"], ["oxs:data-analytics."]).Should().BeFalse();
        AbacActionPrefixFilter.Apply(policies, ["oxs:data-analytics."]).Should().BeEmpty();

        var dropped = Policy(new AbacPolicySnapshot
        {
            Status = AbacPolicySnapshotStatus.Loaded,
            Source = AbacPolicySource.Redis,
            SetId = "set-1",
            Policies = AbacActionPrefixFilter.Apply(policies, ["oxs:data-analytics."]),
        });

        (await dropped.EntityAsync(Daily, default)).Allowed.Should().BeFalse("the organisation has a policy and the service kept no rule of it");

        // The service lists the namespace prefix as well, or no prefix at all.
        AbacActionPrefixFilter.Apply(policies, ["oxs:data-analytics.", "oxs:analytics."]).Should().ContainSingle();
        AbacActionPrefixFilter.Apply(policies, []).Should().ContainSingle();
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

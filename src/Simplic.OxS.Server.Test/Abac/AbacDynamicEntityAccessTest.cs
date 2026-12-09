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
/// are made at run time, which is why a policy names them by prefix, and every one of them is
/// <c>&lt;namespace&gt;.&lt;prefix&gt;&lt;rest&gt;</c>, which no id of an entity declared in code is: the
/// pattern <c>oxs:&lt;namespace&gt;.&lt;prefix&gt;*</c> is the grant for them. The policy and the
/// evaluator are the real ones; only the rule set and the subject are given.
/// </summary>
public class AbacDynamicEntityAccessTest
{
    /// <summary>The rule for the dynamic entities of the namespace <c>analytics</c> under the prefix <c>ds_</c>.</summary>
    private const string Dynamic = "oxs:analytics.ds_*";

    private const string Daily = "analytics.ds_kpi_daily";
    private const string Weekly = "analytics.ds_kpi_weekly";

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
    public async Task TheRuleForThePrefix_AllowsTheReadOfEveryDynamicEntity_PresentAndFuture()
    {
        var policy = Policy(Rules(AbacTestData.Rule(AbacEffect.Allow, [Dynamic])));

        (await policy.EntityAsync(Daily, default)).Should().Be(EntityAccess.All);
        (await policy.EntityAsync(Weekly, default)).Should().Be(EntityAccess.All);
        (await policy.EntityAsync("analytics.ds_defined_next_year", default)).Should().Be(EntityAccess.All, "the rule names no entity, so it needs none to exist");

        // The id the package's builder makes of a name is one the rule matches.
        var id = new Simplic.OxS.Server.OxSchema.DynamicEntitySetBuilder("analytics", "ds_").IdOf("trip_cost");

        id.Should().Be("analytics.ds_trip_cost");
        (await policy.EntityAsync(id, default)).Should().Be(EntityAccess.All);

        // A further segment after the name is still the same entity's id space.
        (await policy.EntityAsync("analytics.ds_trip.cost", default)).Should().Be(EntityAccess.All);
    }

    [Fact]
    public async Task TheRuleForThePrefix_AllowsNoActionOfAnEntityDeclaredInCode()
    {
        // Why it holds: a host that declares an entity in code under the namespace of its dynamic
        // entities whose name starts with the prefix does not start (the hosting tests show it for
        // a current id and for a retired one). So no id of the service's own starts with
        // 'analytics.ds_', and no action made of such an id starts with 'oxs:analytics.ds_'.
        var policy = Policy(Rules(AbacTestData.Rule(AbacEffect.Allow, [Dynamic])));
        var evaluator = Evaluator(Rules(AbacTestData.Rule(AbacEffect.Allow, [Dynamic])));

        (await policy.EntityAsync("analytics.data_structure", default)).Should().Be(EntityAccess.None);
        (await policy.EntityAsync("analytics.ds", default)).Should().Be(EntityAccess.None, "'ds' does not start with 'ds_'");
        (await policy.EntityAsync("analytics.dsx", default)).Should().Be(EntityAccess.None);
        (await policy.EntityAsync("logistics.ds_tour", default)).Should().Be(EntityAccess.None, "the prefix is the one of this namespace");

        (await evaluator.BuildListFilterAsync(OrgId, "oxs:analytics.data_structure:read")).Decision.Should().Be(AbacDecision.Deny);
        (await evaluator.BuildListFilterAsync(OrgId, "oxs:analytics.data_structure:write")).Decision.Should().Be(AbacDecision.Deny);
        (await evaluator.BuildListFilterAsync(OrgId, "oxs:analytics.ds:write")).Decision.Should().Be(AbacDecision.Deny);
    }

    [Theory]
    [InlineData("oxs:analytics.ds_kpi_daily:read", true)]
    [InlineData("oxs:analytics.ds_x:read", true)]
    [InlineData("OXS:Analytics.DS_x:read", true)]
    [InlineData("oxs:analytics.ds_:read", true)]
    [InlineData("oxs:analytics.ds:read", false)]
    [InlineData("oxs:analytics.d:read", false)]
    [InlineData("oxs:analytics.data_structure:read", false)]
    [InlineData("oxs:analytics.data_structure:write", false)]
    [InlineData("oxs:analytics:read", false)]
    [InlineData("oxs:data-analytics.ds_x:read", false)]
    public void TheMatcher_ReadsTheRuleForThePrefix_AsTheStartOfAnAction(string action, bool matches)
    {
        AbacEvaluator.ActionMatches([Dynamic], action).Should().Be(matches);
    }

    [Fact]
    public async Task TheRuleForThePrefix_IsAPrefix_SoItAllowsWhateverElseAServiceNamesUnderIt()
    {
        // What the rule is in the matcher: everything that starts with 'oxs:analytics.ds_'. The
        // package asks for one action of a dynamic entity, its read (AbacOxQLAccessPolicy), and
        // nothing writes one through it. The actions of repositories and endpoints are texts a
        // service writes in its code (AbacReadAction, [AbacWrite]): one that starts with the
        // prefix of the dynamic entities would be allowed with them. This test states what
        // happens, so that a change to the matcher is a decision and not an accident.
        var evaluator = Evaluator(Rules(AbacTestData.Rule(AbacEffect.Allow, [Dynamic])));

        (await evaluator.BuildListFilterAsync(OrgId, $"oxs:{Daily}:read")).Decision.Should().Be(AbacDecision.Allow);
        (await evaluator.BuildListFilterAsync(OrgId, $"oxs:{Daily}:write")).Decision.Should().Be(AbacDecision.Allow);
    }

    [Fact]
    public async Task ADenyRuleForThePrefix_ClosesTheDynamicEntities_AndLeavesTheOnesDeclaredInCode()
    {
        var policy = Policy(Rules(
            AbacTestData.Rule(AbacEffect.Allow, ["oxs:analytics.*"], ruleId: "allow"),
            AbacTestData.Rule(AbacEffect.Deny, [Dynamic], ruleId: "deny")));

        (await policy.EntityAsync(Daily, default)).Allowed.Should().BeFalse();
        (await policy.EntityAsync("analytics.data_structure", default)).Allowed.Should().BeTrue();
    }

    [Fact]
    public async Task AServiceThatListsActionPrefixes_KeepsTheRuleForThePrefix_WhereItListsTheNamespaceOrThePrefix()
    {
        // Abac:Sync:ActionPrefixes keeps a rule where its pattern can match an action under a
        // listed prefix. The rule for the dynamic entities is under the namespace, so it is kept
        // by the same entry that keeps the rules of the service's own entities, and dropped by a
        // service that lists only the prefix of its name (data-analytics, entities under analytics).
        CompiledPolicy[] policies = [AbacTestData.Policy(OrgId, "p", AbacTestData.Rule(AbacEffect.Allow, [Dynamic]))];

        AbacActionPrefixFilter.IsRelevant([Dynamic], []).Should().BeTrue();
        AbacActionPrefixFilter.IsRelevant([Dynamic], ["oxs:analytics."]).Should().BeTrue();
        AbacActionPrefixFilter.IsRelevant([Dynamic], ["oxs:analytics.ds_"]).Should().BeTrue();
        AbacActionPrefixFilter.IsRelevant([Dynamic], ["oxs:"]).Should().BeTrue();
        AbacActionPrefixFilter.IsRelevant([Dynamic], ["oxs:data-analytics."]).Should().BeFalse();
        AbacActionPrefixFilter.IsRelevant([Dynamic], ["oxs:analytics.data_structure:"]).Should().BeFalse();

        AbacPolicySnapshot Kept(params string[] prefixes) => new()
        {
            Status = AbacPolicySnapshotStatus.Loaded,
            Source = AbacPolicySource.Redis,
            SetId = "set-1",
            Policies = AbacActionPrefixFilter.Apply(policies, prefixes),
        };

        (await Policy(Kept("oxs:data-analytics.", "oxs:analytics.")).EntityAsync(Daily, default)).Should().Be(EntityAccess.All);
        (await Policy(Kept("oxs:data-analytics.")).EntityAsync(Daily, default)).Allowed.Should().BeFalse("the organisation has a policy and the service kept no rule of it");
    }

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
        // Why it matters: whoever writes 'oxs:analytics.*' to let users read the dynamic
        // entities of the namespace also allows every other action under it: the read of the
        // service's own entities, and their writes (AbacWriteFilter asks for
        // 'oxs:<entity id>:write' through the same evaluator). The rule for the dynamic
        // entities is the one for their prefix, 'oxs:analytics.ds_*'; OX_SCHEMA.md section 1.16
        // says so. This test states what the wider rule does, so that nobody takes it for the
        // narrower one.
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

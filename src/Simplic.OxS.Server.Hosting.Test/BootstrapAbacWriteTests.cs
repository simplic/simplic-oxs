using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Simplic.OxS.ABAC.Policy;
using Simplic.OxS.ABAC.Runtime;
using Simplic.OxS.Data.MongoDB.Abac;
using Simplic.OxS.Server.Abac;
using Simplic.OxS.Server.Controller;
using Simplic.OxS.Server.Extensions;
using Simplic.OxS.Server.Hosting.Test.Fixtures;

namespace Simplic.OxS.Server.Hosting.Test
{
    /// <summary>A host with ABAC checks the write action of an endpoint before the endpoint runs.</summary>
    public sealed class BootstrapAbacWriteTests
    {
        private const string Conditions = """{"Department":"hr"}""";

        /// <summary>Allows one action, allows another with conditions, denies the rest.</summary>
        private sealed class Rules : IAbacEvaluator
        {
            public Task<AbacDecisionResult> BuildListFilterAsync(Guid organizationId, string action, CancellationToken ct = default) =>
                Task.FromResult(action switch
                {
                    "oxs:locker.open:write" => new AbacDecisionResult { Decision = AbacDecision.Allow },
                    "oxs:locker.conditional:write" => new AbacDecisionResult { Decision = AbacDecision.Allow, MongoDbFilterJson = Conditions },
                    _ => new AbacDecisionResult { Decision = AbacDecision.Deny },
                });

            public Task<AbacDecisionResult> AuthorizeAsync(Guid organizationId, string action, CancellationToken ct = default) => throw new NotSupportedException();

            public Task<AbacDecisionResult> AuthorizeAsync(Guid organizationId, string action, IReadOnlyDictionary<string, object?> resource, CancellationToken ct = default) => throw new NotSupportedException();

            public Task<AbacDecisionResult> BuildSearchFilterAsync(Guid organizationId, string action, CancellationToken ct = default) => throw new NotSupportedException();

            public Task<bool> HasDenyRulesForActionAsync(Guid organizationId, string action, CancellationToken ct = default) => throw new NotSupportedException();
        }

        private static async Task<(HttpStatusCode Status, string Body)> SendAsync(string method, string route, bool abac = true, bool internalKey = false)
        {
            using var host = abac
                ? await BootstrapHost.StartAsync<AbacLockerStartup>(services =>
                {
                    services.AddDistributedMemoryCache();
                    services.Replace(ServiceDescriptor.Scoped<IAbacEvaluator, Rules>());
                })
                : await BootstrapHost.StartAsync<LockerStartup>(services => services.AddDistributedMemoryCache());

            using var client = host.GetTestClient();
            using var message = new HttpRequestMessage(new HttpMethod(method), "/locker-api/v1/" + route);

            if (internalKey)
                message.Headers.TryAddWithoutValidation("Authorization", $"i-api-key {BootstrapHost.InternalApiKey}");
            else
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Callers.Bearer());

            using var response = await client.SendAsync(message);

            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        [Theory]
        [InlineData("POST")]
        [InlineData("PUT")]
        [InlineData("PATCH")]
        [InlineData("DELETE")]
        public async Task ADeniedWrite_Is403_AndTheActionDoesNotRun(string method)
        {
            LockerController.Runs = 0;

            (await SendAsync(method, "locker")).Status.Should().Be(HttpStatusCode.Forbidden);

            LockerController.Runs.Should().Be(0);
        }

        [Theory]
        [InlineData("GET", "locker", "none")]
        [InlineData("POST", "locker/search", "none")]
        [InlineData("POST", "locker/open", "oxs:locker.open:write unrestricted")]
        public async Task WhatNeedsNoWriteAction_OrHasIt_Runs(string method, string route, string scope)
            => (await SendAsync(method, route)).Should().Be((HttpStatusCode.OK, scope));

        [Fact]
        public async Task ConditionsOfTheRules_ReachTheAction()
        {
            var (status, body) = await SendAsync("POST", "locker/conditional");

            status.Should().Be(HttpStatusCode.OK);
            body.Should().StartWith("oxs:locker.conditional:write").And.Contain("Department").And.Contain("hr");
        }

        [Fact]
        public async Task AHostWithoutAbac_ChecksNothing()
            => (await SendAsync("POST", "locker", abac: false)).Should().Be((HttpStatusCode.OK, "none"));

        [Fact]
        public async Task ACheckedInternalKey_IsExempt()
            => (await SendAsync("POST", "internal/locker", internalKey: true)).Status.Should().Be(HttpStatusCode.OK);

        [Fact]
        public void TheGuard_FindsWritingEndpointsWithoutDeclaration()
            => AbacWriteFilter.FindUnprotectedEndpoints(new TypeSet([typeof(LockerController), typeof(InternalLockerController), typeof(LooseController)]))
                .Should().Equal("LooseController.AnyVerb", "LooseController.Post");
    }

    /// <summary>Answers the write scope its actions run in.</summary>
    [ApiController]
    [Authorize]
    [Route("locker")]
    [AbacWrite("oxs:locker.locker:write")]
    public class LockerController : OxSController
    {
        /// <summary>How many actions ran.</summary>
        public static int Runs { get; set; }

        [HttpGet, HttpPost, HttpPut, HttpPatch, HttpDelete]
        public ContentResult Any() => Answer();

        [HttpPost("search")]
        [AbacNoWrite("reads only")]
        public ContentResult Search() => Answer();

        [HttpPost("open")]
        [AbacWrite("oxs:locker.open:write")]
        public ContentResult Open() => Answer();

        [HttpPost("conditional")]
        [AbacWrite("oxs:locker.conditional:write")]
        public ContentResult Conditional() => Answer();

        private ContentResult Answer()
        {
            Runs++;

            return Content(AbacWriteScope.Current is { } scope ? $"{scope.Action} {scope.Conditions?.ToString() ?? "unrestricted"}" : "none");
        }
    }

    /// <summary>A route between services, with a write action the caller does not have.</summary>
    [ApiController]
    [Route("internal/locker")]
    [AbacWrite("oxs:locker.locker:write")]
    public class InternalLockerController : OxSInternalController
    {
        [HttpPost]
        public IActionResult Post() => Ok();
    }

    /// <summary>Declares no write action; mapped by no host.</summary>
    public class LooseController : ControllerBase
    {
        [HttpGet]
        public IActionResult Get() => Ok();

        [HttpPost]
        public IActionResult Post() => Ok();

        [Route("any")]
        public IActionResult AnyVerb() => Ok();
    }

    /// <summary>A service with the locker routes.</summary>
    public class LockerStartup(IConfiguration configuration, IWebHostEnvironment environment) : HostingStartup(configuration, environment)
    {
        protected override string ServiceName => "Locker";

        protected override Type[] EntityTypes => [];

        protected override Type[] Controllers => [typeof(LockerController), typeof(InternalLockerController)];
    }

    /// <summary>
    /// The same service with ABAC, registered where services register it: before the bootstrap adds its own MVC filters.
    /// </summary>
    public class AbacLockerStartup(IConfiguration configuration, IWebHostEnvironment environment) : LockerStartup(configuration, environment)
    {
        protected override void RegisterServices(IServiceCollection services) => services.AddAbacRuntime(new ConfigurationBuilder().Build());
    }
}

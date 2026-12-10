using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OxQL.Core.Binding;
using OxQL.Core.Engine;
using OxQL.Core.Models;
using Simplic.OxS.Server.Abac;
using Simplic.OxS.Server.Extensions;
using Simplic.OxS.Server.Hosting.Test.Fixtures;

namespace Simplic.OxS.Server.Hosting.Test
{
    /// <summary>A host with ABAC hands its access policy to the query engine; a host without has none.</summary>
    public sealed class BootstrapAbacQueryTests
    {
        private sealed class AccessEngine : IQueryEngine
        {
            public List<IEntityAccessPolicy?> Access { get; } = [];

            public Task<QueryOutcome> ExecuteAsync(QueryRequest request, RequestContext context, CancellationToken cancellationToken = default)
            {
                Access.Add(context.Access);

                return Task.FromResult(QueryOutcome.Of(Refusal.ReadDenied(request.EntityType)));
            }

            public Task<ExplainOutcome> ExplainAsync(ExplainRequest request, RequestContext context, CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task TheEngine_GetsTheAccessPolicyOfAnAbacHost_AndItsRefusalIs403(bool abac)
        {
            var engine = new AccessEngine();

            using var host = BootstrapHost.Build<ParcelStartup>(null, "Production", services =>
            {
                new AnsweringEngine().Register(services);
                services.AddSingleton<IQueryEngine>(engine);

                if (abac)
                    services.AddAbacRuntime(new ConfigurationBuilder().Build());
            });

            await host.StartAsync();

            using var client = host.GetTestClient();
            using var message = new HttpRequestMessage(HttpMethod.Post, "/parcel-api/v1/OxQL/query")
            {
                Content = new StringContent("""{"entityType":"parcel.parcel","pipeline":[]}""", Encoding.UTF8, "application/json"),
            };
            message.Headers.Add("X-OxQL-Contract", "2");
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Callers.Bearer());

            using var response = await client.SendAsync(message);

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (engine.Access.Should().ContainSingle().Subject is AbacOxQLAccessPolicy).Should().Be(abac);
        }
    }
}

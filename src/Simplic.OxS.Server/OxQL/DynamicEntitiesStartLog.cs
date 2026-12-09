using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

namespace Simplic.OxS.Server.OxQL;

/// <summary>
/// Writes, once while the host starts, that the service has dynamic entities: the namespace
/// their ids are under, the prefix their names start with and the source that reads them. What an organisation defines is read
/// with its first query, so the line is all a start can say of them.
/// </summary>
internal sealed class DynamicEntitiesStartLog(string @namespace, string prefix, Type source, ILoggerFactory loggers) : IStartupFilter
{
    /// <inheritdoc/>
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
        app =>
        {
            loggers.CreateLogger("Simplic.OxS.Server.OxQL").LogInformation(
                "OxQL dynamic entities: namespace {Namespace}, name prefix {Prefix}, read per organisation by {Source}; GET /schema/entities publishes them",
                @namespace,
                prefix,
                source.FullName);

            next(app);
        };
}

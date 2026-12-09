using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OxQL.AspNetCore;
using OxQL.AspNetCore.Controllers;
using OxQL.Core.Attributes;
using OxQL.Model;
using OxQL.Model.Dynamic;
using Simplic.OxS.Data;
using Simplic.OxS.Server.Controller;
using Simplic.OxS.Server.OxQL;
using Simplic.OxS.Server.OxSchema;

namespace Simplic.OxS.Server.Hosting.Test.Fixtures
{
    /// <summary>The entity the gauge service declares in code.</summary>
    [OxQLType("gauge.station", "gauge.station")]
    public class Station : IDocument<Guid>
    {
        public Guid Id { get; set; }

        public Guid OrganizationId { get; set; }

        public bool IsDeleted { get; set; }

        public string Name { get; set; } = "";
    }

    /// <summary>
    /// What the users of the gauge service defined, per organisation, as a test writes it: the
    /// set and a version beside it, which is the cache key.
    /// </summary>
    public sealed class GaugeDefinitions
    {
        private readonly ConcurrentDictionary<Guid, (string Key, DynamicEntitySet Set)> sets = new();
        private int reads;
        private int keys;

        /// <summary>How often a set was read.</summary>
        public int Reads => reads;

        /// <summary>How often a cache key was asked for.</summary>
        public int Keys => keys;

        /// <summary>Gives the organisation a set under a cache key.</summary>
        public GaugeDefinitions Define(Guid organisation, string key, DynamicEntitySet set)
        {
            sets[organisation] = (key, set);

            return this;
        }

        internal string? KeyOf(Guid organisation)
        {
            Interlocked.Increment(ref keys);

            return sets.TryGetValue(organisation, out var defined) ? defined.Key : null;
        }

        internal DynamicEntitySet Read(Guid organisation)
        {
            Interlocked.Increment(ref reads);

            return sets[organisation].Set;
        }

        /// <summary>
        /// The readings an organisation defined, written with the package's builder: every kind a
        /// dynamic entity has, an object, a list of scalars and a list of objects.
        /// </summary>
        public static DynamicEntitySet Readings(string @namespace = "gauge", string collection = "gauge_readings", bool withNote = false)
        {
            var set = new DynamicEntitySetBuilder(@namespace);

            var position = set.Type("position", "Where a gauge stands.")
                .Member("lat", Kind.Decimal, nullable: false)
                .Member("lon", Kind.Decimal, nullable: false);

            var sample = set.Type("sample")
                .Member("at", Kind.DateTime, storageName: "at_utc", nullable: false)
                .Member("level", Kind.Decimal);

            var reading = set.Entity("reading", collection, displayName: "Reading", description: "A level a gauge reported.")
                .Member("station", Kind.String, displayName: "Station")
                .Member("level", Kind.Decimal, storageName: "level_cm", displayName: "Level", description: "The level in centimetres.")
                .Member("count", Kind.Long)
                .Member("valid", Kind.Bool)
                .Member("day", Kind.DateTime)
                .Member("stationId", Kind.Guid, storageName: "station_id")
                .Member("raw", Kind.Unknown)
                .Object("position", position)
                .Array("tags", Kind.String)
                .Array("samples", sample);

            if (withNote)
                reading.Member("note", Kind.String);

            return set.Build();
        }
    }

    /// <summary>The source the gauge service names: created per request, over what the test defined.</summary>
    public sealed class GaugeSource(GaugeDefinitions definitions) : IDynamicEntitySource
    {
        /// <inheritdoc/>
        public ValueTask<string?> CacheKeyAsync(Guid organisation, CancellationToken cancellationToken) =>
            ValueTask.FromResult(definitions.KeyOf(organisation));

        /// <inheritdoc/>
        public ValueTask<DynamicEntitySet> ReadAsync(Guid organisation, CancellationToken cancellationToken) =>
            ValueTask.FromResult(definitions.Read(organisation));
    }

    /// <summary>A service with dynamic entities under the namespace of the entity it declares in code, which is its name.</summary>
    public class GaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : HostingStartup(configuration, environment)
    {
        protected override string ServiceName => "Gauge";

        protected override Type[] EntityTypes => [typeof(Station)];

        protected override Type[] Controllers => [typeof(OxQLController), typeof(SchemaController)];

        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities) => entities.UseSource<GaugeSource>();
    }

    /// <summary>
    /// A service without entities of its own, whose dynamic entities are under a namespace that
    /// is not its name: the one service that chooses.
    /// </summary>
    public class NamedGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override Type[] EntityTypes => [];

        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities)
        {
            entities.UseSource<GaugeSource>();
            entities.Namespace = "readings";
        }
    }

    /// <summary>
    /// A service whose name is no first segment of an entity id and whose own entity is under
    /// <c>gauge</c>: its dynamic entities are under <c>gauge</c> without a word of it.
    /// </summary>
    public class GaugeHubStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override string ServiceName => "Gauge-Hub";
    }

    /// <summary>A service without entities of its own, whose name is no first segment of an entity id, and that names no other.</summary>
    public class EntitylessGaugeHubStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeHubStartup(configuration, environment)
    {
        protected override Type[] EntityTypes => [];
    }

    /// <summary>A service that says of its namespace what it is anyway: the one of its own entities.</summary>
    public class OwnNamespaceGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities)
        {
            entities.UseSource<GaugeSource>();
            entities.Namespace = "gauge";
        }
    }

    /// <summary>A service with an entity of its own under <c>gauge</c> that names another namespace for its dynamic ones.</summary>
    public class ForeignNamespaceGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities)
        {
            entities.UseSource<GaugeSource>();
            entities.Namespace = "readings";
        }
    }

    /// <summary>An entity of the gauge service under another first segment than <c>gauge</c>.</summary>
    [OxQLType("basin.weir", "basin.weir")]
    public class Weir : IDocument<Guid>
    {
        public Guid Id { get; set; }

        public Guid OrganizationId { get; set; }

        public bool IsDeleted { get; set; }
    }

    /// <summary>A service whose own entities are under two first segments, neither of them its name, and that names none.</summary>
    public class TwoNamespaceGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override string ServiceName => "Water";

        protected override Type[] EntityTypes => [typeof(Station), typeof(Weir)];
    }

    /// <summary>The same service, naming the one of the two its dynamic entities are under.</summary>
    public class TwoNamespaceNamedGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : TwoNamespaceGaugeStartup(configuration, environment)
    {
        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities)
        {
            entities.UseSource<GaugeSource>();
            entities.Namespace = "basin";
        }
    }

    /// <summary>An entity whose id has one segment, as ids were declared before they named their service.</summary>
    [OxQLType("flume", "flume")]
    public class Flume : IDocument<Guid>
    {
        public Guid Id { get; set; }

        public Guid OrganizationId { get; set; }

        public bool IsDeleted { get; set; }
    }

    /// <summary>A service whose only entity has an id of one segment: the query engine reads that segment as its namespace.</summary>
    public class OneSegmentGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override Type[] EntityTypes => [typeof(Flume)];
    }

    /// <summary>An entity under a first segment no dynamic entity can be under.</summary>
    [OxQLType("gauge-hub.sluice", "sluice")]
    public class Sluice : IDocument<Guid>
    {
        public Guid Id { get; set; }

        public Guid OrganizationId { get; set; }

        public bool IsDeleted { get; set; }
    }

    /// <summary>A service whose only entity is under a first segment that is no namespace of a dynamic entity.</summary>
    public class UnusableNamespaceGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeHubStartup(configuration, environment)
    {
        protected override Type[] EntityTypes => [typeof(Sluice)];
    }

    /// <summary>A service that names a namespace and no source: it has no dynamic entities.</summary>
    public class SourcelessGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities) => entities.Namespace = "not a segment";
    }

    /// <summary>A second source over the same definitions, to tell which one a host uses.</summary>
    public sealed class OtherGaugeSource(GaugeDefinitions definitions) : IDynamicEntitySource
    {
        /// <inheritdoc/>
        public ValueTask<string?> CacheKeyAsync(Guid organisation, CancellationToken cancellationToken) =>
            ValueTask.FromResult(definitions.KeyOf(organisation));

        /// <inheritdoc/>
        public ValueTask<DynamicEntitySet> ReadAsync(Guid organisation, CancellationToken cancellationToken) =>
            ValueTask.FromResult(definitions.Read(organisation));
    }

    /// <summary>A service that registers its source with the query engine's own call and does not override the hook.</summary>
    public class SideRegisteredGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : HostingStartup(configuration, environment)
    {
        protected override string ServiceName => "Gauge";

        protected override Type[] EntityTypes => [typeof(Station)];

        protected override Type[] Controllers => [typeof(OxQLController), typeof(SchemaController)];

        protected override void RegisterServices(IServiceCollection services) => services.AddOxQLDynamicEntities<GaugeSource>("gauge");
    }

    /// <summary>A service that registers one source with the query engine's own call and names another in the hook.</summary>
    public class TwiceRegisteredGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override void RegisterServices(IServiceCollection services) => services.AddOxQLDynamicEntities<OtherGaugeSource>("gauge");
    }

    /// <summary>A service that names its source in the hook and registers the same type itself as well.</summary>
    public class OwnSourceGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override void RegisterServices(IServiceCollection services) => services.AddScoped<IDynamicEntitySource, GaugeSource>();
    }

    /// <summary>A service that names its source in the hook and registers another after the host did, which a request would resolve.</summary>
    public class LateRegisteredGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override void MvcBuilder(IMvcBuilder builder)
        {
            base.MvcBuilder(builder);
            builder.Services.AddScoped<IDynamicEntitySource, OtherGaugeSource>();
        }
    }

    /// <summary>A source whose store is down: both methods throw, with a text no caller is to read.</summary>
    public sealed class FailingGaugeSource : IDynamicEntitySource
    {
        /// <summary>What the exception says.</summary>
        public const string Detail = "the gauge definitions are at gauge-store:27017";

        /// <inheritdoc/>
        public ValueTask<string?> CacheKeyAsync(Guid organisation, CancellationToken cancellationToken) => throw new InvalidOperationException(Detail);

        /// <inheritdoc/>
        public ValueTask<DynamicEntitySet> ReadAsync(Guid organisation, CancellationToken cancellationToken) => throw new InvalidOperationException(Detail);
    }

    /// <summary>A service whose source throws.</summary>
    public class FailingGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities) => entities.UseSource<FailingGaugeSource>();
    }

    /// <summary>A source whose store does not answer: the cache key is not named until the caller gives up.</summary>
    public sealed class StalledGaugeSource : IDynamicEntitySource
    {
        /// <inheritdoc/>
        public async ValueTask<string?> CacheKeyAsync(Guid organisation, CancellationToken cancellationToken)
        {
            var never = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

            await using var given = cancellationToken.Register(() => never.TrySetCanceled(cancellationToken));

            return await never.Task;
        }

        /// <inheritdoc/>
        public ValueTask<DynamicEntitySet> ReadAsync(Guid organisation, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The key is never named, so no set is read.");
    }

    /// <summary>A service whose source does not answer.</summary>
    public class StalledGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities) => entities.UseSource<StalledGaugeSource>();
    }
}

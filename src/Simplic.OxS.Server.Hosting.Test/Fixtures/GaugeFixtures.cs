using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
        /// <summary>What the name of every dynamic entity of the gauge service starts with.</summary>
        public const string Prefix = "rt_";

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
        /// The readings an organisation defined (<c>gauge.rt_reading</c>), written with the
        /// package's builder: every kind a dynamic entity has, an object, a list of scalars and a
        /// list of objects.
        /// </summary>
        public static DynamicEntitySet Readings(string @namespace = "gauge", string collection = "gauge_readings", bool withNote = false)
        {
            var set = new DynamicEntitySetBuilder(@namespace, Prefix);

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

        /// <summary>The prefix the service names with its source; a fixture that names none, or an odd one, overrides it.</summary>
        protected virtual string? Prefix => GaugeDefinitions.Prefix;

        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities) => entities.UseSource<GaugeSource>(Prefix!);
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
            entities.UseSource<GaugeSource>(Prefix!);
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
            entities.UseSource<GaugeSource>(Prefix!);
            entities.Namespace = "gauge";
        }
    }

    /// <summary>A service with an entity of its own under <c>gauge</c> that names another namespace for its dynamic ones.</summary>
    public class ForeignNamespaceGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities)
        {
            entities.UseSource<GaugeSource>(Prefix!);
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
            entities.UseSource<GaugeSource>(Prefix!);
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

        protected override void RegisterServices(IServiceCollection services) => services.AddOxQLDynamicEntities<GaugeSource>("gauge", GaugeDefinitions.Prefix);
    }

    /// <summary>A service that registers one source with the query engine's own call and names another in the hook.</summary>
    public class TwiceRegisteredGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override void RegisterServices(IServiceCollection services) => services.AddOxQLDynamicEntities<OtherGaugeSource>("gauge", GaugeDefinitions.Prefix);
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

    /// <summary>A service that keeps the builder the hook was handed and changes it after the host read it.</summary>
    public abstract class KeepingGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        private DynamicEntityOptionsBuilder? kept;

        /// <summary>What the service does to the builder once the hook returned.</summary>
        protected abstract void Change(DynamicEntityOptionsBuilder entities);

        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities)
        {
            base.ConfigureDynamicEntities(entities);
            kept = entities;
        }

        protected override void MvcBuilder(IMvcBuilder builder)
        {
            base.MvcBuilder(builder);
            Change(kept!);
        }
    }

    /// <summary>A service that names another namespace after the hook returned.</summary>
    public class LateNamespaceGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : KeepingGaugeStartup(configuration, environment)
    {
        protected override void Change(DynamicEntityOptionsBuilder entities) => entities.Namespace = "readings";
    }

    /// <summary>A service that names another source and another prefix after the hook returned.</summary>
    public class LateSourceGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : KeepingGaugeStartup(configuration, environment)
    {
        protected override void Change(DynamicEntityOptionsBuilder entities) => entities.UseSource<OtherGaugeSource>("late_");
    }

    /// <summary>A service that names its source in the hook and removes the source the host registered for it.</summary>
    public class RemovedSourceGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override void MvcBuilder(IMvcBuilder builder)
        {
            base.MvcBuilder(builder);
            builder.Services.RemoveAll<IDynamicEntitySource>();
        }
    }

    /// <summary>A service that names its source in the hook and removes everything the host registered for it.</summary>
    public class RemovedRegistrationGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override void MvcBuilder(IMvcBuilder builder)
        {
            base.MvcBuilder(builder);
            builder.Services.RemoveAll<IDynamicEntitySource>();
            builder.Services.RemoveAll<global::OxQL.AspNetCore.Dynamic.DynamicEntityModels>();
        }
    }

    /// <summary>A service whose source throws.</summary>
    public class FailingGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities) => entities.UseSource<FailingGaugeSource>(GaugeDefinitions.Prefix);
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
        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities) => entities.UseSource<StalledGaugeSource>(GaugeDefinitions.Prefix);
    }

    /// <summary>A service that names its source and no prefix.</summary>
    public class NoPrefixGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override string? Prefix => null;
    }

    /// <summary>A service that names its source and an empty prefix.</summary>
    public class EmptyPrefixGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override string? Prefix => string.Empty;
    }

    /// <summary>A service whose prefix starts with a capital.</summary>
    public class CapitalPrefixGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override string? Prefix => "Rt_";
    }

    /// <summary>A service whose prefix has a character more than a prefix may have.</summary>
    public class LongPrefixGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override string? Prefix => "rt_45678901234567";
    }

    /// <summary>A service whose prefix is as long as a prefix may be.</summary>
    public class LongestPrefixGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override string? Prefix => "rt_4567890123456";
    }

    /// <summary>An entity declared in code whose name starts with the prefix of the gauge service's dynamic entities.</summary>
    [OxQLType("gauge.rt_gate", "gauge.rt_gate")]
    public class Gate : IDocument<Guid>
    {
        public Guid Id { get; set; }

        public Guid OrganizationId { get; set; }

        public bool IsDeleted { get; set; }
    }

    /// <summary>A service that declares an entity in code where its dynamic entities are named.</summary>
    public class PrefixedOwnEntityGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override Type[] EntityTypes => [typeof(Station), typeof(Gate)];
    }

    /// <summary>An entity declared in code under another namespace, whose name starts with the same prefix.</summary>
    [OxQLType("basin.rt_lock", "basin.rt_lock")]
    public class Lock : IDocument<Guid>
    {
        public Guid Id { get; set; }

        public Guid OrganizationId { get; set; }

        public bool IsDeleted { get; set; }
    }

    /// <summary>A service whose entity with the prefix is under another namespace than its dynamic ones.</summary>
    public class PrefixedElsewhereGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override Type[] EntityTypes => [typeof(Station), typeof(Lock)];

        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities)
        {
            entities.UseSource<GaugeSource>(Prefix!);
            entities.Namespace = "gauge";
        }
    }

    /// <summary>A service whose entity once had an id where its dynamic entities are named.</summary>
    public class PrefixedRetiredIdGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override void ConfigureOxSchema(OxSchemaOptionsBuilder schema) => schema.RetireEntityId("gauge.station", "gauge.rt_post");
    }

    /// <summary>A source that builds its sets with the namespace and the prefix of the host, which it never writes out.</summary>
    public sealed class HostNamedGaugeSource(global::OxQL.AspNetCore.Dynamic.DynamicEntityModels host) : IDynamicEntitySource
    {
        /// <inheritdoc/>
        public ValueTask<string?> CacheKeyAsync(Guid organisation, CancellationToken cancellationToken) => ValueTask.FromResult<string?>("v1");

        /// <inheritdoc/>
        public ValueTask<DynamicEntitySet> ReadAsync(Guid organisation, CancellationToken cancellationToken)
        {
            var set = new DynamicEntitySetBuilder(host);

            set.Entity("reading", "gauge_readings").Member("level", Kind.Decimal);

            return ValueTask.FromResult(set.Build());
        }
    }

    /// <summary>A service whose source reads the namespace and the prefix from the host.</summary>
    public class HostNamedGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities) => entities.UseSource<HostNamedGaugeSource>("live_");
    }
}

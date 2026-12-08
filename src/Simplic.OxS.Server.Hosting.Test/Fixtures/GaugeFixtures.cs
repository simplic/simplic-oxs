using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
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

        /// <summary>How often a set was read.</summary>
        public int Reads => reads;

        /// <summary>Gives the organisation a set under a cache key.</summary>
        public GaugeDefinitions Define(Guid organisation, string key, DynamicEntitySet set)
        {
            sets[organisation] = (key, set);

            return this;
        }

        internal string? KeyOf(Guid organisation) => sets.TryGetValue(organisation, out var defined) ? defined.Key : null;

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

    /// <summary>A service with dynamic entities under its own name.</summary>
    public class GaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : HostingStartup(configuration, environment)
    {
        protected override string ServiceName => "Gauge";

        protected override Type[] EntityTypes => [typeof(Station)];

        protected override Type[] Controllers => [typeof(OxQLController), typeof(SchemaController)];

        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities) => entities.UseSource<GaugeSource>();
    }

    /// <summary>A service whose dynamic entities are under a namespace that is not its name.</summary>
    public class NamedGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities)
        {
            entities.UseSource<GaugeSource>();
            entities.Namespace = "readings";
        }
    }

    /// <summary>A service whose name is no first segment of an entity id, and that names no other.</summary>
    public class GaugeHubStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override string ServiceName => "Gauge-Hub";
    }

    /// <summary>A service that names a namespace and no source: it has no dynamic entities.</summary>
    public class SourcelessGaugeStartup(IConfiguration configuration, IWebHostEnvironment environment) : GaugeStartup(configuration, environment)
    {
        protected override void ConfigureDynamicEntities(DynamicEntityOptionsBuilder entities) => entities.Namespace = "not a segment";
    }
}

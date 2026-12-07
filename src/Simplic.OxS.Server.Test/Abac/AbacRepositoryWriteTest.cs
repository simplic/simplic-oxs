using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using Simplic.OxS.Data;
using Simplic.OxS.Data.MongoDB;
using Simplic.OxS.Data.MongoDB.Abac;
using Xunit;

namespace Simplic.OxS.Server.Test.Abac;

/// <summary>
/// Tests which repositories take over the conditions of an <see cref="AbacWriteScope"/>. The check of written documents
/// runs in the database, see <c>AbacWriteIntegrationTest</c>.
/// </summary>
public class AbacRepositoryWriteTest
{
    private const string Write = "oxs:contact:write";

    public class WriteDocument : OrganizationDocumentBase
    {
    }

    private sealed class Repository(string? readAction)
        : MongoOrganizationRepositoryBase<WriteDocument, OrganizationFilterBase>(Mock.Of<IMongoContext>(), Mock.Of<IRequestContext>(), null)
    {
        protected override string? AbacReadAction => readAction;

        protected override string GetCollectionName() => "contacts";

        public FilterDefinition<WriteDocument> Apply(FilterDefinition<WriteDocument> filter) => ApplyAbacWriteFilter(filter);
    }

    private static readonly FilterDefinition<WriteDocument> BaseFilter = Builders<WriteDocument>.Filter.Eq(x => x.IsDeleted, false);

    private static readonly BsonDocument Conditions = new("Department", "hr");

    [Fact]
    public void SameType_ConditionsAreAnded()
    {
        using var scope = AbacWriteScope.Begin(Write, Conditions);

        var filter = new Repository("oxs:contact:read").Apply(BaseFilter);

        filter.Render(new RenderArgs<WriteDocument>(BsonSerializer.LookupSerializer<WriteDocument>(), BsonSerializer.SerializerRegistry))
            .ToJson().Should().Contain("IsDeleted").And.Contain("Department");
    }

    [Theory]
    [InlineData("oxs:other:read")]
    [InlineData(null)]
    public void OtherType_FilterUnchanged(string? readAction)
    {
        using var scope = AbacWriteScope.Begin(Write, Conditions);

        new Repository(readAction).Apply(BaseFilter).Should().BeSameAs(BaseFilter);
    }

    [Fact]
    public void Unrestricted_FilterUnchanged()
    {
        using var scope = AbacWriteScope.Begin(Write, null);

        new Repository("oxs:contact:read").Apply(BaseFilter).Should().BeSameAs(BaseFilter);
    }

    [Fact]
    public void DisposedScope_RestoresTheOuterOne()
    {
        using (var outer = AbacWriteScope.Begin(Write, null))
        {
            AbacWriteScope.Begin("oxs:other:write", null).Dispose();
            AbacWriteScope.Current.Should().BeSameAs(outer);
        }

        AbacWriteScope.Current.Should().BeNull();
    }
}

using FluentAssertions;
using MongoDB.Bson;
using Simplic.OxS.ABAC.Runtime;
using Xunit;

namespace Simplic.OxS.Server.Test.Abac;

/// <summary>
/// Tests for <see cref="AbacMongoTypedValues"/>. MongoDB stores ids as UUID and dates as date and never treats
/// text as equal to them, so every id or date condition has to carry the typed value as well.
/// </summary>
public class AbacMongoTypedValuesTest
{
    private const string Id = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";

    [Theory]
    [InlineData("{\"Name\":{\"$eq\":\"Nord\"}}")]
    [InlineData("{\"Name\":\"Nord\"}")]
    [InlineData("{\"Level\":{\"$gte\":3}}")]
    [InlineData("{\"Active\":true}")]
    [InlineData("{\"Name\":{\"$in\":[\"Nord\",\"Süd\"]}}")]
    public void Apply_ValuesWithoutIdOrDate_AreUnchanged(string json)
    {
        AbacMongoTypedValues.Apply(json).Should().Be(System.Text.Json.Nodes.JsonNode.Parse(json)!.ToJsonString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Apply_Empty_ReturnsInput(string? json)
    {
        AbacMongoTypedValues.Apply(json).Should().Be(json);
    }

    [Fact]
    public void Apply_EqOnId_MatchesTextAndUuid()
    {
        AbacMongoTypedValues.Apply($"{{\"GroupId\":{{\"$eq\":\"{Id}\"}}}}")
            .Should().Be($"{{\"GroupId\":{{\"$in\":[\"{Id}\",{{\"$uuid\":\"{Id}\"}}]}}}}");
    }

    [Fact]
    public void Apply_ImplicitEqualityOnId_MatchesTextAndUuid()
    {
        AbacMongoTypedValues.Apply($"{{\"Tags\":\"{Id}\"}}")
            .Should().Be($"{{\"Tags\":{{\"$in\":[\"{Id}\",{{\"$uuid\":\"{Id}\"}}]}}}}");
    }

    [Fact]
    public void Apply_NeOnId_ExcludesTextAndUuid()
    {
        AbacMongoTypedValues.Apply($"{{\"GroupId\":{{\"$ne\":\"{Id}\"}}}}")
            .Should().Be($"{{\"GroupId\":{{\"$nin\":[\"{Id}\",{{\"$uuid\":\"{Id}\"}}]}}}}");
    }

    [Fact]
    public void Apply_InWithIds_AddsUuidNextToEachId()
    {
        AbacMongoTypedValues.Apply($"{{\"_id\":{{\"$in\":[\"{Id}\",\"x\"]}}}}")
            .Should().Be($"{{\"_id\":{{\"$in\":[\"{Id}\",{{\"$uuid\":\"{Id}\"}},\"x\"]}}}}");
    }

    [Fact]
    public void Apply_RangeOnDate_ComparesTextOrDate()
    {
        AbacMongoTypedValues.Apply("{\"CreateDateTime\":{\"$gte\":\"2026-11-01T00:00:00Z\"}}")
            .Should().Be("{\"$or\":[{\"CreateDateTime\":{\"$gte\":\"2026-11-01T00:00:00Z\"}},{\"CreateDateTime\":{\"$gte\":{\"$date\":\"2026-11-01T00:00:00.000Z\"}}}]}");
    }

    [Fact]
    public void Apply_DateOnly_IsMidnightUtc()
    {
        AbacMongoTypedValues.ToTypedValue("2026-11-01")!.ToJsonString().Should().Be("{\"$date\":\"2026-11-01T00:00:00.000Z\"}");
        AbacMongoTypedValues.ToTypedValue("2026-11-01T02:00:00+02:00")!.ToJsonString().Should().Be("{\"$date\":\"2026-11-01T00:00:00.000Z\"}");
    }

    [Theory]
    [InlineData("aaaaaaaabbbbccccddddeeeeeeeeeeee")]
    [InlineData("Nord")]
    [InlineData("2026-13-45")]
    [InlineData("12.11.2026")]
    public void ToTypedValue_OtherText_ReturnsNull(string text)
    {
        AbacMongoTypedValues.ToTypedValue(text).Should().BeNull();
    }

    [Fact]
    public void Apply_NestedLogicalOperators_AreRewritten()
    {
        var json = $"{{\"$and\":[{{\"Name\":{{\"$eq\":\"Nord\"}}}},{{\"$nor\":[{{\"Paths._id\":{{\"$eq\":\"{Id}\"}}}}]}}]}}";

        AbacMongoTypedValues.Apply(json).Should().Be(
            $"{{\"$and\":[{{\"Name\":{{\"$eq\":\"Nord\"}}}},{{\"$nor\":[{{\"Paths._id\":{{\"$in\":[\"{Id}\",{{\"$uuid\":\"{Id}\"}}]}}}}]}}]}}");
    }

    [Fact]
    public void Apply_SeveralOperatorsOnOneField_KeepsAllConditions()
    {
        var json = "{\"CreateDateTime\":{\"$gte\":\"2026-01-01\",\"$lt\":\"2027-01-01\"}}";

        var result = BsonDocument.Parse(AbacMongoTypedValues.Apply(json));

        result["$and"].AsBsonArray.Should().HaveCount(2);
    }

    [Fact]
    public void Apply_Result_ParsesToUuidAndDateBsonValues()
    {
        var json = $"{{\"$and\":[{{\"GroupId\":{{\"$eq\":\"{Id}\"}}}},{{\"CreateDateTime\":{{\"$lt\":\"2027-01-01\"}}}}]}}";

        var bson = BsonDocument.Parse(AbacMongoTypedValues.Apply(json));

        var uuid = bson["$and"][0]["GroupId"]["$in"][1].AsBsonBinaryData;
        uuid.SubType.Should().Be(BsonBinarySubType.UuidStandard);
        uuid.ToGuid(GuidRepresentation.Standard).Should().Be(Guid.Parse(Id));
        bson["$and"][1]["$or"][1]["CreateDateTime"]["$lt"].BsonType.Should().Be(BsonType.DateTime);
    }
}

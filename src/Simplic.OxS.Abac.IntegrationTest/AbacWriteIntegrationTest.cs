using FluentAssertions;
using MongoDB.Bson;
using Moq;
using Simplic.OxS.Data;
using Simplic.OxS.Data.MongoDB;
using Simplic.OxS.Data.MongoDB.Abac;
using Xunit;

namespace Simplic.OxS.Abac.IntegrationTest;

/// <summary>The conditions of an <see cref="AbacWriteScope"/> against a real MongoDB. Skipped without Docker.</summary>
[Collection(AbacContainersCollection.Name)]
public class AbacWriteIntegrationTest
{
    public class Employee : OrganizationDocumentBase
    {
        public string Department { get; set; } = string.Empty;
    }

    private sealed class Repository(IMongoContext context, IRequestContext request)
        : MongoOrganizationRepositoryBase<Employee, OrganizationFilterBase>(context, request, null)
    {
        protected override string? AbacReadAction => "oxs:hr.employee:read";

        protected override string GetCollectionName() => "employees";
    }

    private static readonly Guid Organization = Guid.NewGuid();

    private readonly AbacContainersFixture _fixture;

    public AbacWriteIntegrationTest(AbacContainersFixture fixture)
    {
        _fixture = fixture;
    }

    private static Employee New(string department)
        => new() { Id = Guid.NewGuid(), OrganizationId = Organization, Department = department };

    private static AbacWriteScope HrOnly() => AbacWriteScope.Begin("oxs:hr.employee:write", new BsonDocument("Department", "hr"));

    private Repository CreateRepository()
        => new(_fixture.CreateMongoContext($"abac-it-{Guid.NewGuid():N}"), Mock.Of<IRequestContext>(r => r.OrganizationId == Organization));

    [SkippableFact]
    public async Task Create_ChecksTheNewState_AlsoInAnEmptyCollection()
    {
        _fixture.SkipIfUnavailable();
        var repository = CreateRepository();

        using var scope = HrOnly();

        await repository.Awaiting(r => r.CreateAsync(New("sales"))).Should().ThrowAsync<AbacAccessDeniedException>();

        var allowed = New("hr");
        await repository.CreateAsync(allowed);
        await repository.CommitAsync();

        (await repository.GetAsync(allowed.Id)).Department.Should().Be("hr");
    }

    [SkippableTheory]
    [InlineData("hr", "hr", true)]
    [InlineData("hr", "sales", false)]
    [InlineData("sales", "hr", false)]
    public async Task Update_ChecksStoredAndNewState(string stored, string changed, bool allowed)
    {
        _fixture.SkipIfUnavailable();
        var repository = CreateRepository();

        var employee = New(stored);
        await repository.CreateAsync(employee);
        await repository.CommitAsync();

        employee.Department = changed;

        using var scope = HrOnly();
        var update = () => repository.UpdateAsync(employee);

        if (allowed)
            await update.Should().NotThrowAsync();
        else
            await update.Should().ThrowAsync<AbacAccessDeniedException>();
    }

    [SkippableFact]
    public async Task Delete_OutsideTheConditions_IsDenied()
    {
        _fixture.SkipIfUnavailable();
        var repository = CreateRepository();

        var employee = New("sales");
        await repository.CreateAsync(employee);
        await repository.CommitAsync();

        using var scope = HrOnly();

        await repository.Awaiting(r => r.DeleteAsync(employee.Id)).Should().ThrowAsync<AbacAccessDeniedException>();
    }
}

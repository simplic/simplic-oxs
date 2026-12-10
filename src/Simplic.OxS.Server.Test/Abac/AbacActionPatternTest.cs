using FluentAssertions;
using Simplic.OxS.ABAC.Runtime;
using Xunit;

namespace Simplic.OxS.Server.Test.Abac;

/// <summary>
/// Tests for <see cref="AbacActionPattern"/>: a <c>*</c> stands for any text and may appear anywhere in a pattern.
/// </summary>
public class AbacActionPatternTest
{
    [Theory]
    // Exact and trailing wildcard keep their meaning.
    [InlineData("oxs:hr.employee:read", "oxs:hr.employee:read", true)]
    [InlineData("OXS:HR.EMPLOYEE:READ", "oxs:hr.employee:read", true)]
    [InlineData("oxs:hr.employee:read", "oxs:hr.employee:write", false)]
    [InlineData("*", "oxs:hr.employee:read", true)]
    [InlineData("oxs:hr.*", "oxs:hr.employee:read", true)]
    [InlineData("oxs:hr.*", "oxs:contact:read", false)]
    [InlineData("oxs:hr.employee*", "oxs:hr.employee_group:write", true)]
    // Star in the middle.
    [InlineData("oxs:*:write", "oxs:hr.employee:write", true)]
    [InlineData("oxs:*:write", "oxs:contact:write", true)]
    [InlineData("oxs:*:write", "oxs:contact:read", false)]
    [InlineData("oxs:hr.*:write", "oxs:hr.employee.qualification:write", true)]
    [InlineData("oxs:hr.*:write", "oxs:contact:write", false)]
    [InlineData("oxs:hr.employee.*:read", "oxs:hr.employee.qualification:read", true)]
    [InlineData("oxs:hr.employee.*:read", "oxs:hr.employee:read", false)]
    [InlineData("oxs:hr.employee*:read", "oxs:hr.employee:read", true)]
    [InlineData("oxs:hr.employee*:read", "oxs:hr.employee.holiday:read", true)]
    [InlineData("oxs:hr.employee*:read", "oxs:hr.employee.holiday:write", false)]
    // Several stars, empty matches, backtracking.
    [InlineData("*:read", "oxs:hr.employee:read", true)]
    [InlineData("oxs:*.*:read", "oxs:hr.employee:read", true)]
    [InlineData("oxs:*.*:read", "oxs:contact:read", false)]
    [InlineData("oxs:**:write", "oxs:contact:write", true)]
    [InlineData("oxs:*write", "oxs:a:write:write", true)]
    [InlineData("oxs:*:read", "oxs:a:read:write", false)]
    public void Matches(string pattern, string action, bool expected)
        => AbacActionPattern.Matches(pattern, action).Should().Be(expected);

    [Fact]
    public void Matches_EmptyPattern_IsFalse()
    {
        AbacActionPattern.Matches("", "oxs:contact:read").Should().BeFalse();
        AbacActionPattern.Matches(null, "oxs:contact:read").Should().BeFalse();
    }

    [Theory]
    [InlineData("oxs:contact:read", "oxs:contact:read")]
    [InlineData("oxs:*:write", "oxs:")]
    [InlineData("oxs:hr.*:write", "oxs:hr.")]
    [InlineData("*", "")]
    public void LiteralPrefix(string pattern, string expected)
        => AbacActionPattern.LiteralPrefix(pattern).Should().Be(expected);
}

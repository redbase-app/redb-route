using redb.Route.Firebase;

namespace redb.Route.Tests.Firebase;

/// <summary>
/// The Where syntax: a string literal goes in single quotes
/// (<c>status=='007'</c> is strictly a string), <c>array-contains</c> is recognized only as a token
/// with spaces around it, and a field with "-contains" in its name no longer breaks.
/// </summary>
public sealed class FirestoreQueryHelperTests
{
    [Fact]
    public void ParseCondition_QuotedValue_StaysString()
    {
        var (field, op, value) = FirestoreQueryHelper.ParseCondition("status=='007'");

        field.Should().Be("status");
        op.Should().Be("==");
        FirestoreQueryHelper.ParseValue(value).Should().Be("007",
            "a quoted literal is strictly a string, with no coercion to int");
    }

    [Fact]
    public void ParseValue_Unquoted_KeepsTypeInference()
    {
        FirestoreQueryHelper.ParseValue("007").Should().Be(7);
        FirestoreQueryHelper.ParseValue("true").Should().Be(true);
        FirestoreQueryHelper.ParseValue("3.5").Should().Be(3.5);
        FirestoreQueryHelper.ParseValue("plain").Should().Be("plain");
    }

    [Fact]
    public void ParseCondition_FieldContainingArrayContains_NotTornApart()
    {
        var (field, op, value) = FirestoreQueryHelper.ParseCondition("my-array-contains-x==5");

        field.Should().Be("my-array-contains-x",
            "the substring 'array-contains' in a field name must not break the condition");
        op.Should().Be("==");
        value.Should().Be("5");
    }

    [Fact]
    public void ParseCondition_ArrayContains_SpacedToken()
    {
        var (field, op, value) = FirestoreQueryHelper.ParseCondition("tags array-contains 'admin'");

        field.Should().Be("tags");
        op.Should().Be("array-contains");
        FirestoreQueryHelper.ParseValue(value).Should().Be("admin");
    }

    [Theory]
    [InlineData("age>=18", "age", ">=", "18")]
    [InlineData("age<=18", "age", "<=", "18")]
    [InlineData("age!=18", "age", "!=", "18")]
    [InlineData("age>18", "age", ">", "18")]
    [InlineData("age<18", "age", "<", "18")]
    public void ParseCondition_ComparisonOperators_Unchanged(string condition, string field, string op, string value)
    {
        var parsed = FirestoreQueryHelper.ParseCondition(condition);
        parsed.Should().Be((field, op, value));
    }
}

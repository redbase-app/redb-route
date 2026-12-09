using System.Data;
using redb.Route.Sql;

namespace redb.Route.Tests.Sql;

/// <summary>
/// The <c>procedureParams</c> grammar: the old <c>DIR:name:DbType[:expression]</c> parses as before, the size or
/// precision lives in parentheses inside the type segment, never in the expression.
/// </summary>
public class SqlProcedureParamDefinitionTests
{
    [Fact]
    public void OldForm_ExpressionWithColons_IsKeptWhole()
    {
        var definition = SqlProcedureParamDefinition.Parse("INOUT:io:String:12:30:00").Should().ContainSingle().Subject;

        definition.Direction.Should().Be(SqlParamDirection.InOut);
        definition.Name.Should().Be("io");
        definition.DbType.Should().Be(DbType.String);
        definition.Expression.Should().Be("12:30:00");
        definition.Size.Should().BeNull();
    }

    [Fact]
    public void OldForm_NumericExpression_IsAnExpressionNotASize()
    {
        var definition = SqlProcedureParamDefinition.Parse("IN:n:Int32:5").Should().ContainSingle().Subject;

        definition.Expression.Should().Be("5");
        definition.Size.Should().BeNull();
        definition.Precision.Should().BeNull();
    }

    [Fact]
    public void OldForm_ExpressionTemplate_IsKeptWhole()
    {
        var definition = SqlProcedureParamDefinition.Parse("IN:at:String:${header.day}T${header.time}").Should().ContainSingle().Subject;

        definition.Expression.Should().Be("${header.day}T${header.time}");
    }

    [Fact]
    public void OldForm_ListAndShortEntries_AsBefore()
    {
        var definitions = SqlProcedureParamDefinition.Parse("IN:a:Int32,broken,OUT:b:Int64,,INOUT:c:String");

        definitions.Select(d => (d.Direction, d.Name, d.DbType)).Should().Equal(
            (SqlParamDirection.In, "a", DbType.Int32),
            (SqlParamDirection.Out, "b", DbType.Int64),
            (SqlParamDirection.InOut, "c", DbType.String));
        definitions.Should().OnlyContain(d => d.Expression == null && d.Size == null && d.Precision == null);
    }

    [Fact]
    public void Size_InParentheses_WithAnExpressionAfterIt()
    {
        var definition = SqlProcedureParamDefinition.Parse("INOUT:io:String(20):a:b").Should().ContainSingle().Subject;

        definition.DbType.Should().Be(DbType.String);
        definition.Size.Should().Be(20);
        definition.Expression.Should().Be("a:b");
    }

    [Theory]
    [InlineData("OUT:s:String(max)")]
    [InlineData("OUT:s:String(MAX)")]
    [InlineData("OUT:s:String(-1)")]
    public void Size_MaxAndMinusOne_AreUnlimited(string text) =>
        SqlProcedureParamDefinition.Parse(text).Single().Size.Should().Be(-1);

    [Fact]
    public void Precision_CommaInsideParentheses_DoesNotSplitTheList()
    {
        var definitions = SqlProcedureParamDefinition.Parse("OUT:d:Decimal(18,4),IN:x:Int32,OUT:e:Decimal(10)");

        definitions.Should().HaveCount(3);
        (definitions[0].Precision, definitions[0].Scale).Should().Be(((byte?)18, (byte?)4));
        definitions[1].Name.Should().Be("x");
        (definitions[2].Precision, definitions[2].Scale).Should().Be(((byte?)10, (byte?)0));
    }

    [Theory]
    [InlineData("OUT:s:String")]
    [InlineData("INOUT:s:AnsiString")]
    [InlineData("OUT:b:Binary")]
    public void ReturnedVariableLength_WithoutSize_IsUnlimited(string text) =>
        SqlProcedureParamDefinition.Parse(text).Single().EffectiveSize.Should().Be(-1);

    [Theory]
    [InlineData("IN:s:String")]
    [InlineData("OUT:n:Int64")]
    [InlineData("OUT:s:StringFixedLength")]
    public void InputOrOtherTypes_WithoutSize_LeftToTheDriver(string text) =>
        SqlProcedureParamDefinition.Parse(text).Single().EffectiveSize.Should().BeNull();

    [Fact]
    public void ReturnedDecimal_WithoutPrecision_Is38And18()
    {
        SqlProcedureParamDefinition.Parse("OUT:d:Decimal").Single().EffectivePrecision.Should().Be(((byte)38, (byte)18));
        SqlProcedureParamDefinition.Parse("INOUT:d:Decimal").Single().EffectivePrecision.Should().Be(((byte)38, (byte)18));
        SqlProcedureParamDefinition.Parse("IN:d:Decimal").Single().EffectivePrecision.Should().BeNull();
        SqlProcedureParamDefinition.Parse("OUT:d:Decimal(18,4)").Single().EffectivePrecision.Should().Be(((byte)18, (byte)4));
    }

    [Theory]
    [InlineData("OUT:s:String(abc)")]
    [InlineData("OUT:s:String(0)")]
    [InlineData("OUT:s:String(1,2)")]
    [InlineData("OUT:s:String(20")]
    [InlineData("OUT:d:Decimal(4,8)")]
    [InlineData("OUT:d:Decimal(0)")]
    [InlineData("OUT:d:Decimal(18,4,2)")]
    public void Malformed_Parentheses_ThrowWithTheEntry(string text) =>
        FluentActions.Invoking(() => SqlProcedureParamDefinition.Parse(text))
            .Should().Throw<ArgumentException>().WithMessage("procedureParams entry '*");
}

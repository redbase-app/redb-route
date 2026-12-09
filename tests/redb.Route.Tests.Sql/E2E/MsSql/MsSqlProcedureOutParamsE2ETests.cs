using redb.Route.Tests.Sql.E2E.Base;
using redb.Route.Tests.Sql.E2E.Infrastructure;

namespace redb.Route.Tests.Sql.E2E.MsSql;

[Trait("Category", "Integration")]
[Trait("SqlProvider", "mssql")]
[Trait("SqlSuite", "Connector")]
public sealed class MsSqlProcedureOutParamsE2ETests : ProcedureOutParamsE2ETestsBase
{
    protected override SqlE2EProvider Provider { get; } = new MsSqlE2EProvider(xactAbortOn: false);

    protected override string CreateProcedureSql(string name) => $"""
        CREATE PROCEDURE {name} @s nvarchar(max) OUTPUT, @d decimal(18,4) OUTPUT, @n bigint OUTPUT, @io nvarchar(100) OUTPUT
        AS
        BEGIN
            SET @s = REPLICATE(CAST(N'x' AS nvarchar(max)), {LongStringLength});
            SET @d = 12345.6789;
            SET @n = 9000000000;
            SET @io = @io + N'-done';
        END
        """;

    protected override string CreateNumericProcedureSql(string name) => $"""
        CREATE PROCEDURE {name} @d decimal(18,4) OUTPUT, @n bigint OUTPUT
        AS
        BEGIN
            SET @d = 12345.6789;
            SET @n = 9000000000;
        END
        """;
}

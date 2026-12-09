using redb.Route.Tests.Sql.E2E.Base;
using redb.Route.Tests.Sql.E2E.Infrastructure;

namespace redb.Route.Tests.Sql.E2E.Postgres;

[Trait("Category", "Integration")]
[Trait("SqlProvider", "postgres")]
[Trait("SqlSuite", "Connector")]
public sealed class PostgresProcedureOutParamsE2ETests : ProcedureOutParamsE2ETestsBase
{
    protected override SqlE2EProvider Provider { get; } = new PostgresE2EProvider();

    protected override string CreateProcedureSql(string name) => $"""
        CREATE PROCEDURE {name}(OUT s text, OUT d numeric(18,4), OUT n bigint, INOUT io text)
        LANGUAGE plpgsql AS $$
        BEGIN
            s := repeat('x', {LongStringLength});
            d := 12345.6789;
            n := 9000000000;
            io := io || '-done';
        END $$
        """;

    protected override string CreateNumericProcedureSql(string name) => $"""
        CREATE PROCEDURE {name}(OUT d numeric(18,4), OUT n bigint)
        LANGUAGE plpgsql AS $$
        BEGIN
            d := 12345.6789;
            n := 9000000000;
        END $$
        """;
}

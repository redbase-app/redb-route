using redb.Route.Core;
using redb.Route.Tests.Sql.E2E.Infrastructure;

namespace redb.Route.Tests.Sql.E2E.Base;

/// <summary>
/// Procedure mode on a real server: OUT and INOUT values come back whole. A string longer than 4000 characters,
/// a decimal with a fraction, a value past the Int32 range and an INOUT string the procedure extends.
/// </summary>
public abstract class ProcedureOutParamsE2ETestsBase : IAsyncLifetime
{
    /// <summary>Length of the OUT string; past the 4000-character limit of a non-max SQL Server string.</summary>
    protected const int LongStringLength = 5000;

    private SqlE2EDatabase? _db;
    private bool _procedureCreated;

    /// <summary>The provider under test.</summary>
    protected abstract SqlE2EProvider Provider { get; }

    /// <summary>
    /// DDL of the procedure <paramref name="name"/> with parameters <c>s</c> (OUT text), <c>d</c> (OUT decimal with scale 4),
    /// <c>n</c> (OUT 64-bit integer) and <c>io</c> (INOUT text), in this order. It sets <c>s</c> to
    /// <see cref="LongStringLength"/> times <c>x</c>, <c>d</c> to 12345.6789, <c>n</c> to 9000000000 and appends
    /// <c>-done</c> to <c>io</c>.
    /// </summary>
    protected abstract string CreateProcedureSql(string name);

    /// <summary>DDL of the procedure <paramref name="name"/> with parameters <c>d</c> (OUT decimal with scale 4) and <c>n</c> (OUT 64-bit integer).</summary>
    protected abstract string CreateNumericProcedureSql(string name);

    /// <summary>The database of the test, created in <see cref="InitializeAsync"/>.</summary>
    protected SqlE2EDatabase Db => _db ?? throw new InvalidOperationException("The table is created in InitializeAsync.");

    private string ProcedureName => Db.Table + "_p";

    private string NumericProcedureName => Db.Table + "_n";

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        _db = await SqlE2EDatabase.CreateAsync(Provider);
        await Db.ExecuteAsync(CreateProcedureSql(ProcedureName));
        await Db.ExecuteAsync(CreateNumericProcedureSql(NumericProcedureName));
        _procedureCreated = true;
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        try
        {
            if (_db is not null)
            {
                if (_procedureCreated)
                {
                    await _db.ExecuteAsync($"DROP PROCEDURE {ProcedureName}");
                    await _db.ExecuteAsync($"DROP PROCEDURE {NumericProcedureName}");
                }
                await _db.DisposeAsync();
            }
        }
        finally
        {
            (Provider as IDisposable)?.Dispose();
        }
    }

    [Fact]
    public async Task OutStringDecimalInt64AndInOutString_ComeBackWhole()
    {
        var exchange = await CallAsync(ProcedureName, "OUT:s:String,OUT:d:Decimal,OUT:n:Int64,INOUT:io:String", ("io", "abc"));

        exchange.In.Headers["s"].Should().Be(new string('x', LongStringLength));
        Convert.ToDecimal(exchange.In.Headers["d"]).Should().Be(12345.6789m);
        Convert.ToInt64(exchange.In.Headers["n"]).Should().Be(9000000000L);
        exchange.In.Headers["io"].Should().Be("abc-done");
    }

    [Fact]
    public async Task DecimalOutWithoutPrecision_KeepsTheFraction()
    {
        var exchange = await CallAsync(NumericProcedureName, "OUT:d:Decimal,OUT:n:Int64");

        Convert.ToDecimal(exchange.In.Headers["d"]).Should().Be(12345.6789m);
        Convert.ToInt64(exchange.In.Headers["n"]).Should().Be(9000000000L);
    }

    [Fact]
    public async Task ExplicitSizeAndPrecision_ComeBackWhole()
    {
        var exchange = await CallAsync(ProcedureName,
            $"OUT:s:String({LongStringLength}),OUT:d:Decimal(18,4),OUT:n:Int64,INOUT:io:String(max)", ("io", "abc"));

        exchange.In.Headers["s"].Should().Be(new string('x', LongStringLength));
        Convert.ToDecimal(exchange.In.Headers["d"]).Should().Be(12345.6789m);
        Convert.ToInt64(exchange.In.Headers["n"]).Should().Be(9000000000L);
        exchange.In.Headers["io"].Should().Be("abc-done");
    }

    [Fact]
    public async Task OldFormExpressionWithColons_IsTheInOutValue()
    {
        var exchange = await CallAsync(ProcedureName, "OUT:s:String,OUT:d:Decimal,OUT:n:Int64,INOUT:io:String:12:30:00");

        exchange.In.Headers["io"].Should().Be("12:30:00-done");
    }

    private async Task<Exchange> CallAsync(string procedure, string procedureParams, params (string Name, object? Value)[] headers)
    {
        await using var context = new RouteContext();
        var endpoint = SqlEndpointHarness.CreateEndpoint(context, Db.CreateConnectionFactory(), procedure, new()
        {
            ["mode"] = "Procedure",
            ["procedureParams"] = procedureParams,
        });
        var exchange = new Exchange(new Message());
        foreach (var (name, value) in headers)
            exchange.In.Headers[name] = value;

        var thrown = await Outcome.Of(() => endpoint.CreateProducer().Process(exchange, CancellationToken.None));

        thrown.Should().BeNull(Outcome.Describe(thrown));
        return exchange;
    }
}

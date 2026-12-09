using redb.Core.Attributes;

namespace redb.Route.Tests.Core.Sql;

/// <summary>The object a <c>.RedbSave()</c> step writes next to the <c>sql:</c> step's row.</summary>
[RedbScheme("route_sql_lease_probe")]
public sealed class RedbSqlLeaseProps
{
    public string Tag { get; set; } = string.Empty;
}

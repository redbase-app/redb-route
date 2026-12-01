using redb.Route.Tests.Sql.E2E.Base;
using redb.Route.Tests.Sql.E2E.Infrastructure;

namespace redb.Route.Tests.Sql.E2E.Tier2;

[Trait("Category", "SqlE2ETier2")]
[Trait("SqlProvider", "mariadb")]
public sealed class MariaDbIdempotentLeaseTests : SqlIdempotentLeaseTestsBase
{
    protected override SqlE2EProvider Provider { get; } = new MariaDbE2EProvider();
}

using Microsoft.Extensions.DependencyInjection;

namespace redb.Route.Tests.Core.Integration;

/// <summary>The redb idempotent repository on the Free Postgres provider: the same cases as on Pro.</summary>
[Collection("PostgresFree")]
public sealed class PostgresFreeIdempotentRepositoryTests : RedbIdempotentRepositoryIntegrationTests
{
    public PostgresFreeIdempotentRepositoryTests(PostgresFreeFixture fixture)
        : base(fixture.Redb, fixture.ServiceProvider.GetRequiredService<IServiceScopeFactory>()) { }
}

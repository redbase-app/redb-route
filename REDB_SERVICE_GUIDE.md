# Using redb from routes: which `IRedbService` you get

One `IRedbService` is one database connection. Two explicit calls (`SaveAsync`, `LoadAsync`, a query) running at the
same time on one service are refused: redb runs one command at a time on a connection. Parallel work therefore needs a service each, and the
question for every piece of route code is: **where does my service come from, and who else is using it?**

## TL;DR

| Where the code runs | Call | You get |
|---|---|---|
| A route step | `.ProcessWithRedb(...)`, `.SetBodyFromRedb(...)`, and their named overloads | a service scoped to the exchange |
| A controller | `this.Redb()` | a service scoped to the request's exchange |
| Your own processor or store, with an exchange | `context.GetRedbService(name, exchange)` | a service scoped to the exchange |
| Code **without** an exchange that may run in parallel (an observer, a background job) | `await using var scope = context.CreateRedbScope(name)` | a new service per call; you dispose it |
| Single-threaded start-up code (scheme sync, seeding) | `context.GetRedbService(name)` | the registered instance |

`name` is the registry name of a named database; leave it empty (or use the overloads without it) for the default
service.

## Route steps

```csharp
using redb.Route.RedbCore.Extensions;

r.From("direct://save-order")
    .ProcessWithRedb(async (redb, exchange, ct) =>
    {
        var order = (RedbObject<OrderProps>)exchange.In.Body!;
        await redb.SaveAsync(order, ct);
    });

r.From("direct://archive")
    .ProcessWithRedb("archive-db", async (redb, exchange, ct) =>
    {
        // the named database "archive-db", scoped to this exchange
        await redb.SaveAsync((RedbObject<ArchiveProps>)exchange.In.Body!, ct);
    });
```

The first step of an exchange that touches a database opens a scope for it; every later step of the same exchange
gets the same service, and the scope ends when the exchange ends. Different exchanges never share a service.

## Code without an exchange

An observer, a scheduler tick before its exchange exists, or a background job has no exchange to hang a scope on.
Calling `GetRedbService(name)` there returns the one registered instance, shared by every parallel caller, which is
exactly the concurrent use redb refuses. Open a scope of your own instead:

```csharp
await using var scope = context.CreateRedbScope("audit-db");
await scope.Service.SaveAsync(record, ct);
```

Every call opens a new scope. The caller owns it and must dispose it (`await using`).

`CreateRedbScope` refuses (`InvalidOperationException`) when no scope can be opened: the name is not registered, or
the registered service was built without a DI container. It never falls back to the shared instance, because that is
the contention it exists to avoid.

## Transactions

Inside `.Transacted()` every service of the same database runs on the transaction's connection, including a scope
opened with `CreateRedbScope`: its work commits or rolls back with the route. Work that must survive the route's
rollback (an audit record, a usage counter) opens its scope under a suppressing transaction scope:

```csharp
using (var outside = new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled))
{
    await using var scope = context.CreateRedbScope("audit-db");
    await scope.Service.SaveAsync(record, ct);
    outside.Complete();
}
```

See [TRANSACTIONS.md](TRANSACTIONS.md) for the transaction model.

## How a service is resolved

### With an exchange

| | Named database | Default service |
|---|---|---|
| 1 | the scope already cached on the exchange | the exchange's own DI scope, if it provides redb |
| 2 | a new scope from the factory the host published for the name (Tsak) | the scope already cached on the exchange |
| 3 | a new scope opened from the registered instance, if it was built through a container | a new scope of the context's service provider |
| 4 | the registered instance, if it was built without a container | a new scope opened from the service registered on the context, if it was built through a container |
| 5 | | the registered service |

Every scope opened here is cached on the exchange and released with it.

### Without an exchange

- `GetRedbService(name)` returns the registered instance. Use it only in single-threaded start-up code.
- `CreateRedbScope(name)` opens a new scope: from the published factory first, then from the registered instance.
  For the default service: from the service registered on the context first, then from the context's service provider.

## Hosts

### Tsak

Tsak builds one container per named database from the worker's `Redb` configuration and publishes both the instance
and a scope factory for the name. Route code uses the name; nothing else is needed.

In a Tsak module the **default** service is the worker's own database, not the module's. Give the module a named
database and use its name in every step.

### Your own host (console, ASP.NET, worker)

Register a named database with an instance built through a DI container:

```csharp
var archiveServices = new ServiceCollection();
// register redb for the archive database here (AddRedb... for your provider)
var archiveProvider = archiveServices.BuildServiceProvider();

// The registered instance lives in this scope: dispose the scope after the context has stopped, not before.
var archiveScope = archiveProvider.CreateAsyncScope();
context.RegisterRedbService("archive-db", archiveScope.ServiceProvider.GetRequiredService<IRedbService>());
```

Because the instance knows its container, route steps get a scope per exchange and `CreateRedbScope` works, with no
extra wiring. An instance created without a container still works for start-up code and is shared by every exchange,
and `CreateRedbScope` refuses it.

## Idempotent consumer backed by redb

```csharp
context.AddRedbIdempotentRepository("orders-inbound", ttl: TimeSpan.FromDays(7));

r.From("kafka://orders?groupId=svc&brokers=localhost:9092")
    .IdempotentConsumer(ex => ex.In.GetHeader<string>("messageId")!, "orders-inbound")
        .To("direct://process")
    .EndIdempotentConsumer();
```

The repository opens its own scope for every check, so it is safe under parallel consumers. Inside `.Transacted()` the
key is written in the route's transaction and commits with the work.

## Do not

- **Keep a service in a field** and use it from several exchanges. Resolve it per exchange or open a scope per call.
- **Call `GetRedbService(name)` without an exchange** in code that can run in parallel. Use `CreateRedbScope`.
- **Read the registry keys** the host uses for instances and factories. They are private to Route; use the methods
  above.

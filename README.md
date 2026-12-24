# redb.Route

**Enterprise integration framework for .NET. Wire any system to any system in a few lines of C#.**

> **LLMs / coding agents:** canonical training contract for the whole redb ecosystem → <https://redbase.app/llms.txt>

redb.Route is the .NET equivalent of [Apache Camel](https://camel.apache.org/) — a fluent C# DSL that connects Kafka, RabbitMQ, Redis, SQL, HTTP, gRPC, SFTP, MQTT, S3, and more through `From → Process → To` pipelines. C# DSL or XML routes, no message-bus lock-in, no per-endpoint license fees.

[![NuGet](https://img.shields.io/nuget/v/redb.Route?label=NuGet&color=blue)](https://www.nuget.org/packages/redb.Route)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-10%20%7C%2011-purple)](https://dotnet.microsoft.com)
[![Website](https://img.shields.io/badge/docs-redbase.app-orange)](https://redbase.app)

<a href="https://ec.europa.eu/digital-building-blocks/sites/spaces/DIGITAL/pages/721846393/eDelivery+AS4+v1.x+conformant+products"><img src="https://raw.githubusercontent.com/redbase-app/redb-route/main/redb.Route.As4/images/as4-ec-conformance-certificate.png" width="340" alt="Certificate of the eDelivery AS4 conformance tests passed by redb.Route.As4 4.6.1"></a>

**eDelivery AS4 conformance.** [redb.Route.As4](https://github.com/redbase-app/redb-route/tree/main/redb.Route.As4)
4.6.1 is listed by the European Commission among
[eDelivery AS4 v1.x conformant products](https://ec.europa.eu/digital-building-blocks/sites/spaces/DIGITAL/pages/721846393/eDelivery+AS4+v1.x+conformant+products):
it passed the eDelivery conformance tests of the eDelivery AS4 Profile 1.16, Common Profile, 76 of 76 required tests,
on 2026-11-04 ([certificate, PDF](https://redbase.app/files/as4/redb-route-as4-4.6.1-ec-conformance-certificate.pdf)).
The certificate is for version 4.6.1; later versions have not gone through the conformance service again. It attests
the eDelivery Common Profile, not Peppol.

> **Production runtime:** routes are packaged as `.tpkg` modules and deployed to **[redb.Tsak](https://github.com/redbase-app/redb-tsak)** — the runtime container with hot-reload, clustering, REST management API, CLI and Blazor dashboard. redb.Route handles the _what_ (pipeline logic); redb.Tsak handles the _where_, _when_ and _how many_ (deployment lifecycle). See [Running Routes in Production](#running-routes-in-production--redbtsak).

```csharp
From("kafka://orders?groupId=svc&brokers=localhost:9092")
    .Filter(Header("type").isEqualTo("new"))
    .To("rabbitmq://events?host=localhost");
```

---

## Highlights

- **30 external transports + 11 built-in components** (Direct, Direct-VM, VM, SEDA, Timer, Mock, Log, Bean, ControlBus, Validator, XSLT). With the further components the packages carry (HTTPS, WSS, IMAP / POP3 / SMTP, SNS, cron, LLM embeddings, knowledge and speech-to-text, Firebase messaging and storage, Cache) that is 53 components, 57 URI schemes with the TLS and alias names (`as2s`, `as4s`, `soaps`, `es`). One of the transports — `llm:` — is a first-class LLM connector with a universal OpenAI-compatible provider (14 APIs) and a native Anthropic Messages API provider, plus `.AsLlmTool()` to expose any of the other transports as an LLM-callable tool with zero connector changes. Token-by-token streaming runs end-to-end: `?stream=true` on an `llm://` step lands on the wire as Server-Sent Events through `redb.Route.Http` (with an `event: done` summary trailer) or as one `Text` frame per token through `redb.Route.WebSocket`.
- **MCP client connector — `mcp:` URI.** `redb.Route.Llm.Mcp` spawns external **Model Context Protocol** servers (stdio or HTTP+SSE), runs `initialize` + `tools/list` on startup and registers every remote tool into `IToolDescriptorRegistry` as a first-class `ILlmToolDescriptor`. The agent picks them up like any native tool — full audit (`ToolSetHash`), governance (`Safety`), observability and approval flow inherited automatically. Cancellation is threaded all the way through: an aborted agent iteration emits a JSON-RPC `notifications/cancelled` and the in-flight `tools/call` unwinds. One package = the entire community MCP ecosystem (Serena, filesystem, git, fetch, github, sqlite, …) becomes callable from a redb agent.
- **40+ EIP patterns** — Splitter, Aggregator, CBR, WireTap, Saga, Circuit Breaker, Idempotent Consumer, Claim Check, Throttle, Resequencer, Scatter-Gather, and more.
- **Compiled expression engine** — `${header.x}`, `${header.x++}`, arithmetic, JSONPath, XPath compile to `Func<IExchange, T>` via `System.Linq.Expressions`. No interpreter overhead.
- **Type-safe fluent builders** — `Kafka.Topic("orders").GroupId("svc").Acks("All")` instead of URI strings.
- **OpenTelemetry built-in** — Activities and Meters per route and per step, no extra config.
- **Transactional routes** — `.Transacted()` wraps pipeline steps in `TransactionScope`; SQL transport binds ADO.NET transactions per statement.
- **Production runtime** — [redb.Tsak](#running-routes-in-production--redbtsak) hosts route assemblies with hot-reload, clustering, REST API and Web UI.
- **Apache 2.0 licensed** — no commercial restrictions, no per-endpoint pricing.

---

## Table of Contents

- [Quick Start](#quick-start)
- [Why redb.Route](#why-redbroute) — [Differentiators](#what-sets-redbroute-apart) · [vs other .NET options](#vs-other-net-options-quick-guide) · [Manual code comparison](#manual-code-comparison)
- [Use Cases](#use-cases)
- [Configuration](#configuration) — appsettings, IOptions, DI parameterization, [credentials & secret redaction](#credentials--secret-redaction)
- [How It Compares](#how-it-compares) — vs Apache Camel, MassTransit, NServiceBus, Wolverine; [Migrating from Camel](#migrating-from-apache-camel)
- [Routing Patterns](#routing-patterns) — From, To, Filter, Choice, Split, Recipient List, Dynamic Router
- [Error Handling](#error-handling) — [Retry](#retry-transacted-section) · [Dead Letter Channel](#dead-letter-channel) · [TryCatch](#trycatch-scoped) · [OnException scope](#onexception--scope-form-chain) · [Route configuration](#route-configuration--handlers-apart-from-the-routes) · [OnException configure](#onexception--configure-form-action) · [Redelivery options](#redelivery-configuration) · [Combined example](#combined-example)
- [Message Transformation](#message-transformation) — SetBody, SetHeader, Marshal, Unmarshal, header filter strategy
- [Expression Language](#expression-language) — helpers, predicates, a short reference; the full guide is [EXPRESSIONS.md](EXPRESSIONS.md)
- [Other EIP Patterns](#other-eip-patterns) — WireTap, Multicast, Throttle, Circuit Breaker, Saga, Idempotent Consumer, Loop, Delay, Resequencer, Enrich
- [Bean References](#bean-references) — `bean:` URI, `.Bean(ref, method)`, `<bean ref method/>`
- [Request-Response (InOut)](#request-response-inout)
- [Concurrency & Parallelism](#concurrency--parallelism) — `.Threads(N)` EIP, consumer-level knobs, [full guide](CONCURRENCY.md)
- [Transactions](TRANSACTIONS.md) — `.Transacted()`, commit order (database, sends, acknowledgement), `Retry`, idempotent consumer
- [Behaviour Guarantees](#behaviour-guarantees) — stop and `DoFinally`, a stop across `direct-vm:` and `Enrich`, Out→In merge, Split properties, `now()` and `delay`
- [Reliability](#reliability) — RabbitMQ confirms, lost connections and the Control Bus, Kafka EOS, persistent IdempotentConsumer, Outbox via Sql polling
- [Validation](#validation)
- [Testing with Mock](#testing-with-mock)
- [Telemetry](#telemetry)
- [Logging](#logging)
- [Fluent Transport Builders](#fluent-transport-builders)
- [Architecture](#architecture)
- [DSL Reference](#dsl-reference)
- [XML Route Tools](#xml-route-tools) — `redb-route-xml` .NET tool, VS Code extension
- [URI Scheme Reference](#uri-scheme-reference)
- [Transport Capability Matrix](#transport-capability-matrix)
- [Packages](#packages)
- [Running Routes in Production — redb.Tsak](#running-routes-in-production--redbtsak)
- [Upgrading](#upgrading) — [UPGRADING.md](UPGRADING.md), [CHANGELOG.md](CHANGELOG.md)
- [Contributing](#contributing)
- [License](#license)

---

## Quick Start

Every redb.Route pipeline follows the same shape: a single source (`From`), zero or more processors in the middle, and one or more sinks (`To`). Messages flow as `IExchange` instances carrying `Body`, `Headers`, and `Properties`.

```mermaid
flowchart LR
    From([From\nkafka://orders]) --> Filter[Filter]
    Filter --> Transform[SetBody / Transform]
    Transform --> Choice{Choice}
    Choice -- high --> ToA([To\ndirect://fast-lane])
    Choice -- low  --> ToB([To\nseda://batch])
    Choice -- else --> ToC([To\ndirect://standard])
```

Install the engine and the transports a route uses (one package per transport, listed in [Packages](#packages)):

```bash
dotnet add package redb.Route
dotnet add package redb.Route.Kafka
dotnet add package redb.Route.RabbitMQ
```

```csharp
// Program.cs — minimal integration pipeline
var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddRedbRoute(route =>
{
    route.AddRoutes(r =>
    {
        // Kafka → filter → RabbitMQ in 3 lines
        r.From("kafka://orders?groupId=svc&brokers=localhost:9092")
            .Filter(e => e.In.GetHeader<string>("type") == "new")
            .To("rabbitmq://events?host=localhost");
    });
});
builder.Services.AddRedbRouteKafka();
builder.Services.AddRedbRouteRabbitMQ();

var app = builder.Build();
app.Run();
```

For complex routing logic, group routes into a `RouteBuilder` class:

```csharp
public class OrderRoutes : RouteBuilder
{
    protected override void Configure()
    {
        From("kafka://orders?groupId=svc&brokers=localhost:9092")
            .RouteId("order-pipeline")
            .Choice()
                .When(Header("priority").isEqualTo("high"))
                    .Log("High priority order")
                    .To("direct://fast-lane")
                .When(Header("priority").isEqualTo("low"))
                    .To("seda://batch-queue")
                .Otherwise()
                    .To("direct://standard")
            .EndChoice();

        From("direct://fast-lane")
            .SetHeader("processed-at", e => DateTimeOffset.UtcNow)
            .Process(async (exchange, ct) =>
            {
                var body = (string)exchange.In.Body!;
                exchange.In.Body = $"PROCESSED: {body}";
            })
            .To("rabbitmq://processed?host=localhost");
    }
}

builder.Services.AddRedbRoute(route => route.AddRouteBuilder<OrderRoutes>());
```

Or every route builder of an assembly — each public, non-abstract `RouteBuilder` (Apache Camel's routes
discovery). A filter states conditions and leaves builders out; a builder that cannot be created, or one already
registered, is an error naming the type, never skipped:

```csharp
builder.Services.AddRedbRoute(route => route
    .AddRouteBuilders([typeof(OrderRoutes).Assembly], type => type.Namespace!.StartsWith("Orders.Routes")));

// Without a host: builders with a public parameterless constructor
context.AddRoutes(typeof(OrderRoutes).Assembly);
```

---

## Why redb.Route

### What sets redb.Route apart

Four things you do not get together in any other .NET integration framework:

- **30 transports out of the box, including a full LLM connector.** Kafka, RabbitMQ, Redis, SQL, HTTP, gRPC, SOAP, AS2, AS4, SFTP, MQTT, S3, Amazon SQS + SNS, IBM MQ, AMQP 1.0, Azure Service Bus, Elasticsearch, Firebase, LDAP, Mail, TCP, WebSocket, SignalR, Telegram, FTP, Quartz, File, **Exec** (local-process execution), **`llm:`** (OpenAI-compatible universal provider for 14 vendors + native Anthropic Messages API), and **`mcp:`** (Model Context Protocol client — the whole community MCP ecosystem as callable tools) — **plus `.AsLlmTool()` that turns any of the other 29 transports into an LLM tool with zero connector changes**. MassTransit ships 5, Wolverine 4, NServiceBus 7. The competitors expect you to use only message brokers; redb.Route treats files, mailboxes, FTP servers, SQL polling, local processes and LLM endpoints as first-class transports — and any of them can become an LLM-callable tool.
- **Compiled expression engine.** `${header.x}`, `${header.x++}`, arithmetic, JSONPath, XPath are translated to `Func<IExchange, T>` via `System.Linq.Expressions` at route-build time. No interpreter, no per-message parsing, the compiled delegates are cached. Apache Camel's Simple language is parsed once into an expression tree and evaluated at run time; MassTransit / Wolverine / NServiceBus have no expression engine at all.
- **40+ EIP patterns as first-class DSL.** Filter, Choice, Splitter, Aggregator, Multicast, WireTap, Recipient List, Dynamic Router, Resequencer, Scatter-Gather, Claim Check, Idempotent Consumer, Saga, Circuit Breaker, Throttle, Retry, Dead Letter, Loop, Delay, Debounce, Enrich, Timeout, TryCatch, Transacted, Control Bus, Process, Validate. The .NET competitors give you Saga + Request/Response + Outbox; everything else you write yourself.
- **Apache 2.0 licensed, no per-endpoint pricing.** NServiceBus is commercial after 2 endpoints. redb.Route is unrestricted for any use, any scale.

Plus: type-safe fluent builders (`Kafka.Topic(...).GroupId(...)` instead of URI strings), built-in OpenTelemetry per route and per step, transactional pipelines via `.Transacted()`, and a production runtime ([redb.Tsak](#running-routes-in-production--redbtsak)) with hot-reload and clustering.

### vs other .NET options — quick guide

| If you need | Pick |
|-------------|------|
| Routing across many transports (Kafka + SQL + SFTP + HTTP in one pipeline) | **redb.Route** |
| EIP patterns (Splitter, Aggregator, Content-Based Router, WireTap) | **redb.Route** |
| Protocol bridging (Kafka ↔ RabbitMQ, MQTT ↔ HTTP, FTP ↔ SQL) | **redb.Route** |
| Choreography saga with compensations (pipeline-level, no external state) | **redb.Route** (`.Saga(s => s.Step(...).Compensate(...))`) |
| Outbox via SQL polling (`SELECT … WHERE processed=0` → process → `UPDATE`) | **redb.Route** (`Sql.Poll(...)` + `.Transacted()`) |
| In-process dispatch to handler classes (`RedbController` behind `direct:`) | **redb.Route** + `redb.Route.Controllers` |
| Async in-process pub/sub with `RouteBuilder` consumer classes | **redb.Route** (`seda:` + `RouteBuilder`) |
| Durable orchestrated saga state machine persisted across process restarts | MassTransit / NServiceBus / Wolverine |
| Transactional pipeline (database first, broker sends after the commit, ack last) | **redb.Route** (`.Transacted()`: RabbitMQ, AMQP 1.0, Kafka, IBM MQ, Azure Service Bus, SQS/SNS, Redis PUBLISH/XADD) |
| Managed transactional outbox container (auto table + background retry daemon) | MassTransit / NServiceBus / Wolverine |

> redb.Route and MassTransit/NServiceBus solve different problems. redb.Route is a **pipeline and transport integration engine** (Apache Camel for .NET). MassTransit/NServiceBus are **message-bus frameworks** centered on consumer registration and managed saga state. You can use both together — redb.Route for cross-protocol routing and transformation, MassTransit for durable long-running workflows.

Full side-by-side tables: [How It Compares](#how-it-compares).

### Manual code comparison

| Problem | Manual code | redb.Route |
|---------|-------------|------------|
| Connect Kafka → RabbitMQ | 80+ lines: consumer, producer, serialization, error handling | `From("kafka://orders").To("rabbitmq://events")` |
| Content-based routing | Nested `if/switch`, custom dispatch tables | `.Choice().When(...).To(...).Otherwise().To(...)` |
| Retry + Dead Letter | Hand-rolled retry loops, DLQ logic | `OnException<T>().MaximumRedeliveries(3)` + `context.ErrorHandler = new DeadLetterErrorHandler(context, "seda://failed")` |
| File polling → DB | `FileSystemWatcher` + ADO.NET + threading | `From("file:///data?include=*.csv").To("sql://...")` |
| Observability | Custom metrics, `Activity` spans, logging | Built-in OpenTelemetry — traces and metrics per route/step |
| Protocol bridging | Custom adapter per protocol pair | Any-to-any via URI schemes: `kafka:`, `http:`, `grpc:`, `mqtt:` |

---

## Use Cases

redb.Route fits any workload where messages move between systems and need transformation, routing, or buffering on the way:

- **Message broker bridging.** Kafka topic → filter → enrich → RabbitMQ exchange. MQTT sensor stream → batch → SQL inserts.
- **File ingestion pipelines.** SFTP folder polling → unmarshal CSV → validate → SQL upsert → archive to S3.
- **API gateways and webhooks.** HTTP endpoint (`Http.Listen`) → validate → fan-out to internal queues → respond. Stripe/GitHub webhooks → SignalR broadcast.
- **Scheduled jobs.** Quartz Cron → SQL extract → email report. Timer → poll external API → push to Kafka.
- **Protocol translation.** SOAP → JSON, XML → CSV, gRPC → REST, MQTT → AMQP. Any-to-any via marshal/unmarshal + URI swap.
- **Saga orchestration without a state-machine framework.** Reserve inventory → charge payment → ship — with compensating steps on failure.
- **Event-driven microservices.** Per-service `RouteBuilder` classes register routes; `IHostedService` boots them; OpenTelemetry traces span the whole chain.
- **Legacy integration.** IBM MQ, FTP, LDAP, POP3/IMAP, raw TCP — first-class support, not afterthoughts.
- **Real-time dashboards.** Kafka stream → throttle → SignalR Hub → Blazor/JS clients.

If the question is *"how do I move messages from A to B with rules in the middle?"*, redb.Route answers it in a few lines of C#.

---

## Configuration

Endpoints, transports, and options work with the standard .NET configuration stack — `appsettings.json`, `IOptions<T>`, environment variables, secrets — without a custom config layer.

### Endpoint URIs from configuration

Resolve broker URLs, topic names, and credentials at startup, then build endpoint URIs in code:

```jsonc
// appsettings.json
{
  "Kafka": {
    "Brokers":  "broker1:9092,broker2:9092",
    "GroupId":  "order-svc",
    "Topic":    "orders"
  },
  "RabbitMQ": {
    "Host":     "rabbit.local",
    "Exchange": "events"
  }
}
```

```csharp
builder.Services.AddRedbRoute(route =>
{
    route.AddRoutes(r =>
    {
        var cfg   = builder.Configuration;
        var kafka = Kafka.Topic(cfg["Kafka:Topic"]!)
                         .Brokers(cfg["Kafka:Brokers"]!)
                         .GroupId(cfg["Kafka:GroupId"]!);
        var rabbit = Rabbit.Queue("events")
                           .Host(cfg["RabbitMQ:Host"]!)
                           .Exchange(cfg["RabbitMQ:Exchange"]!, "topic");

        r.From(kafka).To(rabbit);
    });
});
```

### Bind options into a RouteBuilder

Typed `IOptions<T>` flows through DI like any service. Inject into `RouteBuilder` constructors and use the values inside `Configure()`:

```csharp
public class KafkaOptions
{
    public string Brokers { get; set; } = "";
    public string GroupId { get; set; } = "";
    public string Topic   { get; set; } = "";
}

public class OrderRoutes : RouteBuilder
{
    private readonly KafkaOptions _kafka;

    public OrderRoutes(IOptions<KafkaOptions> kafka) => _kafka = kafka.Value;

    protected override void Configure()
    {
        From(Kafka.Topic(_kafka.Topic).Brokers(_kafka.Brokers).GroupId(_kafka.GroupId))
            .RouteId("order-pipeline")
            .To("seda://orders-internal");
    }
}

// Program.cs
builder.Services.Configure<KafkaOptions>(builder.Configuration.GetSection("Kafka"));
builder.Services.AddRedbRoute(route => route.AddRouteBuilder<OrderRoutes>());
```

### Named SQL data sources

The SQL transport uses **named** data sources registered in DI, so connection strings stay in configuration and out of route code:

```csharp
builder.Services.AddRedbRouteSql(sql =>
{
    sql.AddDataSource("main",   builder.Configuration.GetConnectionString("Main")!,    "SqlServer");
    sql.AddDataSource("audit",  builder.Configuration.GetConnectionString("Audit")!,   "PostgreSql");
});

// Routes reference the data source by name — credentials never appear in the URI
From(Sql.Poll("SELECT * FROM Orders WHERE Status = 'New'")
        .DataSource("main")
        .Delay(5000))
    .To(Sql.Execute("INSERT INTO AuditLog (Body) VALUES (@body)")
           .DataSource("audit")
           .Transacted());
```

### Credentials & secret redaction

Two independent mechanisms keep passwords out of logs, OpenTelemetry tags, metric labels, health
checks and the Tsak dashboard.

**1. Keep the secret out of the URI — named `ConnectionFactory`.** Every connector that takes
credentials accepts `connectionFactory=<name>`, resolved from the route registry. The route then
carries no secret at all, so there is nothing to mask on the happy path:

```csharp
context.AddToRegistry("corp-ldap", new LdapConnectionFactory
{
    Server = "ldap.corp.local",
    Port = 636,
    Ssl = true,
    BindDn = "cn=svc-reader,dc=corp,dc=local",
    BindPassword = Environment.GetEnvironmentVariable("LDAP_BIND_PASSWORD")
});

From("ldap://SEARCH:dc=corp,dc=local?connectionFactory=corp-ldap&filter=(objectClass=user)")
```

A value written inline in the URI always wins over the factory, so existing routes keep working; a
factory name that is not registered logs a warning and falls back to the URI parameters. For
connectors whose address lives in the endpoint path (Http, Mail, SignalR, gRPC, Tcp, WebSocket) the
factory deliberately carries no host/port — it can never silently redirect a route.

**2. Redact whatever still ends up in a URI — `[Sensitive]`.** Guessing a secret from its parameter
name fails open, so the option itself declares it:

```csharp
public sealed class LdapEndpointOptions : EndpointOptions
{
    public string Server { get; set; } = "localhost";        // printed in logs

    [Sensitive]
    public string? BindPassword { get; set; }                // always rendered as ****
}
```

`BindFromUri` harvests those declarations by reflection (once per options type), so the set of
redacted parameter names is derived from the code and never hand-maintained — the same design as
Apache Camel's `@UriParam(secret = true)`, which its build plugin turns into
`SensitiveUtils.SENSITIVE_KEYS`. A name-keyword heuristic (`*password*`, `*token*`, `*secret*`, …)
stays on as a backstop, `userinfo` passwords in `scheme://user:pass@host` are masked too, and
secrets are replaced with a constant `****` — never a partial prefix.

To register a credential parameter that is not an annotated option, call
`EndpointUri.AddSensitiveKeys("myCustomToken")` at startup. A `[Sensitive]` member of an option group (`[OptionGroup]`,
options written `group.member=value` as Camel's prefixed options, such as mail's `searchTerm.subject`) is masked as
`group.member`.

The same values are masked inside the error, warning and refusal texts an endpoint records: every `[Sensitive]`
option and every secret URI parameter of the endpoint is replaced wherever it appears, plain or URL-escaped. This
masking covers those endpoint texts only; the log step (see [Logging](#logging)) writes exactly what the route
author asks for.

**3. The id of an unnamed route carries neither.** A route that declares no `RouteId("...")` is named
after its endpoint: the scheme, the path and a deterministic UUID of the whole URI
(`kafka://orders?brokers=...` becomes `kafka-orders-1b4e28ba-2fa1-11d2-883f-0016d3cca427`). The query
string stays out of the name and `user:pw@host` credentials are dropped from it, so the id is safe to
print; the UUID is RFC 4122 version 5 in the URL namespace over the normalized endpoint URI, so it is
the same on every start and every node — metric series, stored checkpoints and `controlbus:route`
commands survive a restart — and any UUID library recomputes it from the URI. The name holds only
`A-Z a-z 0-9 _ -`: a `/` or a `:` breaks dashboard labels and metric tags.

### XML from somebody else

Every document that arrives from outside — a SOAP envelope, a message body an `xpath()` reads, the XML
model of a template, a markup file inside a package — is read through `SafeXml`, which refuses a
document type declaration. A DTD can nest internal entities so that a small message expands into a huge
one in memory: on .NET 10, 452 bytes become 300 000 characters, and that is the polite version. The
direct loaders all do it — `XmlDocument.Load`, `XDocument.Load`, `XDocument.Parse` — and
`XmlResolver = null` changes nothing, because the expansion runs on *internal* entities. Only a reader
from `XmlReader.Create` refuses a DTD, which it does by default.

Reading somebody else's XML in your own processor deserves the same treatment:

```csharp
var doc = SafeXml.Parse(text);                       // or Load(bytes) / LoadFile(path)
var dom = SafeXml.LoadDocument(bytes);               // XmlDocument, whitespace preserved for signatures
var capped = SafeXml.Parse(text, maxCharacters: 1_000_000);
```

### Engine options

```csharp
builder.Services.Configure<RouteEngineOptions>(o =>
{
    o.EnableTelemetry  = true;                      // OpenTelemetry Activities
    o.EnableMetrics    = true;                      // OpenTelemetry Meters
    o.ShutdownTimeout  = TimeSpan.FromSeconds(30);  // drain window on stop
    o.DefaultProcessingTimeout = TimeSpan.FromMinutes(5);
    o.ConsumerStartRetry.MaxAttempts = 0;           // start retry of a failed consumer, see below
});
```

#### A consumer that fails to start

A consumer whose `Start` throws while the context starts (a broker, database or server not up yet, a listener port
still taken) does not stop the context: its route is marked `Errored` and the other routes start. The context then
starts that consumer again in the background, first after `Delay`, the pause growing by `Multiplier` up to
`MaxDelay`, until it starts or `MaxAttempts` runs out (`0` = until the context stops). While it waits the route stays
`Errored`, so `RouteHealthCheck` reports it unhealthy; once the consumer starts the route is `Started` and the
lifecycle listeners get `OnRouteStarted`. Each failed retry logs a Warning with the next pause, and the start-up log
names the `Errored` routes instead of reporting every endpoint operational.

| `ConsumerStartRetry` | Default |
|---|---|
| `Enabled` | `true` |
| `Delay` | 2 s |
| `Multiplier` | 2 |
| `MaxDelay` | 1 min |
| `MaxAttempts` | `0` (no limit) |
| `UnhealthyOnRestarting` | `true`: an `Errored` route waiting for a retry is Unhealthy; `false` reports it Degraded |
| `UnhealthyOnExhausted` | `true`: an `Errored` route no retry waits for (retries ran out, retry off, a policy refused) is Unhealthy; `false` reports it Degraded |

Routes with `AutoStart(false)` and routes a route policy starts (a clustered route waits for its lock) are left to
whoever starts them, and a route started, stopped or resumed by hand leaves the retry. Only the start is supervised:
a consumer that loses its connection later reconnects through its transport.

This is the back-off of Apache Camel's supervising route controller (`camel.routecontroller.*`), with two
differences. It is on by default: without the supervisor Camel fails the whole context start, so a missing broker
is loud, whereas redb.Route starts the other routes, and an `Errored` route nobody restarts would go unnoticed. And the
pause grows (Camel's `backOffMultiplier` defaults to 1, with no maximum delay), so a long outage writes a Warning a
minute rather than every two seconds. Camel's `initialDelay`, `backOffMaxElapsedTime` and include / exclude route
patterns have no counterpart; `AutoStart(false)` keeps a route out. `UnhealthyOnRestarting` and
`UnhealthyOnExhausted` are Camel's switches of the same names, with Camel's defaults since 4.7 (`true`, DOWN). A host
where one broker that is down must not take the node out of its load balancer sets both to `false`: the route is then
Degraded, which a readiness probe passes unless it fails on Degraded.

#### What `RouteHealthCheck` reports

`services.AddHealthChecks().AddRedbRouteCheck()` registers a check over the context's routes and the endpoints they
send to:

| Result | When |
|---|---|
| Unhealthy | a route is `Errored` (unless `UnhealthyOnRestarting` / `UnhealthyOnExhausted` is `false` for its phase), or a route's source endpoint is `Critical` or `Failed` |
| Degraded | a route is stopped or suspended, an `Errored` route those switches set to Degraded, a source endpoint has a `Warning`, or an endpoint the routes send to is `Critical` or `Failed` |
| Healthy | otherwise |

An endpoint the routes send to counts when it knows it cannot send: a RabbitMQ endpoint is `Critical` while the
broker blocks its publishing connection (a memory or disk alarm), with the broker's reason, and returns to its
computed status by itself when the broker unblocks; any endpoint is `Critical` at a high recent error rate. Such
endpoints are listed under `endpoints` in the result's data, by URI with secrets masked, at most ten, the rest
counted in `endpointsNotListed`. They make the result Degraded and never Unhealthy, so a broker alarm does not
read as a dead process; a readiness probe that fails on Degraded (Tsak's `Tsak:Health:DegradedNotReady=true`)
takes the node out of readiness while it lasts.

---

## How It Compares

### Summary

| | Apache Camel | MassTransit | NServiceBus | Wolverine | **redb.Route** |
|--|--|--|--|--|--|
| Platform | JVM | .NET | .NET | .NET | **.NET 10/11** |
| License | Apache 2.0 | Apache 2.0 | **Commercial** | MIT | **Apache 2.0** |
| Focus | EIP routing | Pub/sub + message bus | Message bus | Mediator + message bus | **Enterprise Service Bus (.NET)** |
| Transports | 300+ | 5 | 7 | 4 | **30 + 11 built-in** |
| EIP patterns | 80+ | Saga, R/R, Outbox | Saga, R/R | Saga, R/R, Outbox | **40+** |
| Expression engine | Simple (expression tree, evaluated at run time) | None | None | None | **Compiled to delegates (System.Linq.Expressions) at route build** |
| Configuration | XML or Java DSL | C# fluent | C# fluent | C# fluent | **C# fluent DSL or XML** |
| Saga persistence | Yes | **Yes (DB-backed)** | **Yes (DB-backed)** | **Yes (Marten)** | Compensating steps + persistent `IdempotentConsumer` (redb RTTI storage / SQL) for dedup; no built-in state machine |
| Outbox | Plugin | **Yes** | **Yes** | **Yes** | Polling outbox via `Sql.Poll(...).OnSuccess(...).Transacted()` + persistent `IdempotentConsumer` |
| Publisher confirms / EOS | Yes | Yes | Yes | Yes | **Yes** — RabbitMQ publisher confirms (`MaxOutstandingConfirms`), Kafka transactional producer + `Acks=All` |

### vs Apache Camel

If you know Camel, you know redb.Route — same EIP patterns, same `from → process → to` model, same URI endpoint scheme.

| Concept | Apache Camel (Java) | redb.Route (.NET) |
|---------|--------------------|-----------------|
| Route definition | `from().process().to()` | `From().Process().To()` |
| Route class | `RouteBuilder.configure()` | `RouteBuilder.Configure()` |
| In-process sync | `direct:` | `direct:` |
| In-memory async queue | `seda:` | `seda:` |
| Periodic trigger | `timer:` | `timer:` |
| Message object | `Exchange` + `Message` | `IExchange` + `IMessage` |
| Expression language | Simple (expression tree, evaluated at run time) | StringExpression (compiled to delegates with System.Linq.Expressions at route build) |
| EIP patterns | 80+ | 47 (Choice, Filter, Recipient List, Dynamic Router, Routing Slip, Load Balancer, ToD, Normalizer, Intercept, Splitter, Multicast, Scatter-Gather, Aggregator, Resequencer, Sort, Enrich, Poll Enrich, Claim Check, Transform, Set Header/Property, Remove Headers, Marshal/Unmarshal, Convert Body, Validate, Wire Tap, Log, Control Bus, Throttle, Delay, Sample, Debounce, Loop, Threads, Stop, On Completion, Circuit Breaker, Idempotent Consumer, Saga, Transacted, Rollback, Dead Letter Channel, Try/Catch/Finally, OnException, Throw Exception, Message History, Bean, Process): one per pattern that has a DSL verb of its own |
| Components | 300+ | 53: 30 transports + 11 built-in + the rest of the package components (Cache, Cron, LLM embeddings, knowledge, speech-to-text, …) |
| Configuration | XML DSL or Java DSL | C# fluent DSL or XML |
| Runtime / orchestration | Camel K / JBoss Fuse | [redb.Tsak](#running-routes-in-production--redbtsak) |
| Platform | JVM | .NET 10 / 11 |

The packages target .NET 10 and .NET 11. The 4.7 line stays on .NET 8, 9 and 10 for applications that cannot move
yet (Microsoft's support for .NET 8 and .NET 9 ended on 10 November 2026).

What redb.Route does differently from Camel:

- **C# first, XML when wanted.** The fluent C# DSL with full IntelliSense, and `.route.xml` routes that load into the same DSL: an XSD schema, `redb-route-xml check` / `pack` validating every endpoint option, and the VS Code extension with completion and validation.
- **Type-safe builders.** `Kafka.Topic("orders").GroupId("svc")` instead of URI strings.
- **Native .NET stack.** `IHostedService`, `IServiceCollection`, `ILogger`, `CancellationToken` everywhere.
- **OpenTelemetry built in.** Traces and metrics per route and per step.
- **Compiled expressions.** `${header.x++}`, arithmetic, JSONPath, XPath compile to `Func<IExchange, T>` — not interpreted.
- **Transactional routes.** `.Transacted()` via `TransactionScope`.
- **.NET-specific transports.** SignalR, ASP.NET Kestrel server-side consumers.

#### Exchange ids across a hop

An exchange that goes on as an exchange of its own gets a new `ExchangeId`, by Camel's table
(`ExchangeHelper.createCorrelatedCopy`):

| Step | The copy's `ExchangeId` | Its `CamelCorrelationId` property |
|---|---|---|
| `seda:`, `vm:`, `Multicast`, `RecipientList`, `ScatterGather`, `Split`, `Enrich`, `OnCompletion` | new | the id of the exchange it was copied from |
| `WireTap`, `PollEnrich` | new | none |
| `direct:`, `direct-vm:`, `Threads`, `Loop` (with `copy`) | the same | unchanged |

After two hops the correlation id is the immediate parent's, as in Camel, and the original keeps its own id and its
own correlation id when a fan-out merges back. Each copy is an in-flight exchange of its own, in the route it runs in.
`IExchange.Clone()` stays the copy that keeps the id; `CorrelatedCopy()` makes the correlated one.

Differences from Camel that remain: a `seda:` producer does not hand the exchange's on-completions over to the copy
(the original completes when the copy is queued) and does not wait for a reply (`waitForTaskToComplete`); and the
copy carries no trace context over the queue, so the consumer's span starts a trace of its own, joined to the sender's
by the `redb.correlation.id` tag.

Camel features redb.Route does not have: route templates and Kamelets, `FluentProducerTemplate`, the YAML and JSON route DSLs, adding or removing a route in a running context (redb.Tsak reloads modules instead), `startupOrder`, a suspend that differs from stop, a persistent aggregation repository, a stream resequencer, an LRA saga coordinator, XSLT 2.0/3.0 (the engine is `XslCompiledTransform`, XSLT 1.0), script languages other than the built-in expression language, a pluggable type-converter registry, and JMX.

#### Migrating from Apache Camel

Camel routes translate to redb.Route almost line for line. Method names use PascalCase, predicates are typed, but the structure is identical.

| Apache Camel (Java) | redb.Route (C#) |
|---------------------|-----------------|
| `from("kafka:orders?brokers=...")` | `From("kafka://orders?brokers=...")` |
| `.routeId("order-pipeline")` | `.RouteId("order-pipeline")` |
| `.choice()` | `.Choice()` |
| `.when(header("type").isEqualTo("new"))` | `.When(Header("type").isEqualTo("new"))` |
| `.otherwise()` | `.Otherwise()` |
| `.end()` | `.EndChoice()` |
| `.split(body())` | `.Split(Body())` |
| `.aggregate(header("orderId"), strategy).completionSize(10)` | `.Aggregate("header.orderId", strategy, completionSize: 10)` |
| `.wireTap("seda:audit")` | `.WireTap("seda://audit")` |
| `.recipientList(header("dest"))` | `.RecipientList(Header("dest"))` |
| `errorHandler(deadLetterChannel("seda:dlq"))` on the context | `context.ErrorHandler = new DeadLetterErrorHandler(context, "seda://dlq")` (XML `<deadLetterChannel uri="seda://dlq"/>`) |
| a dead letter channel around a transacted section | `.Transacted().DeadLetterChannel("seda://dlq")` ... `.EndTransaction()` |
| `.onException(IOException.class).maximumRedeliveries(3)` | `OnException<IOException>().MaximumRedeliveries(3)`; a redelivery re-runs the route body from its first step |
| `.useOriginalMessage()` | `.UseOriginalBody()`: the body only, there is no `UseOriginalMessage()` |
| `.transacted()` | `.Transacted()` |
| `.setBody(simple("${header.x}"))` | `.SetBody(Expr("${header.x}"))` |
| `.log("got ${body}")` | `.Log("got ${body}")` |
| `.to("rabbitmq://events")` | `.To("rabbitmq://events")` |
| `.to("xslt:order.xsl")` | `.Xslt("order.xsl")` or `.To("xslt:order.xsl")`: XSLT 1.0 |

A 200-line Camel `RouteBuilder.configure()` typically becomes a 200-line C# `RouteBuilder.Configure()` with the same shape — only the host (Spring Boot vs `IHost`) and the build system change.

### vs MassTransit

| Aspect | MassTransit | redb.Route |
|--------|-------------|------------|
| Focus | Reliable message bus + Saga | Enterprise Service Bus — 30 transports, 40+ EIP (Enterprise Integration Patterns), transactional pipelines |
| Routing model | Consumer classes | Route pipelines (`From → Process → To`) |
| EIP patterns | Saga, Request/Response, Outbox | 40+ EIP patterns |
| Transports | 5 (RabbitMQ, Kafka, SQS, Azure SB, gRPC) | 30 (+ File, SFTP, SQL, MQTT, TCP, HTTP, FTP, LDAP, IBM MQ, S3, SOAP, AS2, AS4, `llm:`, `mcp:`, …) |
| Saga | State machine + **persistent state** (DB-backed) | Compensating steps (forward + reverse) with persistent dedup via `IdempotentConsumer` (redb RTTI storage / SQL backends, two-phase commit) — no built-in state machine |
| Outbox | Yes (transactional outbox pattern) | Polling outbox via `Sql.Poll(...).OnSuccess(...).Transacted()` + persistent `IdempotentConsumer` (de-facto outbox) |
| Publisher reliability | Yes (RabbitMQ confirms, Kafka EOS) | **Yes** — RabbitMQ publisher confirms, mandatory flag, transacted channels, automatic recovery; Kafka transactional producer + `Acks=All` + `IsolationLevel=ReadCommitted` |
| Expressions | None | Compiled engine: 9 types, 17 predicates, `${header.x++}`, arithmetic |
| Transactional routes | No | Yes — `.Transacted()` via `TransactionScope` |
| License | Apache 2.0 | Apache 2.0 |

Use MassTransit for **state-machine sagas with DB persistence** and a built-in transactional outbox table per consumer. Use redb.Route for enterprise integration end-to-end: 40+ EIP patterns, 30 transports, transactional pipelines (`ITransactedAction`), protocol bridging, file processing, and multi-transport pipelines — reliability primitives (publisher confirms, EOS, persistent dedup, polling outbox) composed from DSL building blocks.

### vs NServiceBus

| Aspect | NServiceBus | redb.Route |
|--------|-------------|------------|
| Focus | Message bus (reliable delivery + Saga) | Enterprise Service Bus — 30 transports, 40+ EIP (Enterprise Integration Patterns), transactional pipelines |
| Routing model | Message handler classes | Route pipelines |
| EIP patterns | Saga (persistent), Request/Response | 40+ EIP patterns |
| Transports | 7 (RabbitMQ, Kafka, SQS, Azure SB, SQL, MSMQ, Learning) | 30 (+ File, SFTP, MQTT, TCP, HTTP, gRPC, FTP, LDAP, IBM MQ, S3, …) |
| Expressions | None | Compiled expression engine |
| Transactional routes | No | Yes — `.Transacted()` via `TransactionScope` |
| Monitoring | ServicePulse / ServiceInsight (commercial) | OpenTelemetry + redb.Tsak Web UI |
| License | **Commercial** (free up to 2 endpoints/app) | Apache 2.0 |

NServiceBus is mature and focused on guaranteed delivery and durable saga. redb.Route is Apache-2.0–licensed and covers enterprise integration end-to-end: 40+ EIP patterns, 30 transports, transactional pipelines (`ITransactedAction`), and a full runtime (redb.Tsak) with clustering, hot-reload, and OTel.

### vs Wolverine

| Aspect | Wolverine | redb.Route |
|--------|-----------|------------|
| Focus | Mediator + message bus + Saga | Enterprise Service Bus — 30 transports, 40+ EIP (Enterprise Integration Patterns), transactional pipelines |
| Routing model | Handler discovery + middleware | Route pipelines (`From → Process → To`) |
| EIP patterns | Saga, Outbox, Request/Response | 40+ EIP patterns |
| Transports | 4 (RabbitMQ, Kafka, Azure SB, SQS) | 30 (+ File, SFTP, SQL, MQTT, HTTP, gRPC, FTP, LDAP, IBM MQ, S3, …) |
| Saga storage | Marten / EF Core | In-memory compensating steps |
| Expressions | None | Compiled expression engine |
| Transactional routes | Outbox-based | `.Transacted()` via `TransactionScope` |
| License | MIT | Apache 2.0 |

Wolverine is excellent at handler-style messaging with Marten-backed sagas. redb.Route covers enterprise integration end-to-end: 40+ EIP patterns, 30 transports, in-process mediator (`RedbController`), pub/sub (SEDA), transactional pipelines, and a full production runtime (redb.Tsak).

---

## Routing Patterns

```csharp
// Content-Based Router
.Choice()
    .When(Header("type").isEqualTo("order")).To("direct://orders")
    .When(Header("type").isEqualTo("payment")).To("direct://payments")
    .Otherwise().To("seda://unknown")
.EndChoice()

// Recipient List — send to multiple dynamic destinations
.RecipientList(e => new[] { "direct://audit", "seda://analytics" })

// Dynamic Router — destination computed at runtime
.DynamicRouter(e => ComputeNextEndpoint(e))

// Splitter — sub-route style
.Split(e => SplitOrderIntoItems(e),
       sub => sub.Process(async (e, ct) => await ProcessItem(e, ct)))

// Splitter — scope style
.Split(e => SplitOrderIntoItems(e))
    .Process(async (e, ct) => await ProcessItem(e, ct))
.EndSplit()
```

`When(...)` accepts three forms — lambda, `IPredicate`, or string expression:

```csharp
.When(e => e.In.GetHeader<string>("type") == "order")    // lambda
.When(Header("type").isEqualTo("order"))                      // IPredicate
.When("header.type == 'order'")                               // string expression
```

---

## Error Handling

redb.Route's error handling is designed to be combined: per-step `Retry`, scoped `DoTry/DoCatch`, and one **error
scope per route**, as in Apache Camel. From the inside out, the scope is:

1. the route's own `OnException` (declared anywhere in its body);
2. the `OnException` it shares with other routes: those of its `RouteBuilder` — that builder's routes only — and
   those of its [route configurations](#route-configuration--handlers-apart-from-the-routes);
3. the context's error handling — a local handler of the route (`AddLocalExceptionHandler`), a global handler
   (`AddGlobalExceptionHandler`), then `context.ErrorHandler` — for a failure **no `OnException` took**
   (`Handled(false)` included: an `OnException` that matched owns the failure, as in Camel).

Among 1 and 2 the handler is chosen as Camel's exception policy chooses it: the failure is matched from its innermost
cause up to the exception that was thrown, and the handler whose type is **nearest** wins wherever it is declared — a
builder's `OnException<IOException>` takes an `IOException` from the route's `OnException<Exception>`. The route's own
handler wins a tie; a route configuration's handler is used instead of the builder's handler of the same type.

A body that runs after its caller has gone — `.Threads()` for an in-only exchange, a `Debounce` flush, an `Aggregate`
completed by timeout, a `Resequence` batch — is wrapped by the same scope, with every handler setting; a redelivery
re-runs that body. The context's dead letter channel (`context.ErrorHandler`) or a transacted section's
`DeadLetterChannel(uri)` routes failed messages to any URI when retries are exhausted.

### Retry (transacted section)

Local retry of a transacted section: the whole section runs again, then the transaction rolls back if every attempt
failed. Keep the section to the call that may fail transiently. For
route-level retry with backoff and a dead-letter sink, use `OnException(...)` (see Redelivery configuration below).

```csharp
.Transacted()
    .Retry(attempts: 5, delay: TimeSpan.FromSeconds(1))
    .To("http://flaky-service/submit")
.EndTransaction()
```

### Dead Letter Channel

Routes the failing exchange to a sink endpoint after retries are exhausted. The dead letter channel belongs to the
context, as Camel's context-level `errorHandler(deadLetterChannel(...))`: every route sends there a failure no
`OnException` took, stamped with `CamelDeadLetterReason` / `CamelDeadLetterExceptionType` /
`CamelDeadLetterTimestamp` (and `CamelDeadLetterRedeliveryCount` when redeliveries were made), and the failure is
handled. The exchange goes there as it was when it failed, not as it arrived. Redeliveries stay with `OnException`.
A transacted section has a dead letter channel of its own, `.Transacted().DeadLetterChannel(uri)`, which sends the
exchange after the transaction rolled back. When the dead letter endpoint itself fails, the send failure is logged
and the original failure goes on to the caller.

```csharp
context.ErrorHandler = new DeadLetterErrorHandler(context, "direct://errors");

// The dead-letter route reads the stamped headers and decides what to do
From("direct://errors")
    .Log("DLQ: ${header.CamelDeadLetterExceptionType}: ${header.CamelDeadLetterReason}")
    .Choice()
        .When(e => (string?)e.In.Headers["CamelDeadLetterExceptionType"] == typeof(TimeoutException).FullName)
            .To("seda://retry-later")
        .Otherwise().To("sftp://archive/failed/")
    .EndChoice();
```
```xml
<!-- context.xml -->
<context xmlns="urn:redb:route:1.0">
  <deadLetterChannel uri="direct://errors"/>
</context>
```

A route whose `OnException` takes a failure keeps it from the context's handler; to dead-letter from inside that
handler, send there explicitly: `OnException<X>().Log("...").To("direct://errors")`.

### TryCatch (scoped)

A `try/catch/finally` block inside a route. Choose this when only a specific section of the pipeline needs special handling.

```csharp
.DoTry()
    .To("http://external-api/submit")
    .Process(async (e, ct) => await PostProcess(e, ct))
.DoCatch<HttpRequestException>()
    .Log("HTTP failure: ${exception.message}")
    .To("seda://retry-queue")
.DoCatch<TimeoutException>()
    .Log("Timeout, archiving")
    .To("sftp://archive/timeouts/")
.DoFinally()
    .Log("Attempt complete (success or failure)")
.End()
```

### OnException — scope form (chain)

Defines a handler for a specific exception type with full redelivery configuration. Two placement options:

**Inside a route** — handler applies only to that single route:

```csharp
From("kafka://orders")
    .OnException<TimeoutException>()
        .MaximumRedeliveries(3)
        .RedeliveryDelay(TimeSpan.FromSeconds(1))
        .UseExponentialBackOff()
        .BackOffMultiplier(2.0)
        .Handled()                        // mark exception as handled, exchange continues
        .To("seda://timeout-handler")
    .EndOnException()
    .Process(...)
    .To("rabbitmq://processed");
```

**At RouteBuilder level** — applies to every route of this builder, and to no route of another builder (Apache
Camel's RouteBuilder scope; the same holds for a builder's `Intercept*` and `OnCompletion`). Handlers shared by the
routes of several builders go into a [route configuration](#route-configuration--handlers-apart-from-the-routes):

```csharp
public class OrderRoutes : RouteBuilder
{
    protected override void Configure()
    {
        // Builder handlers — apply to all From(...) routes below, not to other builders' routes
        OnException<HttpRequestException>()
            .MaximumRedeliveries(5)
            .UseExponentialBackOff()
            .Handled()
            .To("seda://http-failures")
        .EndOnException();

        OnException<DbException>()
            .MaximumRedeliveries(2)
            .UseOriginalBody()            // restore original body before sending to handler
            .To("seda://db-failures")
        .EndOnException();

        // Multiple exception types in one block
        OnException(typeof(TimeoutException), typeof(SocketException))
            .MaximumRedeliveries(3)
            .To("seda://network-failures")
        .EndOnException();

        From("kafka://orders")
            .To("http://payments-svc/charge");

        From("kafka://shipments")
            .To("http://logistics-svc/dispatch");
    }
}
```

### Route configuration — handlers apart from the routes

Apache Camel's Route Configuration: `OnException` declared once, in a class of its own, for the routes of **every**
builder of the context. Use it when a module keeps its error handling in one place and its routes in others.

```csharp
public sealed class IntegrationErrors : RouteConfigurationBuilder
{
    protected override void Configuration()
    {
        // No id: the default — every route of the context that has no configurations assigned.
        RouteConfiguration()
            .OnException<HttpRequestException>()
                .MaximumRedeliveries(3)
                .UseExponentialBackOff()
                .Handled()
                .To("seda://http-failures");

        // By id: only the routes that name it.
        RouteConfiguration("audit")
            .OnException<Exception>().Handled().Log("audit failed: ${exception.message}");
    }
}

context.AddRoutes(new IntegrationErrors());          // a configuration builder is added like any builder
context.AddRoutes(new OrderRoutes());                // its routes get the default configuration

// A route picks configurations by id: exact ids, a wildcard ("audit*") or a regular expression, comma-separated.
From("direct://audit").RouteConfigurationId("audit").To("rabbitmq://audit");
```

- A handler of a configuration has everything a builder's has — redeliveries, `OnWhen`, `Handled`/`Continued`, the
  handler's steps. The steps are compiled into each route they apply to, so `.SpanTag(..., SpanTarget.Inbound)` there
  tags the request that failed.
- A route with assigned configurations does **not** get the default one. An id is unique within a context, and an
  exact id that no configuration has fails `Start()`.
- Inline, without a class: `context.AddRouteConfiguration(c => c.OnException<X>().Handled()...)` and
  `context.AddRouteConfiguration("audit", c => ...)`.
- Route-XML: `<routeConfiguration id="…">` with `<onException>` blocks, in a routes file or in `context.xml`, and
  `<route routeConfigurationId="…">`.
- `Intercept*` and `OnCompletion` are not part of a route configuration yet; share them through a base class.

### OnException — several handlers

Several handlers are several `OnException` blocks, each with its own redelivery options and its own steps:

```csharp
OnException<TimeoutException>()
    .MaximumRedeliveries(3)
    .RedeliveryDelay(TimeSpan.FromSeconds(2))
    .UseExponentialBackOff()
    .Log("Timeout, retry").To("seda://retry")
.EndOnException();

OnException<HttpRequestException>()
    .MaximumRedeliveries(5)
    .To("seda://http-fail")
.EndOnException();

OnException<DbException>()
    .To("seda://db-fail")
.EndOnException();
```

### Redelivery configuration

All modifiers below are valid inside an `OnException(...).EndOnException()` scope:

| Method | Purpose |
|--------|---------|
| `MaximumRedeliveries(n)` | Max retry attempts before handler fires; a redelivery re-runs the body the scope protects from its first step, not only the failed step |
| `RedeliveryDelay(TimeSpan)` | Base delay between attempts |
| `BackOffMultiplier(d)` | Multiplier applied to delay between attempts |
| `UseExponentialBackOff()` | Switch from fixed to exponential backoff |
| `Handled()` / `Handled(false)` | Suppress the failure; the route ends where it failed |
| `Continued()` | Suppress the failure and pick the route up at the step after the one that failed (Camel's `continued(true)`) |
| `OnWhen(predicate)` | Only fire the handler when predicate matches |
| `RetryWhile(predicate)` | Continue retrying only while predicate is true |
| `UseOriginalBody()` | Restore the original body before each retry and before the handler (headers are not restored) |
| `OnRedelivery(action)` / `OnRedelivery(processor)` | Callback fired before each retry attempt |
| `OnPrepareFailure(action)` / `OnPrepareFailure(processor)` | Callback fired before invoking the handler |
| `OnExceptionOccurred(action)` / `OnExceptionOccurred(processor)` | Callback fired the moment exception is caught; the processor form is what a markup route can name |
| `RetryAttemptedLogLevel(level)` | Log level for retry attempt messages |
| `RetriesExhaustedLogLevel(level)` | Log level for retries-exhausted message |
| `LogStackTrace(bool)` | Whether to log full stack trace |
| `LogExhausted(bool)` | Whether to log when retries are exhausted |
| `RedeliveryPolicy(policy)` | Apply a pre-built `RedeliveryPolicy` instance |

### Combined example

Global policy + route-local override + DLC + transacted-section retry, all together:

```csharp
public class PaymentRoutes : RouteBuilder
{
    protected override void Configure()
    {
        // 1. Global policy — transient HTTP errors retry 5x with exponential backoff
        OnException<HttpRequestException>()
            .MaximumRedeliveries(5)
            .RedeliveryDelay(TimeSpan.FromSeconds(1))
            .UseExponentialBackOff()
            .BackOffMultiplier(2.0)
            .RetryAttemptedLogLevel(LogLevel.Warning)
            .OnRedelivery(e => Metrics.Inc("redelivery", 1))
            .Handled()
            .To("seda://transient-failures")
        .EndOnException();

        From("kafka://payments?groupId=svc")
            .RouteId("payment-pipeline")
            // 2. Route-level dead letter — a failure no nearer handler takes ends up here
            .OnException<Exception>()
                .Handled()
                .To("seda://payments-dlq")
            .EndOnException()

            // 3. Route-local override — timeout policy specific to this route
            .OnException<TimeoutException>()
                .MaximumRedeliveries(2)
                .UseOriginalBody()
                .To("seda://payment-timeouts")
            .EndOnException()

            .Validate(e => ((Payment)e.In.Body!).Amount > 0)
            .Process(async (e, ct) => await EnrichWithCustomer(e, ct))

            // 4. Per-step retry: wrap the charge in a transaction that retries
            .Transacted()
                .Retry(attempts: 3, delay: TimeSpan.FromMilliseconds(500))
                .To("http://payments-gateway/charge")
            .EndTransaction();

        From("seda://payments-dlq")
            .Log("Payment DLQ — ${exception.message}")
            .To("sftp://archive/payments/failed/");
    }
}
```

Resolution when several handlers match: the nearest exception type wins among the route's `OnException`, its route configurations' and its builder's — on a tie the route's own, then the configuration's; a failure none of them took goes to the context's handlers and `DeadLetterChannel`, and otherwise stays unhandled (logged and propagated).

A failure with causes is matched as Apache Camel's `DefaultExceptionPolicyStrategy` matches it: every exception of the chain, from the innermost cause up to the one that was thrown, finds its nearest handler, and the handler with the smallest distance over the whole chain wins. The innermost cause only breaks a tie, and an exact type ends the search. So a cause does not win just because it is a cause:

```csharp
// UniqueViolationException : Exception, thrown with a driver exception inside:
//   UniqueViolationException -> PostgresException : NpgsqlException : DbException
OnException<DbException>().Handled().SetHeader("HttpStatus", 409);
OnException<Exception>().Handled().SetHeader("HttpStatus", 500);
// 500: the thrown exception is one step from Exception, its cause two steps from DbException.
```

To have such a failure taken by the specific handler, add a handler for the exception that is thrown (`OnException<UniqueViolationException>()`), or give the wide one an `OnWhen` that leaves it alone.

---

## Message Transformation

```csharp
// Set body — static, lambda, or expression
.SetBody("static value")
.SetBody(e => TransformPayload((Order)e.In.Body!))
.SetBody(JPath("$.order.items"))
.SetBody(Expr("${header.orderId}-${body}"))

// Transform body
.Transform(e => JsonSerializer.Serialize(e.In.Body))
.Transform(JPath<string>("$.order.summary"))

// Headers
.SetHeader("source", "order-service")
.SetHeader("source", e => e.In.GetHeader<string>("origin") ?? "unknown")
.SetHeader("total", JPath<decimal>("$.order.total"))
.RemoveHeader("internal-trace-id")

// Exchange properties
.SetProperty("retryCount", 0)
.SetProperty("startedAt", e => DateTimeOffset.UtcNow)
.RemoveProperty("temp-flag")

// Marshal / Unmarshal
.Marshal(typeof(JsonMessageSerializer))
.Unmarshal(typeof(XmlMessageSerializer), typeof(Order))

// HTML form data (built in): the posted fields, repeated names kept
.ConvertBody<FormBody>()
.SetHeader("claim", e => ((FormBody)e.In.Body!).Get("claim"))
```

### Attachments

A message carries attachments beside its body, as Apache Camel's `AttachmentMessage`: `exchange.In.Attachments` is an
ordered list (a name may repeat, as several files of one form field do) of `Attachment` objects with a name, a file
name, a content type, part headers and content that is read from the start on every open: bytes, a file, or a
`StreamCache`.

```csharp
.AddAttachment("note", Expr("${header.comment}"), fileName: "note.txt")     // from an expression
.AddAttachmentFromBody("invoice", fileName: "invoice.pdf", contentType: "application/pdf")
.AddAttachmentFromFile(Header("CamelFileAbsolutePath"))                     // read from disk on every send
.Filter("attachments.size > 0")
.RemoveAttachment("note")
```

```xml
<addAttachment name="note" expr="${header.comment}" fileName="note.txt"/>
<addAttachment name="invoice" fromBody="true" fileNameExpr="${header.number}.pdf" contentType="application/pdf"/>
<addAttachment fileExpr="${header.CamelFileAbsolutePath}"/>
```

- In expressions: `attachments.size`, `attachments[0].fileName`, `attachmentContent(name)` (bytes),
  `attachmentContentAsText(name)`, `attachmentContentType(name)`, `attachmentHeader(name, header)`, the names of Camel
  Simple. The content functions read the whole content, so they suit small parts.
- Attachments belong to the message: `Clone` and Split parts share their content, a step that writes `Out` with
  attachments replaces those of `In` and one without leaves them. A content source that holds a resource (a
  `StreamCache`, a file created with `deleteWithExchange: true`) is released with the exchange, like a body: read or
  copy it before the exchange ends (an `http:` consumer ends it once the response is written).
- A `.Replayable()` checkpoint copies attachment content; above `RedbRoute:Attachments:MaxReplayableBytes` (10 MB by
  default) the checkpoint is not taken and the exchange is not replayable, from the checkpoint or from the Tsak DLQ.
- Transports do not send attachments by themselves: only a producer whose protocol has a place for them does.
- `multipart/form-data` uploads and `multipart/mixed` bodies are read into attachments and written back by
  [redb.Route.DataFormats.Mime](redb.Route.DataFormats.Mime/README.md).
- A data format that needs the whole exchange (the content type with its parameters, the body as a stream, the
  attachments, the engine's stream cache options) implements `IMessageDataFormat`; `Marshal`, `Unmarshal` and
  `ConvertBody` call it with the exchange, as Camel's `DataFormat` is called.

Which headers a transport carries each way between the exchange and the wire is decided by a header filter strategy,
as Apache Camel's `HeaderFilterStrategy`: each transport has a default, and `headerFilterStrategy=#name` on an endpoint
names one of yours from the registry (HTTP, Kafka, RabbitMQ, AMQP, Azure Service Bus, IBM MQ, gRPC, SQS/SNS, AS2,
`vm:` sends). See [Header filter strategy](redb.Route/README.md#header-filter-strategy) and the README of each
transport.

---

## Expression Language

redb.Route has a compiled expression engine. Templates and predicates compile to `Func<IExchange, T>` via `System.Linq.Expressions` — no interpreter overhead, the compiled delegates are cached.

### Helpers

All helpers are `protected static` methods on `RouteBuilder` — use them directly inside `Configure()`:

```csharp
// Message accessors
Body()                          // read message body
Header("name")                  // read header value
Property("key")                 // read exchange property
Constant(42)                    // constant value
Exchange(e => e.RouteId)        // delegate over IExchange

// Structured data
JPath("$.order.total")          // JSONPath expression
JPath<decimal>("$.order.total") // typed JSONPath
XPath("/order/status/text()")   // XPath expression
XPath<string>("/order/status")  // typed XPath

// String templates (StringExpression — bridges ${...} to IExpression)
Expr("${header.orderId}")               // single header interpolation
Expr("${header.prefix}-${body}")        // multi-value template
Expr("header.amount")                   // raw value expression (no ${})
```

### Predicates

Every expression supports 17 predicate methods returning `IPredicate` for use in `Filter()`, `When()`, `Validate()`:

```csharp
// Comparison
Header("status").isEqualTo("active")
Header("status").isNotEqualTo("cancelled")
Header("amount").isGreaterThan(1000)
Header("amount").isLessThan(500)
Header("amount").isGreaterThanOrEqualTo(100)
Header("amount").isLessThanOrEqualTo(9999)
Header("amount").isBetween(100, 5000)

// String
Header("name").contains("Corp")
Header("name").startsWith("Order-")
Header("name").endsWith(".pdf")
Header("email").regex(@"^[\w.]+@[\w.]+\.\w+$")

// Collection
Header("type").In("order", "payment", "refund")

// Null
Header("optional").isNull()
Header("required").isNotNull()
```

### Expressions, templates and conditions

The full guide is [EXPRESSIONS.md](EXPRESSIONS.md): positions of the language, operators and functions, templates and
types, truthiness, braces and quoting, the `bean:` function, `Method()`, and what `check` / `pack` verify. Every
example there is run by the test suite. In short:

```csharp
.Filter("header.amount > 1000 AND header.region == 'eu'")      // a condition, written bare
.SetHeader("routeKey", Expr("${header.region}-${header.id}"))  // a template: text with placeholders
.SetHeader("total", Expr("${header.qty * header.price}"))      // a whole placeholder keeps its type
.SetBody(Expr("upper(body)"))                                  // an expression
.Filter("bean:loyalty.IsGold(header.customer)")                // a registry bean's method in a condition
.SetBody(Method("#pricing", "Gross(${header.qty}, 2.5)"))      // the same call, typed (Camel's method())
.SetHeader("note", "a>b is not a comparison here")             // a plain string is a literal
```

A root of your own (`${order.total}`) is a prefix resolver. Registered on a route context, it serves the expressions of
that context only and goes with it, so an unloaded module leaves nothing behind; the process-wide
`ExpressionResolver.RegisterPrefixResolver` is consulted after the context's own:

```csharp
context.RegisterPrefixResolver("order.", (exchange, path) => orders.Read(exchange, path));
```

---

## Other EIP Patterns

```csharp
// Wire Tap — send copy to audit without affecting main flow
.WireTap("seda://audit")

// Multicast — send to multiple endpoints in parallel
.Multicast().To("direct://service-a").To("direct://service-b").EndMulticast()

// Throttle — rate limiting
.Throttle(100)                              // max 100 messages/second
.Throttle(500, TimeSpan.FromMinutes(1))     // max 500 per minute

// Circuit Breaker
.CircuitBreaker(cb => cb
    .Threshold(5)
    .ResetTimeout(TimeSpan.FromSeconds(30)))

// Idempotent Consumer — deduplicate (works as outbox-style dedup with persistent backend)
.IdempotentConsumer(e => e.In.GetHeader<string>("messageId"), repository)
//   InMemoryIdempotentRepository       — process-local, default
//   SqlIdempotentRepository            — ADO.NET, two-phase commit, survives restarts
//   RedbIdempotentRepository           — redb.Core RTTI storage, two-phase commit, cluster-wide

// Claim Check — park a large body, carry a short key through the route
.ClaimCheck(ClaimCheckOperation.Set, "order-42")   // body → key (original type kept in headers)
.To("kafka://orders")                              // the broker carries the key, not the payload
.ClaimCheck(ClaimCheckOperation.Get, "order-42")   // key → body

// Push/Pop use an exchange-scoped stack instead of a key, and nest
.ClaimCheck(ClaimCheckOperation.Push)
.Enrich("http://scoring/api")
.ClaimCheck(ClaimCheckOperation.Pop)
//   InMemoryClaimCheckRepository — process-local, the default when none is named
//   FileClaimCheckRepository     — one file per claim with TTL, for very large bodies or a shared FS
//   context.AddClaimCheckRepository("big-payloads", repo) then .ClaimCheck(op, key, repositoryName: "big-payloads")

// Loop — fixed count or conditional; the body runs until End()
.Loop(3).Process(e => Retry(e)).End()
.Loop(e => !e.In.GetHeader<bool>("done")).Process(e => DoWork(e)).End()

// Delay
.Delay(TimeSpan.FromSeconds(5))
.Delay(e => TimeSpan.FromSeconds(e.In.GetHeader<int>("backoff")))

// Resequencer — reorder messages
.Resequence(e => e.In.GetHeader<long>("sequenceNumber"))

// Enrich — content enricher
.Enrich("http://api/details", (original, enrichment) => Merge(original, enrichment))

// Saga — compensating steps
.Saga(s => s
    .Step(
        action:     async (e, ct) => await ReserveInventory(e, ct),
        compensate: async (e, ct) => await ReleaseInventory(e, ct))
    .Step(
        action:     async (e, ct) => await ChargePayment(e, ct),
        compensate: async (e, ct) => await RefundPayment(e, ct))
    .OnCompletion(async (e, ct) => await PublishOrderCompleted(e, ct)))

// Transacted — wrap pipeline step in TransactionScope
.Transacted()

// Control Bus — manage routes at runtime (start/stop/suspend/resume/restart/status/stats/fail)
.ControlBus(ControlBusAction.Stop, "orders")            // "current" targets the sending route
.To("controlbus:route?routeId=orders&action=restart")  // or as a URI
//   controlbus:notify also exposes route lifecycle events as a consumer (beyond Camel)

// Process — inline async with CancellationToken
.Process(async (exchange, ct) =>
{
    var order = (Order)exchange.In.Body!;
    var result = await ProcessOrder(order, ct);
    exchange.In.Body = result;
})
```

### A Wire Tap runs on a bounded pool

Each `WireTap` runs its copies on a pool of its own, built from a thread pool profile as Apache Camel builds one per
EIP: at most `MaxConcurrency` copies at a time (20 by default), at most `MaxQueueSize` waiting (1000), and a copy
that finds both full is handled by `RejectedPolicy`:

| `RejectedPolicy` | What happens |
|---|---|
| `CallerRuns` (default) | the route's own thread runs the copy before it goes on: nothing is lost, the source slows down |
| `Discard` | the copy is dropped, counted and logged; the route goes on at once |
| `Abort` | the step fails with `RejectedExecutionException`, which the route can handle |

A copy the caller runs is still detached: it runs outside the caller's transaction and without its deferred sends,
on the clone, and its failure never fails the route. A tap whose target is slow (an audit store, a remote sink)
therefore costs the route's own threads once its pool is full, instead of an unbounded pile of background work;
`redb.route.pool.caller_runs` shows when that starts.

```csharp
// The default profile for every tap that names none
var context = new RouteContext(options: new RouteEngineOptions
{
    DefaultThreadPoolProfile = { MaxConcurrency = 20, MaxQueueSize = 1000 },
});

// A named profile, picked by executorService
context.AddThreadPoolProfile("audit", new ThreadPoolProfile
{
    MaxConcurrency = 50,
    MaxQueueSize = 5000,
    RejectedPolicy = ThreadPoolRejectedPolicy.Discard,   // an audit copy may be lost under overload
});

From("direct://orders")
    .WireTap("seda://audit", executorService: "audit")
    .To("direct://process");
```

Named profiles also come from configuration (`RedbRoute:ThreadPoolProfiles:<name>`, and
`RedbRoute:DefaultThreadPoolProfile`). A module that builds its routes in code registers its profile with
`AddThreadPoolProfile` before its routes start; registering a name again with other bounds throws, and a tap that
names an unknown profile fails when its route is built. When the context stops, the copies still running or waiting
get the shutdown timeout to finish; what is left is counted (`redb.route.pool.not_drained`) and logged.

Metrics, tagged with `profile`, `step` and `route`: `redb.route.pool.active`, `redb.route.pool.queued`,
`redb.route.pool.caller_runs`, `redb.route.pool.rejected`, `redb.route.pool.failed`, `redb.route.pool.not_drained`.

### Where an OnCompletion block runs

As in Apache Camel, an `OnCompletion` block runs in the caller once the route has finished, and the caller waits for
it before it gets the exchange back. `ParallelProcessing()` runs the block on a bounded pool of its own instead (the
default thread pool profile), and `ExecutorService("name")` on one built from a named profile; the caller then goes on
at once, and the context waits for running blocks when it stops. `ModeBeforeConsumer()` runs the block before the
consumer writes its reply.

```csharp
From("direct://orders")
    .OnCompletion().OnCompleteOnly().To("direct://audit").EndOnCompletion()                       // the caller waits
    .OnCompletion().ParallelProcessing().To("seda://notify").EndOnCompletion()                    // the caller does not
    .To("direct://process");
```

In every mode the block gets a copy of the exchange and never changes the route's result: a block that fails is
logged and counted (`redb.route.oncompletion.failed`). A block after the consumer runs outside the caller's
transaction and without its deferred sends, and it never gets the caller's cancellation token: an aborted request
does not cut an audit or a cleanup half way.

---

## Bean References

User code is called through the `bean:` component, Apache Camel's bean component. Every spelling below, in C# or
in XML, produces the same endpoint, so its cache entry, statistics and redaction are the same:

```csharp
.To("bean:#pricing?method=Gross(${header.qty}, ${header.price})")  // the URI
.Bean("#pricing", "Gross(${header.qty}, ${header.price})")          // Camel's bean(ref, method)
.Bean("Acme.Orders.Pricing, Acme.Orders", "Gross")                  // an instance the endpoint creates
```

```xml
<bean ref="#pricing" method="Gross(${header.qty}, ${header.price})"/>
<bean beanType="Acme.Orders.Pricing, Acme.Orders" method="Gross" Currency="EUR"/>
<to><bean path="#pricing" method="Gross"/></to>
<to uri="bean:#pricing?method=Gross"/>
```

- **The target.** `#name` is an object in the context registry (`AddToRegistry`, or a `<bean name type>`
  declaration under `<routes>` or `<context>`). `Namespace.Type, Assembly` is an instance created per endpoint;
  further options (`Currency="EUR"`) set its public properties.
- **The method.** `method=Name` calls a method taking `(IExchange)` or `(IExchange, CancellationToken)`.
  `method=Name(arg, ...)` binds each argument from a route-language expression and converts it to the
  parameter type; an `IExchange`, `IMessage` or `CancellationToken` parameter is filled in by the binding.
  Without `method=` the single suitable method is called.
- **The result.** A returned value (awaited for `Task<T>` and `ValueTask<T>`) becomes the body; a `void` or
  `Task` method leaves the body as it was.
- **An `IProcessor` object.** `bean:#myProcessor` calls its `Process(IExchange, CancellationToken)` when that is
  the type's single suitable method. If the type has others, name it: `bean:#myProcessor?method=Process`.
- **Lifetime.** An instance lives as long as its endpoint, so equal URIs share it. For a service per exchange,
  `.Bean<TService>((service, exchange) => ...)` resolves `TService` from the exchange's service provider.

A registry bean's method can also stand where an expression stands: in a condition, a value or a template.

```csharp
.Filter("bean:loyalty.IsGold(header.customer)")                 // the expression function, bare
.SetHeader("total", Expr("${bean:pricing.Gross(header.qty, 2.5)}"))
.Filter(Method("#loyalty", "IsGoldAsync(${header.customer})"))  // Camel's method(); Task<bool> is awaited here
```

```xml
<filter expr="bean:loyalty.IsGold(header.customer)">
  <setBody expr="${bean:pricing.Badge(header.customer, ${header.points})}"/>
</filter>
```

The function is synchronous, as in Apache Camel's Simple language: an asynchronous method is called as a step.
`Method()` in a condition awaits a `Task<bool>`. The rules are in [EXPRESSIONS.md](EXPRESSIONS.md#11-calling-a-bean-bean).

---

## Request-Response (InOut)

For synchronous request-response over HTTP/gRPC/WebSocket, mark the listener as `InOut()` and finish the route with `.Respond()`:

```csharp
public class OrderApi : RouteBuilder
{
    protected override void Configure()
    {
        From(Http.Listen("/api/orders").Port(8080).InOut())
            .Unmarshal(typeof(JsonMessageSerializer), typeof(CreateOrderRequest))
            .Process(async (e, ct) =>
            {
                var req  = (CreateOrderRequest)e.In.Body!;
                var resp = await orderService.CreateAsync(req, ct);
                e.In.Body = resp;
            })
            .Marshal(typeof(JsonMessageSerializer))
            .Respond();   // returns the body to the HTTP client
    }
}
```

The same pattern works for `GrpcDsl.Listen(...)` and `Ws.Listen(...)`.

---

## Concurrency & Parallelism

redb.Route separates concurrency into two axes: **consumer-level** (how many messages the source pulls at once — a transport option like `.ConcurrentConsumers(N)` / `.MaxConcurrentCalls(N)` / Kafka partitions) and **processing-level** (how many the pipeline processes at once, via the **`.Threads(N)`** EIP).

```csharp
// Serial poll source (File/SQL/S3/IMAP/…) → fan the processing out to a pool of 10:
From("file://in").Threads(10).Process(HeavyTransform).To("http://api").End();

// Broker source → use its native competing-consumer knob (keeps delivery/ack semantics):
From(Mqtt.Subscribe("telemetry/#").Qos(1).ConcurrentConsumers(5)).Process(Ingest).End();
```

`.Threads(N)` is an async boundary (like `.To("seda://")`): backpressured bounded queue, own DI scope per exchange, graceful drain-on-stop, errors routed to `OnException` — ordering not preserved when `N > 1`. Full guide, per-transport table, and Camel mapping: **[CONCURRENCY.md](CONCURRENCY.md)**.

---

## Behaviour Guarantees

A few behaviours are easy to get wrong from reading a single method, so they are stated here.

### A stopped exchange and `DoFinally`

`exchange.Stop()` stops the pipeline from running its remaining steps; it is not an exception. A `DoFinally()` block
still runs, because it is the C# `finally` of `TryCatchProcessor`: the body is abandoned at the point of the stop and
the finally runs on the way out. A failure and a cancellation behave the same way. `DoCatch` / `DoFinally` therefore
give you a cleanup hook that fires whatever happened inside the try.

### A stop in a route called over `direct-vm:`

A plain `direct-vm:` call runs the called route on the caller's own exchange. A `Stop()` in the called route therefore
ends the caller's route too, and an HTTP consumer further up the chain answers with what the called route left on the
exchange: its body, its `redbHttp.ResponseCode` and its headers. The calling route does not get control back:

- a check after `.To("direct-vm:...")` does not run, because the caller's route is stopped;
- a `DoTry` / `DoCatch` around the call does not catch anything when the called route marked its exception handled
  (`ExceptionHandled = true`), since no exception is thrown;
- `headerFilterStrategy=#name` on the call runs the called route on a linked copy, but the copy hands the stop back
  with the body, the reply headers, the properties and the exception, so the caller stops the same way.

To answer on its own terms, the caller uses `Enrich`. It calls on a linked copy, the stop stays on that copy, and the
merge function decides what comes back: the body and the headers of the exchange it returns are written to the
original, and so is its exception. Return the original from the merge:

```csharp
From("http://0.0.0.0:8080/parties/find-user")
    .Enrich("direct-vm:auth.check", (original, call) =>
    {
        var reply = call.HasOut ? call.Out! : call.In;
        if (reply.Headers.TryGetValue("redbHttp.ResponseCode", out var code) && Convert.ToInt32(code) >= 400)
        {
            original.In.Body = "{\"code\":\"parties.not_allowed\"}";
            original.In.Headers["redbHttp.ResponseCode"] = 403;
            original.In.Headers["redbHttp.ResponseContentType"] = "application/json";
            original.Properties["refused"] = true;
        }
        else original.In.Body = reply.Body;
        return original;
    })
    // the steps after Enrich run in both cases; ${property.refused} tells them apart
```

### The Out → In merge between pipeline steps

When a step writes `exchange.Out`, the pipeline merges it into `In` before the next step: the body and every header of
`Out` are copied over, `ContentType` is copied only when `Out` carries one (a step that leaves it `null` does not wipe
the In content type), and `Out` is then cleared. The merge happens only between steps, so the last step's `Out` is left
in place for an InOut caller.

### Properties in a Split branch

A `Split` branch is a child exchange, as in Apache Camel. A part that is an `IMessage` (a record of a batch consumer,
for example) becomes the branch's message: a copy with its own body, headers and content type, without the parent's
headers. Any other part becomes the body under a copy of the parent's In headers. The split metadata are exchange
properties of the branch, not headers: `CamelSplitIndex`, `CamelSplitSize`, `CamelSplitComplete`, and
`CamelCorrelationId` (the parent's exchange id); read them as `${property.CamelSplitIndex}` or
`exchange.GetProperty<int>(ExchangePropertyKeys.SplitIndex)`. A streaming split knows the size only at its end: the
last part and the parent carry `CamelSplitSize`. The branch inherits the parent's properties: the property dictionary is
inherited, and the values are shared, not deep-copied. Writing a property on a branch does not reach the parent; the
aggregation strategy decides what goes back.

### `now()` and `delay`

- `now()` returns a `DateTime` with `DateTimeKind.Utc`.
- `delay` accepts a `TimeSpan`, an `int` / `long` / `double` meaning milliseconds, a string that parses as a number of
  milliseconds, or a string that parses as `hh:mm:ss`. Anything else throws `InvalidOperationException` at run time.

---

## Reliability

redb.Route provides four primitives for at-least-once and exactly-once delivery. They compose: enable confirms on the producer, persistent dedup on the consumer, polling outbox in your service — you have the same guarantees that frameworks bundle as `UseOutbox()`, just spelled out.

### RabbitMQ Publisher Confirms + Deferred Consumer Ack

The RabbitMQ producer uses publisher confirms by default with broker-side flow control:

```csharp
.To(Rabbit.Queue("orders")
    .Host("rabbit.local")
    .ConfirmTimeout(5000)                // a send the broker does not confirm in 5 s fails (RabbitMQPublishTimeoutException)
    .Mandatory()                         // unroutable messages surface as exceptions (BasicReturn)
    .Transacted(false)                   // or use AMQP transactions instead of confirms
    .AutomaticRecovery(true)             // reconnect + re-declare topology on broker restart
    .TopologyRecoveryEnabled(true))
```

Every `BasicPublishAsync` call awaits broker confirmation, at most `confirmTimeout` milliseconds, so a broker that blocks its publishers under a memory or disk alarm fails the send instead of holding it; producer back-pressure kicks in when `maxOutstandingConfirms` (a URI parameter, 2048 by default) is reached. `Mandatory(true)` surfaces `BasicReturn` events as exchange exceptions — routing failures fail loudly.

### Deferred Ack — `ITransactedAction` (RabbitMQ, AMQP, IBM MQ, Kafka)

The deferred send pattern is implemented uniformly across the brokers. When `.Transacted()` is active, a producer send fires not at the step but after the transaction closed; the consumer settles the incoming delivery after that. Both are registered as `ITransactedAction` instances on the exchange (`exchange.Properties["TRANSACT_ACTION"]`) and execute together when the `TransactionScope` closes.

| Transport | Unit of work succeeded | Unit of work failed |
|-----------|--------|----------|
| **RabbitMQ** consumer | `TxCommit` + `BasicAck(deliveryTag)` | tried again up to `maximumRetryAttempts`, then `BasicReject(requeue=false)` to the dead letter exchange (`rejectAndDontRequeue=false`: `BasicNack(requeue=true)`) |
| **RabbitMQ** producer | `BasicPublishAsync` fires | message dropped |
| **AMQP 1.0** consumer | `receiver.Accept(msg)` | `receiver.Release(msg)` |
| **AMQP 1.0** producer | `sender.Send(msg)` fires | message dropped |
| **IBM MQ** consumer | `QueueManager.Commit()` (MQCMIT) | `QueueManager.Backout()` (MQBACK) |
| **IBM MQ** producer | MQPUT + MQCMIT | message dropped |
| **Kafka** consumer | offset committed after the route, or inside the producer's Kafka transaction (below) | offset not committed; `breakOnFirstError=true` reads the record again |
| **Kafka** producer | `ProduceAsync` fires; with `transactionalIdPrefix` the block's sends commit as one Kafka transaction | message dropped |

A unit of work ends in one order: the database transaction completes and closes, then the deferred sends go out, then the consumer acknowledges the incoming message. The acknowledgement belongs to the consumer, not to the transaction: a delivery is settled only after the whole unit of work succeeded, and left unsettled when it was not, so the broker redelivers it. See [TRANSACTIONS.md](TRANSACTIONS.md). IBM MQ additionally tracks `BackoutCount`; if it reaches `BackoutThreshold`, the message moves to a backout queue instead of rolling back into the main queue indefinitely (poison message handling).

```csharp
// Same .Transacted() syntax regardless of broker
From(Rabbit.Queue("orders").Transacted(true))
    .Transacted()
    .Process(async (e, ct) => await SaveToDb(e, ct))
    .To(Rabbit.Queue("processed").Transacted(true));
// Commit: the database, then BasicPublish(processed), then BasicAck(orders)
// Rollback: send dropped; the delivery is tried again, then rejected to the dead letter exchange

From("wmq://ORDERS.IN?transacted=true")
    .Transacted()
    .Process(async (e, ct) => await SaveToDb(e, ct))
    .To("wmq://ORDERS.OUT?transacted=true");
// Commit: MQCMIT on both consumer and producer
// Rollback: MQBACK — message back in ORDERS.IN

From(Kafka.Topic("payments").GroupId("svc"))
    .Transacted()
    .Process(async (e, ct) => await SaveToDb(e, ct))
    .To(Kafka.Topic("processed").TransactionalIdPrefix("payments-svc"));
// Commit: the database, then one Kafka transaction with the send and the consumed offset
// Rollback: nothing sent, offset not committed
```

### Lost connections: reconnect, health and your own reaction

A connector that runs on the connection supervisor (IBM MQ: poll and batch consumers, the XMS listener, the producer
with its reply receivers) does the same when its broker restarts or the network drops:

- it reconnects by itself, 1 s after the loss, then 2, 4, 8 ... up to 30 s between attempts; one attempt is given up
  after 30 s, so a connect that hangs while the broker starts does not stop the next one;
- it writes one warning line when the connection is lost and one information line when it is back (failed attempts
  are logged at debug level), so a long outage does not flood the log;
- the endpoint's health says so: `Warning` while the first attempt is pending, `Critical` once an attempt failed, back
  to the counters when the connection is restored. A `Critical` source endpoint makes its route `Unhealthy` in the
  route health check, so a consumer that cannot reach its broker is visible on `/health`, not only in the log;
- `IEndpointStatistics.Reconnects` counts the losses it recovered from. A loss is not counted in `Errors`: it is not a
  failed message, so health is `Healthy` again as soon as the connection is back and the error rate stays the rate of
  failed messages.

A producer does not resend: a send that failed on the lost connection may have arrived. The next send reconnects; a send
that comes before the next attempt is due fails at once and says when it is due. A transacted send whose commit (MQCMIT)
meets the lost connection is reported as in doubt.

The schedule is set once for the context, under `RedbRoute:Reconnect`:

```jsonc
// appsettings.json
{
  "RedbRoute": {
    "Reconnect": {
      "Delay": "00:00:01",          // pause before the first attempt
      "Multiplier": 2.0,            // each failed attempt multiplies the pause
      "MaxDelay": "00:00:30",       // longest pause
      "AttemptTimeout": "00:00:30", // one attempt is given up after this
      "WarningPeriod": "00:00:00"   // > 0: a loss stays Warning (not Critical) for this long
    }
  }
}
```

`WarningPeriod` is for brokers that restart on purpose, such as nightly maintenance: with `"00:02:00"` a restart that is
over within two minutes never turns the route `Unhealthy`.

#### Connection events

Every change is also an event: `ConnectionLost`, `ReconnectFailed` (an attempt failed) and `ConnectionRestored`. You get
them in two ways, both fed from one queue of the context after the change: a listener that is slow or throws holds up
nothing, the reconnect goes on. When listeners fall more than 1024 events behind, the oldest events are dropped and one
warning line says so.

| `ConnectionEvent` property | `controlbus:notify` header | Meaning |
|---|---|---|
| `Kind` | `controlbus.event` | `Lost`, `AttemptFailed`, `Restored` (headers: `ConnectionLost`, `ReconnectFailed`, `ConnectionRestored`) |
| `Endpoint` | `controlbus.endpoint` | the endpoint, short form, secrets masked |
| `RouteId` | `controlbus.routeId` | the route that reads from the endpoint; none for a producer or an endpoint several routes read |
| `Connection` | `controlbus.connection` | which connection, such as `wmq:ORDERS consumer worker 2` or `wmq:ORDERS listener` |
| `State` | `controlbus.connectionState` | `Connected`, `Recovering` or `Disconnected` after the change |
| `Error`, `ErrorMessage` | `controlbus.error` | the failure (the header carries the masked message); none on `Restored` |
| `Attempt` | `controlbus.attempt` | failed attempts since the loss; 0 on `Lost` |
| `NextDelay` | `controlbus.nextDelayMs` | time until the next attempt; none on `Restored` |
| `Outage` | `controlbus.outageMs` | how long the connection has been lost; on `Restored`, how long it was |
| `Reconnects` | `controlbus.reconnects` | how many times this connection was restored |
| `Time` | `controlbus.timestamp` | when, UTC |

**A route on `controlbus:notify`** receives each event as a message: the body is the event name, the fields are
headers. `events=` filters by name, `routeId=` by route. This works the same from C# and from XML route files:

```csharp
// Alert on a lost connection and on its recovery.
r.From("controlbus:notify?events=ConnectionLost,ConnectionRestored")
    .RouteId("connection-alerts")
    .To("log://connections?level=Warning")
    .To("http://alerts.internal/hooks/route");
```
```xml
<route id="connection-alerts">
  <from uri="controlbus:notify?events=ConnectionLost,ConnectionRestored"/>
  <to uri="log://connections?level=Warning"/>
  <to uri="http://alerts.internal/hooks/route"/>
</route>
```

**A listener in code** overrides `IRouteLifecycleListener.OnConnectionEvent` (all other methods have empty defaults):

```csharp
public sealed class ConnectionWatcher(IRouteContext context, ILogger<ConnectionWatcher> logger) : IRouteLifecycleListener
{
    public async Task OnConnectionEvent(ConnectionEvent e, CancellationToken ct)
    {
        logger.LogWarning("{Kind} {Connection} ({Endpoint}): outage {Outage}, {Error}",
            e.Kind, e.Connection, e.Endpoint, e.Outage, e.ErrorMessage);

        // Give up on a consumer that has been away for ten minutes: stop its route, a person starts it again.
        if (e.Kind == ConnectionEventKind.AttemptFailed && e.RouteId is { } routeId && e.Outage > TimeSpan.FromMinutes(10))
            await context.StopRoute(routeId, ct);
    }
}

// Registration: on the context ...
context.AddLifecycleListener(new ConnectionWatcher(context, loggerFactory.CreateLogger<ConnectionWatcher>()));
// ... or from DI
services.AddRouteContextConfigurator((sp, ctx) =>
    ctx.AddLifecycleListener(new ConnectionWatcher(ctx, sp.GetRequiredService<ILogger<ConnectionWatcher>>())));
```

#### Deciding what to do: the Control Bus

The reconnect itself is not yours to steer; what happens to the route is. The Control Bus (`controlbus:route`, or
`.ControlBus(...)` in C#) acts on a route at runtime, and a route on `controlbus:notify` can send to it:

| `action` | What it does |
|---|---|
| `start` | starts a stopped route |
| `stop` | stops the route: its consumer and its reconnect loop end; the route stays registered |
| `suspend` | the same as `stop` |
| `resume` | starts a stopped or suspended route again, honouring its route policy |
| `restart` | `stop`, then `start` after `restartDelay` ms (default 1000) |
| `fail` | stops the route and marks it `Errored`: the route health check reports it `Unhealthy` |
| `status` | puts the route's status on the message body |
| `stats` | puts the route's statistics (all routes without `routeId`) on the message body |

Options: `routeId` (required except for `stats`; `current` means the route that sends), `action`, `async=true` to act
without waiting (default `false`), `restartDelay` (ms), `loggingLevel` (default `Info`). The Control Bus acts within
its own context; to control another context, send over `direct-vm:` or `vm:` to a route there.

Fail the consumer route once an attempt to reconnect failed, so the health check and your orchestrator see it at once:

```csharp
r.From("controlbus:notify?events=ReconnectFailed&routeId=orders-in")
    .RouteId("orders-in-give-up")
    .To("controlbus:route?routeId=orders-in&action=fail");
```
```xml
<route id="orders-in-give-up">
  <from uri="controlbus:notify?events=ReconnectFailed&amp;routeId=orders-in"/>
  <to uri="controlbus:route?routeId=orders-in&amp;action=fail"/>
</route>
```

Stop a route while the broker is away and start it again by hand or from another route
(`controlbus:route?routeId=orders-in&action=start`), or restart it after a pause:
`controlbus:route?routeId=orders-in&action=restart&restartDelay=5000`.

What not to do in a reaction: resend messages (a send that failed on a lost connection may have arrived, a resend can
duplicate it), wait for a person or do long I/O inside a listener (alert instead and decide later through the Control
Bus), or change addresses and passwords from a reaction (they belong to the endpoint's connection settings).

### Kafka exactly-once (EOS)

`TransactionalIdPrefix` switches a Kafka producer to Kafka transactions. The sends it defers in a `.Transacted()` block
commit as one Kafka transaction, all or none; when the route consumed from Kafka on the same cluster, the consumed
offset commits in that transaction too (`SendOffsetsToTransaction`), so the output and the offset move together.
Readers use `read_committed`, librdkafka's default. The database is not part of the Kafka transaction: it commits first,
and the idempotent consumer covers a failure between the two.

```csharp
From(Kafka.Topic("orders").Brokers("broker1:9092,broker2:9092").GroupId("order-svc"))
    .Transacted()
        .To(Kafka.Topic("orders.enriched")
            .Brokers("broker1:9092,broker2:9092")
            .TransactionalIdPrefix("order-svc"))   // acks=all and idempotence come with it
    .End();
```

The prefix names the producer; the connector appends the machine, the process and the producer's number, so nodes
deploying one configuration never fence each other. Details in the
[Kafka connector README](redb.Route.Kafka/README.md).

### Persistent Idempotent Consumer (de-facto outbox for dedup)

`IdempotentConsumer` claims a message's key before its block runs and skips a message whose key is already claimed. With a persistent backend the claim survives restarts and is shared by every node on the same database, the same role an Outbox `processed_messages` table plays in MassTransit / NServiceBus: the database's unique key decides which node processes a message.

Three backends ship today:

| Backend | Storage | Across nodes |
|---------|---------|:--:|
| `InMemoryIdempotentRepository` | Process memory | — |
| `SqlIdempotentRepository` | ADO.NET table (any provider), DDL ships with the package | Yes |
| `RedbIdempotentRepository` | redb object guarded by a unique key | Yes |

The key is settled when the exchange's unit of work ends, before the consumer acknowledges the message or hands it back (Apache Camel's defaults): confirmed on success, removed on failure anywhere in the route, so the redelivery is processed again. Inside `.Transacted()` the key follows the transaction instead: it commits with the work and goes with a rollback. Details in [TRANSACTIONS.md](TRANSACTIONS.md#idempotent-consumer).

```csharp
// Register a persistent backend under a name
context.AddRedbIdempotentRepository("payments-inbound", ttl: TimeSpan.FromDays(7));

// Use it in any route
From("kafka://payments")
    .Transacted()
        .IdempotentConsumer(Header("messageId"), "payments-inbound")
            .Process(/* the work */)
        .EndIdempotentConsumer()
    .End();
```

### Outbox via Sql polling

The classic transactional outbox pattern: the service writes the event as a row of an `outbox` table in the same database
transaction as the business write, and a relay route polls the rows and publishes them, marking each one only after the
broker has taken it:

```csharp
// The relay: one exchange per unsent row; onSuccess marks the row once the send went through.
From(Sql.Poll("select id, payload from outbox where sent = false order by id")
        .DataSource("main")
        .Delay(1000)
        .OnSuccess("update outbox set sent = true where id = :#id"))
    .SetBody(ex => ex.In.Headers["payload"])
    .To("kafka://order-events");
```

A failed send leaves the row unmarked and the next poll sends it again; a crash between the send and `onSuccess` sends it
twice, so the receiving side deduplicates. The full recipe, both routes, is in
[TRANSACTIONS.md](TRANSACTIONS.md#routes-that-do-not-start-from-a-broker-the-outbox-recipe).

---

## Validation

```csharp
// JSON Schema
.ValidateJsonSchema("""
{
    "type": "object",
    "required": ["orderId", "amount"],
    "properties": {
        "orderId": { "type": "string" },
        "amount":  { "type": "number", "minimum": 0 }
    }
}
""")

// XSD: the schema's text, one file (its imports have no location to resolve from). A schema's own DOCTYPE is
// skipped; a message with a DTD is refused.
.ValidateXsd(xsdContent)

// XSD from a file, with its xs:import and xs:include read relative to it (UBL, ebMS3, any multi-file schema)
.ValidateXsdFile("schemas/ubl/maindoc/UBL-Invoice-2.1.xsd", schemaRoot: "..")

// Custom predicate
.Validate(e => ((Order)e.In.Body!).Amount > 0, "Amount must be positive")

// An expression read as a condition, as Filter and When read one; Method() calls a registry bean
.Validate(Expr("header.amount > 0"), "Amount must be positive")
.Validate(Method("#rules", "IsAllowed(${header.customer})"), "Customer not allowed")   // Task<bool> is awaited

// FluentValidation and DataAnnotations (redb.Route.Validation.Adapters)
.ValidateFluent(new OrderValidator())
.ValidateAnnotations()
```

### A streamed body

A consumer that streams its body (an HTTP request, an S3 object, a file read with `streamBody=true`) hands the route
a stream that reads forward only. `ValidateXsd`, XPath and JsonPath read such a stream once, into memory, and the
bytes they read become the body, so the step after them (`.To("file:…")`, for example) still has the whole document;
the source stream is closed. A stream that can seek is read in place and left at its position. For a large streamed
body put `.StreamCaching()` before the step: the cache spools to disk past its threshold and can seek, so the body
stays in the cache instead of a byte array. The XSD check then reads the document as a stream; XPath and JsonPath
still build the document tree in memory.

### Multi-file XSD schemas

`ValidateXsdFile(path, targetNamespace, schemaRoot, throwOnFailure)`, `<validateXsd file="…" schemaRoot="…"/>` and
`validator:path.xsd?schemaRoot=…` read the schema from its file, so its imports and includes resolve relative to it.
The path goes through the context's resource resolver, as `xslt` does. Imports and includes are read only from
under `schemaRoot`: a directory relative to the schema's own, which is the default. UBL keeps `maindoc/` next to
`common/`, so `schemaRoot=".."` there.

What is refused, when the route is built, with a message naming the reference:

- an import or include that is not found, even one the schema does not use;
- one outside `schemaRoot`, including an absolute `file:` path;
- one on the network (`http://…`, such as `http://www.w3.org/2001/xml.xsd`): copy the file into the package and point
  `schemaLocation` at it.

A DOCTYPE in the schema or in an imported file is skipped, never fetched (W3C's `xmldsig-core-schema.xsd` has one).
Once imports load, an `xs:any processContents="lax"` over an imported namespace is validated against its
declarations. Inline content, `ValidateXsd(string)` and `ValidateXsd(XmlSchemaSet)` are unchanged.

---

## Testing with Mock

The built-in `mock:` endpoint records received messages and lets you assert on them — no external broker needed in unit tests.

```csharp
// redb.Route.TestKit: SendBodyAndHeader, Mock
public class OrderRouteTests
{
    [Fact]
    public async Task Route_filters_and_forwards_new_orders()
    {
        await using var context = new RouteContext();
        context.AddRoutes(r => r
            .From("direct://input")
            .Filter("header.type == 'new'")
            .To("mock://received"));
        await context.Start();

        await context.SendBodyAndHeader("direct://input", "payload-1", "type", "new");
        await context.SendBodyAndHeader("direct://input", "payload-2", "type", "old");

        var mock = context.Mock("mock://received");
        Assert.Equal(1, mock.ReceivedCount);
        Assert.Equal("payload-1", mock.ReceivedExchanges[0].In.Body);
    }
}
```

`MockDsl.Endpoint("name").ExpectedMessageCount(n)` also supports awaiting an expected message count with timeout — useful for asynchronous routes.

---

## Telemetry

Built-in OpenTelemetry — distributed traces and metrics out of the box.

```csharp
// Per-step tracing and metrics — scope style
From("kafka://orders")
    .Traced("order-processing")
        .SetBody(JPath("$.order"))
        .Process(async (e, ct) => await Enrich(e, ct))
    .EndTraced()
    .Metered("order-throughput")
        .To("rabbitmq://processed")
    .EndMetered();

// Per-step — inline style
From("kafka://orders")
    .Traced("validate", async (e, ct) => await ValidateOrder(e, ct))
    .Metered("transform", e => { e.In.Body = Transform(e); })
    .To("rabbitmq://processed");

// Configure via options
builder.Services.Configure<RouteEngineOptions>(o =>
{
    o.EnableTelemetry = true;   // default: true
    o.EnableMetrics   = true;   // default: true
});
```

Metrics exposed: `redb.route.messages.processed`, `redb.route.messages.failed`, `redb.route.processing.duration` — per route and per step.

### Finding a trace by a business key — `SpanTag`

`.SpanTag(key, value)` puts one attribute on a span, so a trace can be found by an order number, a batch id, a
document key. Jaeger's tag search and Tempo's TraceQL (`{ span.sap.order.id = "A-42" }`) find a trace by an
attribute on **any** of its spans, not only the root. The value is a literal or, as in `SetHeader`, an expression
evaluated per message; the exchange is not touched:

```csharp
From("http://0.0.0.0:8080/sap/ack")
    .Unmarshal<SapAck>("application/json")
    .SpanTag("sap.order.id", XPath("/Ack/OrderNo"))                    // the route span
    .SpanTag("sap.order.id", Header("orderNo"), SpanTarget.Inbound)    // the request's server span
    .Traced("post-to-erp")
        .SpanTag("erp.batch", Expr("${property.batch}"))               // the enclosing Traced span
        .To("http://erp/api/orders")
    .EndTraced();
```

| Target | Span | Nothing set when |
|---|---|---|
| `Enclosing` (default) | the nearest `Traced` scope, else the route span | the route has `.Tracing(false)` — never falls back to the transport span |
| `Inbound` | the server/consumer span of the transport that received the message; a route called through `direct:` uses its caller's | no transport span (in-process sources), or it has already ended (a wire tap running later) |

The host's own span (ASP.NET Core) is never written — it belongs to the host. Nothing is set, and the value is not
evaluated, when nobody listens or the span is not sampled; a `null` or empty value sets nothing; a value that fails
to evaluate is skipped and logged at Debug — telemetry does not change the outcome of a message.

The key is checked when the route is built: lowercase, dot-separated (`sap.order.id`), not in the namespaces of the
engine and the semantic conventions (`redb.`, `messaging.`, `http.`, `rpc.`, `db.`, `exception.`, `otel.`), and not
a secret's name (`*token*`, `*password*`...). The length of a value is the SDK's limit
(`OTEL_ATTRIBUTE_VALUE_LENGTH_LIMIT`).

> **The value is exported unfiltered.** Never put personal data or credentials in a span attribute. And do not put a
> business key in baggage instead: baggage travels to every next service, a span attribute stays in the trace.

---

## Logging

```csharp
// Simple log with template
.Log("Processing order: ${header.orderId}")

// Log with factory
.Log(e => $"Order {e.In.GetHeader<string>("orderId")} body size: {e.In.Body?.ToString()?.Length}")

// Structured log scope
.Log(LogLevel.Information)
    .Message("Order processed")
    .Header("orderId")
    .Header("status")
    .ShowRouteId()
.EndLog()
```

The log step writes exactly what the route author asks for, including a header or property that holds a secret. The
masking by value described under `[Sensitive]` applies to endpoint error and warning texts, not to this step.

---

## Fluent Transport Builders

Each transport ships a type-safe fluent builder. Builders implement `implicit operator string` so they can be passed straight to `From()` / `To()`.

### Built-in (no extra package)

```csharp
.To(Direct.Endpoint("my-service"))                              // direct:my-service
.To(Seda.Send("orders").ConcurrentConsumers(5).Size(1000))      // seda:orders?...
.From(TimerDsl.Every("poll").Period(5000).Delay(1000))          // timer:poll?period=5000&delay=1000
.From(TimerDsl.Once("init"))                                    // fire once
.To(LogDsl.Info("audit").ShowHeaders().ShowBody())              // log:audit?...
.To(MockDsl.Endpoint("result").ExpectedMessageCount(3))         // mock:result?...
```

A `seda:` queue belongs to its consumer's run. When the consumer stops (`context.Stop()`, a stop of its route), it
finishes the exchanges already queued and a send fails with `ChannelClosedException` until the consumer starts again,
which opens a new queue: a `Stop()` and `Start()` of the same context leaves every seda hop working. An exchange the
stop did not get to within its drain timeout is released with a warning in the log when the consumer starts again.

### Selected transport builders

```csharp
// Kafka
Kafka.Topic("orders")
    .Brokers("broker1:9092,broker2:9092")
    .GroupId("order-svc")
    .AutoOffsetReset("Earliest")
    .Sasl("PLAIN", Placeholder("{{kafka.user}}"), Placeholder("{{kafka.password}}"))
    .Acks("All")
    .Compression("zstd")

// RabbitMQ
Rabbit.Queue("orders")
    .Host("rabbit.local").Port(5672)
    .Exchange("orders-exchange", "topic")
    .RoutingKey("order.new")
    .Durable().PrefetchCount(10)
    .DeadLetterExchange("dlx")
    .QueueType("quorum")
Rabbit.Exchange("ui-notify", "fanout").Declare()    // no queue name: each consumer instance gets its own copy

// Redis
Redis.Subscribe("events")
Redis.XRead("orders-stream").ConsumerGroup("svc").ConsumerName("worker-1")
Redis.Set("cache-key").Connection("localhost:6379").Ttl(3600)
Redis.LPush("work-queue")

// SQL
Sql.Poll("SELECT * FROM orders WHERE status = 'new'")
    .DataSource("main").Delay(5000).OnSuccess("UPDATE orders SET status = 'done'")
Sql.Execute("INSERT INTO audit (msg) VALUES (@body)").DataSource("main").Transacted()
Sql.Procedure("usp_ProcessOrder").DataSource("main").CommandTimeout(30)

// HTTP / HTTPS
Http.Post("api.example.com/orders").BearerAuth().Timeout(5000).ContentType("application/json")
Http.Listen("/webhooks/stripe").Host("0.0.0.0").Port(8080).Cors().InOut()

// gRPC
GrpcDsl.Call("localhost:50051")
GrpcDsl.Listen("0.0.0.0:50051")

// SOAP / WSDL (WS-Security, MTOM, SOAP 1.1/1.2, ?wsdl publishing)
Soap.Call("https://gds/air.svc").ConnectionFactory("amadeus").Operation("GetFares")
Soap.Listen("/svc/orders").Host("0.0.0.0").Port(4090)
//   or serve it with a controller: .From(Soap.Listen("/svc/air")…).RedbSoapController<AirController>()

// File system
FileDsl.Read("/data/inbox").Include("*.csv").Recursive().ReadLock("Changed").Delete()
FileDsl.Write("/data/outbox").AutoCreate(true).TempPrefix(".tmp").FileExist("Override")

// SFTP
Sftp.Directory("/remote/inbox")
    .Host("sftp.example.com").Port(22)
    .Username("user").PrivateKey(Constant("/keys/id_rsa"))
    .Include("*.xml").Delete()

// MQTT 5.0
Mqtt.Subscribe("sensors/+/temperature").Broker("mqtt.local").Port(1883).Qos(1).CleanSession()
Mqtt.Publish("alerts/temperature").Broker("mqtt.local").Retain()

// AMQP 1.0
AmqpDsl.Address("orders").Host("amqp.local").Port(5672).User("admin").Password("admin")

// Email
Smtp.Send("smtp.gmail.com").Port(587).Username("user").Password("pass").Security("StartTls")
    .From("noreply@example.com").To("admin@example.com")
Imap.Read("imap.gmail.com").Port(993).Username("user").Password("pass").Security("Ssl")
    .Folder("INBOX").Unseen().Delete()

// TCP
TcpDsl.Listen("0.0.0.0:9000").TextLine().Delimiter("\n")
TcpDsl.Connect("server:9000").LengthPrefixed().Ssl()

// WebSocket
Ws.Listen("0.0.0.0:8080/ws")
Ws.Connect("ws.example.com:8080/stream")

// Quartz
Cron.Schedule("daily-report", "0 0 9 * * ?")
QTimer.Every("heartbeat").Period(5000)
```

Builders for AzureServiceBus, Elasticsearch, Firebase, FTP, IBM MQ, LDAP, S3, and SignalR follow the same pattern — see the per-package README for each one.

---

## Architecture

Routes are compiled in two phases. Define-phase records `RouteStep` instances; compile-phase turns them into a processor chain. This separation enables route introspection, validation, and visualization before execution.

```mermaid
flowchart TB
    subgraph Define["1. Define phase"]
        RB[RouteBuilder] --> Steps[RouteStep records]
    end
    subgraph Compile["2. Compile phase"]
        Steps --> Compiler[RouteCompiler]
        Compiler --> Pipeline[PipelineProcessor]
    end
    subgraph Run["3. Runtime"]
        Source[From: Consumer] --> Pipeline
        Pipeline --> Sink[To: Producer]
        Pipeline --> Telemetry[OpenTelemetry\nActivities + Meters]
    end
```

### Core engine — `redb.Route`

| Subsystem | Responsibility |
|-----------|----------------|
| `Definitions/` | `RouteStep` records, `RouteCompiler`, `PipelineProcessor` |
| `Processors/` | 30+ EIP processors: Filter, Choice, Splitter, Aggregator, WireTap, Multicast, RecipientList, DynamicRouter, Resequencer, ScatterGather, ClaimCheck, IdempotentConsumer, Saga, CircuitBreaker, Throttle, Loop, Delay, Debounce, Enrich, Timeout, TryCatch, OnException |
| `Expressions/` | `Body`, `Header`, `Property`, `Constant`, `Exchange` plus `JPath`, `XPath`, `StringExpression` (compiled via `System.Linq.Expressions`) |
| `Predicates/` | 17 predicate types: `isEqualTo`, `isGreaterThan`, `contains`, `regex`, `In`, `isBetween`, `isNull`, etc. |
| `Components/` | Built-in transports: Direct, SEDA, Timer, Mock, Log |
| `Telemetry/` | OpenTelemetry `ActivitySource` + `Meter` per route and per step |
| `ErrorHandling/` | Retry, `DeadLetterChannel`, `TryCatch`, `OnException` (scope and configure forms) |
| `Validation/` | JSON Schema, XSD, predicate validation |
| `Serialization/` | JSON, XML marshal / unmarshal |
| `Transactions/` | `TransactionScope` integration via `.Transacted()` |
| `Fluent/` | Type-safe endpoint builders for all transports |

### Component layers

```mermaid
flowchart TB
    subgraph Core["redb.Route — Core Engine"]
        Defs[Definitions]
        Procs["Processors\n30+ EIP"]
        Expr["Expressions\nCompiled IL"]
        Pred["Predicates\n17 types"]
        Built["Built-in components\nDirect · SEDA · Timer · Mock · Log"]
        Tele[OpenTelemetry]
        Err[Error Handling]
        Val[Validation]
        Ser[Serialization]
        Tx[TransactionScope]
    end

    subgraph Transports["redb.Route.* — 30 transports"]
        Msg["Messaging\nKafka · RabbitMQ · Redis · AzureSB · IbmMq · Amqp"]
        Data["Data stores\nSql · Elasticsearch · Firebase · S3 · Ldap"]
        Net["Network\nHttp · Grpc · WebSocket · SignalR · Tcp"]
        Files["Files\nFile · Ftp · Sftp"]
        Proto["Protocols / Schedule\nMail · MqttNet · Quartz · As2 · As4"]
        AI["AI / Process\nLlm · Mcp · Exec"]
        Sup["Support\nControllers · GenericFile · Validation.Adapters"]
    end

    Core --> Transports
```

### Transports — underlying clients and capabilities

| Transport | Underlying client | Notes |
|-----------|-------------------|-------|
| `Kafka` | `Confluent.Kafka` | Topics, consumer groups, transactions, SASL, compression |
| `RabbitMQ` | `RabbitMQ.Client` 7.x | Queues, exchanges, DLX, quorum queues, prefetch |
| `Redis` | `StackExchange.Redis` | Pub/Sub, Streams, KV, Lists, Sorted Sets, Geo |
| `AzureServiceBus` | `Azure.Messaging.ServiceBus` | Queues, topics, sessions, scheduled |
| `IbmMq` | `IBMMQDotnetClient` | Queues, topics, transactions, RPC, SSL |
| `Amqp` | `AMQPNetLite` | AMQP 1.0 — Artemis, Azure SB, Amazon MQ; RPC via `ReplyTo`/`CorrelationId` (InOut auto-detected) |
| `Sql` | ADO.NET | Polling, batch execute, stored procedures, transactions |
| `Elasticsearch` | `Elastic.Clients.Elasticsearch` 8.x | Search, CRUD, 9 operations |
| `Firebase` | Firebase Admin SDK | Firestore, Cloud Storage, FCM |
| `S3` | `AWSSDK.S3` | AWS S3 + MinIO, multipart, SSE |
| `Ldap` | `Novell.Directory.Ldap` | Search, CRUD, auth |
| `Http` | `HttpClient` + Kestrel | REST client, webhooks, CORS, InOut |
| `Grpc` | `Grpc.Net` | Client + Kestrel server, binary messages |
| `Soap` | `System.Xml` + Kestrel | SOAP 1.1/1.2, WS-Security, MTOM, `?wsdl` |
| `WebSocket` | `ClientWebSocket` + Kestrel | Text/binary, reconnect |
| `SignalR` | `Microsoft.AspNetCore.SignalR` | Hub consumer + producer/broadcast, each hub path isolated on a shared listener |
| `SignalR.StackExchangeRedis` | `Microsoft.AspNetCore.SignalR.StackExchangeRedis` | Redis backplane for the hubs, channels keyed on the hub path |
| `Tcp` | `System.Net.Sockets` | Text-line, length-prefixed, TLS |
| `File` | File system | Polling, atomic writes, glob, locking |
| `Ftp` | `FluentFTP` | FTP/FTPS, passive/active |
| `Sftp` | `SSH.NET` | Remote files, key auth, proxy |
| `Mail` | `MailKit` | SMTP, IMAP, POP3, IDLE push |
| `MqttNet` | `MQTTnet` | MQTT 5.0, shared subscriptions, QoS |
| `Quartz` | `Quartz.NET` | Cron schedules, interval timers, persistent jobs |
| `Exec` | `System.Diagnostics.Process` | Local-process execution; allowlist, working-directory pin, timeout, output caps |
| `Llm` | `HttpClient` (OpenAI-compat + Anthropic Messages) | LLM connector with universal OpenAI-compat provider (14 vendors) and native Anthropic provider; tool-loop agent engine; **token-by-token streaming** (`?stream=true` → `IAsyncEnumerable<string>` surfaced as SSE over `redb.Route.Http` with an `event: done` summary trailer / one `Text` frame per token over `redb.Route.WebSocket`) |
| `Mcp` | JSON-RPC 2.0 over stdio / HTTP+SSE | Model Context Protocol client. Spawns external MCP servers, runs `initialize` + `tools/list`, projects every remote tool into `IToolDescriptorRegistry` as `McpToolDescriptor`. Producer-only (`mcp://server/tool`). Cancellation forwarded as `notifications/cancelled`. |

### Saga rollback flow

```mermaid
sequenceDiagram
    participant R as Route
    participant S1 as Step 1: Reserve
    participant S2 as Step 2: Charge
    participant S3 as Step 3: Ship
    R->>S1: action()
    S1-->>R: ok
    R->>S2: action()
    S2-->>R: ok
    R->>S3: action()
    S3--xR: throw
    Note over R: rollback in reverse
    R->>S2: compensate()
    R->>S1: compensate()
```

---

## DSL Reference

Quick reference for `IRouteDefinition` methods. All of them return `IRouteDefinition` for chaining unless noted otherwise.

**Transform / Enrich**: `SetBody` (×4: static, lambda, `IExpression`, `StringExpression`), `Transform` (×3: lambda, `IExpression`, string), `SetHeader` (×4), `SetProperty` (×4), `RemoveHeader`, `RemoveProperty`, `RemoveBody`, `Marshal`, `Unmarshal`

**Filtering**: `Filter` (×3: lambda, `IPredicate`, string expression)

**Processing**: `Process` (×4: async, async + `CancellationToken`, sync, `IProcessor`)

**Content-Based Routing**: `Choice()`, `When` (×3: lambda, `IPredicate`, string), `Otherwise()`, `EndChoice()`

**Multicast / WireTap**: `Multicast` (simple + full params), `WireTap`, `RecipientList`, `DynamicRouter`

**Split / Aggregate**: `Split` (lambda or `IExpression`, scope or sub-route), `EndSplit()`, `Aggregate`

**Loop / Delay**: `Loop` (count or predicate, scope or sub-route), `Delay` (`TimeSpan` or lambda), `DelayExpression`

**Error Handling**: `DoTry()`, `DoCatch<T>()`, `DoFinally()`, `OnException<T>()`, `EndOnException()`, `Retry`, `DeadLetterChannel`, `ThrowException` (×5)

**Redelivery Config**: `MaximumRedeliveries`, `RedeliveryDelay`, `BackOffMultiplier`, `UseExponentialBackOff`, `Handled`, `ExceptionHandled`

**Logging**: `Log` (template / lambda / scope), `EndLog()`

**Validation**: `Validate`, `ValidateJsonSchema` (×2), `ValidateXsd` (×3), `ValidateXsdFile`, `ValidateFluent`, `ValidateAnnotations`

**Lifecycle**: `Transacted`, `RollbackAll`, `Respond`, `SetPattern`, `Stop`

**Telemetry**: `Traced` (scope or inline), `EndTraced()`, `Metered` (scope or inline), `EndMetered()`

**Advanced EIP**: `Saga`, `IdempotentConsumer`, `Throttle`, `CircuitBreaker`, `Resequence`, `Enrich`, `PollEnrich`

**Scope**: `End()` — universal scope closer

---

## XML Route Tools

Routes can also be written as XML: [redb.Route.Xml](redb.Route.Xml/README.md) loads `*.route.xml`
documents into the same route definitions the C# DSL produces. [XmlDemo](demo/XmlDemo/README.md) is a
worked example. Two developer tools ship with it; neither is needed on a server.

**`redb-route-xml`**, a .NET tool (package `redb.Route.Xml.CodeGen`, runs on .NET 10 and later):

```bash
dotnet tool install -g redb.Route.Xml.CodeGen

redb-route-xml xsd bin/Debug/net10.0 --out schema                  # the schema editors validate against
redb-route-xml csharp routes/main.route.xml --namespace My.Routes  # the fluent C# the XML parses into
redb-route-xml mermaid routes/main.route.xml --bin bin/Debug/net10.0  # a flowchart of the routes
redb-route-xml new MyRoutes                                        # scaffold a route project
redb-route-xml check .                                             # validate a route project
redb-route-xml pack . --version 1.0.0                              # package it for a worker
```

`--bin` gives `mermaid` the project's build output: a route that names its own types (`<unmarshal
target=>`) or package elements (`<redbSave>`, `<cache>`) needs it, a plain one does not. Schemas and other
`file=` references resolve in `csharp`, `mermaid` and `check` alike: under the project's `resources/` first
(`file="order.xsd"`), then from the project root (`file="resources/order.xsd"`), as they do in the package.

Keep the tool on the same version as the runtime. Whenever it reads a bin directory (`xsd`, `elements`,
`catalog`, `check`, `pack`, `mermaid --bin`) it compares its own `redb.Route.Xml` with the one there and refuses to run on
a mismatch: a tool of another version would read their types as nothing at all.
Upgrade it together with the packages: `dotnet tool update -g redb.Route.Xml.CodeGen --version <version>`.

**VS Code extension**: completion, validation and enum hints from the XSD, a route tree in the Explorer
and a graph editor over the XML text. Source and details: [vscode-redb-route](vscode-redb-route/README.md).
The packaged `.vsix` is attached to the [GitHub release](https://github.com/redbase-app/redb-route/releases)
of every version; install it with `Extensions: Install from VSIX...`.

---

## URI Scheme Reference

| Scheme | Package | Entry point |
|--------|---------|-------------|
| `direct:` | redb.Route | `Direct.Endpoint("name")` |
| `seda:` | redb.Route | `Seda.Consume("name")` / `Seda.Send("name")` |
| `timer:` | redb.Route | `TimerDsl.Every("name")` / `TimerDsl.Once("name")` |
| `log:` | redb.Route | `LogDsl.Info("name")`; `level=` takes Trace, Debug, Information, Warning, Error, Critical, None or Camel's TRACE, DEBUG, INFO, WARN, ERROR, OFF, any case |
| `mock:` | redb.Route | `MockDsl.Endpoint("name")` |
| `direct-vm:` / `vm:` | redb.Route | `direct-vm://name` (synchronous) / `vm://name` (queued): between contexts of one process |
| `bean:` | redb.Route | `.Bean<TService>(...)` / `bean:#name?method=...` |
| `controlbus:` | redb.Route | `controlbus:route?routeId=...&action=restart` |
| `validator:` | redb.Route | `validator:order.xsd` |
| `xslt:` | redb.Route | `xslt:transform.xsl` |
| `kafka:` | redb.Route.Kafka | `Kafka.Topic("name")` |
| `rabbitmq:` | redb.Route.RabbitMQ | `Rabbit.Queue("name")` |
| `redis:` | redb.Route.Redis | `Redis.Subscribe("ch")` / `Redis.Set("key")` / … |
| `sql:` | redb.Route.Sql | `Sql.Poll("query")` / `Sql.Execute("stmt")` / `Sql.Procedure("sp")` |
| `http:` / `https:` | redb.Route.Http | `Http.Get("path")` / `Http.Listen("path")` / … |
| `as2:` / `as2s:` | redb.Route.As2 | `As2.Receive("path")` / `As2.Send("url")` / `As2.ReceiveMdn("path")` |
| `as4:` / `as4s:` | redb.Route.As4 | `As4.Receive(...)` / `As4.Send(...)` |
| `grpc:` | redb.Route.Grpc | `GrpcDsl.Call("host:port")` / `GrpcDsl.Listen("host:port")` |
| `soap:` / `soaps:` | redb.Route.Soap | `Soap.Call("url")` / `Soap.Listen("path")` |
| `file:` | redb.Route.File | `FileDsl.Read("dir")` / `FileDsl.Write("dir")` |
| `sftp:` | redb.Route.Sftp | `Sftp.Directory("path")` |
| `mqtt:` | redb.Route.MqttNet | `Mqtt.Subscribe("topic")` / `Mqtt.Publish("topic")` |
| `amqp:` | redb.Route.Amqp | `AmqpDsl.Address("name")` |
| `imap:` / `pop3:` / `smtp:` | redb.Route.Mail | `Smtp.Send("host")` / `Imap.Read("host")` / `Pop3.Read("host")` |
| `tcp:` | redb.Route.Tcp | `TcpDsl.Listen("host:port")` / `TcpDsl.Connect("host:port")` |
| `ws:` / `wss:` | redb.Route.WebSocket | `Ws.Listen("host:port/path")` / `Ws.Connect("host:port/path")` |
| `cron:` / `qtimer:` | redb.Route.Quartz | `Cron.Schedule("name", "expr")` / `QTimer.Every("name")` |
| `exec:` | redb.Route.Exec | `ExecDsl.Run()` (producer) / `ExecDsl.Run(...).Schedule("5m")` (scheduled consumer) |
| `llm:` | redb.Route.Llm | `Llm.Factory("haiku")` / `Llm.Factory("openai")` / `Llm.Factory("groq")` / … |
| `embed:` / `knowledge:` / `stt:` | redb.Route.Llm | `embed://factory` (text to vectors) / `knowledge:` (retrieval) / `stt://factory` (speech to text) |
| `mcp:` | redb.Route.Llm.Mcp | `mcp://serverName/toolName` — auto-registered from MCP `tools/list` |
| `asb:` | redb.Route.AzureServiceBus | `Asb.Queue("name")` / `Asb.Topic("name", "sub")` |
| `elasticsearch:` / `es:` | redb.Route.Elasticsearch | `Es.Index("name")` |
| `fstore:` / `fbstorage:` / `fcm:` | redb.Route.Firebase | `Firestore.Collection("name")` / `FirebaseStorage.Bucket("b")` / `Fcm.Token("t")` |
| `ftp:` | redb.Route.Ftp | `Ftp.Directory("/path")`, FTPS with `.UseFtps()` |
| `wmq:` | redb.Route.IbmMq | `Wmq.Queue("name")` / `Wmq.Topic("name")` |
| `ldap:` | redb.Route.Ldap | `LdapDsl.Search("baseDn")`, LDAPS with `.Ssl()` |
| `s3:` | redb.Route.S3 | `S3.Bucket("name")` |
| `sqs:` / `sns:` | redb.Route.Sqs | `Sqs.Queue("name")` / `Sns.Topic("name")` |
| `telegram:` | redb.Route.Telegram | `Tg.Receive(token)` / `Tg.Send(token)` |
| `signalr:` | redb.Route.SignalR | `SignalR.Hub("/hub")` |
| `cache:` | redb.Route.Cache | `.Cache("key", ttl) … .EndCache()` (scope) / `To("cache:region?action=get&key=…")` |

> **Note.** There is no `quartz:` URI scheme by design. Quartz scheduling integrates via the
> Worker host (`ConfigureQuartz`) and triggers routes through `cron:` (Cron expressions) or
> `qtimer:` (interval timers). A `quartz:` URI would conflate scheduling configuration with
> route addressing.

---

## Transport Capability Matrix

What each transport can do as a source (`From`) and as a sink (`To`), and which advanced features it supports.

| Transport | Consumer (`From`) | Producer (`To`) | Request-Response (InOut) | Transactions | Streaming | Notes |
|-----------|:--:|:--:|:--:|:--:|:--:|-------|
| Direct | Yes | Yes | Yes | — | — | In-process synchronous |
| SEDA | Yes | Yes | — | — | Yes | In-memory bounded queue, multi-consumer |
| Timer | Yes | — | — | — | — | Periodic / once-off trigger |
| Mock | Yes | Yes | — | — | — | Test-only, records messages |
| Log | — | Yes | — | — | — | Sink for logging |
| Direct-VM | Yes | Yes | Yes | — | — | In-process synchronous, between contexts of one process |
| VM | Yes | Yes | — | — | Yes | In-memory queue, between contexts of one process |
| Bean | — | Yes | — | — | — | Calls a method of a registry bean or a DI service |
| ControlBus | Yes (`notify`) | Yes | — | — | — | Start / stop / restart routes; `notify` publishes route lifecycle events |
| Validator | — | Yes | — | — | — | XSD validation of the body |
| Xslt | — | Yes | — | — | — | XSLT transformation of the body |
| Cache | — | Yes | — | — | — | `get` / `put` / `remove` / `clear` over `IMemoryCache` / `IDistributedCache` |
| Kafka | Yes | Yes | — | Yes | Yes | EOS: transactional producer, `Acks=All`, `IsolationLevel=ReadCommitted`, manual commits |
| RabbitMQ | Yes | Yes | Yes | Yes | — | Publisher confirms (`MaxOutstandingConfirms`), `Mandatory` flag, transacted channels, automatic recovery, RPC |
| Redis | Yes | Yes | — | — | Yes | Pub/Sub + Streams + KV ops |
| AzureServiceBus | Yes | Yes | Yes | Yes | — | Sessions, scheduled, RPC |
| IbmMq | Yes | Yes | Yes | Yes | — | Queues + topics + RPC |
| Amqp | Yes | Yes | Yes | — | — | AMQP 1.0; RPC via `ReplyTo`/`CorrelationId`, `ExchangePattern.InOut` auto-detected. Connects to Amazon MQ (ActiveMQ/RabbitMQ flavour), Azure Service Bus, Apache Artemis |
| Sql | Yes (poll) | Yes | — | Yes | — | Polling source, batch sink, stored procs |
| Elasticsearch | — | Yes | — | — | — | Index, search, CRUD |
| Firebase | Yes (Firestore) | Yes | — | — | Yes | Firestore, Cloud Storage, FCM |
| S3 | Yes (poll) | Yes | — | — | Yes | Multipart upload/download |
| SQS | Yes (poll) | Yes | — | Yes | — | Amazon SQS — long-poll, `ConcurrentConsumers(N)`, FIFO, visibility timeout + heartbeat, transacted ack |
| SNS | — | Yes | — | — | — | Amazon SNS — topic publish, FIFO, SNS→SQS fan-out |
| Telegram | Yes (long-poll) | Yes | — | — | — | Bot API — send/document/photo/edit/delete/answer, 429 `retry_after`, inline/reply keyboards, webhook unpack; at-most-once |
| Ldap | — | Yes | — | — | — | Search and CRUD |
| As2 | Yes (Listen) | Yes | — | — | — | AS2 (RFC 4130): signed and encrypted S/MIME, MDN receipts sync / async; shares the Kestrel host with `Http` |
| As4 | Yes (Listen) | Yes | — | — | — | AS4 (ebMS 3.0, eDelivery profile): signed, compressed and encrypted SOAP 1.2, non-repudiation receipt in the HTTP response; shares the Kestrel host with `Http` |
| Http | Yes (Listen) | Yes | Yes | — | Yes | Kestrel server + HttpClient |
| Grpc | Yes (Listen) | Yes | Yes | — | Yes | Unary + streaming |
| Soap | Yes (Listen) | Yes | Yes | — | — | SOAP 1.1/1.2, WS-Security (UsernameToken, XML-Signature, XML-Encryption), MTOM, `?wsdl`; shares the Kestrel host with `Http` |
| WebSocket | Yes | Yes | — | — | Yes | Text/binary frames |
| SignalR | Yes (Hub) | Yes | — | — | Yes | Hub server + client broadcast |
| Tcp | Yes | Yes | — | — | Yes | Text-line and length-prefixed |
| File | Yes (poll) | Yes | — | — | — | Atomic writes, file locking |
| Ftp | Yes (poll) | Yes | — | — | — | FTP/FTPS |
| Sftp | Yes (poll) | Yes | — | — | — | SSH key auth, proxy |
| Mail | Yes (IMAP/POP3) | Yes (SMTP) | — | — | — | IDLE push for IMAP |
| MqttNet | Yes | Yes | — | — | Yes | MQTT 5.0, shared subscriptions |
| Quartz | Yes | — | — | — | — | Cron / interval triggers |
| Exec | Yes (scheduled) | Yes | Yes | — | — | Local processes; `AllowedCommands` allowlist, `WorkingDirectory` pin, `TimeoutMs`, byte caps; primary use as `.AsLlmTool("shell")` |
| Llm | — | Yes | Yes | — | Yes | LLM connector — universal OpenAI-compat (14 vendors) + native Anthropic Messages API; tool-loop agent engine; persistent conversation/approval/budget/idempotency stores via `AddRedbLlmStorage()` |
| Mcp | — | Yes | — | — | — | MCP-client connector — spawns external MCP servers (stdio + HTTP/SSE), auto-discovers tools via `tools/list` and registers them as `ILlmToolDescriptor`. Cancellation forwarded as `notifications/cancelled`; auto-restart on transport failure |

Legend: Yes supported · — not applicable.

For transports that support transactions, combine with `.Transacted()` to wrap pipeline steps in a `TransactionScope`. For InOut transports, use `From(...InOut()).Process(...).Respond()` to return a response to the caller.

---

## Packages

| Package | NuGet | Description |
|---------|-------|-------------|
| `redb.Route` | [![NuGet](https://img.shields.io/nuget/v/redb.Route?label=)](https://www.nuget.org/packages/redb.Route) | Core engine: DSL, processors, expressions, telemetry |
| `redb.Route.Kafka` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Kafka?label=)](https://www.nuget.org/packages/redb.Route.Kafka) | Apache Kafka (Confluent) |
| `redb.Route.RabbitMQ` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.RabbitMQ?label=)](https://www.nuget.org/packages/redb.Route.RabbitMQ) | RabbitMQ (official client 7.x) |
| `redb.Route.Redis` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Redis?label=)](https://www.nuget.org/packages/redb.Route.Redis) | Redis (StackExchange) — Pub/Sub, Streams, KV, Lists |
| `redb.Route.Sql` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Sql?label=)](https://www.nuget.org/packages/redb.Route.Sql) | SQL databases (ADO.NET) — Poll, Execute, Procedures |
| `redb.Route.Http` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Http?label=)](https://www.nuget.org/packages/redb.Route.Http) | HTTP/HTTPS — client and Kestrel server |
| `redb.Route.Http.Hosting` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Http.Hosting?label=)](https://www.nuget.org/packages/redb.Route.Http.Hosting) | Shared Kestrel host (`SharedHttpServerManager`) reused by HTTP-based transports |
| `redb.Route.As2` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.As2?label=)](https://www.nuget.org/packages/redb.Route.As2) | AS2 (RFC 4130) B2B/EDI — signed/encrypted S/MIME + MDN (sync/async/signed), interop-validated vs OpenAS2 |
| `redb.Route.As4` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.As4?label=)](https://www.nuget.org/packages/redb.Route.As4) | AS4 (OASIS ebMS 3.0, eDelivery AS4 profile) B2B — signed, compressed and encrypted SOAP 1.2 with attachments, non-repudiation receipts |
| `redb.Route.Grpc` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Grpc?label=)](https://www.nuget.org/packages/redb.Route.Grpc) | gRPC — client and Kestrel server |
| `redb.Route.Soap` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Soap?label=)](https://www.nuget.org/packages/redb.Route.Soap) | SOAP 1.1/1.2 — WS-Security, MTOM attachments, WSDL-first services |
| `redb.Route.File` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.File?label=)](https://www.nuget.org/packages/redb.Route.File) | File system — polling, atomic writes, locking |
| `redb.Route.Sftp` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Sftp?label=)](https://www.nuget.org/packages/redb.Route.Sftp) | SFTP (SSH.NET) |
| `redb.Route.MqttNet` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.MqttNet?label=)](https://www.nuget.org/packages/redb.Route.MqttNet) | MQTT 5.0 (MQTTnet) |
| `redb.Route.Amqp` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Amqp?label=)](https://www.nuget.org/packages/redb.Route.Amqp) | AMQP 1.0 (Artemis, Azure SB, Amazon MQ) |
| `redb.Route.Mail` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Mail?label=)](https://www.nuget.org/packages/redb.Route.Mail) | Email — SMTP, IMAP, POP3 (MailKit) |
| `redb.Route.Tcp` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Tcp?label=)](https://www.nuget.org/packages/redb.Route.Tcp) | Raw TCP — text-line, length-prefixed, TLS |
| `redb.Route.WebSocket` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.WebSocket?label=)](https://www.nuget.org/packages/redb.Route.WebSocket) | WebSocket — client and Kestrel server |
| `redb.Route.Quartz` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Quartz?label=)](https://www.nuget.org/packages/redb.Route.Quartz) | Quartz.NET scheduling (Cron + Timer) |
| `redb.Route.Core` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Core?label=)](https://www.nuget.org/packages/redb.Route.Core) | Bridge to [redb](https://github.com/redbase-app/redb) typed object storage — `IRedbService` access, idempotent repository |
| `redb.Route.AzureServiceBus` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.AzureServiceBus?label=)](https://www.nuget.org/packages/redb.Route.AzureServiceBus) | Azure Service Bus — queues, topics, sessions |
| `redb.Route.Elasticsearch` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Elasticsearch?label=)](https://www.nuget.org/packages/redb.Route.Elasticsearch) | Elasticsearch 8.x — search, CRUD, 9 operations |
| `redb.Route.Firebase` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Firebase?label=)](https://www.nuget.org/packages/redb.Route.Firebase) | Firebase — Firestore, Cloud Storage, FCM |
| `redb.Route.Ftp` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Ftp?label=)](https://www.nuget.org/packages/redb.Route.Ftp) | FTP/FTPS (FluentFTP) |
| `redb.Route.GenericFile` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.GenericFile?label=)](https://www.nuget.org/packages/redb.Route.GenericFile) | Base library for File, FTP, SFTP transports |
| `redb.Route.IbmMq` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.IbmMq?label=)](https://www.nuget.org/packages/redb.Route.IbmMq) | IBM MQ — queues, topics, transactions, RPC |
| `redb.Route.Ldap` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Ldap?label=)](https://www.nuget.org/packages/redb.Route.Ldap) | LDAP / Active Directory — search, CRUD, auth |
| `redb.Route.S3` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.S3?label=)](https://www.nuget.org/packages/redb.Route.S3) | AWS S3 / MinIO — upload, download, multipart |
| `redb.Route.Sqs` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Sqs?label=)](https://www.nuget.org/packages/redb.Route.Sqs) | Amazon SQS + SNS — queue consume/produce, FIFO, SNS publish + SNS→SQS |
| `redb.Route.Telegram` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Telegram?label=)](https://www.nuget.org/packages/redb.Route.Telegram) | Telegram Bot API — long-poll consumer + send/document/photo/edit/delete/answer producer, 429 handling, inline/reply keyboards, webhook unpack |
| `redb.Route.SignalR` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.SignalR?label=)](https://www.nuget.org/packages/redb.Route.SignalR) | SignalR — Hub server and client/broadcast producer |
| `redb.Route.SignalR.StackExchangeRedis` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.SignalR.StackExchangeRedis?label=)](https://www.nuget.org/packages/redb.Route.SignalR.StackExchangeRedis) | Redis backplane for the SignalR transport — scales hubs out across replicas |
| `redb.Route.Llm` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Llm?label=)](https://www.nuget.org/packages/redb.Route.Llm) | LLM connector — `llm:` URI, fluent DSL, agent loop, universal OpenAI-compatible provider (14 APIs), native Anthropic Messages API provider, `AddRedbLlmStorage()` (5 stores / 9 schemas) |
| `redb.Route.Llm.Abstractions` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Llm.Abstractions?label=)](https://www.nuget.org/packages/redb.Route.Llm.Abstractions) | LLM tool-capability contracts — `ILlmToolDescriptor`, `LlmToolCapability`, `RouteToolBridge`, `[ExposeAsLlmTool]`, `.AsLlmTool()` DSL aspect |
| `redb.Route.Llm.Tools` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Llm.Tools?label=)](https://www.nuget.org/packages/redb.Route.Llm.Tools) | Utility LLM tools — HttpFetch, JsonPath, XPath, MathEval, RegexExtract, Tavily web search |
| `redb.Route.Llm.Mcp` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Llm.Mcp?label=)](https://www.nuget.org/packages/redb.Route.Llm.Mcp) | MCP-client connector — `mcp:` URI, stdio + HTTP/SSE transports, auto-discovery via `tools/list`, cancellation forwarded as `notifications/cancelled`, auto-restart on transport failure |
| `redb.Route.Exec` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Exec?label=)](https://www.nuget.org/packages/redb.Route.Exec) | Local-process execution — `exec://run` producer + scheduled consumer, allowlist, working-directory pin, timeout, output caps |
| `redb.Route.Controllers` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Controllers?label=)](https://www.nuget.org/packages/redb.Route.Controllers) | Controller dispatch — attribute routing, parameter binding, action filters, InOut |
| `redb.Route.Validation.Adapters` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Validation.Adapters?label=)](https://www.nuget.org/packages/redb.Route.Validation.Adapters) | Validation adapters — FluentValidation + DataAnnotations |
| `redb.Route.Cache` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Cache?label=)](https://www.nuget.org/packages/redb.Route.Cache) | Caching as an EIP — a `.Cache(key, ttl)` scope and the `cache:` component over `IMemoryCache` / `IDistributedCache` |
| `redb.Route.JsonTransform` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.JsonTransform?label=)](https://www.nuget.org/packages/redb.Route.JsonTransform) | Declarative JSON-to-JSON transformation (JSONata) |
| `redb.Route.Templates` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Templates?label=)](https://www.nuget.org/packages/redb.Route.Templates) | Payload templates (Scriban) — the PayloadFactory analog |
| `redb.Route.Xml` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Xml?label=)](https://www.nuget.org/packages/redb.Route.Xml) | Declarative XML routes — `.route.xml` files load into the same fluent DSL |
| `redb.Route.XPath2` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.XPath2?label=)](https://www.nuget.org/packages/redb.Route.XPath2) | XPath 2.0 expressions (regex, sequences, dates, `for`/`some`/`every`) on XPath2.Net |
| `redb.Route.DataFormats.Avro` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.DataFormats.Avro?label=)](https://www.nuget.org/packages/redb.Route.DataFormats.Avro) | Apache Avro data format (Chr.Avro) — binary marshal/unmarshal |
| `redb.Route.DataFormats.Csv` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.DataFormats.Csv?label=)](https://www.nuget.org/packages/redb.Route.DataFormats.Csv) | CSV data format (CsvHelper) — POCO collections, dictionaries, raw rows |
| `redb.Route.DataFormats.Mime` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.DataFormats.Mime?label=)](https://www.nuget.org/packages/redb.Route.DataFormats.Mime) | MIME multipart data format (MimeKit): form fields and files as attachments, `multipart/mixed` the Camel way |
| `redb.Route.DataFormats.Protobuf` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.DataFormats.Protobuf?label=)](https://www.nuget.org/packages/redb.Route.DataFormats.Protobuf) | Protocol Buffers data format (Google.Protobuf), optional Confluent Schema Registry |
| `redb.Route.DataFormats.Yaml` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.DataFormats.Yaml?label=)](https://www.nuget.org/packages/redb.Route.DataFormats.Yaml) | YAML data format (YamlDotNet) — POCOs and dynamic documents |
| `redb.Route.DataFormats.XmlJson` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.DataFormats.XmlJson?label=)](https://www.nuget.org/packages/redb.Route.DataFormats.XmlJson) | XML to JSON and back without a class (Json.NET notation); arrays from the XSD or `arrays=` paths |
| `redb.Route.TestKit` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.TestKit?label=)](https://www.nuget.org/packages/redb.Route.TestKit) | Test kit — AdviceWith, mock expectations, NotifyBuilder |
| `redb.Route.Xml.CodeGen` | [![NuGet](https://img.shields.io/nuget/v/redb.Route.Xml.CodeGen?label=)](https://www.nuget.org/packages/redb.Route.Xml.CodeGen) | `redb-route-xml` .NET tool — fluent C#, Mermaid diagrams and the XSD from `.route.xml`; not part of the runtime |

52 packages total: core engine + 30 transports (incl. `llm:`, `mcp:` and `as4:`) + the SignalR Redis backplane + 19 support libraries (Core, Controllers, GenericFile, Http.Hosting, Validation.Adapters, Llm.Abstractions, Llm.Tools, Cache, JsonTransform, Templates, Xml, XPath2, the six DataFormats, TestKit), plus the `redb-route-xml` .NET tool.

---

## Running Routes in Production — redb.Tsak

Writing routes is one thing; running them in production is another. **[redb.Tsak](https://github.com/redbase-app/redb-tsak)** is the runtime container for redb.Route — a .NET equivalent of [Apache Karaf](https://karaf.apache.org/) / [Camel K](https://camel.apache.org/camel-k/). It hosts route contexts, manages their lifecycle, distributes them across a cluster, schedules jobs, captures metrics and logs, and exposes the lot through a REST API, a CLI and a Blazor dashboard.

```mermaid
flowchart TB
    subgraph Tsak["redb.Tsak runtime"]
        Worker[Worker / IHostedService]
        Modules[(ModuleAssemblyLoadContext\nhot-reload)]
        Ctx[Context Manager\nstart / stop / restart]
        Cluster[Cluster Coordinator\nleader election + rebalance]
        Quartz[Quartz Scheduler\nAdoJobStore]
        Metrics[Metrics + Watchdog\nring-buffer logs]
        Sec[API Key Auth\nroles + audit]
    end

    subgraph Surfaces["Operator surfaces"]
        REST[REST API\n17 controllers / 75 endpoints]
        CLI[tsak CLI\n13 top-level / 58 commands]
        UI[Blazor Dashboard\n11 pages]
    end

    subgraph Storage["Persistent state"]
        Redb[(redb\nPostgres / MSSql)]
    end

    Modules --> Worker
    Worker --> Ctx
    Worker --> Cluster
    Worker --> Quartz
    Worker --> Metrics
    Worker --> Sec
    Tsak --> Surfaces
    Cluster --> Redb
    Sec --> Redb
    Quartz --> Redb
```

### Project layout

| Project | Purpose |
|---------|---------|
| `redb.Tsak.Core` | Controllers, services, security, hot-reload, monitoring |
| `redb.Tsak.Worker` | Host (`IHostedService`), DI, Serilog, Quartz schema init |
| `redb.Tsak.Core.Pro` | Cluster (leader election, node registry, assignment, cordon), cluster health and metrics |
| `redb.Tsak.Contracts` | Wire DTOs (System.Text.Json), shared by Core / Client / Web / CLI |
| `redb.Tsak.Client` | Typed HTTP client for the REST API |
| `redb.Tsak.CLI` | `tsak` command — System.CommandLine, profiles, watch mode |
| `redb.Tsak.Web` | Blazor Server dashboard |
| `redb.Tsak.Web.Pro` | PRO web (extended auth) |

### Module loading & hot-reload

Tsak distinguishes **two** load locations and they are not interchangeable:

| Path | Default | ALC | Loaded when | Purpose |
|------|---------|-----|-------------|---------|
| `Libs/shared/` | `HotReloadOptions.SharedPath` | **Default** ALC | Boot, before module discovery | Connectors, common DTOs, contracts, native deps — anything that must have **a single type identity** across all modules |
| `Libs/modules/` | `Tsak:Modules:AssemblyPaths` | **Isolated** `ModuleAssemblyLoadContext` per package (`pkg:{Name}`) | Boot + on `.tpkg` change | Application route modules, isolated so versions cannot collide |

- **Versioning** — `ModuleVersion` format `yyyy.MM.dd.HHmm`; `KeepVersions` previous builds retained for rollback.
- **Hot-reload** — `HotReloadService` watches the directories; new DLL → load into fresh ALC → graceful swap → rollback on failure.
- **Collectible ALCs** — opt-in (`Collectible=true`); with it on, GC reclaims old versions once nothing outside the module refers to them, and Tsak logs and counts a version that stays.
- **Services of a collectible module's beans** — a bean or component built by redb.Route (`bean:`, `<bean>`, `<component>`) gets its constructor services from the host's container, except a service closed over one of the module's own types: the host's container would keep that type, and the module with it, for as long as the process lives. For such a type redb.Route builds what the host would answer itself: `ILogger<T>` from the host's `ILoggerFactory`, `IOptions<T>`, `IOptionsSnapshot<T>`, `IOptionsMonitor<T>`, `IOptionsFactory<T>` and `IOptionsMonitorCache<T>` over the type's default instance (nothing in the host configures a module's type), and an empty `IEnumerable<T>`. Any other service over a module's type is absent. Module code that asks the host's container itself (`context.GetServiceProvider()`) for a service over its own type pins the module: take `ILoggerFactory` and call `CreateLogger<T>()` instead.
- **`.tpkg` packages** — ZIP archive with `manifest.json` (`Name`, `Version`, `EntryPoints[]`, `Dependencies[]`), module DLLs, and per-module `{ModuleName}.config.json`. Atomic deploy / undeploy.
- **`SharedAssemblyLoader`** — scans `Libs/shared/`, loads via `AssemblyLoadContext.Default.LoadFromStream`, registers per-assembly **native library resolvers** (probes native subdirs), tracks file timestamps for change detection, tolerates `FileLoadException` (version conflict logged, not fatal).
- **`LoadedAssemblyTracker`** — central registry preventing **type identity split-brain**: same assembly name → single `Assembly` instance across all ALCs. Registers a one-time `Default.Resolving` handler. `LoadOrReuse(name, bytes)` uses `Lazy<T>` for thread-safe one-load-per-name; `Replace` enables hot-reload force-replace (old stays in memory — Default ALC is immutable). When a `.tpkg` is opened, entry points go into the isolated ALC, but companion DLLs go to Default via the Tracker so types match across modules.
- No custom `AssemblyDependencyResolver` / `.deps.json` parsing — relies on `Default.Resolving` + standard runtime probing.

#### Module manifest (`manifest.json`)

```jsonc
{
  "Name":         "OrdersModule",          // required
  "Version":      "2026.05.06.1130",       // informational
  "EntryPoints":  [ "OrdersModule.dll" ],   // loaded into pkg:Orders ALC
  "Dependencies": [ "SharedContracts" ]     // loaded via Tracker into Default
}
```

### Cluster mode (PRO)

Enabled by `Tsak:Cluster:Enabled=true`. State is persisted in redb — no extra coordination service (no ZooKeeper, no etcd, no Consul). The cluster forms a tree-based topology:

```
cluster:default            (_tsak_clusters)
└── group:default          (_tsak_groups)
    └── node:NODE_ID       (_tsak_nodes)
```

| Component | Role |
|-----------|------|
| `RedbLeaderElection` | Distributed lock via redb with TTL expiry + **epoch fencing** (split-brain prevention) |
| `RedbNodeRegistry` | Heartbeat tracking, dead node cleanup |
| `ClusterCoordinator` | Background loop: heartbeat → leader election → (if leader) detect dead nodes + rebalance assignments |
| `AssignmentManager` | The leader's record of which node each module is assigned to; it does not affect execution: every node runs every module it loads, and one active consumer per route comes from [`.Cluster()`](#one-active-consumer-per-route-cluster) |
| `IContextCustomizer` | Plugin point — cluster mode injects `ClusteredRoutePolicy` to coordinate route ownership |

The coordinator starts **before** module discovery to avoid races during boot. Quartz `AdoJobStore` shares scheduled jobs across all nodes — each fire of a job runs on one of the nodes.

#### One active consumer per route: `.Cluster()`

Every node of a cluster runs every route it loads. `.Cluster()` (XML: `<route cluster="true">`, off by default) asks
for one active consumer of the route across the cluster:

```csharp
From("timer:reconcile?period=60000")
    .Cluster()
    .RouteId("reconcile")
    .To("direct:reconcile");
```

```xml
<route id="reconcile" cluster="true">
  <from uri="timer:reconcile?period=60000"/>
  <to uri="direct:reconcile"/>
</route>
```

redb.Route only asks: the flag takes effect when the host registers a route policy factory (`IRoutePolicyFactory`).
redb.Tsak registers one when `Tsak:Cluster:Enabled=true`. Each clustered route then has its own lock in redb,
`route:{routeId}`: the node that holds it starts the route's consumer and renews the lock, the other nodes keep the
route built but its consumer stopped, and keep trying to take the lock. A cordoned node stops the consumer and releases
the lock; a node that stops renewing (it died or lost the database) loses the lock when it expires. Then another node
takes the lock and starts the consumer. How soon depends on the
cluster's lock TTL and heartbeat interval (`Tsak:Cluster:LeaderLockTtlSeconds`, `HeartbeatIntervalSeconds`, see the
[deployment guide](https://github.com/redbase-app/redb-tsak/blob/main/DEPLOYMENT.md)).

Without a factory, a `.Cluster()` route runs on every node; with `RouteEngineOptions.StartupChecks` on, the start logs
a warning saying so. `IRouteContext.GetRoutePolicy(routeId)` reports the policy a route ended up with
(`RoutePolicyDescriptor.EffectivePolicy`: `ClusterLeader`, `AllNodes` or `Custom`).

Without `.Cluster()` a route runs on every node, and what that means depends on its consumer:

| Consumer | On every node |
|----------|---------------|
| Queues and topics with consumer groups (RabbitMQ, Kafka, AMQP, IBM MQ, Service Bus, SQS, ...) | Competing readers: each message goes to one node. |
| `cron:` / `qtimer:` on a clustered Quartz `AdoJobStore` | Each fire runs on one node. Don't add `.Cluster()`: redb.Tsak does not apply it to a Quartz route and logs a warning, because with the route on one node a fire taken by another node would find no consumer and be skipped. |
| `timer:`, SQL `mode=Poll`, HTTP listeners (`From("http://0.0.0.0:8080/...")`) and other pollers or listeners | Run on each node: a timer fires on each node, a poll reads on each node, each node listens. Use `.Cluster()` where once per cluster is meant. |
| `file:` | Polls on each node. When the nodes share the directory, `readLock=markerFile` (an atomically created `.redbLock` marker) or `readLock=rename` lets one node take a file and the others skip it. `idempotent=true` is kept in the memory of each process and does not span nodes. |
| `ftp:` / `sftp:` | Poll on each node; there is no read lock across consumers. Use `.Cluster()` for a single reader. |

### Lifecycle & graceful shutdown

```mermaid
stateDiagram-v2
    [*] --> Created
    Created --> Started: Start
    Started --> Running: routes ready
    Running --> Stopping: Stop
    Stopping --> Stopped: drain in-flight
    Stopped --> Started: Restart
    Stopped --> [*]: Remove
```

**Hosted-service startup order** (Worker DI):

1. `QuartzSchemaInitializer` — applies Quartz DDL (Postgres/MSSql) idempotently via raw ADO.NET (no redb dependency, avoids bootstrap deadlocks)
2. `QuartzHostedService` — starts the scheduler (RAM or AdoJobStore)
3. `MetricsCollectionService` — periodic process / GC sampling into circular buffer
4. `TsakHostedService` (BackgroundService) — main coordinator: shared assembly loader → module discovery → context start → cluster register
5. `RouteWatchdogService` (BackgroundService) — hung-exchange detector

**Shutdown sequence** (`TsakHostedService.StopAsync`):

1. Logs `"Tsak graceful shutdown, stopping all contexts..."`
2. Runs `ITsakLifecycleHook.OnStoppingAsync()` **in reverse order** — last hook to start is first to stop. Cluster deregistration is a hook → leadership released **before** contexts stop.
3. For every context: calls `ITsakContextManager.StopContextAsync()` with a **separate `CancellationToken.None`** — deliberately does *not* propagate the host shutdown token, so one slow context cannot cancel the drain of the others. Each context owns its internal drain timeout for in-flight exchanges.
4. `base.StopAsync()` releases hosted-service resources.
5. Quartz scheduler stops, log sinks flush.

Stop / restart REST responses include `DrainTimeMs` and `InflightAfter` — operators see exactly how long the drain took and whether anything was force-killed. SIGTERM handling is delegated to the standard .NET host (`IHostApplicationLifetime`).

- **Graceful stop** — each context drains its in-flight exchanges for up to `RedbRoute:ShutdownTimeout` (default 30 s), the contexts one after another; force-stop after the timeout.
- **Lifecycle hooks** — `ITsakLifecycleHook` runs before module discovery and after shutdown (reverse-order on stop).
- **Lifecycle audit** — `LifecycleAuditService` records every start / stop / error event, queryable via `/api/lifecycle`.
- **Watchdog** — `RouteWatchdogService` flags long-running and hung in-flight exchanges; configurable thresholds, optional auto-restart. An exchange the engine holds on purpose (a redelivery delay of `onException`, `Retry` or the dead letter channel, a `delay` step) is not counted while it waits, and is measured from the end of the wait afterwards: the engine marks such waits in the in-flight registry (`IInflightRepository.BeginWait`, `InflightExchange.WaitingUntil` / `LastWaitEndedAt` / `BusySince`).

### REST API — 17 controllers, 75 endpoints

The main areas below; the full map is in the [redb.Tsak README](https://github.com/redbase-app/redb-tsak#controllers).

| Area | Endpoints |
|------|-----------|
| **Auth** | `POST /api/auth/keys`, `GET /api/auth/keys`, `DELETE /api/auth/keys/{id}` |
| **Modules** | `GET /api/modules`, `GET /api/modules/{name}`, `DELETE /api/modules/{name}` |
| **Contexts** | `GET`, `POST start/stop/restart`, `DELETE`, `POST reset-route-states`, `GET endpoints` |
| **Routes** | `GET`, `POST start/stop/force-stop`, `GET inflight`, `GET metrics` (per context) |
| **System** | `GET /api/system/health`, `/metrics`, `/metrics/history`, `/info` |
| **Scheduler** | `GET status/jobs/running`, `POST start/standby/pause/resume` |
| **Logs** | `GET /api/logs` (ring buffer), `GET /api/logs/files`, `GET /api/logs/files/{name}` |
| **Health probes** | `GET /api/health/startup` + `/live` + `/ready` (Kubernetes-friendly), `GET /api/health/deploy` + `/deploy/cluster` (hot swap or cold deploy) |
| **Cluster** (PRO) | `GET /api/cluster status/nodes`, `POST rebalance`, `POST nodes/{id}/cordon` + `/uncordon` |
| **Exchanges** | dead-letter queue: list / replay / discard |
| **Lifecycle** | `GET /api/lifecycle` (audit events) |
| **Dashboard** | `GET /api/dashboard` (summary) |
| **Diagnostics** | `GET /api/diagnostics` (full dump, per-route dump) |
| **Watchdog** | `GET /api/watchdog status/alerts`, `POST enable/disable` |
| **Users** | `GET / POST / PUT / DELETE /api/users` (redb-backed storage) |

### CLI — `tsak`

System.CommandLine-based. 13 top-level commands (12 groups and `audit`), 58 commands in all, profile management, three output formats.

| Group | Commands |
|-------|----------|
| `system` | `health`, `metrics`, `info`, `config`, `deploy-advice` |
| `context` | `list`, `get`, `start`, `stop`, `restart`, `remove` |
| `route` | `list`, `get`, `start`, `stop`, `force-stop`, `inflight` |
| `module` | `list`, `get`, `remove`, `keygen`, `sign`, `deploy`, `validate`, `rollback` |
| `scheduler` | `status`, `jobs`, `running`, `start`, `standby`, `pause`, `resume`, `fire` |
| `cluster` | `status`, `nodes`, `rebalance`, `cordon`, `uncordon` |
| `log` | `get` (with `--limit`, `--level`) |
| `dlq` | `list`, `replay`, `discard` |
| `audit` | the persisted admin-action trail |
| `auth` | `list`, `create`, `revoke` |
| `watchdog` | `status`, `alerts`, `enable`, `disable` |
| `diagnostics` | `lifecycle`, `dump`, `route`, `dashboard` |
| `profile` | `list`, `add`, `remove`, `use` (local — no API call) |

Global options: `--profile/-p`, `--url/-u`, `--key/-k`, `--output table|json|quiet`, `--watch` + `--interval` (live polling), `--yes/-y` (skip confirmations), `--no-color`, `--timeout`. Profiles persist in `~/.tsak/profiles.json`; environment variables `TSAK_URL` / `TSAK_KEY` override.

```bash
# Switch profile, watch routes live
tsak profile use prod
tsak route list orders --watch --interval 2

# Cluster ops
tsak cluster status
tsak cluster rebalance --yes

# Hot-deploy a module via REST + scheduler ops
tsak module list -o json
tsak scheduler jobs
tsak scheduler pause orders.daily-report
```

### Web UI — Blazor Server dashboard

| Page | Route | Purpose |
|------|-------|---------|
| **Dashboard** | `/` | Overview: contexts, routes, metrics, alerts |
| **Cluster** | `/cluster` | Topology, leader, node registry, heartbeats |
| **Node detail** | `/node/{id}` | Per-node tabs: contexts, modules, health |
| **Routes** | `/node/{id}/routes` | Per-context route list, status, inflight |
| **Route view** | `/node/{id}/routes/{ctx}/{routeId}` | Processors, metrics, in-flight exchanges |
| **Endpoints** | `/node/{id}/endpoints` | HTTP endpoints, from/to per route |
| **Logs** | `/node/{id}/logs` | Ring-buffer log viewer with level filters |
| **Watchdog** | `/node/{id}/watchdog` | Active alerts, hung exchanges |
| **Auth** | `/auth` | API key management (create / revoke) |
| **Login** (PRO) | `/login` | Authentication page |

Chart.js for metrics, table components, periodic refresh (SignalR-ready for push).

### Quartz scheduler

| Mode | Job store | Use |
|------|-----------|-----|
| Standalone | `RAMJobStore` (in-memory) | dev, single-node without DB |
| Single-node + redb / Cluster | `JobStoreTX` (`AdoJobStore`) | jobs survive restart and are shared across cluster |

`QuartzSchemaInitializer` is an `IHostedService` that runs **before** the Quartz scheduler — it applies embedded DDL for Postgres and MSSql idempotently (raw ADO.NET, no redb dependency to avoid bootstrap deadlocks). Each `IRouteContext` receives an `IScheduler` via DI; the Quartz transport (`cron:` / `qtimer:`) is the front door for triggers.

### Authentication & security

- **API keys** — `Authorization: Bearer tsak_XXX` or `X-Api-Key: tsak_XXX`.
- **HMAC-SHA256** validation with constant-time comparison (timing-attack safe).
- **Roles** — comma-separated, enforced by `AuthorizeProcessor`.
- **Expiry + revocation** — keys can have `ExpiresAt`; revoke is immediate, cache (5-min TTL) is invalidated.
- **User linkage** — if `IUserProvider` is registered, keys link to Users and inherit `Disabled` flag.
- **Storage** — `ConfigApiKeyStore` (appsettings, dev) or `RedbApiKeyStore` (RTTI storage, cluster-replicated).
- **Audit** — every create / revoke / validate event is logged (`LogAdminAuditService`); `[AuditAdminAction]` attribute marks audit-worthy endpoints.

### Observability

#### OpenTelemetry & Prometheus

First-class OTel integration via NuGet packages:

- `OpenTelemetry.Extensions.Hosting`
- `OpenTelemetry.Exporter.Prometheus.HttpListener`
- `OpenTelemetry.Instrumentation.Process`
- `OpenTelemetry.Instrumentation.Runtime`

When `Tsak:Metrics:Prometheus:Enabled=true`, Tsak calls `.AddOpenTelemetry().WithMetrics(b => b.AddPrometheusHttpListener(...))` and exposes a Prometheus-format endpoint on **`http://*:9464/`** (port configurable via `Tsak:Metrics:Prometheus:Port`). The OTel pipeline registers the redb.Route `ActivitySource` (`RouteActivitySource.SourceName`) so any tracing emitted by route processors is collected automatically — point an OTLP collector / Jaeger / Tempo at the activity source, or scrape `:9464/metrics` from Prometheus.

```jsonc
"Tsak": {
  "Metrics": {
    "Prometheus": { "Enabled": true, "Port": 9464 }
  }
}
```

#### Health probes — Kubernetes-ready

| Endpoint | Probe type | Returns 200 when |
|----------|-----------|------------------|
| `GET /api/system/health/startup` | startup | process is up |
| `GET /api/system/health/live` | liveness | process is not deadlocked |
| `GET /api/system/health/ready` | **readiness** | contexts are running **and** healthy (stricter than liveness) |

`HealthCheckService` aggregates probes (worst status wins: Unhealthy > Degraded > Healthy) and never throws — exceptions inside a probe become Unhealthy. Modules can contribute custom probes by implementing `IModuleHealthContributor`. PRO ships `ClusterHealthContributor` which reports leader / member health.

#### Metrics & logs

- **Process metrics** — CPU, working set, threads, GC Gen0/1/2, total memory; circular buffer with configurable history (default 24h).
- **Per-context metrics** — messages processed, errors, throughput.
- **Log capture** — Serilog `RingBufferSink` (in-memory circular buffer, size via `Tsak:Logs:BufferSize`, default 2000) plus optional file/console sinks declared in `appsettings.json`. `MemoryUsageEnricher` annotates every log event with a `MemoryUsage` field (KB).
- **Lifecycle audit** — every context / route start / stop / error queryable via `/api/lifecycle`.
- **Admin audit** — `[AuditAdminAction]` endpoints emit structured WRN logs by default; PRO can swap the sink for a redb-backed store.

### Deployment modes

| Mode | State store | Quartz | API keys | Cluster |
|------|-------------|--------|----------|---------|
| **Standalone** | `InMemoryTsakStateStore` | `RAMJobStore` | `ConfigApiKeyStore` (appsettings) | off |
| **Single-node + redb** | `RedbTsakStateStore` (Postgres / MSSql) | `AdoJobStore` | `RedbApiKeyStore` (RTTI storage) | off |
| **Cluster** | `RedbTsakStateStore` shared | `AdoJobStore` shared | `RedbApiKeyStore` shared | `RedbLeaderElection` + `RedbNodeRegistry` |

Minimal config:

```jsonc
{
  "Tsak": {
    "Redb": { "Provider": "postgres", "ConnectionString": "..." },
    "Modules": {
      "AssemblyPaths": [ "Libs/modules", "Libs/shared" ]
    },
    "HotReload": {
      "Collectible":  false,   // true to enable GC reclaim of old versions
      "KeepVersions": 3
    },
    "Cluster": {
      "Enabled":              true,
      "ClusterName":          "default",
      "GroupName":            "default",
      "NodeId":               null,    // null = auto-generate / pick from ENV
      "HeartbeatIntervalSeconds": 5,
      "LeaderLockTtlSeconds": 10
    }
  },
  "Quartz": {
    "quartz.jobStore.type": "Quartz.Impl.AdoJobStore.JobStoreTX, Quartz"
  }
}
```

### Kubernetes deployment

Tsak ships a ready `Dockerfile` (multi-stage, `mcr.microsoft.com/dotnet/runtime:9.0`, EXPOSE 9090) and is designed from the ground up for container deployment.

#### K8s probes

Health endpoints are **auth-exempt** by default (`Tsak:Api:AuthExempt`):

```yaml
startupProbe:
  httpGet: { path: /api/system/health/startup, port: 9090 }
  failureThreshold: 30
  periodSeconds: 4           # up to 120s to boot

livenessProbe:
  httpGet: { path: /api/system/health/live, port: 9090 }
  periodSeconds: 10
  failureThreshold: 3        # 30s before pod restart

readinessProbe:
  httpGet: { path: /api/system/health/ready, port: 9090 }
  periodSeconds: 5
  failureThreshold: 2        # 10s before removal from lb
```

**Liveness** does not check module health — that avoids a restart loop during rolling updates. **Readiness** is stricter: Degraded status → pod removed from service endpoints (no restart), allowing the cluster to rebalance.

#### Graceful termination

K8s sends SIGTERM and then SIGKILL after `terminationGracePeriodSeconds`. Tsak drains its contexts one after another,
each for up to `RedbRoute:ShutdownTimeout` (default `00:00:30`; the `_system` context keeps the 30 s default), so the
grace period must exceed cluster deregistration plus one `ShutdownTimeout` per module context plus 30 s. The shutdown
sequence:

```
SIGTERM → cluster deregister (hook, reverse-order) →
context drain (one context at a time, each up to its ShutdownTimeout) →
Quartz shutdown → log flush
```

#### Pod identity in cluster mode

When running as a StatefulSet or with a headless service, inject pod metadata via the downward API:

```yaml
env:
  - name: POD_NAME
    valueFrom: { fieldRef: { fieldPath: metadata.name } }
  - name: POD_NAMESPACE
    valueFrom: { fieldRef: { fieldPath: metadata.namespace } }
  - name: POD_IP
    valueFrom: { fieldRef: { fieldPath: status.podIP } }
  - name: Tsak__Cluster__NodeId
    valueFrom: { fieldRef: { fieldPath: metadata.name } }
```

Tsak uses `Tsak:Cluster:NodeId` as its cluster identity. Mapping it to `metadata.name` gives stable, predictable node IDs across pod restarts (important for assignment rebalancing).

#### Prometheus scraping

```yaml
annotations:
  prometheus.io/scrape: "true"
  prometheus.io/port:   "9090"
  prometheus.io/path:   "/metrics"
```

Set `Tsak:Metrics:Prometheus:Enabled=true` to serve `/metrics` on the Tsak API port (`Tsak:Api:Port`, default
9090). The OTel Prometheus exporter listens on `localhost` only, at `Tsak:Metrics:Prometheus:Port` (default 9464),
and the API's `/metrics` route proxies it, so 9464 is never exposed. `/metrics` needs no API key unless
`Tsak:Metrics:Prometheus:RequireAuth=true`.

#### Pluggable cluster backends

All cluster coordination is behind **abstract interfaces** (`ILeaderElection`, `IDistributedLock`, `INodeRegistry`, `IClusterCoordinator`, `IClusterBootstrap`, `IAssignmentManager`) in `redb.Tsak.Core.Pro`. The shipped implementations use redb (Postgres / MSSql): `RedbLeaderElection`, `RedbDistributedLock`, `RedbNodeRegistry`, `RedbAssignmentManager`, with the assignment strategies `round-robin` and `least-loaded`. These are interfaces you can implement: `AddTsakCluster()` registers the redb ones, so register your own implementation after that call; the last registration of a service wins.

### Why redb.Tsak (vs Apache Karaf / Camel K)

- **No JVM, no OSGi.** Pure .NET 10/11 with native `AssemblyLoadContext` isolation instead of OSGi bundles.
- **Cluster without external coordination.** Leader election + node registry persisted in your existing redb (Postgres / MSSql). No ZooKeeper, no etcd, no Consul.
- **Built-in Blazor dashboard.** Full management UI ships with the runtime — Karaf needs Hawtio, Camel K needs Kamel CLI + external dashboards.
- **CLI + REST + Web symmetric.** Same DTOs (`redb.Tsak.Contracts`) across all three surfaces; the CLI is just a thin client over the API.
- **Type-identity safe module loading.** `LoadedAssemblyTracker` prevents the classic OSGi-style “two versions of the same type” bugs without forcing manifest gymnastics on module authors.
- **OpenTelemetry + Prometheus out of the box.** `:9464/metrics` Prometheus endpoint, OTel `ActivitySource` registered for redb.Route — plug a collector / Jaeger / Tempo straight in.
- **Kubernetes-native probes.** Distinct startup / liveness / readiness endpoints under `/api/system/health/*`.
- **Idempotent schema init.** Quartz tables and redb schemas are bootstrapped on startup — no manual DDL step.
- **Hot-reload with rollback.** Atomic `.tpkg` packages, version retention, automatic rollback on failure.
- **Deterministic shutdown ordering.** Hooks fire in reverse order; per-context drain isolated by `CancellationToken.None` so one slow context cannot abort the rest.

For a deeper feature reference and deployment recipes, see the
[redb.Tsak repository](https://github.com/redbase-app/redb-tsak) — its
[README](https://github.com/redbase-app/redb-tsak/blob/main/README.md),
[API guide](https://github.com/redbase-app/redb-tsak/blob/main/API_GUIDE.md) and
[deployment guide](https://github.com/redbase-app/redb-tsak/blob/main/DEPLOYMENT.md) cover the runtime container end to end.

---

## Upgrading

What changes from one version to the next, and what to do about it: [UPGRADING.md](UPGRADING.md) for the steps a
breaking change needs, [CHANGELOG.md](CHANGELOG.md) for every release.

---

## Contributing

Contributions are welcome. Areas where help is most valuable:

- Bug reports with minimal reproductions
- Documentation improvements
- New transport connectors
- Examples and tutorials

---

## License

Apache License 2.0 — see [LICENSE](LICENSE).

Part of the [RedBase](https://github.com/redbase-app) ecosystem.

# Changelog

All notable changes to redb.Route will be documented in this file.
This changelog covers the **NuGet-published packages**:

| Package | Description |
|---------|-------------|
| `redb.Route` | Core engine: DSL, processors, expressions, telemetry |
| `redb.Route.Amqp` | AMQP 1.0 transport |
| `redb.Route.As2` | AS2 (RFC 4130) B2B/EDI transport — signed/encrypted S/MIME over HTTP with MDN receipts |
| `redb.Route.AzureServiceBus` | Azure Service Bus transport |
| `redb.Route.Cache` | Caching as an EIP — a `.Cache(key, ttl)` scope and the `cache:` component |
| `redb.Route.Controllers` | Transport-agnostic controller dispatch |
| `redb.Route.Core` | Bridge to redb.Core props storage |
| `redb.Route.DataFormats.Avro` | Apache Avro data format (Chr.Avro) — binary marshal/unmarshal |
| `redb.Route.DataFormats.Csv` | CSV data format (CsvHelper) — POCO collections, dictionaries, raw rows |
| `redb.Route.DataFormats.Protobuf` | Protocol Buffers data format (Google.Protobuf), optional Confluent Schema Registry |
| `redb.Route.DataFormats.Yaml` | YAML data format (YamlDotNet) — POCOs and dynamic documents |
| `redb.Route.Elasticsearch` | Elasticsearch 8.x transport |
| `redb.Route.Exec` | Local process execution transport (`exec:` scheme) |
| `redb.Route.File` | File system transport |
| `redb.Route.Firebase` | Firebase (Firestore, Cloud Storage, FCM) transport |
| `redb.Route.Ftp` | FTP/FTPS transport |
| `redb.Route.GenericFile` | Base library for file-based transports |
| `redb.Route.Grpc` | gRPC transport |
| `redb.Route.Http` | HTTP/HTTPS transport |
| `redb.Route.Http.Hosting` | Shared Kestrel HTTP hosting (`SharedHttpServerManager`) reused by HTTP-based transports |
| `redb.Route.IbmMq` | IBM MQ transport |
| `redb.Route.JsonTransform` | Declarative JSON-to-JSON transformation (JSONata) |
| `redb.Route.Kafka` | Apache Kafka transport |
| `redb.Route.Ldap` | LDAP / Active Directory transport |
| `redb.Route.Llm` | LLM transport — universal OpenAI-compatible provider + native AnthropicProvider |
| `redb.Route.Llm.Abstractions` | LLM tool-capability contracts (`ILlmToolDescriptor`, `LlmToolCapability`, `.AsLlmTool()` DSL) |
| `redb.Route.Llm.Mcp` | MCP-client connector (`mcp:` scheme) — spawns external Model Context Protocol servers, auto-discovers tools via `tools/list` |
| `redb.Route.Llm.Tools` | Utility LLM tools — HttpFetch / JsonPath / XPath / MathEval / RegexExtract / Tavily web search |
| `redb.Route.Mail` | Email transport (SMTP, IMAP, POP3) |
| `redb.Route.MqttNet` | MQTT 5.0 transport |
| `redb.Route.Quartz` | Quartz.NET scheduling transport |
| `redb.Route.RabbitMQ` | RabbitMQ transport |
| `redb.Route.Redis` | Redis transport |
| `redb.Route.S3` | AWS S3 / MinIO transport |
| `redb.Route.Sftp` | SFTP transport |
| `redb.Route.SignalR` | SignalR transport |
| `redb.Route.Sql` | SQL database transport |
| `redb.Route.Soap` | SOAP 1.1/1.2 transport — WS-Security, MTOM attachments, WSDL-first services |
| `redb.Route.Sqs` | Amazon SQS + SNS transport |
| `redb.Route.Tcp` | Raw TCP transport |
| `redb.Route.Telegram` | Telegram Bot transport |
| `redb.Route.Templates` | Payload templates (Scriban) — the PayloadFactory analog |
| `redb.Route.TestKit` | Test kit — AdviceWith, mock expectations, NotifyBuilder |
| `redb.Route.Validation.Adapters` | FluentValidation + DataAnnotations adapters |
| `redb.Route.WebSocket` | WebSocket transport |
| `redb.Route.XPath2` | XPath 2.0 expressions (regex, sequences, dates, `for`/`some`/`every`) on XPath2.Net |
| `redb.Route.Xml` | Declarative XML routes — `.route.xml` files load into the same fluent DSL |
| `redb.Route.Xml.CodeGen` | `redb-route-xml` .NET tool — fluent C#, Mermaid diagrams and the XSD from `.route.xml`; not part of the runtime |

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

> **Note on version history:** redb.Route has been running in production since version 1.0.0.
> Versions 1.0.0 – 1.0.3 were not published to NuGet (internal deployments only).
> The first public NuGet release is **1.0.4**.

## [Unreleased]

Pending changes live in `changelog/unreleased/` until the release; `pwsh scripts/changelog.ps1 -Preview` shows them.

## [4.8.1] — 2026-12-09

### Added

- **Connection supervision in the core: reconnect schedule, health and connection events.** A connector on it reconnects on the `RedbRoute:Reconnect` schedule (1 s doubling to 30 s by default), logs one line per loss and one per recovery, counts recoveries in `Reconnects`, and reports `ConnectionLost`, `ReconnectFailed` and `ConnectionRestored` to `IRouteLifecycleListener.OnConnectionEvent` and `controlbus:notify`, so a route can alert, stop or fail itself (see "Lost connections" in the README). Packages: `redb.Route`.
- **`PushConsumer`: a base class for consumers whose client calls a handler per message.** It keeps the order of a graceful stop (refuse new messages, drain, cancel, then unsubscribe), an optional concurrency limit and retries, returns an outcome per message (`Accepted`, `Rejected`, `Refused`, `Returned`) for the connector to settle, and brings back a subscription the broker ended with `ResubscribeAsync` on the connection supervisor's schedule. Packages: `redb.Route`.
- **A `sql:` step and a redb save commit in one transaction: `dataSource=redb`.** With `dataSource=redb` (the default redb service) or `dataSource=redb:<name>` (a named one) the statement runs on the connection the exchange's redb service works on: inside `.Transacted()` it commits or rolls back with the block's redb steps on one connection, without a distributed transaction; outside a transaction it commits on its own. `services.AddRedbRouteCore()` registers the data source, `context.AddRedbSqlDataSource()` does it on a context built by hand. `StreamList`, `breakBatchOnError=false`, the polling consumer and the SQL repositories refuse it. `ISqlConnectionFactory` gains `LendsConnection`, `ForQualifier` and `LeaseAsync`, all with default bodies, so existing factories keep working. The package gate does not report `redb` as a reference no `<bean>` declares. Packages: `redb.Route.Sql`, `redb.Route.Core`, `redb.Route.Xml`.

### Changed

- **A lost connection is no longer counted in an endpoint's `Errors`.** The loss shows in the endpoint's health while it lasts, in `Reconnects`, the log and the connection events; once the connection is back the endpoint is `Healthy` again instead of staying `Warning` or `Critical` by error rate for five minutes. Dashboards that alerted on `Errors` for broker restarts should watch health or `Reconnects` instead. Packages: `redb.Route`, `redb.Route.IbmMq`.
- **An AMQP 1.0 consumer that lost its receiver link shows it in health instead of Error log lines.** The endpoint is `Warning`, then `Critical` once an attempt to attach the link again failed, and `Healthy` when it is back; the loss is a Warning in the log, each return is counted in `Reconnects`, and a loss is no longer counted in `Errors`. Alerts on the old Error lines ("Error in AMQP receive loop", "Error in AMQP batch receive") or on `Errors` during a broker outage should watch health or `Reconnects` instead. Packages: `redb.Route.Amqp`.
- **A Service Bus consumer that lost its connection shows it in health.** The endpoint is `Warning`, then `Critical` once an attempt failed, and `Healthy` when it is back; the loss is one Warning in the log and each return is counted in `Reconnects`. The Error lines "ASB error on ..." and "ASB batch receive error on ..." no longer appear for communication errors: alerts on them should watch health or `Reconnects` instead. While the connection is lost the processors peek the entity's dead-letter queue on the `RedbRoute:Reconnect` schedule to learn that it is back. Packages: `redb.Route.AzureServiceBus`.
- **An IBM MQ endpoint that lost its connection is no longer Healthy while it reconnects.** It is now `Warning` until the first reconnect attempt and `Critical` once one failed, so a consumer route that cannot reach its queue manager turns `Unhealthy` in the route health check; set `RedbRoute:Reconnect:WarningPeriod` (for example `00:02:00`) to keep planned restarts at `Warning`. Packages: `redb.Route.IbmMq`.
- **A Kafka consumer that lost every broker shows it in health.** The endpoint used to stay `Healthy` while no broker answered; it is now `Warning`, then `Critical` once a check of the brokers failed, and `Healthy` when they are back, with each return counted in `Reconnects`. While the brokers are away the consumer asks them for the topic's metadata on the `RedbRoute:Reconnect` schedule; a fatal client error is logged as an Error once instead of the Critical line "Kafka consumer stopping". Packages: `redb.Route.Kafka`.
- **An MQTT consumer that lost its connection shows it in health.** The endpoint is `Warning`, then `Critical` once an attempt to connect again failed, and `Healthy` when it is back; the loss is a Warning in the log and each return is counted in `Reconnects`. A reconnect after a failed message that cannot reach the broker is such a loss too: the Error line "reconnect after a failed message failed; trying again" is gone, and alerts on it should watch health or `Reconnects` instead. Packages: `redb.Route.MqttNet`.
- **A RabbitMQ consumer that lost its subscription shows it in health instead of an Error log line.** The endpoint is `Warning`, then `Critical` once an attempt to subscribe again failed, and `Healthy` when it is back; the loss is a Warning in the log and each return is counted in `Reconnects`. Alerts on the old Error line ("stopped receiving", "cancelled by the broker") should watch health or `Reconnects` instead. Packages: `redb.Route.RabbitMQ`.

### Fixed

- **A message the route always failed came back from an AMQP 1.0 broker without end.** The consumer gave a failed delivery back as `released`, which a broker does not count; it now settles it as `modified` with `delivery-failed`, so the broker's maximum delivery count applies (ActiveMQ Artemis: `max-delivery-attempts`, then the dead letter address). Such messages now end on the dead letter address; check its size and consumers. Packages: `redb.Route.Amqp`.
- **An AMQP 1.0 consumer no longer goes quiet after the broker detaches its receiver link or the connection drops.** It used to stop receiving, leaving the route started but receiving nothing until it was restarted; each worker now attaches its link again on a new session (and a new connection when the old one is gone) on the `RedbRoute:Reconnect` schedule, with the loss shown in the endpoint's health and `Reconnects`. A consumer on a dynamic node reads a new node after the reattach. Packages: `redb.Route.Amqp`.
- **An AS2 request or asynchronous MDN refused for its size, or an MDN refused by the signature policy, left the endpoint's last error empty.** The endpoint now records why it refused, with the request reference and, for a refused MDN, the message it reports on. Packages: `redb.Route.As2`.
- **Azure Service Bus endpoints reported 0 bytes sent.** The producer now counts the body bytes of every message the entity accepted, single, list and transacted batch sends alike, in the endpoint's BytesOut, as the other broker connectors do. Packages: `redb.Route.AzureServiceBus`.
- **A lost Service Bus connection is no longer counted as failed messages.** Every failed receive of the client during an outage used to go into the endpoint's `Errors` and its error rate; communication errors now go to the connection's health instead, for the processor, the session processor and the batch receiver. An entity that does not exist, a refused claim and other errors are still counted in `Errors`. Packages: `redb.Route.AzureServiceBus`.
- **A stop of a Service Bus consumer waits for the message in work.** The message and session consumers used to cancel the route at once on a stop, and the message came back after its lock expired; a stop now waits up to 30 s for the messages in work and completes them, as the batch consumer and the other queue connectors do. The route's cancellation token is cancelled only when that time runs out. Packages: `redb.Route.AzureServiceBus`.
- **The Elasticsearch consumer ran each polled hit without a DI scope, and a failed poll left the endpoint's last error empty.** Each hit now gets its own scope from the context's service provider, as other consumers do, so scoped services resolve in the route; a failed poll records its error text on the endpoint. Packages: `redb.Route.Elasticsearch`.
- **A failed scheduled `exec` tick was counted on the endpoint without its error text.** The endpoint's last error now says why the tick failed, for example a command outside `allowedCommands`. Packages: `redb.Route.Exec`.
- **IBM MQ endpoints reported 0 bytes sent.** The producer now counts the message bytes of every put in the endpoint's BytesOut, request-reply requests included; the puts of a transacted block or a list body count once their commit succeeded. Packages: `redb.Route.IbmMq`.
- **An IBM MQ consumer stopped reading, and a producer stopped sending, after a queue manager restart or a broken connection, while the route still read Started.** A poll-mode consumer worker (single and batch) now records the loss and connects again (after 1 s, then up to every 30 s; one attempt is given up after 30 s). A producer fails the send that found the loss and the request-reply calls still waiting on that connection, then reconnects on its next send; a failed send is not resent, as it may or may not have reached the queue manager. The consumer's listener mode (`receiveMode=listener`) is not changed. Packages: `redb.Route.IbmMq`.
- **IBM MQ listener consumers and XMS reply receivers stayed dead after a queue manager restart.** With `receiveMode=listener` the consumer now closes the broken XMS connection and opens a new one with all its sessions, and a request-reply producer fails the waiting calls at once and builds a new reply receiver on its next send. Packages: `redb.Route.IbmMq`.
- **A transacted IBM MQ producer never reconnected after a lost connection.** A commit that meets the lost connection now makes the next send reconnect, and a loss during MQCMIT itself is logged as an in-doubt outcome; `MQRC_CALL_INTERRUPTED` is now also taken as a lost connection. Packages: `redb.Route.IbmMq`.
- **A Kafka consumer no longer stops reading after a fatal client error.** It used to log the error and leave the route started but receiving nothing until it was restarted; the consumer now builds a new client on the `RedbRoute:Reconnect` schedule and reads on from the group's committed offsets, with the loss shown in the endpoint's health and `Reconnects`. Records read but not yet committed when the error came are delivered again. Packages: `redb.Route.Kafka`.
- **A scheduled `llm` tick that failed before reaching the route was counted on the endpoint without its error text.** The endpoint's last error now carries it, for example a refused model call. Packages: `redb.Route.Llm`.
- **MQTT endpoints reported 0 bytes sent.** The producer now counts the payload bytes of every published message in the endpoint's BytesOut; a publish that failed counts nothing. Packages: `redb.Route.MqttNet`.
- **An MQTT consumer no longer goes quiet after the broker or the network drops its connection.** The client used to stay disconnected, leaving the route started but receiving nothing until it was restarted; the consumer now connects again on the `RedbRoute:Reconnect` schedule and subscribes again when the broker did not keep the session, with the loss shown in the endpoint's health and `Reconnects`. A reconnect after a failed message that cannot reach the broker is taken over by the same schedule. Packages: `redb.Route.MqttNet`.
- **A Quartz job paused on the scheduler stays paused when its route starts again.** Before, a restart of the route, of its context or node, or a swapped module put the job back on its schedule without a word in the log. Now the start keeps the pause, applies the route's schedule underneath and logs that the job stays paused; resume it on the scheduler to fire it again. A job resumed within ten seconds of the start fires first at their end. On an in-memory store this holds with the default `deleteJob=true` and with `pauseJob=true` too: the stop notes the pause before it removes or pauses the job, and the route's own `pauseJob` pause is still lifted at its start. Packages: `redb.Route.Quartz`.
- **A RabbitMQ consumer no longer goes quiet after the broker closes its channel or cancels its subscription.** A channel-level error (a double ack, 406), a deleted queue or a lost connection with `automaticRecovery=false` used to leave the route started but receiving nothing until it was restarted; the consumer now opens a new channel and subscribes again on the `RedbRoute:Reconnect` schedule. Packages: `redb.Route.RabbitMQ`.
- **Redis endpoints reported 0 bytes sent.** The producer now counts the values its write commands carry (SET, SETNX, PUBLISH, XADD, LPUSH, RPUSH, HSET, HMSET, SADD, ZADD) in the endpoint's BytesOut; keys, field names and read commands are not counted. Packages: `redb.Route.Redis`.
- **Procedure mode returns OUT and INOUT strings and decimals whole on SQL Server.** A returned `String`, `AnsiString` or `Binary` without a size is now bound as unlimited (before, SQL Server refused it with "invalid size of 0"), and a returned `Decimal` without a precision as `Decimal(38,18)` (before, SQL Server rounded it to an integer). `procedureParams` takes an optional size or precision after the type: `OUT:note:String(200)`, `OUT:blob:Binary(max)`, `OUT:amount:Decimal(18,4)`; existing definitions parse as before. Packages: `redb.Route.Sql`.
- **SQS failures counted on the endpoint left its last error empty.** A failed receive, a batch that failed to settle, and the entries SQS refused in a batch delete, visibility reset or `SendMessageBatch` now record their text, with the message ids and SQS error codes of the refused entries. Packages: `redb.Route.Sqs`.
- **SQS and SNS endpoints reported 0 bytes sent.** The producers now count the UTF-8 body bytes of every message SQS accepted or SNS published in the endpoint's BytesOut; entries a batch send refused count nothing. Packages: `redb.Route.Sqs`.

## [4.8.0] — 2026-12-01

### Breaking

- **A consumer that failed to start with its context is started again.** A broker or server not up yet used to leave
  the route `Errored` until a manual start; the context now retries in the background (2 s doubling to 1 min, no limit,
  `RouteEngineOptions.ConsumerStartRetry`) and the route becomes `Started` once its consumer starts. The start-up log names the
  `Errored` routes instead of reporting every endpoint operational. Packages: `redb.Route`. Upgrade: [UPGRADING.md](UPGRADING.md#a-consumer-that-failed-to-start-is-started-again).
- **An `OnCompletion` block runs in the caller, which waits for it**, as in Apache Camel; `.ParallelProcessing()` or
  `.ExecutorService("name")` runs it on a bounded pool of its own instead. Before, every block after the consumer started
  as unbounded background work. Packages: `redb.Route`. Upgrade: [UPGRADING.md](UPGRADING.md#an-oncompletion-block-runs-in-the-caller-which-waits-for-it).
- **A Wire Tap runs on a bounded pool** built from a thread pool profile, as in Apache Camel: 20 copies at a time and
  1000 waiting by default, and the route's own thread runs a copy that finds both full. A slow tap target used to pile
  up background work without limit. Profiles: `RouteEngineOptions.DefaultThreadPoolProfile`, named ones picked with
  `.WireTap(uri, executorService: "name")`. Packages: `redb.Route`. Upgrade: [UPGRADING.md](UPGRADING.md#a-wire-tap-runs-on-a-bounded-pool).
- **An idempotent claim carries an id, so a node whose claim was taken over no longer settles the new holder's claim.**
  The SQL repository adds a `claim_id` column by itself. With `CreateTable = false`, add the column before starting
  4.8.0 nodes; the ALTER statement for each database is in UPGRADING. Packages: `redb.Route`, `redb.Route.Core`, `redb.Route.Sql`, `redb.Route.As2`, `redb.Route.As4`. Upgrade: [UPGRADING.md](UPGRADING.md#the-sql-idempotent-table-has-a-claim_id-column).
- **`InterceptSendToEndpoint` publishes the target in the exchange property `CamelToEndpoint`**, as in Apache Camel; the
  headers `redb.toEndpoint` and `CamelToEndpoint` are gone. Read `${property.CamelToEndpoint}` instead. Packages: `redb.Route`. Upgrade: [UPGRADING.md](UPGRADING.md#the-intercepted-target-is-the-cameltoendpoint-property).
- **`Split` metadata are exchange properties, and an `IMessage` part keeps its own headers**, as in Apache Camel.
  `CamelSplitIndex`, `CamelSplitSize` and `CamelSplitComplete` move from headers to properties (`${property.CamelSplitIndex}`);
  a part that is an `IMessage` becomes the part's message, a copy without the parent's headers.
  A streaming split reads one part ahead, as Camel's does: a source that waits for its next element holds the current
  part back until it arrives. Packages: `redb.Route`. Upgrade: [UPGRADING.md](UPGRADING.md#split-metadata-are-exchange-properties-and-a-message-part-keeps-its-own-headers).
- **A copy that goes on as an exchange of its own has a new id, as in Apache Camel**: `seda:`, `vm:`, `Multicast`,
  `RecipientList`, `ScatterGather`, `Enrich` and `OnCompletion` copies get a new `ExchangeId` and `CamelCorrelationId`
  set to the original's id; `WireTap` and `PollEnrich` copies a new id without it. Each copy is its own in-flight entry,
  in its own route; join hops on `CamelCorrelationId`, not `ExchangeId`. Packages: `redb.Route`. Upgrade: [UPGRADING.md](UPGRADING.md#a-copy-that-goes-on-as-an-exchange-of-its-own-has-a-new-id).
- **A parallel `ScatterGather` or `RecipientList` inside a transaction runs each branch under a dependent clone of it**,
  as a parallel `Split` and `Multicast` do, instead of on the route's transaction from several threads at once. A failed
  branch now rolls the whole block back, best-effort mode included; before, the other branches committed and sent. Packages: `redb.Route`. Upgrade: [UPGRADING.md](UPGRADING.md#a-failed-branch-of-a-parallel-scattergather-or-recipientlist-rolls-the-transaction-back).
- **The AMQP fluent entry point is `AmqpDsl`**, as `TimerDsl`, `GrpcDsl`, `TcpDsl` and `LdapDsl`. The class was named
  `Amqp`, which the root namespace of AMQPNetLite shadows, so `Amqp.Address(...)` never compiled in a consumer's file;
  code that wrote the full name `redb.Route.Amqp.Amqp.Address(...)` now writes `AmqpDsl.Address(...)`. Packages: `redb.Route.Amqp`. Upgrade: [UPGRADING.md](UPGRADING.md#the-amqp-fluent-entry-point-is-amqpdsl).
- **An AS2 receiver is bounded by default: 32 requests at once and 32 waiting** (`maxConcurrentRequests=32`,
  `requestQueueLimit=32`), where it admitted every request; a burst past that is refused and resent by the partner.
  `maxConcurrentRequests=0` keeps unlimited admission. Packages: `redb.Route.As2`. Upgrade: [UPGRADING.md](UPGRADING.md#an-as2-receiver-refuses-with-503-and-retry-after-30-and-bounds-its-asynchronous-mdns).
- **An AS2 receiver answers a refused request with 503 and `Retry-After: 30`** (was 429 and 1), and **bounds its
  asynchronous MDNs**: a message asking for one when all `asyncMdnPoolSize` (20) slots are taken is refused before any
  work, and a receipt the partner does not take is posted again up to `asyncMdnAttempts` (3) times instead of once. Packages: `redb.Route.As2`. Upgrade: [UPGRADING.md](UPGRADING.md#an-as2-receiver-refuses-with-503-and-retry-after-30-and-bounds-its-asynchronous-mdns).
- **An encrypted unsigned AS2 message has its MIC over the decrypted part with its MIME headers** (RFC 4130 §7.3.1), on
  send and on receive, as OpenAS2 computes it; such a message to a conforming partner was reported as a MIC mismatch. An
  old and a new redb paired on such an agreement report `mismatch` until both are upgraded. Packages: `redb.Route.As2`. Upgrade: [UPGRADING.md](UPGRADING.md#an-encrypted-unsigned-as2-message-has-its-mic-over-the-part-with-its-headers).
- **Service Bus `enableBatch` and `batchMaxMessages` are gone.** Any list body is sent as one Service Bus batch, one
  message per element, as in Apache Camel: a list of `IMessage` with each element's own body and properties, any other
  list with each value under the exchange's headers. A list used to be one message unless `enableBatch=true`. Packages: `redb.Route.AzureServiceBus`. Upgrade: [UPGRADING.md](UPGRADING.md#a-service-bus-list-body-goes-out-as-one-batch-enablebatch-is-gone).
- **IBM MQ batch mode: `batching=true` reads a batch under syncpoint and commits it once**, a `List<IMessage>` per batch;
  the option `batchSize`, which did nothing, is gone. A request in a batch goes to `backoutQueue` unless
  `disableReplyTo=true`, which also stops a single consumer from replying. Packages: `redb.Route.IbmMq`. Upgrade: [UPGRADING.md](UPGRADING.md#ibm-mq-batchsize-is-gone-batch-mode-is-batchingtrue).
- **Kafka batch mode is `batching=true`, sized by `maxBatchMessages`**, as every broker's batch: `maxPollRecords` is gone,
  `pollTimeoutMs` is the idle timeout of a batch and `batchingIntervalMs` its hard limit, and the `redbKafka.BatchSize`
  header is gone (the size is `body.Count`). Replace `maxPollRecords=N` with `batching=true&maxBatchMessages=N`. Packages: `redb.Route.Kafka`. Upgrade: [UPGRADING.md](UPGRADING.md#kafka-batch-mode-is-batchingtrue-with-maxbatchmessages).
- **Kafka headers take Apache Camel's names and types** (`CamelKafkaTopic`, `CamelKafkaPartition`, `CamelKafkaOffset`,
  `CamelKafkaTimestamp`, `CamelKafkaKey`, and `CamelKafkaRecordMeta` for the four `Sent.*` headers); the old names are not
  read. A record's partition is `partitionKey`, else the new `CamelKafkaPartitionKey` header, else the key; the key is
  kept with an explicit partition. `keyFromHeader` is gone, and a producer refuses `partitionNumber`. The producer reads
  `CamelKafkaOverrideTopic` and `CamelKafkaOverrideTimestamp` per message, as Camel does, and removes them before the send. Packages: `redb.Route.Kafka`. Upgrade: [UPGRADING.md](UPGRADING.md#kafka-headers-take-apache-camels-names-and-a-records-partition-is-chosen-as-in-camel).
- **An LLM store called without an exchange inside `ExecuteAtomicAsync` or `BeginTransaction` on the context's shared
  `IRedbService` is no longer part of that transaction.** It commits on its own and stays when the transaction rolls
  back. Pass the exchange, or use a `TransactionScope`, which the call still joins. Packages: `redb.Route.Llm`. Upgrade: [UPGRADING.md](UPGRADING.md#an-llm-store-called-without-an-exchange-opens-a-redb-scope-of-its-own).
- **The reservation of a tool's idempotency key is kept next to the tool's output, in the agent's redb**: the `?redb=`
  instance, else the `AddRedbLlmStorage("name")` one, else the context's default. `AddRedbLlmStorage()` alone is enough;
  a host's `IIdempotentRepository` in DI is no longer used for it, and `RedbToolIdempotencyStore(context, name)` lost its
  repository parameter. Let agent runs finish before the upgrade: a run in flight may run a tool once more. Packages: `redb.Route.Llm`. Upgrade: [UPGRADING.md](UPGRADING.md#the-tool-idempotency-reservation-of-an-agent-is-kept-in-the-agents-redb).
- **The IMAP and POP3 consumers take Apache Camel's `searchTerm`**: `searchTerm.subject`, `.from`, `.to`, `.body`,
  `.subjectOrBody`, `.unseen` and the sent and received date bounds (`now-24h` or `yyyy-MM-dd HH:mm:ss`), or
  `searchTerm=#name` for a MailKit search query from the registry. `searchQuery`, which was never applied, is gone: a URI
  that names it fails to start. Packages: `redb.Route.Mail`. Upgrade: [UPGRADING.md](UPGRADING.md#the-mail-consumer-selects-mails-by-camels-searchterm-searchquery-is-gone).
- **An MQTT message the route fails on is settled by one rule in serial and concurrent mode**, Apache Camel's
  paho-mqtt5 rule as corrected by CAMEL-25793 (not yet in a Camel release): on a session the broker keeps
  (`cleanSession=false`, `sessionExpiryInterval` above 0) it stays unacknowledged and the consumer reconnects after a
  backoff, so the broker sends it again; otherwise it is acknowledged and logged as an error. Serial mode used to
  acknowledge a failure; concurrent mode left it unacknowledged until the consumer stalled. Packages: `redb.Route.MqttNet`. Upgrade: [UPGRADING.md](UPGRADING.md#an-mqtt-message-the-route-fails-on-is-settled-by-one-rule).
- **A RabbitMQ send fails when the broker does not confirm it within `confirmTimeout`** (5000 ms by default, as in
  Apache Camel) with `RabbitMQPublishTimeoutException`, a `TimeoutException`. A broker that blocks its publishers under a
  memory or disk alarm used to hold every send, and its thread, for as long as the alarm lasted. Packages: `redb.Route.RabbitMQ`. Upgrade: [UPGRADING.md](UPGRADING.md#a-rabbitmq-send-fails-when-the-broker-does-not-confirm-it-in-5-seconds).
- **An ordinary send no longer carries a sender's reply-to on**, as in Apache Camel's JMS: a message consumed with a
  reply-to and forwarded to RabbitMQ, IBM MQ or AMQP goes out without it. Set `preserveMessageQos=true` on the endpoint to
  keep it; the correlation id is carried as before. Packages: `redb.Route.RabbitMQ`, `redb.Route.IbmMq`, `redb.Route.Amqp`. Upgrade: [UPGRADING.md](UPGRADING.md#a-forwarded-reply-to-is-not-carried-on).
- **A RabbitMQ delivery the route fails on is tried 5 times, 1 s apart, then rejected without requeue**, as in Apache
  Camel (`maximumRetryAttempts`, `retryDelay`, `rejectAndDontRequeue`); it used to be requeued forever. Give the queue a
  dead letter exchange, or the broker drops such a message. Packages: `redb.Route.RabbitMQ`. Upgrade: [UPGRADING.md](UPGRADING.md#a-failed-rabbitmq-message-is-tried-5-times-then-rejected-to-the-dead-letter-exchange).
- **The S3 and Firebase Storage consumers keep an object whose exchange the route marked rollback-only**
  (`.RollbackAll()`), as they keep one that failed: no delete, no move, offered again on the next poll; Firebase's
  `moveFailed` takes it. It used to be deleted or moved as if it had succeeded. Packages: `redb.Route.S3`, `redb.Route.Firebase`. Upgrade: [UPGRADING.md](UPGRADING.md#an-s3-or-firebase-storage-object-is-kept-when-the-route-rolls-back).
- **SQS `enableBatch` and `batchMaxMessages` are gone.** A list of `IMessage` goes out one SQS message per element by
  `SendMessageBatch`, each with its own body and attributes; refused entries are counted in headers, not thrown. Any other
  list is one message, its JSON. Packages: `redb.Route.Sqs`. Upgrade: [UPGRADING.md](UPGRADING.md#an-sqs-list-of-imessage-goes-out-by-sendmessagebatch-enablebatch-is-gone).
- **The redb.Route packages target .NET 10 and .NET 11; .NET 8 and .NET 9 are no longer targets.** Both reached end of
  support on 10 November 2026. An application on .NET 8 or 9 stays on 4.7.x or moves to .NET 10. The `redb-route-xml`
  tool and the project `redb-route-xml new` creates now need .NET 10. Upgrade: [UPGRADING.md](UPGRADING.md#net-10-and-net-11-only).

### Added

- **`Base64Text` reads base64 the same way on .NET 10 and .NET 11.** .NET 11 refuses a value whose last character has
  non-zero unused bits, .NET 10 ignores them. `Decode` accepts such a value on both runtimes, `TryDecodeCanonical`
  refuses it on both. The Base64 data format and the AS2 MIC comparison accept it, as before. Packages: `redb.Route`, `redb.Route.As2`.
- **`IIdempotentRepository.Claim` tells a key in flight from a confirmed one and takes over an abandoned claim.** The redb,
  SQL and in-memory repositories implement it from the state they keep; the in-memory one now keeps a confirmed flag.
  A repository of your own keeps its behaviour (every held key is confirmed) until it overrides `Claim`; the AS2 receiver
  uses it to answer a resend in flight with `503` instead of a duplicate MDN. The SQL repository ages a claim by the
  database's clock; with the redb repository keep the timeout far above the clock skew between nodes. Packages: `redb.Route`, `redb.Route.Core`, `redb.Route.Sql`.
- **One batch contract for broker consumers in `redb.Route.Batching`**: `BatchOptions` (`batching`, `maxBatchMessages`,
  `pollTimeoutMs` as an idle timeout, `batchingIntervalMs` as a hard limit), `BatchCollector`, `BatchDispatcher` (body a
  `List<IMessage>`, one route run, one settlement) and `IBatchSettlement` for a connector of your own. Packages: `redb.Route`.
- **EIPs publish Apache Camel's exchange properties**, named in `ExchangePropertyKeys`: `CamelLoopIndex` and `CamelLoopSize`,
  `CamelMulticastIndex` and `CamelMulticastComplete`, `CamelAggregatedSize`, `CamelAggregatedCompletedBy` and
  `CamelAggregatedCorrelationKey`, `CamelRecipientListEndpoint`, and `CamelCorrelationId` on Split and Multicast copies,
  which the route span now reads as its `redb.correlation.id` tag.
  An aggregate's completion predicate is now evaluated on the arrival that reaches `completionSize` too. Packages: `redb.Route`.
- **Option groups**: an endpoint option marked `[OptionGroup]` is written `group.member=value` on the URI and as
  attributes of the same names in route XML, as Camel's prefixed options; an unknown member fails at start naming the
  group's members, and `[Sensitive]` members are masked. `EndpointOptions.BindableOptions` lists the options as the URI
  writes them. Packages: `redb.Route`.
- **The nested-lambda `Choice` branch, `OnWhen` and `RetryWhile` take an `IPredicate`.** `.Choice(c => c.When(Header("type").isEqualTo("order"), r => r.To(...)))` now compiles, as the one-argument `.When(IPredicate)` already did; an exception handler's `OnWhen(...)` and `RetryWhile(...)` take the same predicate form next to the lambda and the string. Packages: `redb.Route`.
- **`ConsumerStartRetry.UnhealthyOnRestarting` and `UnhealthyOnExhausted`**, Apache Camel's switches of the same names
  with Camel's defaults (`true`): an `Errored` route waiting for a start retry, or one no retry waits for any more, is
  Unhealthy; `false` reports that phase Degraded, so a broker that is down does not take the node out of readiness.
  `RouteContext.IsErroredRouteUnhealthy` tells a health check of its own the same. Packages: `redb.Route`.
- **AMQP 1.0 batch mode**: `batching=true` with `maxBatchMessages` (at most `credit`), `pollTimeoutMs` and
  `batchingIntervalMs` hands the route a `List<IMessage>`, accepted after the route and released on failure. A delivery
  with a reply-to is rejected from a batch; `disableReplyTo=true` (Apache Camel's name, single mode too) takes it
  without a reply. Packages: `redb.Route.Amqp`.
- **Service Bus batch mode**: `batching=true` with `maxBatchMessages`, `pollTimeoutMs` and `batchingIntervalMs` hands the
  route a `List<IMessage>` received with `ReceiveMessagesAsync`, completed after the route, abandoned (or dead-lettered with
  `autoDeadLetter`) on failure, its locks renewed while the route runs. Not with `enableSessions`. Packages: `redb.Route.AzureServiceBus`.
- **IBM MQ `temporaryModel`** names the model queue of the dynamic reply queue of request-reply (IBM MQ's `TEMPMODEL`),
  on `IbmMqConnectionFactory` and inline on the endpoint; the default stays `SYSTEM.DEFAULT.MODEL.QUEUE`. The IBM MQ
  developer image grants its `app` user `DEV.APP.MODEL.QUEUE`. Packages: `redb.Route.IbmMq`.
- **An agent run inside a transaction warns when it uses the in-memory conversation or tool idempotency store.** These
  stores do not roll back with the route, so a redelivered message may not call the tool again; the warning, logged
  once per route and connection factory, names both fixes: `AddRedbLlmStorage()`, or `llm:` outside `.Transacted()`. Packages: `redb.Route.Llm`.
- **MQTT `sessionExpiryInterval` and `maxReconnectDelay`**, as in Apache Camel's paho-mqtt5: how long the broker keeps the
  session after a disconnect (seconds, default 0: it ends with the connection, MQTT 5), and the longest pause before the
  consumer reconnects after a failed message (milliseconds, default 128000). Packages: `redb.Route.MqttNet`.
- **RabbitMQ batch consumer**: `batching=true` with `maxBatchMessages`, `pollTimeoutMs` and `batchingIntervalMs` hands the
  route a `List<IMessage>` per batch, settled once after the route, on `concurrentConsumers` workers. A delivery with a
  reply-to is rejected from a batch unless `disableReplyTo=true`, which also stops a single consumer from replying. Packages: `redb.Route.RabbitMQ`.
- **Redis stream batch mode**: `batching=true` on an `XREAD` or `XGROUP` consumer with `maxBatchMessages` (default
  `streamReadCount`), `pollTimeoutMs` and `batchingIntervalMs` hands the route a `List<IMessage>`; with a group it is
  acknowledged in one `XACK` after the route and stays pending on failure, for `streamClaimMinIdleMs` to claim again. Packages: `redb.Route.Redis`.
- **SQS batch consumer**: `batching=true` with `maxBatchMessages`, `pollTimeoutMs` and `batchingIntervalMs` hands the
  route a `List<IMessage>` per batch, collected over receives of up to 10 and deleted once after the route; a failed
  batch comes back by the visibility timeout and reaches the dead letter queue through the redrive policy. Packages: `redb.Route.Sqs`.

### Changed

- **`RouteHealthCheck` also reports the endpoints the routes send to.** One that knows it cannot send (a RabbitMQ
  endpoint whose broker blocks it under a memory or disk alarm, any endpoint at a high error rate) makes the result
  Degraded, never Unhealthy, and is listed under `endpoints` with its masked URI and reason. A readiness probe that
  fails on Degraded takes the node out of readiness while it lasts. Packages: `redb.Route`, `redb.Route.RabbitMQ`.
- **The "Compiled route" and "Endpoint started" log lines show a long endpoint URI in a short form.** A URI longer than
  120 characters (a SQL statement, a long query string) is cut at a parameter boundary, never inside a masked secret,
  and ends with `... [+N chars #hash]`, a hash of the whole masked URI that tells endpoints apart. With Debug on, the same
  lines carry the whole masked URI. `EndpointUri.ForLog` gives the same form for your own logs. Packages: `redb.Route`.
- **`AddComponents` registers a component whose constructor has only optional parameters** (such as `HttpComponent`),
  as the XML catalog already lists it: one rule for both. A scanned component it cannot create, for want of such a
  constructor or because the constructor throws, is now named in a warning instead of left out in silence. Packages: `redb.Route`.
- **Connector start and stop lines use the short URI form too**, as the "Compiled route" and "Endpoint started" lines
  already do: a URI longer than 120 characters is cut with `... [+N chars #hash]`, and the whole masked URI is on the
  same line when Debug is on. `EndpointUri.ForLog(uri, logger)` gives that choice to custom components. Packages: `redb.Route`, `redb.Route.Amqp`, `redb.Route.Elasticsearch`, `redb.Route.GenericFile`, `redb.Route.IbmMq`, `redb.Route.Ldap`, `redb.Route.RabbitMQ`, `redb.Route.Redis`, `redb.Route.S3`, `redb.Route.Sqs`.
- **`log:` `level=` takes Apache Camel's names and refuses any other.** `INFO`, `WARN` and `OFF` now mean Information,
  Warning and None, so `level=WARN` logs at Warning and `level=OFF` logs nothing (both logged at Information before);
  the .NET names work as before, in any case. An unknown name used to log at Information without a word; now it stops
  the route at start with a message listing the accepted names. Packages: `redb.Route`. Upgrade: [UPGRADING.md](UPGRADING.md#log-level-takes-the-camel-names-and-refuses-any-other).
- **An AS2 endpoint refuses to start with an `As2From` or `As2To` that is not an AS2 identifier.** Each must be 1 to 128
  printable ASCII characters (RFC 4130 §6.2); a non-ASCII or longer identifier is now a configuration error naming the
  setting, instead of reaching the partner as a header it cannot accept. Packages: `redb.Route.As2`.
- **An AS2 receiver answers a `required` receipt option it cannot honour with a failed MDN and does not process the
  message.** A `signed-receipt-protocol` other than `pkcs7-signature`, or `signed-receipt-micalg` with no algorithm
  usable here, marked `required`, now gets `failed/Failure: unsupported format` or `unsupported MIC-algorithms`
  (RFC 4130 §7.5.3). It used to be processed with the agreement's algorithm; `optional` still is. Packages: `redb.Route.As2`.
- **An AS2 receiver without a certificate of its own answers a `required` signed receipt with a failed MDN.** It used to
  process the message and send an unsigned receipt; it now answers `failed/Failure: unsupported format` and does not
  process it (RFC 4130 §7.5.3). An `optional` signed receipt is still processed with an unsigned MDN. Packages: `redb.Route.As2`.
- **The AS4 receiver refuses a security value in non-canonical base64 on every runtime.** A DigestValue, SignatureValue,
  CipherValue, BinarySecurityToken or KeyIdentifier whose last character has non-zero unused bits (`YR==` instead of
  `YQ==`) was accepted on .NET 10 and is refused on .NET 11; it is now refused on both, as XML Schema `base64Binary`
  requires, with the error code of any other malformed value there. Senders such as Domibus never write that form. Packages: `redb.Route.As4`.
- **An AS4 resend that arrives while the first copy is still in the route is answered 503, not with a receipt.** A
  receipt then would tell the sender the message arrived although the first copy could still fail. The sender gets the
  `rejectStatusCode` with `Retry-After` and no ebMS signal and resends on its retry schedule (Domibus does); a resend
  after the first copy succeeded still gets its very receipt. A claim never confirmed is taken over after the new
  `inFlightClaimTimeout` (10 minutes). Packages: `redb.Route.As4`.
- **Base64 credentials and WS-Security values must be canonical on every runtime.** A value whose last character has
  non-zero unused bits now gets 401 as an inbound HTTP Basic credential. In a SOAP signature it sets
  `redbSoap.signatureValid` to false. In an encrypted SOAP request it gets the `Security check failed` fault. .NET 10
  used to accept such a value; .NET 11 refuses it. Packages: `redb.Route.Http`, `redb.Route.Soap`.
- **IBM MQ consumer pauses after a backout**: in poll and batch modes the consumer waits `backoutDelay` milliseconds
  (default 1000) before it reads again, so a failed message no longer comes straight back; `backoutDelay=0` keeps the
  old behaviour. This option is redb's addition, not part of Apache Camel; listener mode is not affected. Packages: `redb.Route.IbmMq`.
- **`AddRedbRouteLlm()` registers an in-memory tool idempotency store.** Without `AddRedbLlmStorage()` a repeated tool
  call with the same key (conversation and tool-use id) now returns the stored output instead of running the tool
  again, within the process and for 24 hours after the first call completed; `AddRedbLlmStorage()` or a store of
  your own (`InMemoryToolIdempotencyStore` takes a ttl) still replaces it, in either call order. Packages: `redb.Route.Llm`. Upgrade: [UPGRADING.md](UPGRADING.md#an-agent-without-addredbllmstorage-deduplicates-tool-calls-in-the-process).
- **Telegram spans no longer carry the chat id.** The consumer span dropped `messaging.telegram.chat.id`; the send span
  dropped it and `messaging.destination.name`, which held the same value. A route that needs the chat id in its traces
  adds it with `.SpanTag("messaging.telegram.chat.id", Header(TelegramHeaders.ChatId), SpanTarget.Inbound)`. Packages: `redb.Route.Telegram`.
- **The `redb-route*` templates create a net10.0 project and no longer take `--framework`.** A module runs in the Tsak
  worker, which targets .NET 10, and a module built for a newer framework does not load there. Drop `--framework` from
  scripts that create these templates. Packages: `redb.Templates`. Upgrade: [UPGRADING.md](UPGRADING.md#net-10-and-net-11-only).
- **Microsoft dependencies move to the 10.0.15 servicing line.** Microsoft.Extensions.*, Microsoft.Data.Sqlite, System.Security.Cryptography.Xml / Pkcs and the ASP.NET Core packages are referenced at 10.0.15 (was 10.0.13). On .NET 11 System.Security.Cryptography.Xml / Pkcs are taken from the 11.0 line. An
  application that pins one of them lower raises its pin.
- **VS Code extension 0.2.31: completion and validation follow the 4.8.0 endpoint options.** The editor offers the
  new options (batch mode, reply-to, mail `searchTerm`, the AS2, AS4, RabbitMQ and MQTT additions) and marks the
  removed ones (`enableBatch`, `maxPollRecords`, `searchQuery` and the others in UPGRADING.md) as errors.
- **Route 4.8.0 is built on redb 4.8.0.** A route context that keeps state in redb (idempotent repository, aggregation,
  LLM storage) takes the redb 4.8.0 database upgrade at its first start; every node of one database moves to 4.8.0
  together, as the redb 4.8.0 upgrade notes describe.

### Fixed

- **A list body no longer goes out as its type name.** Kafka, RabbitMQ and IBM MQ producers send a list of `IMessage`
  element by element, each with its own body and headers (IBM MQ in one unit of work); Kafka also a plain list, as
  camel-kafka. RabbitMQ, IBM MQ and AMQP refuse a plain list, a request-reply producer refuses a list, and AMQP asks to `Split`. Packages: `redb.Route`, `redb.Route.Kafka`, `redb.Route.RabbitMQ`, `redb.Route.IbmMq`, `redb.Route.Amqp`.
- **An AS2 resend that arrives while the first copy is still in the route is no longer answered as a duplicate.** With
  an `idempotentRepository`, the partner now receives `503` with `Retry-After` and no MDN for such a copy, and resends it;
  the `processed/warning: duplicate-document` MDN goes only to a copy of a message whose processing was confirmed. Before,
  the copy got that MDN, and when the first copy then failed the document was lost. A claim left unconfirmed by a stopped
  node for longer than the new `inFlightClaimTimeout` (10 minutes) is taken over, so the resend is processed. Packages: `redb.Route.As2`.
- **Every redb store of `AddRedbLlmStorage()` called without an exchange opens a redb scope of its own per call**: the
  tool idempotency, eval run, approval, batch, conversation, knowledge, prompt template and tool result cache stores, as
  the cost budget store and the audit observer already did. They used the context's single `IRedbService`, so concurrent
  calls without an exchange (the eval runner saves without one; a host calling a store directly) shared one connection
  and the second was refused as concurrent use. Packages: `redb.Route.Llm`.

## Earlier versions

Earlier releases are archived by line in [changelog/](changelog/): [4.7.x](changelog/CHANGELOG-4.7.x.md), [4.6.x](changelog/CHANGELOG-4.6.x.md), [4.5.x](changelog/CHANGELOG-4.5.x.md), [4.4.x](changelog/CHANGELOG-4.4.x.md), [4.3.x](changelog/CHANGELOG-4.3.x.md), [4.2.x](changelog/CHANGELOG-4.2.x.md), [4.1.x](changelog/CHANGELOG-4.1.x.md), [4.0.x](changelog/CHANGELOG-4.0.x.md), [3.x](changelog/CHANGELOG-3.x.md), [2.x](changelog/CHANGELOG-2.x.md), [1.x](changelog/CHANGELOG-1.x.md).

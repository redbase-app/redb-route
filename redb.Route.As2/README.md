# redb.Route.As2

> Documentation and articles: <https://redbase.app>

**AS2 (RFC 4130) B2B/EDI transport for the [redb.Route](../redb.Route) integration framework.** Exchange business
documents with trading partners over HTTP(S) as signed and encrypted S/MIME messages, confirmed by MDN receipts:
the protocol retail, logistics and EDI networks run on.

Schemes: `as2` (HTTP), `as2s` (HTTPS).

- **Send** (`.To(...)`): compress, sign and encrypt a payload, POST it to the partner, verify the MDN.
- **Receive** (`.From(...)`): host an AS2 server that checks who sent the message, decrypts and verifies it, hands the
  document to your route and answers with the MDN the sender asked for.
- **Asynchronous MDN** in both roles, **signed MDN**, **duplicate detection**, bounded request and response sizes.

Crypto is **MimeKit** (Bouncy Castle underneath), the foundation Apache camel-as2, OpenAS2 and Mendelson interoperate
on. Interop is tested in both directions against a live **OpenAS2 4.9.0** (see [TESTING.md](TESTING.md)).

---

## Install and register

```csharp
services.AddRedbRoute(route =>
{
    route.Services.AddRedbRouteAs2();
    route.AddRouteBuilder<MyRoutes>();
});
```

`AddRedbRouteAs2()` registers the `as2` and `as2s` schemes and shares one Kestrel receive server with every other
HTTP-based connector in the process (`redb.Route.Http.Hosting`): an HTTP route and an AS2 route on one port do not
fight over it.

---

## The agreement: `As2ConnectionFactory`

A trading partnership is certificates, AS2 identifiers and an agreed profile. Register it once by name; endpoints
name it with `.ConnectionFactory("name")`, so no certificate or password lives in a URI.

```csharp
context.AddToRegistry("walmart", new As2ConnectionFactory
{
    OurCertificate     = ourPfx,       // our certificate WITH its private key: signs what we send, decrypts what we receive
    PartnerCertificate = theirCer,     // the partner's public certificate: encrypts for it, verifies its signatures
    As2From = "OUR-AS2-ID",            // us: AS2-From on send, the AS2-To we accept on receive
    As2To   = "WALMART-AS2-ID",        // them: AS2-To on send, the AS2-From we accept on receive
    PartnerUrl = "https://partner.example.com/as2",

    Sign = true, Encrypt = true, Compress = false,
    SignAlg = "sha-256", EncryptAlg = "aes-128-cbc",
    MdnMode = As2MdnMode.Sync, SignedMdn = true, RequireValidMdn = true,
});
```

| Property | Default | Meaning |
|---|---|---|
| `OurCertificate` | none | Our S/MIME certificate with its private key. Required when anything is signed or encrypted, or a signed MDN is agreed. |
| `PartnerCertificate` | none | The partner's certificate. Required in the same cases. It is **pinned**: a signature is accepted only when made by this certificate, not merely by a valid one. |
| `As2From` / `As2To` | required | Our and the partner's AS2 identifiers (RFC 4130 §6.2): 1 to 128 printable ASCII characters, checked when the endpoint starts. Written as they are, or in double quotes when one is not an atom (a space, `"` or `\`). |
| `PartnerUrl` | from the send URI | Where the producer POSTs. If both the factory and the send URI name one, they must be the same. |
| `Sign` / `Encrypt` / `Compress` | `true` / `true` / `false` | What we do on send, and what we require on receive (an unsigned or unencrypted message where the agreement requires it is refused). |
| `SignAlg` | `sha-256` | Signature digest, and the MIC algorithm. |
| `EncryptAlg` | `aes-128-cbc` | Content encryption. |
| `AllowLegacyAlgorithms` | `false` | Permits `sha-1` and `3des`. Without it they are refused when the endpoint starts. |
| `MdnMode` | `Sync` | Send: which MDN we ask for. Receive: `Async` permits posting receipts to the address the sender names, `None` never sends an MDN. |
| `SignedMdn` | `true` | Send: ask for a signed MDN (as `required`), and do not count an unsigned one as a confirmation. |
| `RequireValidMdn` | `false` | Send: a transfer the MDN does not confirm fails the exchange (sync) or the receipt is refused (async, see below). |
| `AsyncMdnUrl` | none | Send, async: the URL the partner posts our receipt to (your `As2.ReceiveMdn` endpoint). |
| `AsyncMdnAllowedHosts` | empty | Receive, async: the hosts a receipt may be posted to. Required when a receive endpoint's `MdnMode` is `Async`. |
| `SslCertPath` / `SslCertPassword` | none | The TLS certificate of the receive server (not the S/MIME key). The password is `[Sensitive]`. |

**Checked at start.** Every endpoint that names a factory checks it when it starts (`As2ConnectionFactory.Validate`):
identifiers present, algorithms supported and not legacy unless allowed, our certificate present with its private key
and the partner's certificate present wherever something is signed or encrypted, URLs absolute `http(s)`. A send
endpoint also needs a partner URL, and `AsyncMdnUrl` for async; an async receive endpoint needs `AsyncMdnAllowedHosts`.
A broken agreement stops the route from starting; it never answers a partner's first message with an error.

**One source.** When an endpoint names a factory, the factory is the whole agreement: agreement options on the URI
(`sign`, `signAlg`, `mdnMode`, `as2From`, `asyncMdnAllowedHosts`, ...) are refused, naming the parameters. Without a
factory the inline URI options are the agreement; they carry no certificates, so that is only for an agreement that
neither signs nor encrypts.

---

## Sending (producer)

```csharp
From("direct://outbound")
    .To(As2.Send("https://partner.example.com/as2").ConnectionFactory("walmart"));
```

The producer compresses (if agreed), signs, encrypts and POSTs the document, with `AS2-From`, `AS2-To`, a fresh
`Message-ID` and, unless `MdnMode` is `None`, `Disposition-Notification-To`. With `SignedMdn` it asks for
`signed-receipt-protocol=required, pkcs7-signature; signed-receipt-micalg=required, <SignAlg>`. Our and the partner's
certificates must be within their validity period, or the send fails before anything is posted.

The sent `Message-ID` and MIC are on `exchange.In` (`Message-ID`, `redbAs2.mic`, `redbAs2.micalg`). A synchronous MDN
is read (at most `maxResponseBodySize` bytes), its signature verified against the pinned partner certificate, and its
`Received-Content-MIC` compared with ours. The verdict lands on `exchange.Out`:

| Header on `exchange.Out` | Meaning |
|---|---|
| `redbAs2.mdnConfirmed` | `true` only when the disposition is positive, the MIC matched, and the signature is valid where `SignedMdn` is agreed. **The one to branch on.** |
| `redbAs2.mdnMicStatus` | `matched`, `mismatch`, `absent` (the MDN carries no MIC) or `unknown` (nothing to compare with) |
| `redbAs2.mdnMicMatch` | `true` only for `matched` |
| `redbAs2.signatureValid` | the MDN was signed and the signature verified |
| `redbAs2.mdnDisposition` | the raw `Disposition`, e.g. `automatic-action/MDN-sent-automatically; processed` |

```csharp
From("direct://outbound")
    .To(As2.Send("https://partner/as2").ConnectionFactory("walmart"))
    .Choice()
        .When(e => e.Out!.GetHeader<bool>(As2Headers.MdnConfirmed))
            .Log("delivered and verified")
        .Otherwise()
            .To("direct://delivery-alert");
```

Without `RequireValidMdn` an unconfirmed MDN is logged and left to the route; with it, the exchange fails and the
route's error handling takes over. A missing MIC is never a match (RFC 4130 requires one in every MDN).

What the MIC is computed over, on send and on receive (RFC 4130 §7.3.1, RFC 5402 §4):

| Message | MIC over |
|---|---|
| signed (compressed before or after signing, encrypted or not) | the part that was signed, with its MIME headers |
| unsigned, encrypted (compressed or not) | the uncompressed part with its MIME headers |
| unsigned, not encrypted (compressed or plain) | the content alone |

OpenAS2 4.9.0 computes the same, measured on the interop stand: encrypted only, over the decrypted part with its
headers; compressed and encrypted, over the uncompressed part with its headers; compressed only, over the content
alone. RFC 5402 §4.3 would hash a compressed unencrypted message with its headers; neither side does, as RFC 4130
§7.3.1 has it for a message that is neither signed nor encrypted.

Exchange headers are bridged onto the request, except redb metadata (`redbAs2.*`), the AS2 and MIME headers the
connector sets itself, hop-by-hop headers, `Host`, and credentials (`Authorization`, `Proxy-Authorization`,
`Cookie`, `Set-Cookie`): a token from an inbound caller or an internal service never reaches the partner.

---

## Receiving (consumer / AS2 server)

```csharp
From(As2.Receive("/inbound/orders").Host("0.0.0.0").Port(4080).ConnectionFactory("walmart"))
    .Unmarshal(...)                 // your EDI parsing
    .To("direct://process-order");
```

What happens to a request, in order:

1. **Size.** A body over `maxRequestBodySize` (100 MB by default) is answered `413` before it is read.
2. **Who.** `AS2-From` must be the partner's identifier and `AS2-To` ours (case-sensitive, a quoted-string is
   unquoted, RFC 4130 §6.2). Then **the receipt**: a `Disposition-Notification-Options` parameter marked `required`
   that this receiver cannot honour (a protocol other than `pkcs7-signature`, `pkcs7-signature` while the agreement
   has no `OurCertificate`, or no MIC algorithm usable here) is
   answered with an unsigned `failed/Failure: unsupported format` or `failed/Failure: unsupported MIC-algorithms` MDN,
   and the message is not processed (RFC 4130 §7.5.3).
3. **Decrypt** with `OurCertificate`, **verify** the signature against the pinned `PartnerCertificate` (which must be
   within its validity period), **decompress** (up to `maxDecompressedSize`, the body limit by default; past it the
   message is refused with `decompression-failed`).
4. **Policy.** A message not signed or not encrypted where the agreement requires it is refused.
5. **Duplicates** (with `idempotentRepository`): a `Message-ID` processed before is answered and not delivered.
6. **Route.** The decrypted document is the body; its content type is `Message.ContentType` (e.g. `application/edi-x12`).
7. **MDN**, as the request asked (below).

A refused message never reaches the route. Its MDN carries the RFC 4130 §7.4.3 code (`authentication-failed`,
`decryption-failed`, `decompression-failed`, `insufficient-message-security`, `unexpected-processing-error`) and a
fixed text with a reference (the request's trace identifier); the detail is in our log under that reference, never in
the MDN.

| Header on the received exchange | Meaning |
|---|---|
| `redbAs2.signatureValid` | `true` only when the message was signed and the signature verified; `false` for an unsigned one |
| `redbAs2.mic` / `redbAs2.micalg` | the MIC returned in the MDN, and its algorithm |
| `redbAs2.remoteAddress` | the sender's IP |
| `redbAs2.partner` | the connection-factory name |

The request's own headers (`AS2-From`, `AS2-To`, `Message-ID`, `Subject`, `Disposition-Notification-*`, your partner's
business headers) are copied verbatim, except the S/MIME wrapper's MIME headers, hop-by-hop headers and the hop's
credentials (`Authorization`, `Proxy-Authorization`, `Cookie`). A principal the host resolved is on the exchange
(`ExchangePrincipal`).

### The MDN the receiver returns

- **Only when asked**: no `Disposition-Notification-To`, no MDN (the answer is an empty `200`). `MdnMode = None` never
  sends one.
- **Signed when asked**: when `Disposition-Notification-Options` asks for `pkcs7-signature`, signed with
  `OurCertificate`.
- **With the requested MIC algorithm**: the first `signed-receipt-micalg` usable here (legacy only when allowed) is the
  algorithm of the MIC and of the MDN signature; if none is and the parameter is `optional`, the agreement's
  `SignAlg`, with a warning in the log (`required`: see step 2 above).
- **Synchronous** in the response, unless the request names a `Receipt-Delivery-Option` and all of these hold, in
  which case it is posted there: the message **authenticated** (identifiers matched and, where signing is agreed, the
  signature verified), the agreement's `MdnMode` is `Async`, and the URL is absolute `http(s)`, without user
  information, to a host in `AsyncMdnAllowedHosts`. Anything else is logged and the MDN goes in the response: an
  unauthenticated caller cannot make us POST, least of all a receipt signed by our key, to an address of its choosing.
  The asynchronous MDN is posted after the `200`, outside the request, bounded by `timeout`, counted by the stop drain.
- **Bounded.** A message that asks for an asynchronous MDN takes a slot of the receiver's pool (`asyncMdnPoolSize`, 20)
  when it is admitted, before any work, and keeps it until its receipt is posted. With every slot taken it is refused
  with `rejectStatusCode` (503) and `Retry-After` (`retryAfterSeconds`, 30), and the partner resends it later: RFC 4130
  §7 puts the response before the MDN, so the receiver cannot post the receipt in the caller's place. A post is tried
  `asyncMdnAttempts` times (3), again after a connection failure, a timeout, 408, 429 or a 5xx answer, waiting
  `asyncMdnRetryDelay` (5000 ms) doubled for each retry, with the same `Message-ID`; another 4xx is not tried again. A
  receipt given up is logged as an error and counted in `redb.route.as2.mdn.async_failed`; a refusal in
  `redb.route.as2.mdn.async_rejected`.

### Duplicates

A partner that did not see our answer sends the document again with the same `Message-ID`. Name an
`IIdempotentRepository` and the resend is answered with a positive MDN,
`processed/warning: duplicate-document`, and the same MIC, and is not delivered again:

```csharp
context.AddIdempotentRepository("as2-walmart", new InMemoryIdempotentRepository());   // or a durable one
From(As2.Receive("/inbound/orders").Port(4080).ConnectionFactory("walmart").IdempotentRepository("as2-walmart"))
```

The id is claimed only after the message authenticated (a forged copy cannot burn the id of the real one) and released
when the route fails, so the partner's resend is then delivered. A copy that arrives while the first one is still in the
route is not a duplicate yet: it is answered `rejectStatusCode` (503) with `Retry-After`, without an MDN, and the partner
resends it. A claim never confirmed and older than `inFlightClaimTimeout` (10 minutes) was left by a stopped node; it is
taken over and the message processed. A takeover is at-least-once: a holder still working past the timeout may see
the document delivered once more, so set `inFlightClaimTimeout` above the longest time the route takes. That holder
then confirms or releases only its own claim, by the claim id `IIdempotentRepository.Lease` handed it, and logs a
warning; the new holder's claim stays. Telling the two apart needs a repository that keeps the confirmed state and
overrides `IIdempotentRepository.Lease`: the redb, SQL and in-memory ones do; with any other every held id is a
duplicate, as before. The repository decides whether ids survive a restart and are shared across nodes; give the
endpoint one of its own. Without a repository every copy is delivered: the route
can still use `.IdempotentConsumer(e => e.In.GetHeader<string>(As2Headers.MessageId))`.

### Receiving over TLS

Two certificates, not interchangeable: `OurCertificate` is the S/MIME key of the **message**; this one secures the
**connection**.

```csharp
From(As2.Receive("/inbound/orders").Host("0.0.0.0").Port(4443)
        .Tls("/certs/as2-server.pfx", "password")
        .ConnectionFactory("walmart"))

// or keep the password in the registry
context.AddToRegistry("walmart", new As2ConnectionFactory { /* ... */ SslCertPath = "/certs/as2-server.pfx", SslCertPassword = secret });
From(As2.Receive("/inbound/orders").Port(4443).Tls().ConnectionFactory("walmart"))
```

The certificate may also come from the host (`AddRedbRouteHttpHosting(o => o.Tls.DefaultCertificatePath = ...)`). A
TLS receiver that finds none **refuses to bind**; it never opens a plaintext port behind an `https://` URL.

---

## Asynchronous MDN

```csharp
// Send side of the agreement
MdnMode = As2MdnMode.Async,
AsyncMdnUrl = "https://our-host:4081/as2/mdn",

// Routes
From("direct://outbound")
    .To(As2.Send("https://partner/as2").ConnectionFactory("walmart"));

From(As2.ReceiveMdn("/as2/mdn").Host("0.0.0.0").Port(4081).ConnectionFactory("walmart"))
    .Process(e =>
    {
        var original  = e.In.GetHeader<string>(As2Headers.MessageId);      // Original-Message-ID
        var confirmed = e.In.GetHeader<bool>(As2Headers.MdnConfirmed);
    });
```

The producer records the sent `Message-ID` and MIC and returns; the verdict arrives later as its own exchange on the
`ReceiveMdn` route, with the same headers as a synchronous MDN (`mdnConfirmed`, `mdnMicStatus`, `mdnMicMatch`,
`signatureValid`, `mdnDisposition`) plus `remoteAddress` and `partner`.

- An MDN for a message nobody waits for (no `Original-Message-ID`, sent before a restart, older than the 30-minute
  correlation window, or sent from another node: the record is in memory) has `mdnMicStatus = unknown` and is not a
  confirmation.
- Where `SignedMdn` is agreed, an unsigned or foreign-signed MDN is not a confirmation and does not end the wait, so
  the partner's genuine receipt still finds the message. With `RequireValidMdn` as well, it is refused (`400`) and not
  delivered.
- A negative MDN from the partner is delivered, unconfirmed: the route must learn that the transfer failed.
- The receiver has the message receiver's lifecycle: stop drain, `maxConcurrentRequests`, `maxRequestBodySize`, a
  `Consumer` span.

---

## Algorithms

| Knob | Values |
|---|---|
| `SignAlg` | `sha-256` (default), `sha-384`, `sha-512`; `sha-1` **legacy**, only with `AllowLegacyAlgorithms` |
| `EncryptAlg` | `aes-128-cbc` (default), `aes-192-cbc`, `aes-256-cbc`; `3des` **legacy** (SWEET32), only with `AllowLegacyAlgorithms` |
| `Compress` | `true` / `false` (RFC 3274) |

AES-GCM is not supported. An unsupported or unallowed algorithm stops the endpoint from starting.

---

## Endpoint options

| Option | Side | Default | Meaning |
|---|---|---|---|
| `connectionFactory` | both | none | The agreement (above). |
| `host` / `port` | receive | `0.0.0.0` / `4080` | Where the receive server listens. |
| `mode` | receive | `message` | `mdn` for an asynchronous-MDN receiver (`As2.ReceiveMdn`). |
| `useTls`, `sslCertPath`, `sslCertPassword` | receive | off | TLS of the receive server; the `as2s` scheme sets `useTls`. |
| `maxRequestBodySize` | receive | 100 MB | Larger requests are answered 413 before they are read. |
| `maxDecompressedSize` | receive | `maxRequestBodySize` | A compressed message inflating past this is refused with `decompression-failed`. |
| `maxConcurrentRequests`, `requestQueueLimit`, `rejectStatusCode`, `retryAfterSeconds` | receive | `32`, `32`, `503`, `30` | Admission limit, below; the status and `Retry-After` also answer a message refused for want of an asynchronous MDN slot. |
| `asyncMdnPoolSize`, `asyncMdnAttempts`, `asyncMdnRetryDelay` | receive | `20`, `3`, `5000` ms | Asynchronous MDNs handled at once, posts per receipt, first retry delay (doubled each time). |
| `idempotentRepository`, `inFlightClaimTimeout` | receive | none, 600000 ms | Duplicate detection and the age of an abandoned claim, above. |
| `streamBody` | receive | `false` | The body is the spooled payload as a `Stream` (closed with the exchange) instead of `byte[]`. |
| `timeout` | both | 30000 ms | The outgoing POST: the message on send, the asynchronous MDN on receive. |
| `maxResponseBodySize` | send | 4 MB | The synchronous MDN is read up to this; larger fails the send without reading it. |

The fluent builder has the same knobs: `.Host()`, `.Port()`, `.Tls()`, `.ConnectionFactory()`,
`.MaxRequestBodySize()`, `.MaxDecompressedSize()`, `.MaxResponseBodySize()`, `.IdempotentRepository()`, `.InFlightClaimTimeout()`, `.StreamBody()`, `.MaxConcurrentRequests()`,
`.RejectStatusCode()`, `.RetryAfterSeconds()`, `.AsyncMdnPoolSize()`, `.AsyncMdnRetry()`. The URI form:

```
as2:/inbound/orders?host=0.0.0.0&port=4080&connectionFactory=walmart      # receive server
as2:/as2/mdn?host=0.0.0.0&port=4081&mode=mdn&connectionFactory=walmart     # async-MDN receiver
as2s://partner.example.com/as2?connectionFactory=walmart                   # producer (https => as2s)
```

The receive path is kept whole (its first segment is not taken for a host). Passwords are `[Sensitive]` and redacted
from logs; an unknown parameter is refused with the nearest option name.

### Admission limit

Kestrel runs as many handlers as requests arrive. `maxConcurrentRequests` caps the concurrent pipeline executions of an
endpoint; the overflow beyond `requestQueueLimit` waiting requests is shed with `rejectStatusCode` and `Retry-After`
before any MIME or crypto work (AS2 partners retry on their own). A shed request is counted in `Rejected`, not in
`MessagesIn` or `Errors`. The limit is per endpoint; for "slow down, do not drop" use `.Threads(n)` in the route.

By default the receiver runs 32 requests at once and lets 32 more wait (`maxConcurrentRequests=32`,
`requestQueueLimit=32`); the 65th request of a burst is refused and resent by the partner. Each admitted request may
hold its payload in memory (a `byte[]` up to `maxRequestBodySize` without `streamBody`) besides the S/MIME work, so
the default bounds the payloads held at 32 x `maxRequestBodySize` (3.2 GB at the 100 MB default; lower
`maxRequestBodySize` or use `streamBody` to bring it down). `maxConcurrentRequests=0` admits every request at once,
without limit, as the HTTP consumer does. A `maxConcurrentRequests` without `requestQueueLimit` keeps the queue of 32;
`requestQueueLimit=0` refuses at once instead of waiting.

---

## Cross-cutting

Statistics and health (`IEndpointStatistics`, visible in the Tsak dashboard), and distributed tracing on the core's
transport contract: the producer opens a `"{partner AS2 id} send"` Client span and writes its context to the request
(replacing a `traceparent` bridged from the exchange); the message and MDN receivers open `"{path} receive"` Consumer
spans whose parent is the host's request span when the application traces ASP.NET Core, else the sender's
`traceparent`, else a root, with the sender's baggage put back. A refused message, a failed route or a failed send
marks the span an error; `EnableTelemetry=false` opens none. Stopping a receive route waits for the messages
and asynchronous MDNs already in flight, and cancels them when the drain times out.

---

## Headers

The producer sends the exchange's own headers as HTTP headers of the message, except the MIME, AS2 and hop-by-hop
fields it sets itself, `Host`, and the credentials of another hop (`Authorization`, `Cookie`, `Set-Cookie`). The
receiver takes the request headers, except the pseudo-headers, the S/MIME wrapper and hop-by-hop fields and the
credentials that authenticated the hop.

`headerFilterStrategy=#name` names an `IHeaderFilterStrategy` in the registry that decides, within those limits,
which headers cross, as in Apache Camel. It replaces the default, `As2HeaderFilterStrategy` (keeps `redbAs2.*` back),
entirely; derive from that class to add to it. The excluded fields above stay excluded whatever the strategy says.

```csharp
ctx.AddToRegistry("correlationOnly", new DefaultHeaderFilterStrategy
{
    OutFilter = ["Correlation-ID"],
    FilterOnMatch = false,   // a whitelist: only the listed headers go out
});
// as2://partner.example/as2?connectionFactory=acme&headerFilterStrategy=#correlationOnly
```

---

## Limits and known gaps

- **Revocation** of certificates (CRL/OCSP) is not checked, nor is the chain: the pin is the trust. Validity periods
  are checked.
- **Correlation** of asynchronous MDNs is in memory, per process, for 30 minutes.
- **Spooling.** The request, each decrypted and decompressed stage and the payload go through the core stream cache
  (`StreamCaching` options: memory up to the threshold, 128 KB by default, then a temporary file), as in the AS4
  receiver. What MimeKit and Bouncy Castle buffer inside one decryption step is theirs; `byte[]` bodies (without
  `streamBody`) are the payload in memory by definition.
- `AS2-Version` is not negotiated (we speak 1.2). AS2 Restart (resuming a partial transfer) and multiple attachments
  (RFC 6362) are not supported.

---

## Tested on

- **141 tests** per target framework: crypto round-trips over the algorithm matrix, loopback over a live
  Kestrel (sync, async and signed MDN, spans, statistics, principal), the security checks above (forged signatures,
  foreign identifiers, receipt-URL traps, unsigned receipts, expired certificates), limits and drain, duplicates.
- **Interop against OpenAS2 4.9.0** (Docker), both directions, synchronous and asynchronous MDN: our signed and encrypted message accepted by OpenAS2
  with a positive signed MDN whose MIC we verify; OpenAS2's message received, decrypted, verified and routed, and our
  MDN accepted by OpenAS2, which checks our MIC on the asynchronous path. See [TESTING.md](TESTING.md).

Design notes and the review this version answers are in `../../docs/as2`.

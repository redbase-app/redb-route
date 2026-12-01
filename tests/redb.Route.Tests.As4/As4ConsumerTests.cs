using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml;
using redb.Route.Abstractions;
using redb.Route.As4;
using redb.Route.As4.Messaging;
using redb.Route.As4.Mime;
using redb.Route.As4.Security;
using redb.Route.Components;
using redb.Route.Core;
using redb.Route.Processors;
using As4Dsl = redb.Route.As4.Fluent.As4;

namespace redb.Route.Tests.As4;

/// <summary>
/// Ф4: the AS4 receiver on the shared Kestrel host. Loopback (our producer → our consumer) proves the whole
/// round trip and the receipt; raw requests prove every refusal answers with its ebMS code, the partner never
/// reads the text of one of our exceptions, and a failed unit of work — rollback-only included — is never
/// acknowledged with a receipt.
/// </summary>
public class As4ConsumerTests
{
    private static readonly X509Certificate2 NodeA = As4TestMessages.KeyPair("CN=a.as4.test");
    private static readonly X509Certificate2 NodeB = As4TestMessages.KeyPair("CN=b.as4.test");
    private static readonly X509Certificate2 Stranger = As4TestMessages.KeyPair("CN=stranger.as4.test");
    private const string Payload = "<invoice xmlns=\"urn:example\"><total>42</total></invoice>";

    // ── Start ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ListenerThatFailedToStart_LeavesNothingBehind_SoAManualStartRegistersOnce()
    {
        var calls = 0;
        var port = global::redb.Route.Tests.Shared.TestPorts.Next();
        // No background retry: the route is started by hand once the port is free.
        var engine = new redb.Route.Configuration.RouteEngineOptions
        {
            ShutdownTimeout = TimeSpan.FromSeconds(2),
            ConsumerStartRetry = new redb.Route.Configuration.ConsumerStartRetryOptions { Enabled = false },
        };

        var squatter = new System.Net.Sockets.TcpListener(IPAddress.Loopback, port);
        squatter.Start();
        Stand stand;
        try
        {
            stand = await Stand.StartAsync(_ => { Interlocked.Increment(ref calls); return Task.CompletedTask; },
                engine: engine, port: port);
            stand.Status.Should().Be(RouteStatus.Errored, "the port is taken");
        }
        finally
        {
            squatter.Stop();
        }

        await using (stand)
        {
            await stand.StartRoute();
            stand.Status.Should().Be(RouteStatus.Started);

            var exchange = NewExchange();
            await stand.Send(exchange);
            exchange.Out!.GetHeader<bool>(As4Headers.ReceiptValid).Should().BeTrue();
            Volatile.Read(ref calls).Should().Be(1, "one registration of the route, not one per start");

            await stand.Stop();
            var stopped = () => stand.PostBytes("text/plain", [1]);
            await stopped.Should().ThrowAsync<HttpRequestException>("the stopped receiver gives the port back");
        }
    }

    // ── Loopback ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Loopback_DeliversThePayloadAndHeaders_AndTheSenderGetsAVerifiedReceipt()
    {
        IExchange? received = null;
        await using var stand = await Stand.StartAsync(e => { received = e; return Task.CompletedTask; });

        var exchange = NewExchange();
        await stand.Send(exchange);

        exchange.Out!.GetHeader<bool>(As4Headers.ReceiptValid).Should().BeTrue();
        received.Should().NotBeNull();
        Encoding.UTF8.GetString((byte[])received!.In.Body!).Should().Be(Payload);
        received.In.ContentType.Should().Be("text/xml");
        received.In.GetHeader<string>(As4Headers.Partner).Should().Be("a");
        received.In.GetHeader<string>(As4Headers.MessageId).Should().Be(exchange.In.GetHeader<string>(As4Headers.MessageId));
        received.In.GetHeader<string>(As4Headers.FromPartyId).Should().Be("urn:redb:a");
        received.In.GetHeader<string>(As4Headers.Action).Should().Be("Submit");
        received.In.GetHeader<string>(As4Headers.OriginalSender).Should().Be("C1");
        received.In.GetHeader<bool>(As4Headers.SignatureValid).Should().BeTrue();
        received.In.GetHeader<string>(As4Headers.SignerThumbprint).Should().Be(NodeA.Thumbprint);
    }

    [Fact]
    public async Task Principal_IsTheEnvelopeSigner_WithTheAgreementItAuthenticated()
    {
        // docs/as4/09 No. 10, as camel-cxf with WSS4J: the principal comes from the signature.
        System.Security.Claims.ClaimsPrincipal? principal = null;
        await using var stand = await Stand.StartAsync(e => { principal = ExchangePrincipal.Get(e); return Task.CompletedTask; });

        await stand.Send(NewExchange());

        var identity = principal!.Identities.First();
        identity.AuthenticationType.Should().Be(As4AuthenticationTypes.Signature);
        identity.IsAuthenticated.Should().BeTrue();
        identity.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value.Should().Be("a");
        identity.FindFirst(System.Security.Claims.ClaimTypes.Thumbprint)!.Value.Should().Be(NodeA.Thumbprint);
        identity.FindFirst(System.Security.Claims.ClaimTypes.Name)!.Value.Should().Be(NodeA.Subject);
        principal.Identities.Should().NotContain(i => i.AuthenticationType == As4AuthenticationTypes.ClientCertificate, "no TLS here");
    }

    [Fact]
    public async Task RouteFailure_IsAnsweredWithOther_WithoutTheExceptionText()
    {
        await using var stand = await Stand.StartAsync(_ => throw new InvalidOperationException(@"cannot open C:\secret\ledger.db"));

        var act = () => stand.Send(NewExchange());

        var error = (await act.Should().ThrowAsync<As4ErrorSignalException>()).Which;
        error.ErrorCode.Should().Be("EBMS:0004");
        error.Description.Should().NotContain("secret").And.NotContain("ledger");
        error.ErrorDetail.Should().StartWith("ref: ");
    }

    [Fact]
    public async Task RollbackOnly_IsNotAcknowledged()
    {
        await using var stand = await Stand.StartAsync(e => { e.MarkRollbackOnly(); return Task.CompletedTask; });

        var act = () => stand.Send(NewExchange());

        (await act.Should().ThrowAsync<As4ErrorSignalException>()).Which.ErrorCode.Should().Be("EBMS:0004");
    }

    [Fact]
    public async Task MalformedRequest_IsAnsweredWithValueInconsistent_AndItsOwnText()
    {
        await using var stand = await Stand.StartAsync(_ => throw new MalformedRequestException("element 'total' is not a number"));

        var act = () => stand.Send(NewExchange());

        var error = (await act.Should().ThrowAsync<As4ErrorSignalException>()).Which;
        error.ErrorCode.Should().Be("EBMS:0003");
        error.Description.Should().Be("element 'total' is not a number");
    }

    [Fact]
    public async Task UnknownSender_IsValueNotRecognized()
    {
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask);

        var act = () => stand.Send(NewExchange(), from: "c");

        (await act.Should().ThrowAsync<As4ErrorSignalException>()).Which.ErrorCode.Should().Be("EBMS:0001");
    }

    // ── Duplicate detection (Ф5) ─────────────────────────────────────────────

    [Fact]
    public async Task Resend_OfADeliveredMessage_GetsAReceiptAgain_AndIsNotDeliveredTwice()
    {
        var deliveries = 0;
        var duplicates = new InMemoryIdempotentRepository();
        await using var stand = await Stand.StartAsync(_ => { Interlocked.Increment(ref deliveries); return Task.CompletedTask; }, duplicates);
        var (message, messageId) = SecuredRawMessage();

        var first = await stand.PostRaw(message);
        var second = await stand.PostRaw(message);

        first.Should().Be((HttpStatusCode.OK, (string?)null, true));
        second.Should().Be((HttpStatusCode.OK, (string?)null, true));
        deliveries.Should().Be(1);
        (await duplicates.Contains(messageId)).Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resend_OfADeliveredMessage_GetsTheVeryReceiptOfTheOriginal(bool payloadList)
    {
        // AS4_CP_TA63: the same receipt, not a new one for the same message (its own id, time and signature).
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask, payloadList: payloadList);
        var (message, _) = SecuredRawMessage();

        using var first = await stand.PostBytes(message.ContentType, message.Body);
        using var second = await stand.PostBytes(message.ContentType, message.Body);

        second.Content.Headers.ContentType!.ToString().Should().Be(first.Content.Headers.ContentType!.ToString());
        (await second.Content.ReadAsByteArrayAsync()).Should().Equal(await first.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Resend_UnderAnotherAgreementOfTheSameParty_GetsTheReceiptOfTheOriginal()
    {
        // AS4_CP_TA63: the test driver resends the message id under another action, so another agreement with the same
        // party matches it. It is still the same message of the same sender.
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask, receiver: node =>
        {
            var first = node.Partners.Single();
            node.Partners.Add(new As4Partner
            {
                Name = first.Name + "-other", PartyId = first.PartyId, Service = first.Service, Action = "Other",
                PartnerSigningCertificates = { first.PartnerSigningCertificates.Single() },
                PartnerEncryptionCertificate = first.PartnerEncryptionCertificate,
            });
        });
        var messageId = Guid.NewGuid().ToString("N") + "@a.example";
        var (original, _) = SecuredRawMessage(messageId, action: "Submit");
        var (resend, _) = SecuredRawMessage(messageId, action: "Other");
        original.Body.Should().NotEqual(resend.Body, "the resend is another transmission");

        using var first = await stand.PostBytes(original.ContentType, original.Body);
        using var second = await stand.PostBytes(resend.ContentType, resend.Body);

        (await second.Content.ReadAsByteArrayAsync()).Should().Equal(await first.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Resend_WhileTheFirstCopyIsStillInTheRoute_IsRefusedAsBusy_AndDeliveredAfterTheFirstFails()
    {
        // The first copy fails after the resend arrived: a receipt for the resend would have told the sender the message
        // arrived, and the release of the first claim would have lost it. Refused with 503 and no ebMS signal, the sender
        // resends (Domibus does, at its P-Mode retry interval).
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var deliveries = 0;
        await using var stand = await Stand.StartAsync(async _ =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                entered.TrySetResult();
                await release.Task;
                throw new InvalidOperationException("the route is down");
            }
            Interlocked.Increment(ref deliveries);
        });
        var (message, _) = SecuredRawMessage();

        var first = stand.PostRaw(message);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using (var resend = await stand.PostBytes(message.ContentType, message.Body))
        {
            resend.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            resend.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(1), "retryAfterSeconds, default 1");
            (await resend.Content.ReadAsByteArrayAsync()).Should().BeEmpty("no ebMS signal: nothing was decided about the message");
        }

        release.SetResult();
        (await first).ErrorCode.Should().Be("EBMS:0004");

        (await stand.PostRaw(message)).Receipt.Should().BeTrue("the failed copy released its claim, so the resend is delivered");
        deliveries.Should().Be(1);
    }

    [Fact]
    public async Task Resend_WhileTheFirstCopyIsStillInTheRoute_GetsTheReceiptOfTheOriginal_OnceItIsConfirmed()
    {
        // AS4_CP_TA63 still holds for the resend that comes after the refusal: the very receipt of the original.
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deliveries = 0;
        await using var stand = await Stand.StartAsync(async _ =>
        {
            Interlocked.Increment(ref deliveries);
            entered.TrySetResult();
            await release.Task;
        });
        var (message, _) = SecuredRawMessage();

        var first = stand.PostBytes(message.ContentType, message.Body);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using (var busy = await stand.PostBytes(message.ContentType, message.Body))
            busy.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        release.SetResult();
        using var original = await first;
        using var later = await stand.PostBytes(message.ContentType, message.Body);

        original.StatusCode.Should().Be(HttpStatusCode.OK);
        (await later.Content.ReadAsByteArrayAsync()).Should().Equal(await original.Content.ReadAsByteArrayAsync());
        deliveries.Should().Be(1);
    }

    [Fact]
    public async Task AClaimNeverConfirmed_OlderThanInFlightClaimTimeout_IsTakenOver_AndTheMessageDelivered()
    {
        // A node stopped between the claim and its confirmation: the claim stays, unconfirmed.
        var duplicates = new InMemoryIdempotentRepository();
        var (message, messageId) = SecuredRawMessage();
        (await duplicates.Add(messageId)).Should().BeTrue();
        var deliveries = 0;
        await using var stand = await Stand.StartAsync(_ => { Interlocked.Increment(ref deliveries); return Task.CompletedTask; },
            duplicates, inFlightClaimTimeout: 50);
        await Task.Delay(200);

        (await stand.PostRaw(message)).Receipt.Should().BeTrue();

        deliveries.Should().Be(1);
        (await duplicates.Claim(messageId, null)).Should().Be(IdempotentClaim.Confirmed);
    }

    [Fact]
    public async Task AClaimNeverConfirmed_YoungerThanInFlightClaimTimeout_IsRefusedAsBusy()
    {
        var duplicates = new InMemoryIdempotentRepository();
        var (message, messageId) = SecuredRawMessage();
        (await duplicates.Add(messageId)).Should().BeTrue();
        var deliveries = 0;
        await using var stand = await Stand.StartAsync(_ => { Interlocked.Increment(ref deliveries); return Task.CompletedTask; }, duplicates);

        using var response = await stand.PostBytes(message.ContentType, message.Body);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        deliveries.Should().Be(0);
    }

    [Fact]
    public async Task Receipts_GoToTheNodesReceiptStore()
    {
        var store = new InMemoryClaimCheckRepository();
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask, receiver: node => node.ReceiptStore = store);
        var (message, _) = SecuredRawMessage();

        using var first = await stand.PostBytes(message.ContentType, message.Body);
        using var second = await stand.PostBytes(message.ContentType, message.Body);

        store.Count.Should().Be(1);
        (await second.Content.ReadAsByteArrayAsync()).Should().Equal(await first.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task ReceiptStoreFailure_StillAnswersEveryMessageWithAReceipt()
    {
        var store = Substitute.For<IClaimCheckRepository>();
        store.Store(Arg.Any<string>(), Arg.Any<ReadOnlyMemory<byte>>(), Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("store down")));
        store.Retrieve(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<byte[]?>(new InvalidOperationException("store down")));
        var deliveries = 0;
        await using var stand = await Stand.StartAsync(_ => { Interlocked.Increment(ref deliveries); return Task.CompletedTask; },
            receiver: node => node.ReceiptStore = store);
        var (message, _) = SecuredRawMessage();

        var first = await stand.PostRaw(message);
        var second = await stand.PostRaw(message);

        first.Should().Be((HttpStatusCode.OK, (string?)null, true));
        second.Should().Be((HttpStatusCode.OK, (string?)null, true));
        deliveries.Should().Be(1);
    }

    [Fact]
    public async Task Resend_AfterARouteFailure_IsDelivered()
    {
        var attempts = 0;
        await using var stand = await Stand.StartAsync(_ =>
            Interlocked.Increment(ref attempts) == 1 ? throw new InvalidOperationException("first attempt fails") : Task.CompletedTask);
        var (message, _) = SecuredRawMessage();

        var first = await stand.PostRaw(message);
        var second = await stand.PostRaw(message);

        first.ErrorCode.Should().Be("EBMS:0004");
        second.Should().Be((HttpStatusCode.OK, (string?)null, true));
        attempts.Should().Be(2);
    }

    [Fact]
    public async Task Resend_AfterTheRequestWasAbortedMidRoute_IsDelivered()
    {
        var attempts = 0;
        await using var stand = await Stand.StartAsync(_ =>
            Interlocked.Increment(ref attempts) == 1 ? throw new OperationCanceledException("request aborted") : Task.CompletedTask);
        var (message, _) = SecuredRawMessage();

        using (await stand.PostBytes(message.ContentType, message.Body)) { }
        var second = await stand.PostRaw(message);

        second.Should().Be((HttpStatusCode.OK, (string?)null, true));
        attempts.Should().Be(2);
    }

    [Fact]
    public async Task Claim_IsTakenWithoutTheRequestsCancellation()
    {
        // A claim cut by the sender's disconnect could be written and then reported as failed, leaving the id marked for
        // a message the route never saw — its resend would get a receipt. The claim is a short state write, taken
        // uncancelled, as Confirm and Release are.
        var duplicates = Substitute.For<IIdempotentRepository>();
        duplicates.Lease(Arg.Any<string>(), Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>()).Returns(new IdempotentLease(IdempotentClaim.Claimed, "c1"));
        duplicates.Confirm(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(true);
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask, duplicates);

        (await stand.PostRaw(SecuredRawMessage().Message)).Receipt.Should().BeTrue();

        await duplicates.Received(1).Lease(Arg.Any<string>(), Arg.Any<TimeSpan?>(), Arg.Is<CancellationToken>(t => !t.CanBeCanceled));
    }

    [Fact]
    public async Task DuplicateStoreFailure_IsOther_AndNeverReachesTheRoute()
    {
        var reached = false;
        var duplicates = Substitute.For<IIdempotentRepository>();
        duplicates.Lease(Arg.Any<string>(), Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IdempotentLease>(new InvalidOperationException(@"cannot reach C:\secret\dedup.db")));
        await using var stand = await Stand.StartAsync(_ => { reached = true; return Task.CompletedTask; }, duplicates);
        var (message, _) = SecuredRawMessage();

        var (status, errorCode, receipt) = await stand.PostRaw(message);

        status.Should().Be(HttpStatusCode.OK);
        errorCode.Should().Be("EBMS:0004");
        receipt.Should().BeFalse();
        reached.Should().BeFalse();
    }

    // ── Streams ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task StreamBody_HandsTheVerifiedPayloadAsAStream_ClosedWhenTheExchangeEnds()
    {
        Stream? body = null;
        string? read = null;
        await using var stand = await Stand.StartAsync(e =>
        {
            body = e.In.Body as Stream;
            read = new StreamReader(body!, leaveOpen: true).ReadToEnd();
            return Task.CompletedTask;
        }, streamBody: true);

        var (status, errorCode, receipt) = await stand.PostRaw(SecuredRawMessage().Message);

        (status, errorCode, receipt).Should().Be((HttpStatusCode.OK, (string?)null, true));
        read.Should().Be(Payload);
        body!.CanRead.Should().BeFalse("Exchange.DisposeAsync closes a Stream body");
    }

    [Fact]
    public async Task LargePayload_IsSpooledToDisk_NotHeldInMemory()
    {
        var large = new string('x', 300_000);
        bool? spooled = null;
        string? read = null;
        await using var stand = await Stand.StartAsync(e =>
        {
            var cache = (StreamCache)e.In.Body!;
            spooled = cache.IsSpooled;
            read = new StreamReader(cache, leaveOpen: true).ReadToEnd();
            return Task.CompletedTask;
        }, streamBody: true, spool: new redb.Route.Configuration.StreamCacheOptions { SpoolThreshold = 4096 });

        var (_, errorCode, receipt) = await stand.PostRaw(SecuredMessage(Encoding.UTF8.GetBytes(large)).Message);

        errorCode.Should().BeNull();
        receipt.Should().BeTrue();
        spooled.Should().BeTrue();
        read.Should().Be(large);
    }

    [Fact]
    public async Task SpoolThreshold_OfTheEngineOptions_ReachesTheReceiver()
    {
        bool? spooled = null;
        await using var stand = await Stand.StartAsync(e =>
        {
            spooled = ((StreamCache)e.In.Body!).IsSpooled;
            return Task.CompletedTask;
        }, streamBody: true, engine: new redb.Route.Configuration.RouteEngineOptions
        {
            StreamCaching = new redb.Route.Configuration.StreamCacheOptions { SpoolThreshold = 4096 },
        });

        var (_, errorCode, _) = await stand.PostRaw(SecuredMessage(Encoding.UTF8.GetBytes(new string('y', 50_000))).Message);

        errorCode.Should().BeNull();
        spooled.Should().BeTrue("50 KB is past the engine's 4 KB threshold, below the 128 KB default");
    }

    [Fact]
    public async Task SeveralPayloads_AreAs4PayloadStreams_ReleasedWithTheExchange()
    {
        IReadOnlyList<As4Payload>? payloads = null;
        List<string>? contents = null;
        await using var stand = await Stand.StartAsync(e =>
        {
            payloads = (IReadOnlyList<As4Payload>)e.In.Body!;
            contents = payloads.Select(p => new StreamReader(p.Content, leaveOpen: true).ReadToEnd()).ToList();
            return Task.CompletedTask;
        });

        var (_, errorCode, receipt) = await stand.PostRaw(SecuredMessage(Encoding.UTF8.GetBytes("<a/>"), Encoding.UTF8.GetBytes("<b/>")).Message);

        errorCode.Should().BeNull();
        receipt.Should().BeTrue();
        contents.Should().Equal("<a/>", "<b/>");
        payloads!.Should().OnlyContain(p => p.ContentType == "text/xml" && !p.Content.CanRead);
    }

    [Fact]
    public async Task Loopback_AListOfPayloads_ArrivesInOrder_WithContentIdsAndPartProperties()
    {
        List<(string? Id, string Type, string Text, string? CharacterSet)>? received = null;
        await using var stand = await Stand.StartAsync(e =>
        {
            received = ((IReadOnlyList<As4Payload>)e.In.Body!)
                .Select(p => (p.ContentId, p.ContentType, new StreamReader(p.Content, leaveOpen: true).ReadToEnd(),
                    p.Properties.TryGetValue("CharacterSet", out var set) ? set : null))
                .ToList();
            return Task.CompletedTask;
        });

        var exchange = NewExchange();
        exchange.In.Body = new List<As4Payload>
        {
            new("invoice@a.example", "application/xml", new MemoryStream(Encoding.UTF8.GetBytes("<invoice/>")),
                new Dictionary<string, string> { ["CharacterSet"] = "utf-8" }),
            new(null, "application/octet-stream", new MemoryStream(Encoding.UTF8.GetBytes("scan-1")), new Dictionary<string, string>()),
            new("scan2@a.example", "application/octet-stream", new MemoryStream(Encoding.UTF8.GetBytes("scan-2")), new Dictionary<string, string>()),
        };
        await stand.Send(exchange);

        exchange.Out!.GetHeader<bool>(As4Headers.ReceiptValid).Should().BeTrue();
        received!.Select(p => p.Text).Should().Equal("<invoice/>", "scan-1", "scan-2");
        received!.Select(p => p.Type).Should().Equal("application/xml", "application/octet-stream", "application/octet-stream");
        received![0].Id.Should().Be("invoice@a.example");
        received[0].CharacterSet.Should().Be("utf-8");
        received[1].Id.Should().EndWith("@a.example");
        received[2].Id.Should().Be("scan2@a.example");
    }

    [Fact]
    public async Task PayloadList_HandsASinglePayloadAsAList_WithItsContentId()
    {
        IReadOnlyList<As4Payload>? payloads = null;
        string? text = null;
        string? contentType = "unset";
        await using var stand = await Stand.StartAsync(e =>
        {
            payloads = (IReadOnlyList<As4Payload>)e.In.Body!;
            text = new StreamReader(payloads[0].Content, leaveOpen: true).ReadToEnd();
            contentType = e.In.ContentType;
            return Task.CompletedTask;
        }, payloadList: true);

        var (_, errorCode, receipt) = await stand.PostRaw(SecuredMessage(Encoding.UTF8.GetBytes(Payload)).Message);

        errorCode.Should().BeNull();
        receipt.Should().BeTrue();
        payloads.Should().ContainSingle();
        payloads![0].ContentId.Should().Be("p0@a.example");
        payloads[0].ContentType.Should().Be("text/xml");
        text.Should().Be(Payload);
        contentType.Should().BeNull();
    }

    [Fact]
    public async Task Loopback_AnEmptyPayloadList_IsAMessageWithoutPayloads_AndIsAcknowledged()
    {
        object? body = "unset";
        string? action = null;
        await using var stand = await Stand.StartAsync(e =>
        {
            body = e.In.Body;
            action = e.In.GetHeader<string>(As4Headers.Action);
            return Task.CompletedTask;
        });

        var exchange = NewExchange();
        exchange.In.Body = Array.Empty<As4Payload>();
        await stand.Send(exchange);

        exchange.Out!.GetHeader<bool>(As4Headers.ReceiptValid).Should().BeTrue();
        body.Should().BeNull();
        action.Should().Be("Submit");
    }

    [Fact]
    public async Task PayloadList_OfAMessageWithoutPayloads_IsAnEmptyList()
    {
        object? body = null;
        await using var stand = await Stand.StartAsync(e => { body = e.In.Body; return Task.CompletedTask; }, payloadList: true);

        var exchange = NewExchange();
        exchange.In.Body = Array.Empty<As4Payload>();
        await stand.Send(exchange);

        body.Should().BeAssignableTo<IReadOnlyList<As4Payload>>().Which.Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutFourCornerProperties_IsDelivered_WhenTheAgreementDoesNotRequireThem()
    {
        IExchange? received = null;
        await using var stand = await Stand.StartAsync(e => { received = e; return Task.CompletedTask; },
            agreement: p => p.RequireFourCornerProperties = false);

        var exchange = new Exchange(new Message(Payload) { ContentType = "text/xml" });
        await stand.Send(exchange);

        exchange.Out!.GetHeader<bool>(As4Headers.ReceiptValid).Should().BeTrue();
        received.Should().NotBeNull();
        received!.In.Headers.Should().NotContainKey(As4Headers.OriginalSender);
    }

    [Fact]
    public async Task Loopback_APropertyType_TravelsWithItsProperty()
    {
        IExchange? received = null;
        await using var stand = await Stand.StartAsync(e => { received = e; return Task.CompletedTask; });

        var exchange = NewExchange();
        exchange.In.Headers[As4Headers.PropertyTypePrefix + "originalSender"] = "urn:oasis:names:tc:ebcore:partyid-type:unregistered";
        await stand.Send(exchange);

        received!.In.GetHeader<string>(As4Headers.OriginalSender).Should().Be("C1");
        received.In.GetHeader<string>(As4Headers.PropertyTypePrefix + "originalSender").Should().Be("urn:oasis:names:tc:ebcore:partyid-type:unregistered");
        received.In.Headers.Should().NotContainKey(As4Headers.PropertyTypePrefix + "finalRecipient");
    }

    // ── Raw requests ─────────────────────────────────────────────────────────

    [Fact]
    public async Task UnsignedMessage_IsProcessingModeMismatch_AndNeverReachesTheRoute()
    {
        // EBMS:0010, as the eDelivery conformance test driver expects (AS4_CP_TA80).
        var reached = false;
        await using var stand = await Stand.StartAsync(_ => { reached = true; return Task.CompletedTask; });

        var message = RawMessage();
        var (status, errorCode, _) = await stand.PostRaw(message.Write());

        status.Should().Be(HttpStatusCode.OK);
        errorCode.Should().Be("EBMS:0010");
        reached.Should().BeFalse();
    }

    [Fact]
    public async Task WithoutFourCornerProperties_IsProcessingModeMismatch_AndNeverReachesTheRoute()
    {
        var reached = false;
        await using var stand = await Stand.StartAsync(_ => { reached = true; return Task.CompletedTask; });

        var (status, errorCode, receipt) = await stand.PostRaw(SecuredMessage(fourCorner: false, Encoding.UTF8.GetBytes(Payload)).Message);

        status.Should().Be(HttpStatusCode.OK);
        errorCode.Should().Be("EBMS:0010");
        receipt.Should().BeFalse();
        reached.Should().BeFalse();
    }

    [Theory]
    [InlineData("From")]
    [InlineData("To")]
    public async Task MoreThanOnePartyIdOnASide_IsProcessingModeMismatch(string side)
    {
        // eDelivery AS4 1.16 REQUIRES one eb:PartyId per side; phase4 and Holodeck refuse more with EBMS:0010.
        var reached = false;
        await using var stand = await Stand.StartAsync(_ => { reached = true; return Task.CompletedTask; });
        var message = RawMessage();
        var party = (XmlElement)message.Envelope.GetElementsByTagName(side, EbmsNamespaces.Eb)[0]!;
        var extra = message.Envelope.CreateElement("eb", "PartyId", EbmsNamespaces.Eb);
        extra.InnerText = "urn:redb:second";
        party.InsertBefore(extra, party.GetElementsByTagName("Role", EbmsNamespaces.Eb)[0]);
        As4SecurityEngine.Sign(message, NodeA, As4KeyReference.BinarySecurityToken, null, DateTimeOffset.UtcNow);
        As4SecurityEngine.Encrypt(message, As4TestMessages.PublicOnly(NodeB), As4KeyReference.BinarySecurityToken);

        (await stand.PostRaw(message.Write())).ErrorCode.Should().Be("EBMS:0010");
        reached.Should().BeFalse();
    }

    [Fact]
    public async Task PullRequest_IsProcessingModeMismatch_AsDomibusAnswersWithoutAPullProcess()
    {
        // Domibus (PullRequestLegConfigurationExtractor): no pull process for the mpc → EBMS:0010. Pull is out of scope.
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask);
        var pull = new SignalMessage(new MessageInfo(DateTimeOffset.UtcNow, Guid.NewGuid().ToString("N") + "@a.example", null), null, [], EbmsNamespaces.DefaultMpc);
        var body = Encoding.UTF8.GetBytes(MessagingWriter.CreateEnvelope(pull).OuterXml);

        var response = await stand.PostBytes("application/soap+xml", body);
        var answer = SwaMessage.Read(response.Content.Headers.ContentType!.ToString(), await response.Content.ReadAsByteArrayAsync(), 1024 * 1024);

        MessagingReader.Read(answer.Envelope).SignalMessages.SelectMany(s => s.Errors).Single().ErrorCode.Should().Be("EBMS:0010");
    }

    [Theory]
    [InlineData("urn:example:other-mpc", "EBMS:0001")]
    [InlineData(EbmsNamespaces.DefaultMpc, null)]
    public async Task Mpc_OtherThanTheDefault_IsValueNotRecognized_AsDomibusMatchesItToTheLeg(string mpc, string? errorCode)
    {
        // Domibus (CachingPModeProvider.checkMpcMismatch): an mpc the leg does not name → EBMS:0001; the default passes.
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask);
        var message = RawMessage();
        ((XmlElement)message.Envelope.GetElementsByTagName("UserMessage", EbmsNamespaces.Eb)[0]!).SetAttribute("mpc", mpc);
        As4SecurityEngine.Sign(message, NodeA, As4KeyReference.BinarySecurityToken, null, DateTimeOffset.UtcNow);
        As4SecurityEngine.Encrypt(message, As4TestMessages.PublicOnly(NodeB), As4KeyReference.BinarySecurityToken);

        var (_, code, receipt) = await stand.PostRaw(message.Write());

        code.Should().Be(errorCode);
        receipt.Should().Be(errorCode is null);
    }

    [Fact]
    public async Task TamperedAfterSigning_IsFailedAuthentication()
    {
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask);

        var message = RawMessage();
        As4SecurityEngine.Sign(message, NodeA, As4KeyReference.BinarySecurityToken, null, DateTimeOffset.UtcNow);
        As4SecurityEngine.Encrypt(message, As4TestMessages.PublicOnly(NodeB), As4KeyReference.BinarySecurityToken);
        ((XmlElement)message.Envelope.GetElementsByTagName("ConversationId", EbmsNamespaces.Eb)[0]!).InnerText = "someone-else";

        (await stand.PostRaw(message.Write())).ErrorCode.Should().Be("EBMS:0101");
    }

    [Fact]
    public async Task EncryptedForSomeoneElse_IsFailedDecryption()
    {
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask);

        var message = RawMessage();
        As4SecurityEngine.Sign(message, NodeA, As4KeyReference.BinarySecurityToken, null, DateTimeOffset.UtcNow);
        As4SecurityEngine.Encrypt(message, As4TestMessages.PublicOnly(Stranger), As4KeyReference.BinarySecurityToken);

        (await stand.PostRaw(message.Write())).ErrorCode.Should().Be("EBMS:0102");
    }

    [Fact]
    public async Task EnvelopeWithADoctype_IsASenderSoapFault()
    {
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask);
        var body = Encoding.UTF8.GetBytes("<!DOCTYPE x [<!ENTITY a \"aaaa\">]><soapenv:Envelope xmlns:soapenv=\"http://www.w3.org/2003/05/soap-envelope\"><soapenv:Body/></soapenv:Envelope>");

        var response = await stand.PostBytes("application/soap+xml", body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("soapenv:Sender");
    }

    [Theory]
    [InlineData("Body")]
    [InlineData("Header")]
    public async Task EnvelopeWithoutBodyOrHeader_IsASenderSoapFault(string missing)
    {
        // Not a SOAP 1.2 envelope an AS4 message can be (SOAP 1.2 Part 1 §5): refused as the DTD is, before ebMS.
        var reached = false;
        await using var stand = await Stand.StartAsync(_ => { reached = true; return Task.CompletedTask; });
        var message = RawMessage();
        As4SecurityEngine.Sign(message, NodeA, As4KeyReference.BinarySecurityToken, null, DateTimeOffset.UtcNow);
        As4SecurityEngine.Encrypt(message, As4TestMessages.PublicOnly(NodeB), As4KeyReference.BinarySecurityToken);
        var element = message.Envelope.GetElementsByTagName(missing, EbmsNamespaces.Soap12)[0]!;
        element.ParentNode!.RemoveChild(element);
        var (contentType, bytes) = message.Write();

        var response = await stand.PostBytes(contentType, bytes);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("soapenv:Sender");
        reached.Should().BeFalse();
    }

    [Fact]
    public async Task TwoSecurityHeaders_IsPolicyNoncompliance_NotAServerError()
    {
        // WS-Security 1.1 §6.1: no two wsse:Security headers for one role. An ebMS error, not an unhandled 500.
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask);
        var message = RawMessage();
        As4SecurityEngine.Sign(message, NodeA, As4KeyReference.BinarySecurityToken, null, DateTimeOffset.UtcNow);
        As4SecurityEngine.Encrypt(message, As4TestMessages.PublicOnly(NodeB), As4KeyReference.BinarySecurityToken);
        var header = (XmlElement)message.Envelope.GetElementsByTagName("Header", EbmsNamespaces.Soap12)[0]!;
        header.AppendChild(message.Envelope.CreateElement("wsse", "Security", WsSecurityNames.Wsse));

        var (status, errorCode, receipt) = await stand.PostRaw(message.Write());

        status.Should().Be(HttpStatusCode.OK);
        errorCode.Should().Be("EBMS:0103");
        receipt.Should().BeFalse();
    }

    [Fact]
    public async Task UnexpectedFailure_IsAnsweredWithOther_AndCountedAsAnError()
    {
        // Anything the receiver did not foresee (here the spool directory is gone) is still an ebMS answer with a
        // reference, logged and counted — never a bare 500 the partner cannot tell from a network failure (BR-4).
        var spool = new redb.Route.Configuration.StreamCacheOptions { SpoolThreshold = 16, TempDirectory = Path.Combine(Path.GetTempPath(), "redb-as4-" + Guid.NewGuid().ToString("N"), "gone") };
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask, spool: spool);

        var (status, errorCode, receipt) = await stand.PostRaw(SecuredRawMessage().Message);

        status.Should().Be(HttpStatusCode.OK);
        errorCode.Should().Be("EBMS:0004");
        receipt.Should().BeFalse();
        stand.Errors.Should().Be(1);
    }

    [Theory]
    [InlineData("http://www.w3.org/2003/05/soap-envelope/role/none", false)]
    [InlineData("urn:example:gateway", false)]
    [InlineData("http://www.w3.org/2003/05/soap-envelope/role/next", true)]
    [InlineData("http://www.w3.org/2003/05/soap-envelope/role/ultimateReceiver", true)]
    public async Task MustUnderstandHeader_IsOursOnlyForTheRolesWePlay(string role, bool fault)
    {
        // SOAP 1.2 Part 1 §2.2: every node plays "next", the ultimate receiver also "ultimateReceiver"; a block for "none"
        // or another role is not addressed to us and must not fault.
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask);
        var message = RawMessage();
        var header = (XmlElement)message.Envelope.GetElementsByTagName("Header", EbmsNamespaces.Soap12)[0]!;
        var block = message.Envelope.CreateElement("x", "Routing", "urn:example:routing");
        foreach (var (name, value) in new[] { ("mustUnderstand", "true"), ("role", role) })
        {
            var attribute = message.Envelope.CreateAttribute("soapenv", name, EbmsNamespaces.Soap12);
            attribute.Value = value;
            block.Attributes.Append(attribute);
        }
        header.AppendChild(block);
        As4SecurityEngine.Sign(message, NodeA, As4KeyReference.BinarySecurityToken, null, DateTimeOffset.UtcNow);
        As4SecurityEngine.Encrypt(message, As4TestMessages.PublicOnly(NodeB), As4KeyReference.BinarySecurityToken);
        var (contentType, bytes) = message.Write();

        var response = await stand.PostBytes(contentType, bytes);

        if (fault)
            (await response.Content.ReadAsStringAsync()).Should().Contain("soapenv:MustUnderstand");
        else
            response.StatusCode.Should().Be(HttpStatusCode.OK, "a block for another role is left alone");
    }

    [Fact]
    public async Task UnknownMustUnderstandHeader_IsAMustUnderstandFault()
    {
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask);
        var message = RawMessage();
        var header = (XmlElement)message.Envelope.GetElementsByTagName("Header", EbmsNamespaces.Soap12)[0]!;
        var block = message.Envelope.CreateElement("x", "Routing", "urn:example:routing");
        var mustUnderstand = message.Envelope.CreateAttribute("soapenv", "mustUnderstand", EbmsNamespaces.Soap12);
        mustUnderstand.Value = "true";
        block.Attributes.Append(mustUnderstand);
        header.AppendChild(block);
        var (contentType, bytes) = message.Write();

        var response = await stand.PostBytes(contentType, bytes);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await response.Content.ReadAsStringAsync()).Should().Contain("soapenv:MustUnderstand");
    }

    // ── eDelivery conformance assertions, as the test driver's simulated sender sends them ──
    // (Test Assertions Description v1.5, common profile; the id of the assertion is in each name.)

    [Fact]
    public async Task TA04_AnUncompressedPayload_IsAcknowledgedAndDelivered()
    {
        string? delivered = null;
        await using var stand = await Stand.StartAsync(e => { delivered = Encoding.UTF8.GetString((byte[])e.In.Body!); return Task.CompletedTask; });

        var message = Conformance(Encoding.UTF8.GetBytes(Payload), uncompressedMimeType: "text/xml");
        var (_, errorCode, receipt) = await stand.PostRaw(message);

        errorCode.Should().BeNull();
        receipt.Should().BeTrue("a receiving MSH MUST NOT reject messages with payloads that are not compressed");
        delivered.Should().Be(Payload);
    }

    [Fact]
    public async Task TA08_APayloadHyperlinkReference_IsAnsweredWithAnError_AndNotDelivered()
    {
        var reached = false;
        await using var stand = await Stand.StartAsync(_ => { reached = true; return Task.CompletedTask; });

        // No attachment: the only eb:PartInfo points outside the message.
        var message = Conformance(content: null, beforeSigning: envelope =>
            ((XmlElement)envelope.GetElementsByTagName("PartInfo", EbmsNamespaces.Eb)[0]!).SetAttribute("href", "http://example.com/invoice.xml"));
        var (status, errorCode, receipt) = await stand.PostRaw(message);

        status.Should().Be(HttpStatusCode.OK);
        errorCode.Should().Be("EBMS:0011");
        receipt.Should().BeFalse();
        reached.Should().BeFalse();
    }

    [Fact]
    public async Task TA20_TA44_MessageAndPartProperties_WithAndWithoutAType_AreAcknowledged()
    {
        IExchange? received = null;
        await using var stand = await Stand.StartAsync(e => { received = e; return Task.CompletedTask; });

        var message = Conformance(As4TestMessages.Gzip(Encoding.UTF8.GetBytes(Payload)), beforeSigning: envelope =>
        {
            // One property with a type and one without, among the message properties and among the part properties.
            ((XmlElement)envelope.GetElementsByTagName("MessageProperties", EbmsNamespaces.Eb)[0]!.FirstChild!).SetAttribute("type", "urn:example:party-type");
            var partProperties = (XmlElement)envelope.GetElementsByTagName("PartProperties", EbmsNamespaces.Eb)[0]!;
            ((XmlElement)partProperties.FirstChild!).SetAttribute("type", "urn:example:media-type");
        });
        var (_, errorCode, receipt) = await stand.PostRaw(message);

        errorCode.Should().BeNull();
        receipt.Should().BeTrue();
        received!.In.GetHeader<string>(As4Headers.PropertyTypePrefix + "originalSender").Should().Be("urn:example:party-type");
        received.In.Headers.Should().NotContainKey(As4Headers.PropertyTypePrefix + "finalRecipient");
    }

    [Theory]
    [InlineData("!utf*", "EBMS:0003")]
    [InlineData("8bit", "EBMS:0003")]      // an encoding name starts with a letter
    [InlineData("", "EBMS:0003")]
    [InlineData("UTF-16", null)]
    [InlineData("ISO-8859-1", null)]
    public async Task TA29_ACharacterSetThatIsNotAnEncodingName_IsAnsweredWithAnError(string characterSet, string? expectedError)
    {
        var reached = false;
        await using var stand = await Stand.StartAsync(_ => { reached = true; return Task.CompletedTask; });

        var message = Conformance(As4TestMessages.Gzip(Encoding.UTF8.GetBytes(Payload)), beforeSigning: envelope =>
        {
            var partProperties = (XmlElement)envelope.GetElementsByTagName("PartProperties", EbmsNamespaces.Eb)[0]!;
            var property = envelope.CreateElement("eb", "Property", EbmsNamespaces.Eb);
            property.SetAttribute("name", "CharacterSet");
            property.InnerText = characterSet;
            partProperties.AppendChild(property);
        });
        var (_, errorCode, receipt) = await stand.PostRaw(message);

        errorCode.Should().Be(expectedError);
        receipt.Should().Be(expectedError is null);
        reached.Should().Be(expectedError is null);
    }

    [Fact]
    public async Task TA30_ADamagedCompressedPayload_IsDecompressionFailure()
    {
        var reached = false;
        await using var stand = await Stand.StartAsync(_ => { reached = true; return Task.CompletedTask; });

        // Declared gzip, correctly signed and encrypted, but the bytes do not inflate.
        var damaged = As4TestMessages.Gzip(Encoding.UTF8.GetBytes(Payload));
        Array.Fill<byte>(damaged, 0x5A, 10, damaged.Length - 10);
        var (status, errorCode, receipt) = await stand.PostRaw(Conformance(damaged));

        status.Should().Be(HttpStatusCode.OK);
        errorCode.Should().Be("EBMS:0303");
        receipt.Should().BeFalse();
        reached.Should().BeFalse();
    }

    [Fact]
    public async Task TA35_APayloadSignedBeforeItWasCompressed_IsAnsweredWithAnError()
    {
        var reached = false;
        await using var stand = await Stand.StartAsync(_ => { reached = true; return Task.CompletedTask; });

        // Signed over the plain bytes, compressed afterwards: the digest in the signature is not the one of the part.
        var plain = Encoding.UTF8.GetBytes(Payload);
        var message = Conformance(plain, afterSigning: part => part.Replace(new MemoryStream(As4TestMessages.Gzip(plain), writable: false)));
        var (_, errorCode, receipt) = await stand.PostRaw(message);

        errorCode.Should().Be("EBMS:0101");
        receipt.Should().BeFalse();
        reached.Should().BeFalse();
    }

    [Fact]
    public async Task TA37_APayloadEncryptedBeforeItWasCompressed_IsAnsweredWithAnError()
    {
        var reached = false;
        await using var stand = await Stand.StartAsync(_ => { reached = true; return Task.CompletedTask; });

        // Compressed after encryption: what arrives under the content id is gzip, not the ciphertext.
        var message = Conformance(As4TestMessages.Gzip(Encoding.UTF8.GetBytes(Payload)),
            afterEncryption: part => part.Replace(new MemoryStream(As4TestMessages.Gzip(part.ToArray()), writable: false)));
        var (_, errorCode, receipt) = await stand.PostRaw(message);

        errorCode.Should().NotBeNull();
        errorCode.Should().BeOneOf("EBMS:0102", "EBMS:0101");
        receipt.Should().BeFalse();
        reached.Should().BeFalse();
    }

    [Fact]
    public async Task EmptyBodyNotReferencedInSignature_IsAnsweredWithAnError_AndNotDelivered()
    {
        // The conformance test of that name (testing service 2026.06). The AS4 profile has the sender sign the body
        // (§5.1.4, §5.1.5); answered as Domibus, the reference implementation, answers it: EBMS:0103, its policy lists
        // sp:Body among the signed parts (As4HarmonyLiveTests).
        var reached = false;
        await using var stand = await Stand.StartAsync(_ => { reached = true; return Task.CompletedTask; });

        var (_, errorCode, receipt) = await stand.PostRaw(Conformance(As4TestMessages.Gzip(Encoding.UTF8.GetBytes(Payload)), coverBody: false));

        errorCode.Should().Be("EBMS:0103");
        receipt.Should().BeFalse();
        reached.Should().BeFalse();
    }

    [Theory]
    // Testing service 2026.06, "encryption algorithm" and "signature algorithm": only the profile's own are accepted.
    [InlineData("payload encryption", "http://www.w3.org/2009/xmlenc11#aes256-gcm", "EBMS:0102")]
    [InlineData("payload encryption", "http://www.w3.org/2001/04/xmlenc#aes128-cbc", "EBMS:0102")]
    [InlineData("key transport", "http://www.w3.org/2001/04/xmlenc#rsa-oaep-mgf1p", "EBMS:0102")]
    [InlineData("key transport", "http://www.w3.org/2001/04/xmlenc#rsa-1_5", "EBMS:0102")]
    [InlineData("signature", "http://www.w3.org/2000/09/xmldsig#rsa-sha1", "EBMS:0101")]
    [InlineData("signature", "http://www.w3.org/2001/04/xmldsig-more#rsa-sha512", "EBMS:0101")]
    [InlineData("digest", "http://www.w3.org/2000/09/xmldsig#sha1", "EBMS:0101")]
    public async Task AnAlgorithmOutsideTheProfile_IsAnsweredWithAnError_AndNotDelivered(string what, string algorithm, string expectedError)
    {
        var reached = false;
        await using var stand = await Stand.StartAsync(_ => { reached = true; return Task.CompletedTask; });

        var message = Conformance(As4TestMessages.Gzip(Encoding.UTF8.GetBytes(Payload)), afterSecuring: envelope =>
        {
            XmlElement First(string localName, string ns, XmlElement? within = null) =>
                (XmlElement)(within ?? envelope.DocumentElement!).GetElementsByTagName(localName, ns)[0]!;
            var target = what switch
            {
                "payload encryption" => First("EncryptionMethod", WsSecurityNames.Xenc, First("EncryptedData", WsSecurityNames.Xenc)),
                "key transport" => First("EncryptionMethod", WsSecurityNames.Xenc, First("EncryptedKey", WsSecurityNames.Xenc)),
                "signature" => First("SignatureMethod", WsSecurityNames.Ds),
                _ => First("DigestMethod", WsSecurityNames.Ds, First("SignedInfo", WsSecurityNames.Ds)),
            };
            target.SetAttribute("Algorithm", algorithm);
        });
        var (_, errorCode, receipt) = await stand.PostRaw(message);

        errorCode.Should().Be(expectedError);
        receipt.Should().BeFalse();
        reached.Should().BeFalse();
    }

    [Theory]
    // A base64 value whose last character has non-zero unused bits decodes to the right bytes on .NET 10, so the message
    // would be accepted there and refused on .NET 11. XML Schema base64Binary forbids that spelling: refused on every
    // runtime, with the code of any malformed value in that place (a malformed ds:SignatureValue is EBMS:0102, AS4_CP_TA66).
    [InlineData("SignatureValue", "EBMS:0102")]
    [InlineData("CipherValue", "EBMS:0102")]
    public async Task ASecurityValueWithUnusedBitsSet_IsAnsweredWithAnError_OnEveryRuntime(string element, string expectedError)
    {
        var reached = false;
        await using var stand = await Stand.StartAsync(_ => { reached = true; return Task.CompletedTask; });

        var message = Conformance(As4TestMessages.Gzip(Encoding.UTF8.GetBytes(Payload)), afterSecuring: envelope =>
        {
            var ns = element == "CipherValue" ? WsSecurityNames.Xenc : WsSecurityNames.Ds;
            var value = (XmlElement)envelope.GetElementsByTagName(element, ns)[0]!;
            value.InnerText = As4TestMessages.WithUnusedBitsSet(value.InnerText);
        });
        var (_, errorCode, receipt) = await stand.PostRaw(message);

        errorCode.Should().Be(expectedError);
        receipt.Should().BeFalse();
        reached.Should().BeFalse();
    }

    [Fact]
    public async Task ASoap11Envelope_IsNotAnAs4Message_AndIsAnsweredWithASoapFault()
    {
        // Testing service 2026.06, "SOAP 1.2": AS4 is SOAP 1.2; a SOAP 1.1 envelope is not read as one.
        var reached = false;
        await using var stand = await Stand.StartAsync(_ => { reached = true; return Task.CompletedTask; });
        var body = Encoding.UTF8.GetBytes(
            "<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\"><soap:Header/><soap:Body/></soap:Envelope>");

        var response = await stand.PostBytes("text/xml", body);

        ((int)response.StatusCode).Should().BeOneOf(400, 415);
        reached.Should().BeFalse();
    }

    /// <summary>
    /// A user message from A to B as a simulated sender builds it: one attachment with <paramref name="content"/> as
    /// its bytes (none when null), declared gzip unless <paramref name="uncompressedMimeType"/> is given, signed and
    /// encrypted as A sends it, with a hook at each stage to bend it away from the profile.
    /// </summary>
    private static (string ContentType, byte[] Body) Conformance(byte[]? content, string? uncompressedMimeType = null,
        Action<XmlDocument>? beforeSigning = null, Action<SwaPart>? afterSigning = null, Action<SwaPart>? afterEncryption = null,
        bool coverBody = true, Action<XmlDocument>? afterSecuring = null)
    {
        const string contentId = "p1@a.example";
        var envelope = As4TestMessages.UserMessage(Guid.NewGuid().ToString("N") + "@a.example", contentId,
            from: "urn:redb:a", to: "urn:redb:b", service: "urn:example", action: "Submit", uncompressedMimeType: uncompressedMimeType);
        beforeSigning?.Invoke(envelope);
        var message = SwaMessage.Create(envelope);
        var part = content is null ? null : message.AddPart(contentId, uncompressedMimeType ?? "application/gzip", content);

        As4Signature.Sign(message, NodeA, As4KeyReference.BinarySecurityToken, null, DateTimeOffset.UtcNow, coverBody);
        if (part is not null) afterSigning?.Invoke(part);
        As4SecurityEngine.Encrypt(message, As4TestMessages.PublicOnly(NodeB), As4KeyReference.BinarySecurityToken);
        if (part is not null) afterEncryption?.Invoke(part);
        afterSecuring?.Invoke(message.Envelope);
        return message.Write();
    }

    // ── Fixtures ─────────────────────────────────────────────────────────────

    private static Exchange NewExchange()
    {
        var exchange = new Exchange(new Message(Payload) { ContentType = "text/xml" });
        exchange.In.Headers[As4Headers.OriginalSender] = "C1";
        exchange.In.Headers[As4Headers.FinalRecipient] = "C4";
        return exchange;
    }

    /// <summary>A user message from A to B, compressed, not yet signed or encrypted.</summary>
    private static SwaMessage RawMessage(string? messageId = null, string action = "Submit")
    {
        const string contentId = "p1@a.example";
        var message = SwaMessage.Create(As4TestMessages.UserMessage(messageId ?? Guid.NewGuid().ToString("N") + "@a.example", contentId,
            from: "urn:redb:a", to: "urn:redb:b", service: "urn:example", action: action));
        message.AddPart(contentId, "application/gzip", As4TestMessages.Gzip(Encoding.UTF8.GetBytes(Payload)));
        return message;
    }

    /// <summary>A user message from A to B with the given payloads (each gzipped), signed and encrypted as A sends it.</summary>
    private static ((string ContentType, byte[] Body) Message, string MessageId) SecuredMessage(params byte[][] payloads) =>
        SecuredMessage(fourCorner: true, payloads);

    private static ((string ContentType, byte[] Body) Message, string MessageId) SecuredMessage(bool fourCorner, params byte[][] payloads)
    {
        var ids = payloads.Select((_, i) => $"p{i}@a.example").ToArray();
        var message = SwaMessage.Create(As4TestMessages.UserMessage(Guid.NewGuid().ToString("N") + "@a.example", ids[0],
            from: "urn:redb:a", to: "urn:redb:b", service: "urn:example", action: "Submit", fourCorner: fourCorner, moreContentIds: ids[1..]));
        for (var i = 0; i < payloads.Length; i++)
            message.AddPart(ids[i], "application/gzip", As4TestMessages.Gzip(payloads[i]));
        var messageId = MessagingReader.Read(message.Envelope).UserMessages.Single().MessageInfo.MessageId;
        As4SecurityEngine.Sign(message, NodeA, As4KeyReference.BinarySecurityToken, null, DateTimeOffset.UtcNow);
        As4SecurityEngine.Encrypt(message, As4TestMessages.PublicOnly(NodeB), As4KeyReference.BinarySecurityToken);
        return (message.Write(), messageId);
    }

    /// <summary>A user message from A to B, signed and encrypted as A sends it; the bytes resend unchanged.</summary>
    private static ((string ContentType, byte[] Body) Message, string MessageId) SecuredRawMessage(string? id = null, string action = "Submit")
    {
        var message = RawMessage(id, action);
        var messageId = MessagingReader.Read(message.Envelope).UserMessages.Single().MessageInfo.MessageId;
        As4SecurityEngine.Sign(message, NodeA, As4KeyReference.BinarySecurityToken, null, DateTimeOffset.UtcNow);
        As4SecurityEngine.Encrypt(message, As4TestMessages.PublicOnly(NodeB), As4KeyReference.BinarySecurityToken);
        return (message.Write(), messageId);
    }

    private static As4Partner Partner(string name, X509Certificate2 certificate) => new()
    {
        Name = name,
        PartyId = "urn:redb:" + name,
        Service = "urn:example",
        Action = "Submit",
        PartnerSigningCertificates = { As4TestMessages.PublicOnly(certificate) },
        PartnerEncryptionCertificate = As4TestMessages.PublicOnly(certificate),
    };

    private static As4ConnectionFactory Node(string name, X509Certificate2 key, params As4Partner[] partners)
    {
        var node = new As4ConnectionFactory
        {
            OurPartyId = "urn:redb:" + name,
            ExternalHostName = name + ".example",
            SigningCertificate = key,
            DecryptionCertificates = { key },
        };
        foreach (var partner in partners) node.Partners.Add(partner);
        return node;
    }

    /// <summary>Node B receiving on a loopback port; nodes A and C (C unknown to B) can send to it.</summary>
    // ── Hostile XML (11-XML-HARDENING, layer 1) ──────────────────────────────
    // Each test checks a property of the receiver, not a package version: the refusal comes with the right protocol
    // answer and in bounded time, and the test turns red when someone removes the limit behind it.

    /// <summary>A SOAP 1.2 envelope whose header carries <paramref name="hostile"/>.</summary>
    private static byte[] EnvelopeWith(string hostile) => Encoding.UTF8.GetBytes(
        "<soapenv:Envelope xmlns:soapenv=\"http://www.w3.org/2003/05/soap-envelope\"><soapenv:Header>" + hostile +
        "</soapenv:Header><soapenv:Body/></soapenv:Envelope>");

    public static TheoryData<string, string> EnvelopesOverTheLimits() => new()
    {
        // 100 000 levels: the limit stops the reader at level 33, long before a recursive step would meet them.
        { "MaxDepth", string.Concat(Enumerable.Repeat("<x>", 100_000)) + string.Concat(Enumerable.Repeat("</x>", 100_000)) },
        { "MaxAttributesPerElement", "<x " + string.Join(' ', Enumerable.Range(0, 200).Select(i => $"a{i}=\"v\"")) + "/>" },
        { "MaxNamespaceDeclarationsPerElement", "<x " + string.Join(' ', Enumerable.Range(0, 20).Select(i => $"xmlns:p{i}=\"urn:{i}\"")) + "/>" },
        { "MaxNamespaceDeclarations", string.Concat(Enumerable.Range(0, 5_000).Select(i => $"<x xmlns:p=\"urn:{i}\"/>")) },
    };

    [Theory]
    [MemberData(nameof(EnvelopesOverTheLimits))]
    public async Task EnvelopeOverAStructureLimit_IsASenderSoapFaultInBoundedTime(string limit, string hostile)
    {
        var reached = false;
        await using var stand = await Stand.StartAsync(_ => { reached = true; return Task.CompletedTask; });

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var response = await stand.PostBytes("application/soap+xml", EnvelopeWith(hostile));
        watch.Stop();

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var text = await response.Content.ReadAsStringAsync();
        text.Should().Contain("soapenv:Sender").And.Contain(limit);
        reached.Should().BeFalse();
        stand.Refused.Should().Be(1, "a hostile envelope is the partner's fault");
        stand.Errors.Should().Be(0);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task EnvelopeWithinTheLimits_StillReachesTheRoute()
    {
        // The limits are three to four times what real envelopes use: an ordinary message is untouched by them.
        var reached = false;
        await using var stand = await Stand.StartAsync(_ => { reached = true; return Task.CompletedTask; });
        var (message, _) = SecuredMessage(Encoding.UTF8.GetBytes(Payload));

        (await stand.PostRaw(message)).Receipt.Should().BeTrue();
        reached.Should().BeTrue();
    }

    [Fact]
    public async Task HundredsOfReferences_AreRefusedBeforeAnyIsDigested()
    {
        // A 4 MB payload referenced 1000 more times would cost 4 GB of hashing if references were digested before the
        // signature over them is checked. They are not: the signature fails first. The time is measured against the same
        // message without the extra references in the same run, so a slow host moves both: digesting them would take
        // hundreds of times the baseline, refusing takes about as long as it. A refusal over the limit is tried again, up
        // to three times: a stall of a shared host passes, digesting would make every attempt slow.
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask);
        var payload = System.Security.Cryptography.RandomNumberGenerator.GetBytes(4 * 1024 * 1024);

        var baseline = System.Diagnostics.Stopwatch.StartNew();
        (await stand.PostRaw(Referencing(payload, extraReferences: 0))).Receipt.Should().BeTrue();
        baseline.Stop();
        var limit = TimeSpan.FromTicks(Math.Max(baseline.Elapsed.Ticks * 3, TimeSpan.FromSeconds(1).Ticks));

        var attempts = new List<TimeSpan>();
        do
        {
            var hostileMessage = Referencing(payload, extraReferences: 1000);
            var hostile = System.Diagnostics.Stopwatch.StartNew();
            var answer = await stand.PostRaw(hostileMessage);
            hostile.Stop();
            answer.ErrorCode.Should().Be("EBMS:0101");
            attempts.Add(hostile.Elapsed);
        }
        while (attempts[^1] >= limit && attempts.Count < 3);

        attempts.Min().Should().BeLessThan(limit,
            $"the same message without the extra references took {baseline.Elapsed}; the refusals took {string.Join(", ", attempts)}");

        static (string ContentType, byte[] Body) Referencing(byte[] payload, int extraReferences)
        {
            var message = RawMessage();
            message.Parts.Values.Single().Replace(new MemoryStream(As4TestMessages.Gzip(payload)));
            As4SecurityEngine.Sign(message, NodeA, As4KeyReference.BinarySecurityToken, null, DateTimeOffset.UtcNow);
            var signedInfo = (XmlElement)message.Envelope.GetElementsByTagName("SignedInfo", WsSecurityNames.Ds)[0]!;
            var attachmentReference = signedInfo.ChildNodes.OfType<XmlElement>()
                .Last(e => e.LocalName == "Reference" && e.GetAttribute("URI").StartsWith("cid:", StringComparison.Ordinal));
            for (var i = 0; i < extraReferences; i++)
                signedInfo.AppendChild(attachmentReference.CloneNode(deep: true));
            As4SecurityEngine.Encrypt(message, As4TestMessages.PublicOnly(NodeB), As4KeyReference.BinarySecurityToken);
            return message.Write();
        }
    }

    [Fact]
    public async Task MoreThanOneEncryptedKey_IsFailedDecryption()
    {
        // Each key costs an RSA private-key operation, and anyone can encrypt for our certificate: one key per message.
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask);
        var message = RawMessage();
        As4SecurityEngine.Sign(message, NodeA, As4KeyReference.BinarySecurityToken, null, DateTimeOffset.UtcNow);
        As4SecurityEngine.Encrypt(message, As4TestMessages.PublicOnly(NodeB), As4KeyReference.BinarySecurityToken);
        var encryptedKey = (XmlElement)message.Envelope.GetElementsByTagName("EncryptedKey", WsSecurityNames.Xenc)[0]!;
        for (var i = 0; i < 50; i++)
            encryptedKey.ParentNode!.InsertAfter(encryptedKey.CloneNode(deep: true), encryptedKey);

        (await stand.PostRaw(message.Write())).ErrorCode.Should().Be("EBMS:0102");
    }

    [Fact]
    public async Task APartReferencedTwiceForDecryption_IsFailedDecryption()
    {
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask);
        var message = RawMessage();
        As4SecurityEngine.Sign(message, NodeA, As4KeyReference.BinarySecurityToken, null, DateTimeOffset.UtcNow);
        As4SecurityEngine.Encrypt(message, As4TestMessages.PublicOnly(NodeB), As4KeyReference.BinarySecurityToken);
        var dataReference = (XmlElement)message.Envelope.GetElementsByTagName("DataReference", WsSecurityNames.Xenc)[0]!;
        dataReference.ParentNode!.AppendChild(dataReference.CloneNode(deep: true));

        (await stand.PostRaw(message.Write())).ErrorCode.Should().Be("EBMS:0102");
    }

    [Fact]
    public async Task XmlPayloadOverTheDefaultLimits_FailsItsSignatureInBoundedTime()
    {
        // An uncompressed XML payload is canonicalized for its digest. Signed as an ordinary document, then swapped
        // for one 100 000 levels deep: the canonicalizer's reader stops it at the default depth.
        await using var stand = await Stand.StartAsync(_ => Task.CompletedTask);
        const string contentId = "p1@a.example";
        var message = SwaMessage.Create(As4TestMessages.UserMessage(Guid.NewGuid().ToString("N") + "@a.example", contentId,
            from: "urn:redb:a", to: "urn:redb:b", service: "urn:example", action: "Submit"));
        var part = message.AddPart(contentId, "application/xml", Encoding.UTF8.GetBytes(Payload));
        As4SecurityEngine.Sign(message, NodeA, As4KeyReference.BinarySecurityToken, null, DateTimeOffset.UtcNow);
        part.Replace(new MemoryStream(Encoding.UTF8.GetBytes(
            string.Concat(Enumerable.Repeat("<x>", 100_000)) + string.Concat(Enumerable.Repeat("</x>", 100_000)))));
        As4SecurityEngine.Encrypt(message, As4TestMessages.PublicOnly(NodeB), As4KeyReference.BinarySecurityToken);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var answer = await stand.PostRaw(message.Write());
        watch.Stop();

        answer.ErrorCode.Should().Be("EBMS:0101");
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    private sealed class Stand : IAsyncDisposable
    {
        private readonly RouteContext _context;
        private readonly int _port;
        private string _receiveUri = "";

        private Stand(RouteContext context, int port)
        {
            _context = context;
            _port = port;
        }

        /// <summary>Errors counted on the receive endpoint.</summary>
        public long Errors => ((IEndpointStatistics)_context.GetEndpoint(_receiveUri)).Errors;

        /// <summary>Requests refused on the receive endpoint as the partner's fault.</summary>
        public long Refused => ((IEndpointStatistics)_context.GetEndpoint(_receiveUri)).Refused;

        public static async Task<Stand> StartAsync(Func<IExchange, Task> route, IIdempotentRepository? duplicates = null,
            bool streamBody = false, redb.Route.Configuration.StreamCacheOptions? spool = null,
            redb.Route.Configuration.RouteEngineOptions? engine = null, bool payloadList = false,
            Action<As4Partner>? agreement = null, Action<As4ConnectionFactory>? receiver = null, int? port = null, int? inFlightClaimTimeout = null)
        {
            var listenPort = port ?? global::redb.Route.Tests.Shared.TestPorts.Next();
            var context = new RouteContext(options: engine);
            context.AddComponent(new As4Component());
            context.AddIdempotentRepository("dedup", duplicates ?? new InMemoryIdempotentRepository());
            if (spool is not null) context.AddService(typeof(redb.Route.Configuration.StreamCacheOptions), spool);
            // The agreement between A and B, as each side holds it.
            var aAtB = Partner("a", NodeA);
            var bAtA = Partner("b", NodeB);
            agreement?.Invoke(aAtB);
            agreement?.Invoke(bAtA);
            var nodeB = Node("b", NodeB, aAtB);
            receiver?.Invoke(nodeB);
            context.AddToRegistry("b", nodeB);
            context.AddToRegistry("a", Node("a", NodeA, bAtA));
            context.AddToRegistry("c", Node("c", Stranger, Partner("b", NodeB)));

            var receive = As4Dsl.Receive("/as4/in").Host("127.0.0.1").Port(listenPort).ConnectionFactory("b").IdempotentRepository("dedup");
            if (streamBody) receive.StreamBody();
            if (payloadList) receive.PayloadList();
            if (inFlightClaimTimeout is { } claimTimeout) receive.InFlightClaimTimeout(claimTimeout);
            context.AddRoutes(r => r.From(receive).RouteId(RouteId)
                .Process((e, _) => route(e)));
            await context.Start();
            return new Stand(context, listenPort) { _receiveUri = receive.Build() };
        }

        /// <summary>The id of the receive route.</summary>
        public const string RouteId = "as4-in";

        /// <summary>The status of the receive route.</summary>
        public RouteStatus Status => _context.GetRoute(RouteId)!.Status;

        /// <summary>Starts the receive route by hand, as the Tsak routes controller does.</summary>
        public Task StartRoute() => _context.StartRoute(RouteId);

        /// <summary>Stops the context.</summary>
        public Task Stop() => _context.Stop();

        public async Task Send(IExchange exchange, string from = "a")
        {
            var producer = _context.GetEndpoint(
                As4Dsl.Send($"http://127.0.0.1:{_port}/as4/in").ConnectionFactory(from).Partner("b").Timeout(15000)).CreateProducer();
            await producer.Start();
            await producer.Process(exchange);
        }

        public async Task<HttpResponseMessage> PostBytes(string contentType, byte[] body)
        {
            // 60 s: the 4 MB baseline of HundredsOfReferences_AreRefusedBeforeAnyIsDigested took longer than 15 s on a loaded
            // host. No test judges time by this timeout; the one that measures compares against its own baseline.
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            var content = new ByteArrayContent(body);
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
            return await http.PostAsync($"http://127.0.0.1:{_port}/as4/in", content);
        }

        public async Task<(HttpStatusCode Status, string? ErrorCode, bool Receipt)> PostRaw((string ContentType, byte[] Body) message)
        {
            using var response = await PostBytes(message.ContentType, message.Body);
            var body = await response.Content.ReadAsByteArrayAsync();
            var answer = SwaMessage.Read(response.Content.Headers.ContentType!.ToString(), body, 1024 * 1024);
            var signals = MessagingReader.Read(answer.Envelope).SignalMessages;
            var error = signals.SelectMany(s => s.Errors).FirstOrDefault();
            return (response.StatusCode, error?.ErrorCode, signals.Any(s => s.IsReceipt));
        }

        public async ValueTask DisposeAsync() => await _context.DisposeAsync();
    }
}

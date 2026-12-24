using Microsoft.Extensions.Logging;
using redb.Route.Tests.Cluster;
using redb.Route.Abstractions;
using redb.Route.Serialization;
using redb.Route.Core;
using AwesomeAssertions;

namespace redb.Route.Tests.Core;

/// <summary>
/// Security regression tests: no secret (password / token / key / userinfo password)
/// may survive the logging / telemetry / DTO boundary. Guards against the class of
/// leak where connector credentials in the endpoint URI reach logs and dashboards.
/// </summary>
public class UriSanitizationTests
{
    // --- EndpointUri.Sanitize — format-preserving redaction ----------------

    [Theory]
    // scheme separator (:// vs :) and non-secret params preserved byte-for-byte
    [InlineData("direct://props", "direct://props")]
    [InlineData("kafka://orders?brokers=localhost:9092&groupId=g", "kafka://orders?brokers=localhost:9092&groupId=g")]
    [InlineData("redis:GET:user:123?ttl=60", "redis:GET:user:123?ttl=60")]
    public void Sanitize_NoSecrets_ReturnsUnchanged(string uri, string expected)
    {
        EndpointUri.Sanitize(uri).Should().Be(expected);
    }

    [Theory]
    [InlineData("kafka://orders?password=s3cret", "kafka://orders?password=****")]
    [InlineData("ldap://host?bindPassword=p%40ss&host=x", "ldap://host?bindPassword=****&host=x")]
    [InlineData("sqs://q?accessKey=AKIA123&sessionToken=FQoGtemp&region=eu", "sqs://q?accessKey=****&sessionToken=****&region=eu")]
    [InlineData("kafka://t?saslPassword=x&sslKeyPassword=y&brokers=b", "kafka://t?saslPassword=****&sslKeyPassword=****&brokers=b")]
    [InlineData("http://api/x?authToken=bearerXYZ", "http://api/x?authToken=****")]
    [InlineData("sb://ns?connectionString=Endpoint%3Dsb%3B%3BSharedAccessKey%3Dabc", "sb://ns?connectionString=****")]
    public void Sanitize_QuerySecrets_AreFullyRedacted(string uri, string expected)
    {
        EndpointUri.Sanitize(uri).Should().Be(expected);
    }

    [Theory]
    [InlineData("ldap://cn=admin:s3cr3t@ldap.example.com:389/dc=x", "ldap://cn=admin:****@ldap.example.com:389/dc=x")]
    [InlineData("redis://:p4ss@cache:6379", "redis://:****@cache:6379")]
    [InlineData("amqp://user:pw@broker:5672/vhost", "amqp://user:****@broker:5672/vhost")]
    public void Sanitize_UserInfoPassword_IsRedacted(string uri, string expected)
    {
        EndpointUri.Sanitize(uri).Should().Be(expected);
    }

    [Theory]
    // An address in a parameter value (Elasticsearch nodes, AS2 partnerUrl, S3 serviceUrl) keeps its user and loses
    // the password, as ToMaskedUriString shows it.
    [InlineData("elasticsearch://orders?nodes=http://user:pw2@es:9200,http://u:pw3@es2&index=x",
        "elasticsearch://orders?nodes=http://user:****@es:9200,http://u:****@es2&index=x")]
    [InlineData("as2:send?partnerUrl=http://edi:pw1@partner/as2", "as2:send?partnerUrl=http://edi:****@partner/as2")]
    [InlineData("s3://b?serviceUrl=http%3A%2F%2Fk%3Apw4%40minio%3A9000", "s3://b?serviceUrl=http://k:****@minio:9000")]
    public void Sanitize_UserInfoPasswordInAParameterValue_IsRedacted(string uri, string expected)
    {
        EndpointUri.Sanitize(uri).Should().Be(expected);
    }

    // An address value and how it reads masked. A comma or a semicolon ends an address only where the next address
    // starts right after it; inside a password or a host list it is part of the address.
    public static TheoryData<string, string> AddressValues => new()
    {
        { "http://u:p,q@host/x", "http://u:****@host/x" },
        { "http://u:p;q@host/x", "http://u:****@host/x" },
        { "http://u:p@q@host/x", "http://u:****@host/x" },
        { "http://u:p1@a,http://v:p2@b", "http://u:****@a,http://v:****@b" },
        { "http://u:p1@a, http://v:p2@b;amqp://w:p3@c", "http://u:****@a, http://v:****@b;amqp://w:****@c" },
        { "mongodb://u:p1@a:1,b:2/db", "mongodb://u:****@a:1,b:2/db" },
    };

    [Theory]
    [MemberData(nameof(AddressValues))]
    public void Sanitize_masks_every_password_of_an_address_value(string value, string masked)
    {
        EndpointUri.Sanitize("es://orders?nodes=" + value + "&index=x").Should().Be("es://orders?nodes=" + masked + "&index=x");
        EndpointUri.Sanitize("es://orders?nodes=" + Uri.EscapeDataString(value)).Should().Be("es://orders?nodes=" + masked);
    }

    [Theory]
    [MemberData(nameof(AddressValues))]
    public void ToMaskedUriString_masks_every_password_of_an_address_value(string value, string masked)
    {
        EndpointUriParser.Parse("es://orders?nodes=" + Uri.EscapeDataString(value)).ToMaskedUriString()
            .Should().Be("es:orders?nodes=" + masked);
    }

    [Theory]
    [MemberData(nameof(AddressValues))]
    public void RedactSecrets_masks_every_password_of_an_address_value(string value, string masked)
    {
        EndpointUri.RedactSecrets("nodes " + value + " failed").Should().Be("nodes " + masked + " failed");
    }

    [Theory]
    // A connection string keeps its parameters: the semicolon before a key is not part of the address.
    [InlineData("Host=amqp://u:p@h;Password=z;Port=1", "Host=amqp://u:****@h;Password=****;Port=1")]
    [InlineData("Server=tcp://h;UserId=a@b;Password=x", "Server=tcp://h;UserId=a@b;Password=****")]
    public void RedactSecrets_keeps_the_parameters_of_a_connection_string(string text, string expected)
    {
        EndpointUri.RedactSecrets(text).Should().Be(expected);
    }

    [Theory]
    // host:port and an '@' inside the path (not userinfo) must NOT be touched
    [InlineData("http://host:8080/path")]
    [InlineData("http://host:8080/a@b")]
    [InlineData("rabbitmq://ex/q?routingKey=orders.new&partitionKey=7&clientId=abc&username=admin")]
    public void Sanitize_BenignParams_AreNotOverMasked(string uri)
    {
        EndpointUri.Sanitize(uri).Should().Be(uri);
        EndpointUri.Sanitize(uri).Should().NotContain("****");
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void Sanitize_EmptyOrNull_DoesNotThrow(string? uri)
    {
        EndpointUri.Sanitize(uri).Should().Be(string.Empty);
    }

    [Fact]
    public void Sanitize_NeverLeaksTheSecretValue()
    {
        const string secret = "SUPERSECRET_pw_9000";
        var sanitized = EndpointUri.Sanitize(
            $"amqp://svc:{secret}@broker:5672/v?password={secret}&sslKeyPassword={secret}");
        sanitized.Should().NotContain(secret);
        sanitized.Should().Contain("****");
    }

    // --- EndpointUri.ToMaskedUriString — used by connector {Uri} logs ------

    [Fact]
    public void ToMaskedUriString_FullyRedacts_NoPartialFirstTwoChars()
    {
        var uri = EndpointUriParser.Parse("rabbitmq://q?password=abcdef123");
        var masked = uri.ToMaskedUriString();

        masked.Should().Contain("password=****");
        masked.Should().NotContain("ab****");   // no first-2-char disclosure
        masked.Should().NotContain("abcdef123");
    }

    [Fact]
    public void ToMaskedUriString_MasksBindPassword_TheLdapLeak()
    {
        var uri = EndpointUriParser.Parse("ldap://host:389?bindDn=cn=admin&bindPassword=svcP4ss");
        var masked = uri.ToMaskedUriString();

        masked.Should().NotContain("svcP4ss");
        masked.Should().Contain("****");
    }

    [Fact]
    public void ToMaskedUriString_MasksUserInfoPassword()
    {
        var uri = EndpointUriParser.Parse("ldap://cn=admin:s3cr3t@host:389/dc=x");
        var masked = uri.ToMaskedUriString();

        masked.Should().NotContain("s3cr3t");
        masked.Should().Contain("****");
    }

    // --- RedactSecrets — free-text / connection-string / exception messages ---

    [Theory]
    [InlineData("Server=db;Password=p4ss;Database=x", "Server=db;Password=****;Database=x")]
    [InlineData("Server=db;Pwd=p4ss;", "Server=db;Pwd=****;")]
    [InlineData("Endpoint=sb://ns;SharedAccessKey=abc123", "Endpoint=sb://ns;SharedAccessKey=****")]
    [InlineData("Login failed for host=db user=admin", "Login failed for host=db user=admin")]
    [InlineData("no assignments here", "no assignments here")]
    public void RedactSecrets_MasksOnlySensitiveAssignments(string input, string expected)
    {
        EndpointUri.RedactSecrets(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("None of the endpoints were reachable: amqp://svc:Sup3rS3cret@broker:5672/vhost",
                "None of the endpoints were reachable: amqp://svc:****@broker:5672/vhost")]
    [InlineData("connect to 'redis://default:pw@cache:6379' failed", "connect to 'redis://default:****@cache:6379' failed")]
    [InlineData("a://u:p@h1 then b://v:q@h2?password=x", "a://u:****@h1 then b://v:****@h2?password=****")]
    [InlineData("ftp://anonymous@host/dir", "ftp://anonymous@host/dir")]
    [InlineData("see https://example.com/a?b=c", "see https://example.com/a?b=c")]
    [InlineData("Endpoint=amqps://u:p@ns;SharedAccessKey=k", "Endpoint=amqps://u:****@ns;SharedAccessKey=****")]
    public void RedactSecrets_MasksThePasswordOfAQuotedUri(string input, string expected)
    {
        EndpointUri.RedactSecrets(input).Should().Be(expected);
    }

    [Fact]
    public void RedactSecrets_KeepsNonSecretKeysAndSurroundingText()
    {
        var redacted = EndpointUri.RedactSecrets(
            "A network error occurred: Server=tcp:db,1433;User ID=svc;Password=Sup3rS3cret;Encrypt=True");

        redacted.Should().NotContain("Sup3rS3cret");
        redacted.Should().Contain("Server=tcp:db,1433");
        redacted.Should().Contain("User ID=svc");
        redacted.Should().Contain("Encrypt=True");
        redacted.Should().Contain("Password=****");
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void RedactSecrets_EmptyOrNull_DoesNotThrow(string? text)
    {
        EndpointUri.RedactSecrets(text).Should().Be(string.Empty);
    }

    // --- RedactSecrets — JSON pairs ---

    [Theory]
    [InlineData("""{"token":"abc","id":37}""", """{"token":"****","id":37}""")]
    [InlineData("""{"PassWord" : "p4 ss;x&y"}""", """{"PassWord" : "****"}""")]
    [InlineData("""{"token": 12345, "id": 37}""", """{"token": ****, "id": 37}""")]
    [InlineData("""{"token":-1.5e+3}""", """{"token":****}""")]
    [InlineData("{\"token\"\r\n  :\t\"abc\",\r\n \"id\":1}", "{\"token\"\r\n  :\t\"****\",\r\n \"id\":1}")]
    [InlineData("""{"user":{"name":"svc","password":"p4ss"},"id":1}""", """{"user":{"name":"svc","password":"****"},"id":1}""")]
    [InlineData("""[{"token":"a1"},{"token":"b2"}]""", """[{"token":"****"},{"token":"****"}]""")]
    [InlineData("""{"credentials":{"pin":"1}","list":[1,2]},"id":1}""", """{"credentials":****,"id":1}""")]
    [InlineData("""{"tokens":["a]1","b2"],"id":1}""", """{"tokens":****,"id":1}""")]
    public void RedactSecrets_MasksTheValueOfASecretJsonPair(string input, string expected)
    {
        EndpointUri.RedactSecrets(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("""{"password":"a\"b","id":1}""", """{"password":"****","id":1}""")]
    [InlineData("""{"password":"a\\","id":1}""", """{"password":"****","id":1}""")]
    [InlineData("""{"password":"a\\\"b","id":1}""", """{"password":"****","id":1}""")]
    [InlineData("""{"body":"{\"token\":\"a\\\"b\",\"id\":1}","n":2}""", """{"body":"{\"token\":\"****\",\"id\":1}","n":2}""")]
    [InlineData("""{"body":"{\"token\":\"a\\\\\",\"id\":1}","n":2}""", """{"body":"{\"token\":\"****\",\"id\":1}","n":2}""")]
    public void RedactSecrets_JsonValue_AnEscapedQuoteDoesNotEndTheMask(string input, string expected)
    {
        EndpointUri.RedactSecrets(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("""{"id":1,"password":"p4ss and the rest is c""", """{"id":1,"password":"****""")]
    [InlineData("""{"id":1,"password":"p4ss\""", """{"id":1,"password":"****""")]
    [InlineData("""{"id":1,"token":123""", """{"id":1,"token":****""")]
    [InlineData("""{"credentials":{"pin":"12""", """{"credentials":****""")]
    [InlineData("""{"password":p4ss word,"id":1}""", """{"password":****""")]
    [InlineData("""{"password":'p4ss',"id":1}""", """{"password":****""")]
    public void RedactSecrets_BrokenJsonValue_IsMaskedToTheEnd(string input, string expected)
    {
        EndpointUri.RedactSecrets(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("12:30:05 order 37: see http://host:8080/a")]
    [InlineData("token: the header is missing")]
    [InlineData("""{"id":37,"error":"order is locked: retry","at":"12:30:05"}""")]
    [InlineData("""{"token":"","id":1}""")]
    [InlineData("""expected "name": a string, got 5""")]
    [InlineData("\":\" and \"a\\\" : \\ : ::")]
    public void RedactSecrets_LeavesOtherTextWithColonsAsItIs(string text)
    {
        EndpointUri.RedactSecrets(text).Should().Be(text);
    }

    [Fact]
    public void RedactSecrets_OnAMaskedJsonText_ChangesNothing()
    {
        var once = EndpointUri.RedactSecrets("""{"token":12,"a":{"password":"x"},"credentials":{"pin":1},"id":1}""");

        once.Should().Be("""{"token":****,"a":{"password":"****"},"credentials":****,"id":1}""");
        EndpointUri.RedactSecrets(once).Should().Be(once);
    }

    [Fact]
    public void RedactSecrets_MasksJsonPairsAndAssignmentsInOneText()
    {
        EndpointUri.RedactSecrets("""Password=p1; reply {"token":"t1","url":"amqp://u:p2@h"}""")
            .Should().Be("""Password=****; reply {"token":"****","url":"amqp://u:****@h"}""");
    }

    // --- ErrorBodyText — XML elements of a reply body ---

    private static string BodyText(string body) =>
        ErrorBodyText.Of(System.Text.Encoding.UTF8.GetBytes(body), "text/xml", EndpointUri.RedactBody);

    [Theory]
    [InlineData("<a><password>p4ss</password><id>1</id></a>", "<a><password>****</password><id>1</id></a>")]
    [InlineData("<soap:PassWord xmlns:soap=\"urn:a>b\" Type='x'>p4ss</soap:PassWord >", "<soap:PassWord xmlns:soap=\"urn:a>b\" Type='x'>****</soap:PassWord >")]
    [InlineData("<credentials><user>u</user><pin>1</pin></credentials><id>1</id>", "<credentials>****</credentials><id>1</id>")]
    [InlineData("<token>a<token>b</token><token/>c</token><id>1</id>", "<token>****</token><id>1</id>")]
    [InlineData("<token><![CDATA[a</token>b]]>c</token><id>1</id>", "<token>****</token><id>1</id>")]
    [InlineData("<token><!-- </token> -->c</token><id>1</id>", "<token>****</token><id>1</id>")]
    [InlineData("""{"body":"<token>a<\/token><id>1<\/id>"}""", """{"body":"<token>****<\/token><id>1<\/id>"}""")]
    [InlineData("<a><password>p4ss</passw", "<a><password>****")]
    [InlineData("<a><password><![CDATA[p4ss</password>", "<a><password>****")]
    [InlineData("<a><password>p4ss</a><id>1</id>", "<a><password>****")]
    [InlineData("<a><password hint=\"p4ss></password>", "<a><password****")]
    public void ErrorBodyText_MasksTheContentOfASecretXmlElement(string input, string expected)
    {
        BodyText(input).Should().Be(expected);
        BodyText(expected).Should().Be(expected, "a masked text is not masked further");
    }

    [Theory]
    [InlineData("No service for type IOptions<TokenOptions> has been registered.", "No service for type IOptions<TokenOptions>****")]
    [InlineData("Task<AccessToken> was canceled after List<Secret> was read", "Task<AccessToken>****")]
    public void AGenericTypeWithASecretName_StaysInAMessage_AndIsAnElementInAReplyBody(string text, string asBody)
    {
        EndpointUri.RedactSecrets(text).Should().Be(text);
        BodyText(text).Should().Be(asBody);
    }

    [Theory]
    [InlineData("""Get "https://host/oauth/token": dial tcp 10.0.0.1:443: connection refused""")]
    [InlineData("""open "/var/run/secrets/app/token": permission denied""")]
    [InlineData("""the header "token is missing": retry later""")]
    public void AQuotedTextThatIsNoName_IsNoJsonKey(string text)
    {
        EndpointUri.RedactSecrets(text).Should().Be(text);
        BodyText(text).Should().Be(text);
    }

    [Theory]
    [InlineData("access_token")]
    [InlineData("client-secret")]
    [InlineData("db.password")]
    public void ANameOfLettersDigitsAndSeparators_IsAJsonKey(string key)
    {
        EndpointUri.RedactSecrets($$"""{"{{key}}":"v1","id":1}""").Should().Be($$"""{"{{key}}":"****","id":1}""");
    }

    [Theory]
    [InlineData("""{"url":"amqp:\/\/user:p4ss@host","id":1}""", """{"url":"amqp:\/\/user:****@host","id":1}""")]
    [InlineData("""{"url":"amqp:\/\/host:5672\/v"}""", """{"url":"amqp:\/\/host:5672\/v"}""")]
    [InlineData("""{"urls":"a:\/\/u:p1@h1,b:\/\/v:q1@h2"}""", """{"urls":"a:\/\/u:****@h1,b:\/\/v:****@h2"}""")]
    [InlineData("""{"body":"{\"url\":\"amqp:\\\/\\\/user:p4ss@host\"}"}""", """{"body":"{\"url\":\"amqp:\\\/\\\/user:****@host\"}"}""")]
    public void AnAddressWithEscapedSlashes_LosesItsPassword(string input, string expected)
    {
        EndpointUri.RedactSecrets(input).Should().Be(expected);
        BodyText(input).Should().Be(expected);
    }

    // --- RedactSecrets — quoted values after '=' ---

    [Theory]
    [InlineData("password=\"p4 ss;x\" id=\"1\"", "password=\"****\" id=\"1\"")]
    [InlineData("password='p4 \"ss' id='1'", "password='****' id='1'")]
    [InlineData("<user ns:password = \"p4ss\" id=\"1\"/>", "<user ns:password = \"****\" id=\"1\"/>")]
    [InlineData("""password="a\"b" id=1""", """password="****" id=1""")]
    [InlineData("""password="a\\" id=1""", """password="****" id=1""")]
    [InlineData("""Password="a""b;c";Database=x""", """Password="****";Database=x""")]
    [InlineData("""{"xml":"<a token=\"t\\\"1\" id=\"1\"/>"}""", """{"xml":"<a token=\"****\" id=\"1\"/>"}""")]
    [InlineData("conn=\"Server=db;Password='a;b';Database=x\"", "conn=\"Server=db;Password='****';Database=x\"")]
    [InlineData("id=1 password=\"p4ss and the rest is c", "id=1 password=\"****")]
    public void RedactSecrets_MasksAQuotedValueOfASecretAssignment(string input, string expected)
    {
        EndpointUri.RedactSecrets(input).Should().Be(expected);
        EndpointUri.RedactSecrets(expected).Should().Be(expected, "a masked text is not masked further");
    }

    [Theory]
    [InlineData("<order id=\"37\" state='locked'><note>a=b: \"c\"</note><![CDATA[x<y]]></order>")]
    [InlineData("<password></password><token/><token />")]
    [InlineData("a < b and token > c, Func<CancellationToken, Task>")]
    [InlineData("expected name=\"value\" or name='value', got = \"x\" and password=\"\"")]
    public void RedactSecrets_LeavesOtherXmlAndQuotedTextAsItIs(string text)
    {
        EndpointUri.RedactSecrets(text).Should().Be(text);
        BodyText(text).Should().Be(text);
    }

    // --- IsSensitiveKey ----------------------------------------------------

    [Theory]
    [InlineData("password")]
    [InlineData("bindPassword")]
    [InlineData("sslKeyPassword")]
    [InlineData("proxyPassword")]
    [InlineData("clientCertPassword")]
    [InlineData("passphrase")]
    [InlineData("privateKeyPassphrase")]
    [InlineData("secret")]
    [InlineData("clientSecret")]
    [InlineData("sessionToken")]
    [InlineData("authToken")]
    [InlineData("apiKey")]
    [InlineData("accessKey")]
    [InlineData("sharedAccessKey")]
    [InlineData("connectionString")]
    [InlineData("credentialPath")]
    [InlineData("saslJaasConfig")]
    public void IsSensitiveKey_KnownSecretNames_ReturnTrue(string key)
    {
        EndpointUri.IsSensitiveKey(key).Should().BeTrue();
    }

    [Theory]
    [InlineData("host")]
    [InlineData("port")]
    [InlineData("username")]       // Camel keeps username visible
    [InlineData("routingKey")]     // must not trip bare "key"
    [InlineData("partitionKey")]
    [InlineData("clientId")]
    [InlineData("groupId")]
    [InlineData("brokers")]
    [InlineData("topic")]
    [InlineData("concurrentConsumers")]
    public void IsSensitiveKey_BenignNames_ReturnFalse(string key)
    {
        EndpointUri.IsSensitiveKey(key).Should().BeFalse();
    }

    [Fact]
    public void AddSensitiveKeys_RegistersCustomName()
    {
        EndpointUri.IsSensitiveKey("zzzConnectorPrivateHandle").Should().BeFalse();
        EndpointUri.AddSensitiveKeys("zzzConnectorPrivateHandle");
        EndpointUri.IsSensitiveKey("zzzConnectorPrivateHandle").Should().BeTrue();

        EndpointUri.Sanitize("x://y?zzzConnectorPrivateHandle=topsecret")
            .Should().Be("x://y?zzzConnectorPrivateHandle=****");
    }

    // --- [Sensitive] declaration drives masking ---------------------------

    /// <summary>
    /// Options type whose credential is named so that the name-keyword heuristic can NOT catch it —
    /// only the <see cref="SensitiveAttribute"/> declaration can. Mirrors the real-world case that
    /// caused the original leak (<c>bindPassword</c> was a secret nobody had put on the list).
    /// </summary>
    private sealed class DeclaredSecretOptions : EndpointOptions
    {
        public string? Wibble { get; set; }

        [Sensitive]
        public string? Wobble { get; set; }

        public override void Validate() { }
    }

    [Fact]
    public void SensitiveAttribute_IsHarvestedOnBind_AndDrivesMasking()
    {
        // "wobble" matches none of the built-in keywords — before binding it is not sensitive.
        EndpointUri.IsSensitiveKey("wobble").Should().BeFalse();

        var uri = EndpointUriParser.Parse("demo://x?wibble=visible&wobble=T0PSECRET");
        new DeclaredSecretOptions().BindFromUri(uri.RawParameters);

        // Binding the options type harvested its [Sensitive] declarations.
        EndpointUri.IsSensitiveKey("wobble").Should().BeTrue();

        var sanitized = EndpointUri.Sanitize("demo://x?wibble=visible&wobble=T0PSECRET");
        sanitized.Should().Be("demo://x?wibble=visible&wobble=****");
        sanitized.Should().NotContain("T0PSECRET");
    }

    // --- Safety invariant: routing keys stay RAW --------------------------

    [Fact]
    public void NormalizedKey_KeepsRawValues_ForRoutingIdentity()
    {
        // Masking is display-only. The dictionary/cache key that drives routing
        // must remain byte-identical to the raw URI, or endpoints stop matching.
        var parsed = EndpointUriParser.Parse("kafka://orders?password=raw_secret&groupId=g");
        parsed.NormalizedKey.Should().Contain("raw_secret");
        parsed.RawParameters["password"].Should().Be("raw_secret");
    }

    // --- Start and stop lines and a userinfo password after leading slashes ----

    [Theory]
    [InlineData("http:/user:s3cr3t@host.invalid/orders", "http:/user:****@host.invalid/orders")]
    [InlineData("http:///user:s3cr3t@host.invalid/orders", "http:/user:****@host.invalid/orders")]
    [InlineData("http://user:s3cr3t@host.invalid/orders", "http:user:****@host.invalid/orders")]
    public void UserInfoPasswordAfterLeadingSlashes_IsMasked(string raw, string expected)
    {
        EndpointUriParser.Parse(raw).ToString().Should().Be(expected);
        EndpointUri.Sanitize(EndpointUriParser.Parse(raw).ToString()).Should().NotContain("s3cr3t");
    }

    [Fact]
    public async Task EndpointStartedLine_KeepsASecretHoldingAnAmpersandMasked()
    {
        // The line was built from NormalizedKey, whose values are not escaped: a secret holding '&' was split there, and
        // the part after it was shown.
        var capture = new CapturingLoggerProvider();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(capture).SetMinimumLevel(LogLevel.Information));
        await using (var context = new RouteContext(loggerFactory: loggerFactory))
        {
            context.AddComponent(new SecretComponent());
            context.GetEndpoint("secret://queue?group=a&password=s3c%26ret");
            await context.Start();
            await context.Stop();
        }

        var lines = capture.Entries.Select(e => e.Message).Where(m => m.Contains("secret:", StringComparison.Ordinal)).ToList();
        lines.Should().Contain(l => l.StartsWith("Endpoint ", StringComparison.Ordinal) && l.Contains("password=****", StringComparison.Ordinal));
        lines.Should().NotContain(l => l.Contains("s3c", StringComparison.Ordinal) || l.Contains("&ret", StringComparison.Ordinal));
    }

    private sealed class SecretComponent : ComponentBase
    {
        public override string Scheme => "secret";
        public override IEndpoint CreateEndpoint(EndpointUri uri) => new SecretEndpoint(uri, this);
    }

    private sealed class SecretOptions : EndpointOptions
    {
        public override void Validate() { }
    }

    private sealed class SecretEndpoint(EndpointUri uri, IComponent component)
        : EndpointBase<SecretOptions>(uri, component, new SecretOptions())
    {
        public override IProducer CreateProducer() => throw new NotSupportedException();
        public override IConsumer CreateConsumer(IProcessor processor) => throw new NotSupportedException();
    }
}

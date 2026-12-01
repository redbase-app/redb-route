using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml;
using redb.Route.As4;
using redb.Route.As4.Mime;
using redb.Route.As4.Security;

namespace redb.Route.Tests.As4;

/// <summary>
/// Ф1: what we sign and encrypt, we decrypt and verify — through the wire format (serialized, parsed back),
/// for every key reference form, and every tampering is refused for its own reason. Keys are generated
/// in memory; no harness needed.
/// </summary>
public class As4SecurityRoundTripTests
{
    private static readonly X509Certificate2 Sender = KeyPair("CN=sender.as4.test");
    private static readonly X509Certificate2 Receiver = KeyPair("CN=receiver.as4.test");
    private static readonly X509Certificate2 Stranger = KeyPair("CN=stranger.as4.test");
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("<invoice xmlns=\"urn:example\"><total>42</total></invoice>");

    [Theory]
    [InlineData(As4KeyReference.BinarySecurityToken)]
    [InlineData(As4KeyReference.IssuerSerial)]
    [InlineData(As4KeyReference.KeyIdentifier)]
    public void SignEncrypt_ThenDecryptVerify_ReturnsThePayload(As4KeyReference form)
    {
        var received = Transfer(Build(form, timestamp: true));

        var decrypted = As4SecurityEngine.Decrypt(received, [Receiver]);
        var verification = As4SecurityEngine.Verify(received, [PublicOnly(Sender)], Tolerance, DateTimeOffset.UtcNow);

        decrypted.Should().ContainSingle();
        verification.Signer.Thumbprint.Should().Be(Sender.Thumbprint);
        verification.References.Should().HaveCount(4);   // eb:Messaging, Body, wsu:Timestamp, attachment
        var part = received.Parts[decrypted[0]];
        part.ContentType.Should().Be("application/gzip");
        Gunzip(part.ToArray()).Should().Equal(Payload);
    }

    [Fact]
    public void WhatWeSend_NamesExactlyTheAlgorithmsAndTransformsOfTheProfile()
    {
        // What a conformance test driver reads off a message the SUT sent (eDelivery AS4 1.16 §3.2.6; testing service
        // 2026.06: encryption algorithm, signature algorithm, attachment signing and encryption transforms, WSS 1.1).
        var envelope = Build(As4KeyReference.BinarySecurityToken, timestamp: false).Message.Envelope;
        string[] Algorithms(string localName, string ns) => envelope.GetElementsByTagName(localName, ns)
            .Cast<XmlElement>().Select(e => e.GetAttribute("Algorithm")).ToArray();

        envelope.DocumentElement!.NamespaceURI.Should().Be("http://www.w3.org/2003/05/soap-envelope", "SOAP 1.2");
        // Payloads travel as attachments: the SOAP body is empty, and it is signed all the same (AS4_CP_TA05, TA12).
        var body = (XmlElement)envelope.GetElementsByTagName("Body", "http://www.w3.org/2003/05/soap-envelope")[0]!;
        body.HasChildNodes.Should().BeFalse();
        var bodyId = body.GetAttribute("Id", WsSecurityNames.Wsu);
        envelope.GetElementsByTagName("Reference", WsSecurityNames.Ds).Cast<XmlElement>().Select(r => r.GetAttribute("URI"))
            .Should().Contain("#" + bodyId);

        // Signature: RSA-SHA256 over SHA-256 digests, exclusive canonicalization; the attachment by its content.
        Algorithms("SignatureMethod", WsSecurityNames.Ds).Should().Equal("http://www.w3.org/2001/04/xmldsig-more#rsa-sha256");
        Algorithms("CanonicalizationMethod", WsSecurityNames.Ds).Should().Equal("http://www.w3.org/2001/10/xml-exc-c14n#");
        Algorithms("DigestMethod", WsSecurityNames.Ds).Should().OnlyContain(a => a == "http://www.w3.org/2001/04/xmlenc#sha256");
        var references = envelope.GetElementsByTagName("Reference", WsSecurityNames.Ds).Cast<XmlElement>().ToList();
        references.Select(r => r.GetAttribute("URI")).Should().Contain("cid:payload-1@redb.test");
        references.Single(r => r.GetAttribute("URI").StartsWith("cid:", StringComparison.Ordinal))
            .GetElementsByTagName("Transform", WsSecurityNames.Ds).Cast<XmlElement>().Select(t => t.GetAttribute("Algorithm"))
            .Should().Equal("http://docs.oasis-open.org/wss/oasis-wss-SwAProfile-1.1#Attachment-Content-Signature-Transform");

        // Key transport: RSA-OAEP with MGF1-SHA256 and a SHA-256 digest (XML Encryption 1.1).
        var encryptedKey = (XmlElement)envelope.GetElementsByTagName("EncryptedKey", WsSecurityNames.Xenc)[0]!;
        var keyMethod = (XmlElement)encryptedKey.GetElementsByTagName("EncryptionMethod", WsSecurityNames.Xenc)[0]!;
        keyMethod.GetAttribute("Algorithm").Should().Be("http://www.w3.org/2009/xmlenc11#rsa-oaep");
        ((XmlElement)keyMethod.GetElementsByTagName("MGF", WsSecurityNames.Xenc11)[0]!).GetAttribute("Algorithm")
            .Should().Be("http://www.w3.org/2009/xmlenc11#mgf1sha256");
        ((XmlElement)keyMethod.GetElementsByTagName("DigestMethod", WsSecurityNames.Ds)[0]!).GetAttribute("Algorithm")
            .Should().Be("http://www.w3.org/2001/04/xmlenc#sha256");

        // Payload: AES-128-GCM, the ciphertext in place of the attachment's content, the attachment content only.
        var encryptedData = (XmlElement)envelope.GetElementsByTagName("EncryptedData", WsSecurityNames.Xenc)[0]!;
        encryptedData.GetAttribute("Type").Should().Be("http://docs.oasis-open.org/wss/oasis-wss-SwAProfile-1.1#Attachment-Content-Only");
        ((XmlElement)encryptedData.GetElementsByTagName("EncryptionMethod", WsSecurityNames.Xenc)[0]!).GetAttribute("Algorithm")
            .Should().Be("http://www.w3.org/2009/xmlenc11#aes128-gcm");
        var cipherReference = (XmlElement)encryptedData.GetElementsByTagName("CipherReference", WsSecurityNames.Xenc)[0]!;
        cipherReference.GetAttribute("URI").Should().Be("cid:payload-1@redb.test");
        cipherReference.GetElementsByTagName("Transform", WsSecurityNames.Ds).Cast<XmlElement>().Select(t => t.GetAttribute("Algorithm"))
            .Should().Equal("http://docs.oasis-open.org/wss/oasis-wss-SwAProfile-1.1#Attachment-Ciphertext-Transform");

        // Only the payload is encrypted: the ebMS header travels in the clear (profile §3.2.6).
        envelope.GetElementsByTagName("Messaging", WsSecurityNames.Eb).Count.Should().Be(1);
        envelope.GetElementsByTagName("EncryptedData", WsSecurityNames.Xenc).Count.Should().Be(1);
    }

    [Fact]
    public void Sign_ReturnsTheReferencesTheReceiverSees()
    {
        var sent = Build(As4KeyReference.BinarySecurityToken, timestamp: false);
        var sentReferences = sent.References.Select(r => r.OuterXml).ToList();

        var received = Transfer(sent.Message);
        As4SecurityEngine.Decrypt(received, [Receiver]);
        var verification = As4SecurityEngine.Verify(received, [PublicOnly(Sender)], Tolerance, DateTimeOffset.UtcNow);

        verification.References.Select(r => r.OuterXml).Should().Equal(sentReferences);
    }

    [Fact]
    public void Verify_TamperedHeaderAfterSigning_IsRefused()
    {
        var received = Transfer(Build(As4KeyReference.BinarySecurityToken, timestamp: false));
        As4SecurityEngine.Decrypt(received, [Receiver]);
        ((XmlElement)received.Envelope.GetElementsByTagName("Action", WsSecurityNames.Eb)[0]!).InnerText = "Refund";

        var act = () => As4SecurityEngine.Verify(received, [PublicOnly(Sender)], Tolerance, DateTimeOffset.UtcNow);
        act.Should().Throw<CryptographicException>().WithMessage("*digest of*does not match*");
    }

    [Fact]
    public void Verify_TamperedSignedInfo_IsRefused()
    {
        var received = Transfer(Build(As4KeyReference.BinarySecurityToken, timestamp: false));
        As4SecurityEngine.Decrypt(received, [Receiver]);
        // Rewriting a digest value together with the element it covers leaves the references consistent; only
        // the signature over SignedInfo can notice.
        var digest = (XmlElement)received.Envelope.GetElementsByTagName("DigestValue", WsSecurityNames.Ds)[0]!;
        digest.InnerText = Convert.ToBase64String(new byte[32]);

        var act = () => As4SecurityEngine.Verify(received, [PublicOnly(Sender)], Tolerance, DateTimeOffset.UtcNow);
        act.Should().Throw<CryptographicException>().WithMessage("The signature does not verify.");
    }

    [Theory]
    // The signature over SignedInfo is checked first, and a DigestValue is part of SignedInfo.
    [InlineData("SignatureValue", "ds:SignatureValue is not valid base64.")]
    [InlineData("DigestValue", "The signature does not verify.")]
    public void Verify_ValueThatIsNotBase64_IsRefusedAsASecurityFailure(string element, string reason)
    {
        // A security failure (EBMS:0101), not an unexpected failure of the receiver (AS4_CP_TA66).
        var received = Transfer(Build(As4KeyReference.BinarySecurityToken, timestamp: false));
        As4SecurityEngine.Decrypt(received, [Receiver]);
        ((XmlElement)received.Envelope.GetElementsByTagName(element, WsSecurityNames.Ds)[0]!).InnerText = "not*base64!";

        var act = () => As4SecurityEngine.Verify(received, [PublicOnly(Sender)], Tolerance, DateTimeOffset.UtcNow);
        act.Should().Throw<CryptographicException>().WithMessage(reason);
    }

    [Fact]
    public void Verify_SignatureValueThatIsNotBase64_IsAMalformedSignatureValue()
    {
        // AS4_CP_TA66: answered with EBMS:0102; a value that decodes and does not verify stays EBMS:0101.
        var received = Transfer(Build(As4KeyReference.BinarySecurityToken, timestamp: false));
        As4SecurityEngine.Decrypt(received, [Receiver]);
        ((XmlElement)received.Envelope.GetElementsByTagName("SignatureValue", WsSecurityNames.Ds)[0]!).InnerText = "not*base64!";

        var act = () => As4SecurityEngine.Verify(received, [PublicOnly(Sender)], Tolerance, DateTimeOffset.UtcNow);
        act.Should().Throw<MalformedSignatureValueException>();
    }

    [Fact]
    public void Decrypt_CipherValueThatIsNotBase64_IsRefusedAsASecurityFailure()
    {
        var received = Transfer(Build(As4KeyReference.BinarySecurityToken, timestamp: false));
        ((XmlElement)received.Envelope.GetElementsByTagName("CipherValue", WsSecurityNames.Xenc)[0]!).InnerText = "not*base64!";

        var act = () => As4SecurityEngine.Decrypt(received, [Receiver]);
        act.Should().Throw<CryptographicException>().WithMessage("xenc:CipherValue is not valid base64.");
    }

    // A value whose last character has non-zero unused bits decodes to the right bytes on .NET 10, so without the check the
    // message below would decrypt and verify there and be refused on .NET 11. XML Schema base64Binary forbids that spelling:
    // refused on every runtime, for the same reason as any other malformed value.

    [Fact]
    public void Verify_SignatureValueWithUnusedBitsSet_IsAMalformedSignatureValue()
    {
        var received = Transfer(Build(As4KeyReference.BinarySecurityToken, timestamp: false));
        As4SecurityEngine.Decrypt(received, [Receiver]);
        var value = (XmlElement)received.Envelope.GetElementsByTagName("SignatureValue", WsSecurityNames.Ds)[0]!;
        value.InnerText = As4TestMessages.WithUnusedBitsSet(value.InnerText);

        var act = () => As4SecurityEngine.Verify(received, [PublicOnly(Sender)], Tolerance, DateTimeOffset.UtcNow);
        act.Should().Throw<MalformedSignatureValueException>().WithMessage("ds:SignatureValue is not valid base64.");
    }

    [Fact]
    public void Verify_DigestValueWithUnusedBitsSet_IsRefused()
    {
        var received = Transfer(Build(As4KeyReference.BinarySecurityToken, timestamp: false));
        As4SecurityEngine.Decrypt(received, [Receiver]);
        var digest = (XmlElement)received.Envelope.GetElementsByTagName("DigestValue", WsSecurityNames.Ds)[0]!;
        digest.InnerText = As4TestMessages.WithUnusedBitsSet(digest.InnerText);
        Resign(received.Envelope, Sender);   // SignedInfo itself verifies, only the digest value is judged

        var act = () => As4SecurityEngine.Verify(received, [PublicOnly(Sender)], Tolerance, DateTimeOffset.UtcNow);
        act.Should().Throw<CryptographicException>().WithMessage("ds:DigestValue is not valid base64.");
    }

    [Fact]
    public void Decrypt_CipherValueWithUnusedBitsSet_IsRefused()
    {
        var received = Transfer(Build(As4KeyReference.BinarySecurityToken, timestamp: false));
        var value = (XmlElement)received.Envelope.GetElementsByTagName("CipherValue", WsSecurityNames.Xenc)[0]!;
        value.InnerText = As4TestMessages.WithUnusedBitsSet(value.InnerText);

        var act = () => As4SecurityEngine.Decrypt(received, [Receiver]);
        act.Should().Throw<CryptographicException>().WithMessage("xenc:CipherValue is not valid base64.");
    }

    [Fact]
    public void Verify_SignedByAStranger_IsRefused()
    {
        var received = Transfer(Build(As4KeyReference.BinarySecurityToken, timestamp: false));
        As4SecurityEngine.Decrypt(received, [Receiver]);

        var act = () => As4SecurityEngine.Verify(received, [PublicOnly(Stranger)], Tolerance, DateTimeOffset.UtcNow);
        act.Should().Throw<CryptographicException>().WithMessage("*not one of the partner's*");
    }

    [Theory]
    [InlineData(As4KeyReference.BinarySecurityToken)]
    [InlineData(As4KeyReference.IssuerSerial)]
    public void Verify_SignedWithTheCertificateOfAnotherKnownParty_IsNotAuthorized(As4KeyReference form)
    {
        // AS4_CP_TA78: a certificate the node trusts, but not the sender's: EBMS:0004, not 0101.
        var received = Transfer(Build(form, timestamp: false));
        As4SecurityEngine.Decrypt(received, [Receiver]);

        var act = () => As4SecurityEngine.Verify(received, [PublicOnly(Stranger)], Tolerance, DateTimeOffset.UtcNow,
            trustedElsewhere: [PublicOnly(Sender)]);
        act.Should().Throw<SignerNotAuthorizedException>();
    }

    [Theory]
    [InlineData(As4KeyReference.BinarySecurityToken)]
    [InlineData(As4KeyReference.IssuerSerial)]
    public void Verify_SignedWithACertificateOfATrustedAuthority_IsNotAuthorized(As4KeyReference form)
    {
        // The certificate itself is known nowhere; with an issuer-serial reference only its issuer is seen.
        var (authority, otherParty) = IssuedByAnAuthority();
        var received = Transfer(Build(form, timestamp: false, otherParty));
        As4SecurityEngine.Decrypt(received, [Receiver]);

        var act = () => As4SecurityEngine.Verify(received, [PublicOnly(Sender)], Tolerance, DateTimeOffset.UtcNow,
            trustedElsewhere: [authority]);
        act.Should().Throw<SignerNotAuthorizedException>();
    }

    [Theory]
    [InlineData(As4KeyReference.BinarySecurityToken)]
    [InlineData(As4KeyReference.IssuerSerial)]
    public void Verify_AStrangerBesideTrustedAuthorities_StaysAnAuthenticationFailure(As4KeyReference form)
    {
        // AS4_CP_TA77: issued by an authority the node does not trust; and a self-signed impostor whose issuer name is
        // the subject of a trusted certificate that is no authority.
        var (authority, _) = IssuedByAnAuthority();
        var impostor = KeyPair(Sender.Subject);
        var received = Transfer(Build(form, timestamp: false, impostor));
        As4SecurityEngine.Decrypt(received, [Receiver]);

        var act = () => As4SecurityEngine.Verify(received, [PublicOnly(Stranger)], Tolerance, DateTimeOffset.UtcNow,
            trustedElsewhere: [authority, PublicOnly(Sender)]);
        act.Should().Throw<CryptographicException>().WithMessage("*not one of the partner's*")
            .Which.Should().NotBeOfType<SignerNotAuthorizedException>();
    }

    [Fact]
    public void Verify_AttachmentSignedWithAttachmentComplete_IsAnUnsupportedTransform()
    {
        // AS4_CP_TA72: a valid signature whose attachment reference uses the transform the profile forbids: EBMS:0102.
        var received = Transfer(Build(As4KeyReference.BinarySecurityToken, timestamp: false));
        As4SecurityEngine.Decrypt(received, [Receiver]);
        var transform = received.Envelope.GetElementsByTagName("Transform", WsSecurityNames.Ds).Cast<XmlElement>()
            .Single(t => t.GetAttribute("Algorithm") == "http://docs.oasis-open.org/wss/oasis-wss-SwAProfile-1.1#Attachment-Content-Signature-Transform");
        transform.SetAttribute("Algorithm", "http://docs.oasis-open.org/wss/oasis-wss-SwAProfile-1.1#Attachment-Complete-Signature-Transform");
        Resign(received.Envelope, Sender);

        var act = () => As4SecurityEngine.Verify(received, [PublicOnly(Sender)], Tolerance, DateTimeOffset.UtcNow);
        act.Should().Throw<UnsupportedAttachmentTransformException>().WithMessage("*Attachment-Complete*not supported*");
    }

    [Theory]
    [InlineData(As4KeyReference.BinarySecurityToken)]
    [InlineData(As4KeyReference.IssuerSerial)]
    public void Verify_AStrangerWithThePartnersSubject_IsRefused(As4KeyReference form)
    {
        // Same subject (and, self-signed, the same issuer name) as the partner, another key and serial number.
        var impostor = KeyPair(Sender.Subject);
        var received = Transfer(Build(form, timestamp: false, impostor));
        As4SecurityEngine.Decrypt(received, [Receiver]);

        var act = () => As4SecurityEngine.Verify(received, [PublicOnly(Sender)], Tolerance, DateTimeOffset.UtcNow);
        act.Should().Throw<CryptographicException>().WithMessage("*not one of the partner's*");
    }

    [Theory]
    [InlineData(2 * 365, "*expired*")]      // past NotAfter (the certificate lives a year)
    [InlineData(-2, "*not yet valid*")]     // before NotBefore (a day before issue)
    public void Verify_OutsideTheSignersValidity_IsRefused(int daysFromNow, string reason)
    {
        // Domibus default (domibus.sender.certificate.validation.onreceiving=true): a pinned certificate is still
        // checked for its validity period. The time is the verifier's clock, the same one the timestamp is checked by.
        var received = Transfer(Build(As4KeyReference.BinarySecurityToken, timestamp: false));
        As4SecurityEngine.Decrypt(received, [Receiver]);

        var act = () => As4SecurityEngine.Verify(received, [PublicOnly(Sender)], Tolerance, DateTimeOffset.UtcNow.AddDays(daysFromNow));
        act.Should().Throw<CryptographicException>().WithMessage(reason);
    }

    [Fact]
    public void Verify_ExpiredTimestamp_IsRefused()
    {
        var received = Transfer(Build(As4KeyReference.BinarySecurityToken, timestamp: true));
        As4SecurityEngine.Decrypt(received, [Receiver]);

        // Age allowed for two hours, so it is Expires (5 minutes) that refuses it.
        var act = () => As4SecurityEngine.Verify(received, [PublicOnly(Sender)], Tolerance, DateTimeOffset.UtcNow.AddHours(1), timestampTimeToLive: TimeSpan.FromHours(2));
        act.Should().Throw<CryptographicException>().WithMessage("*Timestamp has expired*");
    }

    [Fact]
    public void Verify_UnsignedAttachmentAddedLater_IsRefused()
    {
        var received = Transfer(Build(As4KeyReference.BinarySecurityToken, timestamp: false));
        As4SecurityEngine.Decrypt(received, [Receiver]);
        received.AddPart("smuggled@example", "application/octet-stream", [1, 2, 3]);

        var act = () => As4SecurityEngine.Verify(received, [PublicOnly(Sender)], Tolerance, DateTimeOffset.UtcNow);
        act.Should().Throw<CryptographicException>().WithMessage("*does not cover the attachment 'smuggled@example'*");
    }

    [Fact]
    public void Decrypt_ForSomeoneElse_IsRefused()
    {
        var received = Transfer(Build(As4KeyReference.BinarySecurityToken, timestamp: false));

        var act = () => As4SecurityEngine.Decrypt(received, [Stranger]);
        act.Should().Throw<CryptographicException>().WithMessage("*not for any of our certificates*");
    }

    [Fact]
    public void Decrypt_TamperedCiphertext_IsRefused()
    {
        var received = Transfer(Build(As4KeyReference.BinarySecurityToken, timestamp: false));
        As4TestMessages.Flip(received.Parts.Values.Single(), 20);

        var act = () => As4SecurityEngine.Decrypt(received, [Receiver]);
        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Envelope_WithADoctype_IsRefusedBeforeAnyProcessing()
    {
        var (contentType, body) = Build(As4KeyReference.BinarySecurityToken, timestamp: false).Message.Write();
        var text = Encoding.UTF8.GetString(body).Replace("<soapenv:Envelope", "<!DOCTYPE x [<!ENTITY a \"a\">]><soapenv:Envelope");

        var act = () => SwaMessage.Read(contentType, Encoding.UTF8.GetBytes(text), 1024 * 1024);
        act.Should().Throw<XmlException>();
    }

    // ── Fixtures ─────────────────────────────────────────────────────────────

    private sealed record Sent(SwaMessage Message, IReadOnlyList<XmlElement> References);

    private static Sent Build(As4KeyReference form, bool timestamp) => Build(form, timestamp, Sender);

    private static Sent Build(As4KeyReference form, bool timestamp, X509Certificate2 signer)
    {
        const string contentId = "payload-1@redb.test";
        var envelope = As4TestMessages.UserMessage("m-1@redb.test", contentId);
        var message = SwaMessage.Create(envelope);
        message.AddPart(contentId, "application/gzip", Gzip(Payload));

        var references = As4SecurityEngine.Sign(message, signer, form, timestamp ? TimeSpan.FromMinutes(5) : null, DateTimeOffset.UtcNow);
        As4SecurityEngine.Encrypt(message, PublicOnly(Receiver), form);
        return new Sent(message, references);
    }

    private static SwaMessage Transfer(SwaMessage message)
    {
        var (contentType, body) = message.Write();
        return SwaMessage.Read(contentType, body, 1024 * 1024);
    }

    private static SwaMessage Transfer(Sent sent) => Transfer(sent.Message);

    private static X509Certificate2 KeyPair(string subject)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        // Round-trip through PFX so the key is usable for decryption on every platform.
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
    }

    private static X509Certificate2 PublicOnly(X509Certificate2 certificate) => X509CertificateLoader.LoadCertificate(certificate.Export(X509ContentType.Cert));

    /// <summary>An authority (public part only) and a certificate with its key that it issued to another party.</summary>
    private static (X509Certificate2 Authority, X509Certificate2 Issued) IssuedByAnAuthority()
    {
        using var authorityKey = RSA.Create(2048);
        var authorityRequest = new CertificateRequest("CN=Trusted Test CA, O=redb test", authorityKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        authorityRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        authorityRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        using var authority = authorityRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));

        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=other party, O=redb test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        using var issued = request.Create(authority, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddMonths(6), [1, 2, 3, 4, 5, 6, 7, 8]);
        using var withKey = issued.CopyWithPrivateKey(key);
        return (PublicOnly(authority), X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable));
    }

    /// <summary>Signs SignedInfo again after a test changed it, so that only the change itself is judged.</summary>
    private static void Resign(XmlDocument envelope, X509Certificate2 signer)
    {
        var signedInfo = (XmlElement)envelope.GetElementsByTagName("SignedInfo", WsSecurityNames.Ds)[0]!;
        var c14nMethod = (XmlElement)signedInfo.GetElementsByTagName("CanonicalizationMethod", WsSecurityNames.Ds)[0]!;
        var canonical = ExclusiveCanonicalizer.Canonicalize(signedInfo, ExclusiveCanonicalizer.PrefixList(c14nMethod));
        using var rsa = signer.GetRSAPrivateKey()!;
        ((XmlElement)envelope.GetElementsByTagName("SignatureValue", WsSecurityNames.Ds)[0]!).InnerText =
            Convert.ToBase64String(rsa.SignData(canonical, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    private static byte[] Gzip(byte[] data) => As4TestMessages.Gzip(data);

    private static byte[] Gunzip(byte[] data) => As4TestMessages.Gunzip(data);
}

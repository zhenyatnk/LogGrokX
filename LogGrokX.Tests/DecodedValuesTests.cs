#nullable enable
using System;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using LogGrokX.Data;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class DecodedValuesTests
{
    private static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    [TestMethod]
    public void CertificateInLogLineIsDescribed()
    {
        using var certificate = CreateCertificate();

        var shown = Decode($"server certificate:\n{certificate.ExportCertificatePem()}\nverified", Base64Content.Pem);

        StringAssert.StartsWith(shown, "server certificate:\n-----BEGIN CERTIFICATE-----\nSubject: CN=loggrokx.test");
        StringAssert.Contains(shown, "Not before: 2026-01-02 03:04:05 UTC");
        StringAssert.Contains(shown, $"Thumbprint (SHA-1): {certificate.Thumbprint}");
        StringAssert.Contains(shown, "Public key: RSA 2048 bits");
        StringAssert.Contains(shown, "Subject alternative names: loggrokx.test, 127.0.0.1");
        StringAssert.EndsWith(shown, "-----END CERTIFICATE-----\nverified");
    }

    [TestMethod]
    public void PrivateKeyIsShownAsBoundedHexDump()
    {
        var data = new byte[Base64Detector.MaxHexDumpBytes + 100];
        data[0] = (byte)'A';

        var shown = Decode($"-----BEGIN PRIVATE KEY-----\n{Convert.ToBase64String(data)}\n-----END PRIVATE KEY-----", Base64Content.Pem);

        StringAssert.Contains(shown, "00000000  41 00 00 00 00 00 00 00  00 00 00 00 00 00 00 00  |A...............|");
        StringAssert.Contains(shown, "... 100 more bytes");
    }

    [TestMethod]
    public void KeysWithoutPemMarkersAreDescribed()
    {
        using var certificate = CreateCertificate();
        using var rsa = RSA.Create(1024);
        var blob = PublicKeyBlob(rsa);

        StringAssert.StartsWith(Decode(Convert.ToBase64String(certificate.RawData), Base64Content.Pem), "X.509 certificate\nSubject: ");
        StringAssert.Contains(Decode($"cert={Convert.ToBase64String(certificate.RawData)} sent", Base64Content.Pem), "Thumbprint (SHA-1): ");
        StringAssert.Contains(Decode(Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo()), Base64Content.Pem), "RSA 1024 bits");
        var shown = Decode($"key {Convert.ToBase64String(blob)} loaded", Base64Content.Pem);
        StringAssert.StartsWith(shown, "key RSA public key (CryptoAPI PUBLICKEYBLOB)\nAlgorithm: CALG_RSA_KEYX\nKey size: 1024 bits\nPublic exponent: 65537\n");
        StringAssert.EndsWith(shown, " loaded");
    }

    [TestMethod]
    [DataRow("api/v1/{0}")]
    [DataRow("X-Auth-Token-{0}")]
    [DataRow("{0}_v2")]
    public void TokenGluedToTextIsDecoded(string format)
    {
        const string payload = "{\"user\":\"admin\",\"id\":42}";

        var part = new LinePartViewModel(1, string.Format(format, Encode(payload).TrimEnd('=')), TestServices.DisplaySettings,
            detection: BinaryDetectionOptions.All);

        Assert.IsTrue(part.IsBase64);
        part.IsBase64Decoded = true;
        StringAssert.Contains(part.TextModel.GetDisplayedText(null), "\"user\": \"admin\"");
    }

    [TestMethod]
    public void GluedCertificateTokenIsDescribed()
    {
        using var certificate = CreateCertificate();

        var shown = Decode($"X-Client-Cert-{Encode(certificate.ExportCertificatePem()).TrimEnd('=')}", Base64Content.Pem);

        StringAssert.StartsWith(shown, "X-Client-Cert------BEGIN CERTIFICATE-----\nSubject: ");
    }

    [TestMethod]
    public void JsonValuesStayJsonAfterDecoding()
    {
        using var certificate = CreateCertificate();
        using var rsa = RSA.Create(1024);
        var pem = certificate.ExportCertificatePem();
        var source = JsonSerializer.Serialize(new
        {
            nested = Encode("{\"a\":[1,2]}"),
            broken = Encode("{not json at all"),
            lines = Encode("Host: example.test\r\nAccept: text\r\n\r\nbody"),
            text = Encode("plain \"quoted\" text"),
            certificate = pem,
            chain = pem + "\n" + pem,
            der = Convert.ToBase64String(certificate.RawData),
            key = Convert.ToBase64String(PublicKeyBlob(rsa)),
            publicKey = Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo()),
            message = Pem("MESSAGE", "{\"inner\":true}"),
            note = Pem("NOTE", "single readable line"),
            multiline = Pem("NOTE", "first readable line\nsecond readable line"),
            id = 7
        });

        using var document = JsonDocument.Parse(Decode(source, Base64Content.All));
        var root = document.RootElement;

        Assert.AreEqual(2, root.GetProperty("nested").GetProperty("a")[1].GetInt32());
        Assert.AreEqual("{not json at all", root.GetProperty("broken").GetString());
        Assert.AreEqual("Host: example.test", root.GetProperty("lines")[0].GetString());
        Assert.AreEqual("plain \"quoted\" text", root.GetProperty("text").GetString());
        Assert.AreEqual("CERTIFICATE", root.GetProperty("certificate").GetProperty("Type").GetString());
        Assert.AreEqual("loggrokx.test", root.GetProperty("certificate").GetProperty("Subject alternative names")[0].GetString());
        Assert.AreEqual(2, root.GetProperty("chain").GetArrayLength());
        Assert.AreEqual("X.509 certificate", root.GetProperty("der").GetProperty("Type").GetString());
        Assert.IsTrue(root.GetProperty("key").GetProperty("Modulus").GetArrayLength() > 1);
        StringAssert.Contains(root.GetProperty("publicKey").GetProperty("Public key").GetString()!, "RSA 1024 bits");
        Assert.IsTrue(root.GetProperty("message").GetProperty("Content").GetProperty("inner").GetBoolean());
        Assert.AreEqual("single readable line", root.GetProperty("note").GetProperty("Content").GetString());
        Assert.AreEqual("second readable line", root.GetProperty("multiline").GetProperty("Content")[1].GetString());
        Assert.AreEqual(7, root.GetProperty("id").GetInt32());
    }

    [TestMethod]
    public void XmlValuesStayXmlAfterDecoding()
    {
        var value = Encode("a < b & \"c\" 'd'");
        var source = $"received <r one=\"{value}\" two='{value}'><!-- {value} --><t>{value}</t><c><![CDATA[{value}]]></c></r>";

        var shown = Decode(source, Base64Content.Base64);

        var root = XElement.Parse(shown["received ".Length..].TrimStart());
        Assert.AreEqual("a < b & \"c\" 'd'", root.Attribute("one")!.Value);
        Assert.AreEqual("a < b & \"c\" 'd'", root.Attribute("two")!.Value);
        Assert.AreEqual("a < b & \"c\" 'd'", root.Element("t")!.Value.Trim());
        Assert.AreEqual("a < b & \"c\" 'd'", root.Element("c")!.Value.Trim());
        StringAssert.Contains(shown, $"<!-- {value} -->");
    }

    [TestMethod]
    [DataRow("x {\"a\\\"b\": \"c\\\\\", \"n\": [-1.5e+3, null, true]} y")]
    [DataRow("x {\"a\": 1, // comment\n \"b\": /* other */ 2} y")]
    [DataRow("x {\"a\": 1 /* open")]
    [DataRow("x {\"a\": \"unterminated")]
    [DataRow("x {\"a\": 01, \"b\": 1e} y")]
    [DataRow("x {] [} { } [ y")]
    [DataRow("x [{\"a\": 1}, {\"b\": ] y {\"c\": {\"d\": [1, 2]}} z")]
    [DataRow("{\"a\": 1} middle {\"b\": [2, 3]}")]
    [DataRow("x <a><b k=\"1 2\">t</b><!-- c --><![CDATA[ <d> ]]><?pi v?></a> y")]
    [DataRow("x <a><b k=\"1</b></a> y")]
    [DataRow("x <a><b>1</b><![CDATA[ open </a>")]
    [DataRow("x <a><b>1</b><!-- open </a>")]
    [DataRow("<?xml version=\"1.0\"?>  <a><b>1</b></a> {\"a\": \"<c><d>1</d></c>\"}")]
    [DataRow("a < b <1> <a <b>> </a> <a><b></a></b>")]
    public void FormattingNeverChangesTheContent(string source)
    {
        var part = new LinePartViewModel(1, source, TestServices.DisplaySettings, detection: BinaryDetectionOptions.All);

        Assert.AreEqual(WithoutSpaces(source), WithoutSpaces(string.Concat(part.TextModel.Select(line => line.ToString() + "\n"))));
        Assert.IsFalse(part.IsBase64 || part.IsPem || part.IsHex);

        static string WithoutSpaces(string text) => string.Concat(text.Where(ch => !char.IsWhiteSpace(ch)));
    }

    [TestMethod]
    [DataRow("{{\"a\": \"{0}\", \"open\": \"{0}")]
    [DataRow("<a><b>{0}</b><c k='{0}'>{0}</c><![CDATA[{0}]]><!-- {0} --></a>")]
    [DataRow("before {0} {{\"a\": \"{0}\"}} after")]
    [DataRow("\"{0}\"")]
    public void EncodedTextIsFoundInsideAnyText(string format)
    {
        const string text = "decoded log text";
        foreach (var encoded in new[] { Encode(text), Convert.ToHexString(Encoding.UTF8.GetBytes(text)) })
        {
            var part = new LinePartViewModel(1, string.Format(format, encoded), TestServices.DisplaySettings, detection: BinaryDetectionOptions.All);
            part.IsBase64Decoded = part.IsBase64;
            part.IsHexDecoded = part.IsHex;

            StringAssert.Contains(part.TextModel.GetDisplayedText(null), text);
        }
    }

    [TestMethod]
    public void LongLinesAreCutOrBroken()
    {
        var source = "short" + Environment.NewLine + new string('x', 250) + Environment.NewLine + "end";

        var cut = TextOperations.Normalize(source, new TextOptions(ViewSettings.ViewBigLine.Prune, 100)).Split(Environment.NewLine);
        Assert.AreEqual(3, cut.Length);
        Assert.AreEqual("short", cut[0]);
        StringAssert.StartsWith(cut[1], new string('x', 100));
        Assert.IsTrue(cut[1].Length < 110);

        var broken = TextOperations.Normalize(source, new TextOptions(ViewSettings.ViewBigLine.Break, 100));
        Assert.AreEqual(250, broken.Count(ch => ch == 'x'));
        Assert.IsTrue(broken.Split('\n').All(line => line.Length <= 101));
    }

    [TestMethod]
    public void DecodedJsonlGetsTailAfterTogglingDecode()
    {
        var jsonl = string.Join("\n", Enumerable.Range(0, 30).Select(i => $"{{\"v{i}\":{i}}}"));

        var base64 = new LinePartViewModel(1, Encode(jsonl), TestServices.DisplaySettings,
            detection: BinaryDetectionOptions.All);
        Assert.IsTrue(base64.IsBase64);
        base64.IsBase64Decoded = true;
        AssertHasMoreLinesTail(base64.TextModel);

        var hex = new LinePartViewModel(2, Convert.ToHexString(Encoding.UTF8.GetBytes(jsonl)),
            TestServices.DisplaySettings, detection: BinaryDetectionOptions.All);
        Assert.IsTrue(hex.IsHex);
        hex.IsHexDecoded = true;
        AssertHasMoreLinesTail(hex.TextModel);

        var singleJson = "{" + string.Join(",", Enumerable.Range(0, 100).Select(i => $"\"k{i}\":{i}")) + "}";
        var single = new LinePartViewModel(3, Encode(singleJson), TestServices.DisplaySettings,
            detection: BinaryDetectionOptions.All);
        Assert.IsTrue(single.IsBase64);
        single.IsBase64Decoded = true;
        Assert.IsTrue(single.TextModel.Count > 100);
        Assert.IsFalse(single.TextModel.CollapsibleRanges!.Any(range =>
            single.TextModel.GetCollapsedTextPreview(range.start, 100).ToString().Contains(">>>")));
    }

    private static void AssertHasMoreLinesTail(TextModel model) =>
        Assert.IsTrue(model.CollapsibleRanges!.Any(range =>
            model.GetCollapsedTextPreview(range.start, 100).ToString().Contains(">>>")));

    [TestMethod]
    [DataRow("")]
    [DataRow("SGVsbG8===")]
    [DataRow("-----BEGIN CERTIFICATE-----\nMIIB*AAA\n-----END CERTIFICATE-----")]
    [DataRow("-----BEGIN DATA-----\nAAA\n-----END DATA-----")]
    public void DamagedBase64IsNotOffered(string source)
    {
        var part = new LinePartViewModel(1, source, TestServices.DisplaySettings, detection: BinaryDetectionOptions.All);

        Assert.IsFalse(part.IsBase64);
        Assert.IsFalse(part.IsPem);
    }

    private static string Decode(string source, Base64Content kinds)
    {
        var part = new LinePartViewModel(1, source, TestServices.DisplaySettings, detection: BinaryDetectionOptions.All);
        if (kinds.HasFlag(Base64Content.Pem))
        {
            Assert.IsTrue(part.IsPem);
            part.IsPemDecoded = true;
        }
        if (kinds.HasFlag(Base64Content.Base64))
        {
            Assert.IsTrue(part.IsBase64);
            part.IsBase64Decoded = true;
        }
        return part.TextModel.GetDisplayedText(null).Replace("\r\n", "\n");
    }

    private static string Pem(string label, string text) => $"-----BEGIN {label}-----\n{Encode(text)}\n-----END {label}-----";

    private static byte[] PublicKeyBlob(RSA rsa)
    {
        var parameters = rsa.ExportParameters(false);
        return
        [
            0x06, 0x02, 0, 0, 0, 0xA4, 0, 0, .. "RSA1"u8, .. BitConverter.GetBytes(rsa.KeySize), 1, 0, 1, 0,
            .. parameters.Modulus!.Reverse()
        ];
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=loggrokx.test, O=LogGrokX", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("loggrokx.test");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        return request.CreateSelfSigned(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero));
    }
}

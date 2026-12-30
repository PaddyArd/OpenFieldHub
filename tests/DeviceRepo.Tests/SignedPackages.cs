using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;
using DeviceRepo.Core.Storage;

namespace DeviceRepo.Tests;

/// <summary>Made-up packages with a real signature, written from the standard (ISO/IEC 29500-2) and without the code that checks them.</summary>
internal static class SignedPackages
{
    private const string Rel = "http://schemas.openxmlformats.org/package/2006/relationships", Dig = "http://schemas.openxmlformats.org/package/2006/digital-signature", Sha256 = "http://www.w3.org/2001/04/xmlenc#sha256", C14n = "http://www.w3.org/TR/2001/REC-xml-c14n-20010315";
    public const string Inner = "GSDML-V2.35-Example-Valve-20240101.xml", SignaturePart = "_xmlsignatures/sig1.xml", Origin = "_xmlsignatures/origin.psdsxs";

    public static X509Certificate2 Certificate(string name)
    {
        using var key = RSA.Create(2048);
        return new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(3));
    }

    public static string Fingerprint(X509Certificate2 c) => Convert.ToHexStringLower(SHA256.HashData(c.RawData));

    /// <param name="unsigned">A file in the package that the signature leaves out.</param>
    public static InputFile Gsdx(X509Certificate2? by, string? unsigned = null, bool approval = false, string model = "Valve")
    {
        var gsdml = Samples.Gsdml(model: model).Data;
        // In the canonical form, which is what the checksum of a list of relationships is made of.
        var own = $"""<Relationship Id="rFile" Target="/{Inner}" TargetMode="Internal" Type="http://example.com/gsdml"></Relationship>""";
        var parts = new List<(string Name, byte[] Data)>
        {
            ("[Content_Types].xml", Utf8("""<?xml version="1.0"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="xml" ContentType="application/xml"/><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="psdsxs" ContentType="application/vnd.openxmlformats-package.digital-signature-origin"/></Types>""")),
            ("_rels/.rels", Utf8($"""<?xml version="1.0"?><Relationships xmlns="{Rel}">{(by is null ? "" : $"""<Relationship Id="rSig" Type="{Rel}/digital-signature/origin" Target="/{Origin}"/>""")}<Relationship Type="http://example.com/gsdml" Id="rFile" Target="/{Inner}"/></Relationships>""")),
            (Inner, gsdml),
        };
        if (unsigned is not null) parts.Add((unsigned, Utf8("<x/>")));
        if (by is not null)
        {
            var manifest = $"""
                <Manifest xmlns="{SignedXml.XmlDsigNamespaceUrl}"><Reference URI="/{Inner}?ContentType=application/xml"><DigestMethod Algorithm="{Sha256}"/><DigestValue>{Digest(gsdml)}</DigestValue></Reference><Reference URI="/_rels/.rels?ContentType=application/vnd.openxmlformats-package.relationships+xml"><Transforms><Transform Algorithm="http://schemas.openxmlformats.org/package/2006/RelationshipTransform"><mdssi:RelationshipReference xmlns:mdssi="{Dig}" SourceId="rFile"/></Transform><Transform Algorithm="{C14n}"/></Transforms><DigestMethod Algorithm="{Sha256}"/><DigestValue>{Digest(Utf8($"""<Relationships xmlns="{Rel}">{own}</Relationships>"""))}</DigestValue></Reference></Manifest>
                """;
            var holder = new XmlDocument { PreserveWhitespace = true };
            holder.LoadXml($"<r>{manifest.Trim()}{(approval ? "<CommitmentTypeId>http://uri.etsi.org/01903/v1.2.2#ProofOfApproval</CommitmentTypeId>" : "")}</r>");
            var signed = new SignedXml { SigningKey = by.GetRSAPrivateKey() };
            signed.SignedInfo!.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;
            signed.AddObject(new DataObject { Id = "idPackageObject", Data = holder.DocumentElement!.ChildNodes });
            signed.AddReference(new Reference("#idPackageObject") { DigestMethod = Sha256 });
            signed.KeyInfo.AddClause(new KeyInfoX509Data(by));
            signed.ComputeSignature();
            parts.Add((Origin, []));
            parts.Add(("_xmlsignatures/_rels/origin.psdsxs.rels", Utf8($"""<Relationships xmlns="{Rel}"><Relationship Id="s1" Type="{Rel}/digital-signature/signature" Target="sig1.xml"/></Relationships>""")));
            parts.Add((SignaturePart, Utf8(signed.GetXml().OuterXml)));
        }
        return new("GSDML-V2.35-Example-Valve-20240101.gsdx", Zip(parts));
    }

    /// <summary>The same package after someone changed it. A part that becomes null is left out.</summary>
    public static InputFile Change(InputFile package, Func<string, string, string?> change, params (string Name, string Text)[] more)
    {
        using var zip = new ZipArchive(new MemoryStream(package.Data));
        var parts = new List<(string, byte[])>();
        foreach (var entry in zip.Entries)
        {
            using var copy = new MemoryStream(); using (var from = entry.Open()) from.CopyTo(copy);
            var text = Encoding.UTF8.GetString(copy.ToArray());
            if (change(entry.FullName, text) is { } now) parts.Add((entry.FullName, now == text ? copy.ToArray() : Utf8(now)));
        }
        return package with { Data = Zip([.. parts, .. more.Select(m => (m.Name, Utf8(m.Text)))]) };
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
    private static string Digest(byte[] data) => Convert.ToBase64String(SHA256.HashData(data));
    private static byte[] Zip(IEnumerable<(string Name, byte[] Data)> parts)
    {
        var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
            foreach (var (name, data) in parts) { using var to = zip.CreateEntry(name).Open(); to.Write(data); }
        return file.ToArray();
    }
}

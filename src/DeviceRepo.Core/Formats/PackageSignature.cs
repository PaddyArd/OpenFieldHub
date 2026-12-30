using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Xml;

namespace DeviceRepo.Core.Formats;

public enum SignatureFinding
{
    /// <summary>The package has no signature.</summary>
    None,
    /// <summary>The signature matches everything in the package. This does not say yet whether its signer is known.</summary>
    Whole,
    /// <summary>What was signed is unchanged, but the package holds things that nobody signed. Also a signature that cannot be checked here.</summary>
    Partial,
    /// <summary>The contents or the signature were changed after signing, or the signature cannot be read.</summary>
    Broken,
}

/// <param name="Signer">The SHA-256 fingerprint of the certificate that signed.</param>
/// <param name="Text">What was found, in a sentence for people.</param>
public sealed record SignatureResult(SignatureFinding Finding, string? Signer, string? Name, string? Issuer, DateTimeOffset? ValidUntil, string Text);

/// <summary>
/// Checks the signature of a package made by the Open Packaging Conventions (ISO/IEC 29500-2), which GSDX and FDI packages use. Everything
/// needed is in the package, so this works offline. It does not look at who issued the certificate, nor whether it was revoked: whose
/// certificate counts is decided by an administrator, see <see cref="Storage.Repository.TrustSigner"/>.
/// </summary>
public static class PackageSignature
{
    private const string Relationships = "http://schemas.openxmlformats.org/package/2006/relationships", ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";
    private const string Origin = Relationships + "/digital-signature/origin", Signature = Relationships + "/digital-signature/signature", CertificateType = Relationships + "/digital-signature/certificate";
    private const string RelationshipTransform = "http://schemas.openxmlformats.org/package/2006/RelationshipTransform", Digital = "http://schemas.openxmlformats.org/package/2006/digital-signature";
    private const int MostSignatures = 10, MostReferences = 50_000;

    public static bool MayHave(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() is ".gsdx" or ".fdi" or ".fdix";

    /// <param name="isKnown">Whether a signer is trusted. If several signed the whole package, a trusted one is named.</param>
    public static SignatureResult Check(byte[] data, Func<string, bool>? isKnown = null)
    {
        try { return new Reader(data).Check(isKnown ?? (_ => false)); }
        // What cannot be read cannot vouch for anything. A hostile package must not be able to stop an import either.
        catch (Exception ex) when (ex is not OutOfMemoryException) { return Broken("The signature could not be read."); }
    }

    private static SignatureResult Broken(string text, X509Certificate2? by = null) => Result(SignatureFinding.Broken, by, text);

    private static SignatureResult Result(SignatureFinding finding, X509Certificate2? by, string text) =>
        new(finding, by?.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant(), Name(by, false), Name(by, true), by is null ? null : new DateTimeOffset(by.NotAfter.ToUniversalTime()), text);

    private static string? Name(X509Certificate2? certificate, bool issuer) =>
        certificate?.GetNameInfo(X509NameType.SimpleName, issuer) is { Length: > 0 } name ? DeviceFileParser.Clean(name) : null;

    private sealed class Changed(string text) : Exception(text);
    /// <summary>Not the same as a changed package: the signature may well be good, but nothing here can tell.</summary>
    private sealed class NotSupported : Exception;

    private sealed class Reader
    {
        private readonly Dictionary<string, ZipArchiveEntry> _parts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _defaults = new(StringComparer.OrdinalIgnoreCase), _overrides = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(string, string), byte[]> _digests = [];
        private readonly bool _twice;

        public Reader(byte[] data)
        {
            var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
            if (zip.Entries.Count > ZipLimits.MaxEntries) throw new InvalidDataException();
            if (zip.Entries.Sum(e => Math.Min(e.Length, ZipLimits.MaxTotalBytes)) > ZipLimits.MaxTotalBytes) throw new InvalidDataException();
            foreach (var entry in zip.Entries.Where(e => !e.FullName.EndsWith('/')))
                // Programs differ in which of two entries with one name they read, so one of them could be a stranger.
                _twice |= !_parts.TryAdd(Normal("/" + entry.FullName), entry);
        }

        public SignatureResult Check(Func<string, bool> isKnown)
        {
            var infrastructure = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "/[Content_Types].xml" };
            var signatures = new List<string>();
            foreach (var origin in Related("/", Origin))
            {
                infrastructure.Add(origin); infrastructure.Add(RelationshipsOf(origin));
                foreach (var signature in Related(origin, Signature))
                {
                    signatures.Add(signature);
                    infrastructure.Add(signature); infrastructure.Add(RelationshipsOf(signature));
                    foreach (var certificate in Related(signature, CertificateType)) infrastructure.Add(certificate);
                }
            }
            if (signatures.Count == 0)
                // Taking the way to the signature out of the package must not make it look like one that was never signed.
                return _parts.Keys.Any(p => p.StartsWith("/_xmlsignatures/", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".psdsxs", StringComparison.OrdinalIgnoreCase))
                    ? Broken("The package holds a signature that it does not refer to.") : new(SignatureFinding.None, null, null, null, null, "The package is not signed.");
            if (_twice) return Broken("Two files in the package have the same name.");
            if (signatures.Count > MostSignatures) return Broken("The package has too many signatures.");

            ReadContentTypes();
            var results = signatures.Distinct(StringComparer.OrdinalIgnoreCase).Select(s => CheckOne(s, infrastructure)).ToList();
            return results.FirstOrDefault(r => r.Finding == SignatureFinding.Broken) ?? results.FirstOrDefault(r => r.Finding == SignatureFinding.Whole && isKnown(r.Signer!))
                // Whoever released the package signs last.
                ?? results.LastOrDefault(r => r.Finding == SignatureFinding.Whole) ?? results[^1];
        }

        private SignatureResult CheckOne(string part, HashSet<string> infrastructure)
        {
            X509Certificate2? by = null;
            try
            {
                var document = Load(Read(part));
                var element = document.DocumentElement is { LocalName: "Signature", NamespaceURI: SignedXml.XmlDsigNamespaceUrl } root ? root : throw new Changed("The signature could not be read.");
                var signed = new SignedXml(document) { Resolver = null! };
                signed.LoadXml(element);
                // Only parts of the signature itself, and nothing that would run a program such as XSLT.
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (Reference reference in signed.SignedInfo!.References)
                {
                    if (reference.Uri is not ['#', .. var id]) throw new Changed("The signature refers to something outside the package.");
                    for (var i = 0; i < reference.TransformChain.Count; i++) if (!IsCanonical(reference.TransformChain[i].Algorithm)) throw new NotSupported();
                    ids.Add(id);
                }
                if (signed.SignatureMethod is not (SignedXml.XmlDsigRSASHA1Url or SignedXml.XmlDsigRSASHA256Url or SignedXml.XmlDsigRSASHA384Url or SignedXml.XmlDsigRSASHA512Url)) throw new NotSupported();
                by = Certificates(part, signed).FirstOrDefault(c => signed.CheckSignature(c, verifySignatureOnly: true)) ?? throw new Changed("The signature is not valid.");

                // The list of files counts only if it is in an object that the signature covers.
                var manifests = element.ChildNodes.OfType<XmlElement>().Where(e => Is(e, "Object") && ids.Contains(e.GetAttribute("Id"))).SelectMany(o => o.ChildNodes.OfType<XmlElement>()).Where(e => Is(e, "Manifest")).ToList();
                var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var references = manifests.SelectMany(m => m.ChildNodes.OfType<XmlElement>()).Where(e => Is(e, "Reference")).ToList();
                if (references.Count > MostReferences) throw new Changed("The signature could not be read.");
                foreach (var reference in references) if (CheckReference(reference) is { } whole) covered.Add(whole);

                var left = _parts.Keys.Where(p => !covered.Contains(p) && !infrastructure.Contains(p) && !IsOnlySignature(p)).Order(StringComparer.Ordinal).ToList();
                var who = Name(by, false) ?? "someone without a name";
                if (left.Count > 0) return Result(SignatureFinding.Partial, by, $"Signed by {who}, but {(left.Count == 1 ? $"{left[0][1..]} is" : $"{left.Count} files in the package, such as {left[0][1..]}, are")} not covered by the signature.");
                if (IsApproval(element, ids)) return Result(SignatureFinding.Partial, by, $"Only signed by {who} as a registration authority, not by the vendor.");
                return Result(SignatureFinding.Whole, by, $"Signed by {who}. The contents are unchanged.");
            }
            catch (Changed ex) { return Broken(ex.Message, by); }
            catch (NotSupported) { return Result(SignatureFinding.Partial, by, "The package is signed in a way that this program cannot check."); }
        }

        /// <summary>A registration authority signs an approval (ETSI TS 101 733), which says nothing about where the package comes from.</summary>
        private static bool IsApproval(XmlElement signature, HashSet<string> ids) => signature.ChildNodes.OfType<XmlElement>().Where(e => Is(e, "Object"))
            .SelectMany(o => o.GetElementsByTagName("*").OfType<XmlElement>()).Where(e => e.LocalName == "CommitmentTypeId").Select(e => e.InnerText.Trim()).ToList() is { Count: > 0 } said
            && said.All(s => s.EndsWith("ProofOfApproval", StringComparison.OrdinalIgnoreCase));

        /// <summary>Compares one part with its checksum. Returns its name if the whole of it is covered.</summary>
        private string? CheckReference(XmlElement reference)
        {
            var uri = reference.GetAttribute("URI");
            var mark = uri.IndexOf('?');
            var name = Normal(mark < 0 ? uri : uri[..mark]);
            if (!_parts.ContainsKey(name)) throw new Changed($"{name.TrimStart('/')} was signed, but is missing.");
            const string type = "?ContentType=";
            if (mark >= 0 && uri[mark..].StartsWith(type, StringComparison.OrdinalIgnoreCase) && !string.Equals(Uri.UnescapeDataString(uri[(mark + type.Length)..]), TypeOf(name), StringComparison.OrdinalIgnoreCase))
                throw new Changed($"The type of {name[1..]} was changed after signing.");

            var algorithm = Child(reference, "DigestMethod")?.GetAttribute("Algorithm") ?? "";
            var expected = Convert.FromBase64String(Child(reference, "DigestValue")?.InnerText ?? "");
            var transforms = Child(reference, "Transforms")?.ChildNodes.OfType<XmlElement>().Where(e => Is(e, "Transform")).ToList() ?? [];
            var whole = true;
            byte[] actual;
            if (transforms.Count == 0)
            {
                if (!_digests.TryGetValue((name, algorithm), out actual!)) _digests[(name, algorithm)] = actual = Hash(algorithm, Read(name));
            }
            else
            {
                var document = Load(Read(name));
                XmlDsigC14NTransform? canonical = null;
                foreach (var transform in transforms)
                {
                    var method = transform.GetAttribute("Algorithm");
                    if (method == RelationshipTransform && canonical is null) (document, whole) = Select(document, transform);
                    else if (IsCanonical(method) && canonical is null) canonical = new XmlDsigC14NTransform(method.EndsWith("WithComments", StringComparison.Ordinal));
                    else throw new NotSupported();
                }
                canonical ??= new XmlDsigC14NTransform();
                canonical.LoadInput(document);
                actual = Hash(algorithm, ((MemoryStream)canonical.GetOutput(typeof(Stream))).ToArray());
            }
            if (!CryptographicOperations.FixedTimeEquals(actual, expected)) throw new Changed($"{name[1..]} was changed after signing.");
            return whole ? name : null;
        }

        /// <summary>
        /// The relationships that were signed, in the form that the standard gives them. Others may be there, as adding a signature adds
        /// one. Any other that was not signed means that the part is not covered as a whole.
        /// </summary>
        private static (XmlDocument Document, bool Whole) Select(XmlDocument source, XmlElement transform)
        {
            var ids = Values("RelationshipReference", "SourceId");
            var types = Values("RelationshipsGroupReference", "SourceType");
            HashSet<string> Values(string name, string attribute) => transform.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == name && e.NamespaceURI == Digital).Select(e => e.GetAttribute(attribute)).ToHashSet(StringComparer.Ordinal);
            var result = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            var root = result.AppendChild(result.CreateElement("Relationships", Relationships))!;
            var whole = true;
            foreach (var relationship in RelationshipElements(source).OrderBy(e => e.GetAttribute("Id"), StringComparer.Ordinal))
            {
                if (!ids.Contains(relationship.GetAttribute("Id")) && !types.Contains(relationship.GetAttribute("Type"))) { whole &= relationship.GetAttribute("Type") == Origin; continue; }
                var copy = (XmlElement)result.ImportNode(relationship, deep: false);
                if (!copy.HasAttribute("TargetMode")) copy.SetAttribute("TargetMode", "Internal");
                root.AppendChild(copy);
            }
            return (result, whole);
        }

        /// <summary>A list of relationships that holds nothing but the way to the signatures.</summary>
        private bool IsOnlySignature(string part) => part.Equals("/_rels/.rels", StringComparison.OrdinalIgnoreCase) && RelationshipElements(Load(Read(part))).All(e => e.GetAttribute("Type") == Origin);

        private IEnumerable<X509Certificate2> Certificates(string part, SignedXml signed)
        {
            foreach (var clause in signed.KeyInfo.OfType<KeyInfoX509Data>())
                foreach (X509Certificate2 certificate in clause.Certificates ?? []) yield return certificate;
            foreach (var other in Related(part, CertificateType)) if (_parts.ContainsKey(other)) yield return X509CertificateLoader.LoadCertificate(Read(other));
        }

        // ------------------------------------------------------------ the package

        private byte[] Read(string part) => ZipLimits.Read(_parts.TryGetValue(part, out var entry) ? entry : throw new Changed($"{part.TrimStart('/')} is missing."));

        private static string Normal(string name) => Uri.UnescapeDataString(name.Replace('\\', '/'));
        private static string RelationshipsOf(string part) => part[..(part.LastIndexOf('/') + 1)] + "_rels/" + part[(part.LastIndexOf('/') + 1)..] + ".rels";
        private static IEnumerable<XmlElement> RelationshipElements(XmlDocument document) => document.DocumentElement!.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == "Relationship" && e.NamespaceURI == Relationships);

        private List<string> Related(string part, string type)
        {
            if (!_parts.ContainsKey(RelationshipsOf(part))) return [];
            var from = new Uri(new Uri("pack://package"), Uri.EscapeDataString(part).Replace("%2F", "/"));
            return [.. RelationshipElements(Load(Read(RelationshipsOf(part)))).Where(e => e.GetAttribute("Type") == type && e.GetAttribute("TargetMode") != "External").Select(e => Normal(new Uri(from, e.GetAttribute("Target")).AbsolutePath))];
        }

        private void ReadContentTypes()
        {
            foreach (var e in Load(Read("/[Content_Types].xml")).DocumentElement!.ChildNodes.OfType<XmlElement>().Where(e => e.NamespaceURI == ContentTypes))
                if (e.LocalName == "Default") _defaults[e.GetAttribute("Extension")] = e.GetAttribute("ContentType");
                else if (e.LocalName == "Override") _overrides[Normal(e.GetAttribute("PartName"))] = e.GetAttribute("ContentType");
        }

        private string? TypeOf(string part) => _overrides.GetValueOrDefault(part) ?? _defaults.GetValueOrDefault(Path.GetExtension(part).TrimStart('.'));
    }

    // ---------------------------------------------------------------- XML

    private static bool Is(XmlElement e, string name) => e.LocalName == name && e.NamespaceURI == SignedXml.XmlDsigNamespaceUrl;
    private static XmlElement? Child(XmlElement e, string name) => e.ChildNodes.OfType<XmlElement>().FirstOrDefault(c => Is(c, name));
    private static bool IsCanonical(string? method) => method is SignedXml.XmlDsigC14NTransformUrl or SignedXml.XmlDsigC14NWithCommentsTransformUrl;

    private static byte[] Hash(string algorithm, byte[] data) => algorithm switch
    {
        SignedXml.XmlDsigSHA256Url => SHA256.HashData(data), SignedXml.XmlDsigSHA384Url or "http://www.w3.org/2001/04/xmldsig-more#sha384" => SHA384.HashData(data), SignedXml.XmlDsigSHA512Url => SHA512.HashData(data),
        // Old, but a file that matches a given checksum still cannot be made, and it was the default of the tools for years.
        SignedXml.XmlDsigSHA1Url => SHA1.HashData(data),
        _ => throw new NotSupported(),
    };

    private static XmlDocument Load(byte[] data)
    {
        var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        using var reader = XmlReader.Create(new MemoryStream(data), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 200_000_000 });
        document.Load(reader);
        return document;
    }
}

using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Imprelia.Printing;

namespace Imprelia.Net;

/// <summary>
/// Certificat fabrique par ce serveur pour chiffrer la gestion a distance. Aucun organisme ne le garantit :
/// le navigateur demande donc une confirmation la premiere fois. L'empreinte est affichee sur le serveur pour verifier.
/// </summary>
public static class Certificate
{
    public static X509Certificate2 Get(PrintServer server)
    {
        var file = Path.Combine(server.Store.Folder, "certificat.pfx"); var names = new[] { Environment.MachineName, server.Mdns.Host, "localhost" }.Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (File.Exists(file)) try { var c = X509CertificateLoader.LoadPkcs12FromFile(file, null); if (c.NotAfter > DateTime.Now.AddDays(20)) return c; c.Dispose(); } catch (CryptographicException) { }
        using var key = RSA.Create(2048); var q = new CertificateRequest("CN=Imprelia", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1); var alt = new SubjectAlternativeNameBuilder(); foreach (var n in names) alt.AddDnsName(n); foreach (var i in Interfaces.Used(server.Settings)) alt.AddIpAddress(i.Address);
        q.CertificateExtensions.Add(alt.Build()); q.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true)); q.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true)); q.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        // Dix ans : une nouvelle confirmation par appareil a chaque renouvellement serait penible, et rien ne depend d'un tiers.
        using var made = q.CreateSelfSigned(DateTimeOffset.Now.AddDays(-2), DateTimeOffset.Now.AddYears(10)); File.WriteAllBytes(file, made.Export(X509ContentType.Pfx)); return X509CertificateLoader.LoadPkcs12FromFile(file, null);
    }
    public static string Print(X509Certificate2 c) => string.Join(" ", Convert.ToHexString(c.GetCertHash(HashAlgorithmName.SHA256))[..32].Chunk(4).Select(x => new string(x)));
}

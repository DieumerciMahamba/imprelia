using System.Diagnostics;
using System.Security.Cryptography;

namespace Imprelia.Tests;

public static class ReleaseTests
{
    const string Home = "https://github.com/DieumerciMahamba/imprelia";
    static string Json(string tag, string url, string digest = "\"sha256:abcd\"") => $$"""{"tag_name":"{{tag}}","body":"Notes","assets":[{"name":"SHA256.txt","digest":"sha256:0","size":1,"browser_download_url":"{{Home}}/releases/download/x/SHA256.txt"},{"name":"Imprelia-9.0.0.msi","digest":{{digest}},"size":42,"browser_download_url":"{{url}}"}]}""";

    [Test("nouvelle version : plus récente seulement, depuis le projet seulement, avec empreinte")]
    public static void Reading()
    {
        var good = Home + "/releases/download/v9.0.0/Imprelia-9.0.0.msi"; var now = new Version(1, 1, 0); var r = ReleaseFile.Read(Json("v9.0.0", good), now, Home); Check.True(r is { Sha: "abcd", Size: 42, Notes: "Notes" } && r.Version == new Version(9, 0, 0), "version lue");
        Check.True(ReleaseFile.Read(Json("v1.1.0", good), now, Home) is null, "même version"); Check.True(ReleaseFile.Read(Json("v1.0.9", good), now, Home) is null, "version ancienne"); Check.True(ReleaseFile.Read(Json("v9.0.0", "https://exemple.org/Imprelia-9.0.0.msi"), now, Home) is null, "autre site refusé"); Check.True(ReleaseFile.Read(Json("v9.0.0", good, "null"), now, Home) is null, "sans empreinte refusé");
    }

    [Test("nouvelle version : fichier modifié, non signé ou signé par un autre refusé")]
    public static void Signature()
    {
        var dir = Runner.Temp("maj"); string Sha(string f) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))); var plain = Path.Combine(dir, "a.msi"); File.WriteAllBytes(plain, new byte[5000]); Check.True(ReleaseFile.Problem(plain, "00", "X")!.Contains("modifié"), "empreinte différente"); Check.True(ReleaseFile.Problem(plain, Sha(plain), "X")!.Contains("pas signé"), "non signé");
        // Un programme du PC, signe par son editeur, sert de modele.
        var own = Path.Combine(dir, "b.exe"); File.Copy(Process.GetCurrentProcess().Modules.Cast<ProcessModule>().First(m => m.ModuleName.Equals("coreclr.dll", StringComparison.OrdinalIgnoreCase)).FileName, own);
#pragma warning disable SYSLIB0057
        var who = new System.Security.Cryptography.X509Certificates.X509Certificate2(System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(own)).Thumbprint;
#pragma warning restore SYSLIB0057
        Check.True(ReleaseFile.Problem(own, Sha(own), new string('0', 40))!.Contains("Mercy"), "autre signataire"); Check.True(ReleaseFile.Problem(own, Sha(own), who) is null, "bon signataire");
        // Un octet change apres la signature : le certificat est toujours lisible, mais la signature ne correspond plus.
        var b = File.ReadAllBytes(own); b[b.Length / 2] ^= 1; File.WriteAllBytes(own, b); Check.True(ReleaseFile.Problem(own, Sha(own), who)!.Contains("abîmée"), "fichier retouché");
        // Avant une publication : IMPRELIA_MSI designe l'installateur signe a controler, comme le fera l'application.
        if (Environment.GetEnvironmentVariable("IMPRELIA_MSI") is { Length: > 0 } msi) { var bad = ReleaseFile.Problem(msi, Sha(msi), "A393A7E52EC175A98302452A679F49080597284B"); Check.True(bad is null, $"installateur : {bad}"); Console.WriteLine("        installateur accepté"); }
    }
}

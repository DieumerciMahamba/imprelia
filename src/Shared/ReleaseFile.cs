using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Imprelia;

/// <summary>Une version publiee du projet, et les controles faits avant de l'installer.</summary>
public sealed record ReleaseFile(Version Version, string Notes, string Url, string Sha, long Size)
{
    public static ReleaseFile? Read(string json, Version now, string home)
    {
        using var d = JsonDocument.Parse(json); var r = d.RootElement; if (!Version.TryParse(r.GetProperty("tag_name").GetString()?.TrimStart('v'), out var v) || v <= now) return null;
        foreach (var a in r.GetProperty("assets").EnumerateArray()) if (a.GetProperty("name").GetString() is { } n && n.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) && a.TryGetProperty("digest", out var g) && g.GetString() is { } sha && sha.StartsWith("sha256:") && a.GetProperty("browser_download_url").GetString() is { } u && u.StartsWith(home + "/releases/download/", StringComparison.OrdinalIgnoreCase)) return new(v, r.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "", u, sha[7..], a.GetProperty("size").GetInt64());
        return null;
    }

    /// <summary>Nul si le fichier est bien celui publie par Mercy Technology.</summary>
    public static string? Problem(string file, string sha, string signer)
    {
        using (var s = File.OpenRead(file)) if (!Convert.ToHexString(SHA256.HashData(s)).Equals(sha, StringComparison.OrdinalIgnoreCase)) return "Le fichier reçu est incomplet ou modifié : il n'a pas été installé.";
#pragma warning disable SYSLIB0057
        try { using var c = new X509Certificate2(X509Certificate.CreateFromSignedFile(file)); if (!c.Thumbprint.Equals(signer, StringComparison.OrdinalIgnoreCase)) return "Ce fichier n'est pas signé par Mercy Technology : il n'a pas été installé."; } catch (CryptographicException) { return "Ce fichier n'est pas signé : il n'a pas été installé."; }
#pragma warning restore SYSLIB0057
        // Signature intacte exigee. Seule reserve admise : un certificat que Windows ne connait pas encore, puisque nous venons de verifier que c'est le notre.
        return Verify(file) is 0 or 0x800B0109 or 0x800B010A ? null : "La signature de ce fichier est abîmée : il n'a pas été installé.";
    }

    static uint Verify(string file)
    {
        var p = Marshal.StringToCoTaskMemUni(file); var fi = new FileInfo3 { Size = (uint)Marshal.SizeOf<FileInfo3>(), Path = p }; var pf = Marshal.AllocCoTaskMem(Marshal.SizeOf<FileInfo3>()); Marshal.StructureToPtr(fi, pf, false);
        try { var d = new TrustData { Size = (uint)Marshal.SizeOf<TrustData>(), UI = 2, Choice = 1, File = pf, State = 1, Flags = 0x1000 }; var g = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); var r = WinVerifyTrust(-1, ref g, ref d); d.State = 2; WinVerifyTrust(-1, ref g, ref d); return r; } finally { Marshal.FreeCoTaskMem(p); Marshal.FreeCoTaskMem(pf); }
    }
    [StructLayout(LayoutKind.Sequential)] struct FileInfo3 { public uint Size; public nint Path, Handle, Subject; }
    [StructLayout(LayoutKind.Sequential)] struct TrustData { public uint Size; public nint Policy, Sip; public uint UI, Revocation, Choice; public nint File; public uint State; public nint StateData, Url; public uint Flags, Context; public nint Settings; }
    [DllImport("wintrust.dll")] static extern uint WinVerifyTrust(nint h, ref Guid g, ref TrustData d);
}

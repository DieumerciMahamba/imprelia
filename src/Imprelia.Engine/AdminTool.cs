using Imprelia;
using System.Diagnostics;

/// <summary>
/// Actions qui demandent les droits d'administrateur. L'interface les lance avec la confirmation de Windows ;
/// le service, lui, n'a jamais ces droits.
/// </summary>
static class AdminTool
{
    static int Ps(string script, params (string k, string v)[] vars)
    {
        // Les valeurs passent par l'environnement : aucun nom de dossier ne peut etre interprete comme une commande.
        var i = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", "$ErrorActionPreference='Stop'; try { " + script + "; exit 0 } catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }"]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var (k, v) in vars) i.Environment[k] = v;
        using var p = Process.Start(i)!; var err = p.StandardError.ReadToEnd(); p.WaitForExit(); if (p.ExitCode != 0) Console.Error.WriteLine(err.Trim()); return p.ExitCode;
    }

    /// <summary>Demande au moteur ses noms et son port, puis ajoute ses imprimantes a la liste de Windows.</summary>
    static async Task<string?> LocalPrinters()
    {
        using var h = new HttpClient(new SocketsHttpHandler { ConnectCallback = async (_, ct) => { var p = new System.IO.Pipes.NamedPipeClientStream(".", AppPaths.Pipe, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous); try { await p.ConnectAsync(5000, ct); return p; } catch { p.Dispose(); throw; } } }) { BaseAddress = new Uri("http://imprelia/"), Timeout = TimeSpan.FromSeconds(20) };
        for (var i = 0; i < 12; i++) try { var s = Json.Read<Snapshot>(await h.GetStringAsync("live?since=0")); if (s.Server.IppPort > 0) return Do(["printers-local", s.Server.IppPort.ToString(), s.Settings.SmartPrinterName, s.Settings.EnablePreviewPrinter ? s.Settings.PreviewPrinterName : ""]) == 0 ? null : "Les imprimantes n'ont pas pu être ajoutées à Windows."; } catch (Exception e) when (e is HttpRequestException or TaskCanceledException or TimeoutException) { await Task.Delay(1500); }
        return "Le moteur ne répond pas.";
    }

    static int Say(string? err) { if (err is not null) Console.Error.WriteLine(err); return err is null ? 0 : 1; }

    public static int Run(string[] a)
    {
        // L'interface ne peut pas lire la sortie d'un programme lance avec les droits d'administrateur : il lui laisse un mot.
        if (a is [var r, ..] && r.StartsWith("--rapport=")) { using var w = new StringWriter(); Console.SetError(w); var n = Do(a[1..]); if (w.ToString().Trim() is { Length: > 0 } t && Path.GetFileName(r).StartsWith("imprelia-") && r.EndsWith(".txt")) try { using var f = new StreamWriter(new FileStream(r["--rapport=".Length..], FileMode.CreateNew)); f.Write(t); } catch (IOException) { } return n; }
        return Do(a);
    }

    static int Do(string[] a)
    {
        switch (a)
        {
            // Lance par l'installateur. Le dossier de donnees contient des documents : ni les autres comptes du PC ni le reseau ne le lisent.
            case ["install"]:
            {
                var n = Ps("$d = $env:IMP_D; New-Item -ItemType Directory -Force $d | Out-Null; $a = New-Object Security.AccessControl.DirectorySecurity; $a.SetAccessRuleProtection($true, $false); $a.SetOwner((New-Object Security.Principal.SecurityIdentifier 'S-1-5-32-544')); foreach ($x in @(@('S-1-5-18','FullControl'), @('S-1-5-32-544','FullControl'), @('S-1-5-19','Modify'))) { $a.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule((New-Object Security.Principal.SecurityIdentifier $x[0]), $x[1], 'ContainerInherit,ObjectInherit', 'None', 'Allow'))) }; Set-Acl -LiteralPath $d -AclObject $a", ("IMP_D", AppPaths.Data)); return Do(["firewall"]) | n;
            }
            // Retire ce qu'Imprelia a ajoute a Windows. Les documents et les reglages restent.
            case ["uninstall"]:
                return Ps("Get-NetFirewallRule -Name 'Imprelia*' -ErrorAction SilentlyContinue | Remove-NetFirewallRule; Get-Printer | Where-Object { $_.Comment -eq 'Imprelia' } | Remove-Printer; Get-SmbShare | Where-Object { $_.Description -eq 'Imprelia' } | Remove-SmbShare -Force");
            case ["printers-local"]: return Say(LocalPrinters().GetAwaiter().GetResult());
            case ["firewall"]:
                return Ps("Get-NetFirewallRule -Name 'Imprelia*' -ErrorAction SilentlyContinue | Remove-NetFirewallRule; New-NetFirewallRule -Name 'Imprelia-TCP' -DisplayName 'Imprelia' -Direction Inbound -Action Allow -Program $env:IMP_EXE -Protocol TCP -Profile Any -RemoteAddress LocalSubnet,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16 | Out-Null; New-NetFirewallRule -Name 'Imprelia-UDP' -DisplayName 'Imprelia (découverte)' -Direction Inbound -Action Allow -Program $env:IMP_EXE -Protocol UDP -LocalPort 5353 -Profile Any -RemoteAddress LocalSubnet | Out-Null", ("IMP_EXE", Environment.ProcessPath!));
            case ["ip-auto", var idx] when int.TryParse(idx, out var i1): return Say(FixedAddress.Apply(new(i1, true)).GetAwaiter().GetResult());
            case ["ip-fix", var idx, var ip, var mask, var gw, var dns] when int.TryParse(idx, out var i2): return Say(FixedAddress.Apply(new(i2, false, ip, mask, gw, dns.Split(','))).GetAwaiter().GetResult());
            // Ajoute nos imprimantes a la liste de Windows, avec le pilote deja fourni par Windows.
            case ["printers-local", var port, var smart, var preview] when int.TryParse(port, out var ipp):
                return Ps("$l = @(@($env:IMP_S, 'ipp/print'), @($env:IMP_V, 'ipp/print/apercu')); foreach ($x in $l) { if (-not $x[0]) { continue }; if (Get-Printer -Name $x[0] -ErrorAction SilentlyContinue) { continue }; $avant = @(Get-Printer | ForEach-Object Name); Add-Printer -IppURL ('ipp://127.0.0.1:' + $env:IMP_T + '/' + $x[1]); $neuf = Get-Printer | Where-Object { $avant -notcontains $_.Name } | Select-Object -First 1; if (-not $neuf) { throw 'Windows n a pas ajouté l imprimante.' }; Set-Printer -Name $neuf.Name -Comment 'Imprelia'; if ($neuf.Name -ne $x[0]) { Rename-Printer -Name $neuf.Name -NewName $x[0] } }", ("IMP_T", ipp.ToString()), ("IMP_S", smart), ("IMP_V", preview));
            case ["spooler"]: return Ps("Restart-Service Spooler -Force");
            case ["service-start"]: return Ps("Start-Service Imprelia");
            case ["service-restart"]: return Ps("Restart-Service Imprelia -Force");
            // Droits du service sur un dossier choisi par la personne (lecture ou modification).
            case ["grant", var path, "read" or "write"]:
                return Ps("$r = if ($env:IMP_W -eq 'write') { 'Modify' } else { 'ReadAndExecute' }; $acl = Get-Acl -LiteralPath $env:IMP_P; $who = New-Object Security.Principal.SecurityIdentifier 'S-1-5-19'; $acl.SetAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($who, $r, 'ContainerInherit,ObjectInherit', 'None', 'Allow'))); Set-Acl -LiteralPath $env:IMP_P -AclObject $acl", ("IMP_P", path), ("IMP_W", a[2]));
            // Partage Windows : comptes = liste separee par |, droits Read ou Change.
            case ["share", var name, var path, "Read" or "Change", var accounts]:
                return Ps("$l = $env:IMP_A -split '\\|'; Get-SmbShare -Name $env:IMP_N -ErrorAction SilentlyContinue | Where-Object { $_.Path -ne $env:IMP_P } | ForEach-Object { throw \"Un autre partage Windows porte déjà ce nom.\" }; if (Get-SmbShare -Name $env:IMP_N -ErrorAction SilentlyContinue) { Remove-SmbShare -Name $env:IMP_N -Force }; if ($env:IMP_R -eq 'Change') { New-SmbShare -Name $env:IMP_N -Path $env:IMP_P -ChangeAccess $l -Description 'Imprelia' | Out-Null; $n='Modify' } else { New-SmbShare -Name $env:IMP_N -Path $env:IMP_P -ReadAccess $l -Description 'Imprelia' | Out-Null; $n='ReadAndExecute' }; $acl = Get-Acl -LiteralPath $env:IMP_P; foreach ($u in $l) { $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($u, $n, 'ContainerInherit,ObjectInherit', 'None', 'Allow'))) }; Set-Acl -LiteralPath $env:IMP_P -AclObject $acl", ("IMP_N", name), ("IMP_P", path), ("IMP_R", a[3]), ("IMP_A", accounts));
            case ["unshare", var name]: return Ps("Get-SmbShare -Name $env:IMP_N | Where-Object { $_.Description -eq 'Imprelia' } | Remove-SmbShare -Force", ("IMP_N", name));
            default: Console.Error.WriteLine("Commande inconnue."); return 2;
        }
    }
}

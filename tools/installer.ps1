# Fabrique out\Imprelia-<version>.msi : programmes + runtime .NET prive. Ne publie rien et n'installe rien.
# Wix : dossier de WiX Toolset 3.11 (candle.exe, light.exe). Signataire : empreinte du certificat de signature, facultative.
param([string]$Wix = "$env:WIX\bin", [string]$Signataire = "", [string]$Runtime = "10.0.5", [string]$DotNet = "$env:ProgramFiles\dotnet", [switch]$SansCompiler)
$ErrorActionPreference = 'Stop'; $root = Split-Path $PSScriptRoot -Parent; $src = "$root\out\pkg"; $obj = "$root\out\wix"
$version = ([xml](Get-Content "$root\Directory.Build.props")).Project.PropertyGroup.Version
if (-not $SansCompiler -and (Test-Path $src)) { Remove-Item -Recurse -Force $src }; if (Test-Path $obj) { Remove-Item -Recurse -Force $obj }; New-Item -ItemType Directory -Force $src, $obj | Out-Null
if (-not $SansCompiler) {
foreach ($p in 'Engine', 'App') { & dotnet publish "$root\src\Imprelia.$p\Imprelia.$p.csproj" -c Release --no-self-contained -v q -nologo -o $src; if ($LASTEXITCODE) { throw "compilation de $p" } }
# Runtime prive : rien a installer sur le PC de destination. Seule la langue francaise est gardee.
$rt = "$src\runtime"; New-Item -ItemType Directory -Force "$rt\host\fxr", "$rt\shared" | Out-Null; Copy-Item -Recurse "$DotNet\host\fxr\$Runtime" "$rt\host\fxr\$Runtime"; Copy-Item "$DotNet\LICENSE.txt", "$DotNet\ThirdPartyNotices.txt" $rt
foreach ($f in 'Microsoft.NETCore.App', 'Microsoft.AspNetCore.App', 'Microsoft.WindowsDesktop.App') { New-Item -ItemType Directory -Force "$rt\shared\$f" | Out-Null; Copy-Item -Recurse "$DotNet\shared\$f\$Runtime" "$rt\shared\$f\$Runtime"; Get-ChildItem -Directory "$rt\shared\$f\$Runtime" | Where-Object Name -ne 'fr' | Remove-Item -Recurse -Force }
}
function Signer([string[]]$f) {
    if (-not $Signataire) { return }; $c = Get-Item "Cert:\CurrentUser\My\$Signataire"
    foreach ($x in $f) { $d = Get-AuthenticodeSignature $x; if ($d.TimeStamperCertificate -and $d.SignerCertificate.Thumbprint -eq $Signataire -and $d.Status -ne 'HashMismatch') { continue }; $ok = $false; foreach ($n in 1..3) { $s = Set-AuthenticodeSignature -FilePath $x -Certificate $c -HashAlgorithm SHA256 -TimestampServer 'http://timestamp.digicert.com'; if ($s.TimeStamperCertificate -and $s.SignerCertificate.Thumbprint -eq $Signataire) { $ok = $true; break }; Start-Sleep 2 }; if (-not $ok) { throw "signature de $x : $($s.StatusMessage)" } }
}
Signer (Get-ChildItem $src -File | Where-Object { $_.Name -like 'Imprelia*' -and $_.Extension -in '.exe', '.dll' } | ForEach-Object FullName)
# Liste des fichiers pour WiX.
$x = New-Object Text.StringBuilder; $dirs = @{ '' = 'INSTALLDIR' }; $refs = @(); $n = 0; [void]$x.AppendLine('<Wix xmlns="http://schemas.microsoft.com/wix/2006/wi"><Fragment>')
foreach ($d in Get-ChildItem -Recurse -Directory $src | Sort-Object FullName) { $rel = $d.FullName.Substring($src.Length + 1); $up = Split-Path $rel -Parent; $n++; $dirs[$rel] = "d$n"; [void]$x.AppendLine("<DirectoryRef Id=`"$($dirs[$up])`"><Directory Id=`"d$n`" Name=`"$($d.Name)`" /></DirectoryRef>") }
foreach ($f in Get-ChildItem -Recurse -File $src) { $rel = $f.FullName.Substring($src.Length + 1); if ($rel -in 'Imprelia.exe', 'Imprelia.Engine.exe') { continue }; $n++; $refs += "f$n"; [void]$x.AppendLine("<DirectoryRef Id=`"$($dirs[[string](Split-Path $rel -Parent)])`"><Component Id=`"f$n`" Guid=`"*`" Win64=`"yes`"><File Id=`"f$n`" Source=`"$($f.FullName)`" KeyPath=`"yes`" /></Component></DirectoryRef>") }
[void]$x.AppendLine('<ComponentGroup Id="Fichiers">' + (($refs | ForEach-Object { "<ComponentRef Id=`"$_`" />" }) -join '') + '</ComponentGroup></Fragment></Wix>'); [IO.File]::WriteAllText("$obj\fichiers.wxs", $x.ToString(), (New-Object Text.UTF8Encoding $false))
& "$Wix\candle.exe" -nologo -arch x64 "-dVersion=$version" "-dRoot=$root" "-dSrc=$src" -ext WixUtilExtension -ext WixUIExtension -out "$obj\" "$root\installer\Imprelia.wxs" "$obj\fichiers.wxs"; if ($LASTEXITCODE) { throw 'candle' }
& "$Wix\light.exe" -nologo -sval -spdb -cultures:fr-FR -ext WixUtilExtension -ext WixUIExtension -out "$root\out\Imprelia-$version.msi" "$obj\Imprelia.wixobj" "$obj\fichiers.wixobj"; if ($LASTEXITCODE) { throw 'light' }
Signer "$root\out\Imprelia-$version.msi"; Remove-Item -Recurse -Force $obj; $m = Get-Item "$root\out\Imprelia-$version.msi"; "{0} : {1:N0} Mo, {2} fichiers" -f $m.Name, ($m.Length / 1MB), $n

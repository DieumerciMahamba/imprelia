#!/bin/bash
# Images de l'interface a plusieurs tailles, avec des imprimantes simulees. Usage : tools/captures.sh <dossier> <pages> <taille...>
cd "$(dirname "$0")/.."; out="$1"; pages="$2"; shift 2; d=$(mktemp -d); mkdir -p "$out"
T=tests/Imprelia.Tests/bin/Debug/net10.0-windows/win-x64/Imprelia.Tests.exe; A=src/Imprelia.App/bin/Debug/net10.0-windows/win-x64/Imprelia.exe
IMPRELIA_DATA="$(cygpath -w "$d")" IMPRELIA_PIPE=Imprelia.Demo timeout 110 $T sim demo ${ALLURE:-3400} > "$d/demo.txt" 2>&1 & demo=$!; sleep 9
for t in "$@"; do IMP_TAILLE=$t IMP_PAGES=$pages IMPRELIA_PIPE=Imprelia.Demo timeout 60 $A --captures "$out/$t" & p="$p $!"; done; wait $p; kill $demo 2>/dev/null; cat "$out"/*/erreurs.txt 2>/dev/null | head -20

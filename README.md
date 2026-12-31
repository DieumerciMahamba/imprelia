<p align="center"><img src="src/Imprelia.Core/Web/site/icone-512.png" width="112" alt="Logo d'Imprelia"></p>
<h1 align="center">Imprelia</h1>
<p align="center">Le serveur d'impression libre pour les entreprises, les écoles et les bureaux.<br>
Un PC Windows devient l'imprimante de tous les appareils du réseau, sans pilote à installer.</p>
<p align="center"><a href="https://github.com/DieumerciMahamba/imprelia/releases/latest"><b>Télécharger pour Windows 10 et 11</b></a> · <a href="#support-et-soutien">Support</a> · <a href="CONTRIBUTING.md">Participer</a> · <a href="#in-english">English</a></p>

![Accueil d'Imprelia](docs/images/accueil.png)

## À quoi ça sert
- **Imprimer depuis tout** : iPhone, Android, Windows, Mac et Linux voient « Imprelia » dans leur liste d'imprimantes.
- **Laisser le serveur choisir** : il prend l'imprimante qui convient (couleur, recto verso, format) et change si elle tombe en panne.
- **Ne rien perdre** : chaque document est écrit sur le disque avant d'être accepté. Après une coupure de courant, la file reprend.
- **Voir avant d'imprimer** : aperçu fidèle, livret, affiche, plusieurs pages par feuille, filigrane, choix des pages.
- **Partager des fichiers** avec des droits par personne ou par groupe.
- **Suivre** : file d'attente, historique, coûts, quotas, encre, diagnostic des pannes.
- **Imprimer de l'extérieur**, avec un chiffrement de bout en bout (le relais ne peut rien lire).

![Aperçu avant impression](docs/images/apercu.png)

## Installer
1. Téléchargez `Imprelia-….msi` depuis la [dernière version](https://github.com/DieumerciMahamba/imprelia/releases/latest).
2. Ouvrez-le et suivez les étapes. Tout est inclus.
3. Ouvrez Imprelia : les imprimantes déjà branchées sont proposées.

Le fichier est signé par **Mercy Technology** avec un certificat que nous avons créé nous-mêmes. Windows ne le connaît pas encore
et peut donc afficher « éditeur inconnu ». Pour vérifier le fichier, comparez son empreinte à celle de `SHA256SUMS.txt` :

```powershell
Get-FileHash .\Imprelia-1.1.0.msi
```

## Ce qui a été essayé, et ce qui ne l'a pas encore été
| Essayé sur de vraies machines | Essayé seulement en simulation |
|---|---|
| Installation et mise à jour sur Windows 11 | Impression à distance par Internet (relais) |
| Impression USB sur une EPSON L3150 | Longues files avec plusieurs imprimantes et pannes |
| Envoi d'un PDF depuis un téléphone Android (reçu, puis annulé avant la sortie du papier) | Impression depuis iPhone, Mac et Linux |
| Arrêt brutal du service, puis reprise | Adresse IP fixe, Windows 10 |

Vos retours sur d'autres modèles d'imprimantes sont très utiles : [racontez votre essai](https://github.com/DieumerciMahamba/imprelia/issues/new/choose).

## Compiler
Il faut Windows et le [SDK .NET 10](https://dotnet.microsoft.com/download). Aucun paquet extérieur n'est utilisé.

```powershell
dotnet build src/Imprelia.App
dotnet build src/Imprelia.Engine
dotnet run --project tests/Imprelia.Tests
```

L'installateur se fabrique avec `tools/installer.ps1` et WiX Toolset 3.11. L'organisation du code est décrite dans
[docs/ETUDE.md](docs/ETUDE.md), et le relais dans [docs/RELAIS.md](docs/RELAIS.md).

## Support et soutien
Imprelia est conçu et développé par **Mercy Technology**, sous la direction de Dieumerci Mahamba.

- Support technique : [WhatsApp +243 895 999 082](https://wa.me/243895999082), [mercytechcorp@gmail.com](mailto:mercytechcorp@gmail.com)
- Défaut ou idée : [ouvrir un ticket](https://github.com/DieumerciMahamba/imprelia/issues/new/choose)
- Soutenir le projet : financer une fonction, demander une installation accompagnée ou une formation, ou donner une étoile. Écrivez-nous.
- Nos autres logiciels : [Edu Manage Pro](https://www.edurdc.com/), [JPCloud](https://jpbusiness.online/store.php), [Atlas](https://github.com/DieumerciMahamba/atlas-mercy-technology)

## In English
Imprelia turns a Windows PC into a driverless print server for phones and computers (IPP Everywhere, AirPrint and Mopria
compatible), with smart printer selection, failover, a crash-safe queue, preview, file sharing and end-to-end encrypted remote
printing. The interface is in French for now; an English translation is the first item on our wish list and contributions are welcome.

## Licence
[MIT](LICENSE), © 2026 Mercy Technology. Windows, AirPrint, Android et les marques d'imprimantes appartiennent à leurs propriétaires.

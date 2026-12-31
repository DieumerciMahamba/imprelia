# Imprelia : étude de départ

## L'idée
Un PC Windows devient **l'imprimante du réseau**. Les téléphones et les ordinateurs voient « Imprelia » dans leur liste
d'imprimantes, sans pilote. Imprelia reçoit le document, le garde en sécurité, choisit la bonne imprimante de la table
(USB ou réseau), suit la sortie du papier et change d'imprimante en cas de panne.

## Pourquoi aucun pilote n'est nécessaire
iPhone, Android, Windows 10/11, macOS et Linux savent tous imprimer sur une imprimante réseau au standard **IPP Everywhere**
(même base que AirPrint et Mopria). Imprelia parle ce standard et s'annonce par mDNS (Bonjour). Seul le serveur garde les pilotes.

## Architecture

    appareils --IPP 631 / page web 8631--> MOTEUR (service Windows, compte limité)
                                            file sur disque (SQLite de Windows)
                                            choix de l'imprimante, suivi, bascule
                                              |-- processus d'impression isolés --> pilotes Windows (USB) ou IPP direct (réseau)
    interface (WPF) --canal local--------->   |-- état : spouleur, SNMP, IPP

| Partie | Rôle | Pourquoi séparée |
|---|---|---|
| Moteur `Imprelia.Engine.exe service` | Service Windows « Service local » | Démarre sans session, relancé par Windows, peu de droits |
| `Imprelia.Engine.exe worker` | Lit les PDF, charge les pilotes | Un pilote ou un PDF défectueux ne fait tomber que ce processus |
| `Imprelia.exe` | Fenêtre et icône près de l'heure | On peut la fermer, l'impression continue |
| `Imprelia.Engine.exe admin` | Pare-feu, partages Windows | Seule partie élevée, avec la confirmation de Windows |

## Technologie retenue : C# / .NET 10, WPF, WiX
- Déjà installés sur le PC de développement ; **aucune bibliothèque téléchargée** (PDF et SQLite viennent de Windows).
- Compilation en moins d'une minute, contre 40 minutes et plus avec Gradle et Compose.
- Accès direct au spouleur, au service Windows et au canal local. Animations calculées par la carte graphique.
- Le programme livré contient son propre .NET : rien à installer sur le PC du client.

Écartés : Kotlin/Compose (compilation lente, service Windows difficile), Electron (lourd pour un programme permanent).

## Règles de sûreté de la file
1. Un document n'est confirmé à l'appareil qu'une fois **physiquement écrit** sur le disque.
2. Chaque envoi laisse une trace et une marque (`[IMP-…]`) : au redémarrage, on sait si l'imprimante l'avait déjà reçu.
3. Si une partie est déjà sortie, le serveur **demande** (reprendre à la page n, tout refaire, terminer) au lieu de gaspiller du papier.
4. Si rien n'est disponible, le document attend ; il n'est pas perdu.

## Fonctions
**Version 1 (indispensable)** : service permanent ; détection USB et réseau ; ajout et partage ; imprimante intelligente ;
bascule ; file équitable entre les personnes ; groupes d'imprimantes ; état et encre ; page web d'envoi ; retrait sur code ;
dossiers partagés avec droits ; historique, coûts, quotas ; journal et diagnostic ; dossier surveillé ; page d'essai.

**Version 2** : chiffrement (IPPS et HTTPS) ; Word et Excel sans passer par le PDF ; alertes par courriel ou Telegram ;
plusieurs serveurs qui se relaient ; impression à distance hors du réseau ; administration depuis un autre PC.

**Version 3** : comptes de l'annuaire de l'entreprise (Active Directory), badge, filigrane, numérisation vers un dossier.

## Limites connues
- Sur le réseau local, les documents circulent en clair en version 1, comme avec la plupart des imprimantes réseau.
- Une imprimante USB dit peu de choses de son état : cela dépend de son pilote.
- Les téléphones envoient un nom générique ; les quotas par personne sont fiables sur la page web avec mot de passe.

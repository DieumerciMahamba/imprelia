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
| `Imprelia.Relay` | Relais Internet, sur un serveur en ligne | Aveugle : ne voit que des octets chiffrés |
| `Imprelia.Engine.exe admin` | Pare-feu, partages Windows, adresse IP | Seule partie élevée, avec la confirmation de Windows |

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
**Faites** : service permanent ; détection USB et réseau ; ajout en un clic ; imprimante intelligente et bascule ; « Imprelia Aperçu »
(aperçu et réglages avant impression, depuis toutes les applications) ; file équitable, priorités, impression programmée ; groupes et
préréglages ; livret, affiche, filigrane, plusieurs pages par feuille ; état et encre ; page web avec aperçu ; retrait sur code ; dossiers
partagés avec droits ; comptes, rôles, quotas, coûts, historique et statistiques ; gestion chiffrée depuis un autre bureau ; impression
depuis la maison (voir RELAIS.md) ; adresse IP fixe ou automatique ; dossier surveillé ; journal, diagnostic et réparations ; sauvegarde.

**À venir** : Word et Excel envoyés depuis un téléphone (aujourd'hui : enregistrer en PDF, ou imprimer depuis l'application) ;
alertes par courriel ; plusieurs serveurs qui se relaient ; annuaire d'entreprise ; badge ; numérisation.

## Limites connues
- Entre les appareils et le serveur, sur le réseau local, l'impression directe (IPP) circule en clair, comme avec la plupart des
  imprimantes réseau. La gestion à distance et l'impression depuis la maison sont chiffrées.
- Une imprimante USB dit peu de choses de son état : cela dépend de son pilote.
- Les téléphones envoient un nom générique ; les quotas par personne sont fiables sur la page web avec mot de passe.
- Le programme n'est pas signé : Windows affiche un avertissement à l'installation.

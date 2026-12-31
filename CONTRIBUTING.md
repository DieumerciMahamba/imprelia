# Participer à Imprelia
Merci de votre aide. Les messages en français et en anglais sont les bienvenus.

## Sans programmer
- Essayez Imprelia avec votre imprimante et dites-nous le modèle, ce qui marche et ce qui ne marche pas.
- Relisez les textes, proposez une traduction, faites connaître le projet.

## Avec du code
1. Ouvrez un ticket avant un grand changement, pour en parler.
2. Créez une branche, faites un changement à la fois, ajoutez un essai dans `tests/Imprelia.Tests`.
3. Lancez `dotnet run --project tests/Imprelia.Tests`, puis ouvrez une demande de fusion.

Règles du projet :
- aucun paquet extérieur sans en parler d'abord ;
- un document accepté ne doit jamais être perdu, ni imprimé deux fois sans demander ;
- textes courts et simples, icônes de Windows, pas d'emoji ;
- l'interface doit rester utilisable dans une fenêtre de 480 x 560, au clavier, et avec les animations coupées
  (`tools/captures.sh` produit les images à plusieurs tailles).

## Idées ouvertes
- interface en anglais, puis dans d'autres langues ;
- plusieurs serveurs qui se relaient ;
- numérisation depuis les imprimantes multifonctions ;
- connexion avec les comptes d'entreprise (Active Directory) ;
- essais sur davantage de modèles d'imprimantes.

En participant, vous acceptez que votre contribution soit publiée sous licence MIT.

# Relais Internet d'Imprelia

Le relais met en contact le serveur d'impression (qui l'appelle lui-même, rien n'est ouvert sur la box) et les appareils autorisés.
Il ne possède aucune clé, n'écrit rien sur disque et ne voit que des octets chiffrés, leur taille, l'heure et les adresses IP.

Limite à connaître : la page web ouverte à la maison est servie par le relais. Celui qui contrôle le relais pourrait modifier cette page.
Il doit donc être hébergé sur un serveur de confiance.

## Mise en ligne (Linux, avec un nom de domaine)
1. Installer le runtime ASP.NET Core 10.
2. Construire : `dotnet publish src/Imprelia.Relay -c Release -o out/relais`, puis copier `out/relais` dans `/opt/imprelia-relais`.
3. Service systemd :

```
[Service]
ExecStart=/usr/bin/dotnet /opt/imprelia-relais/Imprelia.Relay.dll
Environment=IMPRELIA_ADRESSE=http://127.0.0.1:8650 IMPRELIA_DERRIERE_PROXY=1 IMPRELIA_CLE=<clé longue choisie>
DynamicUser=yes
Restart=always
[Install]
WantedBy=multi-user.target
```

4. nginx, avec un certificat HTTPS (obligatoire : le navigateur refuse sinon le chiffrement) :

```
location / {
  proxy_pass http://127.0.0.1:8650;
  proxy_http_version 1.1;
  proxy_set_header Upgrade $http_upgrade;
  proxy_set_header Connection "upgrade";
  proxy_set_header Host $host;
  proxy_set_header X-Forwarded-For $remote_addr;
  proxy_read_timeout 120s;
}
```

5. Dans Imprelia : Réglages, Accès, « Imprimer depuis la maison » : adresse `https://…` et clé du relais.
6. Personnes, une personne, « Autoriser un appareil par Internet » : code QR ou lien, valable une fois, 24 heures.

## Chiffrement
ECDH P-256 éphémère de chaque côté, mélangé par HKDF-SHA256 au secret de l'appareil (256 bits), puis AES-256-GCM avec une clé par sens et un
compteur. Un message modifié, rejoué ou manquant ferme la liaison. La clé de l'appareil n'est pas exportable du navigateur.

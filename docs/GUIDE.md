# Guide d'utilisation — Mareya USB Fix

Mareya USB Fix supprime le **virus « raccourci »** : celui qui cache vos fichiers sur une clé USB
ou un disque dur et les remplace par des raccourcis.

## 1. Télécharger

Téléchargez **`MareyaUSBFix.exe`** depuis la page des versions :
https://github.com/mareya-group/mareya-usb-fix/releases/latest

Il n'y a rien à installer. Le logiciel fonctionne sur Windows 7, 8, 10 et 11.

## 2. Premier lancement : l'avertissement de Windows

Le logiciel n'est pas encore signé numériquement. Au premier lancement, Windows peut afficher
**« Windows a protégé votre ordinateur »** :

1. Cliquez sur **Informations complémentaires**.
2. Cliquez sur **Exécuter quand même**.

Windows demande ensuite l'autorisation administrateur : répondez **Oui**. Elle est nécessaire
pour nettoyer l'ordinateur.

## 3. Réparer une clé

1. Branchez la clé USB (ou le disque dur).
2. Choisissez-la dans la liste **Lecteur à réparer**.
3. Laissez cochée l'option **Nettoyer aussi l'ordinateur**. C'est l'ordinateur infecté qui
   réinfecte chaque clé : si on ne nettoie que la clé, le virus revient.
4. Cliquez sur **Analyser**.
5. La liste affiche ce qui a été trouvé :
   - **en rouge, cochés** : éléments du virus, ils seront supprimés ;
   - **en orange, non cochés** : éléments à vérifier. Cochez-les seulement si vous ne les
     reconnaissez pas.
6. Cliquez sur **Réparer la sélection**.

Vos fichiers réapparaissent. **Ils ne sont jamais supprimés** : le virus les avait seulement cachés.
Si le virus les avait rangés dans un dossier caché sans nom, ils sont remis à leur place et ce
dossier est supprimé. Si un fichier du même nom existait déjà, il est conservé sous le nom
« nom (2) » : rien n'est écrasé.

### Dossiers « found.000 »

Ces dossiers (`found.000`, `found.001`…) sont créés par **Windows** quand il répare un disque :
ils contiennent des morceaux de fichiers abîmés (`.CHK`), rarement utiles. Ils appartiennent au
système, c'est pourquoi Windows refuse de les supprimer. Mareya USB Fix les affiche **en orange,
non cochés** : cochez-les puis cliquez sur **Réparer la sélection** pour les supprimer.

### Quarantaine : rien n'est supprimé définitivement

Les éléments retirés de la clé (raccourcis piégés, scripts du virus…) ne sont pas effacés : ils
sont déplacés dans le dossier **« Quarantaine Mareya USB Fix »** à la racine, rangés par date et
rendus inoffensifs (extension `.quarantaine`). Si un élément vous appartenait, déplacez-le hors de
ce dossier et retirez `.quarantaine` de son nom. Quand le client a vérifié ses fichiers, la page
**Quarantaine** permet de supprimer définitivement les éléments cochés.

Il en va de même pour ce qui est retiré de l'**ordinateur** (scripts, lancements automatiques,
tâches planifiées) : ouvrez la page **Quarantaine** et choisissez la tuile **C:** pour les remettre
en place.

Un dossier ou un programme (.exe) n'est **jamais** retiré d'office parce qu'il est caché : vos
installateurs sont simplement réaffichés.

## 4. Vacciner la clé (conseillé)

Après la réparation, le logiciel propose de **vacciner** la clé. Il y crée un dossier protégé
`autorun.inf` qui empêche de nombreux virus de s'installer sur la clé. Ce dossier est caché et ne
prend aucune place.

## 5. Protection automatique

Cochez **Protection automatique** en bas de la fenêtre :

- le logiciel démarre avec Windows (icône près de l'horloge) ;
- chaque clé branchée est analysée et nettoyée automatiquement ;
- une notification indique le résultat.

Idéal pour un cybercafé, une école, un bureau ou un photocopieur où beaucoup de clés passent.
Quand vous lancez une version plus récente du logiciel, la protection se met à jour avec elle.
Pour l'arrêter : clic droit sur l'icône, puis **Désactiver la protection automatique**.

## Ce que le logiciel nettoie

**Sur la clé ou le disque**

- les raccourcis piégés qui lancent un script ;
- les scripts cachés (`.vbs`, `.vbe`, `.js`, `.wsf`…) et les programmes cachés à la racine ;
- les fichiers `autorun.inf` ;
- les dossiers cachés du virus (par exemple `WindowsServices`) ;
- les fichiers et dossiers rendus invisibles, qui sont réaffichés.

**Sur l'ordinateur**

- les scripts du virus en cours d'exécution (`wscript`, `cscript`, `mshta`) ;
- les lancements automatiques au démarrage (registre et dossier « Démarrage ») ;
- les tâches planifiées qui lancent un script ;
- les réglages bloqués par le virus : Gestionnaire des tâches, Éditeur du registre, option
  « Afficher les fichiers cachés ».

Le disque où Windows est installé (en général `C:`) n'est jamais traité comme une clé.

## 6. Diagnostic du disque (onglet « Diagnostic du disque »)

**Vérifier la santé** (instantané, ne modifie rien) : verdict 🟢 Bon état / 🟠 À surveiller /
🔴 Risque de panne, avec température, heures d'utilisation, usure des SSD, secteurs défectueux,
modèle et numéro de série. Les clés USB et beaucoup de boîtiers externes ne transmettent pas ces
informations : le logiciel l'indique (« État inconnu ») au lieu d'inventer un résultat.

**Test rapide (≈ 5 min)** : le premier réflexe face à une clé ou un disque douteux. Le logiciel
place des **blocs témoins** de 1 Mo répartis du début à la fin de l'espace libre (un tous les 1 Go
pour 1 To), puis les relit. Une fausse capacité les perd ou les écrase les uns sur les autres :
verdict en quelques minutes, même pour 1 To. Fonctionne en NTFS et exFAT. En FAT32, un fichier ne
peut pas dépasser 4 Go : au-delà, formatez la clé en exFAT ou NTFS (si elle est vide) ou faites le test complet. Un résultat
« AUTHENTIQUE » est très fiable ; pour une preuve octet par octet, faites le test complet.

Si la santé affiche un **numéro de série illisible** ou un **modèle de boîtier USB** (JMicron,
ASMedia, Realtek…), le logiciel le signale : ce sont des indices fréquents de faux disques.

**Test complet** : détecte les **fausses clés et faux disques** (par exemple une
« 1 To » qui n'a que 32 Go). Le logiciel remplit l'**espace libre** de données de test, les relit
sans passer par la mémoire de Windows, et vérifie chaque octet. Sur un support authentique, vos fichiers ne sont pas touchés et
les fichiers de test sont supprimés à la fin, même si vous arrêtez le test. Pour vérifier toute la
capacité annoncée, testez la clé **vide** : sinon, le logiciel annonce seulement la capacité prouvée.
**Copiez d'abord les fichiers présents** : si la clé est fausse, le test peut les abîmer. Le test peut être long (≈ 1 h pour une clé USB 2.0 de 64 Go).

**Test de vitesse (rapide)** : écrit et relit 256 Mo pour mesurer la vitesse réelle.

## 6 bis. Effacement définitif (onglet « Effacement »)

Pour revendre ou rendre une clé ou un disque sans laisser les anciens fichiers : choisissez le
support, cliquez sur **« Effacer définitivement »** et tapez sa lettre pour confirmer. Le logiciel le
formate, écrase tout son espace avec des données aléatoires (puis les relit si « vérifier » est coché)
et le rend vide. Comptez environ 1 h pour 100 Go en USB 3 (le double avec la vérification). À la fin,
**« Certificat d'effacement »** crée une attestation pour le client. Le disque de Windows et la clé
d'où tourne le logiciel ne peuvent jamais être effacés. Si le disque a plusieurs partitions, seule celle
que vous choisissez est effacée : le logiciel et le certificat le précisent.

## 6 ter. Registre de l'atelier (onglet « Registre »)

Chaque intervention s'y inscrit toute seule : désinfection, analyse, diagnostic, test, batterie,
fiche PC, effacement (date, appareil, client si vous avez fait un rapport, résultat). Le fichier
**« Registre atelier Mareya.csv »** est rangé à côté du logiciel : si vous le lancez depuis votre clé
technicien, le registre voyage avec elle. « Ouvrir dans Excel » pour trier, filtrer ou imprimer.
Le bouton **Ajouter** note une intervention faite à la main (écran changé, Windows installé, vente…).

## 6 quater. Récupérer des fichiers supprimés (page « Récupération »)

**Avant tout : n'enregistrez plus rien sur la clé ou le disque concerné.** Un fichier supprimé reste
sur le disque jusqu'à ce qu'un autre prenne sa place.

1. Choisissez la clé ou le disque, puis **Rechercher** : le logiciel lit la table des fichiers et
   retrouve les noms et les dossiers d'origine, même après avoir vidé la Corbeille.
2. Rien trouvé, disque **formaté** ou « RAW » ? Lancez la **Recherche approfondie** : elle lit tout
   l'espace libre et reconnaît photos, vidéos, musiques MP3, PDF, fichiers Office et ZIP à leur contenu.
   Les noms d'origine sont alors perdus, et un fichier morcelé peut manquer ou être abîmé.
3. Cochez les fichiers, puis **Récupérer** vers un **autre** disque. Le logiciel refuse d'enregistrer
   sur le disque analysé, qui est seulement lu.

**Clé « Vous devez formater le disque »** : ne la formatez pas. Elle apparaît dans la liste avec la mention
« Illisible ». **Rechercher** relève alors tous ses fichiers, avec leurs noms si la table est encore lisible.

**Peu importe où la clé a été vidée ou formatée** : les traces sont sur la clé, pas dans l'ordinateur. Vous
pouvez donc récupérer ici une clé ou un disque venant d'un autre PC. Un formatage **complet** (non « rapide »)
efface tout. Un téléphone branché par câble n'est pas pris en charge ; sa carte mémoire, dans un lecteur, oui.

| Étiquette | Sens |
| --- | --- |
| Bon | l'emplacement du fichier n'a pas été réutilisé |
| Probable | emplacement déduit (clés FAT32) : ouvrez le fichier pour vérifier |
| Abîmé | une partie a été réutilisée par un autre fichier |

**Limites.** Sur un SSD, Windows efface réellement les fichiers supprimés en peu de temps : il n'y a
souvent plus rien à récupérer. Un disque qui claque ou se déconnecte doit aller chez un laboratoire :
insister peut l'achever.

## 6 quinquies. Sauvegarder avant une intervention (page « Sauvegarde »)

Choisissez le disque externe qui recevra la copie, vérifiez les dossiers cochés (Bureau, Documents,
Images, Vidéos, Musique, Téléchargements et OneDrive de chaque utilisateur), puis **Sauvegarder**.
**Ajouter un dossier** permet d'inclure un autre dossier : comptabilité, logiciel métier, disque de données…
Si le PC du client ne démarre plus, branchez son disque sur le vôtre : ses dossiers apparaissent aussi.

Chaque fichier copié est **relu sur le disque de destination et comparé à l'original**. Les originaux ne
sont jamais modifiés. La copie est rangée dans **« Sauvegarde Mareya »**, avec un rapport qui nomme les
fichiers non copiés (ouverts dans un logiciel, illisibles…). Un dossier marqué **« INCOMPLÈTE »** ou
**« en cours »** n'est pas une sauvegarde complète.

Ne sont pas inclus : les fichiers rangés ailleurs, si vous n'avez pas ajouté leur dossier, les logiciels, les mots de
passe et favoris des navigateurs, et les fichiers OneDrive présents seulement en ligne.

## 6 sexies. Nettoyer le PC (page « Nettoyage »)

**Espace disque** : la place prise par les fichiers temporaires, les caches des navigateurs et les mises
à jour déjà téléchargées. « Sans risque » est coché d'avance ; « À vérifier » (rapports de plantage,
Corbeille) ne l'est jamais. Documents, mots de passe et historique ne sont pas touchés. Attention : ces
fichiers sont supprimés définitivement, ils ne passent pas par la quarantaine.

**Démarrage** : les programmes lancés avec Windows. **Désactiver** fait comme le Gestionnaire des tâches :
rien n'est supprimé et **Réactiver** annule. Gardez les pilotes (son, pavé tactile, carte graphique).

## 6 septies. Mettre à jour le logiciel

Quand une version est publiée, un bouton **« Installer la version… »** apparaît en haut à droite. Le
logiciel la télécharge, vérifie son empreinte, se remplace au même endroit et se rouvre. Au moindre
doute, il garde la version actuelle.

## 7. Batterie d'un ordinateur portable (onglet « Batterie »)

**La santé déclarée.** À l'ouverture, le logiciel affiche ce que la **puce de la batterie déclare** :
capacité, cycles de charge, fabricant. En dessous de 60 %, il conseille de la remplacer.

Attention : **100 % déclarés ne prouvent pas que la batterie marche.** Une batterie neuve, copiée ou restée
longtemps en stock peut annoncer 100 % et ne pas alimenter le PC. Le logiciel affiche donc « à confirmer »
tant qu'elle n'est pas testée.

**Le « Test réel ».** Chargez la batterie à 50 % au moins, enregistrez vos documents, lancez le test et
débranchez le chargeur quand le logiciel le demande. L'ordinateur travaille alors à fond :

- **10 minutes** : la batterie alimente-t-elle vraiment le PC ? Le logiciel surveille les chutes de charge
  et de tension ;
- **décharge complète** (1 à 4 heures, batterie chargée à 80 % au moins) : mesure sa capacité réelle.

**Si le PC s'éteint d'un coup**, la batterie est défectueuse ou n'est pas compatible avec ce modèle.
Rebranchez le chargeur, rallumez et rouvrez le logiciel : il affiche le résultat, à remettre au client ou au
fournisseur avec **« Rapport client »**. Avant de rendre une batterie neuve, essayez-la dans un autre PC du
même modèle : si elle y marche, c'est le premier PC ou son connecteur qui est en cause.

## 8. Fiche PC (onglet « Fiche PC »)

La configuration de l'ordinateur s'affiche en quelques secondes : modèle et n° de série, processeur,
mémoire (type, vitesse, emplacements utilisés), disques et **santé du disque**, batterie, carte
graphique, écran, Windows et son **activation**. Le contrôle **Windows 11** dit si le PC peut le recevoir
officiellement, et sinon pourquoi (processeur, puce TPM, mémoire, mode de démarrage). « Fiche à envoyer » crée une image aux couleurs de
Mareya Group, avec si vous voulez le **prix** et la **garantie** : idéale pour vendre un PC d'occasion
(WhatsApp, impression, à coller sur la machine). Lancez le logiciel depuis une clé USB : rien n'est installé.

## 9. Rapport client

Après une analyse, une désinfection, un diagnostic de disque ou une analyse de batterie, cliquez sur
**« Rapport client »**. Saisissez si vous voulez le nom du client et son appareil : le rapport (une
image aux couleurs de Mareya Group) est enregistré sur le Bureau, dans le dossier **« Rapports Mareya »**,
et copié. Ouvrez la discussion WhatsApp du client et faites **Ctrl+V** pour le lui envoyer.

## Bon à savoir

- Mareya USB Fix cible le virus raccourci. Il ne remplace pas un antivirus : faites aussi une
  analyse complète avec **Windows Defender** (ou Malwarebytes, gratuit).
- Si un élément ne peut pas être supprimé, fermez les fichiers ouverts depuis la clé, puis
  relancez l'analyse.

## Pour les techniciens : ligne de commande

```
MareyaUSBFix.exe /scan E:\ [/system] [/repair] [/vaccinate] [/log rapport.txt]
```

| Option | Rôle |
| --- | --- |
| `/scan E:\` | lecteur à analyser |
| `/system` | analyse aussi l'ordinateur |
| `/repair` | applique les corrections (éléments du virus uniquement) |
| `/all` | avec `/repair` : inclut aussi les éléments « à vérifier » |
| `/vaccinate` | vaccine le lecteur |
| `/log fichier` | enregistre le rapport |
| `/health E:\` | état de santé du disque |
| `/captest E:\ [/speed \| /quick]` | test d'authenticité (0 = authentique, 1 = données perdues) |
| `/restore E:\` | remet en place tout le contenu de la quarantaine |
| `/recover E:\ F:\Dossier [/deep]` | récupère les fichiers supprimés de E: vers un autre lecteur |
| `/backup C:\Users\Awa\Documents F:\` | copie vérifiée d'un dossier |
| `/cleanup` | place récupérable, sans rien supprimer |
| `/startup` | programmes lancés au démarrage |

Code de retour : nombre d'éléments du virus restants (`0` = propre, `-1` = erreur).

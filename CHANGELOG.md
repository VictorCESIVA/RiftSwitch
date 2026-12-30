# Changelog

Toutes les modifications notables de **RiftSwitch** sont documentées dans ce fichier.

## [v1.5.1] - 2026-12-30

### Comptes et confidentialité

- Les actualisations de rang ne peuvent plus rétablir un compte supprimé ni annuler une modification d’identifiants. Une réponse partielle conserve les rangs déjà connus pour les autres files et jeux.
- L’import par lot protège mieux les mots de passe contenant des séparateurs. L’export chiffré signale les identifiants illisibles avant de remplacer une sauvegarde.
- Le mode Streamer masque les alias issus d’un identifiant, y compris dans l’éditeur et les paramètres. Vérifiez les anciens alias personnalisés avant de diffuser. Le diagnostic partagé exclut les journaux et les chemins locaux.

### Lancement et mises à jour

- Les raccourcis attendent le chargement des comptes et refusent les cibles ambiguës. La confirmation de fermeture d’un jeu reste limitée aux processus que vous avez validés.
- La synchronisation des réglages de League conserve une copie des dernières modifications avant de remplacer un fichier modifiable.
- Lors d’une mise à jour, RiftSwitch conserve l’exécutable en place si le remplacement échoue.

### Si vous synchronisez les réglages de League

Chaque profil est désormais associé à son compte principal. Les anciennes captures restent intactes. Ouvrez League avec votre compte principal pour enregistrer son profil. Si le fichier est en lecture seule, vérifiez vos réglages puis utilisez **Capturer** dans les paramètres.

## [v1.5.0] - 2026-12-14

### Rapidité & Quick-Switch Spotlight
- **Raccourci clavier global (`Ctrl+Alt+R`, configurable)** : ouvre le Quick-Switch centré sur l’écran actif avec focus immédiat sur la recherche, navigation `↑`/`↓`, lancement `Entrée` (ou `Shift+Entrée` pour le 2e jeu) et fermeture `Échap`.
- **Favoris épinglés, filtres par jeu & tags** : épinglez vos comptes favoris (`★`) en haut de liste quel que soit le tri, filtrez par jeu (*Tous · LoL · VALORANT*) et organisez vos fiches avec des tags libres cliquables.
- **Glisser-déposer & raccourcis bureau** : réorganisez les comptes par glisser-déposer (ou `Alt+↑`/`Alt+↓` au clavier) et créez des raccourcis bureau `.lnk` (`--launch <id> [--game lol|valorant]`) relayés par IPC local vers l’instance déjà ouverte.
- **Statut « En ligne » étendu à VALORANT / Riot Client** : détection de la session Riot Client active lorsque League n’est pas ouvert, et bouton **Importer la session active** dans l’éditeur.

### Multi-jeux, Confidentialité & Portabilité
- **Comptes multi-jeux** : associez League of Legends et VALORANT à un seul identifiant Riot avec jeu par défaut configurable, double bouton de lancement compact et synchronisation indépendante des rangs + delta discret (`LP` / `RR`).
- **Mode Streamer (`Ctrl+Shift+H`)** : masque en un clic les Riot IDs (`••••#•••`), notes, liens et identifiants dans la fenêtre principale, le Quick-Switch et l’éditeur.
- **Synchro des réglages LoL par compte Main** : option permettant de garder `PersistedSettings.json` modifiable sur votre compte Main (capture automatique) et verrouillé en lecture seule sur les autres comptes avec sauvegarde `.bak`.
- **Import par lot (`username:motdepasse`) & détection des doublons** : collage direct ou import `.txt`/`.csv` avec aperçu en direct, gestion des doublons, tag de lot et chiffrement DPAPI immédiat, plus alerte de doublon à l’ajout manuel.
- **Sauvegarde portable chiffrée (`.riftswitch`) & Diagnostic anonymisé** : export/import AES-256-GCM + PBKDF2 protégé par mot de passe maître (mode Fusionner ou Remplacer), et rapport de diagnostic nettoyé de toute donnée sensible.

## [v1.4.2] - 2026-12-13

### Connexion au Riot Client & confiance 2FA

- **Réutilisation fiable de la session Riot active** : RiftSwitch sonde désormais le Riot Client déjà ouvert avant de lancer un nouveau processus, attend effectivement le démarrage de League of Legends ou VALORANT et met à jour l’historique **Dernier utilisé**.
- **Changement de compte sans conflit d’écriture** : seuls les processus du jeu sont fermés avant la déconnexion via l’API locale du Riot Client (`DELETE /rso-auth/v1/session`), avec attente de confirmation et délai de sauvegarde sur disque afin de ne jamais corrompre ni supprimer `RiotGamesPrivateSettings.yaml` (préservation de l’option « Se souvenir de cette appli pendant 30 jours »).
- **Détection de session renforcée** : validation du PID actif dans le `lockfile`, prise en charge du point d’accès de secours `/rso-auth/v1/authorization/userinfo` et des jetons JWT, repli automatique sur la saisie des identifiants si une session mise en cache expire pendant le lancement, et journalisation de diagnostic complète.

## [v1.4.1] - 2026-12-13

### Connexion au Riot Client

- RiftSwitch conserve les paramètres de connexion de Riot et réutilise la session ouverte lorsque l’identifiant correspond au compte choisi. Riot reste responsable des demandes de vérification par e-mail.
- Une vérification en attente ou un clic sur **Jouer** encore nécessaire ne suffit plus à marquer un compte comme utilisé. Les messages distinguent désormais ces étapes d’un refus des identifiants.

### Comptes et rangs

- **En ligne** indique que le client League a signalé un Riot ID correspondant à un seul compte League enregistré. **Dernier utilisé** indique le compte le plus récent dans l’historique.
- **Pour activer le suivi en direct**, renseignez votre Riot ID (`Pseudo#TAG`) dans la fiche League. RiftSwitch ne remplit plus automatiquement un Riot ID vide et ignore les doublons pour éviter d’attribuer les rangs au mauvais compte.
- Une requête de rang League qui échoue ne classe plus le joueur comme « Non classé ». Le dernier rang connu reste visible si l’actualisation échoue.

### Interface

- La liste des comptes est plus compacte. La fenêtre principale et le sélecteur rapide utilisent les mêmes critères de recherche, y compris les abréviations **LoL** et **VALO**.
- Survolez le taux de victoire pour consulter les victoires et défaites, ou la date de mise à jour pour connaître la source du rang.

## [v1.4.0] - 2026-12-10

- Ajout de VALORANT au gestionnaire de comptes, à la recherche et au changement de compte depuis la fenêtre principale et la barre système. La connexion ouvre la page de VALORANT dans Riot Client.
- Demande de confirmation avant de fermer VALORANT lors d’un changement de compte. Les comptes existants restent associés à League of Legends.
- Synchronisation du rang compétitif, du niveau et de la carte joueur de VALORANT directement via la page publique OP.GG (sans clé API), avec lien direct vers le profil OP.GG. Les profils privés sur OP.GG affichent un message invitant à les rendre publics via Riot Sign On.
- Interface WPF repensée pour les deux jeux, avec une palette neutre, des commandes plus simples et une présentation cohérente des comptes.

## [v1.3.1] - 2026-12-08

### Sécurité & Fiabilité
- **Protection anti-vol de focus (`SendInput`)** : vérification synchrone de la fenêtre active juste avant chaque saisie d'identifiant et de mot de passe, avec interruption immédiate (`FocusLost`) si une autre application prend le focus.
- **Sauvegarde automatique & restauration sur corruption** : création automatique de `accounts.json.bak`, archivage sécurisé en cas de JSON endommagé, restauration transparente et journalisation globale des erreurs critiques (`crash.log`).
- **Validation TLS locale & verrou de mise à jour** : vérification du certificat Riot (`rclient` / `riotgames`) sur les appels loopback LCU/Riot Client et verrou de concurrence sur le téléchargement des mises à jour.

### Performances & Allègement (-62,5 %)
- **Exécutable autonome réduit de 165 Mo à 62 Mo** : suppression complète de la dépendance `Windows Forms` / `System.Drawing` au profit d'un service barre système Win32 (`Shell_NotifyIconW`) + menu contextuel WPF natif, et activation de la compression single-file.
- **Zéro écriture disque inutile en session League** : détection de delta sur le polling LCU (15s), réutilisation d'un `HttpClient` unique, mise en cache mémoire des icônes décodées et des pinceaux de rang, sauvegarde groupée lors du rafraîchissement global et virtualisation UI (`VirtualizingStackPanel`) des listes de comptes.

### Intégration Windows & Améliorations UI/UX
- **Support multi-écrans & haut DPI (`PerMonitorV2`)** : ajout d'un `app.manifest` PerMonitorV2, positionnement du Quick-Switch Popover sur le moniteur actif du curseur, fenêtres *Paramètres* et *Éditeur* scrollables à pied-de-page fixe sur petits écrans / 150 % DPI, reprise automatique de l'icône tray si `explorer.exe` redémarre et auto-réparation du chemin de démarrage Windows (`HKCU\Run`) si l'exécutable portable est déplacé.
- **Quick-Switch disponible dans le lobby LoL & finitions visuelles** : ouverture autorisée tant qu'aucune partie (`League of Legends.exe`) n'est en cours, bouton `Reconnecter` distinct sur le compte `EN LIGNE` (sans doublon de badge `ACTIF`), sélecteur de dossier natif Windows 11, indicateurs de focus clavier dorés et séparation `%APPDATA%` (comptes/config) / `%LOCALAPPDATA%` (cache/updates/logs).

### Corrections
- Correction de la détection des pages anti-bot Cloudflare (`_cf_chl_opt` / `cf-turnstile`) sur le parseur public OP.GG et extension de la suite à 60 tests automatisés.

## [v1.3.0] - 2026-12-08

### Nouveautés
- **Mise à jour automatique intégrée** : RiftSwitch vérifie automatiquement les nouvelles versions sur GitHub Releases au démarrage, télécharge silencieusement la mise à jour en arrière-plan avec **vérification d'intégrité SHA-256**, et l'applique automatiquement au prochain lancement (ou immédiatement en 1 clic via le bandeau doré et le bouton *Vérifier les mises à jour* dans Paramètres).
- **Notes de version complètes dans GitHub Releases** : le workflow de release extrait automatiquement les notes détaillées de `CHANGELOG.md` (avec fallback sur les commits Git) directement dans la page GitHub Release.

## [v1.2.0] - 2026-12-08

### Nouveautés
- **System Tray Quick-Switch Popover** : un clic gauche sur l'icône de la barre système ouvre désormais un panneau compact en bas à droite avec le compte actif mis en avant, le filtrage instantané, la copie du Riot ID et le changement de compte en 1 clic.
- **Protection automatique en jeu / client** : le popover ne s'ouvre que lorsque League of Legends n'est pas lancé (`LeagueClient` / `LeagueClientUx` / `League of Legends`) et se ferme automatiquement dès que LoL démarre.

### Améliorations UI
- **Fenêtre principale (Hextech Dark)** : logo encadré avec halo doré en en-tête, cartes espacées avec mise en valeur émeraude sur le compte `LIVE`, alignement tabulaire des rangs/LP/winrate et barres de winrate élargies.
- **Paramètres restructurés** : options regroupées en 4 cartes thématiques (`GÉNÉRAL`, `CHEMINS DU JEU`, `SYNCHRONISATION & API`, `MAINTENANCE`) avec chemins en police monospace et badges `Trouvé` / `Introuvable`.

### Corrections
- Détection du nouveau processus Riot Client Electron (`Riot Client`) et réveil de l'arbre UI Automation Chromium pour une saisie fiable des identifiants.

## [v1.1.0] - 2026-12-07

### Nouveautés
- Tri intelligent des comptes : **Ordre personnalisé**, **Rang (plus élevé)**, **Récemment utilisé** et **Alias (A–Z)**.
- Suivi en direct du client League via le lockfile local (`LCU`) avec badge `LIVE` et synchronisation automatique du Riot ID, du niveau, de l'icône et du rang.
- Support complet bilingue **Français / Anglais** (détection Windows ou sélection manuelle dans Paramètres).
- Nouveaux raccourcis clavier (`Ctrl+F`, `Ctrl+N`, `Ctrl+,`, `F5`, `Échap`), copie rapide du Riot ID, lien `OP.GG`, barre système et flag CLI `--data-dir <chemin>`.

### Améliorations UI
- Refonte complète de l'interface sous le thème sombre **Hextech Dark**, icônes vectorielles, boîtes de dialogue sombres et suite de captures visuelles WPF.

## [v1.0.0] - 2026-12-07

### Nouveautés
- Première version publique de **RiftSwitch** : gestionnaire local et sélecteur de comptes League of Legends en 1 clic pour Windows.
- Chiffrement local des mots de passe et de la clé API Riot via **Windows DPAPI** (`CurrentUser`).
- Automatisation du changement de compte (fermeture propre de session, saisie Unicode indépendante du clavier AZERTY/QWERTY) avec pause immédiate si **2FA / CAPTCHA** détecté et avertissement si une partie est en cours.
- Synchronisation hybride des rangs via **OP.GG**, **LCU** local et **API Riot** optionnelle.

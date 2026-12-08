# Changelog

Toutes les modifications notables de **RiftSwitch** sont documentées dans ce fichier.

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

// Both links use GitHub's latest redirect even when its public API is unavailable.
const version = document.querySelector(".release span");
const fallback = version.textContent;
let lastCheck = 0;
async function updateVersion() {
  if (document.hidden || Date.now() - lastCheck < 300000) return;
  lastCheck = Date.now();
  try {
    const response = await fetch("https://api.github.com/repos/VictorCESIVA/RiftSwitch/releases/latest", {
      credentials: "omit", referrerPolicy: "no-referrer", cache: "no-cache"
    });
    if (!response.ok) throw new Error();
    const { tag_name, draft, prerelease } = await response.json();
    version.textContent = !draft && !prerelease && /^v?\d+(?:\.\d+){1,3}$/.test(tag_name)
      ? tag_name : fallback;
  } catch {
    version.textContent = fallback;
  }
}
updateVersion();
document.addEventListener("visibilitychange", updateVersion);

const TRANSLATIONS = {
  fr: {
    pageTitle: "RiftSwitch — Gestionnaire de comptes Riot pour Windows",
    pageDescription: "Changez de compte League of Legends ou VALORANT en un instant sur Windows : raccourci Spotlight Ctrl+Alt+R, comptes multi-jeux, mode Streamer, import par lot et sauvegarde chiffrée.",
    menuToggle: "Menu",
    navLabel: "Navigation principale",
    navFeatures: "Fonctionnalités",
    navInterface: "Interface",
    navInstall: "Installation",
    navFaq: "FAQ",
    langGroupLabel: "Langue",
    heroTitle: "Changez de<br>compte Riot",
    heroSubtitle: "Choisissez votre compte, consultez ses rangs et lancez <strong>League of Legends</strong> ou <strong>VALORANT</strong> depuis la barre des tâches ou avec <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>R</kbd>.",
    heroDownload: "Télécharger pour Windows",
    releaseTitle: "Notes de la dernière version",
    heroMeta: "Windows 10 et 11 x64 <span>·</span> Gratuit, local et open source",
    demoLabel: "Démonstration du changement de compte, avec des profils fictifs",
    demoTitle: "Changement rapide",
    demoSearchAria: "Chercher parmi les comptes fictifs",
    demoSearchPlaceholder: "Nom, jeu ou région",
    demoSearchOpen: "Rechercher un compte",
    demoSearchClose: "Fermer la recherche",
    demoEmpty: "Aucun compte trouvé",
    demoHintInitial: "Exemple avec trois comptes fictifs",
    demoHintInteractive: "Démo interactive · Choisissez un compte",
    demoHintSelected: "Démo · Dernier compte utilisé — ",
    featuresTitle: "Nouveautés v1.5",
    featuresSub: "Pensé pour changer de compte en trois actions, sans sacrifier la sobriété ni la sécurité locale.",
    feat1Title: "Quick-Switch Spotlight",
    feat1Desc: "Ouvrez le sélecteur centré depuis n’importe où sous Windows. Naviguez avec <kbd>↑</kbd><kbd>↓</kbd>, lancez avec <kbd>Entrée</kbd> (ou <kbd>Shift</kbd>+<kbd>Entrée</kbd> pour le 2e jeu) et fermez avec <kbd>Échap</kbd>.",
    feat2Title: "Comptes multi-jeux & rangs",
    feat2Desc: "Un seul identifiant Riot pour League of Legends et VALORANT, avec jeu par défaut, double bouton de lancement, suivi « En ligne » sur les deux jeux et delta LP / RR.",
    feat3Title: "Favoris, tags & raccourcis",
    feat3Desc: "Épinglez vos favoris en tête, filtrez par jeu ou par tags, réorganisez par glisser-déposer et créez des raccourcis bureau directs via <code>--launch</code>.",
    feat4Title: "Mode Streamer",
    feat4Desc: "Masquez instantanément les Riot IDs, notes et identifiants lors d’un partage d’écran ou d’un stream, tout en gardant vos alias et rangs visibles.",
    feat5Title: "Synchro des réglages LoL",
    feat5Desc: "Capture automatiquement <code>PersistedSettings.json</code> depuis votre compte Main LoL modifiable et le verrouille en lecture seule sur vos autres comptes.",
    feat6Title: "Import par lot & sauvegarde chiffrée",
    feat6Desc: "Importez des listes <code>user:pass</code> avec aperçu des doublons, transférez vos comptes entre PC en archive <code>.riftswitch</code> et copiez un diagnostic anonymisé.",
    interfaceTitle: "L’interface",
    choicesLabel: "Choisir une capture d’écran",
    tab1Title: "Comptes et rangs",
    tab1Desc: "Filtrez par jeu, tag ou recherche, épinglez vos favoris et lancez LoL ou VALORANT. <kbd>F5</kbd> actualise les rangs et deltas.",
    tab2Title: "Spotlight & barre des tâches",
    tab2Desc: "Appuyez sur <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>R</kbd> ou cliquez dans la barre des tâches pour changer de compte au clavier en un clin d’œil.",
    tab3Title: "Ajout & session active",
    tab3Desc: "Ouvrez la fiche avec <kbd>Ctrl</kbd>+<kbd>N</kbd>, pré-remplissez depuis le client ouvert et activez un ou deux jeux sur la même fiche.",
    tab4Title: "Import par lot",
    tab4Desc: "Collez une liste <code>user:pass</code> ou chargez un fichier <code>.txt</code> : aperçu instantané des doublons et chiffrement DPAPI immédiat.",
    previewExpandPrefix: "Agrandir — ",
    installTitle: "Installation",
    installSub: "Un exécutable portable pour Windows 10 et 11 x64, en français et en anglais.",
    installStep1: "<a href=\"https://github.com/VictorCESIVA/RiftSwitch/releases/latest/download/RiftSwitch-win-x64.exe\">Téléchargez RiftSwitch</a> et ouvrez <code>RiftSwitch-win-x64.exe</code>. Si une ancienne version tourne, quittez-la d’abord depuis la barre des tâches.",
    installStep2: "Cliquez sur <strong>Ajouter</strong> (ou utilisez l’<strong>Import par lot</strong> / la sauvegarde <code>.riftswitch</code>), choisissez LoL, VALORANT ou les deux, et renseignez votre Riot ID <code>Pseudo#TAG</code> pour les rangs.",
    installStep3: "Cliquez sur <strong>Lancer</strong>, créez des raccourcis bureau ou utilisez <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>R</kbd> depuis n’importe où. RiftSwitch réutilise la session Riot active ou saisit vos identifiants automatiquement.",
    faqTitle: "Questions fréquentes",
    faq1Q: "Où sont enregistrés mes identifiants et comment changer de PC ?",
    faq1A: "Vos comptes restent localement dans <code>%APPDATA%\\RiftSwitch</code> et Windows chiffre les mots de passe et clés API via DPAPI pour votre session Windows. Pour transférer votre configuration sur un autre PC, exportez une archive chiffrée <code>.riftswitch</code> (AES-256-GCM + mot de passe maître) depuis <strong>Paramètres</strong>.",
    faq2Q: "Comment fonctionne la synchro des réglages LoL (PersistedSettings.json) ?",
    faq2A: "Désignez un compte comme <strong>Main LoL</strong> (via le menu <code>⋯</code>) et activez l’option dans <strong>Paramètres</strong>. Ce compte reste modifiable pour capturer automatiquement vos touches et réglages, tandis que les autres comptes reçoivent une copie verrouillée en lecture seule afin d’empêcher le cloud Riot de les écraser.",
    faq3Q: "Riot peut-il encore demander un code 2FA ?",
    faq3A: "Oui. RiftSwitch réutilise la session ouverte si elle correspond au compte choisi et préserve le fichier de confiance Riot lors de la déconnexion. Si Riot demande tout de même une vérification, vous la terminez dans le Riot Client.",
    faq4Q: "D’où viennent les rangs et les deltas LP / RR ?",
    faq4A: "Pour League, RiftSwitch lit le client local lorsque votre Riot ID correspond à un seul compte, ou interroge l’API Riot (si configurée) puis OP.GG. Pour VALORANT, les rangs utilisent OP.GG (profil public requis). Les deltas affichent la variation depuis la dernière synchronisation réussie avec <kbd>F5</kbd>.",
    faq5Q: "Puis-je changer de compte en partie ou en plein stream ?",
    faq5A: "Le sélecteur rapide est bloqué pendant une partie active, et la fenêtre principale demande confirmation avant de fermer un jeu. En partage d’écran, activez le <strong>Mode Streamer</strong> (<kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>H</kbd>) pour masquer Riot IDs, notes et logins.",
    faq6Q: "Comment fonctionnent les mises à jour et le diagnostic ?",
    faq6A: "RiftSwitch vérifie automatiquement les nouvelles versions sur GitHub Releases avec contrôle SHA-256. Le bouton de téléchargement de cette page pointe toujours vers la <a href=\"https://github.com/VictorCESIVA/RiftSwitch/releases/latest\">dernière version stable</a>. En cas de souci, vous pouvez exporter un rapport de diagnostic nettoyé de toute donnée sensible depuis <strong>Paramètres</strong>.",
    footerNote: "Projet indépendant, sans affiliation avec Riot Games.",
    footerIssue: "Signaler un problème",
    footerLicense: "Licence MIT",
    dialogLabel: "Capture de RiftSwitch",
    dialogOpenFull: "Ouvrir en taille réelle",
    dialogClose: "Fermer",
    images: {
      comptes: { src: "assets/comptes.png", alt: "Liste des comptes RiftSwitch avec favoris, multi-jeux, tags, deltas LP/RR et bouton Lancer" },
      raccourci: { src: "assets/raccourci.png", alt: "Sélecteur rapide Spotlight centré avec filtres par jeu et navigation clavier" },
      ajout: { src: "assets/ajout.png", alt: "Formulaire d’ajout de compte avec sélection multi-jeux, tags, favori et Main LoL" },
      import: { src: "assets/import.png", alt: "Fenêtre d’import par lot username:motdepasse avec aperçu des doublons et lignes valides" }
    }
  },
  en: {
    pageTitle: "RiftSwitch — Riot Account Manager for Windows",
    pageDescription: "Switch League of Legends or VALORANT accounts in seconds on Windows: Ctrl+Alt+R Spotlight launcher, multi-game accounts, Streamer Mode, bulk import, and encrypted backups.",
    menuToggle: "Menu",
    navLabel: "Main navigation",
    navFeatures: "Features",
    navInterface: "Interface",
    navInstall: "Install",
    navFaq: "FAQ",
    langGroupLabel: "Language",
    heroTitle: "Switch Riot<br>accounts fast",
    heroSubtitle: "Pick an account, check live ranks, and launch <strong>League of Legends</strong> or <strong>VALORANT</strong> from the system tray or with <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>R</kbd>.",
    heroDownload: "Download for Windows",
    releaseTitle: "Latest release notes",
    heroMeta: "Windows 10 &amp; 11 x64 <span>·</span> Free, local &amp; open source",
    demoLabel: "Interactive account switcher demo with sample profiles",
    demoTitle: "Quick Switch",
    demoSearchAria: "Filter sample accounts",
    demoSearchPlaceholder: "Name, game or region",
    demoSearchOpen: "Filter accounts",
    demoSearchClose: "Close search",
    demoEmpty: "No matching accounts",
    demoHintInitial: "Sample with three demo accounts",
    demoHintInteractive: "Interactive demo · Select an account",
    demoHintSelected: "Demo · Last selected — ",
    featuresTitle: "What’s new in v1.5",
    featuresSub: "Built to switch accounts in three keystrokes while keeping the interface minimal and strictly local.",
    feat1Title: "Spotlight Quick-Switch",
    feat1Desc: "Open the centered switcher from anywhere on Windows. Navigate with <kbd>↑</kbd><kbd>↓</kbd>, launch with <kbd>Enter</kbd> (or <kbd>Shift</kbd>+<kbd>Enter</kbd> for the 2nd game), and dismiss with <kbd>Esc</kbd>.",
    feat2Title: "Multi-game accounts & ranks",
    feat2Desc: "One Riot login for both League of Legends and VALORANT with a default game, split launch buttons, live status for both games, and LP / RR deltas.",
    feat3Title: "Favorites, tags & shortcuts",
    feat3Desc: "Pin favorites at the top, filter by game or custom tags, reorder via drag & drop, and create Windows desktop shortcuts using <code>--launch</code>.",
    feat4Title: "Streamer Mode",
    feat4Desc: "Instantly mask Riot IDs, notes, and login usernames while sharing your screen or streaming, keeping aliases and ranks clearly visible.",
    feat5Title: "Main LoL settings sync",
    feat5Desc: "Automatically captures <code>PersistedSettings.json</code> from your writable Main League account and locks it read-only on other accounts to prevent Riot cloud overwrites.",
    feat6Title: "Bulk import & encrypted backup",
    feat6Desc: "Import <code>user:pass</code> batches with live duplicate detection, move accounts between PCs with AES-256-GCM <code>.riftswitch</code> archives, and export anonymized diagnostics.",
    interfaceTitle: "The interface",
    choicesLabel: "Choose a screenshot",
    tab1Title: "Accounts & ranks",
    tab1Desc: "Filter by game, tag, or search, pin favorites, and launch LoL or VALORANT. Press <kbd>F5</kbd> to refresh ranks and LP/RR deltas.",
    tab2Title: "Spotlight & system tray",
    tab2Desc: "Press <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>R</kbd> anywhere or click the tray icon to switch accounts at the speed of thought.",
    tab3Title: "Add & active session",
    tab3Desc: "Open the editor with <kbd>Ctrl</kbd>+<kbd>N</kbd>, pre-fill from a running Riot/League session, and enable one or both games on one card.",
    tab4Title: "Bulk import",
    tab4Desc: "Paste a <code>user:pass</code> list or load a <code>.txt</code> file: live duplicate preview and immediate Windows DPAPI encryption.",
    previewExpandPrefix: "Expand — ",
    installTitle: "Installation",
    installSub: "A single portable executable for Windows 10 and 11 x64, in English and French.",
    installStep1: "<a href=\"https://github.com/VictorCESIVA/RiftSwitch/releases/latest/download/RiftSwitch-win-x64.exe\">Download RiftSwitch</a> and run <code>RiftSwitch-win-x64.exe</code>. If an older version is running, quit it from the tray first.",
    installStep2: "Click <strong>Add Account</strong> (or use <strong>Bulk Import</strong> / a <code>.riftswitch</code> backup), choose LoL, VALORANT, or both, and optionally enter your <code>Name#TAG</code> for ranks.",
    installStep3: "Click <strong>Launch</strong>, create desktop shortcuts, or press <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>R</kbd> anywhere. RiftSwitch reuses matching Riot sessions or types your credentials cleanly.",
    faqTitle: "Frequently asked questions",
    faq1Q: "Where are my credentials stored and how do I move to another PC?",
    faq1A: "Accounts stay locally in <code>%APPDATA%\\RiftSwitch</code>, and Windows DPAPI encrypts all passwords and API keys for your Windows user. To migrate to another PC, export an AES-256-GCM <code>.riftswitch</code> archive protected by a master password in <strong>Settings</strong>.",
    faq2Q: "How does Main LoL settings sync (PersistedSettings.json) work?",
    faq2A: "Designate a League account as <strong>Main LoL</strong> (via the <code>⋯</code> menu) and enable the option in <strong>Settings</strong>. That account stays writable so your keybinds and HUD settings are captured automatically, while other accounts receive a read-only copy so Riot’s cloud doesn’t overwrite them.",
    faq3Q: "Can Riot still ask for a 2FA code?",
    faq3A: "Yes. RiftSwitch reuses the signed-in session when it matches the selected account and preserves Riot’s trusted session file on sign-out. When Riot still requests verification, you complete it in Riot Client.",
    faq4Q: "Where do ranks and LP / RR deltas come from?",
    faq4A: "For League, RiftSwitch reads the local client when your Riot ID uniquely matches an account, or queries the Riot API (if configured) and OP.GG. For VALORANT, ranks use public OP.GG profiles. Deltas track changes since your last successful sync with <kbd>F5</kbd>.",
    faq5Q: "Can I switch accounts mid-game or while streaming?",
    faq5A: "Quick Switch is blocked during an active match, and the main window asks before closing a running game. While screen-sharing or streaming, toggle <strong>Streamer Mode</strong> (<kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>H</kbd>) to hide Riot IDs, notes, and usernames.",
    faq6Q: "How do updates and diagnostics work?",
    faq6A: "RiftSwitch checks GitHub Releases automatically and verifies SHA-256 hashes before installing. The download button on this page always links to the <a href=\"https://github.com/VictorCESIVA/RiftSwitch/releases/latest\">latest stable release</a>. For troubleshooting, export an anonymized diagnostic report from <strong>Settings</strong>.",
    footerNote: "Independent project, not affiliated with Riot Games.",
    footerIssue: "Report an issue",
    footerLicense: "MIT License",
    dialogLabel: "RiftSwitch screenshot",
    dialogOpenFull: "Open full size",
    dialogClose: "Close",
    images: {
      comptes: { src: "assets/comptes-en.png", alt: "RiftSwitch account list with favorites, multi-game, tags, LP/RR deltas, and Launch button" },
      raccourci: { src: "assets/raccourci-en.png", alt: "Centered Spotlight Quick Switch with game filter pills and keyboard navigation" },
      ajout: { src: "assets/ajout-en.png", alt: "Add Account dialog with game checkboxes, tags, favorite, and Main LoL options" },
      import: { src: "assets/import-en.png", alt: "Bulk Account Import dialog for username:password lists with live duplicate preview" }
    }
  }
};

function resolveInitialLanguage() {
  const params = new URLSearchParams(window.location.search);
  const queryLang = params.get("lang")?.toLowerCase();
  if (queryLang === "fr" || queryLang === "en") return queryLang;

  try {
    const saved = localStorage.getItem("riftswitch-lang");
    if (saved === "fr" || saved === "en") return saved;
  } catch {
    // Ignore storage access errors.
  }

  const navLang = (navigator.language || "fr").toLowerCase();
  return navLang.startsWith("fr") ? "fr" : "en";
}

let currentLang = resolveInitialLanguage();
let selectedDemoAlias = null;

const menu = document.querySelector(".menu-toggle");
menu.hidden = false;
menu.addEventListener("click", () => menu.setAttribute("aria-expanded", menu.getAttribute("aria-expanded") !== "true"));
document.querySelector("nav").addEventListener("click", () => menu.setAttribute("aria-expanded", "false"));
document.addEventListener("keydown", event => {
  if (event.key === "Escape" && menu.getAttribute("aria-expanded") === "true") {
    menu.setAttribute("aria-expanded", "false");
    menu.focus();
  }
});

// All demo data stays in the page. A selection only changes the preview.
const search = document.querySelector(".search");
const field = document.getElementById("recherche");
const profiles = [...document.querySelectorAll(".profile")];
const hint = document.querySelector(".hint span");
const empty = document.querySelector(".empty");
search.hidden = false;

function filterProfiles() {
  const terms = field.value.trim().toLowerCase().split(/\s+/);
  for (const profile of profiles) {
    const text = (profile.textContent + " " + profile.dataset.search).toLowerCase();
    profile.hidden = !terms.every(term => text.includes(term));
  }
  empty.hidden = profiles.some(profile => !profile.hidden);
}

function showSearch(open) {
  const dict = TRANSLATIONS[currentLang];
  search.setAttribute("aria-expanded", open);
  search.setAttribute("aria-label", open ? dict.demoSearchClose : dict.demoSearchOpen);
  document.querySelector(".window-title").hidden = open;
  field.hidden = !open;
  field.value = "";
  filterProfiles();
  if (open) field.focus();
}

search.addEventListener("click", () => showSearch(field.hidden));
field.addEventListener("input", filterProfiles);
field.addEventListener("keydown", event => {
  if (event.key === "Escape") {
    showSearch(false);
    search.focus();
  }
  if (event.key === "Enter") profiles.find(profile => !profile.hidden)?.click();
});

for (const profile of profiles) {
  profile.disabled = false;
  profile.addEventListener("click", () => {
    if (profile.getAttribute("aria-pressed") !== "true") {
      const current = document.querySelector(".duo img:first-child");
      document.querySelector(".duo img:last-child").src = current.src;
      current.src = profile.querySelector("img").src;
    }
    for (const item of profiles) item.setAttribute("aria-pressed", item === profile);
    selectedDemoAlias = profile.querySelector("strong").textContent.replace("★", "").trim();
    hint.textContent = TRANSLATIONS[currentLang].demoHintSelected + selectedDemoAlias;
    if (!field.hidden) {
      showSearch(false);
      profile.focus({ preventScroll: true });
    }
  });
}

const choices = document.querySelectorAll("[data-image]");
const preview = document.querySelector(".preview");
const dialog = document.querySelector("dialog");
let activeCaptureChoice = choices[0];

function selectCapture(choice) {
  activeCaptureChoice = choice;
  const dict = TRANSLATIONS[currentLang];
  const activeImg = document.getElementById(choice.dataset.image);
  for (const link of choices) {
    link.removeAttribute("aria-current");
    document.getElementById(link.dataset.image).hidden = link !== choice;
  }
  choice.setAttribute("aria-current", "true");
  preview.href = activeImg.getAttribute("src");
  preview.setAttribute("aria-label", dict.previewExpandPrefix + choice.querySelector("strong").textContent.trim());
  document.querySelector(".caption").textContent = choice.querySelector("span").textContent;
}

function onPlainClick(link, action) {
  link.addEventListener("click", event => {
    if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    action();
  });
}

for (const choice of choices) onPlainClick(choice, () => selectCapture(choice));
if (dialog.showModal) {
  onPlainClick(preview, () => {
    const image = dialog.querySelector("img");
    dialog.querySelector("a").href = preview.href;
    image.src = preview.href;
    image.alt = preview.querySelector("img:not([hidden])").alt;
    dialog.showModal();
  });
  dialog.addEventListener("click", event => {
    if (event.target === dialog) dialog.close();
  });
}

function applyLanguage(lang, persist = false) {
  currentLang = lang === "en" ? "en" : "fr";
  const dict = TRANSLATIONS[currentLang];

  document.documentElement.lang = currentLang;
  document.title = dict.pageTitle;
  const metaDesc = document.querySelector('meta[name="description"]');
  if (metaDesc) metaDesc.setAttribute("content", dict.pageDescription);

  for (const el of document.querySelectorAll("[data-i18n]")) {
    const key = el.getAttribute("data-i18n");
    if (dict[key] !== undefined) el.textContent = dict[key];
  }
  for (const el of document.querySelectorAll("[data-i18n-html]")) {
    const key = el.getAttribute("data-i18n-html");
    if (dict[key] !== undefined) el.innerHTML = dict[key];
  }
  for (const el of document.querySelectorAll("[data-i18n-aria]")) {
    const key = el.getAttribute("data-i18n-aria");
    if (dict[key] !== undefined) el.setAttribute("aria-label", dict[key]);
  }
  for (const el of document.querySelectorAll("[data-i18n-title]")) {
    const key = el.getAttribute("data-i18n-title");
    if (dict[key] !== undefined) el.setAttribute("title", dict[key]);
  }

  for (const btn of document.querySelectorAll(".lang-btn")) {
    btn.setAttribute("aria-pressed", String(btn.dataset.lang === currentLang));
  }

  field.setAttribute("aria-label", dict.demoSearchAria);
  field.setAttribute("placeholder", dict.demoSearchPlaceholder);
  search.setAttribute("aria-label", field.hidden ? dict.demoSearchOpen : dict.demoSearchClose);
  hint.textContent = selectedDemoAlias ? dict.demoHintSelected + selectedDemoAlias : dict.demoHintInteractive;

  for (const [id, info] of Object.entries(dict.images)) {
    const img = document.getElementById(id);
    if (img) {
      img.src = info.src;
      img.alt = info.alt;
    }
    const tabLink = document.querySelector(`[data-image="${id}"]`);
    if (tabLink) tabLink.href = info.src;
  }

  selectCapture(activeCaptureChoice);

  if (persist) {
    try {
      localStorage.setItem("riftswitch-lang", currentLang);
    } catch {
      // Ignore storage access errors.
    }
    try {
      const url = new URL(window.location.href);
      url.searchParams.set("lang", currentLang);
      history.replaceState(null, "", url.toString());
    } catch {
      // Ignore history API errors.
    }
  }
}

for (const btn of document.querySelectorAll(".lang-btn")) {
  btn.addEventListener("click", () => applyLanguage(btn.dataset.lang, true));
}

applyLanguage(currentLang, false);

// Both links use GitHub's latest redirect even when its public API is unavailable.
const version = document.querySelector(".release span");
let releaseTag;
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
    releaseTag = !draft && !prerelease && /^v?\d+(?:\.\d+){1,3}$/.test(tag_name)
      ? tag_name : null;
  } catch {
    releaseTag = null;
  }
  version.textContent = releaseTag || TRANSLATIONS[currentLang].releaseFallback;
}


const TRANSLATIONS = {
  fr: {
    pageTitle: "RiftSwitch — Gestionnaire de comptes Riot pour Windows",
    pageDescription: "Gérez vos comptes League of Legends et VALORANT depuis Windows. Comparez vos rangs et changez de compte au clavier avec RiftSwitch.",
    menuToggle: "Menu",
    navLabel: "Navigation principale",
    navInterface: "Interface",
    navInstall: "Installation",
    navFaq: "FAQ",
    heroTitle: "Changez de<br>compte Riot",
    heroSubtitle: "Retrouvez vos rangs et lancez <strong>League of Legends</strong> ou <strong>VALORANT</strong> depuis la barre des tâches. Un même compte peut servir aux deux jeux.",
    heroDownload: "Télécharger pour Windows",
    releaseTitle: "Notes de la dernière version",
    heroMeta: "Windows 10 et 11 x64 · Gratuit et open source",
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
    interfaceTitle: "L’interface",
    choicesLabel: "Choisir une capture d’écran",
    tab1Title: "Comptes et rangs",
    tab1Desc: "Épinglez vos favoris et filtrez par jeu ou par tag. Appuyez sur <kbd>F5</kbd> pour voir l’évolution de vos LP et RR.",
    tab2Title: "Changement rapide",
    tab2Desc: "Ouvrez le sélecteur avec <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>R</kbd>. Cherchez un compte, puis appuyez sur <kbd>Entrée</kbd> pour jouer.",
    tab3Title: "Ajout de compte",
    tab3Desc: "Importez la session ouverte ou saisissez vos identifiants. Cochez les deux jeux pour les lancer depuis la même fiche.",
    tab4Title: "Import par lot",
    tab4Desc: "Importez un fichier texte ou CSV. Vérifiez les doublons dans l’aperçu avant d’enregistrer les comptes.",
    previewExpandPrefix: "Agrandir — ",
    installTitle: "Installation",
    installSub: "RiftSwitch est portable. Vous pouvez l’ouvrir directement après le téléchargement.",
    installStep1: "<a href=\"https://github.com/VictorCESIVA/RiftSwitch/releases/latest/download/RiftSwitch-win-x64.exe\">Téléchargez RiftSwitch</a> et ouvrez <code>RiftSwitch-win-x64.exe</code>. Si une ancienne version est ouverte, quittez-la d’abord depuis la barre des tâches.",
    installStep2: "Cliquez sur <strong>Ajouter</strong>, choisissez vos jeux et saisissez vos identifiants Riot. Pour afficher vos rangs, renseignez aussi votre Riot ID <code>Pseudo#TAG</code>.",
    installStep3: "Choisissez un compte et cliquez sur <strong>Lancer</strong> ou sur le jeu souhaité. Si Riot demande une vérification, terminez-la dans le client.",
    faqTitle: "Questions fréquentes",
    faq1Q: "Où sont stockés mes comptes ?",
    faq1A: "Vos comptes sont enregistrés dans <code>%APPDATA%\\RiftSwitch</code>. Windows chiffre les mots de passe et les clés API pour votre session. Les noms, Riot ID, notes et rangs restent lisibles. Pour changer de PC, exportez une sauvegarde <code>.riftswitch</code> protégée par mot de passe depuis les <strong>Paramètres</strong>.",
    faq2Q: "Puis-je conserver mes réglages League d’un compte à l’autre ?",
    faq2A: "Oui. Dans le menu <strong>⋯</strong>, désignez votre compte principal League, puis activez la synchronisation dans les <strong>Paramètres</strong>. Modifiez vos touches et préférences sur le compte principal. RiftSwitch applique une copie en lecture seule aux autres comptes.",
    faq3Q: "Riot peut-il encore demander un code ?",
    faq3A: "Oui. RiftSwitch réutilise la session ouverte si elle correspond au compte choisi. Riot décide quand une nouvelle vérification est nécessaire.",
    faq4Q: "D’où viennent les rangs ?",
    faq4A: "Pour League, RiftSwitch peut lire le client local si le Riot ID correspond à un seul compte, ou interroger l’API Riot si vous avez ajouté une clé. Les recherches sur OP.GG transmettent votre Riot ID et, pour League, votre région. Le profil VALORANT doit être public.",
    faq5Q: "Comment masquer mes identifiants en stream ?",
    faq5A: "Appuyez sur <kbd>Ctrl</kbd> + <kbd>Shift</kbd> + <kbd>H</kbd> pour masquer les Riot ID, les identifiants et les notes. Les alias et les rangs restent visibles.",
    faq6Q: "Comment mettre RiftSwitch à jour ?",
    faq6A: "RiftSwitch vérifie les mises à jour sur GitHub et contrôle l’empreinte SHA-256 avant l’installation. Vous pouvez aussi télécharger la <a href=\"https://github.com/VictorCESIVA/RiftSwitch/releases/latest\">dernière version stable</a>.",
    footerNote: "Projet indépendant, sans affiliation avec Riot Games.",
    footerIssue: "Signaler un problème",
    footerLicense: "Licence MIT",
    dialogLabel: "Capture de RiftSwitch",
    dialogOpenFull: "Ouvrir en taille réelle",
    dialogClose: "Fermer",
    watch: "Voir la vidéo",
    videoTitle: "Découvrir RiftSwitch",
    videoFile: "Ouvrir la vidéo",
    releaseFallback: "Versions",
    faq7Q: "Puis-je changer de compte pendant une partie ?",
    faq7A: "Le sélecteur rapide est désactivé pendant une partie. La fenêtre principale demande confirmation avant de fermer un jeu en cours.",
    images: {
      comptes: { src: "assets/comptes.png", alt: "Liste des comptes RiftSwitch avec favoris, multi-jeux, tags, deltas LP/RR et bouton Lancer" },
      raccourci: { src: "assets/raccourci.png", alt: "Sélecteur rapide Spotlight centré avec filtres par jeu et navigation clavier" },
      ajout: { src: "assets/ajout.png", alt: "Formulaire d’ajout de compte avec sélection multi-jeux, tags, favori et Main LoL" },
      import: { src: "assets/import.png", alt: "Fenêtre d’import par lot username:motdepasse avec aperçu des doublons et lignes valides" }
    }
  },
  en: {
    pageTitle: "RiftSwitch — Riot Account Manager for Windows",
    pageDescription: "Manage your League of Legends and VALORANT accounts on Windows. Compare ranks and switch accounts from your keyboard with RiftSwitch.",
    menuToggle: "Menu",
    navLabel: "Main navigation",
    navInterface: "App preview",
    navInstall: "Get started",
    navFaq: "FAQ",
    heroTitle: "Switch Riot<br>accounts",
    heroSubtitle: "Check your ranks and launch <strong>League of Legends</strong> or <strong>VALORANT</strong> from the Windows system tray. Use one Riot account for both games.",
    heroDownload: "Download for Windows",
    releaseTitle: "Latest release notes",
    heroMeta: "Windows 10 and 11 x64 · Free and open source",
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
    interfaceTitle: "Inside RiftSwitch",
    choicesLabel: "Choose a screenshot",
    tab1Title: "Accounts and ranks",
    tab1Desc: "Pin your favorites and filter by game or tag. Press <kbd>F5</kbd> to see changes to your LP and RR.",
    tab2Title: "Quick switch",
    tab2Desc: "Press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>R</kbd> to open the switcher. Find your account and press <kbd>Enter</kbd> to play.",
    tab3Title: "Add an account",
    tab3Desc: "Import your active session or enter your login details. Select both games to launch either one from the same profile.",
    tab4Title: "Bulk import",
    tab4Desc: "Load a text or CSV file. Review duplicates in the preview before saving your accounts.",
    previewExpandPrefix: "Expand — ",
    installTitle: "Getting started",
    installSub: "RiftSwitch is portable. Open the downloaded file to get started.",
    installStep1: "<a href=\"https://github.com/VictorCESIVA/RiftSwitch/releases/latest/download/RiftSwitch-win-x64.exe\">Download RiftSwitch</a> and open <code>RiftSwitch-win-x64.exe</code>. If an older version is running, quit it from the system tray first.",
    installStep2: "Select <strong>Add Account</strong>, choose your games and enter your Riot login. Add your Riot ID <code>Name#TAG</code> to see your ranks.",
    installStep3: "Pick an account and click <strong>Launch</strong> or choose the game you want to play. Complete any verification in the Riot Client.",
    faqTitle: "Frequently asked questions",
    faq1Q: "Where are my accounts stored?",
    faq1A: "Your accounts are stored in <code>%APPDATA%\\RiftSwitch</code>. Windows encrypts passwords and API keys for your Windows user. Names, Riot IDs, notes and ranks remain readable. To move to another PC, export a password-protected <code>.riftswitch</code> backup from <strong>Settings</strong>.",
    faq2Q: "Can I keep my League settings across accounts?",
    faq2A: "Yes. Set your main League account in the <strong>⋯</strong> menu and enable sync in <strong>Settings</strong>. Change key bindings and preferences on your main account. RiftSwitch applies a read-only copy to the others.",
    faq3Q: "Can Riot still ask for a verification code?",
    faq3A: "Yes. RiftSwitch reuses the active session if it matches the account you selected. Riot decides when verification is required.",
    faq4Q: "Where do ranks come from?",
    faq4A: "For League, RiftSwitch can read the local client if the Riot ID matches exactly one account, or use the Riot API if you provide a key. OP.GG lookups send your Riot ID and, for League, your region. VALORANT profiles must be public.",
    faq5Q: "How do I hide my details on stream?",
    faq5A: "Press <kbd>Ctrl</kbd> + <kbd>Shift</kbd> + <kbd>H</kbd> to hide Riot IDs, usernames and notes. Your aliases and ranks stay visible.",
    faq6Q: "How do I update RiftSwitch?",
    faq6A: "RiftSwitch checks GitHub for updates and verifies the SHA-256 checksum before installation. You can also download the <a href=\"https://github.com/VictorCESIVA/RiftSwitch/releases/latest\">latest stable release</a>.",
    footerNote: "Independent project, not affiliated with Riot Games.",
    footerIssue: "Report an issue",
    footerLicense: "MIT License",
    dialogLabel: "RiftSwitch screenshot",
    dialogOpenFull: "Open full size",
    dialogClose: "Close",
    watch: "Watch video",
    videoTitle: "Meet RiftSwitch",
    videoFile: "Open video",
    releaseFallback: "Releases",
    faq7Q: "Can I switch accounts during a match?",
    faq7A: "Quick Switch is disabled during a match. The main window asks for confirmation before closing a running game.",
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
  if (document.querySelector('dialog[open]')) return;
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

document.querySelector(".demo").addEventListener("keydown", event => {
  if (event.key !== "ArrowDown" && event.key !== "ArrowUp") return;
  event.preventDefault();
  const matches = profiles.filter(p => !p.hidden);
  const index = matches.indexOf(document.activeElement);
  const next = event.key === "ArrowDown" ? index + 1 : (index < 0 ? -1 : index - 1);
  matches.at(next % matches.length)?.focus();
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
const dialog = document.getElementById("capture");
const film = document.getElementById("film");
const video = film.querySelector("video");
const watch = document.querySelector(".watch");
const language = document.querySelector(".language");
language.hidden = false;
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
  document.querySelector(".caption").replaceChildren(...Array.from(
    choice.querySelector("strong + span").childNodes, node => node.cloneNode(true)
  ));
}

function onPlainClick(link, action) {
  link.addEventListener("click", event => {
    if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    action();
  });
}

for (const choice of choices) onPlainClick(choice, () => selectCapture(choice));
if (film.showModal) {
  onPlainClick(watch, () => {
    film.querySelector("form a").href = watch.href;
    video.src = watch.href;
    film.showModal();
    video.play().catch(() => { /* Keep native controls available if playback is blocked. */ });
  });
  film.addEventListener("click", event => {
    if (event.target === film) film.close();
  });
  film.addEventListener("close", () => {
    video.pause();
    video.removeAttribute("src");
    video.load();
  });
}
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

  const alternate = currentLang === "fr" ? "en" : "fr";
  language.lang = alternate;
  language.querySelector("span").textContent = alternate === "en" ? "English" : "Français";
  watch.href = `assets/intro-${currentLang}.mp4?v=3`;
  version.textContent = releaseTag || dict.releaseFallback;
  document.querySelector('[property="og:title"]').content = dict.pageTitle;
  document.querySelector('[property="og:description"]').content = dict.pageDescription;
  document.querySelector('[property="og:image"]').content = new URL(dict.images.comptes.src, location.href).href;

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

language.addEventListener("click", () => applyLanguage(language.lang, true));
applyLanguage(currentLang);
updateVersion();
document.addEventListener("visibilitychange", updateVersion);

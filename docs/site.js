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
    const {tag_name, draft, prerelease} = await response.json();
    version.textContent = !draft && !prerelease && /^v?\d+(?:\.\d+){1,3}$/.test(tag_name)
      ? tag_name : fallback;
  } catch {
    version.textContent = fallback;
  }
}
updateVersion();
document.addEventListener("visibilitychange", updateVersion);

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
hint.textContent = "Démo interactive · Choisissez un compte";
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
  search.setAttribute("aria-expanded", open);
  search.setAttribute("aria-label", open ? "Fermer la recherche" : "Rechercher un compte");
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
    hint.textContent = "Démo · Dernier compte utilisé — " + profile.querySelector("strong").textContent;
    if (!field.hidden) {
      showSearch(false);
      profile.focus({preventScroll: true});
    }
  });
}

const choices = document.querySelectorAll("[data-image]");
const preview = document.querySelector(".preview");
const dialog = document.querySelector("dialog");
function selectCapture(choice) {
  for (const link of choices) {
    link.removeAttribute("aria-current");
    document.getElementById(link.dataset.image).hidden = link !== choice;
  }
  choice.setAttribute("aria-current", "true");
  preview.href = choice.href;
  preview.setAttribute("aria-label", "Agrandir — " + choice.querySelector("strong").textContent);
  document.querySelector(".caption").textContent = choice.querySelector("span").textContent;
}

function onPlainClick(link, action) {
  link.addEventListener("click", event => {
    if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    action();
  });
}

selectCapture(choices[0]);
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

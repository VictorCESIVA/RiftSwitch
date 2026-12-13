const choices = document.querySelectorAll("[data-image]");
const preview = document.querySelector(".preview");
const zoom = preview.querySelector(".zoom");
const caption = document.querySelector(".caption");

function selectPreview(choice) {
  for (const link of choices) {
    link.removeAttribute("aria-current");
    document.getElementById(link.dataset.image).hidden = link !== choice;
  }
  choice.setAttribute("aria-current", "true");
  zoom.href = choice.href;
  caption.textContent = choice.querySelector("strong + span").textContent;
}

selectPreview(choices[0]);
for (const choice of choices) {
  choice.addEventListener("click", event => {
    if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    selectPreview(choice);
    if (preview.getBoundingClientRect().top > innerHeight / 2) {
      document.getElementById("apercu").scrollIntoView();
    }
  });
}

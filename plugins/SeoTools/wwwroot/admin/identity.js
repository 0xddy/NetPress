import { action, base, button, field, help, imageUrlField, input, node, notice, number, query, row, select,
  showError, stack, statusHost, t } from "./shared.js";

const platforms = [
  ["facebook", "Facebook"], ["instagram", "Instagram"], ["linkedin", "LinkedIn"], ["myspace", "Myspace"],
  ["pinterest", "Pinterest"], ["soundcloud", "SoundCloud"], ["tumblr", "Tumblr"], ["x", "X"],
  ["wikipedia", "Wikipedia"], ["youtube", "YouTube"],
];

export function socialFields(initial) {
  const controls = platforms.map(([key, label]) => {
    const isX = key === "x";
    const control = input(key, initial?.[key] ?? "", { type: isX ? "text" : "url", maxLength: 2048, spellcheck: false });
    return { key, control, root: field(label, control, isX ? t("Enter an X username such as @netpress or an X profile URL.") : "") };
  });
  return {
    root: stack(help(t("Enter public profile URLs for the corresponding platforms. Clear a field to remove its link.")),
      node("div", { class: "seo-feature-grid" }, controls.map(({ root }) => root))),
    read: () => Object.fromEntries(controls.map(({ key, control }) => [key, control.value.trim()])),
    update: (social) => {
      for (const { key, control } of controls) control.value = social?.[key] ?? "";
    },
  };
}

function authorLink(app, id) {
  return id && app.ctx.user?.capabilities?.includes("users:edit")
    ? action(t("Edit author SEO"), `${base}/authors${query({ user: id })}`) : null;
}

export function linkedAuthorHelp(app, settings) {
  return settings.representation === "person" && settings.representativeUserId
    ? stack(help(t("The linked author’s public profiles are managed in their author settings.")),
      row(authorLink(app, settings.representativeUserId))) : null;
}

export function representationFields(app, draft, signal) {
  const mode = select("representation", draft.representation, [["organization", t("Organization")], ["person", t("Person")]]);
  const name = input("displayName", draft.displayName ?? "", { maxLength: 150, placeholder: app.data.site.name });
  const nameField = node("div", {}, field(t("Representative name"), name, t("Leave empty to use the website name.")));
  name.addEventListener("input", () => { draft.displayName = name.value; });
  const imageHelp = t("Enter an absolute HTTP(S) URL or a site-relative path starting with /.");
  const logo = imageUrlField("logo", draft.logo ?? "", t("Logo or portrait URL"), imageHelp);
  const organizationLogo = node("div", {}, logo.root);
  logo.control.addEventListener("input", () => { draft.logo = logo.control.value; });
  const portrait = imageUrlField("representativeImage", draft.representativeImage ?? "", t("Representative image URL"), imageHelp);
  portrait.control.addEventListener("input", () => { draft.representativeImage = portrait.control.value; });
  const picker = representativePicker(app, draft, signal, updateName);
  const person = node("div", {}, stack(picker.root, portrait.root));

  function updateName() {
    nameField.hidden = draft.representation === "person" && Boolean(draft.representativeUserId);
  }

  function updateMode() {
    const representsPerson = draft.representation === "person";
    person.hidden = !representsPerson;
    organizationLogo.hidden = representsPerson;
    updateName();
    if (representsPerson) picker.open();
    else picker.close();
  }

  mode.addEventListener("change", () => {
    draft.representation = mode.value;
    updateMode();
  });
  updateMode();
  return stack(field(t("This website represents"), mode, t("Choose the entity shown in the site’s structured data.")),
    person, nameField, organizationLogo);
}

function representativePicker(app, draft, signal, onChange) {
  const search = input("representativeUserId", "", { type: "search", maxLength: 150 });
  const selected = stack();
  const selectedStatus = statusHost();
  const status = statusHost();
  const results = node("div", { class: "seo-stack" });
  const root = stack(help(t("Link an author to use their display name and public profile in the site’s structured data.")),
    selected, selectedStatus, node("div", { class: "seo-filters" }, field(t("Search authors"), search), button(t("Search"), searchAuthors)),
    status, results);
  let choice;
  let lookup;
  let listing;

  function renderSelected() {
    const id = draft.representativeUserId;
    selected.replaceChildren(...(id ? [
      choice ? node("div", {}, node("strong", {}, choice.name), help(choice.slug)) : help(t("An author is linked.")),
      row(authorLink(app, id), button(t("Unlink author"), () => choose(null))),
    ] : [help(t("No author is linked. You can enter a representative name manually."))]));
  }

  function choose(author) {
    lookup?.abort();
    listing?.abort();
    choice = author;
    draft.representativeUserId = author?.id ?? null;
    renderSelected();
    onChange();
    selectedStatus.replaceChildren();
    status.replaceChildren();
    results.replaceChildren();
    search.focus();
  }

  async function loadSelected() {
    const id = draft.representativeUserId;
    if (!signal || !id || choice?.id === id) return;
    lookup?.abort();
    const request = new AbortController();
    lookup = request;
    const current = AbortSignal.any([signal, request.signal]);
    selectedStatus.replaceChildren();
    try {
      const author = await app.request(`/representatives/${id}`, { signal: current });
      if (current.aborted || draft.representativeUserId !== id) return;
      choice = author;
      renderSelected();
    } catch (error) {
      if (current.aborted) return;
      if (error.status === 404) {
        selected.firstChild.replaceWith(help(t("The linked author is unavailable. Unlink them or choose another author.")));
        return;
      }
      showError(selectedStatus, error, loadSelected);
    }
  }

  function searchAuthors() {
    void loadPage(search.value.trim(), 1);
  }

  async function loadPage(term, page) {
    if (!signal) return;
    listing?.abort();
    const request = new AbortController();
    listing = request;
    const current = AbortSignal.any([signal, request.signal]);
    status.replaceChildren(notice(t("Loading…")));
    results.replaceChildren();
    try {
      const directory = await app.request(`/representatives${query({ search: term, page })}`, { signal: current });
      if (current.aborted) return;
      const options = directory.items.map((author) => node("li", { class: "seo-list-item" },
        node("div", {}, node("strong", {}, author.name), help(author.slug)),
        button(t("Choose {0}", author.name), () => choose(author))));
      const paging = directory.totalPages > 1 && node("nav", { class: "seo-pagination", "aria-label": t("Author pages") },
        node("span", {}, t("Page {0} of {1}", number(directory.page), number(directory.totalPages))),
        row(directory.page > 1 && button(t("Previous page"), () => void loadPage(term, directory.page - 1)),
          directory.page < directory.totalPages && button(t("Next page"), () => void loadPage(term, directory.page + 1))));
      results.replaceChildren(stack(options.length ? node("ul", { class: "seo-list" }, options) : help(t("No authors found.")), paging));
      status.replaceChildren();
      results.tabIndex = -1;
      results.focus();
    } catch (error) {
      if (!current.aborted) showError(status, error, () => void loadPage(term, page));
    }
  }

  search.addEventListener("keydown", (event) => {
    if (event.key !== "Enter" || event.isComposing) return;
    event.preventDefault();
    searchAuthors();
  });

  renderSelected();
  return {
    root,
    open: () => void loadSelected(),
    close: () => {
      lookup?.abort();
      listing?.abort();
      selectedStatus.replaceChildren();
      status.replaceChildren();
      results.replaceChildren();
    },
  };
}

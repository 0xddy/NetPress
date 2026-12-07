import { action, base, bindForm, card, createApp, field, help, input, link, lines, node, notice, number, query,
  row, safeUrl, showError, stack, statusHost, submit, t, textarea, toggle } from "./shared.js";
import { socialFields } from "./identity.js";

const authorsPath = `${base}/authors`;
const preferencesPath = `${base}/preferences`;
const socialPath = `${base}/author-social`;

export default function mount(el, ctx) {
  const host = node("div", { class: "seo-admin" });
  const app = createApp(host, ctx);
  const body = node("div", { class: "seo-content seo-form-width" });
  const status = statusHost();
  const active = app.url.pathname.replace(/\/$/, "");
  const authors = active === authorsPath;
  const user = app.url.searchParams.get("user") ?? "";
  const author = /^[1-9]\d{0,18}$/.test(user) ? user : "";
  const search = (app.url.searchParams.get("search") ?? "").trim().slice(0, 150);
  const page = Math.min(1_000_000, Math.max(1, Number.parseInt(app.url.searchParams.get("page"), 10) || 1));
  const directoryUrl = authorsPath + query({ search, page: page > 1 ? page : null });
  if (authors) {
    if (author) host.append(row(action(t("Back to authors"), directoryUrl)));
    else if (app.can("manage")) host.append(row(action(t("Author archives"), `${base}/settings?section=author`)));
  } else {
    host.append(row(action(t("Back to your profile"), "/admin/account"), active === socialPath
      ? action(t("SEO analysis preferences"), preferencesPath) : action(t("Your social profiles"), socialPath)));
  }
  host.append(status, body);
  el.append(host);

  async function load() {
    status.replaceChildren(notice(t("Loading…")));
    try {
      const content = authors ? await (author ? authorPage(app, author) : directoryPage(app, search, page))
        : await (active === socialPath ? selfSocialPage(app) : preferencesPage(app));
      if (app.disposed) return;
      body.replaceChildren(content);
      status.replaceChildren();
    } catch (error) {
      if (!app.disposed) showError(status, error, load);
    }
  }

  void load();
  return () => app.dispose();
}

async function selfSocialPage(app) {
  const path = "/author-social";
  const initial = await app.request(path);
  const social = socialFields(initial.social);
  return saveForm(app, path, initial, () => ({ social: social.read() }), (saved) => social.update(saved.social),
    card(t("Public social profiles"), social.root));
}

async function preferencesPage(app) {
  const path = "/preferences";
  const availability = await app.request(path);
  const { preferences } = availability;
  const options = [
    ["disableSeo", t("Disable SEO analysis"), availability.seoAnalysis],
    ["disableReadability", t("Disable readability analysis"), availability.readability],
    ["disableInclusiveLanguage", t("Disable inclusive language analysis"), availability.inclusiveLanguage],
  ];
  const visible = options.filter(([, , enabled]) => enabled);
  if (!visible.length) return card(t("Editor analysis"), help(t("All analysis is disabled for this site.")));
  const controls = visible.map(([name, label]) => toggle(name, label, preferences[name]));
  const read = (data) => Object.fromEntries(options.map(([name, , enabled]) =>
    [name, enabled ? data.has(name) : preferences[name]]));
  return saveForm(app, path, preferences, read, (settings) => {
    controls.forEach((control, position) => {
      control.querySelector("input").checked = settings[visible[position][0]];
    });
  }, card(t("Editor analysis"), stack(
    help(t("These preferences follow your account across devices and affect the editor and pre-publish checks. Analysis disabled for the site stays off.")),
    controls,
  )));
}

async function directoryPage(app, search, page) {
  const results = await app.request(`/authors${query({ search, page })}`);
  const directoryUrl = (page, user) => authorsPath + query({ user, search, page: page > 1 ? page : null });
  const searchForm = node("form", { class: "seo-filters", action: authorsPath, method: "get", role: "search" },
    field(t("Search authors"), input("search", search, { type: "search", maxLength: 150 })), submit(t("Search")));
  const choices = results.items.length
    ? node("ul", { class: "seo-list" }, results.items.map(({ id, name, slug }) =>
      node("li", { class: "seo-list-item" }, stack(link(name, directoryUrl(results.page, id)), help(slug)))))
    : notice(t("No authors found."));
  const paging = (results.totalPages > 1 || results.page > 1) && node("nav", {
    class: "seo-pagination", "aria-label": t("Author pages"),
  }, node("span", {}, t("Page {0} of {1}", number(results.page), number(results.totalPages))), row(
    results.page > 1 && action(t("Previous page"), directoryUrl(Math.min(results.page - 1, results.totalPages))),
    results.page < results.totalPages && action(t("Next page"), directoryUrl(results.page + 1)),
  ));
  return card(t("Choose an author"), stack(searchForm, choices, paging));
}

async function authorPage(app, author) {
  const path = `/authors/${author}`;
  const { name, slug, archiveUrl, settings } = await app.request(path);
  const publicArchive = safeUrl(archiveUrl);
  const title = input("title", settings.title, { maxLength: 300 });
  const description = textarea("description", settings.description, { maxLength: 1000 });
  const keywords = input("keywords", settings.keywords ?? "", { maxLength: 300 });
  const index = toggle("noIndex", t("Exclude this author archive from search results"), settings.noIndex);
  const pronouns = input("pronouns", settings.pronouns, { maxLength: 100 });
  const profiles = textarea("profiles", settings.profiles.join("\n"), { rows: 5 });
  const social = socialFields(settings.social);
  const read = (data) => ({
    title: data.get("title"), description: data.get("description"), keywords: data.get("keywords"), noIndex: data.has("noIndex"),
    pronouns: data.get("pronouns"), profiles: lines(data.get("profiles")), social: social.read(),
  });
  return stack(card(t("Selected author"), stack(
    node("div", {}, node("strong", {}, name), help(slug)),
    publicArchive && row(action(t("View author archive"), publicArchive)),
  )), saveForm(app, path, settings, read, (saved) => {
    title.value = saved.title;
    description.value = saved.description;
    keywords.value = saved.keywords ?? "";
    index.querySelector("input").checked = saved.noIndex;
    pronouns.value = saved.pronouns;
    profiles.value = saved.profiles.join("\n");
    social.update(saved.social);
  }, card(t("Search appearance"), stack(
    help(t("Leave the title and description blank to use the site’s author archive defaults.")),
    field(t("SEO title"), title), field(t("Meta description"), description),
    field(t("Meta keywords"), keywords, t("Separate keywords with commas. Used only when Meta keywords output is enabled.")), index,
  )), card(t("Public author profile"), stack(
    help(t("These details can appear in structured data for the author archive and public articles.")),
    field(t("Pronouns"), pronouns),
    field(t("Public profile URLs"), profiles, t("Enter up to 10 absolute HTTP or HTTPS URLs, one per line.")),
  )), card(t("Public social profiles"), social.root)));
}

function saveForm(app, path, initial, read, update, ...sections) {
  let version = initial.version;
  const status = statusHost();
  const controls = node("fieldset", { class: "seo-form-fields" }, sections, row(submit(t("Save changes"))));
  const form = node("form", { class: "seo-stack" }, controls, status);
  bindForm(app, form, status, async () => {
    const body = { version, ...read(new FormData(form)) };
    controls.disabled = true;
    try {
      const saved = await app.request(path, { method: "PUT", body });
      if (app.disposed) return;
      version = saved.version;
      update(saved);
      status.replaceChildren(notice(t("Settings saved."), "success"));
    } finally {
      controls.disabled = false;
    }
  });
  return form;
}

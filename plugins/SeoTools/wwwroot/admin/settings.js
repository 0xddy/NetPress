import { action, base, bindForm, button, card, field, heading, help, imageUrlField, input, link, lines, node, notice, number, query, row,
  select, showError, stack, statusHost, submit, t, textarea, toggle } from "./shared.js";
import { representationFields } from "./identity.js";

const settingsPath = `${base}/settings`;
const sectionUrl = (section, field) => settingsPath + query({ section, field });
const defaultTitle = "%%title%% %%page%% %%sep%% %%sitename%%";
const webPageTypes = ["WebPage", "ItemPage", "AboutPage", "FAQPage", "QAPage", "ProfilePage", "ContactPage", "CollectionPage", "MedicalWebPage", "CheckoutPage", "SearchResultsPage", "RealEstateListing"];
const articleTypes = ["None", "Article", "BlogPosting", "NewsArticle", "AdvertiserContentArticle", "SatiricalArticle", "ScholarlyArticle", "TechArticle", "Report", "SocialMediaPosting"];
const asOptions = (values) => values.map((name) => [name, name]);

function fields(target) {
  return {
    text(key, label, description, maxLength, attrs = {}) {
      const control = input(key, target[key] ?? "", { maxLength, ...attrs });
      control.addEventListener("input", () => { target[key] = control.value; });
      return field(label, control, description);
    },
    textArea(key, label, description, maxLength, attrs = {}) {
      const control = textarea(key, target[key] ?? "", { maxLength, ...attrs });
      control.addEventListener("input", () => { target[key] = control.value; });
      return field(label, control, description);
    },
    image(key, label, description) {
      const { root, control } = imageUrlField(key, target[key] ?? "", label, description);
      control.addEventListener("input", () => { target[key] = control.value; });
      return root;
    },
    select(key, label, choices, description) {
      const control = select(key, target[key], choices);
      control.addEventListener("change", () => { target[key] = control.value; });
      return field(label, control, description);
    },
    toggle(key, label, description) {
      return node("div", { class: "seo-option" }, toggle(key, label, target[key], (event) => { target[key] = event.target.checked; }),
        description && help(description));
    },
  };
}

function siteFeatures(settings) {
  settings.features.textLinkCounter ??= true;
  settings.features.metaKeywords ??= false;
  const features = fields(settings.features);
  const groups = [
    [t("Writing"), [
      ["seoAnalysis", t("SEO analysis"), t("Check how content uses its focus keyphrase and metadata.")],
      ["readability", t("Readability analysis"), t("Show writing and readability feedback in the editor.")],
      ["inclusiveLanguage", t("Inclusive language analysis"), t("Flag potentially exclusionary language in supported content.")],
    ]],
    [t("Site output"), [
      ["openGraph", t("Open Graph metadata"), t("Add sharing titles, descriptions and images for platforms that use Open Graph.")],
      ["twitter", t("X card metadata"), t("Add metadata for previews of links shared on X.")],
      ["metaKeywords", t("Meta keywords"), t("Output a <meta name=\"keywords\"> tag on indexable public pages.")],
      ["schema", t("Structured data"), t("Describe the site, its representative and its content using Schema.org.")],
      ["schemaAggregation", t("Schema aggregation endpoint"), t("Publish a Schema map and make the site’s public structured data available to consumers such as NLWeb.")],
      ["sitemap", t("XML sitemaps"), t("Publish a sitemap for content that search engines may index.")],
      ["metadataApi", t("Metadata API"), t("Expose resolved SEO metadata through the public API.")],
      ["breadcrumbs", t("Breadcrumbs"), t("Show breadcrumb trails in supported themes and blocks. The Structured data setting controls breadcrumb JSON-LD separately.")],
    ]],
    [t("Site structure"), [
      ["textLinkCounter", t("Text link counter"), t("Count links between published content and show the counts in the content list and editor.")],
    ]],
  ];
  const hasSchemaMap = settings.features.schema && settings.features.schemaAggregation;
  return groups.map(([title, list]) => card(title,
    node("div", { class: "seo-feature-grid" }, list.map(([key, label, detail]) => features.toggle(key, label, detail))),
    list.some(([key]) => key === "sitemap") && (settings.features.sitemap || hasSchemaMap) && row(
      settings.features.sitemap && link(t("Open XML sitemap"), "/sitemap_index.xml"),
      hasSchemaMap && link(t("Open Schema map"), "/schemamap.xml"))));
}

function identity(app, settings) {
  const f = fields(settings);
  return card(t("Website details"),
    f.text("siteName", t("Website name"), t("Leave empty to use the site name in NetPress settings."), 150, { placeholder: app.data.site.name }),
    f.text("alternateName", t("Alternate website name"), t("An optional shorter name or acronym for your website."), 150),
    f.text("separator", t("Title separator"), t("Used when a title template contains %%sep%%. Default: -."), 8),
    f.image("defaultImage", t("Default social image URL"), t("Used when the page has no other eligible sharing image.")));
}

function representation(app, settings, signal) {
  const f = fields(settings);
  const profiles = textarea("profiles", (settings.profiles ?? []).join("\n"), { rows: 5 });
  profiles.addEventListener("input", () => { settings.profiles = lines(profiles.value); });
  return [
    card(t("Site representation"), representationFields(app, settings, signal)),
    card(t("Social profiles"),
      field(t("Social profile URLs"), profiles, t("Enter one public profile URL per line.")),
      f.text("twitterSite", t("X account"), t("Enter the account handle, for example @netpress."), 50)),
  ];
}

function verification(settings) {
  const providers = [["google", "Google Search Console"], ["bing", "Bing Webmaster Tools"], ["yandex", "Yandex Webmaster"],
    ["baidu", t("Baidu Search Resource Platform")], ["pinterest", "Pinterest"], ["ahrefs", "Ahrefs"]];
  const verification = fields(settings.verification);
  return card(t("Site verification"),
    help(t("Paste only the verification code from each provider’s HTML meta tag.")),
    providers.map(([key, label]) => verification.text(key, label, "", 500)));
}

function defaultRule(type = "", taxonomy = false) {
  return {
    title: taxonomy ? "%%term_title%% %%page%% %%sep%% %%sitename%%" : defaultTitle,
    description: "", keywords: "", index: type !== "post-format" && type !== "post_format", controls: true,
    pageType: taxonomy ? "CollectionPage" : "WebPage", articleType: type === "post" && !taxonomy ? "Article" : "None",
    socialTitle: "", socialDescription: "", socialImage: "",
  };
}

function appearance(rule, { extra, contentType = false } = {}) {
  const f = fields(rule);
  const variables = t("Available template variables include %%title%%, %%sitename%%, %%sitedesc%%, %%sep%%, %%page%% and %%term_title%%. Availability depends on the page.");
  const titleHelp = contentType ? t("Templates provide defaults. Individual content can override them where SEO controls are enabled.") : "";
  return [
    card(t("Search appearance"), extra,
      f.toggle("index", t("Show in search results"), t("Allow search engines to index URLs by default.")),
      f.text("title", t("SEO title template"), titleHelp, 1000),
      f.textArea("description", t("Meta description template"), variables, 1000),
      f.text("keywords", t("Meta keywords template"),
        t("Separate keywords with commas. Supports template variables such as %%title%%, %%primary_category%% and %%tags%%. Used only when Meta keywords output is enabled."), 1000)),
    card(t("Social appearance"),
      f.text("socialTitle", t("Social title template"), t("Leave empty to use the resolved SEO title."), 300),
      f.textArea("socialDescription", t("Social description template"), t("Leave empty to use the resolved description."), 1000),
      f.text("socialImage", t("Social image URL"), t("An image to use when no content-level override applies."), 2048)),
    card(t("Schema"), help(t("Choose the default Schema.org types for this group.")),
      f.select("pageType", t("Page schema type"), asOptions(webPageTypes)),
      contentType && f.select("articleType", t("Article schema type"), [["None", t("None")], ...asOptions(articleTypes.slice(1))])),
    contentType && card(t("Editor controls"), f.toggle("controls", t("Enable SEO controls"),
      t("Allow supported content to use SEO controls in the editor and bulk editor."))),
  ];
}

function staticHomepage(frontPageId) {
  return card(t("Static homepage"),
    help(t("Manage the search appearance, social appearance and schema in the homepage editor.")),
    row(action(t("Edit homepage"), `/admin/pages/${encodeURIComponent(frontPageId)}`)));
}

function specialPage(rule, description) {
  return card(t("Search appearance"),
    help(description),
    fields(rule).text("title", t("SEO title template"), "", 1000));
}

function breadcrumbs(app, settings) {
  const f = fields(settings);
  const available = (app.data.taxonomies ?? []).map(({ name, label }) => [name, label]);
  if (settings.breadcrumbTaxonomy && !available.some(([value]) => value === settings.breadcrumbTaxonomy)) {
    available.push([settings.breadcrumbTaxonomy, settings.breadcrumbTaxonomy]);
  }
  return card(t("Breadcrumbs appearance"),
    help(t("A theme or breadcrumb block can display the breadcrumb trail.")),
    f.text("breadcrumbHome", t("Home link label"), t("Leave empty to use the default home label."), 150),
    f.text("breadcrumbSeparator", t("Breadcrumb separator"), t("Default: ›."), 16),
    f.text("breadcrumbPrefix", t("Breadcrumb prefix"), "", 150),
    f.text("breadcrumbArchivePrefix", t("Archive breadcrumb prefix"), "", 150),
    f.text("breadcrumbSearchPrefix", t("Search breadcrumb prefix"), "", 150),
    f.text("breadcrumbNotFound", t("404 breadcrumb label"), "", 150),
    f.select("breadcrumbTaxonomy", t("Taxonomy shown for posts"), [["", t("None")], ...available]),
    f.toggle("breadcrumbBoldLast", t("Emphasize the current item"), t("Show the last item in bold in the breadcrumb block.")));
}

function llms(app, settings, signal) {
  const mode = select("llmsMode", settings.llmsMode, [["off", t("Disabled")], ["auto", t("Automatic")], ["manual", t("Choose pages")]]);
  const search = input("llmsSearch", "", { type: "search", maxLength: 250 });
  const selected = new Set(settings.llmsPages ?? []);
  const known = new Map();
  const selectedList = node("ul", { class: "seo-list seo-picked-pages" });
  const selectedStatus = node("p", { class: "np-help", "aria-live": "polite" });
  const results = node("div", { class: "seo-page-options" });
  const status = statusHost();
  const pageStatus = node("span", { "aria-live": "polite" });
  const previous = button(t("Previous page"), () => void load(page - 1), { disabled: true });
  const next = button(t("Next page"), () => void load(page + 1), { disabled: true });
  const find = button(t("Search pages"), () => findPages());
  const pageList = node("fieldset", { class: "seo-page-list", hidden: settings.llmsMode !== "manual" },
    node("legend", {}, t("Pages to include")),
    selectedStatus, selectedList,
    node("div", { class: "seo-filters" }, field(t("Search pages"), search), find),
    status, results,
    node("nav", { class: "seo-pagination", "aria-label": t("Available pages") }, pageStatus, row(previous, next)));
  let page = 1;
  let searchTerm = "";
  let loading;

  function change(id, checked) {
    if (checked) selected.add(id);
    else selected.delete(id);
    settings.llmsPages = [...selected];
    const counterpart = [...results.querySelectorAll("input")].find((control) => control.value === String(id));
    if (counterpart) counterpart.checked = checked;
    renderSelected();
  }

  function renderSelected() {
    selectedStatus.textContent = t("{0} pages selected", number(selected.size));
    selectedList.replaceChildren(...[...selected].map((id) => {
      const item = known.get(id);
      const title = item?.title || t("Page #{0}", id);
      const remove = button(t("Remove"), () => {
        const index = [...selected].indexOf(id);
        change(id, false);
        (selectedList.querySelectorAll("button")[index] ?? search).focus();
      }, { "aria-label": t("Remove {0}", title) });
      return node("li", { class: "seo-list-item" },
        stack(node("span", {}, title), item?.eligible === false && help(t("This page is excluded from llms.txt."))), remove);
    }));
  }

  async function load(requestedPage) {
    if (!signal || signal.aborted) return;
    loading?.abort();
    const request = new AbortController();
    loading = request;
    const cancelled = AbortSignal.any([request.signal, signal]);
    previous.disabled = true;
    next.disabled = true;
    results.setAttribute("aria-busy", "true");
    status.replaceChildren(notice(t("Loading…")));
    try {
      const response = await app.request(`/llms/pages${query({ search: searchTerm, page: requestedPage })}`, { signal: cancelled });
      if (app.disposed || cancelled.aborted) return;
      for (const item of [...response.selected, ...response.items]) known.set(item.id, item);
      page = response.page;
      const last = Math.max(1, Math.ceil(response.total / response.pageSize));
      pageStatus.textContent = t("Page {0} of {1} · {2} items", number(page), number(last), number(response.total));
      previous.disabled = page <= 1;
      next.disabled = page >= last;
      renderSelected();
      results.replaceChildren(...response.items.map(({ id, title }) => node("label", { class: "np-check" },
        input("llmsPages", String(id), { class: "", type: "checkbox", checked: selected.has(id), onChange: (event) => change(id, event.target.checked) }),
        node("span", { class: "np-check__text" }, title || t("Page #{0}", id)))));
      status.replaceChildren(...(response.items.length ? [] : [help(t("No pages match your search."))]));
    } catch (error) {
      if (!app.disposed && !cancelled.aborted) showError(status, error, () => load(requestedPage));
    } finally {
      if (!cancelled.aborted) results.removeAttribute("aria-busy");
    }
  }

  function findPages() {
    searchTerm = search.value.trim();
    void load(1);
  }

  search.addEventListener("keydown", (event) => {
    if (event.key !== "Enter" || event.isComposing) return;
    event.preventDefault();
    findPages();
  });
  mode.addEventListener("change", () => {
    settings.llmsMode = mode.value;
    pageList.hidden = mode.value !== "manual";
    if (!pageList.hidden) void load(page);
  });
  renderSelected();
  if (!pageList.hidden) void load(1);
  return card("llms.txt",
    help(t("Publish a Markdown description of the site and links to useful pages for services that read llms.txt.")),
    field(t("Generation mode"), mode),
    pageList, row(link(t("Open llms.txt"), "/llms.txt")));
}

function sectionGroups(app, settings) {
  const f = fields(settings);
  const flags = {
    author: ["authorArchive", t("Enable author archives")],
    date: ["dateArchive", t("Enable date archives")],
    media: ["mediaPages", t("Enable media pages")],
  };
  const archive = (key, label) => [key, label, () => appearance(settings[key], {
    extra: [f.toggle(...flags[key]),
      key === "author" && f.toggle("indexEmptyAuthorArchive", t("Show author archives without posts in search results")),
      key === "author" && app.ctx.user?.capabilities?.includes("users:edit") && row(action(t("Author SEO"), `${base}/authors`))],
  })];
  const dynamic = (items, key) => items.map(({ name, label }) => [`${key}:${name}`, label,
    () => {
      settings[key][name] ??= defaultRule(name, key === "taxonomies");
      return appearance(settings[key][name], {
        extra: key === "taxonomies" && ["post-format", "post_format"].includes(name) && f.toggle("formatArchive", t("Enable format archives")),
        contentType: key === "contentTypes",
      });
    }]);
  const frontPageId = app.data.site.frontPageId;
  return [
    [t("General"), [
      ["features", t("Site features"), () => siteFeatures(settings)],
      ["site", t("Site basics"), () => identity(app, settings)],
      ["representation", t("Site representation"), (signal) => representation(app, settings, signal)],
      ["verification", t("Site verification"), () => verification(settings)],
    ]],
    [t("Content types"), [
      frontPageId ? ["home", t("Homepage"), () => staticHomepage(frontPageId), true] : ["home", t("Homepage"), () => appearance(settings.home)],
      ...dynamic(app.data.types ?? [], "contentTypes"),
    ]],
    [t("Taxonomies"), dynamic(app.data.taxonomies ?? [], "taxonomies")],
    [t("Advanced"), [
      archive("author", t("Author archives")),
      archive("date", t("Date archives")),
      ["search", t("Search results"), () => specialPage(settings.search, t("Search results pages are always excluded from indexing."))],
      ["notFound", t("404 pages"), () => specialPage(settings.notFound, t("404 pages are always excluded from indexing."))],
      archive("media", t("Media pages")),
      ["breadcrumbs", t("Breadcrumbs"), () => breadcrumbs(app, settings)],
      ["rss", "RSS", () => card(t("RSS content"),
        help(t("Add text to each feed entry.")),
        f.textArea("rssBefore", t("Before each feed entry"), "", 4000),
        f.textArea("rssAfter", t("After each feed entry"), t("Default: %%POSTLINK%% — %%BLOGLINK%%."), 4000),
        node("dl", { class: "seo-variable-list" },
          [["%%AUTHORLINK%%", t("Author link")], ["%%POSTLINK%%", t("Content link")], ["%%BLOGLINK%%", t("Site link")],
            ["%%BLOGDESCLINK%%", t("Site link with tagline")]].flatMap(([token, meaning]) => [node("dt", {}, node("code", {}, token)), node("dd", {}, meaning)])))],
      ["llms", "llms.txt", (signal) => llms(app, settings, signal)],
      ["crawl", t("Crawling and permissions"), () => card(t("Crawling and permissions"),
        f.toggle("restrictAdvanced", t("Restrict advanced SEO controls"), t("Limit advanced per-content settings to roles with the Advanced SEO permission, including Editors.")),
        f.toggle("noIndexPaged", t("Exclude paginated pages from indexing"), t("Add a noindex directive to later pages of paginated views.")),
        f.toggle("disableSearchFeeds", t("Disable search feeds"), t("Keep search result feeds from being served.")),
        f.toggle("blockAdsBot", t("Block Google AdsBot"), t("Add a disallow rule to robots.txt for Google AdsBot.")),
        row(action(t("Open robots.txt editor"), `${base}/robots`)))],
    ]],
  ].filter(([, items]) => items.length);
}

function searchableFields(app, settings) {
  return sectionGroups(app, structuredClone(settings)).flatMap(([, entries]) => entries.flatMap(([section, title, content]) => {
    const panel = node("div", {}, content());
    const controls = [...panel.querySelectorAll("input[name],textarea[name],select[name]")];
    const labels = [...panel.querySelectorAll(".np-field > label, .np-switch")];
    return labels.flatMap((label) => {
      const control = label.htmlFor ? controls.find((item) => item.id === label.htmlFor) : label.querySelector("input[name]");
      return control ? [{ section, title, name: control.name, label: label.textContent.trim() }] : [];
    });
  }));
}

export async function settingsPage(app) {
  app.data.settings = await app.request("/settings");
  const root = node("div", { class: "seo-sidebar-layout" });
  const status = statusHost();
  const pane = node("div", { class: "seo-stack" });
  let section = app.url.searchParams.get("section") ?? "features";
  let targetField = app.url.searchParams.get("field");
  let activePanel;
  let search;
  let noResults;
  let matches;
  let navigation;
  let index;
  app.signal.addEventListener("abort", () => activePanel?.abort(), { once: true });

  function buildSidebar() {
    const groups = sectionGroups(app, structuredClone(app.data.settings));
    navigation = node("nav", { class: "seo-side-nav", "aria-label": t("SEO settings sections") },
      groups.map(([label, items]) => node("div", {},
        subNavHeading(label),
        node("ul", {}, items.map(([id, name]) => node("li", {},
          link(name, sectionUrl(id), { "data-seo-section": id, "aria-current": id === section ? "page" : null })))))));
    search = input("sections", "", { type: "search", placeholder: t("Find a setting") });
    const searchLabel = node("label", { class: "np-sr", htmlFor: search.id }, t("Find a setting"));
    noResults = node("p", { class: "np-help", hidden: true }, t("No settings match your search."));
    matches = node("ul", { class: "seo-setting-results", hidden: true });
    navigation.append(matches);
    search.addEventListener("input", () => {
      const searchText = search.value.trim().toLocaleLowerCase();
      const navGroups = [...navigation.children].filter((group) => group !== matches);
      for (const group of navGroups) {
        for (const item of group.querySelectorAll("li")) item.hidden = !item.textContent.toLocaleLowerCase().includes(searchText);
        group.hidden = !group.querySelector("li:not([hidden])");
      }
      if (searchText) index ??= searchableFields(app, app.data.settings);
      const results = searchText ? index.filter(({ label }) => label.toLocaleLowerCase().includes(searchText)) : [];
      matches.replaceChildren(...results.map(({ section: sId, title, name, label }) => node("li", {},
        node("a", { href: sectionUrl(sId, name), "data-enhance-nav": "false" }, label, node("small", {}, title)))));
      matches.hidden = !results.length;
      noResults.hidden = !searchText || results.length > 0 || navGroups.some((group) => !group.hidden);
    });
    return node("aside", { class: "seo-sidebar" }, searchLabel, search, navigation, noResults);
  }

  function syncNavCurrent(activeId) {
    for (const anchor of navigation.querySelectorAll("a[data-seo-section]")) {
      if (anchor.dataset.seoSection === activeId) anchor.setAttribute("aria-current", "page");
      else anchor.removeAttribute("aria-current");
    }
  }

  function renderPanel({ saved = false } = {}) {
    activePanel?.abort();
    activePanel = new AbortController();
    const draft = structuredClone(app.data.settings);
    const groups = sectionGroups(app, draft);
    const [active, title, content, readOnly = false] = groups.flatMap(([, items]) => items).find(([id]) => id === section) ?? groups[0][1][0];
    syncNavCurrent(active);
    let panel = content(AbortSignal.any([app.signal, activePanel.signal]));
    if (!readOnly) {
      const saveBar = node("div", { class: "np-savebar np-savebar--static" },
        node("span", { class: "np-savebar__status" }),
        node("div", { class: "np-savebar__actions" }, submit(t("Save changes"))));
      const controls = node("fieldset", { class: "seo-form-fields" }, panel, saveBar);
      const form = node("form", {}, controls);
      bindForm(app, form, status, async () => {
        controls.disabled = true;
        try {
          await app.saveSettings(draft);
          if (!app.disposed) renderPanel({ saved: true });
        } finally { controls.disabled = false; }
      });
      panel = form;
    }
    if (saved) status.replaceChildren(notice(t("Settings saved."), "success"));
    else status.replaceChildren();
    pane.replaceChildren(heading(title), status, panel);
    if (saved) {
      status.tabIndex = -1;
      status.focus({ preventScroll: true });
    } else if (targetField) {
      const fieldToFocus = targetField;
      requestAnimationFrame(() => {
        const controls = pane.querySelectorAll(".seo-form-fields [name]");
        const control = [...controls].find((item) => item.name === fieldToFocus && !item.closest("[hidden]"));
        control?.focus();
      });
    }
  }

  root.replaceChildren(buildSidebar(), pane);
  renderPanel();
  app.onRouteUpdate?.((nextUrl) => {
    section = nextUrl.searchParams.get("section") ?? "features";
    targetField = nextUrl.searchParams.get("field");
    renderPanel();
  });
  return root;
}

function subNavHeading(label) {
  return node("h3", { class: "seo-nav-heading" }, label);
}

import { action, base, bindForm, card, field, heading, help, input, link, lines, node, notice, row, select, stack, statusHost, submit, t, textarea, toggle } from "./shared.js";

const settingsPath = `${base}/settings`;
const sectionUrl = (id) => `${settingsPath}?section=${encodeURIComponent(id)}`;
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
      ["schema", t("Structured data"), t("Describe the site, its representative and its content using Schema.org.")],
      ["sitemap", t("XML sitemaps"), t("Publish a sitemap for content that search engines may index.")],
      ["metadataApi", t("Metadata API"), t("Expose resolved SEO metadata through the public API.")],
      ["breadcrumbs", t("Breadcrumbs"), t("Show breadcrumb trails in supported themes and blocks. The Structured data setting controls breadcrumb JSON-LD separately.")],
    ]],
  ];
  return groups.map(([title, list]) => card(title,
    node("div", { class: "seo-feature-grid" }, list.map(([key, label, detail]) => features.toggle(key, label, detail)))));
}

function identity(app, settings) {
  const f = fields(settings);
  return card(t("Website details"),
    f.text("siteName", t("Website name"), t("Leave empty to use the site name in NetPress settings."), 150, { placeholder: app.data.site.name }),
    f.text("alternateName", t("Alternate website name"), t("An optional shorter name or acronym for your website."), 150),
    f.text("separator", t("Title separator"), t("Used when a title template contains %%sep%%. Default: -."), 8),
    f.text("defaultImage", t("Default social image URL"), t("Used when the page has no other eligible sharing image."), 2048));
}

function representation(app, settings) {
  const f = fields(settings);
  const profiles = textarea("profiles", (settings.profiles ?? []).join("\n"), { rows: 5 });
  profiles.addEventListener("input", () => { settings.profiles = lines(profiles.value); });
  return [
    card(t("Site representation"),
      f.select("representation", t("This website represents"), [["organization", t("Organization")], ["person", t("Person")]],
        t("Choose the entity shown in the site’s structured data.")),
      f.text("displayName", t("Representative name"), t("Leave empty to use the website name."), 150, { placeholder: settings.siteName || app.data.site.name }),
      f.text("logo", t("Logo or portrait URL"), t("Enter an absolute HTTP(S) URL or a site-relative path starting with /."), 2048)),
    card(t("Social profiles"),
      field(t("Social profile URLs"), profiles, t("Enter one public profile URL per line.")),
      f.text("twitterSite", t("X account"), t("Enter the account handle, for example @netpress."), 50)),
  ];
}

function verification(settings) {
  const providers = [["google", "Google Search Console"], ["bing", "Bing Webmaster Tools"], ["yandex", "Yandex Webmaster"], ["baidu", t("Baidu Search Resource Platform")], ["pinterest", "Pinterest"]];
  const verification = fields(settings.verification);
  return card(t("Site verification"),
    help(t("Paste only the verification code from each provider’s HTML meta tag.")),
    providers.map(([key, label]) => verification.text(key, label, "", 500)));
}

function defaultRule(type = "", taxonomy = false) {
  return {
    title: taxonomy ? "%%term_title%% %%page%% %%sep%% %%sitename%%" : defaultTitle,
    description: "", index: type !== "post_format", controls: true,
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
      f.textArea("description", t("Meta description template"), variables, 1000)),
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
    row(action(t("Edit homepage"), `/admin/content/page/${encodeURIComponent(frontPageId)}`)));
}

function notFoundPage(settings) {
  return card(t("Search appearance"),
    help(t("404 pages are always excluded from indexing.")),
    fields(settings.notFound).text("title", t("SEO title template"), "", 1000));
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
    f.select("breadcrumbTaxonomy", t("Taxonomy shown for posts"), [["", t("None")], ...available]),
    f.toggle("breadcrumbBoldLast", t("Emphasize the current item"), t("Show the last item in bold in the breadcrumb block.")));
}

function llms(app, settings) {
  const mode = select("llmsMode", settings.llmsMode, [["off", t("Disabled")], ["auto", t("Automatic")], ["manual", t("Choose pages")]]);
  const pages = app.data.pages ?? [];
  const selected = new Set(settings.llmsPages ?? []);
  const pageList = node("fieldset", { class: "seo-page-list", hidden: settings.llmsMode !== "manual" },
    node("legend", {}, t("Pages to include")),
    [...pages, ...[...selected].filter((id) => !pages.some((page) => page.id === id)).map((id) => ({ id, title: t("Page #{0}", id) }))]
      .map(({ id, title }) => node("label", { class: "np-check" }, input("llmsPages", String(id), { class: "", type: "checkbox", checked: selected.has(id), onChange: (event) => {
        if (event.target.checked) selected.add(id); else selected.delete(id);
        settings.llmsPages = [...selected];
      } }), node("span", { class: "np-check__text" }, title))));
  mode.addEventListener("change", () => { settings.llmsMode = mode.value; pageList.hidden = mode.value !== "manual"; });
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
  const archive = (key, label) => [key, label, () => appearance(settings[key], { extra: flags[key] && f.toggle(...flags[key]) })];
  const dynamic = (items, key) => items.map(({ name, label }) => [`${key}:${name}`, label,
    () => {
      settings[key][name] ??= defaultRule(name, key === "taxonomies");
      return appearance(settings[key][name], { contentType: key === "contentTypes" });
    }]);
  const frontPageId = app.data.site.frontPageId;
  return [
    [t("General"), [
      ["features", t("Site features"), () => siteFeatures(settings)],
      ["site", t("Site basics"), () => identity(app, settings)],
      ["representation", t("Site representation"), () => representation(app, settings)],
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
      archive("search", t("Search results")),
      ["notFound", t("404 pages"), () => notFoundPage(settings)],
      archive("media", t("Media pages")),
      ["breadcrumbs", t("Breadcrumbs"), () => breadcrumbs(app, settings)],
      ["rss", "RSS", () => card(t("RSS content"),
        help(t("Add text to each feed entry. Use %%POSTLINK%% for the content link and %%BLOGLINK%% for the site link.")),
        f.textArea("rssBefore", t("Before each feed entry"), "", 4000),
        f.textArea("rssAfter", t("After each feed entry"), t("Default: %%POSTLINK%% — %%BLOGLINK%%."), 4000))],
      ["llms", "llms.txt", () => llms(app, settings)],
      ["crawl", t("Crawling and permissions"), () => card(t("Crawling and permissions"),
        f.toggle("restrictAdvanced", t("Restrict advanced SEO controls"), t("Limit advanced per-content settings to roles with the Advanced SEO permission, including Editors.")),
        f.toggle("noIndexPaged", t("Exclude paginated pages from indexing"), t("Add a noindex directive to later pages of paginated views.")),
        f.toggle("disableSearchFeeds", t("Disable search feeds"), t("Keep search result feeds from being served.")),
        row(action(t("Open robots.txt editor"), `${base}/robots`)))],
    ]],
  ].filter(([, items]) => items.length);
}

export async function settingsPage(app) {
  app.data.settings = await app.request("/settings");
  const root = node("div", { class: "seo-sidebar-layout" });
  const status = statusHost();
  const section = app.url.searchParams.get("section") ?? "features";

  function render(saved = false) {
    const draft = structuredClone(app.data.settings);
    const groups = sectionGroups(app, draft);
    const [active, title, content, readOnly = false] = groups.flatMap(([, items]) => items).find(([id]) => id === section) ?? groups[0][1][0];
    const navigation = node("nav", { class: "seo-side-nav", "aria-label": t("SEO settings sections") },
      groups.map(([label, items]) => node("div", {},
        subNavHeading(label),
        node("ul", {}, items.map(([id, name]) => node("li", {},
          link(name, sectionUrl(id), { "aria-current": id === active ? "page" : null })))))));
    const search = input("sections", "", { type: "search", placeholder: t("Find a setting") });
    const searchLabel = node("label", { class: "np-sr", htmlFor: search.id }, t("Find a setting"));
    const noResults = node("p", { class: "np-help", hidden: true }, t("No settings match your search."));
    search.addEventListener("input", () => {
      const query = search.value.trim().toLocaleLowerCase();
      for (const group of navigation.children) {
        for (const item of group.querySelectorAll("li")) item.hidden = !item.textContent.toLocaleLowerCase().includes(query);
        group.hidden = !group.querySelector("li:not([hidden])");
      }
      noResults.hidden = Boolean(navigation.querySelector("div:not([hidden])"));
    });
    let panel = content();
    if (!readOnly) {
      const controls = node("fieldset", { class: "seo-form-fields" }, panel, row(submit(t("Save changes"))));
      const form = node("form", {}, controls);
      bindForm(app, form, status, async () => {
        controls.disabled = true;
        try {
          await app.saveSettings(draft);
          if (!app.disposed) render(true);
        } finally { controls.disabled = false; }
      });
      panel = form;
    }
    if (saved) status.replaceChildren(notice(t("Settings saved."), "success"));
    root.replaceChildren(node("aside", { class: "seo-sidebar" }, searchLabel, search, navigation, noResults),
      stack(heading(title), status, panel));
    if (saved) {
      status.tabIndex = -1;
      status.focus({ preventScroll: true });
    }
  }

  render();
  return root;
}

function subNavHeading(label) {
  return node("h3", { class: "seo-nav-heading" }, label);
}

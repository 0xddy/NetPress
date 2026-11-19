import { action, base, bindForm, button, card, field, heading, help, imageUrlField, input, link, lines, node, notice, number, qualityName, query,
  row, select, stack, statusHost, subheading, submit, t, textarea } from "./shared.js";

const setupUrl = (step) => `${base}/setup${query({ step })}`;
const settingsUrl = (section) => `${base}/settings${query({ section })}`;
const bulkUrl = (filters, extra) => `${base}/bulk${query({ ...filters, status: "published", ...extra })}`;
const options = (items) => items.map(({ name, label }) => [name, label]);
const canReview = (app, type) => app.can("bulk") && app.data.settings.contentTypes?.[type]?.controls !== false;

function reviewLink(app, filters, extra = {}) {
  return canReview(app, filters.type) && action(t("Review content"), bulkUrl(filters, extra));
}

function qualityCard(app, data, filters) {
  const tones = { optimized: "good", "needs-attention": "attention", unscored: "pending" };
  const totals = Object.keys(tones).map((status) => ({
    status, count: data.analysis?.find((item) => item.status === status)?.count ?? 0,
  }));
  const full = totals.reduce((total, item) => total + item.count, 0);
  return card(t("SEO analysis"), help(t("For published content in the selected filters, “Optimized” means the focus keyphrase appears in both the title and meta description.")),
    !app.data.settings.features?.seoAnalysis ? notice(t("SEO analysis is disabled in site settings.")) : null,
    node("div", { class: "seo-score-bar", "aria-hidden": "true" }, totals.filter(({ count }) => count > 0).map(({ count, status }) =>
      node("span", { class: `seo-score-color seo-score-color--${tones[status]}`, style: `flex-grow:${count / full}` }))),
    node("ul", { class: "seo-scores" }, totals.map(({ status, count }) => node("li", {},
      node("span", { class: `seo-score-dot seo-score-color--${tones[status]}`, "aria-hidden": "true" }),
      canReview(app, filters.type)
        ? link(qualityName(status), bulkUrl(filters, { quality: status })) : node("span", {}, qualityName(status)),
      node("strong", {}, number(count))))));
}

function dashboard(app, data, filters) {
  const stats = [
    [t("Published content"), data.published],
    [t("Optimized"), data.optimized, "optimized"],
    [t("Needs attention"), data.needsAttention, "needs-attention"],
    [t("Cornerstone content"), data.cornerstone, "cornerstone"],
  ];
  return stack(
    node("section", { class: "seo-summary-grid", "aria-label": t("Content totals") },
      stats.map(([label, count, quality]) => node("div", { class: "np-card seo-stat" },
        node("strong", { class: "seo-stat__value" }, number(count)),
        quality && canReview(app, filters.type)
          ? link(label, bulkUrl(filters, { quality })) : node("span", {}, label)))),
    node("div", { class: "seo-split" },
      qualityCard(app, data, filters),
      card(t("Search visibility"), node("dl", { class: "seo-metrics" },
        node("dt", {}, t("Missing custom SEO titles")), node("dd", {}, number(data.missingTitle)),
        node("dt", {}, t("Missing meta descriptions")), node("dd", {}, number(data.missingDescription)),
        node("dt", {}, t("Excluded from indexing")), node("dd", {}, number(data.noindex))),
      help(t("Content without a custom title uses the site’s title template.")),
      reviewLink(app, filters, data.noindex ? { quality: "noindex" } : {}))),
  );
}

function tasks(app, data, filters) {
  const settings = app.data.settings;
  const items = [
    [!settings.setupComplete, t("Complete your first-time setup"), t("Confirm your site details, representation and public social profiles."), action(t("Open setup"), setupUrl(1))],
    [!settings.displayName && !settings.siteName, t("Review your site identity"), t("Choose the website and representative names used in search metadata."), action(t("Open site representation"), settingsUrl("representation"))],
    [settings.llmsMode === "off", t("Configure llms.txt"), t("Choose whether to publish a list of useful pages for services that read llms.txt."), action(t("Open llms.txt settings"), settingsUrl("llms"))],
    [data.missingDescription > 0, t("Write missing descriptions"), t("{0} published items have neither a custom meta description nor a description template.", number(data.missingDescription)), reviewLink(app, filters, { field: "missing-description" })],
  ];
  if (settings.features?.seoAnalysis) {
    items.push(
      [data.needsAttention > 0, t("Improve content with SEO issues"), t("{0} published items need SEO attention.", number(data.needsAttention)), reviewLink(app, filters, { quality: "needs-attention" })],
      [data.unscored > 0, t("Analyze unscored content"), t("{0} published items have no SEO score.", number(data.unscored)), reviewLink(app, filters, { quality: "unscored" })],
    );
  }
  const open = items.filter(([available]) => available);
  const complete = items.length - open.length;
  const progress = t("{0} of {1} tasks complete", number(complete), number(items.length));
  return card(t("Open tasks"), node("div", { class: "seo-task-progress" }, help(progress),
    node("progress", { value: complete, max: items.length, "aria-label": t("SEO task progress") })),
  open.length ? node("ul", { class: "seo-list" }, open.map(([, title, description, control]) =>
    node("li", { class: "seo-list-item" }, stack(subheading(title), help(description)), control))) : notice(t("You’re up to date."), "success"));
}

function alerts(app, data, filters) {
  const { site, settings } = app.data;
  const key = `netpress.seo-tools.alerts:${site.url || location.origin}:${app.ctx.user.id}`;
  const hidden = new Set();
  try {
    const saved = JSON.parse(localStorage.getItem(key) ?? "[]");
    if (Array.isArray(saved)) saved.filter((id) => typeof id === "string").forEach((id) => hidden.add(id));
  } catch { /* 提醒可在浏览器禁用存储时继续查看。 */ }
  const problems = [
    !site.indexable && ["visibility", notice(t("This site asks search engines to avoid indexing it. Review the site’s search visibility before launch."), "warning")],
  ].filter(Boolean);
  const notifications = [
    !settings.setupComplete && ["setup", stack(help(t("First-time setup is available.")), row(action(t("Open setup"), setupUrl(1))))],
    !settings.features?.sitemap && ["sitemap", stack(help(t("XML sitemaps are disabled in Site SEO.")), row(action(t("Review site features"), settingsUrl("features"))))],
    data.noindex > 0 && ["noindex", stack(help(t("{0} published items in this view are excluded from indexing.", number(data.noindex))),
      row(reviewLink(app, filters, { quality: "noindex" })))],
  ].filter(Boolean);
  function group(title, items, empty) {
    const body = stack();
    function render(expanded = false, focusId) {
      let focus;
      function item([id, message]) {
        const isHidden = hidden.has(id);
        const control = button(isHidden ? t("Restore alert") : t("Hide alert"), () => {
          if (isHidden) hidden.delete(id);
          else hidden.add(id);
          try { localStorage.setItem(key, JSON.stringify([...hidden])); }
          catch { /* 浏览器禁用存储时保留本页状态。 */ }
          render(true, id);
        });
        if (id === focusId) focus = control;
        return node("li", { class: "seo-list-item" }, message, control);
      }
      const visible = items.filter(([id]) => !hidden.has(id));
      const dismissed = items.filter(([id]) => hidden.has(id));
      body.replaceChildren(visible.length ? node("ul", { class: "seo-list" }, visible.map(item)) : empty);
      if (dismissed.length) body.append(node("details", { open: expanded },
        node("summary", {}, t("Hidden alerts ({0})", number(dismissed.length))),
        node("ul", { class: "seo-list" }, dismissed.map(item))));
      focus?.focus();
    }
    render();
    return card(title, body);
  }
  return node("div", { class: "seo-split" },
    group(t("Problems"), problems, notice(t("No problems detected."), "success")),
    group(t("Notifications"), notifications, help(t("There are no new notifications."))));
}

export async function overviewPage(app, active) {
  const params = app.url.searchParams;
  const { site, settings, types = [], taxonomies = [] } = app.data;
  const type = types.find(({ name }) => name === params.get("type"))?.name
    ?? (types.find(({ name }) => name === "post") ?? types[0])?.name ?? "";
  const typeTaxonomies = (name) => taxonomies.filter((item) => !item.types || item.types.includes(name));
  const taxonomy = typeTaxonomies(type).find(({ name }) => name === params.get("taxonomy"))?.name ?? "";
  const term = taxonomy ? params.get("term") ?? "" : "";
  const selection = { type, taxonomy, term };
  const data = await app.request(`/dashboard${query(selection)}`);
  const typeControl = select("type", type, options(types));
  const taxonomyOptions = (name) => [["", t("All taxonomies")], ...options(typeTaxonomies(name))];
  const taxControl = select("taxonomy", taxonomy, taxonomyOptions(type));
  const termControl = select("term", term, [["", t("All terms")],
    ...(data.terms ?? []).map(({ id, name }) => [id, name])], { disabled: !taxonomy });
  const route = `${base}${active}`;
  const filters = node("form", { class: "seo-filters", method: "get", action: route, "data-enhance": "false" },
    field(t("Content type"), typeControl),
    field(t("Taxonomy"), taxControl),
    field(t("Term"), termControl),
    submit(t("Apply filters")));
  taxControl.addEventListener("change", () => { termControl.value = ""; termControl.disabled = true; });
  typeControl.addEventListener("change", () => {
    const previous = taxControl.value;
    taxControl.replaceChildren(...taxonomyOptions(typeControl.value).map(([value, label]) => node("option", { value }, label)));
    if (typeTaxonomies(typeControl.value).some(({ name }) => name === previous)) taxControl.value = previous;
    termControl.value = "";
    termControl.disabled = true;
  });
  filters.addEventListener("submit", (event) => {
    event.preventDefault();
    location.assign(route + query({ type: typeControl.value, taxonomy: taxControl.value, term: termControl.disabled ? "" : termControl.value }));
  });
  const siteUrl = safeSiteLink(site);
  return stack(
    active === "" ? node("section", { class: "seo-intro" },
      node("div", {}, heading(site.name || t("Site SEO overview")),
        siteUrl, help(t("Review search visibility and SEO progress for your published content."))),
      !settings.setupComplete && action(t("Start setup"), setupUrl(1), true)) : null,
    active === "/tasks" ? heading(t("SEO task list")) : null,
    active === "/alerts" ? heading(t("Alert center")) : null,
    filters,
    active === "/tasks" ? tasks(app, data, selection) : active === "/alerts" ? alerts(app, data, selection) : dashboard(app, data, selection));
}

function safeSiteLink(site) {
  if (!site.url) return null;
  try {
    const url = new URL(site.url, location.origin);
    return ["http:", "https:"].includes(url.protocol) ? link(url.href, url.href, { class: "seo-site-url" }) : null;
  } catch { return null; }
}

export function setupPage(app) {
  const { site, settings } = app.data;
  const requested = Number(app.url.searchParams.get("step"));
  const current = Number.isInteger(requested) && requested >= 1 && requested <= 4 ? requested : 1;
  const labels = [t("Site details"), t("Representation"), t("Social profiles"), t("Finish")];
  const status = statusHost();
  const navigation = node("nav", { "aria-label": t("Setup steps") },
    node("ol", { class: "seo-steps" }, labels.map((label, index) => node("li", {},
      link(label, setupUrl(index + 1), { "aria-current": index + 1 === current ? "step" : null })))));
  const back = current > 1 ? action(t("Previous"), setupUrl(current - 1)) : null;
  const next = current < 4 ? t("Save and continue") : t("Complete setup");
  const panel = (...items) => card(labels[current - 1], ...items);
  let body;
  if (current === 1) {
    body = panel(help(t("Verify that this is the website you want to configure. Content analysis is available as content is saved.")),
      node("dl", { class: "seo-metrics" }, node("dt", {}, t("Website name")), node("dd", {}, site.name),
        node("dt", {}, t("Website URL")), node("dd", {}, safeSiteLink(site)),
        node("dt", {}, t("Site language")), node("dd", {}, site.locale)),
      !site.indexable ? notice(t("Search engine indexing is disabled for this site."), "warning") : null,
      row(action(t("Continue"), setupUrl(2), true)));
  } else {
    const form = node("form", { class: "seo-stack" });
    let update;
    if (current === 2) {
      const representation = select("representation", settings.representation, [
        ["organization", t("Organization")], ["person", t("Person")],
      ]);
      const displayName = input("displayName", settings.displayName, { maxLength: 150, placeholder: site.name });
      const logo = imageUrlField("logo", settings.logo, t("Logo or portrait URL"),
        t("Enter an absolute HTTP(S) URL or a site-relative path starting with /."));
      form.append(help(t("Choose who the website represents in structured data.")),
        field(t("This website represents"), representation),
        field(t("Representative name"), displayName),
        logo.root);
      update = () => ({ representation: representation.value, displayName: displayName.value, logo: logo.control.value });
    } else if (current === 3) {
      const profiles = textarea("profiles", (settings.profiles ?? []).join("\n"));
      const twitterSite = input("twitterSite", settings.twitterSite, { maxLength: 50 });
      form.append(field(t("Social profile URLs"), profiles, t("Enter one public profile URL per line.")),
        field(t("X account"), twitterSite, t("Enter the account handle, for example @netpress.")));
      update = () => ({ profiles: lines(profiles.value), twitterSite: twitterSite.value });
    } else {
      form.append(help(t("Your site’s default SEO settings are ready. You can revisit the setup or update your site settings at any time.")));
      update = () => ({ setupComplete: true });
    }
    form.append(status, row(back, submit(next)));
    bindForm(app, form, status, async () => {
      await app.saveSettings({ ...settings, ...update() });
      if (app.disposed) return;
      if (current < 4) location.assign(setupUrl(current + 1));
      else form.replaceChildren(notice(t("Site SEO setup is complete."), "success"),
        row(action(t("Go to overview"), base, true), action(t("Open settings"), settingsUrl("features"))));
    });
    body = panel(form);
  }
  return stack(heading(t("First-time setup")),
    settings.setupComplete ? notice(t("Site SEO setup has already been completed. You can update your choices below."), "success") : null,
    navigation, node("div", { class: "seo-form-width" }, body));
}

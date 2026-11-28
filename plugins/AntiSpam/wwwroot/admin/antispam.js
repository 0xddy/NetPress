import { apiFetch, createLocalizer, pluginApi } from "@netpress/editor-sdk";

const localizer = createLocalizer("netpress.antispam");
const t = (message, ...args) => localizer.sprintf(localizer.__(message), ...args);

const BASE_PATH = "/admin/antispam";

function node(tag, className, text) {
  const el = document.createElement(tag);
  if (className) el.className = className;
  if (text !== undefined) el.textContent = text;
  return el;
}

function button(label, primary = false, type = "button") {
  const btn = node("button", primary ? "np-btn np-btn--primary" : "np-btn", label);
  btn.type = type;
  return btn;
}

function feedback(host, message, tone = "info", detail = "") {
  const alert = node("div", `np-inline-alert np-inline-alert--${tone}`);
  if (tone === "danger") alert.setAttribute("role", "alert");
  alert.append(node("div", "", message));
  if (detail) alert.append(node("div", "np-help", detail));
  host.replaceChildren(alert);
}

function switchRow(labelText, input, helpText) {
  const row = node("div", "np-settings__row");
  const label = node("label", "np-settings__label", labelText);
  label.htmlFor = input.id;
  const ctrl = node("div", "np-settings__control");
  const wrap = node("label", "np-switch");
  input.className = "np-switch__input";
  wrap.append(input, node("span", "np-switch__track"));
  ctrl.append(wrap);
  if (helpText) ctrl.append(node("p", "np-help", helpText));
  row.append(label, ctrl);
  return row;
}

function controlRow(labelText, control, helpText) {
  const row = node("div", "np-settings__row");
  const label = node("label", "np-settings__label", labelText);
  if (control.id) label.htmlFor = control.id;
  const ctrl = node("div", "np-settings__control");
  ctrl.append(control);
  if (helpText) ctrl.append(node("p", "np-help", helpText));
  row.append(label, ctrl);
  return row;
}

function card(title, bodyNodes) {
  const section = node("section", "np-card");
  if (title) {
    const head = node("div", "np-card__head");
    head.append(node("h2", "np-card__title", title));
    section.append(head);
  }
  const body = node("div", "np-card__body");
  body.append(...bodyNodes);
  section.append(body);
  return section;
}

function checkInput(id, checked) {
  const el = node("input");
  el.type = "checkbox";
  el.id = id;
  el.checked = Boolean(checked);
  return el;
}

function numberInput(id, value, min, max) {
  const el = node("input", "np-input np-antispam__number");
  el.type = "number";
  el.id = id;
  el.min = String(min);
  el.max = String(max);
  el.value = String(value);
  return el;
}

function linesToArray(textarea) {
  return textarea.value.split("\n").map((s) => s.trim()).filter(Boolean);
}

function tabFromPath(pathname) {
  const normalized = (pathname || BASE_PATH).split(/[?#]/)[0].replace(/\/+$/, "");
  if (normalized === `${BASE_PATH}/logs`) return "logs";
  if (normalized === `${BASE_PATH}/lists`) return "lists";
  if (normalized === `${BASE_PATH}/settings`) return "settings";
  return "overview";
}

function formatDateTime(iso) {
  if (!iso) return "—";
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? String(iso) : d.toLocaleString();
}

function verdictLabel(verdict) {
  switch (verdict) {
    case "spam": return t("Spam");
    case "discarded": return t("Discarded");
    case "suspect": return t("Suspect");
    case "ham": return t("Ham");
    default: return verdict || "—";
  }
}

function engineLabel(engine) {
  switch (engine) {
    case "local": return t("Local Engine");
    case "akismet": return t("Akismet");
    case "hybrid": return t("Hybrid");
    case "blocklist": return t("Blocklist");
    case "allowlist": return t("Allowlist");
    case "fallback": return t("Fallback");
    default: return engine || "—";
  }
}

function modeLabel(mode) {
  switch (mode) {
    case "local_only": return t("Local Scoring Engine Only");
    case "akismet_only": return t("Akismet Cloud Only");
    case "hybrid": return t("Hybrid (Local Pre-screen + Akismet)");
    case "disabled": return t("Paused");
    default: return mode || "—";
  }
}

function dimensionLabel(dim) {
  switch (dim) {
    case "links": return t("Links");
    case "obfuscation": return t("Obfuscation");
    case "semantics": return t("Semantics");
    case "metadata": return t("Metadata");
    case "behavior": return t("Behavior & Rep");
    case "trust": return t("Trust Credit");
    default: return dim;
  }
}

function badge(text, kind) {
  return node("span", `np-antispam__badge np-antispam__badge--${kind}`, text);
}

export default function mount(el, ctx) {
  const controller = new AbortController();
  const { signal } = controller;
  const apiBase = pluginApi(ctx, ctx.page);

  async function request(path, method = "GET", body = undefined) {
    const opts = { method, signal };
    if (body !== undefined) opts.body = body;
    return apiFetch(ctx, `${apiBase}${path}`, opts);
  }

  const root = node("div", "np-antispam");
  const tabs = node("nav", "np-antispam__tabs");
  tabs.setAttribute("role", "tablist");

  const tabSpecs = [
    ["overview", "", t("Overview")],
    ["logs", "/logs", t("Detection Logs")],
    ["lists", "/lists", t("Lists & Reputation")],
    ["settings", "/settings", t("Settings & Sandbox")],
  ];

  const tabEls = {};
  const panels = {};
  const panelHost = node("div");

  for (const [key, suffix, label] of tabSpecs) {
    const link = node("a", "np-antispam__tab", label);
    link.href = BASE_PATH + suffix;
    link.dataset.enhanceNav = "false";
    link.setAttribute("role", "tab");
    link.addEventListener("click", (e) => {
      if (e.metaKey || e.ctrlKey || e.shiftKey || e.altKey || e.button !== 0) return;
      e.preventDefault();
      setTab(key, true);
    }, { signal });
    tabs.append(link);
    tabEls[key] = link;

    const panel = node("div");
    panel.hidden = true;
    panels[key] = panel;
    panelHost.append(panel);
  }

  const noticeHost = node("div");
  noticeHost.setAttribute("aria-live", "polite");
  root.append(tabs, noticeHost, panelHost);
  el.replaceChildren(root);

  let activeTab = tabFromPath(window.location.pathname || ctx.page?.url);
  let state = {
    overview: null,
    settings: null,
    logs: null,
    reputation: null,
    logFilter: { verdict: "", engine: "", search: "", page: 1 },
  };
  let scanTimer = null;

  function stopScanPoll() {
    if (scanTimer) {
      window.clearInterval(scanTimer);
      scanTimer = null;
    }
  }

  function ensureScanPoll() {
    if (state.overview?.scan?.status === "running" && !scanTimer) {
      scanTimer = window.setInterval(() => {
        if (!signal.aborted) loadOverview();
      }, 2500);
    } else if (state.overview?.scan?.status !== "running") {
      stopScanPoll();
    }
  }

  function syncTabs() {
    for (const [key] of tabSpecs) {
      const selected = key === activeTab;
      tabEls[key].classList.toggle("is-active", selected);
      tabEls[key].setAttribute("aria-selected", selected ? "true" : "false");
      panels[key].hidden = !selected;
    }
  }

  function setTab(next, pushHistory) {
    activeTab = next;
    if (pushHistory) {
      const spec = tabSpecs.find(([k]) => k === next);
      if (spec) {
        const target = BASE_PATH + spec[1];
        if (window.location.pathname.replace(/\/+$/, "") !== target) {
          window.history.pushState({ npAntiSpamTab: next }, "", target);
        }
      }
    }
    syncTabs();
    loadActiveTab();
  }

  window.addEventListener("popstate", () => {
    activeTab = tabFromPath(window.location.pathname);
    syncTabs();
    loadActiveTab();
  }, { signal });

  async function loadSettings() {
    state.settings = await request("/settings");
  }

  async function loadOverview() {
    try {
      const [overview, settings] = await Promise.all([request("/overview"), request("/settings")]);
      state.overview = overview;
      state.settings = settings;
      renderOverview();
      ensureScanPoll();
    } catch (err) {
      if (!signal.aborted) feedback(noticeHost, t("Failed to load overview."), "danger", err?.message || "");
    }
  }

  async function loadLogs() {
    try {
      if (!state.settings) await loadSettings();
      const params = new URLSearchParams();
      if (state.logFilter.verdict) params.set("verdict", state.logFilter.verdict);
      if (state.logFilter.engine) params.set("engine", state.logFilter.engine);
      if (state.logFilter.search) params.set("search", state.logFilter.search);
      params.set("page", String(state.logFilter.page));
      params.set("pageSize", "20");
      state.logs = await request(`/logs?${params.toString()}`);
      renderLogs();
    } catch (err) {
      if (!signal.aborted) feedback(noticeHost, t("Failed to load detection logs."), "danger", err?.message || "");
    }
  }

  async function loadListsAndReputation() {
    try {
      const [settings, reputation] = await Promise.all([request("/settings"), request("/reputation")]);
      state.settings = settings;
      state.reputation = reputation;
      renderLists();
    } catch (err) {
      if (!signal.aborted) feedback(noticeHost, t("Failed to load lists and reputation."), "danger", err?.message || "");
    }
  }

  async function loadSettingsTab() {
    try {
      await loadSettings();
      renderSettings();
    } catch (err) {
      if (!signal.aborted) feedback(noticeHost, t("Failed to load settings."), "danger", err?.message || "");
    }
  }

  function loadActiveTab() {
    if (activeTab === "overview") return loadOverview();
    if (activeTab === "logs") return loadLogs();
    if (activeTab === "lists") return loadListsAndReputation();
    return loadSettingsTab();
  }

  function renderOverview() {
    const o = state.overview;
    const s = state.settings;
    if (!o || !s) return;

    const rate30 = o.totalLast30Days > 0 ? `${Math.round((o.blockedLast30Days / o.totalLast30Days) * 100)}%` : "0%";
    const statsGrid = node("div", "np-antispam__stats");

    const items = [
      [t("Blocked (30 Days)"), String(o.blockedLast30Days), t("Block rate: %s (%d checked)", rate30, o.totalLast30Days)],
      [t("Blocked (7 Days)"), String(o.blockedLast7Days), t("Today: %d", o.blockedToday)],
      [t("Held as Suspect (30d)"), String(o.suspectLast30Days), t("Silently discarded: %d", o.discardedLast30Days)],
      [t("Human Corrections (30d)"), String(o.falsePositivesLast30Days + o.missedSpamLast30Days), t("False positives: %d · Missed: %d", o.falsePositivesLast30Days, o.missedSpamLast30Days)],
      [t("Comment Queue"), String(o.pendingCommentsCount), t("Pending review · %d in Spam", o.spamCommentsCount)],
    ];

    for (const [label, val, sub] of items) {
      const box = node("div", "np-antispam__stat");
      box.append(
        node("div", "np-antispam__stat-label", label),
        node("div", "np-antispam__stat-value", val),
        node("div", "np-antispam__stat-sub", sub),
      );
      statsGrid.append(box);
    }

    const engineSummary = node("div", "np-antispam__actions");
    engineSummary.append(
      badge(`${t("Mode")}: ${modeLabel(o.mode)}`, o.mode === "disabled" ? "neutral" : "ham"),
      badge(`${t("Preset")}: ${o.preset}`, "neutral"),
      badge(
        o.hasAkismetKey ? `${t("Akismet")}: ${o.akismetKeyStatus}` : t("Akismet: Not configured"),
        o.akismetKeyStatus === "valid" ? "ham" : "neutral",
      ),
    );

    const engineEntries = Object.entries(o.byEngine30Days || {});
    const breakdown = node("div", "np-antispam__signals");
    if (engineEntries.length === 0) {
      breakdown.append(node("div", "np-help", t("No spam blocks recorded in the last 30 days.")));
    } else {
      for (const [eng, count] of engineEntries.sort((a, b) => b[1] - a[1])) {
        const row = node("div", "np-antispam__signal-row");
        row.append(node("span", "", engineLabel(eng)), node("strong", "", String(count)));
        breakdown.append(row);
      }
    }

    const scanInfo = node("p", "np-help");
    const sc = o.scan || { status: "idle", checked: 0, markedSpam: 0, skipped: 0 };
    if (sc.status === "running") {
      scanInfo.textContent = t("Scanning pending queue… Checked %d, marked %d as spam, skipped %d.", sc.checked, sc.markedSpam, sc.skipped);
    } else if (sc.status === "completed") {
      scanInfo.textContent = t("Last scan completed (%s): checked %d, marked %d as spam, skipped %d.", formatDateTime(sc.completedAt), sc.checked, sc.markedSpam, sc.skipped);
    } else {
      scanInfo.textContent = t("Scan existing pending comments in cursor batches using your active rules without overwriting recent approvals.");
    }

    const scanBtn = button(sc.status === "running" ? t("Scan Running…") : t("Scan Pending Comments"), true);
    scanBtn.disabled = !s.canManage || !s.canModerateComments || sc.status === "running";
    scanBtn.addEventListener("click", async () => {
      scanBtn.disabled = true;
      try {
        await request("/scan", "POST", {});
        feedback(noticeHost, t("Pending comment scan queued."), "success");
        await loadOverview();
      } catch (err) {
        feedback(noticeHost, t("Failed to start scan."), "danger", err?.message || "");
        scanBtn.disabled = false;
      }
    });

    const openComments = node("a", "np-btn", t("Open Comments"));
    openComments.href = "/admin/comments?status=spam";
    const scanActions = node("div", "np-antispam__actions");
    scanActions.append(scanBtn, openComments);

    panels.overview.replaceChildren(
      statsGrid,
      card(t("Engine Status & 30-Day Breakdown"), [engineSummary, breakdown]),
      card(t("Pending Queue Scan"), [scanInfo, scanActions]),
    );
  }

  function renderLogs() {
    const data = state.logs;
    const s = state.settings;
    if (!data || !s) return;

    const toolbar = node("div", "np-antispam__toolbar");
    const verdictSel = node("select", "np-input");
    for (const [val, label] of [["", t("All verdicts")], ["spam", t("Spam")], ["discarded", t("Discarded")], ["suspect", t("Suspect")], ["ham", t("Ham")]]) {
      const opt = node("option", "", label);
      opt.value = val;
      if (state.logFilter.verdict === val) opt.selected = true;
      verdictSel.append(opt);
    }

    const engineSel = node("select", "np-input");
    for (const [val, label] of [["", t("All engines")], ["local", t("Local Engine")], ["akismet", t("Akismet")], ["hybrid", t("Hybrid")], ["blocklist", t("Blocklist")], ["allowlist", t("Allowlist")], ["fallback", t("Fallback")]]) {
      const opt = node("option", "", label);
      opt.value = val;
      if (state.logFilter.engine === val) opt.selected = true;
      engineSel.append(opt);
    }

    const searchInput = node("input", "np-input np-antispam__toolbar-grow");
    searchInput.type = "search";
    searchInput.placeholder = t("Search author, excerpt, domain or IP…");
    searchInput.value = state.logFilter.search;

    const filterBtn = button(t("Filter"));
    const applyFilter = () => {
      state.logFilter = {
        verdict: verdictSel.value,
        engine: engineSel.value,
        search: searchInput.value.trim(),
        page: 1,
      };
      loadLogs();
    };
    filterBtn.addEventListener("click", applyFilter);
    searchInput.addEventListener("keydown", (e) => {
      if (e.key === "Enter") applyFilter();
    });

    toolbar.append(verdictSel, engineSel, searchInput, filterBtn);

    if (s.canManage) {
      const clearBtn = button(t("Clear Logs"));
      clearBtn.addEventListener("click", async () => {
        if (!window.confirm(t("Clear all anti-spam detection logs?"))) return;
        try {
          await request("/logs", "DELETE");
          feedback(noticeHost, t("Detection logs cleared."), "success");
          loadLogs();
        } catch (err) {
          feedback(noticeHost, t("Failed to clear logs."), "danger", err?.message || "");
        }
      });
      toolbar.append(clearBtn);
    }

    const table = node("table", "np-table");
    const thead = node("thead");
    const headRow = node("tr");
    for (const h of [t("Time"), t("Verdict / Score"), t("Engine"), t("Author & Comment"), t("Actions")]) {
      headRow.append(node("th", "", h));
    }
    thead.append(headRow);
    table.append(thead);

    const tbody = node("tbody");
    if (data.items.length === 0) {
      const emptyRow = node("tr");
      const td = node("td", "", t("No matching detection logs."));
      td.colSpan = 5;
      emptyRow.append(td);
      tbody.append(emptyRow);
    } else {
      for (const item of data.items) {
        const tr = node("tr");
        tr.append(node("td", "", formatDateTime(item.occurredAt)));

        const verdictCell = node("td");
        verdictCell.append(
          badge(`${verdictLabel(item.suggestedVerdict)} (${item.score})`, item.suggestedVerdict),
        );
        if (item.finalStatus && item.finalStatus !== item.suggestedVerdict) {
          verdictCell.append(node("div", "np-help", `${t("Saved")}: ${item.finalStatus}`));
        }
        tr.append(verdictCell);

        const engCell = node("td");
        engCell.append(node("div", "", engineLabel(item.engine)));
        if (item.source && item.source !== "live") {
          engCell.append(node("div", "np-help", item.source));
        }
        tr.append(engCell);

        const detailCell = node("td", "np-antispam__excerpt");
        detailCell.append(node("strong", "", item.authorName || t("Anonymous")));
        const metaParts = [item.ipDisplay, item.emailDomain, item.urlDomain].filter(Boolean);
        if (metaParts.length > 0) {
          detailCell.append(node("div", "np-help", metaParts.join(" · ")));
        }
        detailCell.append(node("div", "", item.bodyExcerpt || "—"));

        if (item.signals && item.signals.length > 0) {
          const details = node("details");
          details.append(node("summary", "np-help", t("Score breakdown (%d signals)", item.signals.length)));
          const box = node("div", "np-antispam__signals");
          for (const sig of item.signals) {
            const row = node("div", "np-antispam__signal-row");
            row.append(node("span", "", `[${dimensionLabel(sig.dimension)}] ${sig.detail || sig.code}`));
            const deltaText = sig.delta > 0 ? `+${sig.delta}` : String(sig.delta);
            row.append(node("span", sig.delta < 0 ? "np-antispam__signal-delta--neg" : "np-antispam__signal-delta--pos", deltaText));
            box.append(row);
          }
          details.append(box);
          detailCell.append(details);
        }
        tr.append(detailCell);

        const actCell = node("td");
        const acts = node("div", "np-antispam__actions");
        if (item.commentId) {
          const editLink = node("a", "np-btn", t("Edit"));
          editLink.href = `/admin/comments/${item.commentId}`;
          acts.append(editLink);
          if (s.canManage && s.canModerateComments) {
            const targetStatus = item.finalStatus === "spam" ? "approved" : "spam";
            const modBtn = button(targetStatus === "approved" ? t("Approve") : t("Mark Spam"));
            modBtn.addEventListener("click", async () => {
              try {
                await request(`/comments/${item.commentId}/status?status=${targetStatus}`, "POST", {});
                feedback(noticeHost, t("Comment status updated."), "success");
                loadLogs();
              } catch (err) {
                feedback(noticeHost, t("Failed to update comment status."), "danger", err?.message || "");
              }
            });
            acts.append(modBtn);
          }
        }
        if (s.canManage && item.urlDomain) {
          const blockDomBtn = button(t("Block Domain"));
          blockDomBtn.addEventListener("click", async () => {
            try {
              await request("/lists", "POST", { listType: "block_domain", value: item.urlDomain });
              feedback(noticeHost, t("Added %s to blocked domains.", item.urlDomain), "success");
            } catch (err) {
              feedback(noticeHost, t("Failed to update list."), "danger", err?.message || "");
            }
          });
          acts.append(blockDomBtn);
        }
        actCell.append(acts);
        tr.append(actCell);
        tbody.append(tr);
      }
    }
    table.append(tbody);

    const totalPages = Math.max(1, Math.ceil(data.total / data.pageSize));
    const pager = node("div", "np-antispam__pager");
    pager.append(node("span", "np-help", t("Page %d of %d (%d total)", data.page, totalPages, data.total)));
    const pagerBtns = node("div", "np-antispam__actions");
    const prevBtn = button(t("Previous"));
    prevBtn.disabled = data.page <= 1;
    prevBtn.addEventListener("click", () => {
      state.logFilter.page = Math.max(1, data.page - 1);
      loadLogs();
    });
    const nextBtn = button(t("Next"));
    nextBtn.disabled = data.page >= totalPages;
    nextBtn.addEventListener("click", () => {
      state.logFilter.page = data.page + 1;
      loadLogs();
    });
    pagerBtns.append(prevBtn, nextBtn);
    pager.append(pagerBtns);

    panels.logs.replaceChildren(card(t("Detection Logs"), [toolbar, table, pager]));
  }

  function renderLists() {
    const s = state.settings;
    const rep = state.reputation;
    if (!s || !rep) return;

    const makeTextArea = (id, arr) => {
      const ta = node("textarea", "np-input np-antispam__textarea");
      ta.id = id;
      ta.value = (arr || []).join("\n");
      ta.disabled = !s.canManage;
      return ta;
    };

    const allowIps = makeTextArea("as-allow-ips", s.allowIps);
    const allowEmails = makeTextArea("as-allow-emails", s.allowEmails);
    const blockIps = makeTextArea("as-block-ips", s.blockIps);
    const blockEmails = makeTextArea("as-block-emails", s.blockEmails);
    const blockDomains = makeTextArea("as-block-domains", s.blockDomains);
    const customPhrases = makeTextArea("as-custom-phrases", s.customSpamPhrases);
    const customDisposable = makeTextArea("as-custom-disposable", s.customDisposableDomains);

    const saveBtn = button(t("Save Lists & Custom Rules"), true);
    saveBtn.disabled = !s.canManage;
    saveBtn.addEventListener("click", async () => {
      saveBtn.disabled = true;
      try {
        state.settings = await request("/settings", "PUT", {
          version: state.settings.version,
          allowIps: linesToArray(allowIps),
          allowEmails: linesToArray(allowEmails),
          blockIps: linesToArray(blockIps),
          blockEmails: linesToArray(blockEmails),
          blockDomains: linesToArray(blockDomains),
          customSpamPhrases: linesToArray(customPhrases),
          customDisposableDomains: linesToArray(customDisposable),
        });
        feedback(noticeHost, t("Lists and custom rules saved."), "success");
      } catch (err) {
        feedback(noticeHost, t("Failed to save lists."), "danger", err?.message || "");
      } finally {
        saveBtn.disabled = !s.canManage;
      }
    });

    const listsForm = card(t("Manual Allowlist, Blocklist & Custom Lexicon"), [
      controlRow(t("Allowlisted IPs / CIDRs"), allowIps, t("One per line (e.g. 203.0.113.10 or 10.0.0.0/24). Skips anti-spam while preserving core discussion rules.")),
      controlRow(t("Allowlisted Emails / Domains"), allowEmails, t("One per line (e.g. trusted@example.com or @example.org).")),
      controlRow(t("Blocked IPs / CIDRs"), blockIps, t("One per line. Immediately marked as spam without cloud calls.")),
      controlRow(t("Blocked Emails / Domains"), blockEmails, t("One per line.")),
      controlRow(t("Blocked Link Domains"), blockDomains, t("One domain per line (matches subdomains automatically).")),
      controlRow(t("Custom Spam Phrases"), customPhrases, t("One phrase per line. Treated as high-confidence semantic signal.")),
      controlRow(t("Extra Disposable Email Domains"), customDisposable, t("One domain per line in addition to the built-in list.")),
      node("div", "np-antispam__actions", ""),
    ]);
    listsForm.querySelector(".np-antispam__actions").append(saveBtn);

    const repTable = node("table", "np-table");
    const thead = node("thead");
    const hr = node("tr");
    for (const h of [t("Kind"), t("Source"), t("Decayed Spam / Ham"), t("Events"), t("Updated"), t("Action")]) {
      hr.append(node("th", "", h));
    }
    thead.append(hr);
    repTable.append(thead);

    const tbody = node("tbody");
    if (rep.items.length === 0) {
      const tr = node("tr");
      const td = node("td", "", t("No human-confirmed reputation entries yet."));
      td.colSpan = 6;
      tr.append(td);
      tbody.append(tr);
    } else {
      for (const item of rep.items) {
        const tr = node("tr");
        tr.append(
          node("td", "", item.kind),
          node("td", "", item.displayKey),
          node("td", "", `${item.effectiveSpamWeight} / ${item.effectiveHamWeight}`),
          node("td", "", `${item.spamEvents} spam · ${item.hamEvents} ham`),
          node("td", "", formatDateTime(item.updatedAt)),
        );
        const td = node("td");
        if (s.canManage) {
          const resetBtn = button(t("Reset"));
          resetBtn.addEventListener("click", async () => {
            try {
              await request(`/reputation/${item.id}`, "DELETE");
              feedback(noticeHost, t("Reputation entry removed."), "success");
              loadListsAndReputation();
            } catch (err) {
              feedback(noticeHost, t("Failed to remove reputation entry."), "danger", err?.message || "");
            }
          });
          td.append(resetBtn);
        }
        tr.append(td);
        tbody.append(tr);
      }
    }
    repTable.append(tbody);

    const repCard = card(t("Learned Source Reputation (Human-Confirmed Only)"), [
      node("p", "np-help", t("Reputation only learns from moderator feedback and decays exponentially over time (7d IP / 30d domain). Public email and major platform domains are protected.")),
      repTable,
    ]);

    panels.lists.replaceChildren(listsForm, repCard);
  }

  function renderSettings() {
    const s = state.settings;
    if (!s) return;

    const modeSel = node("select", "np-input");
    modeSel.id = "as-mode";
    for (const [val, label] of [
      ["local_only", t("Local Scoring Engine Only")],
      ["hybrid", t("Hybrid (Local Pre-screen + Akismet)")],
      ["akismet_only", t("Akismet Cloud Only")],
      ["disabled", t("Paused")],
    ]) {
      const opt = node("option", "", label);
      opt.value = val;
      if (s.mode === val) opt.selected = true;
      modeSel.append(opt);
    }
    modeSel.disabled = !s.canManage;

    const presetSel = node("select", "np-input");
    presetSel.id = "as-preset";
    for (const [val, label] of [
      ["relaxed", t("Relaxed (40 / 68 / 88)")],
      ["balanced", t("Balanced (30 / 55 / 82)")],
      ["strict", t("Strict (22 / 48 / 75)")],
      ["custom", t("Custom")],
    ]) {
      const opt = node("option", "", label);
      opt.value = val;
      if (s.preset === val) opt.selected = true;
      presetSel.append(opt);
    }
    presetSel.disabled = !s.canManage;

    const suspectIn = numberInput("as-suspect", s.suspectThreshold, 1, 97);
    const spamIn = numberInput("as-spam", s.spamThreshold, 2, 98);
    const discardIn = numberInput("as-discard", s.discardThreshold, 3, 100);
    suspectIn.disabled = spamIn.disabled = discardIn.disabled = !s.canManage;

    presetSel.addEventListener("change", () => {
      if (presetSel.value === "relaxed") { suspectIn.value = "40"; spamIn.value = "68"; discardIn.value = "88"; }
      else if (presetSel.value === "balanced") { suspectIn.value = "30"; spamIn.value = "55"; discardIn.value = "82"; }
      else if (presetSel.value === "strict") { suspectIn.value = "22"; spamIn.value = "48"; discardIn.value = "75"; }
    });

    const discardHighChk = checkInput("as-discard-high", s.discardHighConfidence);
    const enableLinksChk = checkInput("as-enable-links", s.enableLinks);
    const enableObfChk = checkInput("as-enable-obf", s.enableObfuscation);
    const enableSemChk = checkInput("as-enable-sem", s.enableSemantics);
    const enableMetaChk = checkInput("as-enable-meta", s.enableMetadata);
    const enableBehChk = checkInput("as-enable-beh", s.enableBehavior);
    const enableScriptChk = checkInput("as-enable-script", s.enableScriptMismatch);
    const hybridSuspectChk = checkInput("as-hybrid-suspect", s.hybridCheckSuspectOnly);
    const skipPrivateChk = checkInput("as-skip-private", s.skipCloudOnPrivateContent);
    const akismetTestChk = checkInput("as-akismet-test", s.akismetTestMode);
    for (const c of [discardHighChk, enableLinksChk, enableObfChk, enableSemChk, enableMetaChk, enableBehChk, enableScriptChk, hybridSuspectChk, skipPrivateChk, akismetTestChk]) {
      c.disabled = !s.canManage;
    }

    const fallbackSel = node("select", "np-input");
    fallbackSel.id = "as-fallback";
    for (const [val, label] of [
      ["hold_pending", t("Hold for moderation (Pending)")],
      ["fallback_local", t("Fall back to local scoring")],
    ]) {
      const opt = node("option", "", label);
      opt.value = val;
      if (s.akismetFallback === val) opt.selected = true;
      fallbackSel.append(opt);
    }
    fallbackSel.disabled = !s.canManage;

    const apiKeyInput = node("input", "np-input");
    apiKeyInput.id = "as-akismet-key";
    apiKeyInput.type = "password";
    apiKeyInput.autocomplete = "new-password";
    apiKeyInput.placeholder = s.hasAkismetKey ? t("Configured (leave blank to keep)") : t("Enter Akismet API key");
    apiKeyInput.disabled = !s.canManage || s.hasDeploymentAkismetKey;

    const clearKeyChk = checkInput("as-clear-key", false);
    clearKeyChk.disabled = !s.canManage || !s.hasAkismetKey || s.hasDeploymentAkismetKey;

    const verifyOut = node("div");
    const verifyBtn = button(t("Verify Key"));
    verifyBtn.disabled = !s.canManage;
    verifyBtn.addEventListener("click", async () => {
      verifyBtn.disabled = true;
      try {
        const res = await request("/akismet/verify", "POST", { apiKey: apiKeyInput.value.trim() || null });
        feedback(verifyOut, res.message || res.status, res.valid ? "success" : "danger");
      } catch (err) {
        feedback(verifyOut, t("Verification failed."), "danger", err?.message || "");
      } finally {
        verifyBtn.disabled = !s.canManage;
      }
    });

    const spamDaysIn = numberInput("as-spam-days", s.spamRetentionDays, 0, 3650);
    const logDaysIn = numberInput("as-log-days", s.logRetentionDays, 1, 3650);
    spamDaysIn.disabled = logDaysIn.disabled = !s.canManage;

    const saveBtn = button(t("Save Settings"), true);
    saveBtn.disabled = !s.canManage;
    saveBtn.addEventListener("click", async () => {
      saveBtn.disabled = true;
      try {
        state.settings = await request("/settings", "PUT", {
          version: state.settings.version,
          mode: modeSel.value,
          preset: presetSel.value,
          suspectThreshold: Number(suspectIn.value),
          spamThreshold: Number(spamIn.value),
          discardThreshold: Number(discardIn.value),
          discardHighConfidence: discardHighChk.checked,
          enableLinks: enableLinksChk.checked,
          enableObfuscation: enableObfChk.checked,
          enableSemantics: enableSemChk.checked,
          enableMetadata: enableMetaChk.checked,
          enableBehavior: enableBehChk.checked,
          enableScriptMismatch: enableScriptChk.checked,
          hybridCheckSuspectOnly: hybridSuspectChk.checked,
          akismetFallback: fallbackSel.value,
          akismetTestMode: akismetTestChk.checked,
          skipCloudOnPrivateContent: skipPrivateChk.checked,
          akismetApiKey: apiKeyInput.value.trim() || null,
          clearAkismetApiKey: clearKeyChk.checked,
          spamRetentionDays: Number(spamDaysIn.value),
          logRetentionDays: Number(logDaysIn.value),
        });
        feedback(noticeHost, t("Settings saved."), "success");
        renderSettings();
      } catch (err) {
        feedback(noticeHost, t("Failed to save settings."), "danger", err?.message || "");
      } finally {
        saveBtn.disabled = !s.canManage;
      }
    });

    const thresholdWrap = node("div", "np-antispam__actions");
    thresholdWrap.append(
      node("span", "np-help", t("Suspect")), suspectIn,
      node("span", "np-help", t("Spam")), spamIn,
      node("span", "np-help", t("Discard")), discardIn,
    );

    const keyWrap = node("div", "np-antispam__actions");
    keyWrap.append(apiKeyInput, verifyBtn);

    const settingsCard = card(t("Engine & Local Scoring"), [
      controlRow(t("Operating Mode"), modeSel, t("Choose pure local scoring, Akismet cloud, or hybrid synergy.")),
      controlRow(t("Sensitivity Preset"), presetSel, t("Single-dimension weak hits never auto-spam; two independent dimensions are required.")),
      controlRow(t("Thresholds (0 < Suspect < Spam < Discard ≤ 100)"), thresholdWrap),
      switchRow(t("Silently discard high-confidence spam"), discardHighChk, t("Disabled by default. When enabled, extreme multi-evidence spam or Akismet pro-tip:discard is dropped without storing in comments table.")),
      switchRow(t("Links & External Structure (cap 30)"), enableLinksChk),
      switchRow(t("Obfuscation & Bot Artifacts (cap 35)"), enableObfChk),
      switchRow(t("Semantics & Contact Solicitation (cap 40)"), enableSemChk),
      switchRow(t("Identity Metadata (cap 22)"), enableMetaChk),
      switchRow(t("Cross-Post Duplicates & Reputation (cap 45)"), enableBehChk),
      switchRow(t("Script mismatch on Chinese posts (optional)"), enableScriptChk, t("Off by default; adds light weight only when a non-CJK comment carries external links on a Chinese post.")),
    ]);

    const akismetCard = card(t("Akismet v1.1 Cloud & Maintenance"), [
      controlRow(
        t("Akismet API Key"),
        keyWrap,
        s.hasDeploymentAkismetKey
          ? t("Managed by deployment configuration (AntiSpam:Akismet:ApiKey).")
          : t("Encrypted at rest via Data Protection. Status: %s", s.akismetKeyStatus),
      ),
      verifyOut,
      switchRow(t("Clear stored API key"), clearKeyChk),
      controlRow(t("Cloud Failure Fallback"), fallbackSel, t("Never blocks normal visitors if Akismet times out (3s) or returns errors.")),
      switchRow(t("Hybrid: only call Akismet for suspect comments"), hybridSuspectChk, t("Saves API quota by skipping Akismet when local engine scores Ham.")),
      switchRow(t("Keep private/protected post comments local"), skipPrivateChk, t("Avoids sending private or password-protected post comments to external cloud.")),
      switchRow(t("Akismet test mode (is_test=1)"), akismetTestChk),
      controlRow(t("Auto-delete leaf spam after (days)"), spamDaysIn, t("0 disables auto-deletion. Counts from time entered Spam and skips comments with replies.")),
      controlRow(t("Keep detection logs for (days)"), logDaysIn),
      node("div", "np-antispam__actions", ""),
    ]);
    akismetCard.querySelector(".np-antispam__actions:last-child").append(saveBtn);

    // 本地评分测试沙盒
    const sbAuthor = node("input", "np-input");
    sbAuthor.placeholder = t("Author name");
    sbAuthor.value = "Visitor";
    const sbEmail = node("input", "np-input");
    sbEmail.placeholder = "visitor@example.com";
    const sbUrl = node("input", "np-input");
    sbUrl.placeholder = "https://...";
    const sbIp = node("input", "np-input");
    sbIp.placeholder = "203.0.113.50";
    sbIp.value = "203.0.113.50";
    const sbUa = node("input", "np-input");
    sbUa.value = "Mozilla/5.0";
    const sbAuthChk = checkInput("as-sb-auth", false);
    const sbHistChk = checkInput("as-sb-hist", false);
    const sbBody = node("textarea", "np-input np-antispam__textarea");
    sbBody.placeholder = t("Enter sample comment text to test local scoring without writing to database…");

    const sbResult = node("div");
    const sbBtn = button(t("Run Local Scoring Test"), true);
    sbBtn.addEventListener("click", async () => {
      sbBtn.disabled = true;
      try {
        const res = await request("/sandbox", "POST", {
          authorName: sbAuthor.value,
          authorEmail: sbEmail.value,
          authorUrl: sbUrl.value,
          ipAddress: sbIp.value,
          userAgent: sbUa.value,
          body: sbBody.value,
          isAuthenticated: sbAuthChk.checked,
          hasApprovedHistory: sbHistChk.checked,
        });
        const box = node("div", "np-antispam__signals");
        const top = node("div", "np-antispam__actions");
        top.append(
          badge(`${verdictLabel(res.verdict)} · ${res.score}/100`, res.verdict),
          badge(engineLabel(res.engine), "neutral"),
          node("span", "np-help", t("Positive dimensions hit: %d", res.positiveDimensionsHit)),
        );
        box.append(top);
        for (const dim of res.dimensions || []) {
          const row = node("div", "np-antispam__dim-bar");
          row.append(node("span", "", dimensionLabel(dim.dimension)));
          const track = node("div", "np-antispam__dim-track");
          const fill = node("div", dim.dimension === "trust" ? "np-antispam__dim-fill np-antispam__dim-fill--trust" : "np-antispam__dim-fill");
          const pct = dim.cap > 0 ? Math.min(100, Math.round((Math.abs(dim.capped) / dim.cap) * 100)) : 0;
          fill.style.width = `${pct}%`;
          track.append(fill);
          row.append(track, node("span", "", `${dim.capped} / ${dim.dimension === "trust" ? -dim.cap : dim.cap}`));
          box.append(row);
        }
        for (const sig of res.signals || []) {
          const row = node("div", "np-antispam__signal-row");
          row.append(node("span", "", `[${dimensionLabel(sig.dimension)}] ${sig.detail || sig.code}`));
          row.append(node("span", sig.delta < 0 ? "np-antispam__signal-delta--neg" : "np-antispam__signal-delta--pos", sig.delta > 0 ? `+${sig.delta}` : String(sig.delta)));
          box.append(row);
        }
        sbResult.replaceChildren(box);
      } catch (err) {
        feedback(sbResult, t("Sandbox test failed."), "danger", err?.message || "");
      } finally {
        sbBtn.disabled = false;
      }
    });

    const sandboxCard = card(t("Local Scoring Sandbox"), [
      node("p", "np-help", t("Dry-run any sample comment against the local engine. Does not write logs, alter reputation, or call Akismet.")),
      controlRow(t("Author Name"), sbAuthor),
      controlRow(t("Author Email"), sbEmail),
      controlRow(t("Author URL"), sbUrl),
      controlRow(t("Client IP"), sbIp),
      controlRow(t("User-Agent"), sbUa),
      switchRow(t("Authenticated user"), sbAuthChk),
      switchRow(t("Has approved history"), sbHistChk),
      controlRow(t("Comment Body"), sbBody),
      node("div", "np-antispam__actions", ""),
      sbResult,
    ]);
    sandboxCard.querySelector(".np-antispam__actions").append(sbBtn);

    panels.settings.replaceChildren(settingsCard, akismetCard, sandboxCard);
  }

  syncTabs();
  loadActiveTab();
  return () => {
    stopScanPoll();
    controller.abort();
  };
}

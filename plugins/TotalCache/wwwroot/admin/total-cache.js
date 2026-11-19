import { ApiError, apiFetch, pluginApi } from "@netpress/editor-sdk";
import { assetDeliveryPanel } from "./assets.js";
import { resourceDeliveryPanel } from "./delivery.js";
import { objectCachePanel } from "./object-cache.js";
import { readCachePanel } from "./read-cache.js";
import { regenerationPanel } from "./regeneration.js";
import {
  browserCacheUrl, button, cdnUrl, dashboardUrl, duration, failure, feedback, field, inRange, maxLifetime, mediaDeliveryUrl, minifyUrl, minLifetime,
  isExclusion, isSitePath, maxExclusionCount, node, numberField, objectCacheUrl, regenerationUrl, settingsRow, settingsUrl, summaryRow, switchRow, t, tab,
} from "./shared.js";

const maxSitemapLength = 1024;
const maxBatchSize = 50;
const maxRegenerationDelay = 3600;

function assertSettings(settings) {
  if (!settings || typeof settings.enabled !== "boolean" || typeof settings.canConfigure !== "boolean" ||
      typeof settings.canPurge !== "boolean" || !inRange(settings.lifetimeSeconds, minLifetime, maxLifetime) ||
      typeof settings.storage !== "string" || !Array.isArray(settings.availableStorage) ||
      typeof settings.cacheArchives !== "boolean" || !Array.isArray(settings.excludedPaths) ||
      typeof settings.preloadEnabled !== "boolean" || typeof settings.sitemapPath !== "string" ||
      !inRange(settings.preloadBatchSize, 1, maxBatchSize) || typeof settings.preloadAvailable !== "boolean" ||
      typeof settings.regenerationEnabled !== "boolean" || typeof settings.regenerationAvailable !== "boolean" ||
      !inRange(settings.regenerationDelaySeconds, 1, maxRegenerationDelay)) {
    throw new ApiError(t("The server returned invalid page cache settings."), 0);
  }
  return settings;
}

function preloadStates() {
  return {
    pending: t("Sitemap discovery has been queued."),
    running: t("Sitemap discovery is running."),
    succeeded: t("Sitemap discovery finished. The job queue handles page warming in separate batches."),
    failed: t("Sitemap discovery failed and is waiting for a retry."),
    dead: t("Sitemap discovery failed after all retry attempts."),
  };
}

export default function mount(el, ctx) {
  const controller = new AbortController();
  const { signal } = controller;
  const activeUrl = new URL(ctx.page.url, location.href).pathname.replace(/\/$/, "");
  const isSettings = activeUrl === settingsUrl;
  const isObjectCache = activeUrl === objectCacheUrl;
  const isRegeneration = activeUrl === regenerationUrl;
  const isMinify = activeUrl === minifyUrl;
  const isBrowserCache = activeUrl === browserCacheUrl;
  const isMediaDelivery = activeUrl === mediaDeliveryUrl;
  const isCdn = activeUrl === cdnUrl;
  const isDashboard = activeUrl === dashboardUrl;
  const api = pluginApi(ctx, ctx.page);
  const numberFormat = new Intl.NumberFormat(ctx.locale);
  const host = node("div", "total-cache-admin");
  const navigation = node("nav", "np-tabs");
  navigation.setAttribute("aria-label", t("Performance navigation"));
  const dashboardTab = tab(dashboardUrl, t("Dashboard"), activeUrl);
  const settingsTab = tab(settingsUrl, t("General settings"), activeUrl);
  const objectTab = tab(objectCacheUrl, t("Object Cache"), activeUrl);
  const regenerationTab = tab(regenerationUrl, t("Page regeneration"), activeUrl);
  const minifyTab = tab(minifyUrl, t("Minify"), activeUrl);
  const browserCacheTab = tab(browserCacheUrl, t("Browser cache"), activeUrl);
  const mediaDeliveryTab = tab(mediaDeliveryUrl, t("Media delivery"), activeUrl);
  const cdnTab = tab(cdnUrl, t("CDN"), activeUrl);
  navigation.append(dashboardTab, objectTab);
  if (isRegeneration) navigation.append(regenerationTab);
  navigation.append(minifyTab);
  if (isBrowserCache) navigation.append(browserCacheTab);
  navigation.append(mediaDeliveryTab, cdnTab);
  const loadStatus = node("div");
  loadStatus.setAttribute("aria-live", "polite");
  const pagePanel = node("div");
  pagePanel.append(loadStatus);
  const preloadPanel = node("div", "total-cache-preload-panel");
  preloadPanel.hidden = true;
  const content = node("div", isDashboard ? "total-cache-panels total-cache-panels--dashboard" : "total-cache-panels");
  host.append(navigation, content);
  el.append(host);
  let loading = false;
  const settingsAccess = { page: false, object: false, read: false, regeneration: false, assets: false, delivery: false };

  function setSettingsAccess(panel, canConfigure) {
    settingsAccess[panel] = canConfigure;
    if (Object.values(settingsAccess).some(Boolean)) {
      if (!settingsTab.parentNode) navigation.insertBefore(settingsTab, objectTab);
      if (!regenerationTab.parentNode) navigation.insertBefore(regenerationTab, minifyTab);
      if (!browserCacheTab.parentNode) navigation.insertBefore(browserCacheTab, mediaDeliveryTab);
    } else {
      settingsTab.remove();
      if (!isRegeneration) regenerationTab.remove();
      if (!isBrowserCache) browserCacheTab.remove();
    }
  }

  async function request(path, method = "GET", body) {
    if (!api) throw new ApiError(t("The Total Cache API is unavailable."), 0);
    if (method !== "GET" && (!ctx.csrf?.header || !ctx.csrf.token)) {
      throw new ApiError(t("The security token is missing. Reload the page and try again."), 0);
    }
    let invalidToken = false;
    async function fetchMutation(input, options) {
      const response = await fetch(input, options);
      if (response.status === 403) {
        const problem = await response.clone().json().catch(() => null);
        invalidToken = problem?.code === "Comment.MissingOrInvalidAntiForgeryToken";
      }
      return response;
    }

    try {
      return await apiFetch(ctx, api + path, { method, body, signal, fetcher: method === "GET" ? undefined : fetchMutation });
    } catch (error) {
      if (invalidToken && error instanceof ApiError && error.status === 403) {
        throw new ApiError(t("The security token is invalid or has expired. Reload the page and try again."), 0);
      }
      throw error;
    }
  }

  function render(initial) {
    let settings = initial;
    let pending = null;
    let discovery = null;
    const discoveryStates = preloadStates();
    const storageLabels = new Map([
      ["memory", t("In-process memory")],
      ["disk", t("Disk")],
      ["redis", t("Redis")],
      ["memcached", t("Memcached")],
    ]);

    const card = node("section", "np-card");
    const head = node("div", "np-card__head");
    const cacheState = node("span");
    cacheState.setAttribute("aria-live", "polite");
    head.append(node("h2", "np-card__title", t("Page Cache")), cacheState);
    const cardBody = node("div", "np-card__body");

    const storageSummary = node("dd");
    const lifetimeSummary = node("dd");
    const regenerationSummary = node("dd");
    const summary = node("dl", "total-cache-summary");
    summary.append(summaryRow(t("Storage"), storageSummary), summaryRow(t("Cache lifetime"), lifetimeSummary));
    summary.append(summaryRow(t("Page regeneration"), regenerationSummary));
    cardBody.append(summary);

    const form = node("form");
    form.noValidate = true;
    const fields = node("fieldset", "np-fieldset np-settings");
    const enabled = field("input", "enabled", "enabled");
    const storage = field("select", "storage", "storage", "np-select");
    const storageHelp = node("p", "np-help");
    const lifetime = numberField("lifetimeSeconds", "lifetime", minLifetime, maxLifetime);
    const lifetimeHelp = t("Enter a whole number from 1 to 86,400 seconds.");
    const archives = field("input", "cacheArchives", "cache-archives");
    const exclusions = field("textarea", "excludedPaths", "excluded-paths", "np-textarea");
    exclusions.rows = 4;
    exclusions.spellcheck = false;
    const exclusionsHelp = t("Enter one site path per line, up to 64 rules. Use /exact for one path or /path/* for a directory and its descendants.");
    const preloadEnabled = field("input", "preloadEnabled", "preload-enabled");
    const sitemap = field("input", "sitemapPath", "sitemap-path", "np-input");
    sitemap.type = "text";
    sitemap.required = true;
    sitemap.maxLength = maxSitemapLength;
    sitemap.spellcheck = false;
    const sitemapHelp = t("Enter a site-relative path starting with /, such as /sitemap.xml.");
    const batch = numberField("preloadBatchSize", "preload-batch-size", 1, maxBatchSize);
    const batchHelp = t("Enter a whole number from 1 to 50.");
    const regenerationEnabled = field("input", "regenerationEnabled", "regeneration-enabled");
    regenerationEnabled.id = "tc-regeneration-enabled";
    const regenerationDelay = numberField("regenerationDelaySeconds", "regeneration-delay", 1, maxRegenerationDelay);
    regenerationDelay.id = "tc-regeneration-delay";
    const regenerationReason = node("p", "np-help");
    const regenerationDelayHelp = t("Enter a whole number from 1 to 3,600 seconds.");
    fields.append(
      switchRow(t("Enable page cache"), enabled),
      settingsRow(t("Storage"), storage, storageHelp),
      settingsRow(t("Cache lifetime (seconds)"), lifetime, node("p", "np-help", lifetimeHelp)),
      switchRow(t("Cache archive pages"), archives),
      settingsRow(t("Excluded paths"), exclusions, node("p", "np-help", exclusionsHelp)),
      switchRow(t("Enable scheduled preloading"), preloadEnabled, node("p", "np-help", t("Checks the sitemap every hour when page caching and preloading are available."))),
      settingsRow(t("Sitemap path"), sitemap, node("p", "np-help", sitemapHelp)),
      settingsRow(t("Pages per preload batch"), batch, node("p", "np-help", batchHelp)),
      switchRow(t("Enable page regeneration"), regenerationEnabled, regenerationReason),
      settingsRow(t("Regeneration delay (seconds)"), regenerationDelay, node("p", "np-help", regenerationDelayHelp)),
    );
    const save = button(t("Save settings"), true, "submit");
    const saveBar = node("div", "np-savebar");
    saveBar.append(save);
    const saveStatus = node("div");
    saveStatus.setAttribute("aria-live", "polite");
    form.append(fields, saveBar);
    const permission = node("p", "np-help", t("You do not have permission to change page cache settings."));
    if (isSettings) cardBody.append(form, permission, saveStatus);

    const purge = button(t("Purge page cache"));
    const purgeStatus = node("div");
    purgeStatus.setAttribute("aria-live", "polite");
    const footer = node("div", "np-card__foot total-cache-purge");
    footer.append(purge, purgeStatus);
    card.append(head, cardBody, footer);

    const preloadCard = node("section", "np-card");
    const preloadHead = node("div", "np-card__head");
    preloadHead.append(node("h2", "np-card__title", t("Sitemap preloading")));
    const preloadBody = node("div", "np-card__body");
    const preloadReason = node("p", "np-help");
    preloadReason.id = "total-cache-preload-reason";
    preloadBody.append(node("p", "", t("Queue a sitemap discovery job to find pages for the background preload batches.")), preloadReason);
    const preloadFooter = node("div", "np-card__foot total-cache-preload");
    const preload = button(t("Preload sitemap"));
    preload.id = "total-cache-preload";
    preload.setAttribute("aria-describedby", preloadReason.id);
    const refresh = button(t("Refresh discovery status"));
    refresh.id = "total-cache-preload-refresh";
    const preloadStatus = node("div");
    preloadStatus.id = "total-cache-preload-status";
    preloadStatus.setAttribute("aria-live", "polite");
    preloadFooter.append(preload, refresh, preloadStatus);
    preloadCard.append(preloadHead, preloadBody, preloadFooter);
    pagePanel.replaceChildren(card);
    preloadPanel.replaceChildren(preloadCard);

    function syncAccess() {
      setSettingsAccess("page", settings.canConfigure);
      form.hidden = !settings.canConfigure;
      permission.hidden = settings.canConfigure;
      summary.hidden = isSettings && settings.canConfigure;
      footer.hidden = !settings.canPurge;
      preloadPanel.hidden = !settings.canConfigure;
    }

    function preloadBlockReason() {
      if (!settings.enabled) return t("Enable and save page caching to preload the sitemap.");
      if (!settings.availableStorage.includes(settings.storage)) return t("Choose an available cache storage and save settings to preload the sitemap.");
      if (!settings.preloadAvailable) return t("A trusted site origin must be configured in the deployment to preload the sitemap.");
      return "";
    }

    function syncRegeneration() {
      regenerationEnabled.disabled = !enabled.checked || (!settings.regenerationAvailable && !regenerationEnabled.checked);
      regenerationDelay.disabled = !enabled.checked || !regenerationEnabled.checked || !settings.regenerationAvailable;
      regenerationReason.textContent = !settings.regenerationAvailable
        ? t("A trusted site origin must be configured in the deployment to regenerate pages.")
        : !enabled.checked ? t("Enable page caching to use page regeneration.")
        : t("Visitors can receive an eligible cached page while an editorial update waits for the background refresh.");
    }

    function syncSettings() {
      cacheState.textContent = settings.enabled ? t("Enabled") : t("Disabled");
      cacheState.className = settings.enabled ? "np-badge np-badge--success" : "np-badge";
      lifetimeSummary.textContent = duration(settings.lifetimeSeconds, numberFormat);
      regenerationSummary.textContent = !settings.regenerationEnabled || !settings.enabled ? t("Disabled")
        : settings.regenerationAvailable ? t("Enabled") : t("Unavailable");
      const storageLabel = storageLabels.get(settings.storage) ?? settings.storage;
      storageSummary.textContent = settings.availableStorage.includes(settings.storage)
        ? storageLabel : t("{0} (unavailable)", storageLabel);
      const options = [];
      for (const [key, label] of storageLabels) {
        const available = settings.availableStorage.includes(key);
        const option = node("option", "", available ? label : t("{0} (unavailable)", label));
        option.value = key;
        option.disabled = !available;
        options.push(option);
      }
      storage.replaceChildren(...options);
      storage.value = settings.storage;
      storageHelp.textContent = settings.availableStorage.includes("redis") ? ""
        : t("Redis requires a connection configured in the deployment.");
      enabled.checked = settings.enabled;
      lifetime.value = String(settings.lifetimeSeconds);
      archives.checked = settings.cacheArchives;
      exclusions.value = settings.excludedPaths.join("\n");
      preloadEnabled.checked = settings.preloadEnabled;
      sitemap.value = settings.sitemapPath;
      batch.value = String(settings.preloadBatchSize);
      regenerationEnabled.checked = settings.regenerationEnabled;
      regenerationDelay.value = String(settings.regenerationDelaySeconds);
      syncRegeneration();
      preloadReason.textContent = preloadBlockReason();
      syncAccess();
    }

    function setPending(action) {
      pending = action;
      fields.disabled = action === "save";
      save.disabled = action !== null;
      purge.disabled = action !== null;
      preload.disabled = action !== null || Boolean(preloadBlockReason());
      refresh.hidden = discovery === null;
      refresh.disabled = action !== null;
      save.textContent = action === "save" ? t("Saving…") : t("Save settings");
      purge.textContent = action === "purge" ? t("Purging…") : t("Purge page cache");
      preload.textContent = action === "preload" ? t("Queueing discovery…") : t("Preload sitemap");
      refresh.textContent = action === "refresh" ? t("Refreshing…") : t("Refresh discovery status");
      form.setAttribute("aria-busy", String(action === "save"));
      footer.setAttribute("aria-busy", String(action === "purge"));
      preloadFooter.setAttribute("aria-busy", String(action === "preload" || action === "refresh"));
    }

    if (isSettings) {
      for (const control of [storage, lifetime, exclusions, sitemap, batch, regenerationDelay]) {
        control.addEventListener("input", () => control.removeAttribute("aria-invalid"), { signal });
      }
      enabled.addEventListener("change", syncRegeneration, { signal });
      regenerationEnabled.addEventListener("change", syncRegeneration, { signal });
      form.addEventListener("submit", async (event) => {
        event.preventDefault();
        if (pending || !settings.canConfigure) return;
        const draft = {
          enabled: enabled.checked,
          storage: storage.value,
          lifetimeSeconds: lifetime.valueAsNumber,
          cacheArchives: archives.checked,
          excludedPaths: exclusions.value.split("\n").filter(Boolean),
          preloadEnabled: preloadEnabled.checked,
          sitemapPath: sitemap.value,
          preloadBatchSize: batch.valueAsNumber,
          regenerationEnabled: regenerationEnabled.checked,
          regenerationDelaySeconds: regenerationDelay.disabled ? settings.regenerationDelaySeconds : regenerationDelay.valueAsNumber,
        };
        const invalid = [
          [storage, settings.availableStorage.includes(draft.storage), t("Choose an available cache storage.")],
          [lifetime, inRange(draft.lifetimeSeconds, minLifetime, maxLifetime), lifetimeHelp],
          [exclusions, draft.excludedPaths.length <= maxExclusionCount && draft.excludedPaths.every(isExclusion),
            t("Use up to 64 valid site paths, each no longer than 200 characters. Only an ending /* wildcard is supported.")],
          [sitemap, draft.sitemapPath.length <= maxSitemapLength && isSitePath(draft.sitemapPath), sitemapHelp],
          [batch, inRange(draft.preloadBatchSize, 1, maxBatchSize), batchHelp],
          [regenerationDelay, inRange(draft.regenerationDelaySeconds, 1, maxRegenerationDelay), regenerationDelayHelp],
        ].find(([, valid]) => !valid);
        if (invalid) {
          const [invalidControl, , message] = invalid;
          invalidControl.setAttribute("aria-invalid", "true");
          feedback(saveStatus, message, "danger");
          invalidControl.focus();
          return;
        }
        saveStatus.replaceChildren();
        setPending("save");
        try {
          const saved = assertSettings(await request("/settings", "PUT", draft));
          if (signal.aborted) return;
          settings = saved;
          syncSettings();
          feedback(saveStatus, t("Page cache settings saved."), "success");
        } catch (error) {
          if (!signal.aborted) {
            failure(saveStatus, t("The page cache settings could not be saved."), error);
          }
        } finally {
          if (!signal.aborted) setPending(null);
        }
      }, { signal });
    }

    purge.addEventListener("click", async () => {
      if (pending || !settings.canPurge) return;
      purgeStatus.replaceChildren();
      setPending("purge");
      try {
        await request("/purge", "POST");
        if (!signal.aborted) feedback(purgeStatus, t("All cached pages for this site were purged."), "success");
      } catch (error) {
        if (!signal.aborted) {
          failure(purgeStatus, t("The page cache could not be purged."), error);
        }
      } finally {
        if (!signal.aborted) setPending(null);
      }
    }, { signal });

    async function checkDiscovery(action) {
      const starting = action === "preload";
      if (pending || !settings.canConfigure || (starting ? preloadBlockReason() : discovery === null)) return;
      setPending(action);
      try {
        const job = starting ? await request("/preload", "POST") : await request(`/preload/${discovery}`);
        if (signal.aborted) return;
        if (!Number.isSafeInteger(job?.id) || job.id < 1 || !Object.hasOwn(discoveryStates, job.status)) {
          throw new ApiError(t("The server returned an invalid discovery status."), 0);
        }
        discovery = job.id;
        const tone = job.status === "dead" || job.status === "failed" ? "danger"
          : job.status === "succeeded" ? "success" : "info";
        feedback(preloadStatus, discoveryStates[job.status], tone);
      } catch (error) {
        if (!signal.aborted) {
          const explanation = error.status === 409 ? t("Page caching, its storage, or the trusted site origin is unavailable. Reload the page to check the current settings.")
            : error.status === 404 ? t("The discovery job is no longer available.") : undefined;
          if (!starting && error.status === 404) discovery = null;
          failure(preloadStatus, starting ? t("The sitemap discovery job could not be queued.")
            : t("The discovery status could not be loaded."), error, undefined, explanation);
        }
      } finally {
        if (!signal.aborted) setPending(null);
      }
    }

    preload.addEventListener("click", () => void checkDiscovery("preload"), { signal });
    refresh.addEventListener("click", () => void checkDiscovery("refresh"), { signal });
    syncSettings();
    setPending(null);
  }

  async function load() {
    if (loading || signal.aborted) return;
    loading = true;
    feedback(loadStatus, t("Loading page cache settings…"), "info");
    try {
      const settings = assertSettings(await request("/settings"));
      if (!signal.aborted) render(settings);
    } catch (error) {
      if (!signal.aborted) {
        const retry = button(t("Retry"));
        retry.addEventListener("click", load, { once: true, signal });
        failure(loadStatus, t("The page cache settings could not be loaded."), error, retry);
      }
    } finally {
      loading = false;
    }
  }

  if (isMediaDelivery || isCdn) {
    content.append(resourceDeliveryPanel({ request, signal, isCdn,
      onAccess: (canConfigure) => setSettingsAccess("delivery", canConfigure) }));
  } else if (isMinify || isBrowserCache) {
    content.append(assetDeliveryPanel({ request, signal, isMinify,
      onAccess: (canConfigure) => setSettingsAccess("assets", canConfigure) }));
  } else if (isRegeneration) {
    content.append(regenerationPanel({ request, signal, locale: ctx.locale,
      onAccess: (canConfigure) => setSettingsAccess("regeneration", canConfigure) }));
  } else {
    if (!isObjectCache) content.append(pagePanel);
    content.append(objectCachePanel({
      request,
      signal,
      numberFormat,
      isSettings,
      isObjectCache,
      onAccess: (canConfigure) => setSettingsAccess("object", canConfigure),
    }));
    if (isSettings) {
      content.append(readCachePanel({ request, signal, onAccess: (canConfigure) => setSettingsAccess("read", canConfigure) }));
    }
    if (!isObjectCache) {
      content.append(preloadPanel);
      void load();
    }
  }
  return () => {
    controller.abort();
    host.remove();
  };
}

import { ApiError } from "@netpress/editor-sdk";
import { cdnActions, cdnSettings, validCdnSettings } from "./cdn.js";
import { button, failure, feedback, field, inRange, maxExclusionCount, node, numberField, settingsRow, switchRow, t } from "./shared.js";

const booleans = ["webpEnabled", "avifEnabled", "lazyImages", "lazyBackgrounds", "cdnEnabled", "cdnThemeAssets",
  "cdnPluginAssets", "cdnMedia", "canConfigure", "canPurge", "cdnPurgeAvailable"];

function assertSettings(config) {
  if (!config || !booleans.every((key) => typeof config[key] === "boolean") ||
      !inRange(config.imageQuality, 1, 100) || !inRange(config.lazyEagerCount, 0, 20) ||
      typeof config.imageStorage !== "string" || typeof config.cdnOrigin !== "string" ||
      !Array.isArray(config.availableStorage) || !Array.isArray(config.lazyExclusions) ||
      config.lazyExclusions.some((rule) => typeof rule !== "string") || !validCdnSettings(config)) {
    throw new ApiError(t("The server returned invalid media and CDN settings."), 0);
  }
  return config;
}

function changedFields(values, saved) {
  return Object.fromEntries(Object.entries(values).filter(([key, value]) => Array.isArray(value)
    ? value.length !== saved[key].length || value.some((item, index) => item !== saved[key][index])
    : value !== saved[key]));
}

function group(title) {
  const section = node("fieldset", "np-fieldset np-settings total-cache-delivery-section");
  section.append(node("legend", "", title));
  return section;
}

function invalid(control, message) {
  control.setAttribute("aria-invalid", "true");
  control.focus();
  throw new ApiError(message, 0);
}

function mediaSettings(fields, signal) {
  const conversion = group(t("Image optimization"));
  const webp = field("input", "webpEnabled", "webp-enabled");
  const avif = field("input", "avifEnabled", "avif-enabled");
  const quality = numberField("imageQuality", "image-quality", 1, 100);
  const qualityHelp = t("Enter a whole number from 1 to 100.");
  const storage = field("select", "imageStorage", "image-storage", "np-select");
  const stores = [["memory", t("In-process memory")], ["disk", t("Disk")], ["redis", t("Redis")], ["memcached", t("Memcached")]];
  conversion.append(
    switchRow(t("Generate WebP images"), webp),
    switchRow(t("Generate AVIF images"), avif),
    settingsRow(t("Image quality"), quality, node("p", "np-help", qualityHelp)),
    settingsRow(t("Optimized image storage"), storage),
  );

  const lazyLoading = group(t("Lazy loading"));
  const images = field("input", "lazyImages", "lazy-images");
  const backgrounds = field("input", "lazyBackgrounds", "lazy-backgrounds");
  const eager = numberField("lazyEagerCount", "lazy-eager-count", 0, 20);
  const eagerHelp = t("Enter a whole number from 0 to 20. These items load immediately.");
  const exclusions = field("textarea", "lazyExclusions", "lazy-exclusions", "np-textarea");
  exclusions.rows = 4;
  exclusions.spellcheck = false;
  const exclusionHelp = t("Enter one matching term per line, up to 64 terms of 200 characters each.");
  lazyLoading.append(
    switchRow(t("Lazy-load images"), images, node("p", "np-help", t("Uses the browser’s built-in lazy loading for eligible images."))),
    switchRow(t("Lazy-load inline backgrounds"), backgrounds),
    settingsRow(t("Items to load immediately"), eager, node("p", "np-help", eagerHelp)),
    settingsRow(t("Lazy loading exclusions"), exclusions, node("p", "np-help", exclusionHelp)),
  );
  fields.append(conversion, lazyLoading);
  for (const input of [quality, eager, exclusions]) {
    input.addEventListener("input", () => input.removeAttribute("aria-invalid"), { signal });
  }

  return {
    sync(config) {
      webp.checked = config.webpEnabled;
      avif.checked = config.avifEnabled;
      quality.value = String(config.imageQuality);
      storage.replaceChildren(...stores.map(([key, label]) => {
        const available = config.availableStorage.includes(key);
        const option = node("option", "", available ? label : t("{0} (unavailable)", label));
        option.value = key;
        option.disabled = !available;
        return option;
      }));
      storage.value = config.imageStorage;
      images.checked = config.lazyImages;
      backgrounds.checked = config.lazyBackgrounds;
      eager.value = String(config.lazyEagerCount);
      exclusions.value = config.lazyExclusions.join("\n");
      for (const input of [quality, eager, exclusions]) input.removeAttribute("aria-invalid");
    },
    draft() {
      const terms = exclusions.value.split("\n").map((term) => term.trim()).filter(Boolean);
      if (!inRange(quality.valueAsNumber, 1, 100)) invalid(quality, qualityHelp);
      if (!inRange(eager.valueAsNumber, 0, 20)) invalid(eager, eagerHelp);
      if (terms.length > maxExclusionCount || terms.some((term) => term.length > 200 || /\p{Cc}/u.test(term))) {
        invalid(exclusions, exclusionHelp);
      }
      return {
        webpEnabled: webp.checked, avifEnabled: avif.checked, imageQuality: quality.valueAsNumber, imageStorage: storage.value,
        lazyImages: images.checked, lazyBackgrounds: backgrounds.checked, lazyEagerCount: eager.valueAsNumber, lazyExclusions: terms,
      };
    },
  };
}

export function resourceDeliveryPanel({ request, signal, isCdn, onAccess }) {
  const card = node("section", "np-card");
  const head = node("div", "np-card__head");
  const badge = node("span", "np-badge");
  head.append(node("h2", "np-card__title", isCdn ? t("CDN settings") : t("Image and loading settings")), badge);
  const body = node("div", "np-card__body");
  const form = node("form");
  form.noValidate = true;
  const fields = node("fieldset", "np-fieldset np-settings");
  const controls = isCdn ? cdnSettings(fields, signal) : mediaSettings(fields, signal);
  const save = button(t("Save settings"), true, "submit");
  save.id = `total-cache-${isCdn ? "cdn" : "media-delivery"}-save`;
  const permission = node("p", "np-help", t("You do not have permission to change delivery settings."));
  const saveBar = node("div", "np-savebar");
  saveBar.append(save);
  form.append(fields, saveBar);
  body.append(form, permission);

  const foot = node("div", "np-card__foot total-cache-preload");
  const refresh = button(t("Reload saved settings"));
  refresh.id = "total-cache-delivery-refresh";
  const status = node("div");
  status.id = "total-cache-delivery-status";
  status.setAttribute("aria-live", "polite");
  const cdn = isCdn ? cdnActions({ request, signal, status, run: runAction }) : null;
  const imagePurge = isCdn ? null : button(t("Clear optimized image cache"));
  foot.append(refresh);
  if (cdn) foot.append(cdn.actions);
  if (imagePurge) {
    imagePurge.id = "total-cache-images-purge";
    foot.append(imagePurge);
  }
  foot.append(status);
  card.append(head, body, foot);

  let config = null;
  let pending = null;

  function updateActions(action) {
    pending = action;
    card.setAttribute("aria-busy", String(action !== null));
    form.hidden = !config?.canConfigure;
    permission.hidden = !config || config.canConfigure;
    fields.disabled = save.disabled = refresh.disabled = action !== null;
    cdn?.update(config, action !== null);
    if (imagePurge) {
      imagePurge.hidden = !config?.canPurge;
      imagePurge.disabled = action !== null;
    }
    save.textContent = action === "save" ? t("Saving…") : t("Save settings");
    refresh.textContent = action === "load" ? t("Refreshing…") : t("Reload saved settings");
  }

  async function loadOrSave(action, draft) {
    updateActions(action);
    const saving = action === "save";
    if (saving) status.replaceChildren();
    else feedback(status, t("Loading delivery settings…"), "info");
    try {
      const data = assertSettings(saving ? await request("/delivery", "PUT", draft) : await request("/delivery"));
      if (signal.aborted) return;
      config = data;
      onAccess(config.canConfigure);
      controls.sync(config);
      if (isCdn) {
        const enabled = config.cdnEnabled || Boolean(config.cdnFullSiteProvider);
        badge.className = enabled ? "np-badge np-badge--success" : "np-badge";
        badge.textContent = enabled ? t("Enabled") : t("Disabled");
      }
      if (saving) feedback(status, t("Delivery settings saved."), "success");
      else status.replaceChildren();
    } catch (error) {
      if (!signal.aborted) {
        const detail = saving && isCdn && error.status === 400 ? t("Check the CDN provider connection in the deployment and try again.") : undefined;
        failure(status, saving ? t("The delivery settings could not be saved.") : t("The delivery settings could not be loaded."),
          error, undefined, detail);
      }
    } finally {
      if (!signal.aborted) updateActions(null);
    }
  }

  async function runAction(callback) {
    if (pending || !config || signal.aborted) return;
    updateActions("action");
    status.replaceChildren();
    try {
      await callback();
    } finally {
      if (!signal.aborted) updateActions(null);
    }
  }

  form.addEventListener("submit", (event) => {
    event.preventDefault();
    if (pending || !config?.canConfigure) return;
    try {
      void loadOrSave("save", changedFields(controls.draft(config), config));
    } catch (error) {
      feedback(status, error.message, "danger");
    }
  }, { signal });
  refresh.addEventListener("click", () => { if (!pending) void loadOrSave("load"); }, { signal });
  imagePurge?.addEventListener("click", () => {
    if (!config?.canPurge) return;
    void runAction(async () => {
      try {
        await request("/delivery/images/purge", "POST");
        if (!signal.aborted) feedback(status, t("The optimized image cache was cleared."), "success");
      } catch (error) {
        if (!signal.aborted) failure(status, t("The optimized image cache could not be cleared."), error);
      }
    });
  }, { signal });
  void loadOrSave("load");
  return card;
}

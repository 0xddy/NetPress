// NetPress Web Monitor：开发期浏览器端实时监控（零外部依赖，同时支持后台与前台主题页）。
(() => {
  const MODULE_URL = import.meta.url;
  if (window.__npWebMonitor) {
    if (window.__npWebMonitor.moduleUrl === MODULE_URL) {
      window.__npWebMonitor.refreshFromDom?.();
      return;
    }
    try {
      window.__npWebMonitor.dispose?.();
    } catch {
      // 旧版本清理异常不阻断新版本挂载
    }
  }

  const IGNORED_STORAGE_KEY = "np.web-monitor.ignored-rules";
  const SAFE_QUERY_KEYS = new Set(["tab", "page", "type", "status", "filter", "section", "mode", "view"]);
  const LONG_OP_HEADER = "X-NetPress-Long-Op";
  const MAX_INT64 = 9223372036854775807n;
  const PLUGIN_ID_RE = /^[a-z][a-z0-9-]*(\.[a-z][a-z0-9-]*)+$/;
  const PLUGIN_LONG_ACTIONS = new Set([
    "enable", "disable", "update", "rollback", "restore-bundled",
    "claim-source", "resume", "suspend", "uninstall", "install",
  ]);
  const PLUGIN_LONG_BARE_ACTIONS = new Set([
    "check-updates", "bulk-enable", "bulk-disable", "bulk-update", "bulk-delete",
  ]);
  const THEME_LONG_ACTIONS = new Set([
    "activate", "preview", "delete", "update", "install", "replace",
  ]);
  const HOST_LONG_POST_PATTERNS = [
    /^\/api\/v1\/admin\/plugins\/(?:install|install-from-source|install-from-url|updates\/check)$/,
    /^\/api\/v1\/admin\/plugins\/[^/]+\/(?:update|rollback|restore-bundled|claim-source|resume|suspend|enable|disable)$/,
    /^\/api\/v1\/admin\/themes\/(?:install|install-from-source|install-from-url|updates\/check)$/,
    /^\/api\/v1\/admin\/themes\/install\/[^/]+\/replace$/,
    /^\/api\/v1\/admin\/themes\/[^/]+\/(?:activate|preview|update)$/,
    /^\/api\/v1\/admin\/import\/wxr(?:\/inspect)?$/,
    /^\/api\/v1\/admin\/jobs\/run$/,
    /^\/api\/v1\/media$/,
    /^\/api\/v1\/media\/\d+\/(?:edit|edit-copy|restore)$/,
  ];
  const HOST_LONG_DELETE_PATTERNS = [
    /^\/api\/v1\/admin\/plugins\/[^/]+\/package$/,
    /^\/api\/v1\/admin\/themes\/[^/]+\/package$/,
  ];
  const HOST_LONG_GET_PATHS = new Set([
    "/api/v1/admin/export",
    "/api/v1/admin/audit.csv",
  ]);
  const PLUGIN_LONG_POST_PATTERNS = [
    /^\/api\/netpress\.turbo-cache\/v1\/(?:warm|purge|cdn\/purge)$/,
    /^\/api\/netpress\.mailer\/v1\/test$/,
    /^\/api\/netpress\.redis-cache\/v1\/test$/,
    /^\/api\/netpress\.memcached-cache\/v1\/test$/,
    /^\/api\/netpress\.meilisearch\/v1\/(?:test|rebuild)$/,
    /^\/api\/netpress\.antispam\/v1\/akismet\/verify$/,
    /^\/api\/netpress\.redirection\/v1\/(?:import(?:\/preview)?|export(?:\/preview)?)$/,
    /^\/api\/netpress\.seo-tools\/v1\/import(?:\/preview)?$/,
  ];
  const PLUGIN_LONG_GET_PATHS = new Set([
    "/api/netpress.seo-tools/v1/export",
  ]);
  const MAX_ISSUES = 200;
  const MAX_BREADCRUMBS = 15;
  const BREADCRUMB_WINDOW_MS = 3000;
  const BREADCRUMB_SNAPSHOT_MAX = 5;
  const MAX_RECENT_INPUTS = 32;
  const INPUT_RETENTION_MS = 10000;
  const MAX_RECENT_LOAFS = 8;
  const MAX_RECENT_SLOW_EVENTS = 5;
  // 帧耗时与交互响应时间分开判定。零阻塞短帧（< 100 ms）及完全无阻塞、无脚本/渲染归因的空长帧按 hint 静默记录。
  const LOAF_HINT_LIMIT_MS = 100;
  const MAX_STACK_FRAMES = 8;
  const EXTENSION_PROTOCOL_RE = /^(chrome-extension|moz-extension|safari-web-extension|safari-extension):$/i;
  const SELF_WRAPPER_NAMES = new Set(["npWebMonitorFetch", "npWebMonitorConsoleError"]);
  const SELF_SCRIPT_KEY = (() => {
    try {
      const u = new URL(MODULE_URL, location.href);
      return `${u.origin}${u.pathname}`;
    } catch {
      return "";
    }
  })();
  const SEVERITY_RANK = { hint: 1, warn: 2, error: 3 };
  const chinese = (document.documentElement.lang || "").toLowerCase().startsWith("zh");
  let cachedI18nSource = null;
  let cachedPluginMessages = null;
  const readPluginMessages = (domain) => {
    const raw = document.getElementById("np-i18n")?.textContent ?? null;
    if (raw === cachedI18nSource) return cachedPluginMessages;
    cachedI18nSource = raw;
    cachedPluginMessages = null;
    if (!raw) return null;
    try {
      const parsed = JSON.parse(raw);
      const messages = parsed?.domains?.[domain]?.messages;
      if (messages && typeof messages === "object" && !Array.isArray(messages)) {
        cachedPluginMessages = messages;
      }
    } catch {
      cachedPluginMessages = null;
    }
    return cachedPluginMessages;
  };
  const tr = (zh, en) => {
    const messages = readPluginMessages("netpress.web-monitor");
    if (messages && Object.hasOwn(messages, en) && typeof messages[en] === "string" && messages[en].length > 0) {
      return messages[en];
    }
    return chinese ? zh : en;
  };

  const CAT_LABELS = {
    all: tr("全部", "All"),
    interaction: tr("交互", "Interaction"),
    npui: tr("NPUI 契约", "NPUI"),
    layout: tr("布局与媒体", "Layout"),
    runtime: tr("运行与接口", "Runtime"),
  };

  const SEV_LABELS = {
    error: tr("错误", "Error"),
    warn: tr("警告", "Warn"),
    hint: tr("提示", "Hint"),
  };

  const state = {
    active: false,
    disposed: false,
    mode: "admin",
    flags: new Set(["interactions", "npui", "layout", "runtime"]),
    showBadge: true,
    interactionWarnMs: 100,
    slowRequestMs: 800,
    issues: [],
    byKey: new Map(),
    ignoredRules: loadIgnoredRules(),
    filterCategory: "all",
    currentPageOnly: true,
    drawerOpen: false,
    batchDepth: 0,
    mutationSeq: 0,
    fetchSeq: 0,
    activitySeq: 0,
    lastUserInputAt: 0,
    lastClickLabel: null,
    lastClickLabelAt: 0,
    lastLabelForwardedControl: null,
    lastLabelForwardedAt: 0,
    generation: 0,
    sampleSeq: 0,
    hasActivatedOnce: false,
    activatedAt: 0,
    epochMinStartTime: 0,
    longFrameMode: "none",
    recentInputs: [],
    breadcrumbs: new Array(MAX_BREADCRUMBS),
    breadcrumbHead: 0,
    breadcrumbCount: 0,
    recentLoafs: [],
    recentSlowEvents: [],
    routeHistory: [],
    dialogOpenState: new WeakMap(),
    lastRecordedRoute: "",
    scanTimer: 0,
    toastTimer: 0,
    pendingDeadTimers: new Set(),
    supportsEventTiming: false,
    activeAbort: null,
    navAbort: null,
    mutationObserver: null,
    perfObservers: [],
    origFetch: null,
    wrappedFetch: null,
    origConsoleError: null,
    wrappedConsoleError: null,
    ui: null,
  };

  function loadIgnoredRules() {
    try {
      const raw = sessionStorage.getItem(IGNORED_STORAGE_KEY);
      if (!raw) return new Set();
      const list = JSON.parse(raw);
      return Array.isArray(list) ? new Set(list.filter((x) => typeof x === "string")) : new Set();
    } catch {
      return new Set();
    }
  }

  function saveIgnoredRules() {
    try {
      sessionStorage.setItem(IGNORED_STORAGE_KEY, JSON.stringify([...state.ignoredRules]));
    } catch {
      // 隐私模式或存储受限时静默忽略
    }
  }

  function readConfigFromDom() {
    const marker = document.querySelector("script[data-np-wm], [data-np-wm]");
    if (!marker) return false;
    const mode = marker.getAttribute("data-np-wm") || "admin";
    const flagsRaw = marker.getAttribute("data-np-wm-flags") ?? "interactions,npui,layout,runtime";
    const badgeRaw = marker.getAttribute("data-np-wm-badge");
    const intMs = Number(marker.getAttribute("data-np-wm-interaction-ms"));
    const slowMs = Number(marker.getAttribute("data-np-wm-slow-ms"));

    state.mode = mode === "frontend" ? "frontend" : "admin";
    state.flags = new Set(flagsRaw.split(",").map((s) => s.trim()).filter(Boolean));
    state.showBadge = badgeRaw !== "0";
    if (Number.isFinite(intMs) && intMs >= 30 && intMs <= 2000) state.interactionWarnMs = intMs;
    if (Number.isFinite(slowMs) && slowMs >= 100 && slowMs <= 10000) state.slowRequestMs = slowMs;
    return true;
  }

  function filterSafeQuery(searchParams) {
    const kept = new URLSearchParams();
    for (const [k, v] of searchParams.entries()) {
      if (SAFE_QUERY_KEYS.has(k.toLowerCase())) {
        kept.append(k, v.slice(0, 64));
      }
    }
    return kept.toString();
  }

  /** 清洗 URL：仅保留路径与白名单诊断参数，防止令牌/重置码/密钥进入报告与复制内容。 */
  function sanitizeUrl(raw, includeOriginForExternal = false) {
    try {
      const u = new URL(raw, document.baseURI || location.href);
      const qs = filterSafeQuery(u.searchParams);
      const pathAndQuery = qs ? `${u.pathname}?${qs}` : u.pathname;
      if (includeOriginForExternal && u.origin !== location.origin) {
        return `${u.origin}${pathAndQuery}`;
      }
      return pathAndQuery;
    } catch {
      return typeof raw === "string" ? raw.split(/[?#]/, 1)[0].slice(0, 160) : "(unknown)";
    }
  }

  function formatSourceUrl(raw) {
    if (typeof raw !== "string" || !raw.trim()) return "";
    const trimmed = raw.trim();
    try {
      const u = new URL(trimmed, document.baseURI || location.href);
      if (EXTENSION_PROTOCOL_RE.test(u.protocol)) {
        const qs = filterSafeQuery(u.searchParams);
        const path = u.pathname || "/";
        return `extension:${u.host || "unknown"}${qs ? `${path}?${qs}` : path}`;
      }
      if (u.protocol === "blob:") return "blob:(inline)";
      if (u.protocol === "data:") return "data:(inline)";
      if (u.protocol === "javascript:") return "javascript:(inline)";
      if (u.protocol !== "http:" && u.protocol !== "https:") {
        return `${u.protocol.replace(/:$/, "")}:(other)`;
      }
      return sanitizeUrl(u.href, true);
    } catch {
      return trimmed.split(/[?#]/, 1)[0].trim().slice(0, 160);
    }
  }

  function isExtensionUrl(raw) {
    if (typeof raw !== "string" || !raw.trim()) return false;
    try {
      return EXTENSION_PROTOCOL_RE.test(new URL(raw.trim(), document.baseURI || location.href).protocol);
    } catch {
      return /^(?:chrome|moz|safari(?:-web)?)-extension:/i.test(raw.trim());
    }
  }

  function isSelfScriptUrl(raw) {
    if (!SELF_SCRIPT_KEY || typeof raw !== "string" || !raw.trim()) return false;
    try {
      const u = new URL(raw.trim(), document.baseURI || location.href);
      return `${u.origin}${u.pathname}` === SELF_SCRIPT_KEY;
    } catch {
      return false;
    }
  }

  function sanitizeUrlsInText(text) {
    if (typeof text !== "string" || !text) return "";
    let out = text.replace(
      /(?:https?|chrome-extension|moz-extension|safari-web-extension|safari-extension):\/\/[^\s)'"`<>]+/gi,
      (match) => {
        const trailing = match.match(/[.,;:!?]+$/)?.[0] || "";
        const core = trailing ? match.slice(0, -trailing.length) : match;
        return `${formatSourceUrl(core) || "(url)"}${trailing}`;
      },
    );
    out = out.replace(/(^|[\s("'=:[,`])(\/[^\s?#)'"`<>]*\?[^\s)'"`<>]+)/g, (_, prefix, relUrl) => {
      const trailing = relUrl.match(/[.,;:!?]+$/)?.[0] || "";
      const core = trailing ? relUrl.slice(0, -trailing.length) : relUrl;
      return `${prefix}${formatSourceUrl(core) || "/"}${trailing}`;
    });
    out = out.replace(/(^|[\s("'=:[,`])(\?[a-z0-9_.-]+=[^\s)'"`<>]+)/gi, (_, prefix, rawQuery) => {
      const trailing = rawQuery.match(/[.,;:!?]+$/)?.[0] || "";
      const core = trailing ? rawQuery.slice(0, -trailing.length) : rawQuery;
      const qs = filterSafeQuery(new URLSearchParams(core));
      return `${prefix}${qs ? `?${qs}` : ""}${trailing}`;
    });
    return out;
  }

  function sanitizeInvoker(invoker, invokerType) {
    if (typeof invoker !== "string" || !invoker.trim()) return "";
    const trimmed = invoker.trim();
    if (
      invokerType === "classic-script"
      || invokerType === "module-script"
      || /^(https?:|\/|(?:chrome|moz|safari(?:-web)?)-extension:|blob:|data:)/i.test(trimmed)
    ) {
      return formatSourceUrl(trimmed);
    }
    const stripped = trimmed.replace(/\[[^\]]*=[^\]]*\]/g, "");
    return sanitizeUrlsInText(stripped).replace(/\s+/g, " ").trim().slice(0, 120);
  }

  function sanitizeMarkdownCode(text) {
    if (typeof text !== "string") return "";
    return text.replace(/[\r\n]+/g, " ").replace(/\s+/g, " ").replace(/`/g, "'").trim();
  }

  function sanitizeMarkdownText(text) {
    if (typeof text !== "string") return "";
    return sanitizeUrlsInText(text)
      .replace(/[\r\n]+/g, " ")
      .replace(/\s+/g, " ")
      .replace(/`/g, "'")
      .replace(/([\[\]<>])/g, "\\$1")
      .trim();
  }

  function resolveUrl(raw) {
    if (typeof raw !== "string") return null;
    try {
      return new URL(raw, document.baseURI || location.href);
    } catch {
      return null;
    }
  }

  function normalizeLowerPath(pathname) {
    if (typeof pathname !== "string" || pathname.length === 0) return "/";
    const trimmed = pathname.length > 1 ? pathname.replace(/\/+$/, "") || "/" : pathname;
    return trimmed.toLowerCase();
  }

  function isSelfMonitorUrl(parsedUrl) {
    if (!parsedUrl || parsedUrl.origin !== location.origin) return false;
    const lowerPath = normalizeLowerPath(parsedUrl.pathname);
    return lowerPath === "/api/netpress.web-monitor" || lowerPath.startsWith("/api/netpress.web-monitor/");
  }

  function isObjectLike(value) {
    return value != null && (typeof value === "object" || typeof value === "function");
  }

  function inspectProperty(obj, key) {
    let cur = obj;
    const seen = new Set();
    for (let depth = 0; isObjectLike(cur) && cur !== Object.prototype && cur !== Function.prototype; depth++) {
      if (depth >= 16 || seen.has(cur)) {
        return { found: false, accessor: false, incomplete: true, value: undefined };
      }
      seen.add(cur);
      const desc = Object.getOwnPropertyDescriptor(cur, key);
      if (desc) {
        return "value" in desc
          ? { found: true, accessor: false, incomplete: false, value: desc.value }
          : { found: true, accessor: true, incomplete: false, value: undefined };
      }
      cur = Object.getPrototypeOf(cur);
    }
    return { found: false, accessor: false, incomplete: false, value: undefined };
  }

  function readUrlHref(value) {
    if (!isObjectLike(value) || typeof URL === "undefined") return null;
    try {
      const desc = Object.getOwnPropertyDescriptor(URL.prototype, "href");
      const href = desc && typeof desc.get === "function" ? desc.get.call(value) : null;
      return typeof href === "string" ? href : null;
    } catch {
      return null;
    }
  }

  function readRequestProperty(req, prop) {
    if (!isObjectLike(req) || typeof Request === "undefined") return undefined;
    try {
      const desc = Object.getOwnPropertyDescriptor(Request.prototype, prop);
      return desc && typeof desc.get === "function" ? desc.get.call(req) : undefined;
    } catch {
      return undefined;
    }
  }

  function readNativeHeader(headers, name) {
    if (!isObjectLike(headers) || typeof Headers === "undefined") return null;
    try {
      return Headers.prototype.get.call(headers, name);
    } catch {
      return null;
    }
  }

  function isNativeBlob(value) {
    if (!isObjectLike(value) || typeof Blob === "undefined") return false;
    try {
      const desc = Object.getOwnPropertyDescriptor(Blob.prototype, "size");
      return Boolean(desc && typeof desc.get === "function" && typeof desc.get.call(value) === "number");
    } catch {
      return false;
    }
  }

  function readNativeBlobSize(value) {
    if (!isObjectLike(value) || typeof Blob === "undefined") return 0;
    try {
      const desc = Object.getOwnPropertyDescriptor(Blob.prototype, "size");
      const size = desc && typeof desc.get === "function" ? desc.get.call(value) : 0;
      return typeof size === "number" && size > 0 ? size : 0;
    } catch {
      return 0;
    }
  }

  function readNativeFileName(value) {
    if (!isObjectLike(value) || typeof File === "undefined") return "";
    try {
      const desc = Object.getOwnPropertyDescriptor(File.prototype, "name");
      const name = desc && typeof desc.get === "function" ? desc.get.call(value) : "";
      return typeof name === "string" ? name : "";
    } catch {
      return "";
    }
  }

  function isPositiveInt64(raw) {
    if (typeof raw !== "string") return false;
    const trimmed = raw.trim();
    if (!/^\+?[0-9]+$/.test(trimmed)) return false;
    try {
      const parsed = BigInt(trimmed);
      return parsed > 0n && parsed <= MAX_INT64;
    } catch {
      return false;
    }
  }

  function isValidPluginId(raw) {
    if (typeof raw !== "string") return false;
    const trimmed = raw.trim();
    return trimmed.length > 0 && trimmed.length <= 100 && PLUGIN_ID_RE.test(trimmed);
  }

  function collectCaseInsensitiveValues(entries, targetLower) {
    const out = [];
    for (const [key, value] of entries) {
      if (typeof value === "string" && String(key).toLowerCase() === targetLower) {
        out.push(value);
      }
    }
    return out;
  }

  function hasNonEmptyBlob(entries, targetLower) {
    for (const [key, value] of entries) {
      if (String(key).toLowerCase() === targetLower && readNativeBlobSize(value) > 0) {
        return true;
      }
    }
    return false;
  }

  function hasFirstNonEmptyArchive(entries, targetLower) {
    for (const [key, value] of entries) {
      if (String(key).toLowerCase() !== targetLower || !isNativeBlob(value)) continue;
      if (readNativeBlobSize(value) <= 0) return false;
      const lowerName = readNativeFileName(value).toLowerCase();
      return lowerName.endsWith(".zip") || lowerName.endsWith(".nupkg");
    }
    return false;
  }

  function readFormEntries(init) {
    const bodyProp = inspectProperty(init, "body");
    if (!bodyProp.found || bodyProp.accessor || !isObjectLike(bodyProp.value)) return null;
    const body = bodyProp.value;
    if (typeof FormData !== "undefined") {
      try {
        return Array.from(FormData.prototype.entries.call(body));
      } catch {
        // 非原生 FormData 实例
      }
    }
    if (typeof URLSearchParams !== "undefined") {
      try {
        return Array.from(URLSearchParams.prototype.entries.call(body));
      } catch {
        // 非原生 URLSearchParams 实例
      }
    }
    return null;
  }

  function splitColonAction(raw) {
    const colon = raw.indexOf(":");
    if (colon < 0) return { verb: raw, id: "", hasColon: false };
    return { verb: raw.slice(0, colon), id: raw.slice(colon + 1).trim(), hasColon: true };
  }

  function matchMultiplexedAdminAction(lowerPath, init) {
    if (lowerPath !== "/admin/_actions/plugins"
      && lowerPath !== "/admin/_actions/themes"
      && lowerPath !== "/admin/_actions/media"
      && lowerPath !== "/api/v1/admin/theme-fonts") {
      return null;
    }

    const entries = readFormEntries(init);
    if (!entries) return false;
    const values = collectCaseInsensitiveValues(entries, "action");

    if (lowerPath === "/admin/_actions/plugins") {
      if (values.length !== 1) return false;
      const { verb, id, hasColon } = splitColonAction(values[0]);
      if (hasColon) return isValidPluginId(id) && PLUGIN_LONG_ACTIONS.has(verb);
      if (verb === "check-updates") return true;
      return PLUGIN_LONG_BARE_ACTIONS.has(verb) && collectCaseInsensitiveValues(entries, "ids").some(isValidPluginId);
    }

    if (lowerPath === "/admin/_actions/themes") {
      if (values.length !== 1) return false;
      const { verb, id, hasColon } = splitColonAction(values[0]);
      if (hasColon) return id.length > 0 && THEME_LONG_ACTIONS.has(verb);
      return verb === "install" && hasFirstNonEmptyArchive(entries, "themezip");
    }

    if (lowerPath === "/admin/_actions/media") {
      let last = "";
      for (const value of values) {
        if (value.length > 0) last = value;
      }
      if (last === "upload") return hasNonEmptyBlob(entries, "file");
      if (last === "delete") return collectCaseInsensitiveValues(entries, "ids").some(isPositiveInt64);
      return false;
    }

    if (lowerPath === "/api/v1/admin/theme-fonts") {
      return values.length === 1 && values[0] === "upload";
    }

    return null;
  }

  function isBuiltInLongOpRequest(method, parsedUrl, init) {
    if (!parsedUrl || parsedUrl.origin !== location.origin) return false;
    const lowerPath = normalizeLowerPath(parsedUrl.pathname);

    if (method === "POST") {
      const multi = matchMultiplexedAdminAction(lowerPath, init);
      if (multi !== null) return multi;

      if (lowerPath === "/api/v1/admin/search/rebuild") {
        const asyncFlag = collectCaseInsensitiveValues(URLSearchParams.prototype.entries.call(parsedUrl.searchParams), "async")
          .filter((v) => v.length > 0)
          .join(",")
          .toLowerCase();
        return asyncFlag !== "true";
      }

      if (HOST_LONG_POST_PATTERNS.some((pattern) => pattern.test(lowerPath))) return true;
      return PLUGIN_LONG_POST_PATTERNS.some((pattern) => pattern.test(lowerPath));
    }

    if (method === "DELETE") {
      return HOST_LONG_DELETE_PATTERNS.some((pattern) => pattern.test(lowerPath));
    }

    if (method === "GET") {
      return HOST_LONG_GET_PATHS.has(lowerPath) || PLUGIN_LONG_GET_PATHS.has(lowerPath);
    }

    return false;
  }

  function isSameOriginFinalResponse(response) {
    if (!response || response.type === "opaque" || response.type === "opaqueredirect") {
      return false;
    }
    if (!(typeof response.status === "number" && response.status >= 200 && response.status < 400)) {
      return false;
    }
    if (typeof response.url !== "string" || response.url.length === 0) {
      return false;
    }
    const finalUrl = resolveUrl(response.url);
    return finalUrl !== null && finalUrl.origin === location.origin;
  }

  /** 双层长操作识别（仅同源非空 URL 且状态码 2xx/3xx 有效）：Layer 1 仅严格 "1" 豁免，任意其他已存在头值（含 "0" 或非法值）均否决并覆盖兜底；仅缺失响应头且未跟随重定向时回退 Layer 2。 */
  function isExemptLongOperation(response, isSameOriginRequest, fallbackMatched) {
    if (!isSameOriginRequest || !isSameOriginFinalResponse(response)) return false;
    const marker = readNativeHeader(response.headers, LONG_OP_HEADER);
    if (marker === "1") return true;
    if (marker !== null) return false;
    return response.redirected === false && Boolean(fallbackMatched);
  }

  function currentRoute() {
    return sanitizeUrl(location.href, false);
  }

  function isIgnoredNode(node) {
    if (!node) return true;
    const el = node instanceof Element ? node : node.parentElement;
    if (!el) return true;
    return el.id === "np-web-monitor-root" || Boolean(el.closest("[data-np-wm-ignore], [data-np-probe-ignore]"));
  }

  function isInsideEditor(el) {
    return Boolean(el.closest("[data-np-editor], .npe-app, .ProseMirror, [contenteditable='true']"));
  }

  function isVisible(el) {
    if (!(el instanceof Element) || !el.isConnected) return false;
    if (el.hasAttribute("hidden") || el.closest("[hidden], template, defs")) return false;
    const style = getComputedStyle(el);
    if (style.display === "none" || style.visibility === "hidden" || parseFloat(style.opacity) === 0) return false;
    const rect = el.getBoundingClientRect();
    return rect.width > 0 && rect.height > 0;
  }

  function isSensitiveTextTarget(el) {
    if (!(el instanceof Element)) return true;
    const tag = el.tagName;
    if (tag === "INPUT" || tag === "TEXTAREA" || tag === "SELECT") return true;
    if (el instanceof HTMLElement && el.isContentEditable) return true;
    if (isInsideEditor(el)) return true;
    if (el.querySelector('input[type="password"], [contenteditable="true"]')) return true;
    return false;
  }

  function extractSafeElementText(el) {
    if (isSensitiveTextTarget(el)) return "";
    if (!el.querySelector("input, textarea, select")) {
      return sanitizeUrlsInText((el.textContent || "").trim().replace(/\s+/g, " ")).slice(0, 24);
    }
    let out = "";
    const walker = document.createTreeWalker(el, NodeFilter.SHOW_TEXT);
    let node;
    while ((node = walker.nextNode())) {
      const parent = node.parentElement;
      if (parent && parent.closest("input, textarea, select, [contenteditable='true']")) continue;
      out += ` ${node.nodeValue || ""}`;
      if (out.length >= 64) break;
    }
    return sanitizeUrlsInText(out.trim().replace(/\s+/g, " ")).slice(0, 24);
  }

  function describeElement(el, includeText = true) {
    if (!(el instanceof Element)) return "";
    const tag = el.tagName.toLowerCase();
    if (el.id) return `${tag}#${el.id}`;
    const classes = [...el.classList].filter((c) => !c.startsWith("is-")).slice(0, 2);
    const cls = classes.length > 0 ? `.${classes.join(".")}` : "";
    const typeAttr = tag === "input" ? el.getAttribute("type") : null;
    const typePart = typeAttr ? `[type="${typeAttr.toLowerCase()}"]` : "";
    const nameAttr = el.getAttribute("name");
    const namePart = nameAttr ? `[name="${nameAttr}"]` : "";
    const text = includeText && !namePart ? extractSafeElementText(el) : "";
    const textPart = text ? `("${text}")` : "";
    return `${tag}${cls}${typePart}${namePart}${textPart}`;
  }

  function describeBreadcrumbTarget(el) {
    if (!(el instanceof Element)) return "";
    const actionTarget = el.closest('button, [role="button"], [role="tab"], [role="menuitem"], summary, label');
    if (actionTarget) return describeElement(actionTarget, true);
    const structural = el.closest('a, input, select, textarea, dialog') || el;
    return describeElement(structural, false);
  }

  function recordUserInput(ts = performance.now()) {
    state.lastUserInputAt = ts;
    state.recentInputs.push(ts);
    const cutoff = ts - INPUT_RETENTION_MS;
    while (state.recentInputs.length > MAX_RECENT_INPUTS || (state.recentInputs.length > 1 && state.recentInputs[0] < cutoff)) {
      state.recentInputs.shift();
    }
  }

  function hasInputInWindow(start, end) {
    for (let i = state.recentInputs.length - 1; i >= 0; i -= 1) {
      const t = state.recentInputs[i];
      if (t > start - 600 && t <= end) return true;
    }
    return false;
  }

  function pushBreadcrumb(type, summary, at = performance.now()) {
    if (!state.active || (!hasFlag("interactions") && !hasFlag("runtime"))) return;
    const clean = sanitizeUrlsInText(String(summary || "").replace(/\s+/g, " ").trim()).slice(0, 140);
    if (!clean) return;
    state.breadcrumbs[state.breadcrumbHead] = { at, type, summary: clean };
    state.breadcrumbHead = (state.breadcrumbHead + 1) % MAX_BREADCRUMBS;
    if (state.breadcrumbCount < MAX_BREADCRUMBS) {
      state.breadcrumbCount += 1;
    }
  }

  function clearBreadcrumbs() {
    state.breadcrumbs = new Array(MAX_BREADCRUMBS);
    state.breadcrumbHead = 0;
    state.breadcrumbCount = 0;
    state.recentInputs = [];
    state.recentLoafs = [];
    state.recentSlowEvents = [];
    state.dialogOpenState = new WeakMap();
    state.lastUserInputAt = 0;
  }

  function readAllBreadcrumbs() {
    const count = state.breadcrumbCount;
    if (count === 0) return [];
    const start = (state.breadcrumbHead - count + MAX_BREADCRUMBS) % MAX_BREADCRUMBS;
    const out = [];
    for (let i = 0; i < count; i += 1) {
      const item = state.breadcrumbs[(start + i) % MAX_BREADCRUMBS];
      if (item) out.push({ at: Math.round(item.at), type: item.type, summary: item.summary });
    }
    return out;
  }

  function snapshotBreadcrumbs(eventAt, windowMs = BREADCRUMB_WINDOW_MS, maxCount = BREADCRUMB_SNAPSHOT_MAX) {
    const count = state.breadcrumbCount;
    if (count === 0) return [];
    const anchor = Number.isFinite(eventAt) ? eventAt : performance.now();
    const minAt = anchor - windowMs;
    const maxAt = anchor;
    const start = (state.breadcrumbHead - count + MAX_BREADCRUMBS) % MAX_BREADCRUMBS;
    const matches = [];
    for (let i = 0; i < count; i += 1) {
      const entry = state.breadcrumbs[(start + i) % MAX_BREADCRUMBS];
      if (!entry) continue;
      if (entry.at >= minAt && entry.at <= maxAt) {
        matches.push(entry);
      }
    }
    const slice = matches.length > maxCount ? matches.slice(matches.length - maxCount) : matches;
    return slice.map((entry) => {
      const deltaMs = Math.min(0, Math.round(entry.at - anchor));
      const prefix = deltaMs < 0 ? `${deltaMs}ms` : "0ms";
      return `${prefix} ${entry.summary}`;
    });
  }

  function recordRouteEpoch(route, startTime) {
    state.routeHistory.push({ startTime, route });
    if (state.routeHistory.length > 8) {
      state.routeHistory.shift();
    }
  }

  function routeForTimestamp(ts) {
    for (let i = state.routeHistory.length - 1; i >= 0; i -= 1) {
      if (state.routeHistory[i].startTime <= ts) {
        return state.routeHistory[i].route;
      }
    }
    return state.routeHistory[0]?.route || currentRoute();
  }

  function splitUrlAndLocation(locationStr) {
    const trimmed = String(locationStr || "").trim();
    if (!trimmed) return null;
    const match = trimmed.match(/^(.*?):(\d+)(?::(\d+))?$/);
    if (!match) return null;
    const rawUrl = match[1].trim();
    if (!rawUrl) return null;
    return {
      rawUrl,
      line: match[2],
      col: match[3] || "",
    };
  }

  function parseStackLine(rawLine) {
    const line = String(rawLine || "").trim();
    if (!line) return null;

    let fnName = "";
    let locationStr = "";
    if (line.startsWith("at ")) {
      let body = line.slice(3).trim();
      let isAsync = false;
      if (body.startsWith("async ")) {
        isAsync = true;
        body = body.slice(6).trim();
      }
      if (body.endsWith(")")) {
        const openIdx = body.lastIndexOf(" (");
        if (openIdx > 0) {
          fnName = body.slice(0, openIdx).trim();
          locationStr = body.slice(openIdx + 2, -1).trim();
        } else {
          locationStr = body;
        }
      } else {
        locationStr = body;
      }
      if (isAsync && fnName) {
        fnName = `async ${fnName}`;
      }
    } else {
      const atIdx = line.indexOf("@");
      if (atIdx >= 0) {
        fnName = line.slice(0, atIdx).trim();
        locationStr = line.slice(atIdx + 1).trim();
      } else {
        return null;
      }
    }

    const parsed = splitUrlAndLocation(locationStr);
    if (!parsed) return null;
    const cleanFn = fnName.replace(/^(?:async|new)\s+/, "").trim();
    if (isSelfScriptUrl(parsed.rawUrl) || SELF_WRAPPER_NAMES.has(cleanFn)) {
      return null;
    }

    const safeUrl = formatSourceUrl(parsed.rawUrl);
    if (!safeUrl) return null;
    const safeFn = fnName ? sanitizeUrlsInText(fnName).slice(0, 80) : "";
    const loc = parsed.col ? `${safeUrl}:${parsed.line}:${parsed.col}` : `${safeUrl}:${parsed.line}`;
    const formatted = safeFn ? `at ${safeFn} (${loc})` : `at ${loc}`;
    return formatted.slice(0, 220);
  }

  function formatStack(errorOrStack, maxFrames = MAX_STACK_FRAMES) {
    const raw = typeof errorOrStack === "string"
      ? errorOrStack
      : (errorOrStack && typeof errorOrStack.stack === "string" ? errorOrStack.stack : "");
    if (!raw) return [];
    const frames = [];
    for (const line of raw.split(/\r?\n/)) {
      const frame = parseStackLine(line);
      if (!frame) continue;
      frames.push(frame);
      if (frames.length >= maxFrames) break;
    }
    return frames;
  }

  function captureSyntheticStack(maxFrames = MAX_STACK_FRAMES) {
    try {
      const err = new Error();
      const lines = typeof err.stack === "string" ? err.stack.split(/\r?\n/) : [];
      const frames = [];
      for (const line of lines) {
        const parsed = parseStackLine(line);
        if (!parsed) continue;
        if (parsed.includes("captureSyntheticStack (")) continue;
        frames.push(parsed);
        if (frames.length >= maxFrames) break;
      }
      return frames;
    } catch {
      return [];
    }
  }

  function cloneContext(ctx) {
    if (!ctx || typeof ctx !== "object") return null;
    const cloned = { kind: ctx.kind };
    if (typeof ctx.nearInput === "boolean") cloned.nearInput = ctx.nearInput;
    if (ctx.stackSource) cloned.stackSource = ctx.stackSource;
    if (ctx.breakdown && typeof ctx.breakdown === "object") {
      cloned.breakdown = { ...ctx.breakdown };
    }
    if (Array.isArray(ctx.scripts) && ctx.scripts.length > 0) {
      cloned.scripts = ctx.scripts.map((s) => ({ ...s }));
    }
    if (Array.isArray(ctx.stack) && ctx.stack.length > 0) {
      cloned.stack = [...ctx.stack];
    }
    if (Array.isArray(ctx.breadcrumbs) && ctx.breadcrumbs.length > 0) {
      cloned.breadcrumbs = [...ctx.breadcrumbs];
    }
    return cloned;
  }

  function buildDiagnosticContext(parts) {
    if (!parts || !parts.kind) return null;
    const ctx = { kind: parts.kind };
    if (typeof parts.nearInput === "boolean") ctx.nearInput = parts.nearInput;
    if (parts.stackSource) ctx.stackSource = parts.stackSource;
    if (parts.breakdown) ctx.breakdown = parts.breakdown;
    if (Array.isArray(parts.scripts) && parts.scripts.length > 0) ctx.scripts = parts.scripts;
    if (Array.isArray(parts.stack) && parts.stack.length > 0) ctx.stack = parts.stack;
    if (Array.isArray(parts.breadcrumbs) && parts.breadcrumbs.length > 0) ctx.breadcrumbs = parts.breadcrumbs;
    return ctx;
  }

  function hasDiagnosticContent(ctx) {
    if (!ctx) return false;
    return Boolean(
      ctx.breakdown
      || (Array.isArray(ctx.scripts) && ctx.scripts.length > 0)
      || (Array.isArray(ctx.stack) && ctx.stack.length > 0)
      || (Array.isArray(ctx.breadcrumbs) && ctx.breadcrumbs.length > 0),
    );
  }

  function selectTimingSample(issue, sample) {
    // 同一脚本可能既有零阻塞长帧，也有更短但确实阻塞的长帧。整组字段必须来自同一个样本。
    const rank = SEVERITY_RANK[sample.severity] - SEVERITY_RANK[issue.severity];
    if (rank < 0 || (rank === 0 && sample.durationMs < issue.sampleDurationMs)) return;
    issue.sampleDurationMs = sample.durationMs;
    issue.severity = sample.severity;
    issue.message = sample.message;
    issue.detail = sample.detail || "";
    issue.context = sample.context || null;
    issue.activeSampleId = sample.sampleId || 0;
    if (sample.element instanceof Element && sample.element.isConnected) issue.elementRef = new WeakRef(sample.element);
  }

  function reportIssue(sample) {
    const {
      ruleId, category, severity, message, detail = "", element = null, dedupeKey = "",
      live = false, route = "", durationMs = null, sampleId = 0, context = null,
    } = sample;
    if (!state.active || state.ignoredRules.has(ruleId)) return null;
    const resolvedRoute = route || currentRoute();
    const selector = element instanceof Element ? describeElement(element) : "";
    const key = dedupeKey || `${ruleId}|${resolvedRoute}|${selector || message}`;
    const now = Date.now();
    const existing = state.byKey.get(key);

    if (existing) {
      existing.count += 1;
      existing.lastAt = now;
      if (Number.isFinite(durationMs)) {
        selectTimingSample(existing, sample);
      } else {
        if ((SEVERITY_RANK[severity] || 0) > (SEVERITY_RANK[existing.severity] || 0)) {
          existing.severity = severity;
        }
        if (message && !existing.message) existing.message = message;
        if (detail) existing.detail = detail;
        if (context) existing.context = context;
        if (element instanceof Element && element.isConnected) existing.elementRef = new WeakRef(element);
      }
      if (state.batchDepth === 0) renderUi();
      if (live && severity !== "hint") showToast(existing);
      return existing;
    }

    const issue = {
      id: `${now}-${Math.random().toString(36).slice(2, 7)}`,
      key,
      ruleId,
      category,
      severity,
      message,
      detail,
      route: resolvedRoute,
      selector,
      count: 1,
      firstAt: now,
      lastAt: now,
      sampleDurationMs: Number.isFinite(durationMs) ? durationMs : null,
      activeSampleId: sampleId || 0,
      context: context || null,
      contextOpen: false,
      elementRef: element instanceof Element ? new WeakRef(element) : null,
    };

    state.byKey.set(key, issue);
    state.issues.unshift(issue);
    while (state.issues.length > MAX_ISSUES) {
      const removed = state.issues.pop();
      if (removed) state.byKey.delete(removed.key);
    }

    if (state.batchDepth === 0) renderUi();
    if (live && (severity === "error" || severity === "warn")) {
      pulseCapsule();
      showToast(issue);
    }
    return issue;
  }

  function hasFlag(name) {
    return state.flags.has(name);
  }

  // ──────────────────────── 1. 批量节流扫描（NPUI 契约 + 布局与媒体） ────────────────────────

  function scanDom() {
    if (!state.active || !document.body) return;
    state.batchDepth += 1;
    try {
      if (hasFlag("npui") && state.mode === "admin") {
        scanNpuiContracts();
      }
      if (hasFlag("layout")) {
        scanLayoutAndMedia();
      }
      if (hasFlag("interactions")) {
        scanDisabledCursors();
      }
    } finally {
      state.batchDepth -= 1;
    }
    if (state.batchDepth === 0) {
      renderUi();
    }
  }

  function scheduleScan(delay = 250) {
    if (!state.active) return;
    if (state.scanTimer) clearTimeout(state.scanTimer);
    state.scanTimer = window.setTimeout(() => {
      state.scanTimer = 0;
      if (!state.active) return;
      if (typeof window.requestIdleCallback === "function") {
        window.requestIdleCallback(() => scanDom(), { timeout: 600 });
      } else {
        scanDom();
      }
    }, delay);
  }

  function isCustomUiDeclared(el) {
    return Boolean(el.closest('[data-np-ui="custom"], [data-np-ui="standalone"]'));
  }

  function isNativeUaButton(btn, cs) {
    if (cs.borderTopStyle === "outset" || cs.borderBottomStyle === "outset") return true;
    const isDefaultGray = cs.backgroundColor === "rgb(239, 239, 239)"
      || cs.backgroundColor === "rgb(240, 240, 240)"
      || cs.backgroundColor === "rgb(233, 233, 237)";
    const hasBorder = cs.borderTopStyle !== "none" && parseFloat(cs.borderTopWidth) > 0;
    if (btn.classList.length === 0) {
      return isDefaultGray && hasBorder;
    }
    return isDefaultGray && hasBorder && parseFloat(cs.borderTopLeftRadius) <= 2 && parseFloat(cs.paddingLeft) <= 8;
  }

  function isCompositeButton(btn) {
    if (btn.querySelector("div, p, h1, h2, h3, h4, h5, h6, dl, ul, ol, section, article, figure")) return true;
    if (btn.hasAttribute("aria-pressed") || btn.hasAttribute("aria-expanded") || btn.hasAttribute("aria-controls")) return true;
    const role = btn.getAttribute("role");
    return role === "tab" || role === "option" || role === "switch" || role === "menuitem" || role === "treeitem";
  }

  function isNativeUaField(ctrl, cs) {
    if (ctrl.tagName === "SELECT") {
      return cs.appearance !== "none" && cs.webkitAppearance !== "none";
    }
    if (cs.borderTopStyle === "inset" || cs.borderBottomStyle === "inset") return true;
    if (ctrl.classList.length === 0) {
      const rect = ctrl.getBoundingClientRect();
      return parseFloat(cs.borderTopLeftRadius) === 0 || rect.height < 28;
    }
    return false;
  }

  function scanNpuiContracts() {
    const scopeRoot = document.querySelector(".np-app") || document.body;
    const dialogs = [...document.querySelectorAll("dialog[open]")];
    const containers = [scopeRoot, ...dialogs.filter((d) => !scopeRoot.contains(d))];

    for (const root of containers) {
      // 1.1 裸原生 checkbox / radio（注意 table 通用样式仅覆盖 checkbox，不豁免 radio）
      for (const input of root.querySelectorAll('input[type="checkbox"], input[type="radio"]')) {
        if (isIgnoredNode(input) || isInsideEditor(input) || !isVisible(input)) continue;
        if (input.closest(".np-check, .np-switch, .np-seg, .np-choice-card, .np-col-check")) continue;
        if (input.type === "checkbox" && input.closest("table")) continue;
        const cs = getComputedStyle(input);
        if (cs.appearance === "none" || cs.webkitAppearance === "none") continue;
        reportIssue({
          ruleId: "npui.bare-checkbox-radio",
          category: "npui",
          severity: "error",
          message: tr(
            "未复用 NPUI 复选框/单选框样式（裸原生控件，建议包裹 .np-check 或 .np-switch）",
            "Raw native checkbox/radio without NPUI wrapper (.np-check or .np-switch)",
          ),
          detail: `type=${input.type}, appearance=${cs.appearance}, size=${Math.round(input.getBoundingClientRect().width)}×${Math.round(input.getBoundingClientRect().height)}`,
          element: input,
        });
      }

      // 1.2 裸原生按钮与输入控件（基于计算样式与结构特征，避免误伤卡片按钮与显式扩展控件）
      for (const btn of root.querySelectorAll("button")) {
        if (isIgnoredNode(btn) || isInsideEditor(btn) || !isVisible(btn) || isCustomUiDeclared(btn)) continue;
        if (btn.closest(".np-topbar, .np-adminbar, .np-sidebar, .np-menu, .np-row-actions, .np-combo__end, .np-cmdk, .np-dropdown, .np-popover, .np-picker, .np-datetime, .np-dialog__head, .pg-font-sizes__actions")) continue;
        const hasCoreClass = [...btn.classList].some((c) => /^(np-|npe-)/.test(c));
        if (hasCoreClass) continue;
        const cs = getComputedStyle(btn);
        if (isNativeUaButton(btn, cs)) {
          reportIssue({
            ruleId: "npui.bare-control",
            category: "npui",
            severity: "warn",
            message: tr(
              "按钮呈浏览器默认原生外观，未复用 NPUI 样式类（建议使用 .np-btn / .np-icon-btn / .np-option-card）",
              "Button renders with raw browser UA styling (prefer .np-btn, .np-icon-btn, or .np-option-card)",
            ),
            detail: `class="${btn.className || "(none)"}", border=${cs.borderTopStyle}`,
            element: btn,
          });
        } else if (!isCompositeButton(btn)) {
          const hasBoxStyle = (cs.borderTopStyle !== "none" && parseFloat(cs.borderTopWidth) > 0)
            || (cs.backgroundColor && cs.backgroundColor !== "rgba(0, 0, 0, 0)" && cs.backgroundColor !== "transparent");
          const rect = btn.getBoundingClientRect();
          if (hasBoxStyle && rect.height < 52) {
            reportIssue({
              ruleId: "npui.bare-control",
              category: "npui",
              severity: "hint",
              message: tr(
                "自定义单行按钮未复用 NPUI 样式类（建议优先使用 .np-btn / .np-icon-btn，确需定制可标 data-np-ui=\"custom\"）",
                "Custom single-line button without NPUI class (prefer .np-btn / .np-icon-btn or mark data-np-ui=\"custom\")",
              ),
              detail: `class="${btn.className || "(none)"}"`,
              element: btn,
            });
          }
        }
      }

      for (const ctrl of root.querySelectorAll("input, select, textarea")) {
        if (isIgnoredNode(ctrl) || isInsideEditor(ctrl) || !isVisible(ctrl) || isCustomUiDeclared(ctrl)) continue;
        if (ctrl.tagName === "INPUT") {
          const t = (ctrl.getAttribute("type") || "text").toLowerCase();
          if (["hidden", "checkbox", "radio", "file", "color", "range", "submit", "button", "reset", "image"].includes(t)) continue;
        }
        if (ctrl.closest(".np-tag-input, .np-cmdk__input, .np-color, .np-picker, .np-datetime, .np-range, .np-listbox__search, .pg-font-sizes__number")) continue;
        const hasCoreClass = [...ctrl.classList].some((c) => /^(np-|npe-)/.test(c));
        if (hasCoreClass) continue;
        const cs = getComputedStyle(ctrl);
        if (isNativeUaField(ctrl, cs)) {
          reportIssue({
            ruleId: "npui.bare-control",
            category: "npui",
            severity: "warn",
            message: tr(
              "表单输入控件呈浏览器默认原生外观（建议使用 .np-input / .np-select / .np-textarea）",
              "Form control renders with raw browser UA styling (prefer .np-input / .np-select / .np-textarea)",
            ),
            detail: `tag=${ctrl.tagName.toLowerCase()}, class="${ctrl.className || "(none)"}", appearance=${cs.appearance}`,
            element: ctrl,
          });
        }
      }

      // 1.3 悬空 label[for]
      for (const lbl of root.querySelectorAll("label[for]")) {
        if (isIgnoredNode(lbl) || isInsideEditor(lbl) || !isVisible(lbl)) continue;
        const forId = lbl.getAttribute("for");
        if (forId && !document.getElementById(forId)) {
          reportIssue({
            ruleId: "npui.dangling-label",
            category: "npui",
            severity: "warn",
            message: tr(
              `标签 label[for="${forId}"] 未找到对应的目标元素`,
              `Label for="${forId}" has no matching element`,
            ),
            element: lbl,
            dedupeKey: `npui.dangling-label|${currentRoute()}|${forId}`,
          });
        }
      }
    }

    // 1.4 重复 DOM id
    const seenIds = new Map();
    for (const el of document.querySelectorAll("[id]")) {
      if (isIgnoredNode(el) || el.closest("template, defs")) continue;
      const id = el.id;
      if (!id) continue;
      if (seenIds.has(id)) {
        reportIssue({
          ruleId: "npui.duplicate-id",
          category: "npui",
          severity: "error",
          message: tr(
            `页面存在重复 DOM id="#${id}"，可能导致 label 关联或复选框点击错位`,
            `Duplicate DOM id="#${id}" can break label/checkbox click targeting`,
          ),
          detail: `${describeElement(seenIds.get(id))} & ${describeElement(el)}`,
          element: el,
          dedupeKey: `npui.duplicate-id|${currentRoute()}|${id}`,
        });
      } else {
        seenIds.set(id, el);
      }
    }

    // 1.5 打开中的 dialog 检查标题与关闭路径
    for (const dialog of dialogs) {
      if (isIgnoredNode(dialog)) continue;
      const hasName = Boolean(dialog.getAttribute("aria-label") || dialog.getAttribute("aria-labelledby"));
      const hasButton = Boolean(dialog.querySelector("button, [data-np-dialog-close]"));
      if (!hasName || !hasButton) {
        reportIssue({
          ruleId: "npui.dialog-no-dismiss",
          category: "npui",
          severity: "warn",
          message: tr(
            "打开中的弹窗缺少可访问标题或显式关闭按钮",
            "Open dialog is missing an accessible title or visible close button",
          ),
          detail: `hasTitle=${hasName}, hasButton=${hasButton}`,
          element: dialog,
        });
      }
    }
  }

  function scanDisabledCursors() {
    for (const el of document.querySelectorAll(":disabled, [aria-disabled='true']")) {
      if (isIgnoredNode(el) || !isVisible(el)) continue;
      const cursor = getComputedStyle(el).cursor;
      if (cursor === "not-allowed") {
        reportIssue({
          ruleId: "interaction.disabled-not-allowed",
          category: "interaction",
          severity: "warn",
          message: tr(
            "禁用控件使用了 not-allowed 光标（按 NPUI 约定应使用 default，避免悬停卡顿感）",
            "Disabled control uses cursor: not-allowed (NPUI convention prefers default)",
          ),
          detail: `cursor=${cursor}`,
          element: el,
        });
      }
    }
  }

  function scanLayoutAndMedia() {
    const docEl = document.documentElement;
    if (docEl.scrollWidth > docEl.clientWidth + 2) {
      const vw = docEl.clientWidth;
      let culprit = null;
      let worstRight = vw;
      for (const el of document.querySelectorAll("body *")) {
        if (isIgnoredNode(el) || !isVisible(el)) continue;
        const r = el.getBoundingClientRect();
        if (r.right > worstRight + 2 && r.width < vw * 2) {
          worstRight = r.right;
          culprit = el;
        }
      }
      reportIssue({
        ruleId: "layout.horizontal-overflow",
        category: "layout",
        severity: "warn",
        message: tr(
          `页面出现横向溢出（scrollWidth ${docEl.scrollWidth}px > clientWidth ${vw}px）`,
          `Horizontal overflow detected (scrollWidth ${docEl.scrollWidth}px > clientWidth ${vw}px)`,
        ),
        detail: culprit ? `${describeElement(culprit)} right=${Math.round(worstRight)}px` : "",
        element: culprit,
        dedupeKey: `layout.horizontal-overflow|${currentRoute()}|${culprit ? describeElement(culprit) : "doc"}`,
      });
    }

    for (const img of document.querySelectorAll("img")) {
      if (isIgnoredNode(img) || !isVisible(img)) continue;
      if (img.complete && img.naturalWidth === 0) {
        reportIssue({
          ruleId: "layout.broken-image",
          category: "layout",
          severity: "error",
          message: tr("图片加载失败（naturalWidth = 0）", "Broken image (naturalWidth = 0)"),
          detail: sanitizeUrl(img.currentSrc || img.getAttribute("src") || "(empty src)", true),
          element: img,
        });
        continue;
      }

      if (img.complete && img.naturalWidth >= 24 && img.naturalHeight >= 24) {
        const rect = img.getBoundingClientRect();
        if (rect.width >= 24 && rect.height >= 24) {
          const cs = getComputedStyle(img);
          if (cs.objectFit === "fill") {
            const natRatio = img.naturalWidth / img.naturalHeight;
            const renRatio = rect.width / rect.height;
            const distortion = Math.max(natRatio / renRatio, renRatio / natRatio);
            if (distortion > 1.25) {
              reportIssue({
                ruleId: "layout.distorted-image",
                category: "layout",
                severity: "warn",
                message: tr(
                  "图片渲染宽高比失真（建议设置 object-fit: cover/contain 或保持原图比例）",
                  "Rendered image aspect ratio is distorted (consider object-fit: cover/contain)",
                ),
                detail: `natural=${img.naturalWidth}×${img.naturalHeight}, rendered=${Math.round(rect.width)}×${Math.round(rect.height)} (${distortion.toFixed(2)}×)`,
                element: img,
              });
            }
          }
        }
      }
    }

    // 2.3 设置页标签多行折行（仅测单段标题，跳过多子块元数据容器）
    if (state.mode === "admin") {
      for (const lbl of document.querySelectorAll(".np-settings__label")) {
        if (isIgnoredNode(lbl) || !isVisible(lbl)) continue;
        const target = lbl.querySelector(".pg-roles__group-title")
          || (lbl.children.length === 0 ? lbl : null);
        if (!target || !isVisible(target)) continue;
        const cs = getComputedStyle(target);
        const lh = parseFloat(cs.lineHeight) || parseFloat(cs.fontSize) * 1.3;
        const padY = (parseFloat(cs.paddingTop) || 0) + (parseFloat(cs.paddingBottom) || 0);
        const contentH = target.getBoundingClientRect().height - padY;
        if (lh > 0 && contentH > lh * 2.8) {
          reportIssue({
            ruleId: "layout.label-excess-wrap",
            category: "layout",
            severity: "hint",
            message: tr(
              "设置项标签折行达到 3 行及以上，建议精简文案或增大标签列宽",
              "Settings label wraps to 3+ lines; consider shortening copy or widening label column",
            ),
            detail: `contentHeight=${Math.round(contentH)}px, lineHeight=${Math.round(lh)}px`,
            element: target,
          });
        }
      }
    }
  }

  // ──────────────────────── 2. 实时交互探针（捕获阶段基线 + 性能观察） ────────────────────────

  function intervalOverlap(aStart, aEnd, bStart, bEnd) {
    if (!Number.isFinite(aStart) || !Number.isFinite(aEnd) || !Number.isFinite(bStart) || !Number.isFinite(bEnd)) {
      return 0;
    }
    return Math.max(0, Math.min(aEnd, bEnd) - Math.max(aStart, bStart));
  }

  function buildLoafBreakdown(entry, rawScripts) {
    const frameEnd = entry.startTime + entry.duration;
    const totalMs = Math.round(entry.duration);
    // LoAF 可包含多个短任务，不能从整帧时长推算阻塞时间。保留不足 1 ms 的正值。
    const blocking = entry.blockingDuration;
    const blockingMs = Number.isFinite(blocking) && blocking >= 0
      ? (blocking < 1 ? Number(blocking.toPrecision(2)) : Math.round(blocking))
      : null;
    let scriptSum = 0;
    let forcedSum = 0;
    for (const s of rawScripts) {
      if (Number.isFinite(s?.duration)) scriptSum += s.duration;
      if (Number.isFinite(s?.forcedStyleAndLayoutDuration)) forcedSum += s.forcedStyleAndLayoutDuration;
    }
    const styleLayoutMs = entry.styleAndLayoutStart > 0 && frameEnd >= entry.styleAndLayoutStart
      ? Math.round(frameEnd - entry.styleAndLayoutStart)
      : 0;
    const renderMs = entry.renderStart > 0 && frameEnd >= entry.renderStart
      ? Math.round(frameEnd - entry.renderStart)
      : 0;

    const breakdown = {
      totalMs,
      blockingMs,
      scriptMs: Math.round(scriptSum),
      forcedLayoutMs: Math.round(forcedSum),
      styleLayoutMs,
    };
    if (styleLayoutMs === 0 && renderMs > 0) {
      breakdown.renderMs = renderMs;
    }
    return breakdown;
  }

  function extractTopLoafScripts(rawScripts) {
    if (!Array.isArray(rawScripts) || rawScripts.length === 0) return [];
    const sorted = [...rawScripts].sort((a, b) => (Number(b?.duration) || 0) - (Number(a?.duration) || 0));
    const major = sorted.filter((s) => (Number(s?.duration) || 0) >= 10);
    const chosen = (major.length > 0 ? major : sorted.filter((s) => (Number(s?.duration) || 0) > 0)).slice(0, 3);
    return chosen.map((s) => {
      const rawUrl = typeof s.sourceURL === "string" ? s.sourceURL : "";
      const rawFn = typeof s.sourceFunctionName === "string" && s.sourceFunctionName ? s.sourceFunctionName : "";
      const item = {
        invoker: sanitizeInvoker(s.invoker, s.invokerType),
        invokerType: typeof s.invokerType === "string" ? s.invokerType : "",
        url: formatSourceUrl(rawUrl),
        fn: rawFn ? sanitizeUrlsInText(rawFn).slice(0, 120) : "(anonymous)",
        charPos: typeof s.sourceCharPosition === "number" && s.sourceCharPosition >= 0 ? s.sourceCharPosition : -1,
        durationMs: Math.round(Number(s.duration) || 0),
        forcedLayoutMs: Math.round(Number(s.forcedStyleAndLayoutDuration) || 0),
      };
      if (isExtensionUrl(rawUrl)) item.isExtension = true;
      if (isSelfScriptUrl(rawUrl)) item.isSelf = true;
      return item;
    });
  }

  function scoreEventLoafMatch(ev, loaf) {
    const procOverlap = ev.processingEnd > ev.processingStart
      ? intervalOverlap(ev.processingStart, ev.processingEnd, loaf.startTime, loaf.endTime)
      : 0;
    if (procOverlap > 0) return { tier: 2, overlap: procOverlap };
    const fullOverlap = intervalOverlap(ev.startTime, ev.endTime, loaf.startTime, loaf.endTime);
    return fullOverlap > 0 ? { tier: 1, overlap: fullOverlap } : null;
  }

  function isBetterLoafMatch(candidate, current) {
    if (!candidate) return false;
    if (!current) return true;
    if (candidate.tier !== current.tier) return candidate.tier > current.tier;
    return candidate.overlap > current.overlap;
  }

  function withSlowInteraction(sample) {
    return {
      ...sample,
      severity: "warn",
      detail: `${sample.detail} · ${tr("与慢交互重叠", "Overlaps a slow interaction")}`,
    };
  }

  // 两个 PerformanceObserver 的回调顺序不固定。按时间窗口关联，慢交互只展示最匹配的帧。
  function linkSlowEvent(rec, loaf) {
    if (rec.generation !== loaf.generation || rec.route !== loaf.route) return false;
    if (state.byKey.get(rec.issue.key) !== rec.issue) return false;
    const score = scoreEventLoafMatch(rec, loaf);
    if (!score) return false;

    loaf.overlapsSlowEvent = true;
    if (loaf.hint) {
      const { issue, sample } = loaf.hint;
      // 迟到的慢交互只更新原样本，不增加次数，也不重复弹窗。
      if (state.byKey.get(issue.key) === issue) selectTimingSample(issue, withSlowInteraction(sample));
      loaf.hint = null;
    }
    if (rec.issue.activeSampleId !== rec.sampleId || !isBetterLoafMatch(score, rec.matchScore)) return false;
    rec.matchScore = score;
    rec.issue.context.breakdown = { ...loaf.breakdown };
    if (loaf.scripts.length > 0) {
      rec.issue.context.scripts = loaf.scripts.map((s) => ({ ...s }));
    } else {
      delete rec.issue.context.scripts;
    }
    return true;
  }

  // 一次点击可能同时返回 pointerdown、pointerup、click。逐条保留诊断，每批只刷新一次并提示最严重的一条。
  function processTimings(entries, collect) {
    if (!state.active || !hasFlag("interactions")) return;
    const batch = { dirty: false, toast: null };
    state.batchDepth += 1;
    try {
      for (const entry of entries) {
        if (entry.startTime >= state.epochMinStartTime) collect(entry, batch);
      }
    } finally {
      state.batchDepth -= 1;
    }
    if (batch.dirty && state.batchDepth === 0) renderUi();
    if (batch.toast) {
      if (batch.toast.count === 1) pulseCapsule();
      showToast(batch.toast);
    }
  }

  function reportTiming(batch, sample, notify) {
    const issue = reportIssue(sample);
    if (!issue) return null;
    batch.dirty = true;
    if (notify && sample.severity !== "hint"
      && (!batch.toast || SEVERITY_RANK[issue.severity] >= SEVERITY_RANK[batch.toast.severity])) {
      batch.toast = issue;
    }
    return issue;
  }

  function collectSlowEvent(entry, batch) {
    if (!["click", "pointerdown", "pointerup", "keydown", "input", "change"].includes(entry.name)) return;
    if (entry.duration < state.interactionWarnMs) return;
    const target = entry.target instanceof Element ? entry.target : null;
    if (target && isIgnoredNode(target)) return;
    const route = routeForTimestamp(entry.startTime);
    const selector = target ? describeElement(target) : "";
    const durationMs = Math.round(entry.duration);
    const sampleId = ++state.sampleSeq;
    let detail = "";
    if (Number.isFinite(entry.processingStart)) {
      const inputDelay = Math.max(0, Math.round(entry.processingStart - entry.startTime));
      const processing = Math.max(0, Math.round(entry.processingEnd - entry.processingStart));
      const present = Math.max(0, Math.round(entry.duration - (entry.processingEnd - entry.startTime)));
      detail = tr(
        `输入等待 ${inputDelay} ms · 回调执行 ${processing} ms · 绘制呈现 ${present} ms`,
        `inputDelay=${inputDelay}ms · processing=${processing}ms · paint=${present}ms`,
      );
    }
    const issue = reportTiming(batch, {
      ruleId: "interaction.slow-event",
      category: "interaction",
      severity: entry.duration >= state.interactionWarnMs * 2.5 ? "error" : "warn",
      message: tr(
        `交互「${entry.name}」响应较慢（${durationMs} ms，阈值 ${state.interactionWarnMs} ms）`,
        `Slow "${entry.name}" interaction (${durationMs} ms, threshold ${state.interactionWarnMs} ms)`,
      ),
      detail,
      element: target,
      route,
      dedupeKey: `interaction.slow-event|${route}|${entry.name}|${selector || "window"}`,
      durationMs,
      sampleId,
      context: buildDiagnosticContext({
        kind: "slow-event",
        nearInput: true,
        breadcrumbs: snapshotBreadcrumbs(entry.startTime),
      }),
    }, true);
    if (!issue) return;

    // 即使本次交互短于同一控件的历史峰值，也要保留它的窗口供稍后到达的长帧匹配。
    const rec = {
      issue, sampleId, route, generation: state.generation, matchScore: null,
      startTime: entry.startTime,
      processingStart: entry.processingStart,
      processingEnd: entry.processingEnd,
      endTime: entry.startTime + entry.duration,
    };
    for (const loaf of state.recentLoafs) linkSlowEvent(rec, loaf);
    state.recentSlowEvents.push(rec);
    if (state.recentSlowEvents.length > MAX_RECENT_SLOW_EVENTS) state.recentSlowEvents.shift();
  }

  function collectLongFrame(entry, batch) {
    const frameEnd = entry.startTime + entry.duration;
    const rawScripts = Array.isArray(entry.scripts) ? entry.scripts : [];
    const allSelf = rawScripts.length > 0 && rawScripts.every((s) => isSelfScriptUrl(s.sourceURL));
    const breakdown = buildLoafBreakdown(entry, rawScripts);
    const scripts = extractTopLoafScripts(rawScripts);
    const processedInput = Number(entry.firstUIEventTimestamp) > 0;
    const nearInput = processedInput || hasInputInWindow(entry.startTime, frameEnd);
    const route = routeForTimestamp(entry.startTime);
    const loaf = {
      generation: state.generation, route, startTime: entry.startTime, endTime: frameEnd,
      breakdown, scripts, overlapsSlowEvent: false, hint: null,
    };
    state.recentLoafs.push(loaf);
    if (state.recentLoafs.length > MAX_RECENT_LOAFS) state.recentLoafs.shift();
    for (const rec of state.recentSlowEvents) {
      if (linkSlowEvent(rec, loaf)) batch.dirty = true;
    }

    if (allSelf && entry.duration < 150) return;
    if (entry.duration < (nearInput ? 50 : 120)) return;

    const topScript = scripts[0];
    const shortUnblocked = entry.duration < LOAF_HINT_LIMIT_MS && entry.blockingDuration === 0;
    const emptyUnblocked = entry.blockingDuration === 0
      && scripts.length === 0
      && breakdown.scriptMs === 0
      && breakdown.forcedLayoutMs === 0
      && breakdown.styleLayoutMs === 0
      && !(breakdown.renderMs > 0);
    const quietUnblocked = shortUnblocked || emptyUnblocked;
    const topScriptKey = allSelf
      ? "self:monitor.js"
      : (topScript
        ? `${topScript.url || topScript.invoker || "unknown"}#${topScript.fn}`
        : (emptyUnblocked ? "empty-frame" : "unknown"));
    const triggerLabel = allSelf
      ? tr("监控自检开销", "Web Monitor self-overhead")
      : topScript?.isExtension
        ? tr("浏览器扩展触发", "Triggered by browser extension")
        : processedInput
          ? tr("帧内处理了输入事件", "Input processed during frame")
          : nearInput
            ? tr("交互附近", "Near user input")
            : tr("后台任务", "Background task");
    const emptyHintDetail = emptyUnblocked
      ? tr("无阻塞或渲染归因（可能为合成器暂停或后台挂起）", "No blocking or render attribution (likely compositor pause or background suspension)")
      : "";
    const detail = emptyHintDetail ? `${triggerLabel} · ${emptyHintDetail}` : triggerLabel;
    const sample = {
      ruleId: "interaction.long-task",
      category: "interaction",
      severity: quietUnblocked ? "hint" : entry.duration >= 200 ? "error" : "warn",
      message: tr("检测到长动画帧（{0} ms）", "Long animation frame ({0} ms)").replace("{0}", breakdown.totalMs),
      detail,
      route,
      dedupeKey: `interaction.long-task|${route}|${nearInput ? "input" : "bg"}|${topScriptKey}`,
      durationMs: breakdown.totalMs,
      context: buildDiagnosticContext({
        kind: "loaf", nearInput, breakdown, scripts, breadcrumbs: snapshotBreadcrumbs(entry.startTime),
      }),
    };
    const correlated = quietUnblocked && loaf.overlapsSlowEvent;
    const issue = reportTiming(batch, correlated ? withSlowInteraction(sample) : sample, nearInput && !allSelf && !quietUnblocked);
    if (issue && quietUnblocked && !loaf.overlapsSlowEvent) loaf.hint = { issue, sample };
  }

  // 旧浏览器只提供单个长任务，不能套用 LoAF 的零阻塞降级规则。
  function collectLongTask(entry, batch) {
    const totalMs = Math.round(entry.duration);
    const nearInput = hasInputInWindow(entry.startTime, entry.startTime + entry.duration);
    const threshold = nearInput ? 50 : 120;
    if (entry.duration < threshold) return;
    const route = routeForTimestamp(entry.startTime);
    const blockingMs = Math.max(0, totalMs - 50);
    const breadcrumbs = snapshotBreadcrumbs(entry.startTime);
    const context = buildDiagnosticContext({
      kind: "longtask",
      nearInput,
      breakdown: {
        totalMs,
        blockingMs,
        scriptMs: 0,
        forcedLayoutMs: 0,
        styleLayoutMs: 0,
      },
      breadcrumbs,
    });
    reportTiming(batch, {
      ruleId: "interaction.long-task",
      category: "interaction",
      severity: entry.duration >= 200 ? "error" : "warn",
      message: tr(
        `检测到主线程长任务阻塞（${totalMs} ms）`,
        `Main thread long task blocked UI (${totalMs} ms)`,
      ),
      detail: nearInput ? tr("发生在用户交互后 600 ms 内", "Occurred within 600 ms of user input") : "",
      route,
      dedupeKey: `interaction.long-task|${route}|${nearInput ? "input" : "bg"}|unknown`,
      durationMs: totalMs,
      context,
    }, nearInput);
  }

  function installInteractionProbes(signal) {
    state.supportsEventTiming = false;
    state.longFrameMode = "none";
    const useBuffered = !state.hasActivatedOnce;

    if (typeof PerformanceObserver === "function") {
      const supported = PerformanceObserver.supportedEntryTypes || [];

      if (supported.includes("event")) {
        try {
          const eventObs = new PerformanceObserver((list) => {
            if (!signal.aborted) processTimings(list.getEntries(), collectSlowEvent);
          });
          eventObs.observe({ type: "event", buffered: false, durationThreshold: Math.min(40, state.interactionWarnMs) });
          state.perfObservers.push(eventObs);
          state.supportsEventTiming = true;
        } catch {
          // 浏览器不支持 Event Timing 参数时回退 rAF 计时
        }
      }

      let longFrameInstalled = false;

      if (supported.includes("long-animation-frame")) {
        try {
          const loafObs = new PerformanceObserver((list) => {
            if (!signal.aborted) processTimings(list.getEntries(), collectLongFrame);
          });
          loafObs.observe({ type: "long-animation-frame", buffered: useBuffered });
          state.perfObservers.push(loafObs);
          state.longFrameMode = "loaf";
          longFrameInstalled = true;
        } catch {
          // LoAF 注册失败时回退 longtask
        }
      }

      if (!longFrameInstalled && supported.includes("longtask")) {
        try {
          const ltObs = new PerformanceObserver((list) => {
            if (!signal.aborted) processTimings(list.getEntries(), collectLongTask);
          });
          ltObs.observe({ type: "longtask" });
          state.perfObservers.push(ltObs);
          state.longFrameMode = "longtask";
        } catch {
          // 浏览器不支持 longtask 参数时忽略
        }
      }
    }

    document.addEventListener(
      "pointerdown",
      (e) => {
        if (!state.active || isIgnoredNode(e.target)) return;
        recordUserInput(performance.now());
      },
      { capture: true, signal },
    );
    document.addEventListener(
      "keydown",
      (e) => {
        if (!state.active || isIgnoredNode(e.target)) return;
        const now = performance.now();
        recordUserInput(now);
        state.activitySeq += 1;

        if (e.repeat || e.isComposing || e.getModifierState?.("AltGraph")) return;
        if (e.target instanceof HTMLInputElement && (e.target.type || "").toLowerCase() === "password") return;

        const key = typeof e.key === "string" ? e.key : "";
        if (!key) return;
        const hasMod = e.metaKey || e.ctrlKey;
        let label = "";
        if (hasMod) {
          const isAllowedNamed = /^(Enter|Escape|Tab|Backspace|Delete|Home|End|PageUp|PageDown|ArrowUp|ArrowDown|ArrowLeft|ArrowRight|F([1-9]|1[0-2]))$/.test(key);
          const isAlnum = /^[a-zA-Z0-9]$/.test(key);
          if (isAllowedNamed || isAlnum) {
            const mods = ["Mod"];
            if (e.altKey) mods.push("Alt");
            if (e.shiftKey) mods.push("Shift");
            label = `${mods.join("+")}+${isAlnum ? key.toUpperCase() : key}`;
          }
        } else if (!e.altKey && (key === "Enter" || key === "Escape" || key === "Tab")) {
          label = key;
        }
        if (label) {
          pushBreadcrumb("key", `key ${label}`, now);
        }
      },
      { capture: true, signal },
    );
    document.addEventListener(
      "input",
      () => { state.activitySeq += 1; },
      { capture: true, signal },
    );
    document.addEventListener(
      "change",
      () => { state.activitySeq += 1; },
      { capture: true, signal },
    );

    document.addEventListener(
      "click",
      (e) => {
        if (!state.active || !(e.target instanceof Element) || isIgnoredNode(e.target)) return;
        const now = performance.now();
        const clickStart = e.timeStamp > 0 && e.timeStamp <= now ? e.timeStamp : now;
        recordUserInput(clickStart);
        pushBreadcrumb("click", `click ${describeBreadcrumbTarget(e.target)}`, clickStart);

        if (!hasFlag("interactions")) return;

        const target = e.target;
        const interactive = target.closest('label, button, [role="button"], [role="tab"], .np-check, .np-switch');

        if (interactive && !isInsideEditor(interactive)) {
          const isTextField = Boolean(target.closest('input:not([type="checkbox"]):not([type="radio"]):not([type="button"]):not([type="submit"]), textarea'));
          if (!isTextField) {
            const sel = window.getSelection?.();
            const selText = sel ? sel.toString().trim() : "";
            const selInside = selText.length > 0
              && ((sel.anchorNode && interactive.contains(sel.anchorNode))
                || (sel.focusNode && interactive.contains(sel.focusNode)));
            if (selInside) {
              reportIssue({
                ruleId: "interaction.label-text-select",
                category: "interaction",
                severity: "warn",
                message: tr(
                  "点击控件时误选中了文字，易造成连续点击发粘（建议加 user-select: none）",
                  "Clicking interactive control selected text (add user-select: none to prevent sticky clicks)",
                ),
                detail: `selected="${selText.slice(0, 32)}"`,
                element: interactive,
                live: true,
              });
            }

            const lbl = interactive.tagName === "LABEL" ? interactive : interactive.closest("label");
            if (lbl) {
              const ctrl = lbl.control;
              if (ctrl instanceof HTMLInputElement && (ctrl.type === "checkbox" || ctrl.type === "radio") && !ctrl.disabled) {
                const isForwardedClick = target === ctrl
                  && state.lastLabelForwardedControl === ctrl
                  && clickStart - state.lastLabelForwardedAt < 60;
                if (!isForwardedClick) {
                  if (target !== ctrl) {
                    state.lastLabelForwardedControl = ctrl;
                    state.lastLabelForwardedAt = clickStart;
                  }
                  const cs = getComputedStyle(lbl);
                  if (cs.cursor === "auto" || cs.cursor === "text") {
                    reportIssue({
                      ruleId: "interaction.missing-pointer",
                      category: "interaction",
                      severity: "hint",
                      message: tr(
                        "复选框/单选框标签未设置 cursor: pointer，点击可交互反馈弱",
                        "Checkbox/radio label does not set cursor: pointer",
                      ),
                      detail: `cursor=${cs.cursor}`,
                      element: lbl,
                      live: true,
                    });
                  }
                  const rapidSameLabel = state.lastClickLabel === lbl
                    && clickStart - state.lastClickLabelAt >= 60
                    && clickStart - state.lastClickLabelAt < 900;
                  state.lastClickLabel = lbl;
                  state.lastClickLabelAt = clickStart;
                  if (rapidSameLabel && cs.userSelect !== "none" && cs.webkitUserSelect !== "none") {
                    reportIssue({
                      ruleId: "interaction.label-text-select",
                      category: "interaction",
                      severity: "warn",
                      message: tr(
                        "连续点击复选框标签但未设置 user-select: none，易误选文字导致点不动",
                        "Rapid clicking checkbox label without user-select: none causes sticky selection",
                      ),
                      detail: `user-select=${cs.userSelect}`,
                      element: lbl,
                      live: true,
                    });
                  }
                }
              }
            }
          }
        }

        if (!state.supportsEventTiming) {
          const clickGen = state.generation;
          const clickEl = interactive || target;
          requestAnimationFrame(() => {
            if (!state.active || state.generation !== clickGen) return;
            processTimings([{
              name: "click", target: clickEl, startTime: clickStart, duration: performance.now() - clickStart,
            }], collectSlowEvent);
          });
        }

        const btn = target.closest('button, [role="button"]');
        if (
          btn instanceof HTMLElement
          && !isIgnoredNode(btn)
          && !isInsideEditor(btn)
          && !btn.matches(":disabled, [aria-disabled='true'], [popovertarget], [aria-haspopup], [data-np-copy], [data-np-dialog-close], [data-np-dismiss], [download]")
          && !btn.closest("a, summary, label")
          && (btn.tagName !== "BUTTON" || (btn.getAttribute("type") || "submit").toLowerCase() === "button")
        ) {
          const snap = {
            mut: state.mutationSeq,
            net: state.fetchSeq,
            act: state.activitySeq,
            href: location.href,
            active: document.activeElement,
            dialogs: document.querySelectorAll("dialog[open]").length,
            popovers: document.querySelectorAll(":popover-open").length,
            sx: window.scrollX,
            sy: window.scrollY,
            ariaExpanded: btn.getAttribute("aria-expanded"),
            ariaPressed: btn.getAttribute("aria-pressed"),
            ariaSelected: btn.getAttribute("aria-selected"),
          };
          const timerId = window.setTimeout(() => {
            state.pendingDeadTimers.delete(timerId);
            if (!state.active || !btn.isConnected) return;
            const changed = state.mutationSeq !== snap.mut
              || state.fetchSeq !== snap.net
              || state.activitySeq !== snap.act
              || location.href !== snap.href
              || (document.activeElement !== snap.active && document.activeElement !== btn)
              || document.querySelectorAll("dialog[open]").length !== snap.dialogs
              || document.querySelectorAll(":popover-open").length !== snap.popovers
              || window.scrollX !== snap.sx
              || window.scrollY !== snap.sy
              || btn.getAttribute("aria-expanded") !== snap.ariaExpanded
              || btn.getAttribute("aria-pressed") !== snap.ariaPressed
              || btn.getAttribute("aria-selected") !== snap.ariaSelected;
            if (!changed) {
              reportIssue({
                ruleId: "interaction.dead-click",
                category: "interaction",
                severity: "hint",
                message: tr(
                  "点击按钮后 350 ms 内未观察到 DOM、焦点、弹窗、滚动或网络变化（疑似空入口）",
                  "Button click produced no observable DOM, focus, dialog, scroll, or network effect within 350 ms",
                ),
                element: btn,
                live: true,
              });
            }
          }, 350);
          state.pendingDeadTimers.add(timerId);
        }
      },
      { capture: true, signal },
    );
  }

  // ──────────────────────── 3. 运行时错误与网络监控（不改变宿主调用语义） ────────────────────────

  function formatConsoleArg(arg) {
    if (arg instanceof Error) return arg.message || arg.name;
    if (typeof arg === "string") return arg;
    if (typeof arg === "number" || typeof arg === "boolean") return String(arg);
    if (arg && typeof arg === "object") {
      if (typeof arg.message === "string" && arg.message.trim()) return arg.message.trim();
      try {
        return JSON.stringify(arg).slice(0, 140);
      } catch {
        return Object.prototype.toString.call(arg);
      }
    }
    return "";
  }

  function findStackErrorArg(args) {
    for (const arg of args) {
      if (arg instanceof Error) return arg;
      if (isObjectLike(arg) && typeof arg.stack === "string" && arg.stack.trim()) return arg;
    }
    return null;
  }

  function installRuntimeProbes(signal) {
    window.addEventListener(
      "error",
      (event) => {
        if (!state.active) return;
        if (event.target instanceof HTMLImageElement && !isIgnoredNode(event.target)) {
          if (hasFlag("layout")) {
            reportIssue({
              ruleId: "layout.broken-image",
              category: "layout",
              severity: "error",
              message: tr("图片加载失败", "Image failed to load"),
              detail: sanitizeUrl(event.target.currentSrc || event.target.getAttribute("src") || "", true),
              element: event.target,
              live: true,
            });
          }
          return;
        }
        const rawMsg = event.message || (event.error instanceof Error ? event.error.message : "");
        if (!hasFlag("runtime") || !rawMsg) return;
        const now = performance.now();
        const safeMsg = sanitizeUrlsInText(rawMsg);
        const stack = formatStack(event.error);
        if (stack.length === 0 && event.filename && !isSelfScriptUrl(event.filename)) {
          const safeFile = formatSourceUrl(event.filename);
          if (safeFile) {
            stack.push(`at ${safeFile}:${event.lineno || 0}:${event.colno || 0}`);
          }
        }
        const safeLoc = event.filename && !isSelfScriptUrl(event.filename)
          ? `${formatSourceUrl(event.filename)}:${event.lineno || 0}:${event.colno || 0}`
          : (stack[0] || "");
        const breadcrumbs = snapshotBreadcrumbs(now);
        reportIssue({
          ruleId: "runtime.js-error",
          category: "runtime",
          severity: "error",
          message: tr(`未捕获 JS 错误：${safeMsg}`, `Uncaught JS error: ${safeMsg}`),
          detail: safeLoc,
          context: buildDiagnosticContext({ kind: "error", stack, breadcrumbs }),
          live: true,
        });
      },
      { capture: true, signal },
    );

    window.addEventListener(
      "unhandledrejection",
      (event) => {
        if (!state.active || !hasFlag("runtime")) return;
        const now = performance.now();
        const text = sanitizeUrlsInText(formatConsoleArg(event.reason) || "Promise rejected");
        const stack = formatStack(event.reason);
        const breadcrumbs = snapshotBreadcrumbs(now);
        reportIssue({
          ruleId: "runtime.unhandled-rejection",
          category: "runtime",
          severity: "error",
          message: tr(`未处理 Promise 拒绝：${text}`, `Unhandled promise rejection: ${text}`),
          detail: stack[0] || "",
          context: buildDiagnosticContext({ kind: "error", stack, breadcrumbs }),
          live: true,
        });
      },
      { signal },
    );

    if (typeof console.error === "function" && !state.wrappedConsoleError) {
      const orig = console.error;
      const wrapped = function npWebMonitorConsoleError(...args) {
        Reflect.apply(orig, console, args);
        if (!state.active || !hasFlag("runtime")) return;
        try {
          const rawJoined = args.map((a) => sanitizeUrlsInText(formatConsoleArg(a))).filter(Boolean).join(" ");
          if (!rawJoined) return;
          const now = performance.now();
          const msg = rawJoined.slice(0, 180);
          const errArg = findStackErrorArg(args);
          let stack = errArg ? formatStack(errArg) : [];
          let stackSource = "";
          if (stack.length === 0) {
            stack = captureSyntheticStack();
            if (stack.length > 0) stackSource = "callsite";
          }
          const breadcrumbs = snapshotBreadcrumbs(now);
          reportIssue({
            ruleId: "runtime.console-error",
            category: "runtime",
            severity: "error",
            message: tr(`console.error：${msg}`, `console.error: ${msg}`),
            detail: stack[0] || "",
            context: buildDiagnosticContext({ kind: "error", stack, stackSource, breadcrumbs }),
            live: true,
          });
        } catch {
          // 诊断格式化失败绝不影响宿主 console.error
        }
      };
      state.origConsoleError = orig;
      state.wrappedConsoleError = wrapped;
      console.error = wrapped;
    }

    if (typeof window.fetch === "function" && !state.wrappedFetch) {
      const orig = window.fetch;
      const wrapped = async function npWebMonitorFetch(input, init) {
        let safeUrl = "(unknown)";
        let method = "GET";
        let isSelf = false;
        let isSameOriginRequest = false;
        let fallbackLongOp = false;
        try {
          let isReq = false;
          let rawUrl = null;
          if (typeof input === "string") {
            rawUrl = input;
          } else if (isObjectLike(input)) {
            const urlHref = readUrlHref(input);
            if (urlHref !== null) {
              rawUrl = urlHref;
            } else {
              const reqUrl = readRequestProperty(input, "url");
              if (typeof reqUrl === "string") {
                isReq = true;
                rawUrl = reqUrl;
              } else {
                const urlProp = inspectProperty(input, "url");
                if (urlProp.found && !urlProp.accessor && typeof urlProp.value === "string") {
                  rawUrl = urlProp.value;
                }
              }
            }
          }
          const parsedUrl = rawUrl !== null ? resolveUrl(rawUrl) : null;
          isSameOriginRequest = Boolean(parsedUrl && parsedUrl.origin === location.origin);
          isSelf = isSelfMonitorUrl(parsedUrl);
          safeUrl = rawUrl !== null ? (formatSourceUrl(rawUrl) || "(unknown)") : "(unknown)";

          let methodKnown = true;
          const initMethodProp = inspectProperty(init, "method");
          if (initMethodProp.incomplete) {
            methodKnown = false;
            method = "(unknown)";
          } else if (initMethodProp.found && (initMethodProp.accessor || initMethodProp.value !== undefined)) {
            if (initMethodProp.accessor || typeof initMethodProp.value !== "string") {
              methodKnown = false;
              method = "(unknown)";
            } else {
              method = initMethodProp.value.toUpperCase();
            }
          } else if (isReq) {
            const reqMethod = readRequestProperty(input, "method");
            if (typeof reqMethod === "string") {
              method = reqMethod.toUpperCase();
            } else {
              methodKnown = false;
              method = "(unknown)";
            }
          } else if (isObjectLike(input)) {
            const inputMethodProp = inspectProperty(input, "method");
            if (inputMethodProp.incomplete) {
              methodKnown = false;
              method = "(unknown)";
            } else if (inputMethodProp.found && (inputMethodProp.accessor || inputMethodProp.value !== undefined)) {
              if (inputMethodProp.accessor || typeof inputMethodProp.value !== "string") {
                methodKnown = false;
                method = "(unknown)";
              } else {
                method = inputMethodProp.value.toUpperCase();
              }
            }
          }

          if (isSameOriginRequest && !isSelf && methodKnown) {
            fallbackLongOp = isBuiltInLongOpRequest(method, parsedUrl, init);
          }
        } catch {
          // 忽略诊断元数据提取错误，原样透传参数给原生 fetch
        }

        if (state.active && !isSelf) state.fetchSeq += 1;
        const reqGen = state.generation;
        const reqRoute = currentRoute();
        const start = performance.now();
        let response;
        try {
          response = await Reflect.apply(orig, this, arguments);
        } catch (err) {
          try {
            const now = performance.now();
            const duration = now - start;
            const aborted = err && typeof err === "object" && err.name === "AbortError";
            if (state.active && !isSelf && reqGen === state.generation) {
              if (hasFlag("runtime") && !aborted) {
                const breadcrumbs = snapshotBreadcrumbs(now);
                const errText = sanitizeUrlsInText(err instanceof Error ? err.message : String(err));
                reportIssue({
                  ruleId: "runtime.fetch-error",
                  category: "runtime",
                  severity: "error",
                  message: tr(
                    `网络请求失败：${method} ${safeUrl}`,
                    `Network request failed: ${method} ${safeUrl}`,
                  ),
                  detail: `${errText} (${Math.round(duration)} ms)`,
                  route: reqRoute,
                  dedupeKey: `runtime.fetch-error|${reqRoute}|${method}|${safeUrl}|net`,
                  context: buildDiagnosticContext({ kind: "network", breadcrumbs }),
                  live: true,
                });
              }
              if (!aborted) {
                pushBreadcrumb("fetch", `fetch ${method} ${safeUrl} → error (${Math.round(duration)}ms)`, now);
              }
            }
          } catch {
            // 诊断上报错误绝不掩盖原始 fetch 异常
          }
          throw err;
        }

        try {
          const now = performance.now();
          const duration = now - start;
          if (state.active && !isSelf && reqGen === state.generation) {
            if (hasFlag("runtime")) {
              if (response.status >= 400) {
                const breadcrumbs = snapshotBreadcrumbs(now);
                reportIssue({
                  ruleId: "runtime.fetch-error",
                  category: "runtime",
                  severity: response.status >= 500 ? "error" : "warn",
                  message: tr(
                    `接口异常 ${response.status}：${method} ${safeUrl}`,
                    `HTTP ${response.status}: ${method} ${safeUrl}`,
                  ),
                  detail: `${Math.round(duration)} ms`,
                  route: reqRoute,
                  dedupeKey: `runtime.fetch-error|${reqRoute}|${method}|${safeUrl}|${response.status}`,
                  context: buildDiagnosticContext({ kind: "network", breadcrumbs }),
                  live: true,
                });
              } else if (duration >= state.slowRequestMs && !isExemptLongOperation(response, isSameOriginRequest, fallbackLongOp)) {
                const breadcrumbs = snapshotBreadcrumbs(now);
                reportIssue({
                  ruleId: "runtime.fetch-slow",
                  category: "runtime",
                  severity: "warn",
                  message: tr(
                    `慢接口（${Math.round(duration)} ms）：${method} ${safeUrl}`,
                    `Slow request (${Math.round(duration)} ms): ${method} ${safeUrl}`,
                  ),
                  detail: `status=${response.status}, threshold=${state.slowRequestMs} ms`,
                  route: reqRoute,
                  dedupeKey: `runtime.fetch-slow|${reqRoute}|${method}|${safeUrl}`,
                  durationMs: Math.round(duration),
                  context: buildDiagnosticContext({ kind: "network", breadcrumbs }),
                  live: true,
                });
              }
            }
            pushBreadcrumb("fetch", `fetch ${method} ${safeUrl} → ${response.status} (${Math.round(duration)}ms)`, now);
          }
        } catch {
          // 诊断上报错误绝不破坏调用方拿到的原生 Response
        }

        return response;
      };
      state.origFetch = orig;
      state.wrappedFetch = wrapped;
      window.fetch = wrapped;
    }
  }

  function restoreGlobalWrappers() {
    if (state.wrappedFetch && window.fetch === state.wrappedFetch && state.origFetch) {
      window.fetch = state.origFetch;
    }
    state.wrappedFetch = null;
    state.origFetch = null;

    if (state.wrappedConsoleError && console.error === state.wrappedConsoleError && state.origConsoleError) {
      console.error = state.origConsoleError;
    }
    state.wrappedConsoleError = null;
    state.origConsoleError = null;
  }

  // ──────────────────────── 4. 悬浮胶囊、抽屉与模态弹窗适配 UI ────────────────────────

  function promoteTopLayer() {
    const root = state.ui?.root;
    if (!root || !root.isConnected || typeof root.showPopover !== "function") return;
    try {
      if (root.matches(":popover-open")) root.hidePopover();
      root.showPopover();
    } catch {
      // 降级为 fixed z-index
    }
  }

  function syncOverlayHost() {
    const ui = state.ui;
    if (!ui || !document.body) return;
    let activeModal = null;
    try {
      const modals = document.querySelectorAll("dialog:modal");
      if (modals.length > 0) activeModal = modals[modals.length - 1];
    } catch {
      // 不支持 :modal 伪类的旧浏览器按普通 body 挂载
    }
    const desiredHost = activeModal && activeModal.isConnected ? activeModal : document.body;
    if (ui.root.parentElement !== desiredHost) {
      desiredHost.append(ui.root);
      promoteTopLayer();
    } else if (!ui.root.isConnected) {
      document.body.append(ui.root);
      promoteTopLayer();
    }
  }

  function ensureUi() {
    if (state.ui && state.ui.root.isConnected) {
      syncOverlayHost();
      return state.ui;
    }

    const existing = document.getElementById("np-web-monitor-root");
    if (existing) existing.remove();

    const root = document.createElement("div");
    root.id = "np-web-monitor-root";
    root.className = "npwm-root";
    root.setAttribute("data-permanent", "");
    root.setAttribute("data-np-wm-ignore", "");
    if ("popover" in HTMLElement.prototype) {
      root.setAttribute("popover", "manual");
    }

    const stopHostPropagation = (e) => {
      e.stopPropagation();
    };

    const highlight = document.createElement("div");
    highlight.className = "npwm-highlight";
    highlight.hidden = true;
    const highlightTag = document.createElement("div");
    highlightTag.className = "npwm-highlight__tag";
    highlight.append(highlightTag);

    const toast = document.createElement("div");
    toast.className = "npwm-toast";
    toast.hidden = true;
    toast.setAttribute("role", "status");
    const toastHead = document.createElement("div");
    toastHead.className = "npwm-toast__head";
    const toastMsg = document.createElement("div");
    toastMsg.className = "npwm-toast__msg";
    toast.append(toastHead, toastMsg);
    toast.addEventListener("pointerdown", stopHostPropagation);
    toast.addEventListener("click", (e) => {
      e.stopPropagation();
      toast.hidden = true;
      state.drawerOpen = true;
      renderUi();
    });

    const capsule = document.createElement("button");
    capsule.type = "button";
    capsule.className = "npwm-capsule";
    capsule.setAttribute("aria-label", tr("切换 Web Monitor 面板", "Toggle Web Monitor panel"));
    const dot = document.createElement("span");
    dot.className = "npwm-dot";
    const titleSpan = document.createElement("span");
    titleSpan.textContent = "Web Monitor";
    const countsSpan = document.createElement("span");
    countsSpan.className = "npwm-counts";
    capsule.append(dot, titleSpan, countsSpan);
    capsule.addEventListener("pointerdown", stopHostPropagation);
    capsule.addEventListener("click", (e) => {
      e.stopPropagation();
      state.drawerOpen = !state.drawerOpen;
      if (state.drawerOpen) toast.hidden = true;
      renderUi();
    });

    const drawer = document.createElement("section");
    drawer.className = "npwm-drawer";
    drawer.hidden = true;
    drawer.setAttribute("aria-label", tr("Web Monitor 诊断列表", "Web Monitor diagnostics"));
    drawer.addEventListener("pointerdown", stopHostPropagation);
    drawer.addEventListener("click", stopHostPropagation);

    const dHead = document.createElement("div");
    dHead.className = "npwm-drawer__head";
    const dTitle = document.createElement("div");
    dTitle.className = "npwm-drawer__title";
    dTitle.textContent = "Web Monitor";
    const dActions = document.createElement("div");
    dActions.className = "npwm-drawer__actions";

    const scanBtn = makeBtn(tr("重扫", "Scan"), () => scanDom());
    const copyBtn = makeBtn(tr("复制报告", "Copy"), async () => {
      const md = exportMarkdown();
      try {
        await navigator.clipboard.writeText(md);
        copyBtn.textContent = tr("已复制", "Copied");
        window.setTimeout(() => { copyBtn.textContent = tr("复制报告", "Copy"); }, 1500);
      } catch {
        console.info(md);
        copyBtn.textContent = tr("已输出控制台", "Logged");
        window.setTimeout(() => { copyBtn.textContent = tr("复制报告", "Copy"); }, 1500);
      }
    });
    const clearBtn = makeBtn(tr("清空", "Clear"), () => clearDiagnostics());
    const settingsLink = document.createElement("a");
    settingsLink.className = "npwm-btn";
    settingsLink.href = "/admin/web-monitor";
    settingsLink.textContent = tr("设置", "Settings");
    const closeBtn = makeBtn("×", () => {
      state.drawerOpen = false;
      hideHighlight();
      renderUi();
    });
    closeBtn.setAttribute("aria-label", tr("关闭面板", "Close panel"));

    dActions.append(scanBtn, copyBtn, clearBtn, settingsLink, closeBtn);
    dHead.append(dTitle, dActions);

    const filters = document.createElement("div");
    filters.className = "npwm-filters";
    const filterButtons = new Map();
    for (const key of ["all", "interaction", "npui", "layout", "runtime"]) {
      const fb = makeBtn(CAT_LABELS[key], () => {
        state.filterCategory = key;
        renderUi();
      });
      filterButtons.set(key, fb);
      filters.append(fb);
    }
    const pageToggle = makeBtn(tr("仅本页", "This page"), () => {
      state.currentPageOnly = !state.currentPageOnly;
      renderUi();
    });
    filters.append(pageToggle);

    const list = document.createElement("div");
    list.className = "npwm-list";

    const dFoot = document.createElement("div");
    dFoot.className = "npwm-drawer__foot";
    const footInfo = document.createElement("span");
    const resetIgnoreBtn = makeBtn(tr("恢复已忽略规则", "Reset ignored"), () => {
      state.ignoredRules.clear();
      saveIgnoredRules();
      scanDom();
    });
    dFoot.append(footInfo, resetIgnoreBtn);

    drawer.append(dHead, filters, list, dFoot);
    root.append(highlight, toast, drawer, capsule);

    state.ui = {
      root,
      capsule,
      countsSpan,
      toast,
      toastHead,
      toastMsg,
      drawer,
      filterButtons,
      pageToggle,
      list,
      footInfo,
      resetIgnoreBtn,
      highlight,
      highlightTag,
    };

    syncOverlayHost();
    return state.ui;
  }

  function makeBtn(label, onClick) {
    const b = document.createElement("button");
    b.type = "button";
    b.className = "npwm-btn";
    b.textContent = label;
    b.addEventListener("click", onClick);
    return b;
  }

  function pulseCapsule() {
    const ui = state.ui;
    if (!ui) return;
    ui.capsule.classList.add("is-pulse");
    window.setTimeout(() => ui.capsule.classList.remove("is-pulse"), 360);
  }

  function showToast(issue) {
    if (!state.active || !state.showBadge || state.drawerOpen) return;
    const ui = ensureUi();
    ui.toast.dataset.severity = issue.severity;
    ui.toastHead.replaceChildren(
      makePill(SEV_LABELS[issue.severity] || issue.severity, issue.severity),
      document.createTextNode(` ${issue.ruleId}`),
    );
    ui.toastMsg.textContent = issue.message;
    ui.toast.hidden = false;
    if (state.toastTimer) clearTimeout(state.toastTimer);
    state.toastTimer = window.setTimeout(() => {
      ui.toast.hidden = true;
    }, 4500);
  }

  function makePill(text, tone) {
    const span = document.createElement("span");
    span.className = `npwm-pill npwm-pill--${tone}`;
    span.textContent = text;
    return span;
  }

  function highlightElement(el, tagText) {
    if (!(el instanceof Element) || !el.isConnected) return;
    const ui = ensureUi();
    const rect = el.getBoundingClientRect();
    if (rect.width === 0 && rect.height === 0) return;
    ui.highlight.style.left = `${Math.max(0, rect.left)}px`;
    ui.highlight.style.top = `${Math.max(0, rect.top)}px`;
    ui.highlight.style.width = `${rect.width}px`;
    ui.highlight.style.height = `${rect.height}px`;
    ui.highlightTag.textContent = `${tagText} · ${Math.round(rect.width)}×${Math.round(rect.height)}`;
    ui.highlight.hidden = false;
    promoteTopLayer();
  }

  function hideHighlight() {
    if (state.ui) state.ui.highlight.hidden = true;
  }

  function filteredIssues(opts = {}) {
    const cat = opts.category ?? state.filterCategory;
    const sev = opts.severity ?? "all";
    const pageOnly = opts.currentPageOnly ?? state.currentPageOnly;
    const route = currentRoute();
    return state.issues.filter((i) => {
      if (state.ignoredRules.has(i.ruleId)) return false;
      if (pageOnly && i.route !== route) return false;
      if (cat && cat !== "all" && i.category !== cat) return false;
      if (sev && sev !== "all" && i.severity !== sev) return false;
      return true;
    });
  }

  function getSummary(currentPageOnly = true) {
    const list = filteredIssues({ category: "all", severity: "all", currentPageOnly });
    const summary = {
      total: list.length,
      error: 0,
      warn: 0,
      hint: 0,
      byCategory: { interaction: 0, npui: 0, layout: 0, runtime: 0 },
    };
    for (const item of list) {
      if (item.severity === "error") summary.error += 1;
      else if (item.severity === "warn") summary.warn += 1;
      else summary.hint += 1;
      if (item.category in summary.byCategory) summary.byCategory[item.category] += 1;
    }
    return summary;
  }

  function renderUi() {
    if (!state.active || !document.body) return;
    const ui = ensureUi();
    ui.capsule.hidden = !state.showBadge;

    const summary = getSummary(true);
    ui.capsule.dataset.state = summary.error > 0
      ? "error"
      : summary.warn > 0
        ? "warn"
        : summary.hint > 0
          ? "hint"
          : "ok";

    ui.countsSpan.replaceChildren();
    if (summary.total === 0) {
      ui.countsSpan.append(makePill("0", "ok"));
    } else {
      if (summary.error > 0) ui.countsSpan.append(makePill(`E ${summary.error}`, "error"));
      if (summary.warn > 0) ui.countsSpan.append(makePill(`W ${summary.warn}`, "warn"));
      if (summary.hint > 0) ui.countsSpan.append(makePill(`H ${summary.hint}`, "hint"));
    }

    ui.drawer.hidden = !state.drawerOpen;
    if (!state.drawerOpen) {
      if (ui.list.childElementCount > 0) ui.list.replaceChildren();
      return;
    }

    for (const [key, btn] of ui.filterButtons) {
      btn.classList.toggle("is-active", state.filterCategory === key);
    }
    ui.pageToggle.classList.toggle("is-active", state.currentPageOnly);

    const items = filteredIssues();
    const frag = document.createDocumentFragment();
    if (items.length === 0) {
      const empty = document.createElement("div");
      empty.className = "npwm-empty";
      empty.textContent = tr("当前筛选范围内未发现前端问题。", "No frontend issues found in current filter.");
      frag.append(empty);
    } else {
      for (const item of items) {
        const card = document.createElement("div");
        card.className = "npwm-item";
        card.dataset.severity = item.severity;

        const top = document.createElement("div");
        top.className = "npwm-item__top";
        const meta = document.createElement("div");
        meta.className = "npwm-item__meta";
        meta.append(
          makePill(SEV_LABELS[item.severity] || item.severity, item.severity),
          makeCode(item.ruleId),
        );
        if (item.count > 1) meta.append(makePill(`×${item.count}`, "hint"));
        top.append(meta);

        const msg = document.createElement("div");
        msg.className = "npwm-item__msg";
        msg.textContent = item.message;

        card.append(top, msg);
        if (item.selector || item.detail) {
          const det = document.createElement("div");
          det.className = "npwm-item__detail";
          det.textContent = [item.selector, item.detail].filter(Boolean).join(" · ");
          card.append(det);
        }

        const ctxBlock = renderContextBlock(item);
        if (ctxBlock) {
          card.append(ctxBlock);
        }

        const foot = document.createElement("div");
        foot.className = "npwm-item__foot";
        const routeSpan = document.createElement("span");
        routeSpan.className = "npwm-item__detail";
        routeSpan.textContent = item.route;

        const ops = document.createElement("div");
        ops.className = "npwm-item__ops";
        const targetRef = item.elementRef;
        const targetEl = targetRef?.deref();
        if (targetEl && targetEl.isConnected) {
          const locateBtn = makeBtn(tr("定位", "Locate"), () => {
            const cur = targetRef?.deref();
            if (!cur || !cur.isConnected) return;
            cur.scrollIntoView({ behavior: "smooth", block: "center" });
            window.setTimeout(() => highlightElement(cur, item.ruleId), 150);
          });
          ops.append(locateBtn);
          card.addEventListener("mouseenter", () => {
            const cur = targetRef?.deref();
            if (cur && cur.isConnected) highlightElement(cur, item.ruleId);
          });
          card.addEventListener("mouseleave", hideHighlight);
        }
        const ignoreBtn = makeBtn(tr("忽略此类", "Ignore"), () => {
          state.ignoredRules.add(item.ruleId);
          saveIgnoredRules();
          hideHighlight();
          renderUi();
        });
        ops.append(ignoreBtn);
        foot.append(routeSpan, ops);
        card.append(foot);
        frag.append(card);
      }
    }
    ui.list.replaceChildren(frag);

    ui.footInfo.textContent = tr(
      `模式：${state.mode} · 慢交互 ≥ ${state.interactionWarnMs}ms · 慢接口 ≥ ${state.slowRequestMs}ms`,
      `Mode: ${state.mode} · Slow click ≥ ${state.interactionWarnMs}ms · Slow fetch ≥ ${state.slowRequestMs}ms`,
    );
    ui.resetIgnoreBtn.hidden = state.ignoredRules.size === 0;
  }

  function makeCode(text) {
    const el = document.createElement("code");
    el.className = "npwm-code";
    el.textContent = text;
    return el;
  }

  function appendContextSection(container, title, lines) {
    if (!lines || lines.length === 0) return;
    const sec = document.createElement("div");
    sec.className = "npwm-context__section";
    const lbl = document.createElement("div");
    lbl.className = "npwm-context__label";
    lbl.textContent = title;
    sec.append(lbl);
    for (const line of lines) {
      const row = document.createElement("div");
      row.className = "npwm-context__line";
      row.textContent = line;
      sec.append(row);
    }
    container.append(sec);
  }

  function formatBreakdownSummary(b) {
    if (!b) return "";
    const blocking = b.blockingMs === null ? "blocking=?" : `blocking=${b.blockingMs}ms`;
    const parts = [`total=${b.totalMs}ms`, blocking, `js=${b.scriptMs}ms`];
    if (b.forcedLayoutMs > 0) parts[2] += ` (forcedLayout=${b.forcedLayoutMs}ms)`;
    if (b.styleLayoutMs > 0) parts.push(`layout=${b.styleLayoutMs}ms`);
    else if (b.renderMs > 0) parts.push(`render=${b.renderMs}ms`);
    return parts.join(" · ");
  }

  function renderContextBlock(item) {
    const ctx = item.context;
    if (!hasDiagnosticContent(ctx)) return null;

    const details = document.createElement("details");
    details.className = "npwm-context";
    details.open = Boolean(item.contextOpen);
    details.addEventListener("toggle", () => {
      item.contextOpen = details.open;
    });

    const summary = document.createElement("summary");
    summary.className = "npwm-context__summary";
    summary.textContent = tr("诊断上下文", "Diagnostics");

    const body = document.createElement("div");
    body.className = "npwm-context__body";

    if (ctx.breakdown) {
      appendContextSection(body, tr("阶段耗时", "Breakdown"), [formatBreakdownSummary(ctx.breakdown)]);
    }
    if (Array.isArray(ctx.scripts) && ctx.scripts.length > 0) {
      const scriptLines = ctx.scripts.map((s) => {
        const badges = [`${s.durationMs}ms`];
        if (s.forcedLayoutMs > 0) badges.push(`forcedLayout=${s.forcedLayoutMs}ms`);
        if (s.isExtension) badges.push("[EXT]");
        if (s.isSelf) badges.push("[SELF]");
        const loc = s.url ? ` @ ${s.url}${s.charPos >= 0 ? `#char=${s.charPos}` : ""}` : "";
        const via = s.invoker ? ` via ${s.invokerType ? `${s.invokerType}: ${s.invoker}` : s.invoker}` : "";
        return `${badges.join(" ")} · ${s.fn}${loc}${via}`;
      });
      appendContextSection(body, tr("责任脚本", "Top Scripts"), scriptLines);
    }
    if (Array.isArray(ctx.stack) && ctx.stack.length > 0) {
      const stackTitle = ctx.stackSource === "callsite"
        ? tr("调用位置", "Call Site")
        : tr("调用栈", "Stack");
      appendContextSection(body, stackTitle, ctx.stack);
    }
    if (Array.isArray(ctx.breadcrumbs) && ctx.breadcrumbs.length > 0) {
      appendContextSection(body, tr("前置轨迹", "Trail"), ctx.breadcrumbs);
    }

    details.append(summary, body);
    return details;
  }

  function exportMarkdown() {
    const items = filteredIssues({ category: "all", severity: "all", currentPageOnly: state.currentPageOnly });
    const lines = [
      `## NetPress Web Monitor Report (${currentRoute()})`,
      `- Mode: ${state.mode} | Total: ${items.length}`,
      "",
    ];
    for (const item of items) {
      lines.push(`- **[${item.severity.toUpperCase()}] \`${item.ruleId}\`** (${item.category}, ×${item.count}): ${sanitizeMarkdownText(item.message)}`);
      if (item.selector) {
        const det = item.detail ? ` — ${sanitizeMarkdownText(item.detail)}` : "";
        lines.push(`  - Target: \`${sanitizeMarkdownCode(item.selector)}\`${det}`);
      } else if (item.detail) {
        lines.push(`  - Detail: ${sanitizeMarkdownText(item.detail)}`);
      }
      const ctx = item.context;
      if (ctx) {
        if (ctx.breakdown) {
          lines.push(`  - Breakdown: ${formatBreakdownSummary(ctx.breakdown)}`);
        }
        if (Array.isArray(ctx.scripts) && ctx.scripts.length > 0) {
          lines.push("  - Top Scripts:");
          for (const s of ctx.scripts) {
            const forced = s.forcedLayoutMs > 0 ? ` (forcedLayout \`${s.forcedLayoutMs} ms\`)` : "";
            const ext = s.isExtension ? " [extension]" : "";
            const self = s.isSelf ? " [self]" : "";
            const loc = s.url ? ` @ \`${sanitizeMarkdownCode(s.url)}${s.charPos >= 0 ? `#char=${s.charPos}` : ""}\`` : "";
            const via = s.invoker ? ` via \`${sanitizeMarkdownCode(s.invokerType ? `${s.invokerType}: ${s.invoker}` : s.invoker)}\`` : "";
            lines.push(`    - \`${s.durationMs} ms\`${forced}${ext}${self} \`${sanitizeMarkdownCode(s.fn)}\`${loc}${via}`);
          }
        }
        if (Array.isArray(ctx.stack) && ctx.stack.length > 0) {
          lines.push(`  - ${ctx.stackSource === "callsite" ? "Call Site" : "Stack"}:`);
          for (const frame of ctx.stack) {
            lines.push(`    - \`${sanitizeMarkdownCode(frame)}\``);
          }
        }
        if (Array.isArray(ctx.breadcrumbs) && ctx.breadcrumbs.length > 0) {
          lines.push(`  - Trail: ${ctx.breadcrumbs.map((b) => `\`${sanitizeMarkdownCode(b)}\``).join(" → ")}`);
        }
      }
    }
    return lines.join("\n");
  }

  // ──────────────────────── 5. 启停生命周期与 Blazor 增强导航同步 ────────────────────────

  function clearDiagnostics(skipRender = false) {
    const now = performance.now();
    state.generation += 1;
    state.epochMinStartTime = now;
    state.issues = [];
    state.byKey.clear();
    if (state.toastTimer) {
      clearTimeout(state.toastTimer);
      state.toastTimer = 0;
    }
    if (state.ui) state.ui.toast.hidden = true;
    for (const id of state.pendingDeadTimers) clearTimeout(id);
    state.pendingDeadTimers.clear();
    clearBreadcrumbs();
    const route = currentRoute();
    state.lastRecordedRoute = route;
    state.routeHistory = [{ startTime: now, route }];
    hideHighlight();
    if (!skipRender && state.active) {
      renderUi();
    }
  }

  function recordDialogBreadcrumb(dialog, isOpen) {
    if (!(dialog instanceof HTMLDialogElement) || isIgnoredNode(dialog)) return;
    const prev = state.dialogOpenState.get(dialog);
    if (prev === isOpen) return;
    state.dialogOpenState.set(dialog, isOpen);
    pushBreadcrumb("dialog", `dialog ${isOpen ? "open" : "close"} ${describeBreadcrumbTarget(dialog)}`);
  }

  function isMonitorOnlyChildMutation(rec) {
    if (rec.type !== "childList") return false;
    if (rec.addedNodes.length === 0 && rec.removedNodes.length === 0) return false;
    for (const n of rec.addedNodes) {
      if (!isIgnoredNode(n)) return false;
    }
    for (const n of rec.removedNodes) {
      if (!isIgnoredNode(n)) return false;
    }
    return true;
  }

  function activate() {
    if (state.active || state.disposed) return;
    state.active = true;
    state.activatedAt = performance.now();
    state.epochMinStartTime = state.hasActivatedOnce ? state.activatedAt : 0;
    state.lastRecordedRoute = currentRoute();
    state.routeHistory = [{ startTime: state.epochMinStartTime, route: state.lastRecordedRoute }];
    const ac = new AbortController();
    state.activeAbort = ac;

    installRuntimeProbes(ac.signal);
    installInteractionProbes(ac.signal);
    state.hasActivatedOnce = true;

    document.addEventListener(
      "close",
      (e) => {
        if (e.target instanceof HTMLDialogElement) {
          recordDialogBreadcrumb(e.target, false);
          if (state.ui && e.target.contains(state.ui.root) && document.body) {
            document.body.append(state.ui.root);
            promoteTopLayer();
          }
        }
      },
      { capture: true, signal: ac.signal },
    );

    window.addEventListener(
      "resize",
      () => {
        hideHighlight();
        scheduleScan(300);
      },
      { passive: true, signal: ac.signal },
    );

    const mountDom = () => {
      if (!state.active || !document.body) return;
      ensureUi();

      const observer = new MutationObserver((records) => {
        if (!state.active) return;
        let hasAppMutation = false;
        let appRecordCount = 0;
        let dialogChanged = false;
        for (const rec of records) {
          if (isIgnoredNode(rec.target) || isMonitorOnlyChildMutation(rec)) continue;
          hasAppMutation = true;
          appRecordCount += 1;
          if (rec.type === "attributes" && rec.attributeName === "open" && rec.target instanceof HTMLDialogElement) {
            dialogChanged = true;
            recordDialogBreadcrumb(rec.target, rec.target.open);
          }
          for (const added of rec.addedNodes) {
            if (added instanceof HTMLDialogElement) {
              dialogChanged = true;
              if (added.open) recordDialogBreadcrumb(added, true);
            }
          }
          for (const removed of rec.removedNodes) {
            if (removed instanceof HTMLDialogElement) {
              dialogChanged = true;
              if (state.dialogOpenState.get(removed) === true) recordDialogBreadcrumb(removed, false);
            }
          }
        }
        if (!hasAppMutation) return;
        state.mutationSeq += 1;
        if (appRecordCount >= 50) {
          pushBreadcrumb("dom", `dom-burst (${appRecordCount} mutations)`);
        }
        if (dialogChanged) {
          syncOverlayHost();
          scheduleScan(80);
        } else {
          if (state.ui && !state.ui.root.isConnected && document.body) syncOverlayHost();
          scheduleScan(260);
        }
      });

      observer.observe(document.body, {
        childList: true,
        subtree: true,
        attributes: true,
        attributeFilter: [
          "open", "class", "disabled", "aria-disabled", "hidden", "src",
          "aria-expanded", "aria-pressed", "aria-selected", "aria-checked", "aria-current",
        ],
      });
      state.mutationObserver = observer;
      renderUi();
      scheduleScan(150);
    };

    if (document.readyState === "loading") {
      document.addEventListener("DOMContentLoaded", mountDom, { once: true, signal: ac.signal });
    } else {
      mountDom();
    }
  }

  function deactivate(clearExistingIssues = false) {
    if (!state.active) {
      if (clearExistingIssues) clearDiagnostics(true);
      return;
    }
    state.active = false;
    state.generation += 1;
    state.longFrameMode = "none";
    state.supportsEventTiming = false;

    if (state.scanTimer) {
      clearTimeout(state.scanTimer);
      state.scanTimer = 0;
    }
    if (state.toastTimer) {
      clearTimeout(state.toastTimer);
      state.toastTimer = 0;
    }
    for (const id of state.pendingDeadTimers) clearTimeout(id);
    state.pendingDeadTimers.clear();

    state.activeAbort?.abort();
    state.activeAbort = null;

    state.mutationObserver?.disconnect();
    state.mutationObserver = null;

    for (const obs of state.perfObservers) {
      try { obs.disconnect(); } catch { /* ignore */ }
    }
    state.perfObservers = [];

    clearBreadcrumbs();
    restoreGlobalWrappers();
    if (clearExistingIssues) {
      clearDiagnostics(true);
    }

    if (state.ui) {
      try {
        if (state.ui.root.matches(":popover-open")) state.ui.root.hidePopover();
      } catch { /* ignore */ }
      state.ui.root.remove();
      state.ui = null;
    }
    state.drawerOpen = false;
  }

  function syncFromDom() {
    if (state.disposed) return;
    const hasMarker = readConfigFromDom();
    if (!hasMarker) {
      deactivate(true);
      return;
    }
    if (!state.active) {
      activate();
    } else {
      const nextRoute = currentRoute();
      if (nextRoute !== state.lastRecordedRoute) {
        const now = performance.now();
        state.lastRecordedRoute = nextRoute;
        state.recentInputs = [];
        recordRouteEpoch(nextRoute, now);
        pushBreadcrumb("nav", `nav ${nextRoute}`, now);
      }
      syncOverlayHost();
      renderUi();
      scheduleScan(120);
    }
  }

  const onEnhancedLoad = () => syncFromDom();

  function dispose() {
    if (state.disposed) return;
    state.disposed = true;
    deactivate(true);
    state.navAbort?.abort();
    state.navAbort = null;
    try {
      window.Blazor?.removeEventListener?.("enhancedload", onEnhancedLoad);
    } catch { /* ignore */ }
    if (window.__npWebMonitor && window.__npWebMonitor.moduleUrl === MODULE_URL) {
      delete window.__npWebMonitor;
    }
  }

  // ──────────────────────── 6. 公开 API（供 DevTools、设置页与 Playwright 读取） ────────────────────────

  function toPlainIssue(item) {
    const plain = {
      ruleId: item.ruleId,
      category: item.category,
      severity: item.severity,
      message: item.message,
      detail: item.detail,
      route: item.route,
      selector: item.selector,
      count: item.count,
      firstAt: item.firstAt,
      lastAt: item.lastAt,
    };
    const ctx = cloneContext(item.context);
    if (ctx) {
      plain.context = ctx;
    }
    return plain;
  }

  const api = {
    version: "1.0",
    moduleUrl: MODULE_URL,
    get active() { return state.active; },
    get mode() { return state.mode; },
    get capabilities() {
      return {
        loaf: state.longFrameMode === "loaf",
        longFrame: state.longFrameMode,
        eventTiming: state.supportsEventTiming,
      };
    },
    getIssues(filter = {}) {
      return filteredIssues({
        category: filter.category ?? "all",
        severity: filter.severity ?? "all",
        currentPageOnly: filter.currentPageOnly ?? true,
      }).map(toPlainIssue);
    },
    getBreadcrumbs() {
      return readAllBreadcrumbs();
    },
    getSummary(currentPageOnly = true) {
      return getSummary(currentPageOnly);
    },
    scanNow() {
      scanDom();
      return getSummary(true);
    },
    clear() {
      clearDiagnostics();
    },
    open() {
      if (!state.active) return;
      state.drawerOpen = true;
      renderUi();
    },
    close() {
      state.drawerOpen = false;
      hideHighlight();
      renderUi();
    },
    toggle() {
      if (!state.active) return;
      state.drawerOpen = !state.drawerOpen;
      renderUi();
    },
    ignoreRule(ruleId) {
      if (typeof ruleId === "string" && ruleId) {
        state.ignoredRules.add(ruleId);
        saveIgnoredRules();
        renderUi();
      }
    },
    resetIgnored() {
      state.ignoredRules.clear();
      saveIgnoredRules();
      scanDom();
    },
    applyConfig(next) {
      if (!next || typeof next !== "object") return;
      const flags = [];
      if (next.monitorInteractions) flags.push("interactions");
      if (next.monitorNpuiContract) flags.push("npui");
      if (next.monitorLayout) flags.push("layout");
      if (next.monitorRuntime) flags.push("runtime");
      state.flags = new Set(flags);
      if (typeof next.showFloatingBadge === "boolean") state.showBadge = next.showFloatingBadge;
      if (Number.isFinite(next.interactionWarnMs)) state.interactionWarnMs = next.interactionWarnMs;
      if (Number.isFinite(next.slowRequestMs)) state.slowRequestMs = next.slowRequestMs;
      // 同步回写 DOM marker，避免后续 hashchange / np:content-replaced 重新读回旧属性。
      const marker = document.querySelector("script[data-np-wm], [data-np-wm]");
      if (marker) {
        marker.setAttribute("data-np-wm-flags", flags.join(","));
        marker.setAttribute("data-np-wm-badge", state.showBadge ? "1" : "0");
        marker.setAttribute("data-np-wm-interaction-ms", String(state.interactionWarnMs));
        marker.setAttribute("data-np-wm-slow-ms", String(state.slowRequestMs));
      }
      if (state.active) {
        renderUi();
        scheduleScan(80);
      }
    },
    refreshFromDom: syncFromDom,
    dispose,
    exportMarkdown,
    exportJson() {
      return JSON.stringify({
        route: currentRoute(),
        mode: state.mode,
        summary: getSummary(state.currentPageOnly),
        issues: filteredIssues().map(toPlainIssue),
      }, null, 2);
    },
  };

  window.__npWebMonitor = api;

  const navAc = new AbortController();
  state.navAbort = navAc;
  document.addEventListener("blazor:enhancedload", onEnhancedLoad, { signal: navAc.signal });
  document.addEventListener("np:content-replaced", onEnhancedLoad, { signal: navAc.signal });
  window.addEventListener("popstate", onEnhancedLoad, { signal: navAc.signal });
  window.addEventListener("hashchange", onEnhancedLoad, { signal: navAc.signal });
  try {
    window.Blazor?.addEventListener?.("enhancedload", onEnhancedLoad);
  } catch { /* ignore */ }

  syncFromDom();
})();

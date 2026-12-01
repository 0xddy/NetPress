// 即时搜索（照 WordPress updates.js 的插件搜索）：边输入边搜，不用回车。
// 挂载：[data-np-live-search]（搜索框本身，或包着搜索框的元素），属性：
//   data-np-live-target="选择器|选择器"：搜到后用新页面里的同名元素换掉这些（服务端渲染，一处说了算）；新页面里没有的就藏起来
//   data-np-live-delay：防抖毫秒（插件列表 500、安装插件 1000）；data-np-live-min：最少字数（2；删到比它少时还会再搜一次，回到全部）
//   data-np-live-loading="选择器"：搜索中给这些元素加 is-loading（安装插件页藏起结果、露出转圈）
//   data-np-live-found="找到 %d 个" / data-np-live-none="没找到"：播报；数字取新页面里 [data-np-live-count] 的值
// 地址用 history.replaceState 跟上（刷新、收藏都对）；Esc 清空；表单提交（回车）也走这里，不整页刷新。没有脚本时就是普通 GET 表单。

import { __ } from "@netpress/i18n";

import { speak } from "./speak";
import { closestFrom } from "./util";

const DESC_ID = "np-live-search-desc";

interface State {
  timer: number;
  term: string;
  previousLength: number;
  request: AbortController | null;
}

const states = new WeakMap<HTMLElement, State>();
let installed = false;

/** 装上（幂等）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("input", onInput);
    document.addEventListener("keyup", onKeyUp);
    document.addEventListener("submit", onSubmit, true);
  }

  for (const host of document.querySelectorAll<HTMLElement>("[data-np-live-search]")) {
    const input = inputOf(host);
    if (input === null) {
      continue;
    }

    describe(input);
    if (!states.has(host)) {
      states.set(host, {
        timer: 0,
        term: input.value,
        previousLength: input.value.length,
        request: null,
      });
    }
  }
}

/** 说明「搜索结果会随着您的输入而不断更新。」（WordPress 的 #live-search-desc，只给读屏）。 */
function describe(input: HTMLInputElement): void {
  if (document.getElementById(DESC_ID) === null) {
    const desc = document.createElement("span");
    desc.id = DESC_ID;
    desc.className = "np-sr";
    desc.textContent = __("Livesearch.SearchResultsWillBeUpdatedAsYouType");
    document.body.append(desc);
  }

  input.setAttribute("aria-describedby", DESC_ID);
}

function inputOf(host: HTMLElement): HTMLInputElement | null {
  if (host instanceof HTMLInputElement) {
    return host;
  }

  return host.querySelector<HTMLInputElement>("input[type='search'], input[type='text']");
}

function hostOf(target: EventTarget | null): HTMLElement | null {
  const host = closestFrom(target, "[data-np-live-search]");
  if (host === null || !(target instanceof HTMLInputElement) || inputOf(host) !== target) {
    return null;
  }

  return host;
}

function onInput(event: Event): void {
  const host = hostOf(event.target);
  if (host !== null) {
    schedule(host);
  }
}

function onKeyUp(event: KeyboardEvent): void {
  const host = hostOf(event.target);
  if (host === null) {
    return;
  }

  // Esc 清空（WordPress：keyup 27 时清掉输入再搜）
  if (event.key === "Escape") {
    (event.target as HTMLInputElement).value = "";
    schedule(host);
  }
}

function onSubmit(event: SubmitEvent): void {
  const form = event.target;
  if (!(form instanceof HTMLFormElement)) {
    return;
  }

  const host =
    [...form.querySelectorAll<HTMLElement>("[data-np-live-search]")].find(
      (h) => inputOf(h)?.form === form,
    ) ??
    [...document.querySelectorAll<HTMLElement>("[data-np-live-search]")].find(
      (h) => inputOf(h)?.form === form,
    );
  if (host === undefined) {
    return;
  }

  // 回车：不整页提交，立刻搜（WordPress 的 .search-plugins submit → trigger('input')）
  event.preventDefault();
  event.stopPropagation();
  const state = states.get(host);
  if (state !== undefined) {
    window.clearTimeout(state.timer);
    state.term = "\u0000";
  }

  void run(host, true);
}

function schedule(host: HTMLElement): void {
  const state = states.get(host);
  if (state === undefined) {
    return;
  }

  window.clearTimeout(state.timer);
  const delay = Number(host.dataset["npLiveDelay"] ?? "500");
  const scheduledFor = location.pathname + location.search;
  state.timer = window.setTimeout(
    () => {
      if (host.isConnected && location.pathname + location.search === scheduledFor) void run(host, false);
    },
    Number.isFinite(delay) ? delay : 500,
  );
}

/** 用表单当前的值拼出搜索地址。 */
export function searchUrl(input: HTMLInputElement): URL {
  const form = input.form;
  const url = new URL(form?.getAttribute("action") ?? location.pathname, location.href);
  const params = new URLSearchParams();
  if (form !== null) {
    for (const [key, value] of new FormData(form)) {
      if (typeof value === "string" && !(key === input.name && value.length === 0)) {
        params.append(key, value);
      }
    }
  } else if (input.value.length > 0) {
    params.set(input.name, input.value);
  }

  if (input.value.length === 0) {
    params.delete(input.name);
  }

  url.search = params.toString();
  return url;
}

/** 新页面里的元素换掉当前页面的同名元素；新页面里没有的藏起来。 */
export function swap(doc: Document, selectors: readonly string[]): void {
  for (const selector of selectors) {
    const current = document.querySelector(selector);
    const next = doc.querySelector(selector);
    if (current === null) {
      continue;
    }

    if (next === null) {
      (current as HTMLElement).hidden = true;
      continue;
    }

    current.replaceWith(document.importNode(next, true));
  }

  // 换进来的内容要重新挂一遍行为（全选框的状态等）
  document.dispatchEvent(new CustomEvent("np:content-replaced"));
}

async function run(host: HTMLElement, force: boolean): Promise<void> {
  const state = states.get(host);
  const input = inputOf(host);
  if (state === undefined || input === null) {
    return;
  }

  const min = Number(host.dataset["npLiveMin"] ?? "2");
  const length = input.value.length;
  // 少于最少字数不搜；刚删到少于它时（上一次够长）再搜一次，回到全部
  const should = force || length >= min || state.previousLength >= min;
  state.previousLength = length;
  input.setAttribute("autocomplete", should ? "off" : "on");
  const currentTerm = new URLSearchParams(location.search).get(input.name) ?? "";
  if (!should || (!force && state.term === input.value && currentTerm === input.value)) {
    return;
  }

  state.term = input.value;
  const url = searchUrl(input);
  history.replaceState(history.state, "", url.pathname + url.search);
  state.request?.abort();
  const request = new AbortController();
  state.request = request;
  const loading = selectorsOf(host.dataset["npLiveLoading"]);
  setLoading(loading, true);
  try {
    const response = await fetch(url, {
      credentials: "same-origin",
      headers: { Accept: "text/html" },
      signal: request.signal,
    });
    const html = await response.text();
    if (request.signal.aborted || location.pathname + location.search !== url.pathname + url.search) {
      return;
    }

    const doc = new DOMParser().parseFromString(html, "text/html");
    swap(doc, selectorsOf(host.dataset["npLiveTarget"]));
    announce(host, doc);
  } catch {
    // 被下一次搜索取消，或网络断了：保持原样（下一次输入再搜）
  } finally {
    if (state.request === request) {
      state.request = null;
      setLoading(loading, false);
    }
  }
}

function selectorsOf(value: string | undefined): string[] {
  return (value ?? "")
    .split("|")
    .map((s) => s.trim())
    .filter((s) => s.length > 0);
}

function setLoading(selectors: readonly string[], on: boolean): void {
  for (const selector of selectors) {
    for (const element of document.querySelectorAll(selector)) {
      element.classList.toggle("is-loading", on);
    }
  }
}

function announce(host: HTMLElement, doc: Document): void {
  const count = Number(
    doc.querySelector("[data-np-live-count]")?.getAttribute("data-np-live-count") ?? "NaN",
  );
  if (!Number.isFinite(count)) {
    return;
  }

  const none = host.dataset["npLiveNone"];
  const found = host.dataset["npLiveFound"];
  if (count === 0 && none !== undefined) {
    speak(none);
  } else if (count > 0 && found !== undefined) {
    speak(found.replace("%d", String(count)));
  }
}

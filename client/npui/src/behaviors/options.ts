// 设置页（WordPress options-general.php 等）的小交互：
// - input[data-np-site-title="<站点地址>"]：输入时把管理栏的站点名（.np-ab__site）当场换成输入的值（options_general_add_js 的 #blogname）：
//   去掉首尾空白，超过 40 个字截断并加「…」；空了就显示站点地址（去掉 http(s):// 与 www.）。
// - [data-np-canonical="<地址>"]：页面载入后用 history.replaceState 把地址栏换成它（wp_admin_canonical_url：去掉 settings-updated 这类只用一次的参数，
//   刷新时不再出「设置已保存。」），保留 # 后面的部分。

import { __ } from "@netpress/i18n";

let installed = false;
const previewRequests = new WeakMap<HTMLFieldSetElement, AbortController>();

/** 管理栏站点名最多显示几个字（同 WordPress）。 */
export const TITLE_MAX = 40;

/** 装上（幂等）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("input", onInput);
    document.addEventListener("input", onFormatEdit);
    document.addEventListener("change", onFormatChoice);
    document.addEventListener("change", onReadingHomeChange);
  }

  for (const group of document.querySelectorAll("fieldset[data-np-reading-home]")) {
    syncReadingHome(group);
  }

  const canonical =
    document.querySelector<HTMLElement>("[data-np-canonical]")?.dataset["npCanonical"];
  if (canonical !== undefined && canonical.length > 0) {
    const target = canonical + window.location.hash;
    if (window.location.pathname + window.location.search + window.location.hash !== target) {
      history.replaceState(history.state, "", target);
    }
  }
}

/** 管理栏里显示的站点名。 */
export function barTitle(value: string, home: string): string {
  let title = value.trim() || home.replace(/^(https?:\/\/)?(www\.)?/, "");
  if (title.length > TITLE_MAX) {
    title = `${title.substring(0, TITLE_MAX)}…`;
  }

  return title;
}

function onReadingHomeChange(event: Event): void {
  const choice = event.target;
  if (choice instanceof HTMLInputElement && choice.name === "frontPage" && choice.checked) {
    const group = choice.closest("fieldset[data-np-reading-home]");
    if (group) {
      syncReadingHome(group);
    }
  }
}

function syncReadingHome(group: Element): void {
  const pageMode = group.querySelector('input[name="frontPage"][value="page"]:checked') !== null;
  for (const select of group.querySelectorAll("select")) {
    select.disabled = !pageMode;
  }
}

function onInput(event: Event): void {
  const field = event.target;
  if (!(field instanceof HTMLInputElement) || !field.hasAttribute("data-np-site-title")) {
    return;
  }

  const label = document.querySelector(".np-ab__site");
  if (label !== null) {
    label.textContent = barTitle(field.value, field.dataset["npSiteTitle"] ?? "");
  }
  const iconTitle = document.querySelector("[data-np-site-icon-title]");
  if (iconTitle !== null) iconTitle.textContent = field.value;
}

function onFormatEdit(event: Event): void {
  const input = event.target;
  if (!(input instanceof HTMLInputElement) || !input.hasAttribute("data-np-custom-format")) {
    return;
  }

  const group = input.closest<HTMLFieldSetElement>("fieldset[data-np-format-preview]");
  const custom = group?.querySelector<HTMLInputElement>('input[type="radio"][value="custom"]');
  if (group && custom) {
    custom.checked = true;
    void previewCustom(group, input.value);
  }
}

function onFormatChoice(event: Event): void {
  const choice = event.target;
  if (!(choice instanceof HTMLInputElement) || choice.type !== "radio" || !choice.checked) {
    return;
  }

  const group = choice.closest<HTMLFieldSetElement>("fieldset[data-np-format-preview]");
  const input = group?.querySelector<HTMLInputElement>("input[data-np-custom-format]");
  if (!group || !input) {
    return;
  }
  if (choice.value === "custom") {
    void previewCustom(group, input.value);
    return;
  }

  previewRequests.get(group)?.abort();
  input.value = choice.value;
  const output = group.querySelector("[data-np-format-output]");
  if (output) {
    output.textContent =
      choice.closest("label")?.querySelector(".np-check__text")?.textContent ?? "";
  }
}

/** 使用站点的时区和语言在服务端预览，只更新本组最近一次请求的结果。 */
async function previewCustom(group: HTMLFieldSetElement, format: string): Promise<void> {
  const endpoint = group.dataset["npFormatPreview"];
  const output = group.querySelector("[data-np-format-output]");
  if (!endpoint || !output) {
    return;
  }

  previewRequests.get(group)?.abort();
  const request = new AbortController();
  previewRequests.set(group, request);
  const url = new URL(endpoint, location.href);
  url.searchParams.set("format", format);
  let preview = __("Options.PreviewIsCurrentlyUnavailable");
  try {
    const response = await fetch(url, {
      signal: request.signal,
      headers: { Accept: "text/plain" },
    });
    if (response.ok) {
      preview = await response.text();
    } else if (response.status === 400) {
      preview = __("Options.InvalidFormat");
    }
  } catch {
    // 网络错误沿用上面的提示；被后续操作取消的请求无需更新界面。
  }
  if (!request.signal.aborted) {
    output.textContent = preview;
  }
}

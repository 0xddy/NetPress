import { __ } from "@netpress/editor-sdk";
import { normalizeHref } from "../canvas/marks";
import "./link-options.css";

export interface ClassicLinkValue {
  href: string;
  text: string;
  newTab: boolean;
}

interface LinkHit {
  title: string;
  url: string;
  type: string;
}

interface ApiHit extends Omit<LinkHit, "url"> {
  url: string | null;
  publishedAt: string | null;
}

async function readLinks(path: string, signal: AbortSignal) {
  const response = await fetch(`/api/v1/${path}`, {
    signal,
    headers: { Accept: "application/json" },
  });
  if (!response.ok) throw new Error(__("Linkoptions.CouldNotLoadInternalLinks"));
  const page: { items: ApiHit[] } = await response.json();
  return page.items.filter((hit): hit is ApiHit & LinkHit => Boolean(hit.url));
}

/** 搜索接口需要非空关键词，初始列表从公开文章和页面按发布时间合并。 */
export async function searchClassicLinks(
  query: string,
  signal: AbortSignal,
): Promise<readonly LinkHit[]> {
  const term = query.trim();
  if (term) return readLinks(`search?q=${encodeURIComponent(term)}`, signal);
  const pages = await Promise.all(
    ["post", "page"].map((type) => readLinks(`content/${type}/?pageSize=20`, signal)),
  );
  return pages
    .flat()
    .sort(
      (a, b) =>
        Date.parse(b.publishedAt ?? "1970-01-01") - Date.parse(a.publishedAt ?? "1970-01-01"),
    )
    .slice(0, 20);
}

function button(label: string, action: () => void) {
  const element = document.createElement("button");
  element.type = "button";
  element.textContent = label;
  element.addEventListener("click", action);
  return element;
}

function field(parent: HTMLElement, labelText: string, value = "") {
  const label = document.createElement("label");
  const caption = document.createElement("span");
  caption.textContent = labelText;
  const input = document.createElement("input");
  input.type = "text";
  input.value = value;
  label.append(caption, input);
  parent.append(label);
  return input;
}

/** 高级链接编辑。由调用者在应用或取消后恢复编辑器选区。 */
export function showLinkOptions(
  trigger: HTMLElement,
  value: ClassicLinkValue,
  onApply: (value: ClassicLinkValue) => void,
  onCancel: () => void,
): HTMLDialogElement {
  const dialog = document.createElement("dialog");
  dialog.className = "npc-link-options";
  const heading = document.createElement("h2");
  heading.textContent = __("Linkoptions.InsertEditLink");
  dialog.setAttribute("aria-label", heading.textContent);
  const header = document.createElement("header");
  const close = button("×", () => dialog.close());
  close.setAttribute("aria-label", __("Common.Close"));
  header.append(heading, close);

  const form = document.createElement("form");
  const content = document.createElement("section");
  const hint = document.createElement("p");
  hint.textContent = __("Linkoptions.EnterTheDestinationURL");
  content.append(hint);
  const href = field(content, __("Linkoptions.URL"), value.href);
  const display = field(content, __("Linkoptions.LinkText"), value.text);
  const target = document.createElement("label");
  target.className = "npc-link-target";
  const checkbox = document.createElement("input");
  checkbox.type = "checkbox";
  checkbox.checked = value.newTab;
  target.append(checkbox, __("Linkoptions.OpenLinkInANewTab"));
  const description = document.createElement("p");
  description.textContent = __("Linkoptions.OrLinkToExistingContent");
  content.append(target, description);
  const search = field(content, __("Common.Search"));
  const notice = document.createElement("p");
  notice.className = "npc-link-notice";
  notice.setAttribute("role", "status");
  const list = document.createElement("div");
  list.className = "npc-link-results";
  content.append(notice, list);
  const footer = document.createElement("footer");
  const submit = document.createElement("button");
  submit.type = "submit";
  submit.textContent = value.href ? __("Linkoptions.Update") : __("Linkoptions.AddLink");
  footer.append(
    button(__("Common.Cancel"), () => dialog.close()),
    submit,
  );
  form.append(content, footer);
  dialog.append(header, form);

  let controller: AbortController | undefined;
  let timer: number | undefined;
  const owner = trigger.closest(".npc-wrap") ?? document.body;
  // 编辑器卸载时可能直接移除弹窗，此时不回调已卸载的编辑器。
  const observer = new MutationObserver(() => {
    if (!dialog.isConnected) {
      controller?.abort();
      window.clearTimeout(timer);
      observer.disconnect();
    }
  });
  async function load(term: string, signal: AbortSignal) {
    try {
      const hits = await searchClassicLinks(term, signal);
      if (signal.aborted || !dialog.isConnected) return;
      notice.textContent = hits.length
        ? term
          ? __("Linkoptions.SearchOrUseTheUpAndDownArrowKeysTo")
          : __("Linkoptions.NoSearchTermSpecifiedShowingRecentItems")
        : __("Linkoptions.NoMatchingItemsFound");
      for (const hit of hits) {
        const item = button(hit.title || hit.url, () => {
          href.value = hit.url;
          href.setCustomValidity("");
          if (!display.value) display.value = hit.title;
          list.querySelector(".is-selected")?.classList.remove("is-selected");
          item.classList.add("is-selected");
        });
        const type = document.createElement("small");
        type.textContent =
          hit.type === "post"
            ? __("Linkoptions.Posts")
            : hit.type === "page"
              ? __("Linkoptions.Pages")
              : hit.type;
        item.append(type);
        list.append(item);
      }
    } catch {
      if (!signal.aborted && dialog.isConnected)
        notice.textContent = __("Linkoptions.CouldNotLoadInternalLinksEnterAURLInstead");
    }
  }
  function refresh() {
    controller?.abort();
    window.clearTimeout(timer);
    list.replaceChildren();
    notice.textContent = __("Linkoptions.Loading");
    controller = new AbortController();
    const signal = controller.signal;
    const term = search.value.trim();
    timer = window.setTimeout(() => void load(term, signal), term ? 500 : 0);
  }
  search.addEventListener("input", refresh);
  content.addEventListener("keydown", (event) => {
    if (
      (event.target !== search && !list.contains(event.target as Node)) ||
      (event.key !== "ArrowDown" && event.key !== "ArrowUp")
    )
      return;
    const buttons = Array.from(list.querySelectorAll("button"));
    if (!buttons.length) return;
    event.preventDefault();
    const index = buttons.indexOf(document.activeElement as HTMLButtonElement);
    buttons[
      Math.min(buttons.length - 1, Math.max(0, index + (event.key === "ArrowDown" ? 1 : -1)))
    ]?.focus();
  });
  let result: ClassicLinkValue | undefined;
  href.addEventListener("input", () => href.setCustomValidity(""));
  form.addEventListener("submit", (event) => {
    event.preventDefault();
    event.stopPropagation();
    const url = normalizeHref(href.value);
    if (!url) {
      href.setCustomValidity(__("Linkoptions.EnterAValidURL"));
      href.reportValidity();
      return;
    }
    result = { href: url, text: display.value || url, newTab: checkbox.checked };
    dialog.close();
  });
  dialog.addEventListener(
    "close",
    () => {
      observer.disconnect();
      controller?.abort();
      window.clearTimeout(timer);
      if (!dialog.isConnected) return;
      dialog.remove();
      if (result) onApply(result);
      else {
        trigger.focus();
        onCancel();
      }
    },
    { once: true },
  );
  owner.append(dialog);
  observer.observe(owner, { childList: true });
  dialog.showModal();
  href.focus();
  href.select();
  refresh();
  return dialog;
}

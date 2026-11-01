// 快捷标签按钮（照 WordPress quicktags.js 的 TagButton / LinkButton / CloseButton），给评论回复框这种纯文本框用。
// 挂载：[data-np-qt="<textarea 的 id>"] 的空容器，ensure() 往里画按钮。只画评论正文能存下来的行内标签（b / i / link / del / ins / code）+「关闭标签」——
// WordPress 回复框还有 b-quote / img / ul / ol / li，NetPress 评论按行内白名单清洗，这几个存不进去，就不画。
// 行为同 quicktags：有选区就把选区包起来；没有选区时第一次点插开始标签、按钮文字前面加「/」，再点插结束标签；「关闭标签」倒着把开着的都关上。
// 「link」照 quicktags 没有 wpLink 时的退路：prompt 要地址（WordPress 的回复框用的是 wpLink 对话框）。

import { __, sprintf } from "@netpress/i18n";

import { make } from "./util";

interface Tag {
  /** 按钮上的字（同 WordPress）。 */
  display: string;
  start: string;
  end: string;
  label: string;
  closeLabel: string;
}

const TAGS: Record<string, Tag> = {
  strong: {
    display: "b",
    start: "<strong>",
    end: "</strong>",
    get label() {
      return __("粗体");
    },
    get closeLabel() {
      return __("关闭粗体标签");
    },
  },
  em: {
    display: "i",
    start: "<em>",
    end: "</em>",
    get label() {
      return __("斜体");
    },
    get closeLabel() {
      return __("关闭斜体标签");
    },
  },
  link: {
    display: "link",
    start: "",
    end: "</a>",
    get label() {
      return __("插入链接");
    },
    get closeLabel() {
      return __("关闭链接标签");
    },
  },
  del: {
    display: "del",
    start: "<del>",
    end: "</del>",
    get label() {
      return __("删除的文字（删除线）");
    },
    get closeLabel() {
      return __("关闭删除线标签");
    },
  },
  ins: {
    display: "ins",
    start: "<ins>",
    end: "</ins>",
    get label() {
      return __("插入的文字");
    },
    get closeLabel() {
      return __("关闭插入的文字标签");
    },
  },
  code: {
    display: "code",
    start: "<code>",
    end: "</code>",
    get label() {
      return __("代码");
    },
    get closeLabel() {
      return __("关闭代码标签");
    },
  },
};

/** 每个文本框开着的标签（按打开顺序）。 */
const open = new WeakMap<HTMLTextAreaElement, string[]>();

/** 在容器里画按钮（幂等）。 */
export function ensure(container: HTMLElement): void {
  if (container.dataset["npQtReady"] === "1") {
    return;
  }

  const area = document.getElementById(container.dataset["npQt"] ?? "");
  if (!(area instanceof HTMLTextAreaElement)) {
    return;
  }

  container.dataset["npQtReady"] = "1";
  for (const [id, tag] of Object.entries(TAGS)) {
    const button = make("button", "np-qt__button", tag.display);
    button.type = "button";
    button.dataset["npQtTag"] = id;
    button.setAttribute("aria-label", name(tag.display, tag.label));
    button.addEventListener("click", () => {
      press(area, button, id);
    });
    container.append(button);
  }

  const close = make("button", "np-qt__button", __("关闭标签"));
  close.type = "button";
  close.setAttribute("aria-label", name(__("关闭标签"), __("关闭所有打开的标签")));
  close.addEventListener("click", () => {
    closeAll(area, container);
  });
  container.append(close);
}

/** 把开着的标签全关上（WordPress 关回复框时 QTags.closeAllTags）。 */
export function closeAll(area: HTMLTextAreaElement, container: HTMLElement): void {
  const stack = open.get(area) ?? [];
  while (stack.length > 0) {
    const id = stack[stack.length - 1]!;
    const button = container.querySelector<HTMLButtonElement>(`[data-np-qt-tag="${id}"]`);
    if (button !== null) {
      press(area, button, id);
    } else {
      stack.pop();
    }
  }
}

/** 读屏名：按钮上看得见的字 + WordPress 的说明（看得见的字要在读屏名里，axe label-content-name-mismatch）。 */
function name(text: string, label: string): string {
  return text === label ? text : sprintf(__("{0}（{1}）"), text, label);
}

function press(area: HTMLTextAreaElement, button: HTMLButtonElement, id: string): void {
  const tag = TAGS[id];
  if (tag === undefined) {
    return;
  }

  const stack = open.get(area) ?? [];
  open.set(area, stack);
  const isOpen = stack.includes(id);
  if (id === "link" && !isOpen) {
    const url = window.prompt(__("输入目标 URL"), "http://");
    if (url === null || url.length === 0) {
      return;
    }

    insert(area, button, id, `<a href="${url}">`, tag, stack);
    return;
  }

  insert(area, button, id, tag.start, tag, stack);
}

function insert(area: HTMLTextAreaElement, button: HTMLButtonElement, id: string, start: string, tag: Tag, stack: string[]): void {
  const value = area.value;
  const from = area.selectionStart;
  let to = area.selectionEnd;
  if (from < to && value.charAt(to - 1) === "\n") {
    to -= 1;
  }

  const left = value.slice(0, from);
  const inside = value.slice(from, to);
  const right = value.slice(to);
  let cursor: number;
  if (from !== to) {
    // 有选区：包起来，状态不变（同 quicktags；文本框原本是空的时不补结束标签）
    const end = value.length > 0 ? tag.end : "";
    area.value = left + start + inside + end + right;
    cursor = to + start.length + end.length;
  } else if (!stack.includes(id)) {
    area.value = left + start + right;
    cursor = from + start.length;
    stack.push(id);
    button.textContent = "/" + tag.display;
    button.setAttribute("aria-label", name("/" + tag.display, tag.closeLabel));
  } else {
    area.value = left + tag.end + right;
    cursor = from + tag.end.length;
    stack.splice(stack.lastIndexOf(id), 1);
    button.textContent = tag.display;
    button.setAttribute("aria-label", name(tag.display, tag.label));
  }

  area.selectionStart = cursor;
  area.selectionEnd = cursor;
  area.focus();
  area.dispatchEvent(new Event("input", { bubbles: true }));
}

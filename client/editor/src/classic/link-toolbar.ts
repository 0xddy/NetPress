import { __ } from "@netpress/editor-sdk";
import type { EditorView } from "prosemirror-view";
import { DASHICON_PATHS } from "../../../editor-sdk/src/ui/icons.g";
import { normalizeHref } from "../canvas/marks";
import { applyClassicLink, classicLinkValue } from "./commands";
import { searchClassicLinks, showLinkOptions, type ClassicLinkValue } from "./link-options";
import "./link-toolbar.css";

let listId = 0;

/** 跟随正文选区的链接浮层。输入与取消不改动文档，应用时才写入链接。 */
export class ClassicLinkToolbar {
  private readonly box = document.createElement("div");
  private readonly caret = document.createElement("span");
  private readonly events = new AbortController();
  private request: AbortController | null = null;
  private timer: number | undefined;
  private dialog: HTMLDialogElement | null = null;
  private editing = false;

  constructor(
    private readonly view: EditorView,
    private readonly host: HTMLElement,
    private readonly trigger: HTMLButtonElement,
  ) {
    this.box.className = "npc-link-toolbar";
    this.box.hidden = true;
    this.box.setAttribute("role", "dialog");
    this.box.setAttribute("aria-label", __("Linktoolbar.InsertEditLink"));
    this.caret.className = "npc-link-caret";
    this.caret.hidden = true;
    host.append(this.caret, this.box);
    const listeners = { signal: this.events.signal };
    document.addEventListener(
      "pointerdown",
      (event) => {
        if (
          event.target instanceof Node &&
          !this.box.contains(event.target) &&
          !trigger.contains(event.target) &&
          !this.dialog
        )
          this.close();
      },
      listeners,
    );
    this.box.addEventListener(
      "keydown",
      (event) => {
        if (event.key === "Escape") {
          event.preventDefault();
          this.close();
          view.focus();
        }
      },
      listeners,
    );
    view.dom.addEventListener("click", () => this.selectionChanged(), listeners);
    window.addEventListener("resize", () => this.position(), listeners);
  }

  destroy(): void {
    this.events.abort();
    this.dialog?.remove();
    this.close();
    this.box.remove();
    this.caret.remove();
  }

  selectionChanged(): void {
    if (this.editing || this.dialog) return;
    const value = classicLinkValue(this.view.state);
    if (!value.href) {
      this.close();
      return;
    }
    this.box.replaceChildren();
    const anchor = document.createElement("a");
    anchor.className = "npc-link-preview";
    anchor.textContent = value.href;
    const href = normalizeHref(value.href);
    if (href) {
      anchor.href = href;
      anchor.target = "_blank";
      anchor.rel = "noopener noreferrer";
    }
    this.box.append(
      anchor,
      iconButton("edit", __("Common.Edit"), () => this.edit()),
      iconButton("editor-unlink", __("Linktoolbar.RemoveLink"), () =>
        this.apply({ ...value, href: "" }),
      ),
    );
    this.show();
  }

  edit(): void {
    this.close();
    this.editing = true;
    const value = classicLinkValue(this.view.state);
    const field = document.createElement("label");
    field.className = "npc-link-field";
    field.textContent = __("Linktoolbar.PasteURLOrTypeToSearch");
    const input = document.createElement("input");
    input.value = value.href;
    input.type = "text";
    input.autocomplete = "off";
    input.setAttribute("role", "combobox");
    input.setAttribute("aria-autocomplete", "list");
    const results = document.createElement("div");
    results.className = "npc-link-results";
    results.id = `npc-link-results-${++listId}`;
    results.setAttribute("role", "listbox");
    field.append(input);
    this.box.replaceChildren(field);
    let display = value.text;
    const choose = (url: string, title: string) => {
      input.value = url;
      if (!value.text) display = title;
    };
    const choices = this.bindSearch(input, results, choose);
    const apply = () => {
      choices();
      const href = normalizeHref(input.value);
      if (!href) {
        input.setCustomValidity(__("Linkoptions.EnterAValidURL"));
        input.reportValidity();
        return;
      }
      this.apply({ href, text: display || href, newTab: value.newTab });
    };
    const advanced = iconButton("missing", __("Linktoolbar.LinkOptions"), () => {
      this.close();
      this.dialog = showLinkOptions(
        this.trigger,
        { ...value, href: input.value, text: display },
        (next) => {
          this.dialog = null;
          this.apply(next);
        },
        () => {
          this.dialog = null;
          this.view.focus();
        },
      );
    });
    const submit = iconButton("editor-break", __("Linktoolbar.Apply"), apply);
    submit.classList.add("npc-link-apply");
    this.box.append(submit, advanced, results);
    input.addEventListener("input", () => {
      input.setCustomValidity("");
      display = value.text;
    });
    input.addEventListener("keydown", (event) => {
      if (event.key === "Enter" && !event.isComposing) {
        event.preventDefault();
        apply();
      }
    });
    this.show();
    input.focus();
    input.select();
  }

  private bindSearch(
    input: HTMLInputElement,
    list: HTMLElement,
    choose: (url: string, title: string) => void,
  ): () => void {
    let active = -1;
    const hide = () => {
      active = -1;
      list.hidden = true;
      input.setAttribute("aria-expanded", "false");
      input.removeAttribute("aria-activedescendant");
    };
    hide();
    input.setAttribute("aria-controls", list.id);
    input.addEventListener("input", () => {
      this.cancelSearch();
      hide();
      list.replaceChildren();
      const query = input.value.trim();
      if (query.length < 2 || /^(?:[a-z]+:|[/.#])/i.test(query)) return;
      const request = new AbortController();
      this.request = request;
      this.timer = window.setTimeout(async () => {
        try {
          const hits = await searchClassicLinks(query, request.signal);
          if (request.signal.aborted) return;
          for (const hit of hits) {
            const row = document.createElement("button");
            row.type = "button";
            row.tabIndex = -1;
            row.id = `${list.id}-${list.childElementCount}`;
            row.setAttribute("role", "option");
            row.textContent = hit.title;
            const type = document.createElement("small");
            type.textContent =
              hit.type === "post"
                ? __("Linkoptions.Posts")
                : hit.type === "page"
                  ? __("Linkoptions.Pages")
                  : hit.type;
            row.append(type);
            row.addEventListener("click", () => {
              choose(hit.url, hit.title);
              hide();
              input.focus();
            });
            list.append(row);
          }
          list.hidden = !hits.length;
          input.setAttribute("aria-expanded", String(!list.hidden));
        } catch {
          if (!request.signal.aborted) hide();
        }
      }, 200);
    });
    input.addEventListener("keydown", (event) => {
      if (list.hidden || (event.key !== "ArrowDown" && event.key !== "ArrowUp")) return;
      event.preventDefault();
      const count = list.childElementCount;
      active =
        event.key === "ArrowDown" ? (active + 1) % count : active <= 0 ? count - 1 : active - 1;
      Array.from(list.children).forEach((row, i) =>
        row.setAttribute("aria-selected", String(active === i)),
      );
      const row = list.children[active]!;
      input.setAttribute("aria-activedescendant", row.id);
      row.scrollIntoView({ block: "nearest" });
    });
    return () => {
      if (!list.hidden && active >= 0) (list.children[active] as HTMLButtonElement).click();
    };
  }

  private apply(value: ClassicLinkValue): void {
    this.close();
    applyClassicLink(value.href, value.newTab, value.text)(this.view.state, this.view.dispatch);
    this.view.focus();
  }

  private show(): void {
    this.box.hidden = false;
    this.trigger.setAttribute("aria-expanded", "true");
    this.position();
  }

  private position(): void {
    if (this.box.hidden) return;
    const anchor = this.view.coordsAtPos(this.view.state.selection.from);
    const host = this.host.getBoundingClientRect();
    const left = Math.max(
      0,
      Math.min(anchor.left - host.left - 3, host.width - this.box.offsetWidth - 2),
    );
    const above =
      anchor.bottom + 8 + this.box.offsetHeight > window.innerHeight &&
      anchor.top > this.box.offsetHeight + 8;
    this.box.classList.toggle("is-above", above);
    this.box.style.left = `${left}px`;
    this.box.style.top = `${(above ? anchor.top - this.box.offsetHeight - 8 : anchor.bottom + 8) - host.top - this.host.clientTop}px`;
    this.box.style.setProperty(
      "--npc-arrow",
      `${Math.max(25, Math.min(anchor.left - host.left - left, this.box.offsetWidth - 20))}px`,
    );
    this.caret.hidden =
      !this.editing || !this.view.state.selection.empty || !!classicLinkValue(this.view.state).href;
    if (!this.caret.hidden) {
      this.caret.style.left = `${anchor.left - host.left - 4}px`;
      this.caret.style.top = `${anchor.top - host.top - 2}px`;
      this.caret.style.height = `${anchor.bottom - anchor.top}px`;
    }
  }

  private cancelSearch(): void {
    this.request?.abort();
    window.clearTimeout(this.timer);
  }

  private close(): void {
    this.cancelSearch();
    this.editing = false;
    this.box.hidden = true;
    this.caret.hidden = true;
    this.trigger.setAttribute("aria-expanded", "false");
  }
}

function iconButton(icon: string, label: string, action: () => void): HTMLButtonElement {
  const button = document.createElement("button");
  button.type = "button";
  button.title = label;
  button.setAttribute("aria-label", label);
  button.innerHTML = `<svg width="20" height="20" viewBox="0 0 20 20" aria-hidden="true"><path d="${DASHICON_PATHS[icon]}"></path></svg>`;
  button.addEventListener("click", action);
  return button;
}

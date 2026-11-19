import { loadModuleStyle } from "./module";

type ColorPickerModule = {
  mountStyleColorPicker: (host: HTMLElement, props: {
    value: string;
    onChange: (value: string) => void;
    onPointerInteraction: (active: boolean) => void;
  }) => () => void;
};

type ColorEdit = {
  value: string;
  commit: (value: string) => void;
  preview?: (value: string | undefined) => void;
};

let pickerModule: Promise<ColorPickerModule> | undefined;

/** 共享样式取色弹层。指针操作在释放时才写入一个草稿历史点。 */
export function createThemeColorPicker(panel: HTMLElement, form: HTMLFormElement) {
  let active: HTMLButtonElement | undefined;
  let edit: ColorEdit | undefined;
  let unmount: (() => void) | undefined;
  let dragging = false;
  let pending: string | undefined;

  function clear(): void {
    const previous = edit;
    active?.removeAttribute("aria-busy");
    active?.setAttribute("aria-expanded", "false");
    active = undefined;
    edit = undefined;
    dragging = false;
    if (pending !== undefined) previous?.preview?.(undefined);
    pending = undefined;
    unmount?.();
    unmount = undefined;
  }

  function close(focus = false): void {
    const opener = active;
    if (panel.matches(":popover-open")) panel.hidePopover();
    else clear();
    if (focus && opener?.isConnected) opener.focus({ preventScroll: true });
  }

  panel.addEventListener("beforetoggle", (event) => {
    if ((event as ToggleEvent).newState === "closed") clear();
  });
  panel.addEventListener("change", (event) => event.stopPropagation());
  panel.addEventListener("keydown", (event) => {
    if (event.isComposing) return;
    if (event.key === "Escape") {
      event.preventDefault();
      event.stopPropagation();
      close(true);
    } else if (event.key === "Enter" && event.target instanceof HTMLInputElement) {
      event.preventDefault();
    }
  });

  async function toggle(button: HTMLButtonElement, next: ColorEdit): Promise<void> {
    if (active === button) {
      close(true);
      return;
    }
    close();
    const url = form.dataset["npStyleColorModule"];
    if (!url) return;

    active = button;
    edit = next;
    button.setAttribute("aria-busy", "true");
    loadModuleStyle(form.dataset["npStyleColorStyle"]);
    try {
      pickerModule ??= import(/* @vite-ignore */ url) as Promise<ColorPickerModule>;
      const module = await pickerModule;
      if (edit !== next) return;
      if (!button.isConnected || !button.getClientRects().length) {
        clear();
        return;
      }
      unmount = module.mountStyleColorPicker(panel, {
        value: next.value || "#ffffff",
        onChange(value) {
          if (dragging) {
            pending = value;
            next.preview?.(value);
          } else next.commit(value);
        },
        onPointerInteraction(value) {
          dragging = value;
          if (value || pending === undefined) return;
          const selected = pending;
          pending = undefined;
          next.commit(selected);
        },
      });
      panel.dataset["npAnchor"] = button.id;
      (panel.showPopover as (options: { source: HTMLElement }) => void)({ source: button });
      button.setAttribute("aria-expanded", "true");
      panel.querySelector<HTMLElement>("[role=slider]")?.focus({ preventScroll: true });
    } catch {
      pickerModule = undefined;
      if (edit === next) close();
    } finally {
      if (edit === next) button.removeAttribute("aria-busy");
    }
  }

  return { toggle, close };
}

/** 显示原始颜色或调色板预设，并让按钮名称反映当前值。 */
export function paintThemeColorSwatch(button: HTMLButtonElement, value: string, sample = value, name?: string): void {
  const swatch = button.querySelector<HTMLElement>("[data-np-style-color-sample]")!;
  const label = button.querySelector<HTMLElement>("[data-np-style-color-label]")!;
  const description = button.querySelector<HTMLElement>("[data-np-style-color-value]")!;
  swatch.style.backgroundColor = "";
  if (sample) swatch.style.backgroundColor = sample;
  label.textContent = value ? name ?? button.dataset["customLabel"]! : button.dataset["noneLabel"]!;
  description.textContent = sample;
  description.hidden = !sample;
}

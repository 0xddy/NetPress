/** 服务端决定头像主体；画布仅补齐边框、双色调和本地缩放手柄。 */
import { __ } from "@netpress/editor-sdk";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import type { Codec } from "../../serialize/json";
import { pluginView } from "./plugin";
import type { ViewContext } from "./types";
import { attachAvatarResize, avatarSize } from "./avatar-resize";
import { duotonePaletteChanged, imageDuotone } from "./image-duotone";

export function avatarView(context: ViewContext, codec: Codec, definition: BlockDefinition) {
  const factory = pluginView(context, codec, definition, { initialHtml: node => {
    const wrapper = document.createElement("div");
    wrapper.className = "np-block-avatar";
    const img = document.createElement("img");
    img.className = "np-block-avatar__image"; img.alt = __("Avatar.Default");
    img.src = "data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 96 96'%3E%3Cpath fill='%23ddd' d='M0 0h96v96H0z'/%3E%3Ccircle fill='%23999' cx='48' cy='35' r='18'/%3E%3Cpath fill='%23999' d='M12 96a36 36 0 0172 0'/%3E%3C/svg%3E";
    img.width = img.height = avatarSize(node.attrs.size);
    if (node.attrs.isLink) { const a = document.createElement("a"); a.href = "#avatar-pseudo-link"; a.append(img); wrapper.append(a); }
    else wrapper.append(img);
    return wrapper.outerHTML;
  } });
  return (...args: Parameters<typeof factory>) => {
    const preview = factory(...args);
    let node = args[0], disposed = false, cleanup = () => {};
    let current: HTMLImageElement | null = null;
    const sync = () => {
      if (disposed) return;
      observer.disconnect();
      const img = preview.dom.querySelector<HTMLImageElement>(".np-block-avatar img");
      if (img !== current) { cleanup(); cleanup = () => {}; current = img; }
      if (img) {
        const wrapper = img.closest<HTMLElement>(".np-block-avatar")!;
        const attrs = wrapperAttrs(definition, node.attrs);
        const projected = document.createElement("div"); projected.style.cssText = attrs.style ?? "";
        const borderColor = projected.style.getPropertyValue("border-color");
        for (const name of Array.from(img.style))
          if (name.startsWith("border")) img.style.removeProperty(name);
        for (const name of Array.from(projected.style)) if (name.startsWith("border")) {
          img.style.setProperty(name, projected.style.getPropertyValue(name)); projected.style.removeProperty(name);
        }
        const classes = (attrs.class ?? "").split(/\s+/).filter(Boolean);
        const preset = /^var\(--np-color-([a-z0-9][a-z0-9-]*)\)$/.exec(borderColor);
        const generated = borderColor ? ["has-border-color", ...(preset ? [`has-${preset[1]}-border-color`] : [])] : [];
        const border = classes.filter(value => generated.includes(value));
        wrapper.className = ["np-block-avatar", ...classes.filter(value => !border.includes(value))].join(" ");
        wrapper.style.cssText = projected.style.cssText; wrapper.id = attrs.id ?? "";
        img.className = ["avatar", `avatar-${avatarSize(node.attrs.size)}`, "photo", "np-block-avatar__image", ...border].join(" ");
        img.width = img.height = avatarSize(node.attrs.size);
        img.style.width = img.style.height = `${avatarSize(node.attrs.size)}px`;
        const filter = imageDuotone(img, definition.name, node.attrs, context.events);
        if (filter) img.parentElement?.append(filter);
        cleanup(); cleanup = attachAvatarResize(args[1], node, preview.dom, img);
      }
      observer.observe(preview.dom, { childList: true, subtree: true });
    };
    const observer = new MutationObserver(sync);
    const update = preview.update.bind(preview), destroy = preview.destroy.bind(preview);
    const select = preview.selectNode.bind(preview), deselect = preview.deselectNode.bind(preview);
    preview.selectNode = () => { select(); sync(); };
    preview.deselectNode = () => { deselect(); sync(); };
    preview.update = next => { node = next; const result = update(next); sync(); return result; };
    preview.dom.addEventListener("click", event => { if (event.target instanceof Element && event.target.closest("a")) event.preventDefault(); });
    context.events.addEventListener(duotonePaletteChanged, sync);
    preview.destroy = () => { disposed = true; observer.disconnect(); cleanup(); context.events.removeEventListener(duotonePaletteChanged, sync); destroy(); };
    sync(); return preview;
  };
}

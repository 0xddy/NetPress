/** 只在图库内至少一张图片使用灯箱时显示导航外观。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { bindingsOf } from "../bindings/service";
import type { EditorStore } from "../ui/store";
import { FieldFrame } from "./controls";
import "./GalleryNavigationControl.css";

export function GalleryNavigationControl({
  store,
  node,
  prefix,
  onChange,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly prefix: string;
  readonly onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
}) {
  let hasLightbox = false;
  node.forEach((child) => {
    if (child.type.name !== "core_image") return;
    const override = child.attrs.lightbox as { enabled?: boolean } | null;
    if (override ? override.enabled === true : store.palette.imageLightboxEnabled === true)
      hasLightbox = true;
  });
  if (!hasLightbox) return null;
  const value = node.attrs.navigationButtonType || "icon";
  const disabled = !store.canvas.view.editable || !!bindingsOf(node).navigationButtonType;
  const options = [
    { value: "icon", label: __("GalleryLink.Icon") },
    { value: "text", label: __("GalleryLink.Text") },
    { value: "both", label: __("GalleryLink.Both") },
  ];
  return (
    <FieldFrame
      id={`${prefix}-navigation`}
      label={__("GalleryLink.NavigationType")}
      htmlFor={false}
      help={__("GalleryLink.NavigationHelp")}
    >
      <div
        class="npe-gallery-navigation"
        role="radiogroup"
        aria-label={__("GalleryLink.NavigationType")}
        onKeyDown={(event) => {
          const index = options.findIndex((option) => option.value === value);
          let next = -1;
          if (event.key === "ArrowRight" || event.key === "ArrowDown")
            next = (index + 1) % options.length;
          else if (event.key === "ArrowLeft" || event.key === "ArrowUp")
            next = (index - 1 + options.length) % options.length;
          else if (event.key === "Home") next = 0;
          else if (event.key === "End") next = options.length - 1;
          if (disabled || next < 0) return;
          event.preventDefault();
          onChange({ navigationButtonType: options[next]!.value }, true);
          event.currentTarget.querySelectorAll<HTMLButtonElement>("button")[next]?.focus();
        }}
      >
        {options.map((option) => (
          <button
            type="button"
            role="radio"
            key={option.value}
            disabled={disabled}
            aria-checked={value === option.value}
            tabIndex={value === option.value ? 0 : -1}
            onClick={() => onChange({ navigationButtonType: option.value }, true)}
          >
            {option.label}
          </button>
        ))}
      </div>
    </FieldFrame>
  );
}

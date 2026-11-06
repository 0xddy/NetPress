/** 覆盖菜单按钮的作者预览；展开状态仅保留在组件内，不进入文档历史。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import type { EditorView } from "prosemirror-view";
import { bindingsOf } from "../bindings/service";
import { navigationSettingsCommand } from "./navigation-settings";
import { ToggleControl } from "./controls";
import "./NavigationOverlayPreview.css";

/** 原生 handle/menu 图形；不以近似的菜单图标代替。 */
function OverlayIcon({ icon }: { readonly icon: unknown }) {
  return <svg width="24" height="24" viewBox="0 0 24 24" fill="currentColor" aria-hidden="true" focusable="false">
    {icon === "menu" ? <path d="M5 5v1.5h14V5H5zm0 7.8h14v-1.5H5v1.5zM5 19h14v-1.5H5V19z" /> : <>
      <rect x="4" y="7.5" width="16" height="1.5" /><rect x="4" y="15" width="16" height="1.5" />
    </>}
  </svg>;
}

export function NavigationOverlayPreview({ node, view, selected }: {
  readonly node: Node;
  readonly view: EditorView;
  readonly selected: boolean;
}) {
  const [open, setOpen] = useState(false);
  const anchor = useRef<HTMLButtonElement>(null);
  const root = useRef<HTMLDivElement>(null);
  const visible = selected && node.attrs.overlayMenu !== "never";
  const bindings = bindingsOf(node);
  const disabled = !view.editable;
  const id = `npe-overlay-preview-${String(node.attrs.id)}`;
  const close = () => { setOpen(false); anchor.current?.focus(); };
  useLayoutEffect(() => {
    if (!visible && open) {
      const focusInside = root.current?.contains(document.activeElement);
      setOpen(false);
      if (focusInside) view.focus();
    }
  }, [visible, open, view]);
  useLayoutEffect(() => () => {
    if (root.current?.contains(document.activeElement)) view.focus();
  }, [view]);
  const change = (patch: Readonly<Record<string, unknown>>) => {
    if (view.editable) navigationSettingsCommand(String(node.attrs.id), patch)(view.state, view.dispatch, view);
  };
  return <div ref={root} class="npe-navigation-trigger-preview" hidden={!visible}
    onKeyDown={(event) => { if (event.key === "Escape" && open) { event.preventDefault(); event.stopPropagation(); close(); } }}>
    <button ref={anchor} type="button" class="npe-navigation-trigger-preview__toggle"
      aria-label={__("Navigation.OverlayMenuControls")} aria-expanded={open} aria-controls={open ? id : undefined}
      onMouseDown={(event) => event.preventDefault()} onClick={() => open ? close() : setOpen(true)}>
      {node.attrs.hasIcon !== false ? <><OverlayIcon icon={node.attrs.icon} /><WpIcon name="close" /></> :
        <><span>{__("Navigation.Menu")}</span><span>{__("Common.Close")}</span></>}
    </button>
    {open && <div id={id} class="npe-navigation-trigger-preview__controls" role="group" aria-label={__("Navigation.OverlayMenuControls")}>
      <ToggleControl id={`${id}-hasIcon`} label={__("Navigation.ShowIconButton")}
        help={__("Navigation.ShowIconButtonHelp")} value={node.attrs.hasIcon !== false}
        disabled={disabled || !!bindings.hasIcon} onChange={(hasIcon) => change({ hasIcon })} />
      <span id={`${id}-icon-label`}>{__("Navigation.Icon")}</span>
      <div class="npe-navigation-trigger-preview__icons" role="radiogroup" aria-labelledby={`${id}-icon-label`}>
        {(["handle", "menu"] as const).map((icon, index) => <button type="button" key={icon} role="radio"
          aria-label={(icon === "handle" ? __("Navigation.HandleIcon") : __("Navigation.MenuIcon"))}
          aria-checked={(node.attrs.icon ?? "handle") === icon} tabIndex={(node.attrs.icon ?? "handle") === icon ? 0 : -1}
          disabled={disabled || !!bindings.icon} onClick={() => change({ icon })}
          onKeyDown={(event) => {
            if (!disabled && !bindings.icon && ["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown"].includes(event.key)) {
              event.preventDefault(); change({ icon: icon === "handle" ? "menu" : "handle" });
              (event.currentTarget.parentElement?.children[1 - index] as HTMLButtonElement)?.focus();
            }
          }}><OverlayIcon icon={icon} /></button>)}
      </div>
    </div>}
  </div>;
}

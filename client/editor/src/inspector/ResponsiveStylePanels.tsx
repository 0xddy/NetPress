import { __, sprintf } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef } from "preact/hooks";
import type { Node } from "prosemirror-model";
import type { EditorView } from "prosemirror-view";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { bindingsOf } from "../bindings/service";
import { blockTarget } from "../canvas/blocks";
import { BORDER_ATTRIBUTES, borderBindingBlocked } from "../schema/border";
import { colorCounterpart } from "../schema/colors";
import type { BlockDefinition } from "../schema/definitions";
import { editableElementTargets, resetElement } from "../schema/elements";
import { effectiveLayout, layoutBindingBlocked } from "../schema/layout";
import { spacingBindingBlocked } from "../schema/spacing";
import {
  BUTTON_STYLE_STATES,
  isViewportStyleAttribute,
  projectViewportStyles,
  type BlockStyleState,
  type StyleViewport,
} from "../schema/viewport-styles";

export interface ResponsiveStyleScope {
  readonly viewport: StyleViewport | null;
  readonly state: BlockStyleState;
}

type Attrs = Readonly<Record<string, unknown>>;
const layoutAttributes = new Set(["layout", "gridSpan", "gridPosition", "flexItem"]);
const record = (value: unknown): Attrs =>
  value && typeof value === "object" && !Array.isArray(value) ? value as Attrs : {};

/** 仅用于控件呈现的节点。布局继承结构和基础值，其余控件显示此范围明确设置的样式。 */
export function responsiveStyleNode(node: Node, definition: BlockDefinition, scope: ResponsiveStyleScope): Node {
  const projected = projectViewportStyles(node.attrs, scope.viewport, scope.state);
  const attrs = { ...node.attrs };
  for (const name of Object.keys(attrs)) {
    // 整体内边距是旧版基础字段，设备存储一律按边投影。
    if (name !== "padding" && !isViewportStyleAttribute(name)) continue;
    if (layoutAttributes.has(name)) {
      if (Object.hasOwn(projected, name)) {
        const base = name === "layout" ? effectiveLayout(definition, attrs) : attrs[name];
        attrs[name] = { ...record(base), ...record(projected[name]) };
      }
    } else {
      attrs[name] = projected[name] ?? null;
    }
  }
  return node.type.create(attrs, node.content, node.marks);
}

function writable(bindings: Attrs, name: string): boolean {
  const counterpart = colorCounterpart(name);
  return isViewportStyleAttribute(name) &&
    !bindings.viewportStyles && !bindings[name] && !(counterpart && bindings[counterpart]) &&
    !spacingBindingBlocked(name, bindings) && !layoutBindingBlocked(name, bindings) &&
    (!BORDER_ATTRIBUTES.some(key => key === name) || !borderBindingBlocked(name, bindings)) &&
    (!(name === "fontSize" || name === "customFontSize") ||
      (!bindings.fontSize && !bindings.customFontSize)) &&
    (name !== "minHeight" || !bindings.aspectRatio);
}

export function responsiveStylePatch(node: Node, scope: ResponsiveStyleScope, patch: Attrs): Attrs {
  const projected = projectViewportStyles(node.attrs, scope.viewport, scope.state);
  const bindings = bindingsOf(node);
  return Object.fromEntries(Object.entries(patch).flatMap(([name, value]) => {
    if (!(name in node.attrs) || !writable(bindings, name) ||
      ((name === "fontSize" || name === "customFontSize") && value && node.attrs.fitText === true))
      return [];
    if (!layoutAttributes.has(name)) return [[name, value]];
    const next = { ...record(value) };
    // 原有控件以省略字段表达清空。补上 null，允许覆盖已设置的基础字段。
    for (const key of Object.keys({ ...record(node.attrs[name]), ...record(projected[name]) }))
      if (!Object.hasOwn(next, key)) next[key] = null;
    return [[name, next]];
  }));
}

/** 清除本范围可编辑的覆盖，保留未知扩展、绑定字段和其他设备状态。 */
export function clearResponsiveStyles(node: Node, definition: BlockDefinition, scope: ResponsiveStyleScope): Attrs {
  const projected = projectViewportStyles(node.attrs, scope.viewport, scope.state);
  const bindings = bindingsOf(node);
  return Object.fromEntries(Object.entries(projected).flatMap(([name, value]) => {
    if (!writable(bindings, name)) return [];
    if (name === "elements") {
      const next = editableElementTargets(definition).reduce<unknown>(resetElement, value);
      return JSON.stringify(next) === JSON.stringify(value) ? [] : [[name, next]];
    }
    return [[name, layoutAttributes.has(name) ? node.attrs[name] ?? null : null]];
  }));
}

export function ButtonStyleStateMenu({
  state, onChange,
}: {
  readonly state: BlockStyleState;
  readonly onChange: (value: BlockStyleState) => void;
}) {
  const menu = useRef<HTMLDivElement>(null);
  const labels: Record<BlockStyleState, string> = {
    "": __("Common.Default"),
    ":hover": __("Elements.Hover"),
    ":focus": __("BlockPanel.StyleFocus"),
    ":focus-visible": __("BlockPanel.StyleFocusVisible"),
    ":active": __("BlockPanel.StyleActive"),
  };
  const label = sprintf(__("BlockPanel.StyleState"), labels[state]);
  return (
    <div ref={menu}>
    <DropdownMenu
      icon="chevron-down"
      label={label}
      text={label}
      toggleProps={{ size: "small", "aria-label": label }}
      groups={[
        {
          items: (["", ...BUTTON_STYLE_STATES] as const).map(value => ({
            id: value || "default",
            label: labels[value],
            checked: value === state,
            radio: true,
            onSelect: () => {
              onChange(value);
              menu.current?.querySelector("button")?.focus({ preventScroll: true });
            },
          })),
        },
      ]}
    />
    </div>
  );
}

/** 仅给当前按钮的画布 DOM 加临时状态，节点视图重建时重新应用。 */
export function useButtonStylePreview(view: EditorView, id: unknown, state: BlockStyleState) {
  useLayoutEffect(() => {
    if (!id || !state || view.isDestroyed) return;
    let element: Element | null = null;
    const attribute = "data-npe-style-state";
    const sync = () => {
      const target = !view.isDestroyed && blockTarget(view.state);
      const dom = target && target.node.attrs.id === id ? view.nodeDOM(target.pos) : null;
      const root = dom?.nodeType === 1 ? dom as Element : null;
      const current = root?.matches(".npe-button") ? root : root?.querySelector(".npe-button") ?? null;
      if (element !== current) element?.removeAttribute(attribute);
      element = current;
      element?.setAttribute(attribute, state.slice(1));
    };
    sync();
    const observer = new MutationObserver(sync);
    observer.observe(view.dom, { childList: true, subtree: true });
    return () => {
      observer.disconnect();
      element?.removeAttribute(attribute);
    };
  }, [view, id, state]);
}

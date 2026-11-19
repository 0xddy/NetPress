/** 引用元素颜色沿用原生 WP 结构；显隐是检查器会话状态。 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";
import { colord, extend } from "colord";
import a11y from "colord/plugins/a11y";
import { Button } from "../app/components/Button";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { Popover } from "../app/components/Popover";
import { bindingsOf } from "../bindings/service";
import { parseGradient } from "../schema/gradient";
import {
  elementColor,
  normalizeElements,
  resetElement,
  setElementColor,
  type ElementField,
  type ElementTarget,
} from "../schema/elements";
import { ColorRow } from "./colors/ColorRow";
import { GradientRow } from "./colors/GradientRow";
import type { ThemePalette } from "./controls/types";
import "./ElementsPanel.css";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";

extend([a11y]);
type ContrastWarning = "low" | "transparent" | null;

/** 读取画布实际颜色及其第一层非透明背景。 */
export function useCanvasContrast(
  store: EditorStore | undefined,
  id: string,
  enabled: boolean,
  selector: string,
  useSampleBackground = false,
) {
  const [warning, setWarning] = useState<ContrastWarning>(null);
  useLayoutEffect(() => {
    if (!store || !enabled) {
      setWarning(null);
      return;
    }
    const read = () => {
      if (store.canvas.view.isDestroyed) return;
      const target = findById(store.state.doc, id);
      const root = target ? store.canvas.view.nodeDOM(target.pos) : null;
      if (!(root instanceof HTMLElement)) {
        setWarning(null);
        return;
      }
      const sample = selector
        ? [...root.querySelectorAll<HTMLElement>(selector)].find((item) => !!item.textContent?.trim())
        : root;
      const view = root.ownerDocument.defaultView;
      if (!sample || !view) {
        setWarning(null);
        return;
      }
      const foreground = colord(view.getComputedStyle(sample).color);
      let ancestor: HTMLElement | null = useSampleBackground ? sample : root;
      let background = colord("");
      while (ancestor) {
        background = colord(view.getComputedStyle(ancestor).backgroundColor);
        if (background.isValid() && background.alpha() !== 0) break;
        ancestor = ancestor.parentElement;
      }
      if (!foreground.isValid() || !background.isValid() || background.alpha() === 0) {
        setWarning(null);
        return;
      }
      // WP 的 alpha 检查不假定透明色下方一定为白色。
      const readable = foreground.isReadable(background, { level: "AA", size: "normal" });
      setWarning(
        !readable
          ? foreground.alpha() < 1 || background.alpha() < 1
            ? null
            : "low"
          : foreground.alpha() < 1
            ? "transparent"
            : null,
      );
    };
    read();
    const canvas = store.canvas.view.dom;
    const observer = new MutationObserver(read);
    observer.observe(canvas, {
      attributes: true,
      attributeFilter: ["class", "style"],
      subtree: true,
      childList: true,
      characterData: true,
    });
    for (let ancestor = canvas.parentElement; ancestor; ancestor = ancestor.parentElement)
      observer.observe(ancestor, { attributes: true, attributeFilter: ["class", "style"] });
    const unsubscribe = store.subscribe(read);
    let frame = requestAnimationFrame(() => {
      frame = requestAnimationFrame(read);
    });
    return () => {
      observer.disconnect();
      unsubscribe();
      cancelAnimationFrame(frame);
    };
  }, [store, id, enabled, selector, useSampleBackground]);
  return warning;
}

const defaultTargets: readonly ElementTarget[] = ["link", "heading", "h1", "h2", "h3", "h4", "h5", "h6"];
const record = (raw: unknown): Record<string, unknown> =>
  raw && typeof raw === "object" && !Array.isArray(raw) ? (raw as Record<string, unknown>) : {};

export function ElementsPanel({
  store,
  node,
  palette,
  prefix,
  onChange,
  announce,
  targets = defaultTargets,
  defaultControls,
  textOnly = false,
  disabled = false,
}: {
  readonly targets?: readonly ElementTarget[] | undefined;
  readonly defaultControls?: readonly string[] | undefined;
  readonly textOnly?: boolean | undefined;
  readonly disabled?: boolean | undefined;
  readonly store?: EditorStore | undefined;
  readonly node: Node;
  readonly palette: ThemePalette;
  readonly prefix: string;
  readonly onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
  readonly announce: (text: string) => void;
}) {
  const elements = normalizeElements(node.attrs.elements);
  const warning = useCanvasContrast(store, String(node.attrs.id), !!elements?.link?.color?.text, "a");
  const warningMessage =
    warning === "transparent"
      ? __("Elements.TransparentTextWarning")
      : __("Elements.LinkContrastWarning");
  const announceRef = useRef(announce);
  announceRef.current = announce;
  useEffect(() => {
    if (warning) announceRef.current(warningMessage);
  }, [warning, warningMessage]);
  const bound = disabled || !!bindingsOf(node).elements;
  const [visibility, setVisibility] = useState<Partial<Record<ElementTarget, boolean>>>({});
  const [active, setActive] = useState<ElementTarget | null>(null);
  useEffect(() => {
    if (bound || (active && !targets.includes(active))) setActive(null);
  }, [bound, targets, active]);
  const [tab, setTab] = useState("text");
  const anchor = useRef<HTMLButtonElement | null>(null);
  const title = (target: ElementTarget) =>
    target === "link"
      ? __("Elements.Link")
      : target === "heading"
        ? __("Elements.Heading")
        : target === "button"
          ? __("Elements.Button")
          : target.toUpperCase();
  const configured = (target: ElementTarget) => !!elements?.[target];
  const fixed = (target: ElementTarget) => defaultControls?.includes(target) ?? false;
  const visible = (target: ElementTarget) => fixed(target) || (visibility[target] ?? configured(target));
  const empty = targets.length > 0 && !targets.some(visible);
  const reset = (target: ElementTarget) => {
    if (!bound && targets.includes(target))
      onChange({ elements: resetElement(node.attrs.elements, target) }, true);
  };
  const colorOf = (target: ElementTarget, field: ElementField, hover = false) => {
    const entry = record(elements?.[target]);
    return record(hover ? record(entry[":hover"]).color : entry.color)[field];
  };
  const value = active
    ? colorOf(active, tab === "hover" ? "text" : (tab as ElementField), tab === "hover")
    : null;
  const family = tab === "gradient" ? "gradient" : "color";
  const preset =
    typeof value === "string" && value.startsWith(`var:preset|${family}|`)
      ? value.slice(`var:preset|${family}|`.length)
      : null;
  const custom = typeof value === "string" && !preset ? value : null;
  const change = (slug: string | null, literal: string | null) => {
    if (!bound && active && targets.includes(active))
      onChange({
        elements: setElementColor(
          node.attrs.elements,
          active,
          tab === "hover" ? "text" : (tab as ElementField),
          slug ? `var:preset|${family}|${slug}` : literal,
          tab === "hover",
        ),
      });
  };
  const tabs =
    active === "link"
      ? [
          { id: "text", label: __("Common.Default") },
          { id: "hover", label: __("Elements.Hover") },
        ]
      : textOnly
        ? [{ id: "text", label: __("Elements.Text") }]
        : [
            { id: "text", label: __("Elements.Text") },
            { id: "background", label: __("Supports.Background") },
            { id: "gradient", label: __("GradientRow.Gradient") },
          ];
  const swatch = (raw: unknown) => {
    if (typeof raw === "string" && raw.startsWith("var:preset|gradient|"))
      return palette.gradients?.find((item) => item.slug === raw.slice(20))?.value;
    if (parseGradient(raw)) return String(raw);
    const color = elementColor(raw);
    const slug =
      typeof raw === "string" && raw.startsWith("var:preset|color|") ? raw.slice(17) : null;
    return slug ? (palette.colors.find((item) => item.slug === slug)?.value ?? color) : color;
  };
  const positionAnchor =
    anchor.current
      ?.closest(".npe-elements__row")
      ?.querySelector<HTMLElement>(".npe-elements__button") ?? anchor.current;
  const sidebar = positionAnchor?.closest(".npe-app__sidebar");
  const popoverOffset =
    sidebar && positionAnchor
      ? 15 + positionAnchor.getBoundingClientRect().left - sidebar.getBoundingClientRect().left
      : 31;
  return (
    <section class="npe-typography npe-elements" aria-labelledby={`${prefix}-elements-heading`}>
      <div class="npe-typography__heading">
        <h2 id={`${prefix}-elements-heading`}>{__("Elements.Title")}</h2>
        <DropdownMenu
          key={`${bound}-${targets.join(",")}`}
          icon={empty ? "plus" : "more-vertical"}
          label={__("Elements.Options")}
          toggleProps={{
            size: "small",
            disabled: bound,
            "aria-describedby": empty ? `${prefix}-elements-empty` : undefined,
          }}
          groups={[
            {
              label: __("Elements.Title"),
              items: targets.map((target) => ({
                id: target,
                label: title(target),
                checked: fixed(target) && configured(target) ? undefined : visible(target),
                disabled: bound || (fixed(target) && !configured(target)),
                accessibleWhenDisabled: fixed(target),
                closeOnSelect: false,
                ariaLabel: fixed(target)
                  ? configured(target) ? sprintf(__("DimensionsPanel.Reset"), title(target)) : undefined
                  : sprintf(
                      visible(target) ? __("BindingsPanel.HideAndReset") : __("BindingsPanel.Show"),
                      title(target),
                    ),
                onSelect: () => {
                  if (bound || !targets.includes(target)) return;
                  if (fixed(target)) {
                    reset(target);
                    if (active === target) setActive(null);
                    return;
                  }
                  const show = !visible(target);
                  setVisibility((current) => ({ ...current, [target]: show }));
                  if (!show) {
                    reset(target);
                    if (active === target) setActive(null);
                  } else announce(sprintf(__("LayoutPanel.IsNowVisible"), title(target)));
                },
              })),
            },
            {
              items: [
                {
                  id: "reset",
                  label: __("BindingsPanel.ResetAll"),
                  disabled: bound || !targets.some(configured),
                  onSelect: () => {
                    if (bound) return;
                    const cleared = targets.reduce<Record<string, unknown> | null>(
                      (current, target) => resetElement(current, target),
                      record(node.attrs.elements),
                    );
                    onChange({ elements: cleared }, true);
                    setVisibility({});
                    setActive(null);
                  },
                },
              ],
            },
          ]}
        />
      </div>
      {empty && (
        <span id={`${prefix}-elements-empty`} class="npe-elements__empty npe-sb-visually-hidden">
          {__("QueryPanel.AllOptionsAreCurrentlyHidden")}
        </span>
      )}
      {targets.filter(visible).map((target) => (
        <div class="npe-elements__row" key={target}>
          <button
            type="button"
            class="npe-elements__button"
            disabled={bound}
            aria-expanded={active === target}
            aria-haspopup="dialog"
            onClick={(event) => {
              anchor.current = event.currentTarget;
              setActive(active === target ? null : target);
              setTab("text");
            }}
          >
            <span class="npe-elements__swatches" aria-hidden="true">
              {[
                colorOf(target, "text"),
                target === "link"
                  ? colorOf(target, "text", true)
                  : textOnly
                    ? null
                    : (colorOf(target, "background") ?? colorOf(target, "gradient")),
              ].map((color, index) => (
                <span key={index} style={{ background: swatch(color) ?? undefined }} />
              ))}
            </span>
            {title(target)}
          </button>
          {configured(target) && (
            <Button
              icon="reset"
              size="small"
              label={__("ColorRow.Reset")}
              disabled={bound}
              onClick={(event) => {
                setVisibility((current) => ({ ...current, [target]: true }));
                reset(target);
                setActive(null);
                event.currentTarget.parentElement
                  ?.querySelector<HTMLButtonElement>("button")
                  ?.focus();
              }}
            />
          )}
          {target === "link" && warning && (
            <Button
              icon="caution"
              size="small"
              class="npe-elements__warning-button"
              label={__("Elements.LowContrast")}
              disabled={bound}
              aria-haspopup="dialog"
              aria-expanded={active === "link"}
              onClick={(event) => {
                anchor.current = event.currentTarget;
                setActive(active === "link" ? null : "link");
                setTab("text");
              }}
            />
          )}
        </div>
      ))}
      {active && targets.includes(active) && !bound && (
        <Popover
          anchor={positionAnchor}
          placement="left-start"
          offset={popoverOffset}
          width={260}
          class="npe-elements__popover"
          role="dialog"
          label={title(active)}
          trapFocus
          onClose={() => {
            setActive(null);
          }}
        >
          <div
            onKeyDown={(event) => {
              if (event.key === "Escape") {
                event.preventDefault();
                event.stopPropagation();
                setActive(null);
                anchor.current?.focus();
              }
            }}
          >
            <div
              role="tablist"
              aria-label={title(active)}
              class="npe-elements__tabs"
              onKeyDown={(event) => {
                const index = tabs.findIndex((item) => item.id === tab);
                let next = index;
                if (event.key === "ArrowRight") next = (index + 1) % tabs.length;
                else if (event.key === "ArrowLeft") next = (index + tabs.length - 1) % tabs.length;
                else if (event.key === "Home") next = 0;
                else if (event.key === "End") next = tabs.length - 1;
                else return;
                event.preventDefault();
                setTab(tabs[next]!.id);
                event.currentTarget.querySelectorAll<HTMLButtonElement>("button")[next]?.focus();
              }}
            >
              {tabs.map((item) => (
                <button
                  type="button"
                  role="tab"
                  id={`${prefix}-elements-${item.id}`}
                  aria-controls={`${prefix}-elements-panel`}
                  aria-selected={tab === item.id}
                  tabIndex={tab === item.id ? 0 : -1}
                  onClick={() => setTab(item.id)}
                  key={item.id}
                >
                  {item.label}
                </button>
              ))}
            </div>
            <div
              role="tabpanel"
              id={`${prefix}-elements-panel`}
              aria-labelledby={`${prefix}-elements-${tab}`}
              key={`${active}-${tab}`}
            >
              {tab === "gradient" ? (
                <GradientRow
                  inline
                  id={`${prefix}-element-gradient`}
                  preset={preset}
                  custom={custom}
                  palette={palette.gradients ?? []}
                  disabled={bound}
                  onChange={change}
                />
              ) : (
                <ColorRow
                  inline
                  id={`${prefix}-element-color`}
                  preset={preset}
                  custom={custom}
                  palette={palette.colors}
                  disabled={bound}
                  onChange={change}
                />
              )}
            </div>
            {active === "link" && warning && (
              <div class="npe-elements__warning" role="status">
                {warningMessage}
              </div>
            )}
          </div>
        </Popover>
      )}
    </section>
  );
}

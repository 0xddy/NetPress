/** 图片双色工具：弹层沿用 WP 两端选色，属性始终按稳定 ID 在同一事务内保存。 */
import { __, sprintf } from "@netpress/editor-sdk";
import { colord } from "colord";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import type { Command } from "prosemirror-state";
import { Button } from "../app/components/Button";
import { Popover } from "../app/components/Popover";
import { setBlockMarkup } from "../canvas/blocks";
import { duotoneColors } from "../canvas/views/image-duotone";
import { bindingsOf } from "../bindings/service";
import { ColorRow } from "../inspector/colors/ColorRow";
import { imageSource } from "../schema/schema";
import { findById } from "../serialize/ids";
import type { SegmentProps } from "./segments";
import { ToolbarButton } from "./ToolbarParts";
import "./ImageDuotoneControl.css";

export function ImageDuotoneControl({ props, sidebar = false }: {
  readonly props: SegmentProps;
  readonly sidebar?: boolean;
}) {
  const { palette, canvas } = props.store;
  const attrs = props.target.node.attrs;
  const id: unknown = attrs.id;
  const host = useRef<HTMLDivElement>(null);
  const currentId = useRef(id);
  currentId.current = id;
  const [open, setOpen] = useState(false);
  const [expanded, setExpanded] = useState<readonly boolean[]>([false, false]);
  const presets = palette.duotones ?? [];
  const custom = palette.supportsCustomDuotone !== false;
  const block = props.definition.name;
  const inherited = duotoneColors(block, { className: attrs.className, style: attrs.style }, palette);
  const hasOverride = !!attrs.duotonePreset || Array.isArray(attrs.duotone);
  const colors = duotoneColors(block, attrs, palette) ?? [];
  const hasValue = colors.length > 0;
  const preview = colors.length ? colors : ["#333", "#CCC"];
  const gradient = `linear-gradient(90deg, ${preview[0]} 0%, ${preview[0]} 50%, ${preview[1]} 50%, ${preview[1]} 100%)`;
  const close = () => {
    setOpen(false);
    setExpanded([false, false]);
  };
  useLayoutEffect(close, [id]);

  const command =
    (duotone: readonly string[] | null, duotonePreset: string | null): Command =>
    (state, dispatch) => {
      if (typeof id !== "string" || currentId.current !== id || !canvas.view.editable) return false;
      const target = findById(state.doc, id);
      if (
        !target ||
        !["core_image", "core_cover", "core_site_logo", "core_avatar", "core_post_author", "core_post_featured_image"].includes(target.node.type.name)
      )
        return false;
      const bindings = bindingsOf(target.node);
      if (bindings.duotone || bindings.duotonePreset) return false;
      if (dispatch)
        dispatch(
          setBlockMarkup(closeHistory(state.tr), target.pos, {
            ...target.node.attrs,
            duotone,
            duotonePreset,
          }),
        );
      return true;
    };
  const disabled = !props.can(command(null, null));
  useLayoutEffect(() => {
    if (disabled) close();
  }, [disabled]);
  const available =
    (custom || presets.length > 0 || hasOverride || !!inherited) &&
    !!(
      block === "core/avatar" ||
      block === "core/post-author" ||
      block === "core/post-featured-image" ||
      (block === "core/cover" && attrs.useFeaturedImage && canvas.featuredMediaId?.()) ||
      imageSource(attrs) ||
      attrs.media ||
      (props.definition.name === "core/site-logo" && canvas.siteIdentity?.get().logoId)
    );
  useLayoutEffect(() => {
    if (!available) close();
  }, [available]);
  if (!available) return null;
  const apply = (values: readonly string[] | null, preset: string | null = null) => {
    const change = command(values, preset);
    if (!props.can(change)) return;
    const focused = document.activeElement;
    props.run(change);
    // 工具栏通用 run 会聚焦画布；连续取色时仍留在当前控件。
    if (focused instanceof HTMLElement && focused.isConnected) focused.focus();
  };
  const changeColor = (index: number, slug: string | null, value: string | null) => {
    const next = slug ? palette.colors.find((item) => item.slug === slug)?.value : value;
    if (!next || !colord(next).isValid()) return;
    // 首次选色的另一端使用黑白默认值，而非未设置时的灰色预览。
    const latest = typeof id === "string" ? findById(props.store.state.doc, id)?.node.attrs : null;
    const pair = [...(duotoneColors(block, latest ?? attrs, palette) ?? ["#000000", "#FFFFFF"])];
    pair[index] = colord(next).toHex();
    apply(pair);
  };
  const toggle = (index: number) =>
    setExpanded(expanded.map((value, at) => (at === index ? !value : value)));
  return (
    <div ref={host} class={sidebar ? "npe-color-row" : "npe-wbt__menu"}>
      {sidebar ? (
        <button
          type="button"
          class={`npe-color-row__button${open ? " is-open" : ""}`}
          disabled={disabled}
          aria-haspopup="dialog"
          aria-expanded={open}
          onClick={() => (open ? close() : setOpen(true))}
        >
          <span class="npe-color-row__swatch" style={{ background: hasValue ? gradient : undefined }} aria-hidden="true" />
          <span class="npe-color-row__label">{__("ImageDuotone.Title")}</span>
        </button>
      ) : <ToolbarButton
        class="has-icon"
        showTooltip
        label={__("ImageDuotone.Apply")}
        disabled={disabled}
        aria-haspopup="dialog"
        aria-expanded={open}
        onClick={() => (open ? close() : setOpen(true))}
      >
        {hasValue ? (
          <span class="npe-image-duotone__indicator" style={{ background: gradient }} />
        ) : (
          <svg viewBox="0 0 24 24" width="24" height="24" fill="currentColor" aria-hidden="true">
            <path d="M12 3 2 21h20L12 3Zm0 3.1L19.5 19H12V6.1Z" />
          </svg>
        )}
      </ToolbarButton>}
      {open && !disabled && (
        <Popover
          anchor={host.current?.querySelector("button") ?? null}
          role="dialog"
          label={__("ImageDuotone.Title")}
          class="npe-image-duotone"
          width={262}
          offset={12}
          trapFocus
          onClose={close}
        >
          <h3>{__("ImageDuotone.Title")}</h3>
          <p>{__("ImageDuotone.Description")}</p>
          <div
            role="listbox"
            aria-label={__("ImageDuotone.Apply")}
            class="npe-image-duotone__presets"
            onKeyDown={(event) => {
              if (
                !["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown", "Home", "End"].includes(
                  event.key,
                )
              )
                return;
              const options = [
                ...event.currentTarget.querySelectorAll<HTMLButtonElement>("button"),
              ];
              const index = options.indexOf(document.activeElement as HTMLButtonElement);
              const next =
                event.key === "Home"
                  ? 0
                  : event.key === "End"
                    ? options.length - 1
                    : (index +
                        (["ArrowLeft", "ArrowUp"].includes(event.key) ? -1 : 1) +
                        options.length) %
                      options.length;
              event.preventDefault();
              event.stopPropagation();
              options[next]?.focus();
            }}
          >
            <button
              type="button"
              role="option"
              aria-label={__("ImageDuotone.Unset")}
              title={__("ImageDuotone.Unset")}
              aria-selected={attrs.duotonePreset === "unset"}
              class="npe-image-duotone__unset"
              onClick={() => apply(null, "unset")}
            />
            {presets.map((item) => (
              <button
                key={item.slug}
                type="button"
                role="option"
                aria-label={item.name}
                title={item.name}
                aria-selected={item.slug === attrs.duotonePreset}
                style={{
                  background: `linear-gradient(135deg, ${item.shadow} 50%, ${item.highlight} 50%)`,
                }}
                onClick={() => apply(null, item.slug)}
              />
            ))}
          </div>
          {custom && (
            <>
              <div
                class={`npe-image-duotone__gradient${hasValue ? "" : " is-unset"}`}
                style={{ background: gradient }}
              >
                {[0, 1].map((index) => (
                  <button
                    type="button"
                    aria-label={sprintf(
                      __("GradientRow.Stop"),
                      String(index * 100),
                      preview[index]!,
                    )}
                    aria-expanded={expanded[index]}
                    onClick={() => toggle(index)}
                  />
                ))}
              </div>
              {[__("ImageDuotone.Shadow"), __("ImageDuotone.Highlight")].map((label, index) => (
                <div key={index}>
                  <button
                    type="button"
                    class="npe-image-duotone__endpoint"
                    aria-expanded={expanded[index]}
                    aria-controls={`duotone-${String(id)}-${index}`}
                    onClick={() => toggle(index)}
                  >
                    <span
                      class={colors.length ? "" : "is-unset"}
                      style={{ background: colors[index] }}
                    />
                    {label}
                  </button>
                  {expanded[index] && (
                    <div id={`duotone-${String(id)}-${index}`} role="group" aria-label={label}>
                      <ColorRow
                        id={`duotone-color-${String(id)}-${index}`}
                        inline
                        hideClear
                        preset={null}
                        custom={colors[index] ?? null}
                        palette={palette.colors}
                        disabled={disabled}
                        onChange={(slug, value) => changeColor(index, slug, value)}
                      />
                    </div>
                  )}
                </div>
              ))}
            </>
          )}
          <div class="npe-image-duotone__actions">
            <Button variant="tertiary" disabled={!hasOverride} onClick={() => apply(null)}>
              {inherited ? __("Common.Default") : __("RefControl.Clear")}
            </Button>
          </div>
        </Popover>
      )}
    </div>
  );
}

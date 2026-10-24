/**
 * supports 的控件（E5 的「样式」「颜色」「高级」三组，加「间距」）：样式变体、对齐、背景 / 文字色（取主题调色板）、
 * 内外边距（取主题间距预设）、锚点、自定义类。只画定义声明了的。
 */
import type { Node } from "prosemirror-model";
import type { BlockDefinition } from "../schema/definitions";
import { isAnchor, supportsClassName } from "../schema/supports";
import { Icon } from "../ui/icon";
import { ColorControl, SelectControl, TextControl } from "./controls";
import type { SelectOption, ThemePalette } from "./controls/types";
import { enumOptions } from "./labels";

export interface SupportsPanelsProps {
  readonly definition: BlockDefinition;
  readonly node: Node;
  readonly palette: ThemePalette;
  readonly prefix: string;
  readonly onChange: (name: string, value: unknown) => void;
}

function text(node: Node, name: string): string {
  const value = node.attrs[name];
  return typeof value === "string" ? value : "";
}

/** 折叠组（np-box--flat）。 */
export function Box(props: {
  readonly title: string;
  readonly open?: boolean | undefined;
  readonly children: preact.ComponentChildren;
}) {
  return (
    <details class="np-box np-box--flat npe-insp__box" open={props.open !== false}>
      <summary>
        {props.title}
        <span class="np-spacer" />
        <span class="np-box__chev">
          <Icon name="chevron-down" />
        </span>
      </summary>
      <div class="np-box__body">{props.children}</div>
    </details>
  );
}

/** 对齐的选项：定义自己的 align 枚举，或 supports.align（前面加「无」）。 */
export function alignOptions(definition: BlockDefinition): SelectOption[] | null {
  const own = definition.attributes.align;
  if (own?.type === "enum" && own.values && own.values.length > 0)
    return enumOptions("align", own.values);
  const supported = definition.supports?.align;
  if (supported && supported.length > 0) return enumOptions("align", ["none", ...supported]);
  return null;
}

function spacingOptions(palette: ThemePalette): SelectOption[] {
  return [
    { value: "", label: "无" },
    ...palette.spacing.map((p) => ({ value: p.slug, label: `${p.name}（${p.value}）` })),
  ];
}

/** 样式变体：卡片单选。 */
export function StylePicker(props: {
  readonly definition: BlockDefinition;
  readonly value: string;
  readonly prefix: string;
  readonly onChange: (value: string) => void;
}) {
  const styles = props.definition.styles ?? [];
  if (styles.length === 0) return null;
  const options = [{ name: "", label: "默认" }, ...styles];
  const group = `${props.prefix}-style`;
  return (
    <div class="npe-styles" role="radiogroup" aria-label="样式">
      {options.map((style) => (
        <label
          class={`npe-style ${props.value === style.name ? "is-current" : ""}`}
          key={style.name}
        >
          <input
            type="radio"
            name={group}
            value={style.name}
            checked={props.value === style.name}
            onChange={() => props.onChange(style.name)}
          />
          <span class={`npe-style__demo ${style.name ? `npe-style__demo--${style.name}` : ""}`} />
          <span>{style.label}</span>
        </label>
      ))}
    </div>
  );
}

/** 样式 / 颜色 / 间距 / 高级。 */
export function SupportsPanels({
  definition,
  node,
  palette,
  prefix,
  onChange,
}: SupportsPanelsProps) {
  const supports = definition.supports;
  const aligns = alignOptions(definition);
  const hasStyles = (definition.styles?.length ?? 0) > 0;
  const hasColor = supports?.backgroundColor === true || supports?.textColor === true;
  const marginTop = supports?.margin?.includes("top") === true;
  const marginBottom = supports?.margin?.includes("bottom") === true;
  const hasSpacing = supports?.padding === true || marginTop || marginBottom;
  const hasAdvanced = supports?.anchor === true || supportsClassName(definition);
  const currentAlign =
    text(node, "align") || (definition.attributes.align?.default as string) || "none";
  return (
    <>
      {(hasStyles || aligns) && (
        <Box title="样式">
          {hasStyles && (
            <StylePicker
              definition={definition}
              value={text(node, "style")}
              prefix={prefix}
              onChange={(value) => onChange("style", value || null)}
            />
          )}
          {aligns && (
            <SelectControl
              id={`${prefix}-align`}
              label="对齐"
              value={currentAlign}
              options={aligns}
              segmented={aligns.length <= 6}
              onChange={(value) => onChange("align", value)}
            />
          )}
        </Box>
      )}
      {hasColor && (
        <Box title="颜色">
          {supports?.backgroundColor && (
            <ColorControl
              id={`${prefix}-bg`}
              label="背景"
              value={text(node, "backgroundColor") || null}
              palette={palette.colors}
              onChange={(value) => onChange("backgroundColor", value)}
            />
          )}
          {supports?.textColor && (
            <ColorControl
              id={`${prefix}-color`}
              label="文字"
              value={text(node, "textColor") || null}
              palette={palette.colors}
              onChange={(value) => onChange("textColor", value)}
            />
          )}
          {palette.colors.length > 0 && <span class="np-help">来自当前主题的调色板。</span>}
        </Box>
      )}
      {hasSpacing && (
        <Box title="间距">
          {supports?.padding && (
            <SelectControl
              id={`${prefix}-padding`}
              label="内边距"
              value={text(node, "padding")}
              options={spacingOptions(palette)}
              segmented={false}
              onChange={(value) => onChange("padding", value || null)}
            />
          )}
          {marginTop && (
            <SelectControl
              id={`${prefix}-margin-top`}
              label="上外边距"
              value={text(node, "marginTop")}
              options={spacingOptions(palette)}
              segmented={false}
              onChange={(value) => onChange("marginTop", value || null)}
            />
          )}
          {marginBottom && (
            <SelectControl
              id={`${prefix}-margin-bottom`}
              label="下外边距"
              value={text(node, "marginBottom")}
              options={spacingOptions(palette)}
              segmented={false}
              onChange={(value) => onChange("marginBottom", value || null)}
            />
          )}
          {palette.spacing.length === 0 && <span class="np-help">主题没有间距预设。</span>}
        </Box>
      )}
      {hasAdvanced && (
        <Box title="高级" open={false}>
          {supports?.anchor && (
            <TextControl
              id={`${prefix}-anchor`}
              label="锚点"
              value={text(node, "anchor")}
              placeholder="例如 qinling"
              pattern="^[A-Za-z][A-Za-z0-9_-]*$"
              help="页内链接用，只能是字母、数字、连字符。"
              onChange={(value) =>
                onChange("anchor", value === "" || isAnchor(value) ? value || null : null)
              }
            />
          )}
          {supportsClassName(definition) && (
            <TextControl
              id={`${prefix}-class`}
              label="自定义类"
              value={text(node, "className")}
              onChange={(value) => onChange("className", value || null)}
            />
          )}
        </Box>
      )}
    </>
  );
}

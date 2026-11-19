/**
 * 属性 schema → 控件（E5「图片」那一组）：按类型选控件，内容属性（画布里编辑的那个）与 align（样式一组里）不在这里。
 * 控件只管值，改了就 onChange(name, value)；媒体选完顺手把 src / width / height 填上。
 */
import type { Node } from "prosemirror-model";
import { imageAttrsFrom } from "../media/service";
import { EXTRA_ATTRS, imageSource } from "../schema/schema";
import { BORDER_ATTRIBUTES } from "../schema/border";
import { consumedAttribute } from "../schema/canvas";
import type { AttributeSchema, BlockDefinition } from "../schema/definitions";
import { contentAttribute } from "../schema/definitions";
import {
  ColorControl,
  JsonControl,
  MediaControl,
  NumberControl,
  RefControl,
  RichTextControl,
  SelectControl,
  TextControl,
  ToggleControl,
} from "./controls";
import type { MediaValue, ThemePalette } from "./controls/types";
import { enumOptions } from "./labels";
import { bindingsOf } from "../bindings/service";

export interface AttributeControlsProps {
  readonly definition: BlockDefinition;
  readonly node: Node;
  readonly palette: ThemePalette;
  readonly apiBase?: string | undefined;
  /** 正在编辑的内容 ID（媒体窗口里上传时的「上传至」）。 */
  readonly attachedTo?: number | undefined;
  /** 表单 id 前缀（区块 id）。 */
  readonly prefix: string;
  readonly onChange: (name: string, value: unknown) => void;
  /** 一次改多个属性（媒体选完填 src / width / height）。 */
  readonly onChangeMany: (patch: Readonly<Record<string, unknown>>) => void;
  /** 已由专用面板呈现的属性。 */
  readonly exclude?: readonly string[];
}

/** 在画布里就地编辑、检查器不重复出控件的属性（图集的图在格子里加删，嵌入的来源由地址算出）。 */
const CANVAS_EDITED: Readonly<Record<string, readonly string[]>> = {
  "core/heading": ["level", "levelOptions"],
  "core/gallery": ["items"],
  "core/details": ["showContent", "name", "placeholder", "layout", "allowedBlocks"],
  "core/accordion": ["iconPosition", "showIcon", "autoclose", "headingLevel", "levelOptions", "background", "backgroundImage", "backgroundSize", "backgroundPosition", "backgroundRepeat", "backgroundAttachment", "ariaLabel", "layout"],
  "core/accordion-item": ["openByDefault", "layout"],
  "core/accordion-heading": ["level", "openByDefault", "iconPosition", "showIcon", "layout"],
  "core/accordion-panel": ["layout", "allowedBlocks"],
  "core/tabs": ["activeTabIndex", "layout"],
  "core/tab-list": ["tabs", "ariaLabel", "layout"],
  "core/tab-panels": ["layout"],
  "core/tab-panel": ["label", "layout"],
  // 地址由画布的解析流程管理，媒体设置按播放器能力单独呈现。
  "core/embed": ["url", "provider", "allowResponsive", "playback"],
};

const CORE_APPEARANCE_FIELDS = new Set<string>([...BORDER_ATTRIBUTES, "gradient", "customGradient", "customCss"]);

/** 这个属性要不要在「区块」一组里出控件。 */
export function isEditableAttribute(definition: BlockDefinition, name: string): boolean {
  if (name === contentAttribute(definition.content)) return false;
  if (name === consumedAttribute(definition)) return false;
  if (name === "align") return false;
  if (definition.name.startsWith("core/") && CORE_APPEARANCE_FIELDS.has(name)) return false;
  // 已有元素色专用控件时不再暴露同一配置的原始 JSON。
  if (name === "elements" && (definition.supports?.elementColors?.length ?? 0) > 0) return false;
  if (CANVAS_EDITED[definition.name]?.includes(name)) return false;
  return true;
}

/** 可编辑的属性（按定义顺序）。 */
export function editableAttributes(
  definition: BlockDefinition,
  node?: Node,
  exclude: readonly string[] = [],
): [string, AttributeSchema][] {
  return Object.entries(definition.attributes).filter(
    ([name]) =>
      isEditableAttribute(definition, name) &&
      !exclude.includes(name) &&
      (!node || !bindingsOf(node)[name]),
  );
}

function stringOf(value: unknown): string {
  return typeof value === "string" ? value : value == null ? "" : String(value);
}

function numberOf(value: unknown): number | null {
  return typeof value === "number" && Number.isFinite(value) ? value : null;
}

/** 一个属性的控件。 */
export function AttributeControl(props: {
  readonly name: string;
  readonly schema: AttributeSchema;
  readonly definition: BlockDefinition;
  readonly node: Node;
  readonly palette: ThemePalette;
  readonly apiBase?: string | undefined;
  readonly attachedTo?: number | undefined;
  readonly id: string;
  readonly onChange: (value: unknown) => void;
  readonly onChangeMany: (patch: Readonly<Record<string, unknown>>) => void;
}) {
  const { name, schema, node, id } = props;
  const label = schema.title ?? name;
  const image = props.definition.name === "core/image";
  const value = image && name === "src" ? imageSource(node.attrs) : node.attrs[name];
  const update = (patch: Readonly<Record<string, unknown>>) => {
    const extra = node.attrs[EXTRA_ATTRS];
    if (image && "src" in patch && !bindingsOf(node).src && extra && Object.hasOwn(extra, "url")) {
      // 作者明确改了地址或移除媒体，清掉旧回退，同时保留插件属性。
      const remaining = { ...extra };
      delete remaining.url;
      props.onChangeMany({
        ...patch,
        [EXTRA_ATTRS]: Object.keys(remaining).length ? remaining : null,
      });
    } else {
      props.onChangeMany(patch);
    }
  };
  switch (schema.type) {
    case "string":
      return (
        <TextControl
          id={id}
          label={label}
          value={stringOf(value)}
          onChange={props.onChange}
          multiline={name === "html" || name === "text"}
          maxLength={schema.maxLength ?? undefined}
          pattern={schema.pattern ?? undefined}
        />
      );
    case "url":
      return (
        <TextControl
          id={id}
          label={label}
          value={stringOf(value)}
          onChange={image && name === "src" ? (src) => update({ src }) : props.onChange}
          type="url"
          maxLength={schema.maxLength ?? undefined}
        />
      );
    case "integer":
    case "number":
      return (
        <NumberControl
          id={id}
          label={label}
          value={numberOf(value)}
          onChange={props.onChange}
          min={schema.min}
          max={schema.max}
          step={schema.type === "integer" ? 1 : "any"}
        />
      );
    case "boolean":
      return (
        <ToggleControl id={id} label={label} value={value === true} onChange={props.onChange} />
      );
    case "enum":
      return (
        <SelectControl
          id={id}
          label={label}
          value={stringOf(value)}
          onChange={props.onChange}
          options={enumOptions(name, schema.values ?? [])}
        />
      );
    case "richtext":
      if (schema.plain)
        return (
          <TextControl
            id={id}
            label={label}
            value={stringOf(value)}
            onChange={props.onChange}
            multiline
          />
        );
      return (
        <RichTextControl id={id} label={label} value={stringOf(value)} onChange={props.onChange} />
      );
    case "color":
      return (
        <ColorControl
          id={id}
          label={label}
          value={typeof value === "string" && value !== "" ? value : null}
          onChange={props.onChange}
          palette={props.palette.colors}
        />
      );
    case "media": {
      const attrs = props.definition.attributes;
      const known: MediaValue | undefined =
        typeof value === "number"
          ? {
              id: value,
              url: image
                ? imageSource(node.attrs)
                : typeof node.attrs.src === "string"
                  ? node.attrs.src
                  : undefined,
              width: numberOf(node.attrs.width) ?? undefined,
              height: numberOf(node.attrs.height) ?? undefined,
            }
          : undefined;
      return (
        <MediaControl
          id={id}
          label={label}
          value={numberOf(value)}
          media={known}
          mime={props.definition.name === "core/image" ? "image/" : undefined}
          attachedTo={props.attachedTo}
          onChange={(next) => {
            const patch: Record<string, unknown> = { [name]: next };
            if (next === null && "src" in attrs) patch.src = "";
            update(patch);
          }}
          onPick={(media) => {
            // 「附件显示设置」选的尺寸 / 对齐 / 链接到：算法与节点视图共用，只写这个区块真有的属性
            const patch: Record<string, unknown> = { [name]: media.id };
            for (const [key, next] of Object.entries(imageAttrsFrom(media))) {
              if (key !== "media" && key in attrs) patch[key] = next;
            }
            if (image && node.attrs.isDecorative === true) {
              patch.alt = "";
              patch.link = "";
            }

            update(patch);
          }}
        />
      );
    }
    case "ref":
      return (
        <RefControl
          id={id}
          label={label}
          value={numberOf(value)}
          onChange={props.onChange}
          to={schema.to ?? "content:post"}
          apiBase={props.apiBase}
        />
      );
    case "array":
    case "object":
      return <JsonControl id={id} label={label} value={value} onChange={props.onChange} />;
    default:
      return null;
  }
}

/** 区块一组里的全部属性控件。 */
export function AttributeControls(props: AttributeControlsProps) {
  const entries = editableAttributes(props.definition, props.node, props.exclude);
  if (entries.length === 0) return null;
  return (
    <>
      {entries.map(([name, schema]) => (
        <AttributeControl
          key={name}
          name={name}
          schema={schema}
          definition={props.definition}
          node={props.node}
          palette={props.palette}
          apiBase={props.apiBase}
          attachedTo={props.attachedTo}
          id={`${props.prefix}-${name}`}
          onChange={(value) => props.onChange(name, value)}
          onChangeMany={props.onChangeMany}
        />
      ))}
    </>
  );
}

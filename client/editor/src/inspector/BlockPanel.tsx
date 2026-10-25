/**
 * 检查器的「区块」标签（E5）：头部（图标、类型、第几个区块 / 来自哪个插件、「变换」）+ 属性一组 + supports 几组。
 * 没选中给空态；多选给提示；未知区块（插件没启用）只说明不编辑。改属性走 setBlockAttr，不抢画布焦点。
 */
import type { Node } from "prosemirror-model";
import {
  blockRange,
  blockTarget,
  definitionOf,
  setBlockAttrs,
  type BlockTarget,
} from "../canvas/blocks";
import { isPluginBlock } from "../inserter/catalog";
import { UNKNOWN } from "../schema/schema";
import { hasTransforms, typeMenuItems } from "../toolbar/typeMenu";
import { Icon } from "../ui/icon";
import { DropMenu } from "../ui/menu";
import { useEditorState, type EditorStore } from "../ui/store";
import { blockEditProps } from "../plugins/props";
import { useModule } from "../plugins/useModule";
import { attributeSaid } from "./announce";
import { AttributeControls, editableAttributes } from "./attributes";
import { Box, SupportsPanels } from "./supports";

export interface BlockPanelProps {
  readonly store: EditorStore;
  readonly announce: (text: string) => void;
}

function Empty(props: { readonly title: string; readonly text?: string | undefined }) {
  return (
    <div class="np-empty np-empty--compact npe-insp__empty">
      <div class="np-empty__title">{props.title}</div>
      {props.text && <p class="np-empty__text">{props.text}</p>}
    </div>
  );
}

/** 头部下面那行小字：第几个顶层区块 / 在哪个容器里 / 来自哪个插件。 */
export function describeTarget(store: EditorStore, target: BlockTarget): string {
  const { codec } = store.canvas;
  const definition = definitionOf(codec, target.node.type);
  if (definition && isPluginBlock(definition)) return `来自插件 ${definition.pluginId}`;
  if (target.depth === 1) return `第 ${target.index + 1} 个区块`;
  const parent = definitionOf(codec, target.parent.type);
  return parent ? `在${parent.title}里` : "";
}

/** 区块标签。 */
export function BlockPanel({ store, announce }: BlockPanelProps) {
  const state = useEditorState(store);
  const { view, codec } = store.canvas;
  const range = blockRange(state);
  if (range) return <Empty title={`已选 ${range.count} 个区块`} text="一次改一个区块的设置。" />;
  const target = blockTarget(state);
  if (!target) return <Empty title="没有选中的区块" text="点画布里的区块，这里显示它的设置。" />;

  const node: Node = target.node;
  if (node.type.name === UNKNOWN) {
    const type = String(node.attrs.type ?? "");
    return (
      <div class="npe-insp__body">
        <div class="npe-insp__head">
          <span class="npe-insp__icon">
            <Icon name="code" size={18} />
          </span>
          <div class="npe-insp__title">
            <strong>{type.slice(type.indexOf("/") + 1) || "未知区块"}</strong>
            <span>{type}</span>
          </div>
        </div>
        <p class="np-help npe-insp__note">该插件没有启用，这里不能编辑，保存时原样保留。</p>
      </div>
    );
  }
  const definition = definitionOf(codec, node.type);
  if (!definition) return <Empty title="没有选中的区块" />;

  const prefix = `npe-${String(node.attrs.id ?? target.pos)}`;
  const plugins = store.canvas.plugins;
  const module = useModule(store, definition);
  const autoInspector = module?.autoInspector !== false;
  // 改属性：看不见的那几类（对齐、样式、间距、开关）顺手播一句
  const setAttrs = (patch: Readonly<Record<string, unknown>>) => {
    if (!setBlockAttrs(patch)(view.state, view.dispatch)) return;
    for (const [name, value] of Object.entries(patch)) {
      const said = attributeSaid(definition, store.palette, name, value);
      if (said !== null) {
        announce(said);
        break;
      }
    }
  };
  const run = (
    command: Parameters<typeof typeMenuItems>[2] extends (c: infer C, ...r: never[]) => void
      ? C
      : never,
    said?: string,
  ) => {
    if (!command(view.state, view.dispatch)) return;
    view.focus();
    if (said) announce(said);
  };
  const can = (command: Parameters<typeof run>[0]) => command(view.state);
  const menu = typeMenuItems(codec, target, run, can);
  const attributes = editableAttributes(definition);

  return (
    <div class="npe-insp__body">
      <div class="npe-insp__head">
        <span class="npe-insp__icon">
          <Icon name={definition.icon} size={18} />
        </span>
        <div class="npe-insp__title">
          <strong>{definition.title}</strong>
          <span>{describeTarget(store, target)}</span>
        </div>
        <span class="np-spacer" />
        {menu.length > 0 && (
          <DropMenu
            label={hasTransforms(codec, target) ? "变换" : "包进"}
            items={menu}
            buttonClass="np-btn np-btn--ghost np-btn--sm"
            align="end"
            onClose={() => view.focus()}
          >
            {hasTransforms(codec, target) ? "变换" : "包进"}
            <Icon name="chevron-down" size={14} />
          </DropMenu>
        )}
      </div>
      {autoInspector && attributes.length > 0 && (
        <Box title={definition.title}>
          <AttributeControls
            definition={definition}
            node={node}
            palette={store.palette}
            apiBase={store.context?.apiBase}
            attachedTo={store.media.attachedTo ?? undefined}
            prefix={prefix}
            onChange={(name, value) => setAttrs({ [name]: value })}
            onChangeMany={setAttrs}
          />
        </Box>
      )}
      {module?.inspector && plugins && (
        <div class="npe-insp__module">
          {module.inspector(
            blockEditProps({
              codec,
              view,
              plugins,
              definition,
              node,
              pos: () => blockTarget(view.state)?.pos,
              selected: true,
            }),
          )}
        </div>
      )}
      <SupportsPanels
        definition={definition}
        node={node}
        palette={store.palette}
        prefix={prefix}
        onChange={(name, value) => setAttrs({ [name]: value })}
      />
    </div>
  );
}

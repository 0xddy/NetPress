/**
 * 区块的设置（E5 的检查器「区块」标签，43 起也是新外壳设置栏的「区块」标签）：
 * 头部（图标、名称、说明 / 第几个区块、「变换」）+ 属性一组 + supports 几组 + 外壳追加的面板（「插件」）。
 * 没选中给空态；多选给提示；未知区块（插件没启用）只说明不编辑。改属性走 setBlockAttr，不抢画布焦点。
 * `variant` 决定头部与空态的样子：`inspector` 是旧检查器那套类，`sidebar` 是照 WordPress 的区块卡。
 */
import type { ComponentChildren } from "preact";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { sprintf, __, WpIcon } from "@netpress/editor-sdk";
import {
  blockRange,
  blockTarget,
  definitionOf,
  setBlockAttrs,
  type BlockTarget,
} from "../canvas/blocks";
import { isPluginBlock } from "../inserter/catalog";
import { blockName } from "../canvas/names";
import { blockVisibility, currentViewport, isBlockHidden } from "../canvas/visibility";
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
import { QueryPanel } from "./query/QueryPanel";
import { QueryPaginationPanel } from "./query/QueryPaginationPanel";
import { BindingsPanel } from "./bindings/BindingsPanel";

/** 头部与空态的样子。 */
export type BlockPanelVariant = "inspector" | "sidebar";

export interface BlockPanelProps {
  readonly store: EditorStore;
  readonly announce: (text: string) => void;
  /** 缺省是旧检查器的样子；设置栏给 `sidebar`（WordPress 的区块卡）。 */
  readonly variant?: BlockPanelVariant | undefined;
  /** 跟在属性与 supports 后面的面板（设置栏的「插件」面板）。 */
  readonly footer?: ((target: BlockTarget) => ComponentChildren) | undefined;
}

function Empty(props: {
  readonly title: string;
  readonly text?: string | undefined;
  readonly variant: BlockPanelVariant;
}) {
  if (props.variant === "sidebar") {
    return (
      <div class="npe-block-empty">
        <p class="npe-block-empty__title">{props.title}</p>
        {props.text && <p class="npe-block-empty__text">{props.text}</p>}
      </div>
    );
  }
  return (
    <div class="np-empty np-empty--compact npe-insp__empty">
      <div class="np-empty__title">{props.title}</div>
      {props.text && <p class="np-empty__text">{props.text}</p>}
    </div>
  );
}

/** 区块卡（照 WordPress 的 block-editor-block-card）：图标 + 名称 + 说明 + 在哪儿。 */
function BlockCard(props: {
  readonly icon: string;
  readonly title: string;
  readonly name: string;
  readonly description?: string | null | undefined;
}) {
  return (
    <div class="npe-block-card">
      <span class="npe-block-card__icon" aria-hidden="true">
        <WpIcon name={props.icon} />
      </span>
      <div class="npe-block-card__content">
        <h2 class="npe-block-card__title">
          <span class="npe-block-card__name">{props.name || props.title}</span>
          {props.name && (
            <span class="npe-block-card__badge">
              <span class="npe-block-card__badge-text">{props.title}</span>
            </span>
          )}
        </h2>
        {props.description && <p class="npe-block-card__description">{props.description}</p>}
      </div>
    </div>
  );
}

/** 头部下面那行小字：第几个顶层区块 / 在哪个容器里 / 来自哪个插件。 */
export function describeTarget(store: EditorStore, target: BlockTarget): string {
  const { codec } = store.canvas;
  const definition = definitionOf(codec, target.node.type);
  if (definition && isPluginBlock(definition))
    return sprintf(__("来自插件 {0}"), definition.pluginId);
  if (target.depth === 1) return sprintf(__("第 {0} 个区块"), target.index + 1);
  const parent = definitionOf(codec, target.parent.type);
  return parent ? sprintf(__("在{0}里"), parent.title) : "";
}

/** 区块标签。 */
export function BlockPanel({ store, announce, variant = "inspector", footer }: BlockPanelProps) {
  const state = useEditorState(store);
  const { view, codec } = store.canvas;
  const sidebar = variant === "sidebar";
  const range = blockRange(state);
  if (range)
    return (
      <Empty
        title={sprintf(__("已选 {0} 个区块"), range.count)}
        text={__("一次改一个区块的设置。")}
        variant={variant}
      />
    );
  const target = blockTarget(state);
  if (!target)
    return (
      <Empty
        title={__("没有选中的区块")}
        text={__("点画布里的区块，这里显示它的设置。")}
        variant={variant}
      />
    );

  const node: Node = target.node;
  if (node.type.name === UNKNOWN) {
    const type = String(node.attrs.type ?? "");
    const name = type.slice(type.indexOf("/") + 1) || __("未知区块");
    if (sidebar) {
      return (
        <BlockCard
          icon="code"
          title={name}
          name={blockName(node)}
          description={__("该插件没有启用，这里不能编辑，保存时原样保留。")}
        />
      );
    }
    return (
      <div class="npe-insp__body">
        <div class="npe-insp__head">
          <span class="npe-insp__icon">
            <Icon name="code" size={18} />
          </span>
          <div class="npe-insp__title">
            <strong>{blockName(node) || name}</strong>
            <span>{type}</span>
          </div>
        </div>
        <p class="np-help npe-insp__note">{__("该插件没有启用，这里不能编辑，保存时原样保留。")}</p>
      </div>
    );
  }
  const definition = definitionOf(codec, node.type);
  if (!definition) return <Empty title={__("没有选中的区块")} variant={variant} />;

  const prefix = `npe-${String(node.attrs.id ?? target.pos)}`;
  const plugins = store.canvas.plugins;
  const module = useModule(store, definition);
  const autoInspector = module?.autoInspector !== false;
  // 改属性：看不见的那几类（对齐、样式、间距、开关）顺手播一句
  const setAttrs = (patch: Readonly<Record<string, unknown>>, separateHistory = false) => {
    // 重置、术语增删与分页设置各自独立，不与前后输入合并成同一个撤销步骤。
    const separate =
      separateHistory ||
      (definition.name === "core/query" && "termFilters" in patch) ||
      definition.name === "core/query-pagination" ||
      definition.name === "core/query-pagination-numbers";
    if (
      !setBlockAttrs(patch)(view.state, (transaction) => {
        view.dispatch(separate ? closeHistory(transaction) : transaction);
        if (separate) view.dispatch(closeHistory(view.state.tr));
      })
    )
      return;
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
  const dedicatedAttributes = sidebar && definition.name === "core/paragraph" ? ["dropCap"] : [];
  const attributes = editableAttributes(definition, node, dedicatedAttributes);
  const queryPanel = sidebar && definition.name === "core/query";
  const paginationPanel =
    sidebar &&
    (definition.name === "core/query-pagination" ||
      definition.name === "core/query-pagination-numbers");

  return (
    <div class="npe-insp__body">
      {sidebar ? (
        <>
          <BlockCard
            icon={definition.icon}
            title={definition.title}
            name={blockName(node)}
            description={definition.description}
          />
          {isBlockHidden(codec, node, currentViewport(state)) && (
            <span class="npe-block-visibility-info">
              <WpIcon name="unseen" size={24} />
              <span>
                {blockVisibility(node) === false
                  ? __("区块已隐藏。")
                  : sprintf(
                      __("区块在 {0} 上已隐藏"),
                      currentViewport(state) === "desktop"
                        ? __("桌面端")
                        : currentViewport(state) === "tablet"
                          ? __("平板电脑")
                          : __("移动端"),
                    )}
              </span>
            </span>
          )}
        </>
      ) : (
        <div class="npe-insp__head">
          <span class="npe-insp__icon">
            <Icon name={definition.icon} size={18} />
          </span>
          <div class="npe-insp__title">
            <strong>{blockName(node) || definition.title}</strong>
            <span>{describeTarget(store, target)}</span>
          </div>
          <span class="np-spacer" />
          {menu.length > 0 && (
            <DropMenu
              label={hasTransforms(codec, target) ? __("变换") : __("包进")}
              items={menu}
              buttonClass="np-btn np-btn--ghost np-btn--sm"
              align="end"
              onClose={() => view.focus()}
            >
              {hasTransforms(codec, target) ? __("变换") : __("包进")}
              <Icon name="chevron-down" size={14} />
            </DropMenu>
          )}
        </div>
      )}
      {queryPanel && (
        <QueryPanel
          announce={announce}
          key={prefix}
          store={store}
          node={node}
          definition={definition}
          prefix={prefix}
          onChange={setAttrs}
        />
      )}
      {paginationPanel && (
        <QueryPaginationPanel
          announce={announce}
          key={prefix}
          store={store}
          node={node}
          definition={definition}
          prefix={prefix}
          onChange={setAttrs}
        />
      )}
      {!queryPanel && !paginationPanel && autoInspector && attributes.length > 0 && (
        <Box
          title={sidebar && definition.name === "core/paragraph" ? __("排版") : definition.title}
          sidebar={sidebar}
        >
          <AttributeControls
            definition={definition}
            node={node}
            palette={store.palette}
            apiBase={store.context?.apiBase}
            attachedTo={store.media.attachedTo ?? undefined}
            prefix={prefix}
            onChange={(name, value) => setAttrs({ [name]: value })}
            onChangeMany={setAttrs}
            exclude={dedicatedAttributes}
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
      {!queryPanel && !paginationPanel && (
        <SupportsPanels
          announce={announce}
          sidebar={sidebar}
          definition={definition}
          node={node}
          palette={store.palette}
          prefix={prefix}
          onChange={(name, value) => setAttrs({ [name]: value })}
          onChangeMany={setAttrs}
          beforeAdvanced={<BindingsPanel store={store} target={target} definition={definition} />}
        />
      )}
      {footer?.(target)}
    </div>
  );
}

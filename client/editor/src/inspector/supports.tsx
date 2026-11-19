import { setImageDimensions, IMAGE_DIMENSION_NAMES } from "../canvas/image-dimensions";
import type { Transaction } from "prosemirror-state";
import { setBlockAttrs, setBlockMarkup } from "../canvas/blocks";
import { findById } from "../serialize/ids";
import { closeHistory } from "prosemirror-history";
import { SpacerSettings } from "./SpacerSettings";
import { blockTarget, definitionOf } from "../canvas/blocks";
/**
 * supports 的控件（E5 的「样式」「颜色」「高级」三组，加「间距」）：样式变体、对齐、背景 / 文字色（取主题调色板）、
 * 内外边距（取主题间距预设）、锚点、自定义类。只画定义声明了的。
 */
import type { Node } from "prosemirror-model";
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { useContext } from "preact/hooks";
import { AppContext } from "../app/services";
import type { BlockDefinition } from "../schema/definitions";
import { normalizeAnchor, supportsClassName } from "../schema/supports";
import { PADDING_ATTRIBUTES, SPACING_SIDES } from "../schema/spacing";
import { Icon } from "../ui/icon";
import { ColorControl, SelectControl, TextControl } from "./controls";
import type { SelectOption, ThemePalette } from "./controls/types";
import { enumOptions } from "./labels";
import { TypographyPanel } from "./typography/TypographyPanel";
import { BorderPanel } from "./BorderPanel";
import { DimensionsPanel } from "./spacing/DimensionsPanel";
import { useGridContext } from "./spacing/grid-context";
import { GroupLayoutVariations, LayoutPanel } from "./layout/LayoutPanel";
import { BlockStylePicker } from "./BlockStylePicker";
import { registeredStyleSelection } from "../canvas/styles";
import { DropdownMenu } from "../app/components/DropdownMenu";
import type { EditorStore } from "../ui/store";
import {
  AdditionalBlockCss,
  BlockLinkAttribute,
  BlockStyleReview,
  GroupHTMLElementControl,
} from "./BlockAdvanced";
import { bindingsOf } from "../bindings/service";
import { AllowedBlocksControl } from "./AllowedBlocksDialog";
import { editableElementTargets } from "../schema/elements";
import { ElementsPanel } from "./ElementsPanel";
import { NavigationColorPanel } from "./NavigationColorPanel";
import { GroupPositionPanel } from "./GroupPositionPanel";
import { PatternOverrideAuthoring, patternOverrideAuthoringMode } from "../patterns/PatternOverrideAuthoring";
import { responsiveStyleNode, type ResponsiveStyleScope } from "./ResponsiveStylePanels";
import { projectViewportStyles } from "../schema/viewport-styles";
import { effectiveLayout } from "../schema/layout";
import { layoutRecord } from "./layout/group-layout";

export interface SupportsPanelsProps {
  readonly store?: EditorStore | undefined;
  readonly section?: "styles" | "advanced" | "zoom" | undefined;
  readonly sidebar?: boolean | undefined;
  readonly responsive?: ResponsiveStyleScope | undefined;
  readonly definition: BlockDefinition;
  readonly node: Node;
  readonly palette: ThemePalette;
  readonly prefix: string;
  readonly onChange: (name: string, value: unknown) => void;
  readonly onChangeMany: (
    patch: Readonly<Record<string, unknown>>,
    separateHistory?: boolean,
  ) => void;
  readonly announce: (text: string) => void;
  readonly afterTypography?: preact.ComponentChildren;
  readonly beforeAdvanced?: preact.ComponentChildren;
  /** 专用区块在通用高级面板中的设置。 */
  readonly advancedContent?: preact.ComponentChildren;
}

function text(node: Node, name: string): string {
  const value = node.attrs[name];
  return typeof value === "string" ? value : "";
}

const STYLE_CARD_BLOCKS = new Set([
  "core/group", "core/columns", "core/column", "core/heading", "core/paragraph", "core/list", "core/post-terms",
]);

/** 折叠组（np-box--flat）。 */
export function Box(props: {
  readonly title: string;
  readonly open?: boolean | undefined;
  readonly sidebar?: boolean | undefined;
  readonly children: preact.ComponentChildren;
}) {
  return (
    <details class="np-box np-box--flat npe-insp__box" open={props.open !== false}>
      <summary>
        {props.title}
        <span class="np-spacer" />
        <span class="np-box__chev">
          {props.sidebar ? <WpIcon name="chevron-down" size={24} /> : <Icon name="chevron-down" />}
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
  if (supported && supported.length > 0)
    return enumOptions("align", [...new Set(["none", ...supported])]);
  return null;
}

function spacingOptions(palette: ThemePalette): SelectOption[] {
  return [
    { value: "", label: __("ColorControl.None") },
    ...palette.spacing.map((p) => ({
      value: p.slug,
      label: sprintf(__("Supports.Label"), p.name, p.value),
    })),
  ];
}

/** 样式变体：卡片单选。 */
export function StylePicker(props: {
  readonly definition: BlockDefinition;
  readonly value: string;
  readonly prefix: string;
  readonly onChange: (value: string) => void;
  readonly disabled?: boolean | undefined;
}) {
  const styles = props.definition.styles ?? [];
  if (styles.length === 0) return null;
  const explicitDefault = styles.some((style) => style.name === "default");
  const buttonDefault =
    props.definition.name === "core/button" && styles.some((style) => style.name === "fill");
  const options =
    explicitDefault || buttonDefault
      ? styles
      : [{ name: "", label: __("Common.Default") }, ...styles];
  const selected = props.value || (explicitDefault ? "default" : buttonDefault ? "fill" : "");
  const group = `${props.prefix}-style`;
  return (
    <div class="npe-styles" role="radiogroup" aria-label={__("Announce.Style")}>
      {options.map((style) => (
        <label class={`npe-style ${selected === style.name ? "is-current" : ""}`} key={style.name}>
          <input
            type="radio"
            name={group}
            value={style.name}
            checked={selected === style.name}
            disabled={props.disabled}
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
  store,
  definition,
  node: sourceNode,
  palette,
  prefix,
  onChange,
  onChangeMany,
  announce,
  sidebar = false,
  afterTypography,
  beforeAdvanced,
  advancedContent,
  section,
  responsive,
}: SupportsPanelsProps) {
  const grid = useGridContext(store, sourceNode, responsive?.viewport);
  const app = useContext(AppContext);
  const target = store && blockTarget(store.canvas.view.state);
  const overrideMode = section !== "styles" && app && app.store === store && target?.node === sourceNode
    ? patternOverrideAuthoringMode(app, target, definition.name)
    : null;
  const parent = target?.node === sourceNode ? target.parent : undefined;
  const parentDefinition = parent && store && definitionOf(store.canvas.codec, parent.type);
  const parentLayout = parent && parentDefinition && responsive?.viewport
    ? { ...effectiveLayout(parentDefinition, parent.attrs), ...layoutRecord(projectViewportStyles(parent.attrs, responsive.viewport).layout) }
    : parent?.attrs.layout;
  const node = responsive ? responsiveStyleNode(sourceNode, definition, responsive) : sourceNode;
  const readOnly = store?.canvas.view.editable === false || (!!responsive && !!bindingsOf(node).viewportStyles);
  const dimensionsStore = responsive ? undefined : store;
  const paginationLeaf = ["core/query-pagination-previous", "core/query-pagination-numbers", "core/query-pagination-next"]
    .includes(definition.name);
  const flex =
    parentLayout?.type === "flex" && (!paginationLeaf || responsive || sourceNode.attrs.flexItem)
      ? { vertical: parentLayout.orientation === "vertical" }
      : undefined;
  const zoomGroup = section === "zoom" && sidebar && definition.name === "core/group";
  const appearance = section !== "advanced" && !zoomGroup;
  const supports = definition.supports;
  const navigationColors = definition.name === "core/navigation";
  const aligns = sidebar ? null : alignOptions(definition);
  const hasStyles = !responsive && (definition.styles?.length ?? 0) > 0;
  const hasColor = supports?.backgroundColor === true || supports?.textColor === true;
  const marginTop = supports?.margin?.includes("top") === true;
  const marginBottom = supports?.margin?.includes("bottom") === true;
  const hasSpacing =
    supports?.padding === true || SPACING_SIDES.some((side) => supports?.margin?.includes(side));
  const featuredImage = definition.name === "core/post-featured-image" && !!dimensionsStore;
  const hasDimensions =
    (definition.name === "core/image" && !responsive) ||
    featuredImage ||
    supports?.aspectRatio === true ||
    supports?.minHeight === true ||
    supports?.minWidth === true ||
    supports?.blockGap === true ||
    (definition.name === "core/buttons" && !!definition.attributes.buttonGap) ||
    (definition.name === "core/button" && !!definition.attributes.buttonWidth);
  const hasBlockCss = definition.name.startsWith("core/") && !!definition.attributes.customCss;
  const hasAdvanced = !!advancedContent || !!overrideMode || hasBlockCss ||
    supports?.anchor === true ||
    supportsClassName(definition) ||
    (["core/group", "core/post-content"].includes(definition.name) && !!definition.attributes.tagName?.values?.length);
  const semanticTagControl = ["core/group", "core/post-content"].includes(definition.name) && (
    <GroupHTMLElementControl store={store} definition={definition} node={node} prefix={prefix} onChange={onChange} />
  );
  const currentAlign =
    text(node, "align") || (definition.attributes.align?.default as string) || "none";
  const groupInspector = appearance && sidebar && !responsive && definition.name === "core/group";
  const styleCards = appearance && sidebar && hasStyles && STYLE_CARD_BLOCKS.has(definition.name);
  const stylesLabel = styleCards ? __("BlockStyles.Styles") : __("Announce.Style");
  const dedicatedStyles =
    appearance &&
    sidebar &&
    hasStyles &&
    (styleCards || ["core/separator", "core/quote", "core/button"].includes(definition.name));
  const { value: selectedStyle, customClasses, hasStyleClass } = registeredStyleSelection(definition, node, styleCards);
  const quote = definition.name === "core/quote";
  const managedStyle =
    styleCards || quote || definition.name === "core/button" || definition.name === "core/site-logo";
  const variationBlocked =
    (styleCards && readOnly) || (managedStyle &&
    (!!bindingsOf(node).style || (hasStyleClass && !!bindingsOf(node).className)));
  const canResetStyle = !variationBlocked && !!selectedStyle;
  const setRegisteredStyle = (style: string) => {
    if (variationBlocked || (styleCards && style === selectedStyle)) return;
    const patch: Record<string, unknown> = { style: style || null };
    if (hasStyleClass)
      patch.className = customClasses;
    onChangeMany(patch, true);
  };
  return (
    <>
      {groupInspector && supports?.layout && (
        <GroupLayoutVariations disabled={readOnly} definition={definition} node={node} onChange={onChangeMany} />
      )}
      {dedicatedStyles && (
        <section class="npe-typography" aria-label={stylesLabel}>
          <div class="npe-typography__heading">
            <h2>{stylesLabel}</h2>
            <DropdownMenu
              icon="more-vertical"
              label={styleCards ? __("BlockStyles.Options") : __("Separator.StyleOptions")}
              toggleProps={{ size: "small" }}
              groups={[
                {
                  label: stylesLabel,
                  items: [
                    {
                      id: "variation",
                      label: __("Separator.Variation"),
                      checked: selectedStyle ? undefined : true,
                      disabled: !canResetStyle,
                      ariaLabel: selectedStyle
                        ? sprintf(__("DimensionsPanel.Reset"), __("Separator.Variation"))
                        : __("Separator.Variation"),
                      shortcut: selectedStyle ? __("ColorRow.Reset") : undefined,
                      onSelect: () => setRegisteredStyle(""),
                    },
                  ],
                },
                {
                  items: [
                    {
                      id: "reset",
                      label: __("BindingsPanel.ResetAll"),
                      disabled: !canResetStyle,
                      onSelect: () => setRegisteredStyle(""),
                    },
                  ],
                },
              ]}
            />
          </div>
          {styleCards ? <BlockStylePicker
            key={String(node.attrs.id)} definition={definition} node={node} store={store} className={customClasses}
            value={selectedStyle} onChange={setRegisteredStyle} disabled={variationBlocked}
          /> : <StylePicker
            definition={definition}
            value={selectedStyle}
            prefix={prefix}
            onChange={setRegisteredStyle}
            disabled={variationBlocked}
          />}
        </section>
      )}
      {(appearance || zoomGroup) && !dedicatedStyles && (hasStyles || aligns) && (
        <Box title={__("Announce.Style")} sidebar={sidebar}>
          {hasStyles && (
            <StylePicker
              definition={definition}
              value={managedStyle ? selectedStyle : text(node, "style")}
              prefix={prefix}
              disabled={variationBlocked}
              onChange={
                managedStyle ? setRegisteredStyle : (value) => onChange("style", value || null)
              }
            />
          )}
          {aligns && (
            <SelectControl
              id={`${prefix}-align`}
              label={__("Announce.Alignment")}
              value={currentAlign}
              options={aligns}
              segmented={aligns.length <= 6}
              onChange={(value) => onChange("align", value)}
            />
          )}
        </Box>
      )}
      {appearance && sidebar && (
        <TypographyPanel
          store={store}
          announce={announce}
          definition={navigationColors
            ? { ...definition, supports: { ...supports, textColor: false, backgroundColor: false } }
            : definition}
          node={node}
          palette={palette}
          prefix={prefix}
          onChange={onChangeMany}
          responsive={!!responsive}
          readResponsiveAttrs={responsive
            ? (attrs) => projectViewportStyles(attrs, responsive.viewport, responsive.state)
            : undefined}
        />
      )}
      {appearance && sidebar && navigationColors && (
        <NavigationColorPanel
          key={String(node.attrs.id)}
          node={node}
          store={store}
          palette={palette}
          prefix={prefix}
          disabled={readOnly}
          onChange={onChangeMany}
        />
      )}
      {appearance && afterTypography}
      {appearance && hasColor && !sidebar && (
        <Box title={__("ColorRow.Color")} sidebar={sidebar}>
          {supports?.backgroundColor && (
            <ColorControl
              id={`${prefix}-bg`}
              label={__("Supports.Background")}
              value={text(node, "backgroundColor") || null}
              palette={palette.colors}
              onChange={(value) =>
                onChangeMany({ backgroundColor: value, customBackgroundColor: null })
              }
            />
          )}
          {supports?.textColor && (
            <ColorControl
              id={`${prefix}-color`}
              label={__("Catalog.Text")}
              value={text(node, "textColor") || null}
              palette={palette.colors}
              onChange={(value) => onChangeMany({ textColor: value, customTextColor: null })}
            />
          )}
        </Box>
      )}
      {appearance && sidebar && supports?.layout && !responsive?.state && (
        <LayoutPanel
          disabled={readOnly}
          responsive={!!responsive}
          showVariations={!groupInspector}
          announce={announce}
          definition={definition}
          node={node}
          prefix={prefix}
          onChange={onChangeMany}
        />
      )}
      {section !== "styles" &&
        section !== "advanced" &&
        definition.name === "core/spacer" &&
        !flex && (
          <SpacerSettings
            store={store}
            definition={definition}
            node={node}
            palette={palette}
            prefix={prefix}
            onChange={onChange}
            onChangeMany={onChangeMany}
            announce={announce}
          />
        )}
      {appearance &&
        (hasSpacing || hasDimensions || grid || flex) &&
        (sidebar || definition.name === "core/image" || featuredImage) && (
          <DimensionsPanel
            store={dimensionsStore}
            responsive={!!responsive}
            grid={responsive?.state ? undefined : grid}
            flex={responsive?.state ? undefined : flex}
            disabled={readOnly}
            announce={announce}
            definition={definition}
            node={node}
            palette={palette}
            prefix={prefix}
            onChange={(patch, separate) => {
              if (definition.name !== "core/image" || !store || responsive) return onChangeMany(patch, separate);
              const { view } = store.canvas;
              if (view.isDestroyed || blockTarget(view.state)?.node.attrs.id !== node.attrs.id)
                return;
              const dimensions = Object.fromEntries(
                Object.entries(patch).filter(([name]) =>
                  IMAGE_DIMENSION_NAMES.some((key) => key === name),
                ),
              );
              if (!Object.keys(dimensions).length) return onChangeMany(patch, separate);
              const nonImage = Object.fromEntries(
                Object.entries(patch).filter(
                  ([name]) => !IMAGE_DIMENSION_NAMES.some((key) => key === name),
                ),
              );
              let validated: Record<string, unknown> = {};
              if (Object.keys(nonImage).length) {
                if (
                  !setBlockAttrs(nonImage)(
                    view.state,
                    (transaction) => {
                      const target = findById(transaction.doc, String(node.attrs.id));
                      if (target)
                        validated = Object.fromEntries(
                          Object.keys(nonImage).map((name) => [name, target.node.attrs[name]]),
                        );
                    },
                    view,
                  )
                )
                  return;
                if (
                  Object.entries(nonImage).some(
                    ([name, value]) => JSON.stringify(validated[name]) !== JSON.stringify(value),
                  )
                )
                  return;
              }
              let transaction: Transaction = separate ? closeHistory(view.state.tr) : view.state.tr;
              if (
                !setImageDimensions(node, dimensions, separate)(
                  view.state,
                  (tr) => {
                    transaction = tr;
                  },
                  view,
                )
              )
                return;
              const target = findById(transaction.doc, String(node.attrs.id));
              if (!target) return;
              if (
                Object.entries(validated).some(
                  ([name, value]) =>
                    JSON.stringify(target.node.attrs[name]) !== JSON.stringify(value),
                )
              )
                transaction = setBlockMarkup(transaction, target.pos, {
                  ...target.node.attrs,
                  ...validated,
                });
              if (!transaction.doc.eq(view.state.doc)) {
                view.dispatch(transaction);
                if (separate) view.dispatch(closeHistory(view.state.tr));
              }
            }}
          />
        )}
      {appearance && sidebar && (
        <BorderPanel
          key={`${prefix}-${definition.name}-${node.attrs.id}`}
          definition={definition}
          node={node}
          palette={palette}
          prefix={prefix}
          disabled={readOnly}
          onChange={onChangeMany}
        />
      )}
      {appearance &&
        sidebar &&
        !responsive?.state &&
        editableElementTargets(definition).length > 0 && (
          <ElementsPanel
            store={store}
            targets={editableElementTargets(definition)}
            defaultControls={supports?.defaultControls?.elements}
            disabled={store ? !store.canvas.view.editable : false}
            key={String(node.attrs.id)}
            node={node}
            palette={palette}
            prefix={prefix}
            onChange={onChangeMany}
            announce={announce}
          />
        )}
      {appearance && hasSpacing && !sidebar && (
        <Box title={__("Supports.Spacing")} sidebar={sidebar}>
          {supports?.padding && (
            <SelectControl
              id={`${prefix}-padding`}
              label={__("Announce.Padding")}
              value={text(node, "padding")}
              options={spacingOptions(palette)}
              segmented={false}
              onChange={(value) =>
                onChangeMany(
                  Object.fromEntries(
                    PADDING_ATTRIBUTES.map((name) => [
                      name,
                      name === "padding" ? value || null : null,
                    ]),
                  ),
                )
              }
            />
          )}
          {marginTop && (
            <SelectControl
              id={`${prefix}-margin-top`}
              label={__("Announce.TopMargin")}
              value={text(node, "marginTop")}
              options={spacingOptions(palette)}
              segmented={false}
              onChange={(value) =>
                onChangeMany({ marginTop: value || null, customMarginTop: null })
              }
            />
          )}
          {marginBottom && (
            <SelectControl
              id={`${prefix}-margin-bottom`}
              label={__("Announce.BottomMargin")}
              value={text(node, "marginBottom")}
              options={spacingOptions(palette)}
              segmented={false}
              onChange={(value) =>
                onChangeMany({ marginBottom: value || null, customMarginBottom: null })
              }
            />
          )}
        </Box>
      )}
      {sidebar && section !== "styles" && definition.name === "core/group" && (
        <GroupPositionPanel
          key={String(node.attrs.id)}
          store={store}
          definition={definition}
          node={node}
          palette={palette}
          prefix={prefix}
          onChange={onChangeMany}
        />
      )}
      {section !== "styles" && !zoomGroup && beforeAdvanced}
      {section !== "styles" && hasAdvanced && (
        <Box title={__("QueryPanel.Advanced")} open={false} sidebar={sidebar}>
          {advancedContent}
          {definition.name === "core/cover" && (
            <SelectControl
              id={`${prefix}-cover-tag`}
              label={__("Cover.HTMLElement")}
              value={text(node, "tagName") || "div"}
              disabled={store?.canvas.view.editable === false || !!bindingsOf(node).tagName}
              options={["div", "header", "main", "section", "article", "aside", "footer"].map(
                (value) => ({ value, label: value }),
              )}
              onChange={(value) => onChange("tagName", value)}
            />
          )}
          {definition.name === "core/post-content" && semanticTagControl}
          {supports?.anchor && (
            <TextControl
              id={`${prefix}-anchor`}
              label={__("QueryPanel.HTMLAnchor")}
              value={text(node, "anchor")}
              help={__("Supports.EnterAWordOrTwoWithoutSpacesToCreateA")}
              onChange={(value) => onChange("anchor", normalizeAnchor(value))}
            />
          )}
          {supportsClassName(definition) && (
            <TextControl
              id={`${prefix}-class`}
              label={__("QueryPanel.AdditionalCSSClassEs")}
              help={__("QueryPanel.SeparateMultipleClassesWithSpaces")}
              value={text(node, "className")}
              onChange={(value) => onChange("className", value || null)}
            />
          )}
          {definition.name === "core/group" && semanticTagControl}
          {hasBlockCss && (
            <AdditionalBlockCss store={store} node={node} prefix={prefix} onChange={onChange} />
          )}
          {definition.name === "core/button" && (
            <SelectControl
              id={`${prefix}-tagName`}
              label={__("Cover.HTMLElement")}
              help={
                node.attrs.tagName === "button"
                  ? __("Button.ElementHelpButton")
                  : __("Button.ElementHelpA")
              }
              value={text(node, "tagName") || "a"}
              segmented={false}
              disabled={store?.canvas.view.editable === false || !!bindingsOf(node).tagName}
              options={[
                { value: "a", label: __("Button.DefaultA") },
                { value: "button", label: "<button>" },
              ]}
              onChange={(value) => {
                if (store?.canvas.view.editable !== false && !bindingsOf(node).tagName)
                  onChange("tagName", value);
              }}
            />
          )}
          {["core/image", "core/button"].includes(definition.name) && (
            <BlockLinkAttribute
              store={store}
              definition={definition}
              node={node}
              prefix={prefix}
              onChange={onChange}
            />
          )}
          {definition.name === "core/separator" && (
            <SelectControl
              id={`${prefix}-tag`}
              disabled={!!bindingsOf(node).tagName}
              label={__("Separator.Element")}
              help={__("Separator.ElementHelp")}
              segmented={false}
              value={text(node, "tagName") || "hr"}
              options={[
                { value: "hr", label: __("Separator.DefaultHR") },
                { value: "div", label: "<div>" },
              ]}
              onChange={(value) => onChange("tagName", value)}
            />
          )}
          {overrideMode && app && target && (
            <PatternOverrideAuthoring
              key={String(node.attrs.id)}
              app={app}
              target={target}
              type={definition.name}
              mode={overrideMode}
              announce={announce}
            />
          )}
          {[
            "core/separator",
            "core/paragraph",
            "core/heading",
            "core/code",
            "core/list",
            "core/quote",
            "core/buttons",
            "core/button",
          ].includes(definition.name) &&
            store && <BlockStyleReview key={String(node.attrs.id)} store={store} node={node} />}
          {["core/quote", "core/details", "core/accordion-panel"].includes(definition.name) && definition.attributes.allowedBlocks && store && (
            <AllowedBlocksControl key={String(node.attrs.id)} store={store} node={node} />
          )}
        </Box>
      )}
    </>
  );
}

/** 文字与区块的额外 CSS 和全局样式确认；应用只交给暂存服务。 */
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { Modal } from "../app/components/Modal";
import { Button } from "../app/components/Button";
import {
  hasGlobalStyleChanges,
  blockGlobals,
  type GlobalStyleReviewRow,
} from "../app/block-global";
import { definitionOf } from "../canvas/blocks";
import { bindingsOf } from "../bindings/service";
import { isSupportedBlockCss } from "../schema/block-css";
import type { EditorStore } from "../ui/store";
import type { BlockDefinition } from "../schema/definitions";
import { describedBy, FieldFrame } from "./controls";
import "./BlockAdvanced.css";

/** 图片标题和按钮关系放在高级组，只编辑作者回退值，绑定和只读状态均禁止写入。 */
export function BlockLinkAttribute({
  store,
  definition,
  node,
  prefix,
  onChange,
}: {
  readonly store: EditorStore | undefined;
  readonly definition: BlockDefinition;
  readonly node: Node;
  readonly prefix: string;
  readonly onChange: (name: string, value: unknown) => void;
}) {
  const image = definition.name === "core/image";
  const name = image ? "title" : "rel";
  if (!definition.attributes[name] || (!image && node.attrs.tagName === "button")) return null;
  const id = `${prefix}-${name}`;
  const label = image ? __("MenuEditor.TitleAttribute") : __("ImageLink.Relation");
  const help = image ? __("Image.TitleAttributeHelp") : __("ImageLink.RelationHelp");
  const parts = help.split(/<a>(.*?)<\/a>/);
  const value = typeof node.attrs[name] === "string" ? node.attrs[name] : "";
  const disabled = !!bindingsOf(node)[name] || store?.canvas.view.editable === false;
  return (
    <FieldFrame id={id} label={label}>
      <input
        id={id}
        class="np-input np-input--sm"
        type="text"
        value={value}
        disabled={disabled}
        aria-describedby={`${id}-help`}
        onInput={(event) => {
          if (!disabled) onChange(name, event.currentTarget.value);
        }}
      />
      <span class="np-help" id={`${id}-help`}>
        {parts[0]}
        {parts[1] !== undefined && (
          <a
            href={
              image
                ? "https://www.w3.org/TR/html52/dom.html#the-title-attribute"
                : "https://developer.mozilla.org/docs/Web/HTML/Attributes/rel"
            }
            target="_blank"
            rel="noopener noreferrer"
          >
            {parts[1]}
            <WpIcon name="external" size={12} />
          </a>
        )}
        {parts[2]}
      </span>
    </FieldFrame>
  );
}

/** 分组的语义标签沿用 schema 白名单，并提示文档中重复的主要内容区域。 */
export function GroupHTMLElementControl({
  store,
  definition,
  node,
  prefix,
  onChange,
}: {
  readonly store: EditorStore | undefined;
  readonly definition: BlockDefinition;
  readonly node: Node;
  readonly prefix: string;
  readonly onChange: (name: string, value: unknown) => void;
}) {
  const values = definition.attributes.tagName?.values ?? [];
  if (!values.length) return null;
  const tag = typeof node.attrs.tagName === "string" ? node.attrs.tagName : "div";
  const messages: Record<string, string> = {
    div: __("Group.ElementHelpDiv"),
    header: __("Group.ElementHelpHeader"),
    main: __("Group.ElementHelpMain"),
    section: __("Group.ElementHelpSection"),
    article: __("Group.ElementHelpArticle"),
    aside: __("Group.ElementHelpAside"),
    footer: __("Group.ElementHelpFooter"),
  };
  let otherMain = false;
  store?.canvas.view.state.doc.descendants((candidate) => {
    if (candidate.attrs.id !== node.attrs.id && candidate.attrs.tagName === "main")
      otherMain = true;
  });
  const disabled = !!bindingsOf(node).tagName || (store ? !store.canvas.view.editable : false);
  const id = `${prefix}-tag`;
  const help = messages[tag];
  const warning = tag === "main" && otherMain;
  return (
    <>
      <FieldFrame id={id} label={__("QueryPanel.HTMLElement")} help={help}>
        <select
          id={id}
          class="np-select np-select--sm"
          value={tag}
          disabled={disabled}
          aria-describedby={
            [describedBy(id, help), warning ? `${id}-warning` : undefined]
              .filter(Boolean)
              .join(" ") || undefined
          }
          onChange={(event) => {
            const value = event.currentTarget.value;
            if (
              !disabled &&
              values.includes(value) &&
              !(value === "main" && otherMain && tag !== "main")
            )
              onChange("tagName", value);
          }}
        >
          {values.map((value) => {
            const unavailable = value === "main" && otherMain && tag !== "main";
            const label = value === "div" ? __("Group.DefaultDiv") : `<${value}>`;
            return (
              <option key={value} value={value} disabled={unavailable}>
                {unavailable ? sprintf(__("Group.ElementAlreadyInUse"), label) : label}
              </option>
            );
          })}
        </select>
      </FieldFrame>
      {warning && (
        <p id={`${id}-warning`} class="np-help" role="alert">
          {__("Group.MultipleMainWarning")}
        </p>
      )}
      {tag === "nav" && definition.attributes.ariaLabel && (
        <FieldFrame
          id={`${prefix}-aria-label`}
          label={definition.attributes.ariaLabel.title ?? __("MenuItemRows.NavigationLabel")}
        >
          <input
            id={`${prefix}-aria-label`}
            class="np-input np-input--sm"
            value={node.attrs.ariaLabel ?? ""}
            maxLength={definition.attributes.ariaLabel.maxLength ?? undefined}
            disabled={!!bindingsOf(node).ariaLabel || (store ? !store.canvas.view.editable : false)}
            onInput={(event) => onChange("ariaLabel", event.currentTarget.value || null)}
          />
        </FieldFrame>
      )}
    </>
  );
}

/** 无权限时不呈现可编辑 CSS，但说明已有内容的保存行为。 */
export function AdditionalBlockCss({
  store,
  node,
  prefix,
  onChange,
}: {
  readonly store: EditorStore | undefined;
  readonly node: Node;
  readonly prefix: string;
  readonly onChange: (name: string, value: unknown) => void;
}) {
  const value = typeof node.attrs.customCss === "string" ? node.attrs.customCss : "";
  if (!store?.context?.user.capabilities.includes("html:unfiltered"))
    return value ? <p class="np-help">{__("Separator.CssRemovedOnSave")}</p> : null;
  const id = `${prefix}-custom-css`;
  const separator = node.type.name === "core_separator";
  const name = store ? (definitionOf(store.canvas.codec, node.type)?.title ?? "") : "";
  const help = separator ? __("Separator.CssHelp") : sprintf(__("TextGlobal.CssHelp"), name);
  const error =
    value.trim() && !isSupportedBlockCss(value)
      ? value.length > 8192
        ? __("Separator.CssTooLong")
        : __("Separator.CssInvalid")
      : null;
  return (
    <FieldFrame id={id} label={__("Separator.AdditionalCss")} help={help} error={error}>
      <textarea
        id={id}
        class="np-input npe-separator-css"
        rows={4}
        value={value}
        disabled={!!bindingsOf(node).customCss}
        spellcheck={false}
        aria-describedby={describedBy(id, help, error)}
        aria-invalid={error ? true : undefined}
        onInput={(event) => onChange("customCss", event.currentTarget.value || null)}
      />
    </FieldFrame>
  );
}

/** 带半选状态的全选框，表头和表尾共用选择集。 */
function SelectAll({
  count,
  total,
  onChange,
  label,
}: {
  readonly count: number;
  readonly total: number;
  readonly onChange: () => void;
  readonly label: string;
}) {
  const input = useRef<HTMLInputElement>(null);
  useLayoutEffect(() => {
    if (input.current) input.current.indeterminate = count > 0 && count < total;
  }, [count, total]);
  return (
    <input
      ref={input}
      type="checkbox"
      aria-label={label}
      checked={total > 0 && count === total}
      disabled={!total}
      onChange={onChange}
    />
  );
}

/** 全局样式读取可重试，关闭弹层使未完成的读取失效。 */
export function BlockStyleReview({
  store,
  node,
}: {
  readonly store: EditorStore;
  readonly node: Node;
}) {
  const [open, setOpen] = useState(false);
  const [loading, setLoading] = useState(false);
  const [rows, setRows] = useState<readonly GlobalStyleReviewRow[]>([]);
  const [selected, setSelected] = useState<ReadonlySet<string>>(new Set());
  const [error, setError] = useState<string | null>(null);
  const [active, setActive] = useState(0);
  const tableBody = useRef<HTMLTableSectionElement>(null);
  const request = useRef(0);
  useLayoutEffect(
    () => () => {
      request.current++;
    },
    [],
  );
  const close = () => {
    request.current++;
    setOpen(false);
  };
  const review = async () => {
    const token = ++request.current;
    setOpen(true);
    setLoading(true);
    setError(null);
    try {
      const result = await blockGlobals(store).review(node);
      if (token !== request.current) return;
      setRows(result);
      setActive(0);
      setSelected(new Set(result.map((row) => row.id)));
    } catch {
      if (token === request.current) setError(__("Separator.GlobalLoadError"));
    } finally {
      if (token === request.current) setLoading(false);
    }
  };
  if (!store.context?.user.capabilities.includes("site:themes")) return null;
  const toggle = (id: string) => {
    const next = new Set(selected);
    if (next.has(id)) next.delete(id);
    else next.add(id);
    setSelected(next);
  };
  // 表格保留真实表头，活动行使用单一 Tab 停靠点，方向键只移动焦点。
  const focusRow = (index: number) => {
    const next = Math.max(0, Math.min(rows.length - 1, index));
    setActive(next);
    tableBody.current?.rows[next]?.focus();
  };
  const all = () =>
    setSelected(selected.size === rows.length ? new Set() : new Set(rows.map((row) => row.id)));
  const apply = () => {
    try {
      if (
        blockGlobals(store).apply(
          String(node.attrs.id),
          rows.filter((row) => selected.has(row.id)),
        )
      )
        close();
      else setError(__("Separator.GlobalApplyError"));
    } catch {
      setError(__("Separator.GlobalApplyError"));
    }
  };
  const separator = node.type.name === "core_separator";
  const name = definitionOf(store.canvas.codec, node.type)?.title ?? "";
  const labels = {
    border: __("Border.Title"),
    borderTop: __("Border.TopBorder"),
    borderRight: __("Border.RightBorder"),
    borderBottom: __("Border.BottomBorder"),
    borderLeft: __("Border.LeftBorder"),
    borderRadius: __("Border.Radius"),
    background: __("Separator.BackgroundColor"),
    gradient: __("Separator.Gradient"),
    linkColor: __("ElementsGlobal.LinkColor"),
    headingColor: __("ElementsGlobal.Text"),
    backgroundImage: __("Background.Image"),
    backgroundSize: __("Background.Size"),
    color: __("TextGlobal.TextColor"),
    fontSize: __("TypographyPanel.FontSize"),
    fontFamily: __("TypographyPanel.Font"),
    fontStyle: __("TextGlobal.FontStyle"),
    fontWeight: __("TextGlobal.FontWeight"),
    padding: __("Announce.Padding"),
    textAlign: __("TextGlobal.TextAlign"),
    textDecoration: __("TextGlobal.TextDecoration"),
    textTransform: __("TypographyPanel.LetterCase"),
    letterSpacing: __("TypographyPanel.LetterSpacing"),
    lineHeight: __("TypographyPanel.LineHeight"),
    blockGap: __("DimensionsPanel.BlockSpacing"),
    width: __("Button.WidthReview"),
    minHeight: __("DimensionsPanel.MinimumHeight"),
    margin: __("Separator.Margin"),
  };
  return (
    <div class="npe-block-global">
      <span class="np-label">{__("Announce.Style")}</span>
      <Button
        variant="secondary"
        disabled={!hasGlobalStyleChanges(node)}
        onClick={() => void review()}
      >
        {__("Separator.ApplyGlobally")}
      </Button>
      <p class="np-help">
        {separator ? __("Separator.GlobalHelp") : sprintf(__("TextGlobal.GlobalHelp"), name)}
      </p>
      {open && (
        <Modal
          title={
            separator ? __("Separator.GlobalTitle") : sprintf(__("TextGlobal.GlobalTitle"), name)
          }
          class="npe-block-global-dialog"
          onClose={close}
          size="large"
        >
          <p class="npe-separator-review-description">
            {separator
              ? __("Separator.GlobalDescription")
              : sprintf(__("TextGlobal.GlobalDescription"), name)}
          </p>
          {loading ? (
            <p role="status">{__("Separator.GlobalLoading")}</p>
          ) : (
            <>
              {error && (
                <div role="alert">
                  <p>{error}</p>
                  <Button variant="secondary" onClick={() => void review()}>
                    {__("Separator.Retry")}
                  </Button>
                </div>
              )}
              {!error && (
                <>
                  <div class="npe-separator-review-scroll">
                    <table class={`npe-separator-review${separator ? "" : " is-text-review"}`}>
                      {separator && (
                        <colgroup>
                          <col class="npe-separator-review-check" />
                          <col class="npe-separator-review-name" />
                          <col class="npe-separator-review-current" />
                          <col />
                        </colgroup>
                      )}
                      <thead>
                        <tr>
                          <th>
                            <SelectAll
                              count={selected.size}
                              total={rows.length}
                              onChange={all}
                              label={__("Separator.SelectAll")}
                            />
                          </th>
                          <th scope="col">{__("Announce.Style")}</th>
                          <th scope="col">{__("Separator.Current")}</th>
                          <th scope="col">{__("Separator.New")}</th>
                        </tr>
                      </thead>
                      <tbody ref={tableBody}>
                        {rows.map((row, index) => (
                          <tr
                            key={row.id}
                            class={selected.has(row.id) ? "is-selected" : ""}
                            aria-selected={selected.has(row.id)}
                            tabIndex={index === active ? 0 : -1}
                            onFocus={() => setActive(index)}
                            onClick={() => {
                              focusRow(index);
                              toggle(row.id);
                            }}
                            onKeyDown={(event) => {
                              if (event.key === "ArrowDown" || event.key === "ArrowUp") {
                                event.preventDefault();
                                focusRow(index + (event.key === "ArrowDown" ? 1 : -1));
                              } else if (
                                event.key === " " &&
                                event.target === event.currentTarget
                              ) {
                                event.preventDefault();
                                toggle(row.id);
                              }
                            }}
                          >
                            <td>
                              <input
                                type="checkbox"
                                checked={selected.has(row.id)}
                                aria-label={labels[row.id]}
                                tabIndex={-1}
                                onClick={(event) => event.stopPropagation()}
                                onChange={() => toggle(row.id)}
                              />
                            </td>
                            <th scope="row">
                              <span>{labels[row.id]}</span>
                            </th>
                            <td>
                              <span>{row.current || "—"}</span>
                            </td>
                            <td>
                              <span>{row.next || "—"}</span>
                            </td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                  <div class="npe-separator-review-footer">
                    <label>
                      <SelectAll
                        count={selected.size}
                        total={rows.length}
                        onChange={all}
                        label={__("Separator.SelectAll")}
                      />
                      <span aria-live="polite">
                        {sprintf(__("Separator.SelectedCount"), String(selected.size))}
                      </span>
                    </label>
                    <Button
                      variant="primary"
                      size="compact"
                      disabled={!selected.size}
                      onClick={apply}
                    >
                      {__("Separator.Apply")}
                    </Button>
                  </div>
                </>
              )}
            </>
          )}
        </Modal>
      )}
    </div>
  );
}

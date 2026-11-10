/**
 * 链接浮层（照 WordPress 的 LinkControl）：
 * - 输入网址或搜索站内内容，方向键选择建议、回车应用，保留「在新标签页中打开」开关；
 * - 已有链接：先是预览行（图标 + 地址，右边「编辑」「取消链接」两个按钮），点「编辑」才进输入态。
 * 回车应用、Esc 关掉；地址不合法就在输入下面挂一条错误，不关浮层。
 * 用在行内链接（link 标记）与属性链接（图片的链接、按钮的地址）两处：给了 onApply 就只把值交出去。
 */
import { useCallback, useId, useLayoutEffect, useRef, useState } from "preact/hooks";
import { __, WpIcon } from "@netpress/editor-sdk";
import { linkAt, normalizeHref, removeLink, setLink } from "../canvas/marks";
import { Button } from "../app/components/Button";
import { Popover } from "../app/components/Popover";
import type { EditorStore } from "../ui/store";
import { useContentSearch, type SearchHit } from "../content-search";
import "./link-search.css";
import type { EditorView } from "prosemirror-view";
import type { EditorState } from "prosemirror-state";

const CONTENT_TYPES: Readonly<Record<string, string>> = {
  get post() {
    return __("Linkoptions.Posts");
  },
  get page() {
    return __("Linkoptions.Pages");
  },
};

export interface WpLinkPopoverProps {
  readonly class?: string | undefined;
  readonly store: EditorStore;
  readonly view?: EditorView | undefined;
  readonly state?: EditorState | undefined;
  readonly insertAtCaret?: boolean | undefined;
  readonly inlineOptions?: boolean | undefined;
  readonly openedFromCanvas?: boolean | undefined;
  readonly focusPreview?: boolean | undefined;
  /** 浮层贴着的元素（工具栏上的「链接」按钮）。 */
  readonly anchor: HTMLElement | null;
  readonly onClose: () => void;
  readonly announce?: ((text: string) => void) | undefined;
  /** 属性模式：当前值与写回的办法（不碰行内标记）。 */
  readonly value?: string | undefined;
  readonly newTab?: boolean | undefined;
  readonly newTabDisabled?: boolean | undefined;
  readonly nofollow?: boolean | undefined;
  readonly nofollowDisabled?: boolean | undefined;
  /** 按钮属性链接使用原生「高级」折叠区显示两个选项。 */
  readonly advancedOptions?: boolean | undefined;
  readonly label?: string | undefined;
  readonly onApply?:
    ((href: string, newTab: boolean, nofollow?: boolean) => boolean | void) | undefined;
  /** 插入新实体时保留被选中的站内搜索结果。 */
  readonly onInsert?: ((href: string, newTab: boolean, hit?: SearchHit) => boolean | void) | undefined;
  readonly initialQuery?: string | undefined;
  readonly linkMode?: "page" | "custom" | undefined;
  readonly returnTo?: "page" | "block" | undefined;
  readonly onCreatePage?: ((query: string, newTab: boolean) => void) | undefined;
  readonly onAddBlock?: ((query: string, newTab: boolean) => void) | undefined;
  readonly onRemove?: (() => boolean | void) | undefined;
}

/** 链接浮层。 */
export function WpLinkPopover(props: WpLinkPopoverProps) {
  const view = props.view ?? props.store.canvas.view;
  const attrMode = props.onApply !== undefined || props.onInsert !== undefined;
  const link = attrMode ? null : linkAt(props.state ?? view.state);
  const current = attrMode ? (props.value ?? "") : (link?.href ?? "");
  const hasLink = current !== "";
  const inlineEdit = props.inlineOptions === true && hasLink;
  const expandedEditor = props.advancedOptions || inlineEdit;
  const currentText = link ? (props.state ?? view.state).doc.textBetween(link.from, link.to) : "";
  const currentNofollow = props.nofollow ?? link?.rel?.split(/\s+/).includes("nofollow") ?? false;
  const currentClass = link?.className ?? "";
  const input = useRef<HTMLInputElement>(null);
  const textField = useRef<HTMLInputElement>(null);
  const actions = useRef<HTMLDivElement>(null);
  const [editing, setEditing] = useState(!hasLink);
  const wasEditing = useRef(editing);
  const preview = useRef<HTMLAnchorElement>(null);
  const [href, setHref] = useState(current || props.initialQuery || "");
  const [newTab, setNewTab] = useState(props.newTab ?? link?.newTab ?? false);
  const [nofollow, setNofollow] = useState(currentNofollow);
  const [text, setText] = useState(currentText);
  const [className, setClassName] = useState(currentClass);
  const [editClass, setEditClass] = useState(currentClass !== "");
  const [advanced, setAdvanced] = useState(false);
  const [bad, setBad] = useState(false);
  const query = editing ? href.trim() : "";
  const pageOnly = props.linkMode === "page";
  const initialPages = editing && props.inlineOptions === true && !hasLink && query === "";
  const hits = useContentSearch(props.store.context, query, {
    suggestions: initialPages || (editing && props.linkMode !== undefined),
    type: initialPages || pageOnly || (props.linkMode === "custom" && !query) ? "page" : undefined,
  });
  const [active, setActive] = useState(-1);
  const listId = useId();
  const advancedId = useId();
  const list = useRef<HTMLDivElement>(null);
  const linkFrom = link?.from;
  const linkTo = link?.to;
  const inlineAnchor = useCallback(() => {
    const { from, to } = view.state.selection;
    try {
      const start = view.domAtPos(linkFrom ?? from);
      const end = view.domAtPos(linkTo ?? to);
      const range = view.dom.ownerDocument.createRange();
      range.setStart(start.node, start.offset);
      range.setEnd(end.node, end.offset);
      const rect = range.getBoundingClientRect();
      if (rect.height > 0) return rect;
    } catch { /* 画布重排时沿用工具栏位置。 */ }
    return props.anchor?.getBoundingClientRect() ?? view.dom.getBoundingClientRect();
  }, [linkFrom, linkTo, props.anchor, view]);
  const changed =
    href !== current ||
    newTab !== (props.newTab ?? link?.newTab ?? false) ||
    nofollow !== currentNofollow ||
    text !== currentText || className !== currentClass;

  // 编辑结束后仍保留弹层焦点，Escape 和后续 Tab 才能继续操作链接预览。
  useLayoutEffect(() => {
    if (editing) {
      const action = props.returnTo ? actions.current?.querySelector<HTMLButtonElement>(`[data-link-action="${props.returnTo}"] button`) : null;
      if (action) action.focus();
      else {
        const field = textField.current ?? input.current;
        field?.focus();
        field?.select();
      }
    } else if ((props.advancedOptions && wasEditing.current) || (inlineEdit && props.focusPreview !== false)) {
      preview.current?.focus();
    }
    wasEditing.current = editing;
  }, [editing, inlineEdit, props.advancedOptions, props.focusPreview, props.returnTo]);

  useLayoutEffect(() => {
    list.current
      ?.querySelector<HTMLElement>('[aria-selected="true"]')
      ?.scrollIntoView({ block: "nearest" });
  }, [active, hits]);

  const close = () => {
    props.onClose();
    view.focus();
  };

  const apply = (url = href, hit?: SearchHit) => {
    if (pageOnly && !hit) return;
    const value = normalizeHref(url);
    if (!value) {
      setBad(true);
      input.current?.focus();
      return;
    }
    if (expandedEditor && url === href && !changed) {
      setEditing(false);
      return;
    }
    if (props.onInsert) {
      if (props.onInsert(value, newTab, hit) === false) return;
    } else if (props.onApply) {
      const applied = props.nofollow === undefined
        ? props.onApply(value, newTab)
        : props.onApply(value, newTab, nofollow);
      if (applied === false) return;
    } else if (!view.editable || !setLink(value, newTab, props.insertAtCaret, {
      text: inlineEdit ? text : hit?.title,
      nofollow: inlineEdit ? nofollow : undefined,
      className: inlineEdit ? className.replace(/[,\s]+/g, " ").trim() : undefined,
    })(view.state, view.dispatch))
      return;
    props.announce?.(__("LinkPopover.LinkAdded"));
    if (props.advancedOptions) setEditing(false);
    else close();
  };

  const resetDraft = () => {
    setHref(current);
    setNewTab(props.newTab ?? link?.newTab ?? false);
    setNofollow(currentNofollow);
    setText(currentText);
    setClassName(currentClass);
    setEditClass(currentClass !== "");
    setBad(false);
    setActive(-1);
    setAdvanced(false);
  };

  const cancel = () => {
    if (!hasLink) {
      drop();
      return;
    }
    // 放弃本轮暂存，下次编辑仍从当前链接及选项开始。
    resetDraft();
    setEditing(false);
  };

  const edit = () => {
    if (expandedEditor) {
      // 绑定来源可能未接受上次暂存，以父级最新解析值重开编辑。
      resetDraft();
    }
    setEditing(true);
  };

  const drop = () => {
    if (props.onRemove) {
      if (props.onRemove() === false) return;
    } else if (!props.onInsert && (!view.editable || !removeLink(view.state, view.dispatch))) return;
    props.announce?.(__("WpLinkPopover.LinkRemoved"));
    close();
  };

  return (
    <Popover
      anchor={props.anchor}
      anchorRect={props.inlineOptions ? inlineAnchor : undefined}
      placement={props.advancedOptions || props.inlineOptions ? "bottom" : "bottom-start"}
      offset={props.advancedOptions ? 0 : undefined}
      onClose={close}
      onEscape={props.advancedOptions && hasLink ? () => view.focus() : props.openedFromCanvas ? close : undefined}
      label={props.label ?? __("Common.Link")}
      role="dialog"
      class={`npe-wlink npe-wlink-search ${expandedEditor ? "npe-wlink--advanced" : ""} ${props.inlineOptions ? "npe-wlink--inline" : ""} ${props.class ?? ""}`}
      focusOnMount={false}
      trapFocus={props.inlineOptions}
    >
      <div class="npe-wlink__body">
        {editing ? (
          <>
            {inlineEdit && (
              <label class="npe-wlink__text-field">
                {__("InlineLink.Text")}
                <input ref={textField} value={text} onInput={(event) => setText(event.currentTarget.value)}
                  onKeyDown={(event) => {
                    if (event.key !== "Enter" || event.isComposing) return;
                    event.preventDefault();
                    apply();
                  }} />
              </label>
            )}
            <div class="npe-wlink__field">
              <input
                ref={input}
                class="npe-wlink__input"
                type="text"
                placeholder={__("WpLinkPopover.SearchOrTypeURL")}
                aria-label={__("Linkoptions.URL")}
                aria-invalid={bad ? "true" : undefined}
                role="combobox"
                aria-autocomplete="list"
                aria-expanded={hits.length > 0}
                aria-controls={hits.length > 0 ? listId : undefined}
                aria-activedescendant={hits[active] ? `${listId}-${active}` : undefined}
                autoComplete="off"
                value={href}
                onInput={(event) => {
                  setHref(event.currentTarget.value);
                  setBad(false);
                  setActive(-1);
                }}
                onKeyDown={(event) => {
                  if (event.isComposing) return;
                  if ((event.key === "ArrowDown" || event.key === "ArrowUp") && hits.length > 0) {
                    event.preventDefault();
                    event.stopPropagation();
                    const next = event.key === "ArrowDown" ? active + 1 : active - 1;
                    setActive(next < 0 ? hits.length - 1 : next % hits.length);
                  } else if (event.key === "Enter") {
                    event.preventDefault();
                    event.stopPropagation();
                    apply(hits[active]?.url ?? href, hits[active]);
                  }
                }}
              />
              {!expandedEditor && (
                <Button
                  class="npe-wlink__submit"
                  icon="keyboard-return"
                  label={__("Linktoolbar.Apply")}
                  size="compact"
                  disabled={pageOnly || href.trim() === ""}
                  onClick={() => apply()}
                />
              )}
            </div>
            {bad && (
              <p class="npe-wlink__error" role="alert">
                {__("WpLinkPopover.ThisIsNotAValidURL")}
              </p>
            )}
            {hits.length > 0 && (
              <div
                ref={list}
                id={listId}
                class="npe-wlink-search__list"
                role="listbox"
                aria-label={__("WpLinkPopover.SiteContent")}
              >
                {hits.map((hit, index) => (
                  <button
                    key={hit.url}
                    id={`${listId}-${index}`}
                    class="npe-wlink-search__item"
                    type="button"
                    role="option"
                    aria-selected={active === index}
                    tabIndex={-1}
                    // 建议项不夺走输入焦点，画布中的 ProseMirror 选区保持原样。
                    onMouseDown={(event) => event.preventDefault()}
                    onMouseEnter={() => setActive(index)}
                    onClick={() => apply(hit.url, hit)}
                  >
                    <WpIcon name="page" size={24} />
                    <span class="npe-wlink-search__text">
                      <span class="npe-wlink-search__title">{hit.title}</span>
                      <span class="npe-wlink-search__url">{hit.url}</span>
                    </span>
                    <span class="npe-wlink-search__type">
                      {CONTENT_TYPES[hit.type] ?? hit.type}
                    </span>
                  </button>
                ))}
              </div>
            )}
            {(props.onCreatePage || props.onAddBlock) && (
              <div ref={actions} class="npe-wlink__insert-actions">
                {props.onCreatePage && <span data-link-action="page">
                  <Button icon="plus" size="compact"
                    onClick={() => props.onCreatePage?.(href, newTab)} aria-haspopup="dialog">
                    {__("Navigation.CreatePage")}
                  </Button>
                </span>}
                {props.onAddBlock && <span data-link-action="block">
                  <Button icon="plus" size="compact"
                    onClick={() => props.onAddBlock?.(href, newTab)} aria-haspopup="dialog">
                    {__("ListView.AddBlock")}
                  </Button>
                </span>}
              </div>
            )}
            {expandedEditor ? (
              <>
                <Button
                  class="npe-wlink__advanced-button"
                  icon={advanced ? "chevron-down" : "chevron-right"}
                  iconSize={16}
                  aria-expanded={advanced}
                  aria-controls={advancedId}
                  onClick={() => setAdvanced(!advanced)}
                >
                  {__("QueryPanel.Advanced")}
                </Button>
                <div id={advancedId} class="npe-wlink__advanced-options" hidden={!advanced}>
                  <label class="npe-wlink__checkbox">
                    <input
                      type="checkbox"
                      checked={newTab}
                      disabled={props.newTabDisabled}
                      onChange={(event) => setNewTab(event.currentTarget.checked)}
                    />
                    <span>{__("ImageLink.OpenInNewWindow")}</span>
                  </label>
                  <label class="npe-wlink__checkbox">
                    <input
                      type="checkbox"
                      checked={nofollow}
                      disabled={props.nofollowDisabled}
                      onChange={(event) => setNofollow(event.currentTarget.checked)}
                    />
                    <span>{__("Link.MarkAsNofollow")}</span>
                  </label>
                  {inlineEdit && <>
                    <label class="npe-wlink__checkbox">
                      <input type="checkbox" checked={editClass} onChange={(event) => {
                        const enabled = event.currentTarget.checked;
                        setEditClass(enabled);
                        if (!enabled) setClassName("");
                      }} />
                      <span>{__("InlineLink.AdditionalCssClasses")}</span>
                    </label>
                    {editClass && <label class="npe-wlink__text-field">
                      {__("InlineLink.CssClasses")}
                      <input value={className} onInput={(event) => setClassName(event.currentTarget.value)} />
                    </label>}
                  </>}
                </div>
                <div class="npe-wlink__actions">
                  <Button variant="tertiary" onClick={cancel}>
                    {__("Common.Cancel")}
                  </Button>
                  <Button
                    variant="primary"
                    disabled={!changed || href.trim() === ""}
                    onClick={() => apply()}
                  >
                    {__("Linktoolbar.Apply")}
                  </Button>
                </div>
              </>
            ) : !props.inlineOptions && (
              <>
                <label class="npe-wlink__toggle">
                  <input
                    type="checkbox"
                    checked={newTab}
                    disabled={props.newTabDisabled}
                    onChange={(event) => setNewTab(event.currentTarget.checked)}
                  />
                  <span class="npe-wlink__track" aria-hidden="true"></span>
                  <span class="npe-wlink__toggle-text">{__("WpLinkPopover.OpenInNewTab")}</span>
                </label>
                {props.nofollow !== undefined && (
                  <label class="npe-wlink__toggle">
                    <input
                      type="checkbox"
                      checked={nofollow}
                      disabled={props.nofollowDisabled}
                      onChange={(event) => setNofollow(event.currentTarget.checked)}
                    />
                    <span class="npe-wlink__track" aria-hidden="true"></span>
                    <span class="npe-wlink__toggle-text">{__("Link.MarkAsNofollow")}</span>
                  </label>
                )}
              </>
            )}
          </>
        ) : (
          <div class="npe-wlink__preview">
            <span class="npe-wlink__icon" aria-hidden="true">
              <WpIcon name="globe" size={24} />
            </span>
            <a
              ref={preview}
              class="npe-wlink__url"
              href={current}
              target="_blank"
              rel="noopener noreferrer"
              title={current}
            >
              {inlineEdit ? currentText || current : current}
            </a>
            <Button
              icon="pencil"
              label={__("Common.Edit")}
              size="compact"
              onClick={edit}
            />
            <Button
              icon="link-off"
              label={__("WpLinkPopover.Unlink")}
              size="compact"
              onClick={drop}
            />
          </div>
        )}
      </div>
    </Popover>
  );
}

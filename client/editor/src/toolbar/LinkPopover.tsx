/**
 * 链接浮层（E3「行内格式与链接」）：地址 + 新窗口开关 + 去掉链接 / 取消 / 应用。
 * 回车应用、Esc 取消；地址不合法就在输入下面挂一条错误，不关浮层。
 * 「新窗口打开」这一期只收集不保存——schema 的 link 标记还没有 target 属性，值通过 onToggleNewTab 交出去。
 */
import { __ } from "@netpress/editor-sdk";
import { useId, useLayoutEffect, useRef, useState } from "preact/hooks";
import { linkAt, normalizeHref, removeLink, setLink } from "../canvas/marks";
import type { EditorStore } from "../ui/store";

export interface LinkPopoverProps {
  readonly store: EditorStore;
  /** 相对画布容器的位置（行内工具栏下方）。 */
  readonly top: number;
  readonly left: number;
  readonly onClose: () => void;
  readonly announce?: ((text: string) => void) | undefined;
  /** 「新窗口打开」变了（主管以后接 target 属性）。 */
  readonly onToggleNewTab?: ((newTab: boolean) => void) | undefined;
  /**
   * 属性模式（图片的链接、按钮的地址）：给了 onApply 就不碰行内标记，应用 / 去掉都交出去；
   * value / newTab 是当前值，label 是浮层名（读屏用）。
   */
  readonly value?: string | undefined;
  readonly newTab?: boolean | undefined;
  readonly newTabDisabled?: boolean | undefined;
  readonly nofollow?: boolean | undefined;
  readonly nofollowDisabled?: boolean | undefined;
  readonly label?: string | undefined;
  readonly onApply?: ((href: string, newTab: boolean, nofollow?: boolean) => void) | undefined;
  readonly onRemove?: (() => void) | undefined;
}

/** 链接浮层。 */
export function LinkPopover(props: LinkPopoverProps) {
  const view = props.store.canvas.view;
  const attrMode = props.onApply !== undefined;
  const link = attrMode ? null : linkAt(props.store.state);
  const hasLink = attrMode ? (props.value ?? "") !== "" : link !== null;
  const input = useRef<HTMLInputElement>(null);
  const [href, setHref] = useState(attrMode ? (props.value ?? "") : (link?.href ?? ""));
  const [newTab, setNewTab] = useState(props.newTab ?? false);
  const [nofollow, setNofollow] = useState(props.nofollow ?? false);
  const [bad, setBad] = useState(false);
  const fieldId = useId();
  const errorId = `${fieldId}-error`;

  // 同步聚焦（layout effect）：浮层一出现地址框就有焦点，紧接着的打字不会落进画布
  useLayoutEffect(() => {
    input.current?.focus();
    input.current?.select();
  }, []);

  /** 关掉并把焦点交回画布。 */
  const close = () => {
    props.onClose();
    view.focus();
  };

  const apply = () => {
    const value = normalizeHref(href);
    if (!value) {
      setBad(true);
      input.current?.focus();
      return;
    }
    if (props.onApply) {
      if (props.nofollow === undefined) props.onApply(value, newTab);
      else props.onApply(value, newTab, nofollow);
    } else setLink(value, newTab)(view.state, view.dispatch);
    props.announce?.(__("LinkPopover.LinkAdded"));
    close();
  };

  const drop = () => {
    if (props.onRemove) props.onRemove();
    else removeLink(view.state, view.dispatch);
    props.announce?.(__("LinkPopover.LinkRemoved"));
    close();
  };

  return (
    <div
      class="np-popover npe-link"
      role="dialog"
      aria-label={props.label ?? __("Common.Link")}
      style={{ top: `${props.top}px`, left: `${props.left}px` }}
      onKeyDown={(event) => {
        if (event.key === "Enter") {
          event.preventDefault();
          event.stopPropagation();
          apply();
        } else if (event.key === "Escape") {
          event.preventDefault();
          event.stopPropagation();
          close();
        }
      }}
    >
      <div class="np-popover__body">
        <div class="np-field">
          <label class="np-label" for={fieldId}>
            {__("Common.URL")}
          </label>
          <input
            ref={input}
            class="np-input np-input--sm"
            id={fieldId}
            type="text"
            value={href}
            aria-invalid={bad ? "true" : undefined}
            aria-describedby={bad ? errorId : undefined}
            onInput={(event) => {
              setHref(event.currentTarget.value);
              setBad(false);
            }}
          />
          {bad && (
            <div class="np-field-error" id={errorId}>
              {__("LinkPopover.InvalidURL")}
            </div>
          )}
        </div>
        <label class="np-switch">
          <input
            type="checkbox"
            checked={newTab}
            disabled={props.newTabDisabled}
            onChange={(event) => {
              const on = event.currentTarget.checked;
              setNewTab(on);
              props.onToggleNewTab?.(on);
            }}
          />
          <span class="np-switch__track"></span>
          <span class="np-switch__text">{__("LinkPopover.OpenInANewWindow")}</span>
        </label>
        {props.nofollow !== undefined && (
          <label class="np-switch">
            <input
              type="checkbox"
              checked={nofollow}
              disabled={props.nofollowDisabled}
              onChange={(event) => setNofollow(event.currentTarget.checked)}
            />
            <span class="np-switch__track"></span>
            <span class="np-switch__text">{__("Link.MarkAsNofollow")}</span>
          </label>
        )}
        <div class="np-row npe-link__actions">
          {hasLink && (
            <button
              type="button"
              class="np-btn np-btn--sm np-btn--link np-btn--link-danger"
              onClick={drop}
            >
              {__("LinkPopover.RemoveLink")}
            </button>
          )}
          <span class="np-spacer"></span>
          <button type="button" class="np-btn np-btn--sm" onClick={close}>
            {__("Common.Cancel")}
          </button>
          <button type="button" class="np-btn np-btn--sm np-btn--primary" onClick={apply}>
            {__("Linktoolbar.Apply")}
          </button>
        </div>
      </div>
    </div>
  );
}

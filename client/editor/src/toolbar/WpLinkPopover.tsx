/**
 * 链接浮层（照 WordPress 的 LinkControl）：
 * - 还没有链接 / 点了「编辑」：一行「搜索或输入网址」输入框 + 右边的「应用」箭头按钮，下面一个「在新标签页中打开」开关；
 * - 已有链接：先是预览行（图标 + 地址，右边「编辑」「取消链接」两个按钮），点「编辑」才进输入态。
 * 回车应用、Esc 关掉；地址不合法就在输入下面挂一条错误，不关浮层。
 * 用在行内链接（link 标记）与属性链接（图片的链接、按钮的地址）两处：给了 onApply 就只把值交出去。
 */
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { WpIcon } from "@netpress/editor-sdk";
import { linkAt, normalizeHref, removeLink, setLink } from "../canvas/marks";
import { Button } from "../app/components/Button";
import { Popover } from "../app/components/Popover";
import type { EditorStore } from "../ui/store";

export interface WpLinkPopoverProps {
  readonly store: EditorStore;
  /** 浮层贴着的元素（工具栏上的「链接」按钮）。 */
  readonly anchor: HTMLElement | null;
  readonly onClose: () => void;
  readonly announce?: ((text: string) => void) | undefined;
  /** 属性模式：当前值与写回的办法（不碰行内标记）。 */
  readonly value?: string | undefined;
  readonly newTab?: boolean | undefined;
  readonly label?: string | undefined;
  readonly onApply?: ((href: string, newTab: boolean) => void) | undefined;
  readonly onRemove?: (() => void) | undefined;
}

/** 链接浮层。 */
export function WpLinkPopover(props: WpLinkPopoverProps) {
  const { view } = props.store.canvas;
  const attrMode = props.onApply !== undefined;
  const link = attrMode ? null : linkAt(props.store.state);
  const current = attrMode ? (props.value ?? "") : (link?.href ?? "");
  const hasLink = current !== "";
  const input = useRef<HTMLInputElement>(null);
  const [editing, setEditing] = useState(!hasLink);
  const [href, setHref] = useState(current);
  const [newTab, setNewTab] = useState(props.newTab ?? false);
  const [bad, setBad] = useState(false);

  // 进输入态就把焦点放进地址框，紧接着的打字不会落进画布
  useLayoutEffect(() => {
    if (!editing) return;
    input.current?.focus();
    input.current?.select();
  }, [editing]);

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
    if (props.onApply) props.onApply(value, newTab);
    else setLink(value, newTab)(view.state, view.dispatch);
    props.announce?.("已加链接");
    close();
  };

  const drop = () => {
    if (props.onRemove) props.onRemove();
    else removeLink(view.state, view.dispatch);
    props.announce?.("已取消链接");
    close();
  };

  return (
    <Popover
      anchor={props.anchor}
      placement="bottom-start"
      onClose={close}
      label={props.label ?? "链接"}
      role="dialog"
      class="npe-wlink"
      focusOnMount={false}
    >
      <div
        class="npe-wlink__body"
        onKeyDown={(event) => {
          if (event.key !== "Enter") return;
          event.preventDefault();
          event.stopPropagation();
          if (editing) apply();
        }}
      >
        {editing ? (
          <>
            <div class="npe-wlink__field">
              <span class="npe-wlink__search" aria-hidden="true">
                <WpIcon name="search" size={24} />
              </span>
              <input
                ref={input}
                class="npe-wlink__input"
                type="text"
                placeholder="搜索或输入网址"
                aria-label="网址"
                aria-invalid={bad ? "true" : undefined}
                value={href}
                onInput={(event) => {
                  setHref(event.currentTarget.value);
                  setBad(false);
                }}
              />
              <Button
                class="npe-wlink__submit"
                icon="keyboard-return"
                label="应用"
                size="compact"
                disabled={href.trim() === ""}
                onClick={apply}
              />
            </div>
            {bad && (
              <p class="npe-wlink__error" role="alert">
                这不是一个能用的网址
              </p>
            )}
            <label class="npe-wlink__toggle">
              <input
                type="checkbox"
                checked={newTab}
                onChange={(event) => setNewTab(event.currentTarget.checked)}
              />
              <span class="npe-wlink__track" aria-hidden="true"></span>
              <span class="npe-wlink__toggle-text">在新标签页中打开</span>
            </label>
          </>
        ) : (
          <div class="npe-wlink__preview">
            <span class="npe-wlink__icon" aria-hidden="true">
              <WpIcon name="globe" size={24} />
            </span>
            <a
              class="npe-wlink__url"
              href={current}
              target="_blank"
              rel="noopener noreferrer"
              title={current}
            >
              {current}
            </a>
            <Button icon="pencil" label="编辑" size="compact" onClick={() => setEditing(true)} />
            <Button icon="link-off" label="取消链接" size="compact" onClick={drop} />
          </div>
        )}
      </div>
    </Popover>
  );
}

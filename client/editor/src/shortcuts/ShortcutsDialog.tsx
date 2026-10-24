/**
 * 快捷键面板（E7）：原生 <dialog> 的模态，两栏列六组。
 * 从编辑器工具条「更多」或 Shift Alt H 打开；Esc / 关闭 / 知道了 都走 onClose。
 */
import { useEffect, useId, useRef } from "preact/hooks";
import { Icon } from "../ui/icon";
import { keyLabel } from "../ui/kbd";
import { SHORTCUT_GROUPS, type ShortcutItem } from "./shortcuts";
import "./shortcuts.css";

export interface ShortcutsDialogProps {
  readonly open: boolean;
  readonly onClose: () => void;
}

/** 一条的键：输入规则第一个是等宽小标签，后面是说明；其余都画成键帽。 */
function Keys({ item }: { readonly item: ShortcutItem }) {
  return (
    <span class="npe-sc__keys">
      {item.keys.map((key, index) => {
        if (!item.rule)
          return (
            <kbd class="np-kbd" key={index}>
              {keyLabel(key)}
            </kbd>
          );
        return index === 0 ? (
          <span class="npe-sc__rule" key={index}>
            {key}
          </span>
        ) : (
          <span class="np-muted" key={index}>
            {key}
          </span>
        );
      })}
    </span>
  );
}

const HALF = Math.ceil(SHORTCUT_GROUPS.length / 2);
const COLUMNS = [SHORTCUT_GROUPS.slice(0, HALF), SHORTCUT_GROUPS.slice(HALF)];

/** 快捷键面板。 */
export function ShortcutsDialog(props: ShortcutsDialogProps) {
  const dialog = useRef<HTMLDialogElement>(null);
  const titleId = useId();

  useEffect(() => {
    const element = dialog.current;
    if (!element) return;
    // jsdom 等没有 showModal 的地方退回 open 属性
    if (props.open) {
      if (typeof element.showModal === "function") element.showModal();
      else element.setAttribute("open", "");
      return;
    }
    if (typeof element.close === "function") element.close();
    else element.removeAttribute("open");
  }, [props.open]);

  return (
    <dialog
      ref={dialog}
      class="np-dialog np-dialog--lg npe-sc"
      aria-labelledby={titleId}
      onClose={() => {
        if (props.open) props.onClose();
      }}
      onKeyDown={(event) => {
        if (event.key !== "Escape") return;
        event.preventDefault();
        event.stopPropagation();
        props.onClose();
      }}
    >
      <div class="np-dialog__head">
        <div class="np-dialog__titles">
          <h2 class="np-dialog__title" id={titleId}>
            快捷键
          </h2>
        </div>
        <button type="button" class="np-icon-btn" aria-label="关闭" onClick={props.onClose}>
          <Icon name="close" size={18} />
        </button>
      </div>
      {/* 这一块会滚（六组键位比面板高）：没有可聚焦的内容，键盘用户滚不动它，所以自己可聚焦 */}
      <div class="np-dialog__body" tabIndex={0}>
        <div class="npe-sc__cols">
          {COLUMNS.map((groups, column) => (
            <div key={column}>
              {groups.map((group) => (
                <div class="npe-sc__grp" key={group.title}>
                  <div class="npe-sc__grp-t">{group.title}</div>
                  {group.items.map((item) => (
                    <div class="npe-sc__k" key={item.label}>
                      <span>{item.label}</span>
                      <Keys item={item} />
                    </div>
                  ))}
                </div>
              ))}
            </div>
          ))}
        </div>
      </div>
      <div class="np-dialog__foot np-dialog__foot--end">
        <button type="button" class="np-btn np-btn--primary" onClick={props.onClose}>
          知道了
        </button>
      </div>
    </dialog>
  );
}

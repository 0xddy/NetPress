/** 按稳定 ID 修改发布可见性，弹窗焦点由 Modal 保存和恢复。 */
import { __, WpIcon, type BlockVisibility } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { Button } from "../app/components/Button";
import { Modal } from "../app/components/Modal";
import { useApp } from "../app/services";
import { CheckboxControl } from "../app/sidebar/controls/controls";
import { blockVisibility, canChangeVisibility, setBlocksVisibility } from "../canvas/visibility";
import { useEditorState, type EditorStore } from "../ui/store";
import "../tokens/wp.css";
import "../tokens/wp-sidebar.css";
import "../app/components/components.css";
import "./block-visibility.css";

export interface BlockVisibilityDialogProps {
  readonly store: EditorStore;
  readonly blockIds: readonly string[];
  readonly onClose: () => void;
}

const devices = ["desktop", "tablet", "mobile"] as const;
const noDevices = { desktop: false, tablet: false, mobile: false };

/** WordPress 的混合值不勾选，但向浏览器和读屏声明不确定状态。 */
function VisibilityCheckbox({
  label,
  value,
  onChange,
}: {
  readonly label: string;
  readonly value: boolean | null;
  readonly onChange: (checked: boolean) => void;
}) {
  const root = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    const input = root.current?.querySelector("input");
    if (input) {
      input.indeterminate = value === null;
      input.setAttribute("aria-checked", value === null ? "mixed" : String(value));
    }
  }, [value]);
  return (
    <div ref={root} class={value === null ? "npe-block-visibility__mixed" : undefined}>
      <CheckboxControl label={label} checked={value === true} onChange={onChange} />
    </div>
  );
}

function checkboxState(values: readonly boolean[]): boolean | null {
  const first = values[0] ?? false;
  return values.every((value) => value === first) ? first : null;
}

/** 设备隐藏仍保留发布标记，完全省略独立保存为 false。 */
export function BlockVisibilityDialog({ store, blockIds, onClose }: BlockVisibilityDialogProps) {
  const { announce } = useApp();
  const { doc } = useEditorState(store);
  const { view, codec } = store.canvas;
  const wanted = new Set(blockIds);
  const current: (BlockVisibility | null)[] = [];
  doc.descendants((node) => {
    if (wanted.has(node.attrs.id) && canChangeVisibility(codec, node))
      current.push(blockVisibility(node));
  });
  const allowed = current.length > 0;
  const multiple = blockIds.length > 1;
  const selectionKey = JSON.stringify(blockIds);
  const deviceState = (device: (typeof devices)[number]) =>
    checkboxState(current.map((value) => value !== false && value?.viewport?.[device] === false));
  const initial = {
    selectionKey,
    all: checkboxState(current.map((value) => value === false)),
    desktop: deviceState("desktop"),
    tablet: deviceState("tablet"),
    mobile: deviceState("mobile"),
  };
  const [draft, setDraft] = useState<typeof initial | null>(null);
  const values = draft?.selectionKey === selectionKey ? draft : initial;
  const changed =
    values.all !== initial.all || devices.some((device) => values[device] !== initial[device]);
  const labels = {
    desktop: __("BlockVisibilityDialog.HideOnDesktop"),
    tablet: __("BlockVisibilityDialog.HideOnTablet"),
    mobile: __("BlockVisibilityDialog.HideOnMobile"),
  };

  useLayoutEffect(() => {
    setDraft(null);
  }, [selectionKey]);

  useLayoutEffect(() => {
    if (allowed) return;
    // 目标删除或能力关闭时，在当前渲染结束后清理外壳状态。
    let active = true;
    queueMicrotask(() => {
      if (active) onClose();
    });
    return () => {
      active = false;
    };
  }, [allowed, onClose]);

  if (!allowed) return null;

  const apply = () => {
    if (!changed) return;
    // 仅改三个已知设备，保留未来设备和当前未识别的可见性字段。
    const command = setBlocksVisibility(codec, blockIds, (visibility) => {
      if (values.all === true) return false;
      const next = { ...(visibility || {}) };
      const viewport = { ...next.viewport };
      for (const device of devices) {
        if (values[device] === true) viewport[device] = false;
        else delete viewport[device];
      }
      if (Object.keys(viewport).length > 0) next.viewport = viewport;
      else delete next.viewport;
      return Object.keys(next).length > 0 ? next : null;
    });
    if (command(view.state, view.dispatch)) {
      // 命令隔开之前的编辑，这里再隔开之后的正文输入。
      view.dispatch(closeHistory(view.state.tr));
      announce(
        values.all
          ? __("BlockVisibilityDialog.BlocksHiddenYouCanAccessThemThroughTheListView")
          : __("BlockVisibilityDialog.BlockVisibilitySettingsUpdatedYouCanAccessThemThroughThe"),
      );
    }
    onClose();
  };

  return (
    <Modal
      title={__("BlockVisibilityDialog.HideBlocks")}
      class="npe-block-visibility"
      onClose={onClose}
    >
      <form
        onSubmit={(event) => {
          event.preventDefault();
          apply();
        }}
      >
        <fieldset class="npe-block-visibility__fieldset">
          <legend>
            {multiple
              ? __("BlockVisibilityDialog.SelectTheViewportSizesWhereYouWantToHideThe")
              : __("BlockVisibilityDialog.SelectTheViewportSizesWhereYouWantToHideThis")}
          </legend>
          <div class="npe-block-visibility__options">
            <div class="npe-block-visibility__all">
              <VisibilityCheckbox
                label={__("BlockVisibilityDialog.OmitFromPublishedContent")}
                value={values.all}
                onChange={(all) => setDraft({ selectionKey, all, ...noDevices })}
              />
            </div>
            {values.all !== true && (
              <ul class="npe-block-visibility__devices">
                {devices.map((device) => (
                  <li
                    class={`npe-block-visibility__device ${values[device] ? "is-checked" : ""}`}
                    key={device}
                  >
                    <VisibilityCheckbox
                      label={labels[device]}
                      value={values[device]}
                      onChange={(checked) => setDraft({ ...values, [device]: checked })}
                    />
                    <WpIcon name={device} size={24} />
                  </li>
                ))}
              </ul>
            )}
          </div>
          {multiple &&
            (values.all === null || devices.some((device) => values[device] === null)) && (
              <p class="npe-block-visibility__description">
                {__(
                  "BlockVisibilityDialog.TheSelectedBlocksHaveDifferentVisibilitySettingsCheckboxesShowAn",
                )}
              </p>
            )}
          {!multiple &&
            (values.all ? (
              <p class="npe-block-visibility__description">
                {__("BlockVisibilityDialog.BlockWillBeHiddenInTheEditorAndOmittedFrom")}
              </p>
            ) : (
              devices.some((device) => values[device]) && (
                <p class="npe-block-visibility__description">
                  {__("BlockVisibilityDialog.BlockWillBeHiddenAccordingToTheSelectedViewportsIt")
                    .split(/<strong>(.*?)<\/strong>/g)
                    .map((part, index) =>
                      index % 2 === 1 ? <strong key={index}>{part}</strong> : part,
                    )}
                </p>
              )
            ))}
        </fieldset>
        <div class="npe-block-visibility__actions">
          <Button variant="tertiary" onClick={onClose}>
            {__("Common.Cancel")}
          </Button>
          <Button variant="primary" type="submit" disabled={!changed}>
            {__("Linktoolbar.Apply")}
          </Button>
        </div>
      </form>
    </Modal>
  );
}

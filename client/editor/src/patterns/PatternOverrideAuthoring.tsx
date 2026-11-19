/** 同步样板原件的命名覆盖设置。 */
import { __, sprintf } from "@netpress/editor-sdk";
import { useId, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { Button } from "../app/components/Button";
import { Modal } from "../app/components/Modal";
import type { AppServices } from "../app/services";
import { TextControl } from "../app/sidebar/controls/controls";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockMarkup, type BlockTarget } from "../canvas/blocks";
import { blockEditingMode, editedSectionId, editingSection } from "../canvas/editing-mode";
import { blockName } from "../canvas/names";
import { BINDINGS_ATTR, EXTRA_ATTRS, NAME_ATTR } from "../schema/schema";
import { PATTERN_OVERRIDE_DEFAULT, PATTERN_OVERRIDE_SOURCE, patternOverrideAttributes } from "./overrides";
import "./patterns.css";
import "./PatternOverrideAuthoring.css";

type Mode = "enable" | "disable" | "linked-image";

export function patternOverrideAuthoringMode(
  app: AppServices,
  target: BlockTarget,
  type: string,
): Mode | null {
  const { view } = app.store.canvas;
  // 宿主在进入内容编辑页前已核验原件的编辑权限。同步状态以当前记录为准。
  if (app.data.type.name !== "pattern" || app.data.region || !(app.context.user.id > 0) ||
      app.ui.get().mode !== "visual" || view.isDestroyed || !view.editable ||
      patternOverrideAttributes(type).length === 0) return null;
  const post = app.post.current();
  if (post.type !== "pattern" || post.fields.sync_status === "unsynced") return null;
  const section = editingSection(view.state, target.pos);
  if (blockEditingMode(view.state, target.pos) !== "default" ||
      (section && editedSectionId(view.state) !== section.id)) return null;

  const { node } = target;
  // 共享菜单的投影链接属于菜单实体，不能写入当前样板原件。
  if (node.attrs.npMenuSourceId) return null;
  const source = bindingsOf(node)[PATTERN_OVERRIDE_DEFAULT]?.source;
  const importedSource: unknown = node.attrs[EXTRA_ATTRS]?.wpBindingDeclarations?.[PATTERN_OVERRIDE_DEFAULT]?.source;
  const existingSource = source || importedSource;
  if (existingSource && existingSource !== PATTERN_OVERRIDE_SOURCE) return null;
  if (source === PATTERN_OVERRIDE_SOURCE && blockName(node)) return "disable";
  return type === "core/image" && typeof node.attrs.link === "string" && node.attrs.link.length > 0
    ? "linked-image"
    : "enable";
}

export function PatternOverrideAuthoring({ app, target, type, mode, announce }: {
  readonly app: AppServices;
  readonly target: BlockTarget;
  readonly type: string;
  readonly mode: Mode;
  readonly announce: (text: string) => void;
}) {
  const [dialog, setDialog] = useState<"enable" | "disable" | null>(null);
  const [name, setName] = useState("");
  const helpId = useId();
  const close = () => setDialog(null);
  const enableTitle = __("PatternOverrides.EnableTitle");
  const disableTitle = __("PatternOverrides.DisableTitle");
  const enableDisabled = dialog === "enable" && name.trim() === "";
  const submit = () => {
    if (!dialog || enableDisabled) return;
    const { view } = app.store.canvas;
    const current = blockTarget(view.state);
    if (!current || current.node.attrs.id !== target.node.attrs.id || current.node.type !== target.node.type ||
        patternOverrideAuthoringMode(app, current, type) !== dialog) {
      close();
      return;
    }

    const previousName = blockName(current.node);
    const bindings = { ...bindingsOf(current.node) };
    if (dialog === "enable") bindings[PATTERN_OVERRIDE_DEFAULT] = { source: PATTERN_OVERRIDE_SOURCE };
    else delete bindings[PATTERN_OVERRIDE_DEFAULT];
    view.dispatch(setBlockMarkup(closeHistory(view.state.tr), current.pos, {
      ...current.node.attrs,
      [NAME_ATTR]: dialog === "enable" ? name : current.node.attrs[NAME_ATTR],
      [BINDINGS_ATTR]: Object.keys(bindings).length > 0 ? bindings : null,
    }));
    if (dialog === "enable" && name !== previousName) announce(sprintf(__("BlockRenameDialog.BlockNameChangedTo"), name));
    close();
  };

  return (
    <div class="np-field npe-pattern-overrides">
      <span class="np-label">{__("PatternOverrides.Label")}</span>
      <Button
        class="npe-pattern-overrides__trigger"
        variant="secondary"
        aria-haspopup="dialog"
        aria-describedby={helpId}
        disabled={mode === "linked-image"}
        accessibleWhenDisabled
        onClick={(event) => {
          if (mode === "linked-image") return;
          event.currentTarget.focus();
          setName(blockName(target.node));
          setDialog(mode);
        }}
      >
        {mode === "disable" ? disableTitle : enableTitle}
      </Button>
      <p class="np-help" id={helpId}>
        {mode === "linked-image" ? __("PatternOverrides.LinkedImageHelp") : __("PatternOverrides.Help")}
      </p>
      {dialog && (
        <Modal
          title={dialog === "disable" ? disableTitle : enableTitle}
          onClose={close}
          size="small"
          class="npe-pdlg npe-pattern-overrides-dialog"
          initialFocus={dialog === "enable" ? "input" : undefined}
        >
          <form
            class="npe-pattern-overrides-dialog__form"
            onSubmit={(event) => {
              event.preventDefault();
              submit();
            }}
          >
            <p>{dialog === "enable" ? __("PatternOverrides.EnableHelp") : __("PatternOverrides.DisableHelp")}</p>
            {dialog === "enable" && (
              <TextControl
                label={__("PatternTools.Name")}
                help={__("PatternOverrides.NameHelp")}
                value={name}
                onChange={setName}
              />
            )}
            <div class="npe-pdlg__actions">
              <Button variant="tertiary" onClick={close}>{__("Common.Cancel")}</Button>
              <Button
                type="submit"
                variant="primary"
                disabled={enableDisabled}
                aria-disabled={dialog === "enable" ? enableDisabled : undefined}
                accessibleWhenDisabled
              >
                {dialog === "enable" ? __("PatternOverrides.Enable") : __("PatternOverrides.Disable")}
              </Button>
            </div>
          </form>
        </Modal>
      )}
    </div>
  );
}

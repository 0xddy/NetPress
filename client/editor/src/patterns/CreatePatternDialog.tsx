/**
 * 「创建样板」对话框（WordPress 区块工具栏「选项 → 创建样板」）：名称（必填）、「同步」开关（缺省开）、分类勾选。
 * 保存时 POST /content/pattern（见 service.ts）；同步样板建好后把选中的区块换成一个指向它的引用块（一个事务），
 * 不同步的样板只是存一份，选中的区块不动。失败时错误写在对话框里，不关。
 * NP/UI 的 np-dialog（原生 <dialog>，showModal 打开、焦点关在里面）；没有 showModal 的环境（jsdom）就地打开。
 */
import { useId, useLayoutEffect, useRef, useState } from "preact/hooks";
import { Icon } from "../ui/icon";
import type { EditorStore } from "../ui/store";
import { replaceWithPatternRef, spanBlocks } from "./commands";
import type { PatternCategory } from "./service";
import "./patterns.css";

export interface CreatePatternDialogProps {
  readonly store: EditorStore;
  /** 要做成样板的那一段（打开时的多选范围或当前区块）。 */
  readonly from: number;
  readonly to: number;
  readonly onClose: () => void;
  readonly announce: (text: string) => void;
}

function errorText(error: unknown): string {
  return error instanceof Error && error.message !== "" ? error.message : "创建失败，稍后再试";
}

/** 「创建样板」对话框。 */
export function CreatePatternDialog({
  store,
  from,
  to,
  onClose,
  announce,
}: CreatePatternDialogProps) {
  const { view, codec, patterns } = store.canvas;
  const dialog = useRef<HTMLDialogElement>(null);
  const input = useRef<HTMLInputElement>(null);
  // 打开时的文档：存回来时文档没变才把选中的区块换成引用块
  const opened = useRef(view.state.doc);
  const [name, setName] = useState("");
  const [synced, setSynced] = useState(true);
  const [checked, setChecked] = useState<readonly string[]>([]);
  const [categories, setCategories] = useState<readonly PatternCategory[]>(
    () => patterns.loaded()?.categories ?? [],
  );
  const [missing, setMissing] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const id = useId();

  useLayoutEffect(() => {
    const element = dialog.current;
    if (element) {
      if (typeof element.showModal === "function") element.showModal();
      else element.setAttribute("open", "");
    }
    input.current?.focus();
    let alive = true;
    // 分类来自样板列表；还没取过就取一次（取不到就不给分类）
    if (!patterns.loaded())
      patterns.list().then(
        (list) => {
          if (alive) setCategories(list.categories);
        },
        () => {},
      );
    return () => {
      alive = false;
      if (element && typeof element.close === "function" && element.open) element.close();
    };
  }, [patterns]);

  const close = () => {
    onClose();
    view.focus();
  };

  const save = async () => {
    const title = name.trim();
    if (title === "") {
      setMissing(true);
      input.current?.focus();
      return;
    }
    setSaving(true);
    setError(null);
    try {
      const created = await patterns.create({
        title,
        synced,
        blocks: spanBlocks(codec, opened.current, from, to),
        categories: checked,
      });
      if (!synced || created.id === null) announce(`已创建样板「${title}」`);
      else if (
        view.state.doc.eq(opened.current) &&
        replaceWithPatternRef(codec, from, to, created.id)(view.state, view.dispatch)
      )
        announce(`已创建同步样板「${title}」`);
      else announce(`已创建同步样板「${title}」，原来的区块没有换掉`);
      close();
    } catch (failure) {
      setSaving(false);
      setError(errorText(failure));
    }
  };

  const toggle = (category: string, on: boolean) =>
    setChecked((current) =>
      on
        ? [...current.filter((c) => c !== category), category]
        : current.filter((c) => c !== category),
    );

  return (
    <dialog
      ref={dialog}
      class="np-dialog np-dialog--sm npe-pdlg"
      aria-labelledby={`${id}-title`}
      onCancel={(event) => {
        // Esc：自己关（Preact 的状态跟着走）
        event.preventDefault();
        close();
      }}
      onKeyDown={(event) => {
        if (event.key !== "Escape") return;
        event.preventDefault();
        event.stopPropagation();
        close();
      }}
    >
      <form
        noValidate
        onSubmit={(event) => {
          event.preventDefault();
          if (!saving) void save();
        }}
      >
        <div class="np-dialog__head">
          <div class="np-dialog__titles">
            <h2 class="np-dialog__title" id={`${id}-title`}>
              创建样板
            </h2>
          </div>
          <button type="button" class="np-icon-btn" aria-label="关闭" onClick={close}>
            <Icon name="close" />
          </button>
        </div>
        <div class="np-dialog__body">
          <div class="np-field">
            <label class="np-label" for={`${id}-name`}>
              名称<span class="np-label__req">*</span>
            </label>
            <input
              ref={input}
              id={`${id}-name`}
              class="np-input"
              type="text"
              value={name}
              aria-required="true"
              aria-invalid={missing ? "true" : undefined}
              aria-describedby={missing ? `${id}-name-error` : undefined}
              onInput={(event) => {
                setName(event.currentTarget.value);
                setMissing(false);
              }}
            />
            {missing && (
              <div class="np-field-error" id={`${id}-name-error`}>
                请填写名称
              </div>
            )}
          </div>
          <div class="np-field">
            <label class="np-switch">
              <input
                type="checkbox"
                checked={synced}
                aria-describedby={`${id}-sync-help`}
                onChange={(event) => setSynced(event.currentTarget.checked)}
              />
              <span class="np-switch__track"></span>
              <span class="np-switch__text">同步</span>
            </label>
            <span class="np-help" id={`${id}-sync-help`}>
              同步样板改一处、所有用到它的地方一起变。
            </span>
          </div>
          {categories.length > 0 && (
            <fieldset class="np-fieldset">
              <legend>分类</legend>
              <div class="npe-pdlg__cats">
                {categories.map((category) => (
                  <label class="np-check" key={category.name}>
                    <input
                      type="checkbox"
                      checked={checked.includes(category.name)}
                      onChange={(event) => toggle(category.name, event.currentTarget.checked)}
                    />
                    {category.label}
                  </label>
                ))}
              </div>
            </fieldset>
          )}
          {error !== null && (
            <div class="np-banner np-banner--danger np-banner--compact" role="alert">
              <div class="np-banner__body">创建失败：{error}</div>
            </div>
          )}
        </div>
        <div class="np-dialog__foot">
          <button type="button" class="np-btn" onClick={close}>
            取消
          </button>
          <button type="submit" class="np-btn np-btn--primary" disabled={saving}>
            {saving ? "正在创建…" : "创建"}
          </button>
        </div>
      </form>
    </dialog>
  );
}

/**
 * 「添加样板」对话框：显示名称、分类标记与同步开关沿用 WordPress 的顺序和文案。
 * 同步样板保存后仅在文档未变时替换所选区块，失败保留输入供重试。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import { useId, useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "../app/components/Button";
import { Modal } from "../app/components/Modal";
import { TextControl, ToggleControl } from "../app/sidebar/controls/controls";
import type { EditorStore } from "../ui/store";
import { markUnsyncedPattern, patternCreationMode, replaceWithPatternRef, spanBlocks } from "./commands";
import type { PatternCategory } from "./service";
import "../tokens/wp.css";
import "../tokens/wp-sidebar.css";
import "../app/components/components.css";
import "./patterns.css";

export interface CreatePatternRequest {
  /** 要做成样板的那一段（打开时的多选范围或当前区块）。 */
  readonly from: number;
  readonly to: number;
  readonly opener?: HTMLElement | undefined;
  readonly closeMenu?: (() => void) | undefined;
}

export interface CreatePatternDialogProps extends CreatePatternRequest {
  readonly store: EditorStore;
  readonly onClose: () => void;
  /** 从窄屏概览返回时先收起遮挡画布的面板。 */
  readonly onFocusCanvas?: (() => void) | undefined;
  readonly announce: (text: string) => void;
}

function errorText(error: unknown): string {
  return error instanceof Error && error.message !== ""
    ? error.message
    : __("CreatePatternDialog.CouldNotCreatePleaseTryAgainLater");
}

/** 「添加样板」对话框。 */
export function CreatePatternDialog({
  store,
  from,
  to,
  opener,
  closeMenu,
  onClose,
  onFocusCanvas,
  announce,
}: CreatePatternDialogProps) {
  const { view, codec, patterns } = store.canvas;
  const form = useRef<HTMLFormElement>(null);
  const categoryInput = useRef<HTMLInputElement>(null);
  const composing = useRef(false);
  const pending = useRef(false);
  // 保存成功后，仅在文档未变时更新选区中的来源。
  const opened = useRef(view.state.doc);
  const mode = useRef(patternCreationMode(codec, view.state, from, to)).current;
  const [name, setName] = useState("");
  const [synced, setSynced] = useState(mode === "synced");
  const [selected, setSelected] = useState<readonly string[]>([]);
  const [query, setQuery] = useState("");
  const [active, setActive] = useState(-1);
  const [categories, setCategories] = useState<readonly PatternCategory[]>(
    () => patterns.loaded()?.categories ?? [],
  );
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const id = useId();

  useLayoutEffect(() => {
    // 等 Modal 和父布局完成焦点初始化，避免名称框的焦点被抢走。
    queueMicrotask(() => form.current?.querySelector<HTMLInputElement>("input")?.focus());
    let alive = true;
    // 分类建议只来自样板列表；取不到时仍可输入新名称。
    if (!patterns.loaded())
      patterns.list().then(
        (list) => {
          if (alive) setCategories(list.categories);
        },
        () => {},
      );
    return () => {
      alive = false;
    };
  }, [patterns]);

  const focusCanvas = () => {
    if (onFocusCanvas) onFocusCanvas();
    else if (!view.isDestroyed) view.focus();
  };

  const cancel = () => {
    if (pending.current) return;
    onClose();
    queueMicrotask(() => {
      if (opener?.isConnected && !opener.closest("[inert], [hidden]")) {
        opener.focus({ preventScroll: true });
        if (opener.ownerDocument.activeElement === opener) return;
      }
      focusCanvas();
    });
  };

  const categoryValues = (value: string) =>
    value
      .split(/[,，]/) // i18n: ignore — 分类输入兼容半角与全角逗号，属于解析规则。
      .map((part) => part.trim())
      .filter(Boolean)
      .map((part) => {
        const found = categories.find(
          (category) =>
            category.name.toLowerCase() === part.toLowerCase() ||
            category.label.toLowerCase() === part.toLowerCase(),
        );
        return found?.name ?? part;
      });

  const addCategories = (value: string) => {
    setSelected((current) => [...new Set([...current, ...categoryValues(value)])]);
    setQuery("");
    setActive(-1);
  };

  const changeQuery = (value: string) => {
    setActive(-1);
    if (
      !composing.current &&
      /[,，]/.test(value) // i18n: ignore — 检测分类分隔符，属于输入解析。
    ) {
      const parts = value.split(/[,，]/); // i18n: ignore — 按半角与全角逗号拆分分类输入。
      const pending = parts.pop()!;
      addCategories(parts.join(","));
      setQuery(pending);
    } else setQuery(value);
  };

  const suggestions = query.trim()
    ? categories.filter(
        (category) =>
          !selected.includes(category.name) &&
          (category.label.toLowerCase().includes(query.trim().toLowerCase()) ||
            category.name.toLowerCase().includes(query.trim().toLowerCase())),
      )
    : [];

  const save = async () => {
    const title = name.trim();
    if (title === "" || pending.current || composing.current) return;
    const currentMode = !view.isDestroyed && view.editable && view.state.doc.eq(opened.current)
      ? patternCreationMode(codec, view.state, from, to) : null;
    if (!patterns.canCreate || currentMode === null || (synced && currentMode !== "synced")) {
      setError(__("Service.PatternsCannotBeCreatedHere"));
      return;
    }
    pending.current = true;
    setSaving(true);
    setError(null);
    try {
      const created = await patterns.create({
        title,
        synced,
        blocks: spanBlocks(codec, opened.current, from, to),
        categories: [...new Set([...selected, ...categoryValues(query)])],
      });
      const canUpdate = !view.isDestroyed && view.editable && view.state.doc.eq(opened.current);
      if (!synced || created.id === null) {
        if (canUpdate && !synced) {
          const change = markUnsyncedPattern(view.state, from, to, created);
          if (change) view.dispatch(change);
        }
        announce(sprintf(__("CreatePatternDialog.PatternCreated"), title));
      } else if (
        canUpdate && patternCreationMode(codec, view.state, from, to) === "synced" &&
        replaceWithPatternRef(codec, from, to, created.id)(view.state, view.dispatch)
      )
        announce(sprintf(__("CreatePatternDialog.SyncedPatternCreated"), title));
      else
        announce(
          sprintf(__("CreatePatternDialog.SyncedPatternCreatedTheOriginalBlocksWereKept"), title),
        );
      closeMenu?.();
      onClose();
      queueMicrotask(focusCanvas);
    } catch (failure) {
      pending.current = false;
      setSaving(false);
      setError(errorText(failure));
    }
  };

  return (
    <Modal
      title={__("CreatePatternDialog.AddPattern")}
      size="small"
      class="npe-pdlg"
      onClose={cancel}
      busy={saving}
    >
      <form
        ref={form}
        class="npe-pdlg__form"
        onSubmit={(event) => {
          event.preventDefault();
          void save();
        }}
      >
        <TextControl
          label={__("CreatePatternDialog.DisplayName")}
          placeholder={__("PatternsPanel.MyPatterns")}
          value={name}
          onChange={setName}
          readOnly={saving}
        />
        <div class="npe-pdlg__categories">
          <label class="npe-sb-label" for={`${id}-category`}>
            {__("CreatePatternDialog.Category")}
          </label>
          <div class="npe-pdlg__tokens" onClick={() => categoryInput.current?.focus()}>
            {selected.map((value) => {
              const label = categories.find((category) => category.name === value)?.label ?? value;
              return (
                <span class="npe-pdlg__token" key={value}>
                  <span>{label}</span>
                  <Button
                    class="npe-pdlg__remove"
                    size="small"
                    icon="close-small"
                    iconSize={20}
                    label={sprintf(__("Taxonomies.Remove"), label)}
                    showTooltip={false}
                    disabled={saving}
                    onClick={() => setSelected(selected.filter((item) => item !== value))}
                  />
                </span>
              );
            })}
            <input
              ref={categoryInput}
              id={`${id}-category`}
              class="npe-pdlg__input"
              type="text"
              role="combobox"
              autoComplete="off"
              aria-autocomplete="list"
              aria-expanded={suggestions.length > 0}
              aria-controls={suggestions.length > 0 ? `${id}-suggestions` : undefined}
              aria-activedescendant={active >= 0 ? `${id}-option-${active}` : undefined}
              aria-describedby={`${id}-category-help`}
              value={query}
              disabled={saving}
              onInput={(event) => changeQuery(event.currentTarget.value)}
              onCompositionStart={() => {
                composing.current = true;
              }}
              onCompositionEnd={(event) => {
                composing.current = false;
                changeQuery(event.currentTarget.value);
              }}
              onKeyDown={(event) => {
                if (composing.current || event.isComposing || event.keyCode === 229) return;
                if (event.key === "ArrowDown" || event.key === "ArrowUp") {
                  event.preventDefault();
                  setActive(
                    event.key === "ArrowDown"
                      ? Math.min(active + 1, suggestions.length - 1)
                      : Math.max(active - 1, -1),
                  );
                } else if (
                  event.key === "Enter" ||
                  event.key === "," ||
                  event.key === "，" // i18n: ignore — 键盘分隔符匹配，属于输入解析。
                ) {
                  event.preventDefault();
                  addCategories(suggestions[active]?.name ?? query);
                } else if (event.key === "Backspace" && query === "") {
                  setSelected(selected.slice(0, -1));
                }
              }}
            />
          </div>
          {suggestions.length > 0 && (
            <ul
              class="npe-pdlg__suggestions"
              id={`${id}-suggestions`}
              role="listbox"
              aria-label={__("CreatePatternDialog.Category")}
            >
              {suggestions.map((category, index) => (
                <li key={category.name} role="presentation">
                  <Button
                    id={`${id}-option-${index}`}
                    class="npe-pdlg__suggestion"
                    role="option"
                    aria-selected={active === index}
                    disabled={saving}
                    onClick={() => {
                      addCategories(category.name);
                      categoryInput.current?.focus();
                    }}
                  >
                    {category.label}
                  </Button>
                </li>
              ))}
            </ul>
          )}
          <p class="npe-sb-help" id={`${id}-category-help`}>
            {__("Taxonomies.SeparateWithCommasOrTheEnterKey")}
          </p>
        </div>
        <ToggleControl
          label={__("PatternsPanel.Synced")}
          help={mode === "unsynced" ? __("Row.ThisBlockIsLocked") : __("CreatePatternDialog.SyncThisPatternAcrossMultipleLocations")}
          checked={synced}
          onChange={setSynced}
          disabled={saving || mode !== "synced"}
        />
        {error !== null && (
          <p class="npe-pdlg__error" role="alert">
            {sprintf(__("CreatePatternDialog.CreationFailed"), error)}
          </p>
        )}
        <div class="npe-pdlg__actions">
          <Button variant="tertiary" onClick={cancel} disabled={saving}>
            {__("Common.Cancel")}
          </Button>
          <Button
            variant="primary"
            type="submit"
            disabled={saving || name.trim() === ""}
            busy={saving}
          >
            {__("Common.Add")}
          </Button>
        </div>
      </form>
    </Modal>
  );
}

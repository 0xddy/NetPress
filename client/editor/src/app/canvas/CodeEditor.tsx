/**
 * 代码编辑器（照 WordPress 的 TextEditor）：顶上一条「正在编辑代码」+「退出代码编辑器」，下面标题文本框与正文文本框（等宽字）。
 * NetPress 的正文是区块树 JSON（WP 是带注释的 HTML），这里直接编辑这份 JSON；失焦时解析，对了就换进画布，错了提示不动画布。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import { useCallback, useId, useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "../components/Button";
import { useApp, usePost } from "../services";
import { navigationOverlays } from "../navigation-overlays";
import { switchEditorMode } from "../actions";
import { registerCodeDraft } from "../code-draft";
import { hasBlockTreeBlocks } from "../../serialize/json";

/** 代码编辑器。 */
export function CodeEditor() {
  const app = useApp();
  usePost(app.post);
  const { canvas } = app.store;
  const [text, setText] = useState(() => JSON.stringify(canvas.getTree(), null, 2));
  const [error, setError] = useState<string | null>(null);
  const textarea = useRef<HTMLTextAreaElement>(null);
  const applied = useRef(text);
  const source = useRef(text);
  const errorId = useId();
  const hasTitle = app.data.type.supports.includes("title");

  const apply = useCallback((focusError: boolean) => {
    const value = source.current;
    if (value === applied.current) {
      setError(null);
      return true;
    }
    try {
      const payload: unknown = JSON.parse(value);
      if (!hasBlockTreeBlocks(payload))
        throw new Error(__("CodeEditor.MissingBlocksArray"));
      const tree = { ...payload, v: 1 as const };
      if (app.overlayRoot) {
        const overlays = navigationOverlays(app);
        if (!overlays.active || !overlays.replaceBody(overlays.active, tree))
          throw new Error(__("Actions.SavingFailed"));
      } else {
        canvas.setTree(tree);
      }
    } catch (error) {
      setError(
        sprintf(
          __("CodeEditor.TheBlockTreeIsNotValidJSON"),
          error instanceof Error ? error.message : String(error),
        ),
      );
      if (focusError) textarea.current?.focus();
      return false;
    }

    applied.current = value;
    setError(null);
    if (!app.overlayRoot) {
      app.store.notify();
      app.post.markBodyChanged();
      app.autosave.current?.markChanged();
    }
    return true;
  }, [app, canvas]);

  useLayoutEffect(() => registerCodeDraft(app.ui, { apply, pending: () => source.current !== applied.current }), [app, apply]);

  return (
    <div class="npe-code-editor">
      <div class="npe-code-editor__toolbar">
        <h2>{__("CodeEditor.EditingCode")}</h2>
        <Button
          variant="tertiary"
          onClick={() => switchEditorMode(app, "visual")}
        >
          {__("CodeEditor.ExitCodeEditor")}
        </Button>
      </div>
      {hasTitle && (
        <textarea
          class="npe-code-editor__title"
          rows={1}
          placeholder={__("CodeEditor.AddTitle")}
          aria-label={__("CodeEditor.AddTitle")}
          value={app.post.current().title}
          onInput={(event) =>
            app.post.edit({
              title: (event.target as HTMLTextAreaElement).value.replace(/[\r\n]+/g, " "),
            })
          }
        />
      )}
      <label class="npe-sr" for="npe-code-editor-body">
        {__("CodeEditor.TypeText")}
      </label>
      <textarea
        id="npe-code-editor-body"
        ref={textarea}
        class="npe-code-editor__body"
        spellcheck={false}
        value={text}
        aria-invalid={error ? true : undefined}
        aria-describedby={error ? errorId : undefined}
        onInput={(event) => {
          const wasPending = source.current !== applied.current;
          source.current = event.currentTarget.value;
          setText(source.current);
          const pending = source.current !== applied.current;
          if (!pending) setError(null);
          if (pending !== wasPending) {
            app.store.notify();
            if (!pending && app.autosave.current?.pending) app.autosave.current.markChanged();
          }
        }}
        onBlur={() => apply(false)}
      />
      {error && (
        <p class="npe-code-editor__error" id={errorId} role="alert">
          {error}
        </p>
      )}
    </div>
  );
}

/**
 * 代码编辑器（照 WordPress 的 TextEditor）：顶上一条「正在编辑代码」+「退出代码编辑器」，下面标题文本框与正文文本框（等宽字）。
 * NetPress 的正文是区块树 JSON（WP 是带注释的 HTML），这里直接编辑这份 JSON；失焦时解析，对了就换进画布，错了提示不动画布。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { BlockTree } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import { Button } from "../components/Button";
import { useApp, usePost } from "../services";
import { navigationOverlays } from "../navigation-overlays";

/** 代码编辑器。 */
export function CodeEditor() {
  const app = useApp();
  usePost(app.post);
  const { canvas } = app.store;
  const [text, setText] = useState(() => JSON.stringify(canvas.getTree(), null, 2));
  const [error, setError] = useState<string | null>(null);
  const hasTitle = app.data.type.supports.includes("title");

  const apply = () => {
    let tree: BlockTree;
    try {
      tree = JSON.parse(text) as BlockTree;
      if (!tree || !Array.isArray(tree.blocks))
        throw new Error(__("CodeEditor.MissingBlocksArray"));
    } catch (e) {
      setError(
        sprintf(
          __("CodeEditor.TheBlockTreeIsNotValidJSON"),
          e instanceof Error ? e.message : String(e),
        ),
      );
      return;
    }
    setError(null);
    if (app.overlayRoot) {
      const overlays = navigationOverlays(app);
      if (!overlays.active || !overlays.replaceBody(overlays.active, tree)) return;
    } else {
      canvas.setTree(tree);
      app.store.notify();
      app.post.markBodyChanged();
      app.autosave.current?.markChanged();
    }
  };

  return (
    <div class="npe-code-editor">
      <div class="npe-code-editor__toolbar">
        <h2>{__("CodeEditor.EditingCode")}</h2>
        <Button
          variant="tertiary"
          onClick={() => {
            apply();
            app.ui.set({ mode: "visual" });
          }}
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
        class="npe-code-editor__body"
        spellcheck={false}
        value={text}
        aria-invalid={error ? true : undefined}
        onInput={(event) => setText((event.target as HTMLTextAreaElement).value)}
        onBlur={apply}
      />
      {error && (
        <p class="npe-code-editor__error" role="alert">
          {error}
        </p>
      )}
    </div>
  );
}

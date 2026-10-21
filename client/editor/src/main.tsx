import { StrictMode } from "react";
import { createRoot, type Root } from "react-dom/client";
import type { BlockTree } from "@netpress/editor-sdk";
import "./editor.css";

/** 阶段 7 用画布、插入器、列表视图、工具栏、检查器替换这个占位。 */
function EditorPlaceholder({ tree }: { tree: BlockTree | null }) {
  const count = tree?.blocks.length ?? 0;
  return (
    <div className="np-editor-placeholder">
      <p>区块编辑器将在阶段 7 实现。</p>
      <p className="np-editor-placeholder__meta">当前内容包含 {count} 个顶层区块。</p>
    </div>
  );
}

/**
 * `<np-block-editor>`：Blazor 编辑页挂载的自定义元素。
 * 通过 `value` 属性（JSON 区块树）与宿主交换数据，`change` 事件回传修改。
 */
class NetPressBlockEditorElement extends HTMLElement {
  static readonly observedAttributes = ["value"];

  #root: Root | null = null;

  connectedCallback(): void {
    this.#root ??= createRoot(this);
    this.#render();
  }

  disconnectedCallback(): void {
    this.#root?.unmount();
    this.#root = null;
  }

  attributeChangedCallback(): void {
    this.#render();
  }

  get tree(): BlockTree | null {
    const raw = this.getAttribute("value");
    if (!raw) return null;
    try {
      return JSON.parse(raw) as BlockTree;
    } catch {
      return null;
    }
  }

  #render(): void {
    this.#root?.render(
      <StrictMode>
        <EditorPlaceholder tree={this.tree} />
      </StrictMode>,
    );
  }
}

if (!customElements.get("np-block-editor")) {
  customElements.define("np-block-editor", NetPressBlockEditorElement);
}

export { NetPressBlockEditorElement };

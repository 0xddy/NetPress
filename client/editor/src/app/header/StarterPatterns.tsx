import { __, sprintf } from "@netpress/editor-sdk";
import { Fragment } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { useEffect, useState } from "preact/hooks";
import { PatternGrid, usePatternList } from "../../inserter/PatternsPanel";
import { patternNodes } from "../../patterns/commands";
import type { PatternInfo } from "../../patterns/service";
import { nodeName } from "../../schema/schema";
import { useEditorState } from "../../ui/store";
import { Modal } from "../components/Modal";
import { useApp, usePost } from "../services";
import { useUi } from "../ui";
import "./starter-patterns.css";

/** 原生起始样板只针对未开始输入的空白内容，不覆盖异步加载期间的作者输入。 */
export function StarterPatterns() {
  const app = useApp();
  const ui = useUi(app.ui);
  const post = usePost(app.post);
  const state = useEditorState(app.store);
  const { view, codec, patterns } = app.store.canvas;
  const [dismissed, setDismissed] = useState(false);
  const [showAgain, setShowAgain] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const fresh = (current = view.state) => view.editable && !app.post.isDirty() && app.post.current().status === "draft" &&
    [...Array(current.doc.childCount).keys()].every((index) => {
      const block = current.doc.child(index);
      if (block.type.name !== nodeName("core/paragraph")) return false;
      let empty = true;
      block.forEach((child) => { if (child.type.name !== "hard_break" && (!child.isText || child.textContent.trim())) empty = false; });
      return empty;
    });
  const eligible = !app.overlayRoot && !app.data.region && app.data.type.supports.includes("body") &&
    !["attachment", "navigation", "template", "template-part"].includes(app.data.type.name) && post.saving === null && fresh(state);
  const list = usePatternList(patterns, eligible && ui.enableChoosePatternModal && !dismissed);
  const starters = list.list?.items.filter((pattern) => pattern.blockTypes?.includes("core/post-content") && pattern.content.blocks.length > 0) ?? [];
  useEffect(() => { if (!ui.enableChoosePatternModal) setDismissed(false); }, [ui.enableChoosePatternModal]);
  const close = () => {
    setDismissed(true);
    app.ui.set({ enableChoosePatternModal: showAgain });
  };
  const choose = (pattern: PatternInfo) => {
    if (!fresh()) { close(); return; }
    const nodes = patternNodes(codec, pattern);
    if (!nodes.length || !view.state.doc.type.validContent(Fragment.fromArray(nodes))) return;
    const before = view.state.doc;
    const transaction = closeHistory(view.state.tr).replaceWith(0, before.content.size, nodes);
    transaction.setSelection(NodeSelection.isSelectable(nodes[0]!) ? NodeSelection.create(transaction.doc, 0) : TextSelection.atStart(transaction.doc));
    view.dispatch(transaction.scrollIntoView());
    if (view.state.doc === before) {
      setError(sprintf(__("InserterLibrary.CannotBeInsertedHere"), pattern.title));
      return;
    }
    close();
    queueMicrotask(() => { if (!view.isDestroyed) view.focus(); });
  };
  // 订阅文档及文章状态后每次都重新判定，空白页面的默认段落不算已经开始写作。
  if (!eligible || dismissed || !ui.enableChoosePatternModal || ui.modal !== null || !starters.length) return null;
  return <Modal title={__("StarterPatterns.Choose")} size="fill" class="npe-starter-patterns" onClose={close}>
    <div class="npe-starter-patterns__list">
      <PatternGrid patterns={starters} service={patterns} codec={codec} onInsert={choose} label={__("StarterPatterns.Choose")} columns={2} />
    </div>
    {error && <p role="alert">{error}</p>}
    <label class="npe-starter-patterns__actions"><input type="checkbox" checked={showAgain} onChange={(event) => setShowAgain(event.currentTarget.checked)} />{__("StarterPatterns.AlwaysShow")}</label>
  </Modal>;
}

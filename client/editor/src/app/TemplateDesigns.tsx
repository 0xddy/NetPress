import { __, sprintf } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import type { Canvas } from "../canvas/create";
import { gridKeyDown } from "../inserter/BlockTypesList";
import { PatternGrid } from "../inserter/PatternsPanel";
import { replaceTemplateDesign } from "../patterns/commands";
import type { PatternInfo } from "../patterns/service";
import { Modal } from "./components/Modal";
import { useViewportMatch } from "./components/useViewportMatch";
import { useApp, usePost } from "./services";
import "./header/starter-patterns.css";

export function TemplateDesigns({ canvas, designs, label, columns, onSelect }: {
  readonly canvas: Canvas;
  readonly designs: readonly PatternInfo[];
  readonly label: string;
  readonly columns: 1 | 2;
  readonly onSelect: (pattern: PatternInfo) => void;
}) {
  return <div onKeyDown={(event) => gridKeyDown(event, event.currentTarget, null)}>
    <PatternGrid patterns={designs} service={canvas.patterns} codec={canvas.codec} onInsert={onSelect} label={label} columns={columns} />
  </div>;
}

/** 新模板已载入后，提供可预览的缺省正文和适用设计。 */
export function TemplateDesignStarter({ designs, fallbackTitle }: { readonly designs: readonly PatternInfo[]; readonly fallbackTitle: string }) {
  const app = useApp();
  const post = usePost(app.post);
  const canvas = app.store.canvas;
  const compact = useViewportMatch("(max-width: 782px)");
  const [dismissed, setDismissed] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [fallback] = useState<PatternInfo>(() => ({
    name: "fallback",
    title: fallbackTitle,
    description: null,
    categories: [],
    keywords: [],
    source: "theme",
    synced: false,
    id: null,
    content: post.record.body,
  }));
  if (dismissed) return null;

  const close = () => {
    setDismissed(true);
    requestAnimationFrame(() => { if (!canvas.view.isDestroyed) canvas.view.focus(); });
  };
  const select = (pattern: PatternInfo) => {
    const { view, codec } = canvas;
    const before = view.state.doc;
    if (pattern !== fallback && (!view.editable || !replaceTemplateDesign(codec, pattern)(view.state, view.dispatch) || view.state.doc === before)) {
      setError(sprintf(__("InserterLibrary.CannotBeInsertedHere"), pattern.title));
      return;
    }
    close();
  };
  const title = __("QueryStarter.ChooseAPattern");
  return <Modal title={title} size="fill" class="npe-starter-patterns" onClose={close}>
    <div class="npe-starter-patterns__list">
      <TemplateDesigns canvas={canvas} designs={[fallback, ...designs]} label={title} columns={compact ? 1 : 2} onSelect={select} />
    </div>
    {error && <p role="alert">{error}</p>}
  </Modal>;
}

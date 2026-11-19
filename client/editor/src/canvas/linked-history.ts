import { isHistoryTransaction, redo, undo } from "prosemirror-history";
import type { Node, Schema } from "prosemirror-model";
import type { Transaction } from "prosemirror-state";
import { Step, StepResult } from "prosemirror-transform";
import type { EditorView } from "prosemirror-view";
import { newId } from "../serialize/ids";

/** 同一次移动在两个历史栈中保留相同标识，正文步骤仍由 ProseMirror 映射。 */
class LinkStep extends Step {
  constructor(readonly id: string, readonly applied: boolean) { super(); }
  apply(doc: Node) { return StepResult.ok(doc); }
  invert() { return new LinkStep(this.id, !this.applied); }
  map() { return this; }
  toJSON() { return { stepType: "netpressPartMove", id: this.id, applied: this.applied }; }
  static override fromJSON(_schema: Schema, json: { id: string; applied: boolean }) {
    return new LinkStep(json.id, json.applied);
  }
}
Step.jsonID("netpressPartMove", LinkStep);

export interface LinkedMove {
  applied: boolean;
  saved: boolean;
}

interface Link extends LinkedMove {
  readonly views: readonly [EditorView, EditorView];
  readonly blocked: () => void;
  readonly changed: () => void;
}

const links = new WeakMap<EditorView, Map<string, Link>>();
const forwarding = new WeakSet<Transaction>();

function marker(transaction: Transaction) {
  return transaction.steps.find((step): step is LinkStep => step instanceof LinkStep);
}

export function linkMove(
  source: EditorView, remove: Transaction,
  target: EditorView, insert: Transaction,
  blocked: () => void, changed: () => void,
): LinkedMove | null {
  const id = newId();
  remove.step(new LinkStep(id, true));
  insert.step(new LinkStep(id, true));
  // 先让两个编辑器分别检查锁和结构，只有两份正文都能改变才派发。
  if (source.state.apply(remove).doc.eq(source.state.doc) ||
      target.state.apply(insert).doc.eq(target.state.doc)) return null;
  const link: Link = { views: [source, target], applied: true, saved: false, blocked, changed };
  for (const view of link.views) {
    const existing = links.get(view) ?? new Map<string, Link>();
    existing.set(id, link);
    links.set(view, existing);
  }
  target.dispatch(insert);
  source.dispatch(remove);
  return link;
}

/** 返回是否已处理历史事务；较新的修改需要先从另一端撤销。 */
export function dispatchLinkedHistory(view: EditorView, transaction: Transaction): boolean {
  if (!isHistoryTransaction(transaction) || forwarding.has(transaction)) return false;
  const step = marker(transaction);
  if (!step) return false;
  const link = links.get(view)?.get(step.id);
  if (!link) return false;
  const other = link.views[0] === view ? link.views[1] : link.views[0];
  let paired: Transaction | undefined;
  if (!other.isDestroyed) (step.applied ? redo : undo)(other.state, tr => { paired = tr; });
  const peer = paired && marker(paired);
  if (!paired || peer?.id !== step.id || peer.applied !== step.applied ||
      view.state.apply(transaction).doc.eq(view.state.doc) ||
      other.state.apply(paired).doc.eq(other.state.doc)) {
    link.blocked();
    return true;
  }
  forwarding.add(transaction);
  forwarding.add(paired);
  link.applied = step.applied;
  view.dispatch(transaction);
  other.dispatch(paired);
  link.changed();
  return true;
}

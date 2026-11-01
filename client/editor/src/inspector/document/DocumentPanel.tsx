/**
 * 检查器的「文档」标签：整篇的统计与大纲。点大纲一行就选中画布里那个标题。
 * 发布状态在页面右栏，这里不做。
 */
import { currentLocale, __, sprintf } from "@netpress/editor-sdk";
import { useMemo } from "preact/hooks";
import type { EditorState } from "prosemirror-state";
import { blockTarget, selectBlockAt } from "../../canvas/blocks";
import { useEditorState, type EditorStore } from "../../ui/store";
import { buildOutline, documentStats, outlineProblems, type OutlineItem } from "./outline";
import "./document.css";

export interface DocumentPanelProps {
  readonly store: EditorStore;
}

/** 当前区块落在哪个标题下（取它前面最近的那个标题）；在第一个标题之前给 -1。 */
function currentIndex(items: readonly OutlineItem[], state: EditorState): number {
  const target = blockTarget(state);
  if (!target) return -1;
  let found = -1;
  for (let i = 0; i < items.length; i++) {
    if (items[i]!.pos > target.pos) break;
    found = i;
  }
  return found;
}

function count(value: number): string {
  return value.toLocaleString(currentLocale());
}

/** 文档面板。 */
export function DocumentPanel(props: DocumentPanelProps) {
  const { store } = props;
  const view = store.canvas.view;
  const state = useEditorState(store);
  const codec = store.canvas.codec;

  const stats = useMemo(() => documentStats(state.doc, codec), [state.doc, codec]);
  const items = useMemo(() => buildOutline(state.doc), [state.doc]);
  const problems = useMemo(() => outlineProblems(items), [items]);
  const current = currentIndex(items, state);

  /** 选中那个标题并把焦点交回画布。 */
  const pick = (item: OutlineItem): void => {
    selectBlockAt(item.pos)(view.state, view.dispatch);
    view.focus();
  };

  return (
    <div class="npe-doc np-stack np-stack--sm">
      <details class="np-box npe-doc-group" open>
        <summary>
          {__("DocumentPanel.Statistics")}
          <span class="np-spacer" />
        </summary>
        <div class="np-box__body">
          <dl class="np-dl">
            <dt>{__("DocumentPanel.Words")}</dt>
            <dd class="np-num">{count(stats.words)}</dd>
            <dt>{__("DocumentPanel.Blocks")}</dt>
            <dd class="np-num">{count(stats.blocks)}</dd>
            <dt>{__("DocumentPanel.Characters")}</dt>
            <dd class="np-num">{count(stats.characters)}</dd>
            <dt>{__("DocumentPanel.ReadingTime")}</dt>
            <dd>
              {stats.readingMinutes === 0
                ? "—"
                : sprintf(__("DocumentPanel.AboutMin"), stats.readingMinutes)}
            </dd>
          </dl>
        </div>
      </details>

      <details class="np-box npe-doc-group" open>
        <summary>
          {__("ListViewPanel.Outline")}
          <span class="np-spacer" />
          {items.length > 0 && <span class="np-muted np-text-sm">{count(items.length)}</span>}
        </summary>
        <div class="np-box__body">
          {items.length === 0 ? (
            <div class="np-empty np-empty--compact">
              <p class="np-empty__text">{__("DocumentPanel.NoHeadingsYet")}</p>
            </div>
          ) : (
            <ul class="npe-doc-outline" aria-label={__("ListViewPanel.Outline")}>
              {items.map((item, index) => (
                <li
                  class="npe-doc-outline__item"
                  key={item.id ?? `${item.pos}`}
                  aria-level={item.level}
                >
                  <button
                    type="button"
                    class={`npe-doc-outline__row${index === current ? " is-current" : ""}`}
                    style={`--d: ${Math.max(0, item.level - 2)}`}
                    aria-current={index === current ? "true" : undefined}
                    onClick={() => pick(item)}
                  >
                    <span class="npe-doc-outline__level">{`H${item.level}`}</span>
                    <span
                      class={`npe-doc-outline__text${item.text === "" ? " np-muted" : ""}`}
                      title={item.text}
                    >
                      {item.text === "" ? __("DocumentPanel.EmptyHeading") : item.text}
                    </span>
                  </button>
                </li>
              ))}
            </ul>
          )}
          {problems.map((problem) => (
            <p class="np-help npe-doc-outline__hint" key={problem}>
              {problem}
            </p>
          ))}
        </div>
      </details>
    </div>
  );
}

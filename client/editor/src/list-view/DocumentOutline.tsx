/**
 * 文档概览的「大纲」页签（照 WordPress 的 ListViewOutline + DocumentOutline）：
 * 上面是字符数 / 字数 / 阅读时间，下面是标题大纲——每项前面按级别画破折号，
 * 级别用灰底小标签（有问题的黄底），空标题与级别跳跃像 WP 那样在后面补一行说明；点一项选中画布里的标题。
 */
import { currentLocale, __ } from "@netpress/editor-sdk";
import { Fragment } from "preact";
import { selectBlockAt } from "../canvas/blocks";
import { useEditorState, type EditorStore } from "../ui/store";
import { outlineEntries, outlineStats, readingTimeText } from "./outline";
import "./list-view.css";

/** 大纲页签。 */
export function DocumentOutline({ store }: { readonly store: EditorStore }) {
  const state = useEditorState(store);
  const view = store.canvas.view;
  const stats = outlineStats(state.doc);
  const entries = outlineEntries(state.doc);
  const number = (value: number): string => value.toLocaleString(currentLocale());
  return (
    <div class="npe-lvo">
      <div class="npe-lvo__stats">
        <div class="npe-lvo__stat">
          <span>{__("DocumentOutline.Characters")}</span>
          <span>{number(stats.characters)}</span>
        </div>
        <div class="npe-lvo__stat">
          <span>{__("DocumentOutline.Words")}</span>
          <span>{number(stats.words)}</span>
        </div>
        <div class="npe-lvo__stat">
          <span>{__("DocumentOutline.ReadingTime")}</span>
          <span>{readingTimeText(stats.minutes)}</span>
        </div>
      </div>
      {entries.length === 0 ? (
        <p class="npe-lvo__none">
          {__("DocumentOutline.TheDocumentSHeadingStructureAppearsHereAlongWithIssues")}
        </p>
      ) : (
        <ul class="npe-lvo__list">
          {entries.map((entry) => (
            <li
              key={entry.pos}
              class={`npe-lvo__item ${entry.valid ? "" : "is-invalid"}`}
              data-level={entry.level}
            >
              <button
                type="button"
                class="npe-lvo__button"
                onClick={() => {
                  selectBlockAt(entry.pos)(view.state, view.dispatch);
                  view.focus();
                }}
              >
                <span class="npe-lvo__dash" aria-hidden="true" />
                <strong class="npe-lvo__level">{`H${entry.level}`}</strong>
                <span class={`npe-lvo__text ${entry.empty ? "is-empty" : ""}`}>
                  {entry.empty ? <em>{__("DocumentPanel.EmptyHeading")}</em> : entry.text}
                  {entry.incorrectLevel && (
                    <Fragment>
                      <br />
                      <em>{__("DocumentOutline.IncorrectHeadingLevel")}</em>
                    </Fragment>
                  )}
                  {entry.multipleH1 && (
                    <Fragment>
                      <br />
                      <em>{__("DocumentOutline.MultipleH1HeadingsAreNotRecommended")}</em>
                    </Fragment>
                  )}
                </span>
              </button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

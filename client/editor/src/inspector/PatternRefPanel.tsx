/** 同步样板侧栏；列表外的原件通过编辑上下文识别，确认分离时重新读取。 */
import { __ } from "@netpress/editor-sdk";
import { useContext } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { Button } from "../app/components/Button";
import { RelatedEditorContext, relatedEditorUrl } from "../app/related-editor";
import { QuerySection } from "./query/QueryPanel";
import { patternEditUrl } from "../patterns/service";
import { usePatternInfo } from "../patterns/reference-info";
import type { EditorStore } from "../ui/store";

export function PatternRefPanel({ store, node, prefix }: {
  readonly store: EditorStore; readonly node: Node;
  readonly prefix: string;
}) {
  const ref: unknown = node.attrs.ref;
  const pattern = usePatternInfo(store, typeof ref === "number" ? ref : 0);
  const openEditor = useContext(RelatedEditorContext);
  const edit = pattern?.canEdit === true && typeof ref === "number" ? relatedEditorUrl(patternEditUrl(ref)) : null;
  return <QuerySection menu={[]} title={__("Cover.Settings")}>
    <p id={`${prefix}-pattern-name`}>{pattern?.title ?? __("PatternsPanel.Synced")}</p>
    {edit && openEditor && <Button variant="link" onClick={event => openEditor(edit, event.currentTarget)}>{__("Segments.EditOriginalPattern")}</Button>}
  </QuerySection>;
}

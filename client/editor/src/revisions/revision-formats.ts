import type { Mark, Node as ProseMirrorNode } from "prosemirror-model";
import type { TextSegment } from "./diff";

/** 未改文字的格式变化。 */
export type RevisionFormat = "added" | "removed" | "changed";

/** 新文字中的 UTF-16 左闭右开区间。 */
export interface RevisionFormatRange {
  readonly start: number;
  readonly end: number;
  readonly kind: RevisionFormat;
}

interface TextRun {
  readonly end: number;
  readonly marks: readonly Mark[];
}

/** 以连续文字的长度计偏移，跳过 ProseMirror 的结构位置。 */
function textRuns(node: ProseMirrorNode): { text: string; runs: TextRun[] } {
  const chunks: string[] = [];
  const runs: TextRun[] = [];
  let end = 0;
  const append = (child: ProseMirrorNode): void => {
    if (!child.text) return;
    chunks.push(child.text);
    end += child.text.length;
    runs.push({ end, marks: child.marks });
  };
  if (node.isText) append(node);
  else node.descendants(append);
  return { text: chunks.join(""), runs };
}

function formatChange(before: readonly Mark[], after: readonly Mark[]): RevisionFormat | undefined {
  const removed = before.some((mark) => !after.some((candidate) => mark.eq(candidate)));
  const added = after.some((mark) => !before.some((candidate) => mark.eq(candidate)));
  if (added && removed) return "changed";
  if (added) return "added";
  if (removed) return "removed";
  return undefined;
}

/** 沿文本 diff 对齐两边的格式，只在原样文字上记录变化。 */
export function revisionFormats(
  before: ProseMirrorNode | undefined,
  after: ProseMirrorNode | undefined,
  segments: readonly TextSegment[],
): readonly RevisionFormatRange[] {
  if (!before || !after) return [];

  const previous = textRuns(before);
  const current = textRuns(after);
  const previousText = segments.filter((segment) => segment.kind !== "ins").map((segment) => segment.text).join("");
  const currentText = segments.filter((segment) => segment.kind !== "del").map((segment) => segment.text).join("");
  if (previous.text !== previousText || current.text !== currentText) return [];

  const ranges: RevisionFormatRange[] = [];
  let beforeOffset = 0;
  let afterOffset = 0;
  let beforeIndex = 0;
  let afterIndex = 0;
  for (const segment of segments) {
    const length = segment.text.length;
    if (segment.kind === "del") {
      beforeOffset += length;
      continue;
    }
    if (segment.kind === "ins") {
      afterOffset += length;
      continue;
    }

    const segmentEnd = afterOffset + length;
    while (afterOffset < segmentEnd) {
      while (previous.runs[beforeIndex]!.end <= beforeOffset) beforeIndex++;
      while (current.runs[afterIndex]!.end <= afterOffset) afterIndex++;
      const beforeRun = previous.runs[beforeIndex]!;
      const afterRun = current.runs[afterIndex]!;
      const end = Math.min(segmentEnd, afterRun.end, afterOffset + (beforeRun.end - beforeOffset));
      const kind = formatChange(beforeRun.marks, afterRun.marks);
      if (kind) {
        const last = ranges[ranges.length - 1];
        if (last?.kind === kind && last.end === afterOffset) {
          ranges[ranges.length - 1] = { start: last.start, end, kind };
        } else {
          ranges.push({ start: afterOffset, end, kind });
        }
      }
      beforeOffset += end - afterOffset;
      afterOffset = end;
    }
  }
  return ranges;
}

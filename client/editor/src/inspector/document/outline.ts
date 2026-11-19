/**
 * 检查器「文档」标签的纯计算：大纲、统计、大纲提示。不碰 DOM、不改文档，所以好测。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { nodeName } from "../../schema/schema";
import type { Codec } from "../../serialize/json";
import { countWords } from "../../ui/words";

/** 标题节点名。 */
const HEADING = nodeName("core/heading");

/** 大纲里的一个标题。 */
export interface OutlineItem {
  /** 节点前的位置（selectBlockAt 用它）。 */
  readonly pos: number;
  /** 级别 1–6。 */
  readonly level: number;
  /** 标题文字（可能是空串，界面上显示「（空标题）」）。 */
  readonly text: string;
  readonly id: string | null;
}

function levelOf(node: Node): number {
  const level = node.attrs.level;
  return typeof level === "number" ? Math.min(6, Math.max(1, Math.round(level))) : 2;
}

/** 整篇的大纲：所有标题（含嵌套在分组 / 栏里的），按文档顺序。 */
export function buildOutline(doc: Node): OutlineItem[] {
  const items: OutlineItem[] = [];
  doc.descendants((node, pos) => {
    if (!node.isBlock) return false;
    if (node.type.name !== HEADING) return true;
    items.push({
      pos,
      level: levelOf(node),
      text: node.textContent,
      id: typeof node.attrs.id === "string" ? node.attrs.id : null,
    });
    // 标题里只有行内内容，不用再往下走
    return false;
  });
  return items;
}

/** 文档统计。 */
export interface DocumentStats {
  readonly words: number;
  /** 顶层区块数。 */
  readonly blocks: number;
  readonly characters: number;
  /** 预计阅读时间（分钟）；空文档是 0。 */
  readonly readingMinutes: number;
}

/** 每分钟读多少字。 */
const PER_MINUTE = 400;

/**
 * 字数 / 区块数 / 字符数 / 预计阅读时间。
 * codec 这一期用不上（统计只看文字与顶层孩子），留在签名里是因为以后要按区块定义算
 * （原子区块的属性文字也该计入字数），那时不必改调用方。
 */
export function documentStats(doc: Node, _codec: Codec): DocumentStats {
  const text = doc.textContent;
  const words = countWords(text);
  return {
    words,
    blocks: doc.childCount,
    characters: text.length,
    readingMinutes: words === 0 ? 0 : Math.max(1, Math.ceil(words / PER_MINUTE)),
  };
}

/** 大纲上的提示（没有标题、第一个不是 H2、级别跳跃）；没问题给空数组。 */
export function outlineProblems(items: readonly OutlineItem[]): string[] {
  const first = items[0];
  if (!first) return [__("Outline.NoHeadingsYetAddHeadingsToMakeNavigationEasier")];
  const problems: string[] = [];
  // H1 是文章标题，正文从 H2 起
  if (first.level !== 2) problems.push(__("Outline.UseH2ForTheFirstHeadingH1IsReservedFor"));
  for (let i = 1; i < items.length; i++) {
    const previous = items[i - 1]!;
    const current = items[i]!;
    if (current.level > previous.level + 1) {
      problems.push(
        sprintf(__("Outline.HeadingLevelSkippedHIsFollowedByH"), previous.level, current.level),
      );
      break;
    }
  }
  return problems;
}

/**
 * 文档概览「大纲」页签的纯计算（照 WordPress 的 ListViewOutline + DocumentOutline）：
 * 字符数 / 字数 / 阅读时间，与带提示的标题大纲——级别比上一个标题跳了不止一级算「错误的标题级别」，
 * 有两个以上 H1 时每个 H1 都提示；空标题显示「（空标题）」。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { buildOutline, type OutlineItem } from "../inspector/document/outline";
import { countWords } from "../ui/words";

/** 每分钟读多少字（同 WP 的 AVERAGE_READING_RATE）。 */
export const READING_RATE = 189;

/** 大纲上面的三个数。 */
export interface OutlineStats {
  /** 字符数（含空格）。 */
  readonly characters: number;
  /** 字数（中文按字、英文按词）。 */
  readonly words: number;
  /** 阅读时间（分钟，四舍五入；0 显示「< 1 分钟」）。 */
  readonly minutes: number;
}

/** 正文的统计。 */
export function outlineStats(doc: Node): OutlineStats {
  const text = doc.textContent;
  const words = countWords(text);
  return {
    characters: Array.from(text).length,
    words,
    minutes: Math.round(words / READING_RATE),
  };
}

/** 阅读时间的文字：「< 1 分钟」「3 分钟」。 */
export function readingTimeText(minutes: number): string {
  return minutes < 1 ? __("Outline.Minute") : sprintf(__("Time.MinuteCount"), minutes);
}

/** 大纲里的一项。 */
export interface OutlineEntry extends OutlineItem {
  /** 空标题。 */
  readonly empty: boolean;
  /** 级别跳了。 */
  readonly incorrectLevel: boolean;
  /** 有多个 H1 时的 H1。 */
  readonly multipleH1: boolean;
  /** 没问题（级别标记用灰底，否则黄底）。 */
  readonly valid: boolean;
}

/** 带提示的大纲。 */
export function outlineEntries(doc: Node): OutlineEntry[] {
  const items = buildOutline(doc);
  const h1 = items.filter((item) => item.level === 1).length;
  let previous = 1;
  return items.map((item) => {
    const empty = item.text.trim() === "";
    const incorrectLevel = item.level > previous + 1;
    const multipleH1 = item.level === 1 && h1 > 1;
    previous = item.level;
    return {
      ...item,
      empty,
      incorrectLevel,
      multipleH1,
      valid: !empty && !incorrectLevel && !multipleH1,
    };
  });
}

/**
 * 修订的区块级对比（E8、38 第 9 周）：两棵区块树按 id 对齐，算出每个区块是「无变化 / 改动 / 新增 / 删除 / 移动」，
 * 文本区块里再做字级 diff（中文按字、拉丁按词）。不新增接口，全在前端算；标题 / 摘要也用这里的 diffText。
 *
 * 【契约】下面的类型与签名是界面（RevisionsApp.tsx）依赖的；实现与测试见任务卡（叶子任务）。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { Block, BlockTree } from "@netpress/editor-sdk";
import type { BlockDefinition } from "../schema/definitions";
import { contentAttribute } from "../schema/definitions";
import { supportAttributes } from "../schema/supports";

/** 一个区块在两棵树之间的变化。 */
export type ChangeKind = "same" | "changed" | "added" | "removed" | "moved";

/** 文本 diff 的一段：same 原样、ins 新增、del 删除。 */
export interface TextSegment {
  readonly kind: "same" | "ins" | "del";
  readonly text: string;
}

/** 一个属性的变化。 */
export interface AttrChange {
  readonly name: string;
  /** 显示名（定义里的 title，没有就是属性名）。 */
  readonly label: string;
  readonly before: unknown;
  readonly after: unknown;
  /** 两边都是字符串时的字级 diff（富文本先去掉标签）。 */
  readonly text?: readonly TextSegment[] | undefined;
}

/** 对比表的一行：一个区块。 */
export interface BlockRow {
  readonly kind: ChangeKind;
  readonly id: string;
  readonly type: string;
  /** 区块的显示名（定义的 title；未知类型用类型名）。 */
  readonly title: string;
  /** 嵌套深度（顶层 0）。 */
  readonly depth: number;
  /** 在旧 / 新树里的顶层序号（从 1 数；没有为 null）。 */
  readonly indexBefore: number | null;
  readonly indexAfter: number | null;
  /** 区块的文字摘要（内容属性去标签，截到 120 字；没有文字的用属性拼，如「图片 · 替代文本」）。 */
  readonly summary: string;
  /** 内容属性（text / caption）改了时的字级 diff；新增 / 删除整段算 ins / del。 */
  readonly text?: readonly TextSegment[] | undefined;
  /** 其他属性的变化（内容属性除外；supports 的隐含属性也算）。 */
  readonly attrs: readonly AttrChange[];
  /** 移动：从第几个到第几个（只在 kind = moved 时有）。 */
  readonly moved?: { readonly from: number; readonly to: number } | undefined;
}

/** 整棵树的对比结果。 */
export interface TreeDiff {
  /** 按新树的顺序排，删除的行插在它原来的位置附近（紧跟它在旧树里的前一个仍存在的区块之后）。 */
  readonly rows: readonly BlockRow[];
  readonly changed: number;
  readonly added: number;
  readonly removed: number;
  readonly moved: number;
}

/** 摘要最多这么多个字。 */
const SUMMARY = 120;

/** 字级 diff 的单位上限：两边加起来超过这个数就退化成整段替换，免得 O(n·m) 的表把浏览器拖死。 */
const DIFF_LIMIT = 4000;

/**
 * 对齐后留下的 same 不到这个比例，就当这句是重写了：整段删 + 整段增。
 * 不然「秦岭秋色」改成「秋天的秦岭……」会因为偶然撞上一两个字而碎成一地（E8 是整句换的样子）。
 */
const SAME_RATIO = 0.3;

/** supports 的隐含属性没有 schema，显示名在这里（定义里有 title 的优先用 title）。 */
const SUPPORT_LABELS: Readonly<Record<string, string>> = {
  get align() {
    return __("Announce.Alignment");
  },
  get backgroundColor() {
    return __("Diff.BackgroundColor");
  },
  get textColor() {
    return __("Colorcontrol.TextColor");
  },
  get padding() {
    return __("Announce.Padding");
  },
  get marginTop() {
    return __("Announce.TopMargin");
  },
  get marginBottom() {
    return __("Announce.BottomMargin");
  },
  get anchor() {
    return __("Diff.Anchor");
  },
  get className() {
    return __("Diff.CustomClasses");
  },
  get style() {
    return __("Announce.Style");
  },
};

/**
 * 一个「词」里的字符：数字、拉丁字母（含带音符的与扩展区）、希腊与西里尔字母，连续的算一个单位。
 * 单独的组合音符（NFD 分解出来的那种）不算，它自己是一个单位——拼回去的文字还是对的。
 */
const WORD_CHAR = /[0-9A-Za-zÀ-ʯͰ-ԯ]/;

const SPACE = /\s/;

/**
 * 分词：字母与数字连成一个单位，其他字符（按码点）一个一个来——
 * 中日韩于是按单字对齐，空白与标点各算一个单位，英文不会在词中间断开。
 */
function tokenize(text: string): readonly string[] {
  const tokens: string[] = [];
  let word = "";
  for (const char of text) {
    if (!SPACE.test(char) && WORD_CHAR.test(char)) {
      word += char;
      continue;
    }
    if (word !== "") {
      tokens.push(word);
      word = "";
    }
    tokens.push(char);
  }
  if (word !== "") tokens.push(word);
  return tokens;
}

/** 相邻同类的段合并，空段丢掉。 */
function merge(segments: readonly TextSegment[]): readonly TextSegment[] {
  const out: TextSegment[] = [];
  for (const segment of segments) {
    if (segment.text === "") continue;
    const last = out[out.length - 1];
    if (last && last.kind === segment.kind) {
      out[out.length - 1] = { kind: last.kind, text: last.text + segment.text };
    } else {
      out.push(segment);
    }
  }
  return out;
}

/**
 * LCS 对齐两串单位，边走边吐段：同一处既删又增时先删后增（E8 的 `<del>…</del><ins>…</ins>`）。
 * dp 存的是后缀的 LCS 长度，时间与空间都是 O(n·m)，规模由调用方掐住。
 */
function align(before: readonly string[], after: readonly string[], out: TextSegment[]): void {
  const n = before.length;
  const m = after.length;
  const width = m + 1;
  const dp = new Int32Array((n + 1) * width);
  for (let i = n - 1; i >= 0; i--) {
    for (let j = m - 1; j >= 0; j--) {
      dp[i * width + j] =
        before[i] === after[j]
          ? dp[(i + 1) * width + j + 1]! + 1
          : Math.max(dp[(i + 1) * width + j]!, dp[i * width + j + 1]!);
    }
  }
  let i = 0;
  let j = 0;
  while (i < n && j < m) {
    if (before[i] === after[j]) {
      out.push({ kind: "same", text: before[i]! });
      i++;
      j++;
    } else if (dp[(i + 1) * width + j]! >= dp[i * width + j + 1]!) {
      out.push({ kind: "del", text: before[i]! });
      i++;
    } else {
      out.push({ kind: "ins", text: after[j]! });
      j++;
    }
  }
  while (i < n) out.push({ kind: "del", text: before[i++]! });
  while (j < m) out.push({ kind: "ins", text: after[j++]! });
}

/**
 * 字级 diff：中文 / 日文 / 韩文按单字，拉丁字母与数字按词（连续的字母数字算一个词），空白与标点各算一个单位；
 * 用 LCS 对齐，输出的段合并相邻同类，`same` 段原样保留空白。两边都空给空数组。
 */
export function diffText(before: string, after: string): readonly TextSegment[] {
  if (before === after) return before === "" ? [] : [{ kind: "same", text: before }];
  const a = tokenize(before);
  const b = tokenize(after);
  // 公共的头尾先摘掉：长文只改中间一句时，进 DP 的就只剩改动那一段
  let head = 0;
  while (head < a.length && head < b.length && a[head] === b[head]) head++;
  let tail = 0;
  while (
    tail < a.length - head &&
    tail < b.length - head &&
    a[a.length - 1 - tail] === b[b.length - 1 - tail]
  ) {
    tail++;
  }
  const middleBefore = a.slice(head, a.length - tail);
  const middleAfter = b.slice(head, b.length - tail);
  const from = middleBefore.join("");
  const to = middleAfter.join("");
  const out: TextSegment[] = [{ kind: "same", text: a.slice(0, head).join("") }];
  const whole = (): void => {
    out.push({ kind: "del", text: from });
    out.push({ kind: "ins", text: to });
  };
  if (middleBefore.length + middleAfter.length > DIFF_LIMIT) {
    whole(); // 太长：不逐字对齐了
  } else {
    const middle: TextSegment[] = [];
    align(middleBefore, middleAfter, middle);
    const kept = middle.reduce((n, s) => (s.kind === "same" ? n + s.text.length : n), 0);
    const longest = Math.max(from.length, to.length);
    if (longest > 0 && kept / longest < SAME_RATIO) whole();
    else out.push(...middle);
  }
  out.push({ kind: "same", text: tail === 0 ? "" : a.slice(a.length - tail).join("") });
  return merge(out);
}

/** 去掉富文本里的标签（`<br>` 换成换行），给摘要与 diff 用。 */
export function plainText(html: string): string {
  return html.replace(/<br\s*\/?>/gi, "\n").replace(/<[^>]+>/g, "");
}

/** 区块的属性（没有属性时当空的）。 */
type Attrs = Readonly<Record<string, unknown>>;

function attrsOf(block: Block): Attrs {
  return block.attrs ?? {};
}

/** 值的稳定序列化：对象按 key 排序，undefined 与 null 一样当没有。 */
function stable(value: unknown): string {
  if (value === undefined || value === null) return "null";
  if (Array.isArray(value)) return `[${value.map(stable).join(",")}]`;
  if (typeof value === "object") {
    const record = value as Attrs;
    const parts = Object.keys(record)
      .filter((key) => record[key] !== undefined)
      .sort()
      .map((key) => `${JSON.stringify(key)}:${stable(record[key])}`);
    return `{${parts.join(",")}}`;
  }
  return JSON.stringify(value) ?? "null";
}

/** 区块自己的指纹：类型、v 与属性（id 不算）。 */
function selfKey(block: Block): string {
  return `${block.type}|${block.v ?? 1}|${stable(attrsOf(block))}`;
}

/** 区块连子树的指纹（判断「内容一点没变」用它）。 */
function deepKey(block: Block): string {
  return `${selfKey(block)}[${(block.children ?? []).map(deepKey).join(",")}]`;
}

/** 对齐用的键：有 id 按 id，没有 id 退回「父里的序号 + 类型」（一边有一边没有就对不上，算删 + 增）。 */
function alignKey(block: Block, index: number): string {
  return block.id ? `#${block.id}` : `@${index}:${block.type}`;
}

/**
 * 最长递增子序列里的位置：输入是「新树里第 k 个配对对应的旧序号」，返回留在原位的那些 k。
 * 不在里面的才有资格算「移动」——删掉一个块不会让它后面的全都变成移动。
 */
function stablePositions(sequence: readonly number[]): ReadonlySet<number> {
  const tails: number[] = [];
  const previous = new Array<number>(sequence.length).fill(-1);
  for (let i = 0; i < sequence.length; i++) {
    const value = sequence[i]!;
    let low = 0;
    let high = tails.length;
    while (low < high) {
      const mid = (low + high) >> 1;
      if (sequence[tails[mid]!]! < value) low = mid + 1;
      else high = mid;
    }
    previous[i] = low > 0 ? tails[low - 1]! : -1;
    tails[low] = i;
  }
  const picked = new Set<number>();
  let at = tails.length > 0 ? tails[tails.length - 1]! : -1;
  while (at >= 0) {
    picked.add(at);
    at = previous[at]!;
  }
  return picked;
}

/** 内容属性名（没有定义的区块按 `text` 猜；没有内容属性给空串）。 */
function contentName(definition: BlockDefinition | undefined): string {
  return definition ? (contentAttribute(definition.content) ?? "") : "text";
}

/** 源码里的标签和实体也是修订内容，只有富文本才按 HTML 提取文字。 */
function revisionText(
  definition: BlockDefinition | undefined,
  name: string,
  value: string,
): string {
  return definition?.attributes[name]?.plain ? value : plainText(value);
}

/** 当字符串看：没有与 null 都当空串，别的类型（数字、数组）不算文字。 */
function asText(value: unknown): string | null {
  if (typeof value === "string") return value;
  return value === undefined || value === null ? "" : null;
}

/** 属性的显示名：定义里的 title、隐含属性的名字，都没有就用属性名。 */
function attrLabel(definition: BlockDefinition | undefined, name: string): string {
  return definition?.attributes[name]?.title ?? SUPPORT_LABELS[name] ?? name;
}

/**
 * 要比的属性名：定义里的、supports 的隐含属性，再加上数据里多出来的（排序）；
 * `skip` 是已经做了字级 diff 的内容属性。
 */
function attrNames(
  definition: BlockDefinition | undefined,
  before: Attrs,
  after: Attrs,
  skip: string,
): readonly string[] {
  const names: string[] = [];
  const seen = new Set<string>();
  const add = (name: string): void => {
    if (name === skip || seen.has(name)) return;
    seen.add(name);
    names.push(name);
  };
  if (definition) {
    for (const name of Object.keys(definition.attributes)) add(name);
    for (const name of supportAttributes(definition)) add(name);
  }
  for (const name of [...Object.keys(before), ...Object.keys(after)].sort()) add(name);
  return names;
}

/** 逐个属性比，变了的给一行；两边都是字符串的顺带给字级 diff。 */
function attrChanges(
  definition: BlockDefinition | undefined,
  before: Attrs,
  after: Attrs,
  skip: string,
): readonly AttrChange[] {
  const changes: AttrChange[] = [];
  for (const name of attrNames(definition, before, after, skip)) {
    const from = before[name];
    const to = after[name];
    if (stable(from) === stable(to)) continue;
    changes.push({
      name,
      label: attrLabel(definition, name),
      before: from,
      after: to,
      text:
        typeof from === "string" && typeof to === "string"
          ? diffText(plainText(from), plainText(to))
          : undefined,
    });
  }
  return changes;
}

/** 攒行用的上下文。 */
interface Context {
  readonly definitions: ReadonlyMap<string, BlockDefinition>;
  readonly rows: BlockRow[];
}

/** 没有 id 时拿路径（「3.2」= 第 3 个顶层块的第 2 个孩子）顶一下，界面要一个稳定的 key。 */
function rowId(block: Block, path: string): string {
  return block.id ? block.id : `@${path}`;
}

function childPath(path: string, index: number): string {
  return path === "" ? `${index + 1}` : `${path}.${index + 1}`;
}

/** 只在一边的区块：整段算 ins / del，属性不列（整块都是新的 / 没了）。 */
function emitSide(
  context: Context,
  block: Block,
  kind: "added" | "removed",
  path: string,
  depth: number,
  index: number,
  top: boolean,
): void {
  const definition = context.definitions.get(block.type);
  const name = contentName(definition);
  const content = name === "" ? null : asText(attrsOf(block)[name]);
  const whole = content === null ? "" : revisionText(definition, name, content);
  const order = top ? index + 1 : null;
  context.rows.push({
    kind,
    id: rowId(block, path),
    type: block.type,
    title: definition?.title ?? block.type,
    depth,
    indexBefore: kind === "removed" ? order : null,
    indexAfter: kind === "added" ? order : null,
    summary: blockSummary(block, context.definitions),
    text: whole === "" ? undefined : [{ kind: kind === "added" ? "ins" : "del", text: whole }],
    attrs: [],
  });
  const children = block.children ?? [];
  for (let i = 0; i < children.length; i++) {
    emitSide(context, children[i]!, kind, childPath(path, i), depth + 1, i, false);
  }
}

/** 两边都有的区块：自己的 kind 只看自己的属性，子树的变化留给子行。 */
function emitPair(
  context: Context,
  before: Block,
  after: Block,
  path: string,
  depth: number,
  indexBefore: number,
  indexAfter: number,
  top: boolean,
  moved: boolean,
): void {
  const definition = context.definitions.get(after.type);
  const beforeAttrs = attrsOf(before);
  const afterAttrs = attrsOf(after);
  const same = selfKey(before) === selfKey(after);
  let text: readonly TextSegment[] | undefined;
  let skip = "";
  if (!same) {
    const name = contentName(definition);
    if (name !== "") {
      const from = asText(beforeAttrs[name]);
      const to = asText(afterAttrs[name]);
      // 内容属性两边都是文字才做字级 diff，否则它跟别的属性一样列一行
      if (from !== null && to !== null) {
        skip = name;
        if (from !== to)
          text = diffText(revisionText(definition, name, from), revisionText(definition, name, to));
      }
    }
  }
  context.rows.push({
    kind: same ? (moved ? "moved" : "same") : "changed",
    id: rowId(after, path),
    type: after.type,
    title: definition?.title ?? after.type,
    depth,
    indexBefore: top ? indexBefore + 1 : null,
    indexAfter: top ? indexAfter + 1 : null,
    summary: blockSummary(after, context.definitions),
    text,
    attrs: same ? [] : attrChanges(definition, beforeAttrs, afterAttrs, skip),
    moved: moved ? { from: indexBefore + 1, to: indexAfter + 1 } : undefined,
  });
  diffLevel(context, before.children ?? [], after.children ?? [], path, depth + 1, false);
}

/** 一层（顶层，或某个父区块的孩子）的对齐与出行。 */
function diffLevel(
  context: Context,
  before: readonly Block[],
  after: readonly Block[],
  path: string,
  depth: number,
  top: boolean,
): void {
  // 按键找配对：同一个键出现多次（坏数据里重复 id）就按先后挨个用掉
  const pool = new Map<string, number[]>();
  for (let i = 0; i < before.length; i++) {
    const key = alignKey(before[i]!, i);
    const taken = pool.get(key);
    if (taken) taken.push(i);
    else pool.set(key, [i]);
  }
  const matched = after.map((block, index) => {
    const taken = pool.get(alignKey(block, index));
    const at = taken?.shift();
    return at === undefined ? null : at;
  });
  const paired = new Set<number>(matched.filter((at): at is number => at !== null));

  // 没动的最大子序列：其余配对里「内容一点没变」的才算移动
  const places: number[] = [];
  const order: number[] = [];
  for (let j = 0; j < matched.length; j++) {
    const at = matched[j]!;
    if (at !== null) {
      places.push(j);
      order.push(at);
    }
  }
  const stayed = stablePositions(order);
  const moved = new Set<number>();
  if (top) {
    for (let k = 0; k < places.length; k++) {
      const j = places[k]!;
      const i = order[k]!;
      if (!stayed.has(k) && deepKey(before[i]!) === deepKey(after[j]!)) moved.add(j);
    }
  }

  // 删掉的块挂在它前一个还在的块后面，前面的都没了就提到最前
  const first: number[] = [];
  const trailing = new Map<number, number[]>();
  let anchor = -1;
  for (let i = 0; i < before.length; i++) {
    if (paired.has(i)) {
      anchor = i;
      continue;
    }
    if (anchor === -1) {
      first.push(i);
      continue;
    }
    const list = trailing.get(anchor);
    if (list) list.push(i);
    else trailing.set(anchor, [i]);
  }

  for (const i of first) {
    emitSide(context, before[i]!, "removed", childPath(path, i), depth, i, top);
  }
  for (let j = 0; j < after.length; j++) {
    const i = matched[j]!;
    if (i === null) {
      emitSide(context, after[j]!, "added", childPath(path, j), depth, j, top);
      continue;
    }
    emitPair(context, before[i]!, after[j]!, childPath(path, j), depth, i, j, top, moved.has(j));
    for (const gone of trailing.get(i) ?? []) {
      emitSide(context, before[gone]!, "removed", childPath(path, gone), depth, gone, top);
    }
  }
}

/**
 * 两棵树按 id 对齐：
 * - 两边都有、内容相同（属性与子树逐字节相同）→ same；顶层序号变了而内容没变 → moved；
 * - 两边都有、内容不同 → changed（顺序也变了仍记 changed，moved 只给内容没变的）；
 * - 只在新树 → added；只在旧树 → removed。
 * 子区块（列表项、栏、按钮）作为子行跟在父行后面（depth + 1），同样按 id 对齐；父行的 kind 只看它自己的属性，
 * 子树里的变化体现在子行上。没有 id 的区块按「类型 + 在父里的序号」临时对齐。
 */
export function diffTrees(
  before: BlockTree,
  after: BlockTree,
  definitions: ReadonlyMap<string, BlockDefinition>,
): TreeDiff {
  const context: Context = { definitions, rows: [] };
  diffLevel(context, before.blocks, after.blocks, "", 0, true);
  let changed = 0;
  let added = 0;
  let removed = 0;
  let moved = 0;
  for (const row of context.rows) {
    if (row.kind === "changed") changed++;
    else if (row.kind === "added") added++;
    else if (row.kind === "removed") removed++;
    else if (row.kind === "moved") moved++;
  }
  return { rows: context.rows, changed, added, removed, moved };
}

function oneLine(value: string): string {
  return value.replace(/\s+/g, " ").trim();
}

function clamp(value: string): string {
  const chars = Array.from(value);
  return chars.length > SUMMARY ? `${chars.slice(0, SUMMARY).join("")}…` : value;
}

function str(value: unknown): string {
  return typeof value === "string" ? value : "";
}

/** 地址里的文件名（取不出来就用整个地址）。 */
function fileName(url: string): string {
  const path = url.split(/[?#]/)[0] ?? "";
  const file =
    path
      .split("/")
      .filter((part) => part !== "")
      .pop() ?? "";
  return file === "" ? url : file;
}

/** 表格一行里有几格（`{ cells: [...] }`，也认光是数组的旧数据）。 */
function cellCount(row: unknown): number {
  if (Array.isArray(row)) return row.length;
  if (row !== null && typeof row === "object") {
    const cells = (row as Attrs).cells;
    if (Array.isArray(cells)) return cells.length;
  }
  return 0;
}

/** 没有文字的区块拿什么顶：表格的行列数、替代文本、说明、地址、文件名、图集的张数。 */
function keyAttr(type: string, attrs: Attrs): string {
  if (type === "core/table") {
    const rows: readonly unknown[] = Array.isArray(attrs.rows) ? attrs.rows : [];
    if (rows.length > 0) {
      const columns = rows.reduce<number>((most, row) => Math.max(most, cellCount(row)), 0);
      return sprintf(__("Diff.RowsColumns"), rows.length, columns);
    }
  }
  const alt = oneLine(str(attrs.alt));
  if (alt !== "") return clamp(alt);
  const caption = oneLine(plainText(str(attrs.caption)));
  if (caption !== "") return clamp(caption);
  const url = oneLine(str(attrs.url));
  if (url !== "") return clamp(url);
  const src = oneLine(str(attrs.src));
  if (src !== "") return clamp(fileName(src));
  const items: readonly unknown[] = Array.isArray(attrs.items) ? attrs.items : [];
  return items.length > 0 ? sprintf(__("Diff.Images"), items.length) : "";
}

/** 区块的文字摘要（给界面与测试用；实现同 BlockRow.summary 的规则）。 */
export function blockSummary(
  block: Block,
  definitions: ReadonlyMap<string, BlockDefinition>,
): string {
  const definition = definitions.get(block.type);
  const attrs = attrsOf(block);
  const name = contentName(definition);
  if (name !== "") {
    const content = attrs[name];
    if (typeof content === "string") {
      const plain = oneLine(revisionText(definition, name, content));
      if (plain !== "") return clamp(plain);
    }
  }
  const title = definition?.title ?? block.type;
  const detail = keyAttr(block.type, attrs);
  return detail === "" ? title : `${title} · ${detail}`;
}

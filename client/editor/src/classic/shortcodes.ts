// 经典编辑器短代码可视化扩展内核：公共注册表、编辑句柄契约、属性编解码、结构预处理器与字数清理。
// 运行期注册表与 API 门面挂载在 globalThis Symbol 槽位，避免多份模块副本或增强导航换页造成状态分裂。

import type {
  ClassicEditorHandle,
  ClassicShortcodeActionReason,
  ClassicShortcodeActionResult,
  ClassicShortcodeApi,
  ClassicShortcodeAtomView,
  ClassicShortcodeContainerHeaderView,
  ClassicShortcodeKind,
  ClassicShortcodeRenderContext,
  ClassicShortcodeViewSpec,
} from "@netpress/editor-sdk";
import { RAW_TAGS } from "./schema";

export type {
  ClassicEditorHandle,
  ClassicShortcodeActionReason,
  ClassicShortcodeActionResult,
  ClassicShortcodeApi,
  ClassicShortcodeAtomView,
  ClassicShortcodeContainerHeaderView,
  ClassicShortcodeKind,
  ClassicShortcodeRenderContext,
  ClassicShortcodeViewSpec,
};

interface ShortcodeLease {
  readonly token: symbol;
  readonly spec: ClassicShortcodeViewSpec;
}

interface ReadySubscriber {
  readonly target: Element | string | null | undefined;
  readonly cb: (editor: ClassicEditorHandle) => void;
  readonly seen: WeakSet<ClassicEditorHandle>;
}

interface ClassicRuntimeState {
  readonly leases: Map<string, ShortcodeLease[]>;
  readonly registryListeners: Set<() => void>;
  readonly editors: Map<HTMLElement, ClassicEditorHandle>;
  readonly readySubscribers: Set<ReadySubscriber>;
  notifyScheduled: boolean;
}

const RUNTIME_KEY = Symbol.for("netpress.classic.runtime.v1");
const API_KEY = Symbol.for("netpress.classic.api.v1");

function getRuntime(): ClassicRuntimeState {
  const host = globalThis as Record<symbol, unknown>;
  const existing = host[RUNTIME_KEY] as ClassicRuntimeState | undefined;
  if (existing !== undefined) {
    return existing;
  }

  const created: ClassicRuntimeState = {
    leases: new Map(),
    registryListeners: new Set(),
    editors: new Map(),
    readySubscribers: new Set(),
    notifyScheduled: false,
  };
  host[RUNTIME_KEY] = created;
  return created;
}

function scheduleRegistryNotify(): void {
  const runtime = getRuntime();
  if (runtime.notifyScheduled) {
    return;
  }

  runtime.notifyScheduled = true;
  queueMicrotask(() => {
    runtime.notifyScheduled = false;
    for (const listener of [...runtime.registryListeners]) {
      listener();
    }
  });
}

function matchesTarget(wrap: HTMLElement, target: Element | string | null | undefined): boolean {
  if (target === null || target === undefined) {
    return true;
  }

  if (typeof target === "string") {
    return wrap.matches(target) || wrap.closest(target) !== null || wrap.querySelector(target) !== null;
  }

  return wrap === target || target.closest(".npc-wrap") === wrap || target.contains(wrap);
}

/** 登记或覆盖一个短代码的可视化渲染规格；返回的销毁函数仅移除本次租约。 */
export function registerClassicShortcodeView(spec: ClassicShortcodeViewSpec): () => void {
  const tag = typeof spec?.tag === "string" ? spec.tag.trim() : "";
  if (!tag || /[\s[\]/<>"'=]/.test(tag)) {
    throw new Error(`Invalid shortcode tag: ${String(spec?.tag ?? "")}`);
  }
  if (spec.kind !== "atom" && spec.kind !== "container") {
    throw new Error(`Invalid shortcode kind for ${tag}: ${String(spec.kind)}`);
  }

  const runtime = getRuntime();
  const stack = runtime.leases.get(tag) ?? [];
  const active = stack[stack.length - 1];
  if (active !== undefined && active.spec.kind !== spec.kind) {
    throw new Error(`Shortcode view kind conflict for ${tag}`);
  }

  const token = Symbol(tag);
  const entry: ShortcodeLease = { token, spec: { ...spec, tag } };
  stack.push(entry);
  runtime.leases.set(tag, stack);
  scheduleRegistryNotify();

  let disposed = false;
  return () => {
    if (disposed) {
      return;
    }

    disposed = true;
    const current = runtime.leases.get(tag);
    if (current === undefined) {
      return;
    }

    const index = current.findIndex((item) => item.token === token);
    if (index >= 0) {
      current.splice(index, 1);
      if (current.length === 0) {
        runtime.leases.delete(tag);
      }

      scheduleRegistryNotify();
    }
  };
}

/** 获取指定标签当前生效的可视化渲染规格。 */
export function getRegisteredShortcodeSpec(tag: string): ClassicShortcodeViewSpec | undefined {
  const stack = getRuntime().leases.get(tag);
  return stack && stack.length > 0 ? stack[stack.length - 1]!.spec : undefined;
}

/** 获取全部已注册短代码及其类型映射。 */
export function getRegisteredShortcodeKinds(): ReadonlyMap<string, ClassicShortcodeKind> {
  const result = new Map<string, ClassicShortcodeKind>();
  for (const [tag, stack] of getRuntime().leases) {
    const active = stack[stack.length - 1];
    if (active !== undefined) {
      result.set(tag, active.spec.kind);
    }
  }

  return result;
}

/** 订阅短代码注册表变更（用于乱序挂载升级与视图原地刷新）。 */
export function subscribeShortcodeRegistry(listener: () => void): () => void {
  const runtime = getRuntime();
  runtime.registryListeners.add(listener);
  return () => {
    runtime.registryListeners.delete(listener);
  };
}

/** 登记已挂载的经典编辑器句柄。 */
export function registerEditorHandle(wrap: HTMLElement, handle: ClassicEditorHandle): void {
  const runtime = getRuntime();
  runtime.editors.set(wrap, handle);
  for (const sub of [...runtime.readySubscribers]) {
    if (!sub.seen.has(handle) && matchesTarget(wrap, sub.target)) {
      sub.seen.add(handle);
      sub.cb(handle);
    }
  }
}

/** 注销经典编辑器句柄。 */
export function unregisterEditorHandle(wrap: HTMLElement, handle: ClassicEditorHandle): void {
  const runtime = getRuntime();
  if (runtime.editors.get(wrap) === handle) {
    runtime.editors.delete(wrap);
  }
}

/** 按目标元素（或唯一活跃实例）获取经典编辑器句柄。 */
export function getClassicEditor(target?: Element | null): ClassicEditorHandle | null {
  const runtime = getRuntime();
  if (target !== undefined && target !== null) {
    const direct = target.closest<HTMLElement>(".npc-wrap");
    if (direct !== null) {
      return runtime.editors.get(direct) ?? null;
    }

    for (const [wrap, handle] of runtime.editors) {
      if (wrap.isConnected && matchesTarget(wrap, target)) {
        return handle;
      }
    }

    return null;
  }

  let found: ClassicEditorHandle | null = null;
  for (const [wrap, handle] of runtime.editors) {
    if (!wrap.isConnected) {
      continue;
    }

    if (found !== null) {
      return null;
    }

    found = handle;
  }

  return found;
}

/** 监听匹配的经典编辑器就绪（已挂载时立即回调，含异步乱序与增强导航重建）。 */
export function onClassicEditorReady(
  target: Element | string | null | undefined,
  cb: (editor: ClassicEditorHandle) => void,
): () => void {
  const runtime = getRuntime();
  const sub: ReadySubscriber = { target, cb, seen: new WeakSet() };
  runtime.readySubscribers.add(sub);

  for (const [wrap, handle] of runtime.editors) {
    if (wrap.isConnected && matchesTarget(wrap, target)) {
      sub.seen.add(handle);
      cb(handle);
    }
  }

  return () => {
    runtime.readySubscribers.delete(sub);
  };
}

/** 发布供 `window.npui.classic` getter 读取的门面对象。 */
export function publishClassicApi(api: ClassicShortcodeApi): void {
  (globalThis as Record<symbol, unknown>)[API_KEY] = api;
}

// ───────── 属性解析与序列化（对齐服务端 ShortcodeRuntime.ParseAttributes） ─────────

const SHORTCODE_KEY_PATTERN = /^[\p{L}\p{N}_-]+$/u;

const ARG_PATTERN =
  /([\p{L}\p{N}_-]+)\s*=\s*"([^"]*)"(?:\s|$)|([\p{L}\p{N}_-]+)\s*=\s*'([^']*)'(?:\s|$)|([\p{L}\p{N}_-]+)\s*=\s*([^\s'"]+)(?:\s|$)|"([^"]*)"(?:\s|$)|'([^']*)'(?:\s|$)|(\S+)(?:\s|$)/gu;

const textEncoder = new TextEncoder();
const textDecoder = new TextDecoder("utf-8", { fatal: false });

function unslashValue(value: string): string {
  if (!value.includes("\\")) {
    return value;
  }

  const input = textEncoder.encode(value);
  const out: number[] = [];
  for (let i = 0; i < input.length; i++) {
    let cur = input[i]!;
    if (cur !== 0x5c || i + 1 === input.length) {
      out.push(cur);
      continue;
    }

    cur = input[++i]!;
    if (cur === 0x78 && i + 1 < input.length && isAsciiHex(input[i + 1]!)) {
      const len = i + 2 < input.length && isAsciiHex(input[i + 2]!) ? 2 : 1;
      const hex = String.fromCharCode(...input.slice(i + 1, i + 1 + len));
      out.push(Number.parseInt(hex, 16));
      i += len;
    } else if (cur >= 0x30 && cur <= 0x37) {
      let octal = cur - 0x30;
      for (let d = 1; d < 3 && i + 1 < input.length && input[i + 1]! >= 0x30 && input[i + 1]! <= 0x37; d++) {
        octal = octal * 8 + (input[++i]! - 0x30);
      }
      out.push(octal & 0xff);
    } else {
      const mapped =
        cur === 0x6e
          ? 10
          : cur === 0x72
            ? 13
            : cur === 0x74
              ? 9
              : cur === 0x76
                ? 11
                : cur === 0x66
                  ? 12
                  : cur === 0x61
                    ? 7
                    : cur === 0x62
                      ? 8
                      : cur;
      out.push(mapped);
    }
  }

  return textDecoder.decode(new Uint8Array(out));
}

function isAsciiHex(code: number): boolean {
  return (
    (code >= 0x30 && code <= 0x39) ||
    (code >= 0x41 && code <= 0x46) ||
    (code >= 0x61 && code <= 0x66)
  );
}

function decodeBasicEntities(value: string): string {
  if (!value.includes("&")) {
    return value;
  }

  return value
    .replace(/&quot;|&#0*34;|&#x0*22;/gi, '"')
    .replace(/&apos;|&#0*39;|&#x0*27;/gi, "'")
    .replace(/&lt;|&#0*60;/gi, "<")
    .replace(/&gt;|&#0*62;/gi, ">")
    .replace(/&amp;|&#0*38;/gi, "&");
}

/** 解析短代码标签内的具名属性与位置参数（对齐服务端 ShortcodeRuntime.ParseAttributes）。 */
export function parseShortcodeArgs(raw: string): {
  attrs: Record<string, string>;
  args: string[];
} {
  const attrs: Record<string, string> = {};
  const args: string[] = [];
  const normalized = raw.replace(/\u00a0|\u200b/g, " ");
  ARG_PATTERN.lastIndex = 0;
  for (;;) {
    const match = ARG_PATTERN.exec(normalized);
    if (match === null) {
      break;
    }

    const key = match[1] ?? match[3] ?? match[5] ?? "";
    const rawVal =
      match[2] ?? match[4] ?? match[6] ?? match[7] ?? match[8] ?? match[9] ?? "";
    const decoded = decodeBasicEntities(unslashValue(rawVal));
    if (key.length > 0) {
      attrs[key.toLowerCase()] = decoded;
    } else if (decoded.length > 0 || match[9] !== undefined) {
      args.push(decoded);
    }
  }

  return { attrs, args };
}

/** 规范化属性对象：小写合法键名、过滤 null/undefined、按字符串存储。 */
export function normalizeShortcodeAttrs(
  input: Readonly<Record<string, unknown>> | null | undefined,
): Record<string, string> {
  const clean: Record<string, string> = {};
  if (!input) {
    return clean;
  }

  for (const [key, value] of Object.entries(input)) {
    if (value === null || value === undefined) {
      continue;
    }

    const normalizedKey = key.trim().toLowerCase();
    if (!SHORTCODE_KEY_PATTERN.test(normalizedKey)) {
      continue;
    }

    clean[normalizedKey] = String(value);
  }

  return clean;
}

/** 判断两个短代码属性对象是否完全一致。 */
export function shortcodeAttrsEqual(
  a: Readonly<Record<string, unknown>> | null | undefined,
  b: Readonly<Record<string, unknown>> | null | undefined,
): boolean {
  const left = normalizeShortcodeAttrs(a);
  const right = normalizeShortcodeAttrs(b);
  const leftKeys = Object.keys(left);
  const rightKeys = Object.keys(right);
  if (leftKeys.length !== rightKeys.length) {
    return false;
  }

  return leftKeys.every((key) => right[key] === left[key]);
}

function encodeShortcodeValue(value: string): string {
  const safe = value.replace(/\\/g, "\\x5C").replace(/\]/g, "\\x5D");
  if (!safe.includes('"')) {
    return `"${safe}"`;
  }

  if (!safe.includes("'")) {
    return `'${safe}'`;
  }

  return `"${safe.replace(/"/g, "\\x22")}"`;
}

/** 按服务端可往返语法序列化开标签 `[tag ...]`。 */
export function formatShortcodeOpen(
  tag: string,
  attrs: Readonly<Record<string, string>>,
  args: readonly string[] = [],
  selfClosing = false,
): string {
  const parts: string[] = [tag];
  for (const arg of args) {
    parts.push(encodeShortcodeValue(arg));
  }

  for (const [key, value] of Object.entries(attrs)) {
    if (!SHORTCODE_KEY_PATTERN.test(key)) {
      continue;
    }

    parts.push(`${key}=${encodeShortcodeValue(value)}`);
  }

  return `[${parts.join(" ")}${selfClosing ? " /" : ""}]`;
}

/** 序列化原子短代码节点。 */
export function formatShortcodeAtom(
  tag: string,
  attrs: Readonly<Record<string, string>>,
  args: readonly string[],
  raw: string,
  paired: boolean,
  selfClosing = false,
): string {
  if (raw.length > 0) {
    return raw;
  }

  const open = formatShortcodeOpen(tag, attrs, args, paired ? false : selfClosing);
  return paired ? `${open}[/${tag}]` : open;
}

/** 序列化容器短代码节点。 */
export function formatShortcodeContainer(
  tag: string,
  attrs: Readonly<Record<string, string>>,
  args: readonly string[],
  openRaw: string,
  innerHtml: string,
  compact: boolean,
): string {
  const open = openRaw.length > 0 ? openRaw : formatShortcodeOpen(tag, attrs, args);
  if (innerHtml.length === 0) {
    return `${open}[/${tag}]`;
  }

  if (compact) {
    return `${open}${innerHtml}[/${tag}]`;
  }

  return `${open}\n\n${innerHtml}\n\n[/${tag}]`;
}

// ───────── HTML 词法扫描、结构预处理与字数清理 ─────────

let exemptSubtreeTagsCache: Set<string> | null = null;
function getExemptSubtreeTags(): ReadonlySet<string> {
  return (exemptSubtreeTagsCache ??= new Set(["pre", "code", "script", "style", ...RAW_TAGS]));
}
const BLOCK_BOUNDARY_TAGS = new Set(
  "p h1 h2 h3 h4 h5 h6 ul ol li blockquote pre figure figcaption table thead tbody tfoot tr td th caption div hr dl dt dd details summary section article aside header footer nav address iframe video audio form fieldset legend style script noscript np-sc-atom np-sc-container".split(
    " ",
  ),
);
const HEADING_TAGS = new Set(["h1", "h2", "h3", "h4", "h5", "h6"]);
const LIST_TAGS = new Set(["ul", "ol", "li"]);
const INLINE_NON_VOID_TAGS = new Set(
  "a abbr b bdo big cite code data del dfn em font i ins kbd label mark q s samp small span strike strong sub sup time tt u var".split(
    " ",
  ),
);

interface ScannedHtmlTag {
  end: number;
  name: string;
  isClose: boolean;
  isSelfClosing: boolean;
  hasAttrs: boolean;
}

function scanHtmlTag(html: string, start: number): ScannedHtmlTag | null {
  let i = start + 1;
  if (i >= html.length) {
    return null;
  }

  let isClose = false;
  if (html[i] === "/") {
    isClose = true;
    i++;
  }

  if (i >= html.length || !/[a-zA-Z]/.test(html[i]!)) {
    return null;
  }

  const nameStart = i;
  while (i < html.length && /[a-zA-Z0-9-]/.test(html[i]!)) {
    i++;
  }

  const name = html.slice(nameStart, i).toLowerCase();
  if (i < html.length && !/[\s/>]/.test(html[i]!)) {
    return null;
  }

  let quote = "";
  let lastNonSpace = "";
  let hasAttrs = false;
  while (i < html.length) {
    const ch = html[i]!;
    if (quote) {
      if (ch === quote) {
        quote = "";
      }
      i++;
      continue;
    }

    if (ch === '"' || ch === "'") {
      hasAttrs = true;
      quote = ch;
      lastNonSpace = ch;
      i++;
      continue;
    }

    if (ch === ">") {
      return {
        end: i + 1,
        name,
        isClose,
        isSelfClosing: lastNonSpace === "/",
        hasAttrs,
      };
    }

    if (!/\s/.test(ch)) {
      if (ch !== "/") {
        hasAttrs = true;
      }
      lastNonSpace = ch;
    }
    i++;
  }

  return null;
}

function isWordOrDash(ch: string | undefined): boolean {
  return ch !== undefined && SHORTCODE_KEY_PATTERN.test(ch);
}

function shortcodeArgsEqual(a: readonly string[], b: readonly string[]): boolean {
  return a.length === b.length && a.every((value, index) => b[index] === value);
}

/** 校验原子卡片粘贴/解析自带的 raw 是否与展示的 tag/attrs/args/形态一致，防止视觉与提交错位。 */
export function sanitizeVerifiedAtomRaw(
  tag: string,
  attrs: Readonly<Record<string, string>>,
  args: readonly string[],
  raw: string,
  paired: boolean,
  selfClosing: boolean,
): string {
  if (!raw || !tag) {
    return "";
  }

  const tagSet = new Set([tag]);
  const open = scanOpenShortcode(raw, 0, tagSet);
  if (open === null || open.tag !== tag || open.selfClosing !== selfClosing) {
    return "";
  }

  const parsed = parseShortcodeArgs(open.rawArgs);
  if (!shortcodeAttrsEqual(parsed.attrs, attrs) || !shortcodeArgsEqual(parsed.args, args)) {
    return "";
  }

  if (paired) {
    if (open.selfClosing) {
      return "";
    }
    const closeStart = raw.indexOf(`[/${tag}]`, open.end);
    if (closeStart < 0 || !isOnlySpaces(raw, open.end, closeStart)) {
      return "";
    }
    const close = scanCloseShortcode(raw, closeStart, tagSet);
    return close !== null && close.end === raw.length ? raw : "";
  }

  return open.end === raw.length ? raw : "";
}

/** 校验容器粘贴/解析自带的 openRaw 是否与展示的 tag/attrs/args 一致，且不是自闭合标签。 */
export function sanitizeVerifiedContainerOpenRaw(
  tag: string,
  attrs: Readonly<Record<string, string>>,
  args: readonly string[],
  openRaw: string,
): string {
  if (!openRaw || !tag) {
    return "";
  }

  const open = scanOpenShortcode(openRaw, 0, new Set([tag]));
  if (open === null || open.tag !== tag || open.selfClosing || open.end !== openRaw.length) {
    return "";
  }

  const parsed = parseShortcodeArgs(open.rawArgs);
  return shortcodeAttrsEqual(parsed.attrs, attrs) && shortcodeArgsEqual(parsed.args, args)
    ? openRaw
    : "";
}

function scanCloseShortcode(
  html: string,
  start: number,
  tagSet: ReadonlySet<string>,
): { tag: string; end: number } | null {
  if (html[start] !== "[" || html[start + 1] !== "/") {
    return null;
  }

  let i = start + 2;
  const nameStart = i;
  while (i < html.length && !/[\s\]/[<]/.test(html[i]!)) {
    i++;
  }

  if (i === nameStart || i >= html.length || html[i] !== "]") {
    return null;
  }

  const tag = html.slice(nameStart, i);
  if (!tagSet.has(tag)) {
    return null;
  }

  return { tag, end: i + 1 };
}

function scanOpenShortcode(
  html: string,
  start: number,
  tagSet: ReadonlySet<string>,
): { tag: string; rawArgs: string; end: number; selfClosing: boolean } | null {
  if (html[start] !== "[") {
    return null;
  }

  let i = start + 1;
  const nameStart = i;
  while (i < html.length && !/[\s\]/[<]/.test(html[i]!)) {
    i++;
  }

  if (i === nameStart || i >= html.length) {
    return null;
  }

  const tag = html.slice(nameStart, i);
  if (!tagSet.has(tag) || isWordOrDash(html[i])) {
    return null;
  }

  const argsStart = i;
  let quote = "";
  while (i < html.length) {
    const ch = html[i]!;
    if (quote) {
      if (ch === quote) {
        quote = "";
      }
      i++;
      continue;
    }

    if (ch === '"' || ch === "'") {
      quote = ch;
      i++;
      continue;
    }

    if (ch === "]") {
      const selfClosing = i > argsStart && html[i - 1] === "/";
      const rawArgs = html.slice(argsStart, selfClosing ? i - 1 : i);
      return { tag, rawArgs, end: i + 1, selfClosing };
    }

    if (ch === "<" && i + 1 < html.length && /[a-zA-Z/]/.test(html[i + 1]!)) {
      return null;
    }

    i++;
  }

  return null;
}

function scanEscapedShortcodeEnd(
  html: string,
  start: number,
  tagSet: ReadonlySet<string>,
): number | null {
  if (html[start] !== "[" || html[start + 1] !== "[") {
    return null;
  }

  if (html[start + 2] === "/") {
    const close = scanCloseShortcode(html, start + 1, tagSet);
    if (!close) {
      return null;
    }

    return html[close.end] === "]" ? close.end + 1 : close.end;
  }

  const open = scanOpenShortcode(html, start + 1, tagSet);
  if (!open) {
    return null;
  }

  if (!open.selfClosing && html[open.end] !== "]") {
    const marker = `[/${open.tag}]`;
    const idx = html.indexOf(marker, open.end);
    if (idx >= 0 && html[idx + marker.length] === "]") {
      return idx + marker.length + 1;
    }
  }

  return html[open.end] === "]" ? open.end + 1 : open.end;
}

interface PlainP {
  readonly openStart: number;
  readonly openEnd: number;
  closeStart: number;
  closeEnd: number;
}

interface ScannedToken {
  readonly kind: "open" | "close";
  readonly tag: string;
  readonly rawArgs: string;
  readonly start: number;
  readonly end: number;
  readonly selfClosing: boolean;
  readonly plainP: PlainP | null;
  readonly inBlockquote: boolean;
  readonly inRestrictedBlock: boolean;
  readonly inInlineTag: boolean;
}

function isOnlySpaces(text: string, from: number, to: number): boolean {
  for (let i = from; i < to; i++) {
    if (!/\s/.test(text[i]!)) {
      return false;
    }
  }

  return true;
}

function consumeLeadingBreak(text: string, from: number, limit: number): number | null {
  let i = from;
  while (i < limit && (text[i] === " " || text[i] === "\t")) {
    i++;
  }

  if (i < limit && text[i] === "<") {
    const tag = scanHtmlTag(text, i);
    if (tag && tag.end <= limit && !tag.isClose && tag.name === "br") {
      i = tag.end;
      while (i < limit && (text[i] === " " || text[i] === "\t")) {
        i++;
      }
      if (i < limit && text[i] === "\r") {
        i++;
      }
      if (i < limit && text[i] === "\n") {
        i++;
      }
      return i;
    }
  }

  if (i < limit && (text[i] === "\r" || text[i] === "\n")) {
    if (text[i] === "\r" && i + 1 < limit && text[i + 1] === "\n") {
      return i + 2;
    }
    return i + 1;
  }

  return null;
}

function consumeTrailingBreak(text: string, startLimit: number, to: number): number | null {
  let i = to;
  while (i > startLimit && (text[i - 1] === " " || text[i - 1] === "\t")) {
    i--;
  }

  if (i > startLimit && text[i - 1] === "\n") {
    i--;
    if (i > startLimit && text[i - 1] === "\r") {
      i--;
    }
    while (i > startLimit && (text[i - 1] === " " || text[i - 1] === "\t")) {
      i--;
    }
    if (i > startLimit && text[i - 1] === ">") {
      const lt = text.lastIndexOf("<", i - 1);
      if (lt >= startLimit) {
        const tag = scanHtmlTag(text, lt);
        if (tag && tag.end === i && !tag.isClose && tag.name === "br") {
          let j = lt;
          while (j > startLimit && (text[j - 1] === " " || text[j - 1] === "\t")) {
            j--;
          }
          return j;
        }
      }
    }
    return i;
  }

  if (i > startLimit && text[i - 1] === ">") {
    const lt = text.lastIndexOf("<", i - 1);
    if (lt >= startLimit) {
      const tag = scanHtmlTag(text, lt);
      if (tag && tag.end === i && !tag.isClose && tag.name === "br") {
        let j = lt;
        while (j > startLimit && (text[j - 1] === " " || text[j - 1] === "\t")) {
          j--;
        }
        return j;
      }
    }
  }

  return null;
}

function isLeftBlockBoundary(html: string, pos: number, plainP: PlainP | null): boolean {
  let i = pos;
  while (i > 0 && (html[i - 1] === " " || html[i - 1] === "\t")) {
    i--;
  }

  if (i === 0 || html[i - 1] === "\n" || html[i - 1] === "\r") {
    return true;
  }

  if (plainP !== null && i === plainP.openEnd) {
    return true;
  }

  if (html[i - 1] === ">") {
    const lt = html.lastIndexOf("<", i - 1);
    if (lt >= 0) {
      if (html.startsWith("<!--", lt)) {
        return true;
      }
      const tag = scanHtmlTag(html, lt);
      if (tag && tag.end === i && (tag.name === "br" || BLOCK_BOUNDARY_TAGS.has(tag.name))) {
        return true;
      }
    }
  }

  return false;
}

function isRightBlockBoundary(html: string, pos: number, plainP: PlainP | null): boolean {
  let i = pos;
  while (i < html.length && (html[i] === " " || html[i] === "\t")) {
    i++;
  }

  if (i === html.length || html[i] === "\n" || html[i] === "\r") {
    return true;
  }

  if (plainP !== null && plainP.closeStart >= 0 && i === plainP.closeStart) {
    return true;
  }

  if (html[i] === "<") {
    if (html.startsWith("<!--", i)) {
      return true;
    }
    const tag = scanHtmlTag(html, i);
    if (tag && (tag.name === "br" || BLOCK_BOUNDARY_TAGS.has(tag.name))) {
      return true;
    }
  }

  return false;
}

function attrEncode(value: string): string {
  return value
    .replace(/&/g, "&amp;")
    .replace(/"/g, "&quot;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;");
}

function buildAtomElementHtml(
  tag: string,
  attrs: Record<string, string>,
  args: string[],
  raw: string,
  paired: boolean,
  selfClosing: boolean,
): string {
  return `<np-sc-atom data-tag="${attrEncode(tag)}" data-attrs="${attrEncode(JSON.stringify(attrs))}" data-args="${attrEncode(JSON.stringify(args))}" data-raw="${attrEncode(raw)}" data-paired="${paired ? "1" : "0"}" data-self-closing="${selfClosing ? "1" : "0"}"></np-sc-atom>\n`;
}

function buildContainerElementHtml(
  tag: string,
  attrs: Record<string, string>,
  args: string[],
  openRaw: string,
  innerHtml: string,
): string {
  const safeInner = innerHtml.trim().length > 0 ? innerHtml : "<p></p>\n";
  return `<np-sc-container data-tag="${attrEncode(tag)}" data-attrs="${attrEncode(JSON.stringify(attrs))}" data-args="${attrEncode(JSON.stringify(args))}" data-open-raw="${attrEncode(openRaw)}">${safeInner}</np-sc-container>\n`;
}

function scanShortcodeTokens(
  html: string,
  tagSet: ReadonlySet<string>,
): ScannedToken[] {
  const tokens: ScannedToken[] = [];
  const pStack: Array<{ plain: PlainP | null }> = [];
  const inlineStack: string[] = [];
  let exemptTag: string | null = null;
  let exemptDepth = 0;
  let blockquoteDepth = 0;
  let restrictedDepth = 0;

  for (let i = 0; i < html.length; ) {
    const ch = html[i]!;
    if (ch === "<") {
      if (html.startsWith("<!--", i)) {
        const end = html.indexOf("-->", i + 4);
        i = end >= 0 ? end + 3 : html.length;
        continue;
      }

      if (html.startsWith("<![CDATA[", i)) {
        const end = html.indexOf("]]>", i + 9);
        i = end >= 0 ? end + 3 : html.length;
        continue;
      }

      const tag = scanHtmlTag(html, i);
      if (tag !== null) {
        if (exemptTag !== null) {
          if (tag.name === exemptTag) {
            if (tag.isClose) {
              exemptDepth--;
              if (exemptDepth <= 0) {
                exemptTag = null;
              }
            } else if (!tag.isSelfClosing) {
              exemptDepth++;
            }
          }
          i = tag.end;
          continue;
        }

        if (!tag.isClose && !tag.isSelfClosing && getExemptSubtreeTags().has(tag.name)) {
          exemptTag = tag.name;
          exemptDepth = 1;
          i = tag.end;
          continue;
        }

        if (tag.name === "p") {
          if (!tag.isClose && !tag.isSelfClosing) {
            pStack.push({
              plain: !tag.hasAttrs
                ? { openStart: i, openEnd: tag.end, closeStart: -1, closeEnd: -1 }
                : null,
            });
          } else if (tag.isClose && pStack.length > 0) {
            const top = pStack.pop()!;
            if (top.plain !== null) {
              top.plain.closeStart = i;
              top.plain.closeEnd = tag.end;
            }
          }
        } else if (tag.name === "blockquote") {
          if (!tag.isClose && !tag.isSelfClosing) blockquoteDepth++;
          else if (tag.isClose && blockquoteDepth > 0) blockquoteDepth--;
        } else if (HEADING_TAGS.has(tag.name) || LIST_TAGS.has(tag.name)) {
          if (!tag.isClose && !tag.isSelfClosing) restrictedDepth++;
          else if (tag.isClose && restrictedDepth > 0) restrictedDepth--;
        } else if (INLINE_NON_VOID_TAGS.has(tag.name)) {
          if (!tag.isClose && !tag.isSelfClosing) {
            inlineStack.push(tag.name);
          } else if (tag.isClose) {
            const idx = inlineStack.lastIndexOf(tag.name);
            if (idx >= 0) inlineStack.splice(idx, 1);
          }
        }

        i = tag.end;
        continue;
      }

      i++;
      continue;
    }

    if (exemptTag === null && ch === "[") {
      if (html[i + 1] === "[") {
        const escapedEnd = scanEscapedShortcodeEnd(html, i, tagSet);
        i = escapedEnd !== null ? escapedEnd : i + 2;
        continue;
      }

      const activeTop = pStack.length > 0 ? pStack[pStack.length - 1]!.plain : null;
      const inAttrP = pStack.some((entry) => entry.plain === null);
      const inRestrictedBlock = restrictedDepth > 0 || inAttrP;
      const inBlockquote = blockquoteDepth > 0;
      const inInlineTag = inlineStack.length > 0;

      if (html[i + 1] === "/") {
        const close = scanCloseShortcode(html, i, tagSet);
        if (close !== null) {
          tokens.push({
            kind: "close",
            tag: close.tag,
            rawArgs: "",
            start: i,
            end: close.end,
            selfClosing: false,
            plainP: activeTop,
            inBlockquote,
            inRestrictedBlock,
            inInlineTag,
          });
          i = close.end;
          continue;
        }
      } else {
        const open = scanOpenShortcode(html, i, tagSet);
        if (open !== null) {
          tokens.push({
            kind: "open",
            tag: open.tag,
            rawArgs: open.rawArgs,
            start: i,
            end: open.end,
            selfClosing: open.selfClosing,
            plainP: activeTop,
            inBlockquote,
            inRestrictedBlock,
            inInlineTag,
          });
          i = open.end;
          continue;
        }
      }
    }

    i++;
  }

  return tokens;
}

/** 将已注册短代码升级为占位自定义块标签，保持未注册/转义/行内短代码与豁免子树原样。 */
export function preprocessShortcodes(
  html: string,
  kinds: ReadonlyMap<string, ClassicShortcodeKind>,
  autopFn: (value: string) => string,
  allowContainers = true,
): string {
  if (kinds.size === 0 || !html.includes("[")) {
    return html;
  }

  const tagSet = new Set(kinds.keys());
  const tokens = scanShortcodeTokens(html, tagSet);
  if (tokens.length === 0) {
    return html;
  }

  const out: string[] = [];
  let cursor = 0;

  const tryPlanAtom = (tokenIndex: number): boolean => {
    const token = tokens[tokenIndex]!;
    if (
      token.kind !== "open" ||
      token.inRestrictedBlock ||
      token.inInlineTag ||
      token.start < cursor
    ) {
      return false;
    }

    let atomEnd = token.end;
    let paired = false;
    const next = tokens[tokenIndex + 1];
    if (!token.selfClosing && next?.kind === "close" && next.tag === token.tag) {
      if (isOnlySpaces(html, token.end, next.start)) {
        paired = true;
        atomEnd = next.end;
      } else {
        // 带非空正文的容器形态短代码不降级吞掉正文。
        return false;
      }
    }

    if (
      !isLeftBlockBoundary(html, token.start, token.plainP) ||
      !isRightBlockBoundary(html, atomEnd, token.plainP)
    ) {
      return false;
    }

    const raw = html.slice(token.start, atomEnd);
    const { attrs, args } = parseShortcodeArgs(token.rawArgs);
    const atomEl = buildAtomElementHtml(token.tag, attrs, args, raw, paired, token.selfClosing);

    const p = token.plainP;
    if (p !== null && p.closeStart >= 0) {
      const onlyLeft = isOnlySpaces(html, p.openEnd, token.start);
      const onlyRight = isOnlySpaces(html, atomEnd, p.closeStart);
      if (onlyLeft && onlyRight) {
        if (p.openStart >= cursor) {
          out.push(html.slice(cursor, p.openStart), atomEl);
          cursor = p.closeEnd;
          return true;
        }
        return false;
      }

      let replaceStart = token.start;
      let prefix = "";
      if (onlyLeft) {
        replaceStart = p.openStart;
      } else {
        const cutLeft = consumeTrailingBreak(html, Math.max(cursor, p.openEnd), token.start);
        if (cutLeft === null) return false;
        replaceStart = cutLeft;
        prefix = "</p>\n";
      }

      let replaceEnd = atomEnd;
      let suffix = "";
      if (onlyRight) {
        replaceEnd = p.closeEnd;
      } else {
        const cutRight = consumeLeadingBreak(html, atomEnd, p.closeStart);
        if (cutRight === null) return false;
        replaceEnd = cutRight;
        suffix = "<p>";
      }

      if (replaceStart < cursor) {
        return false;
      }
      out.push(html.slice(cursor, replaceStart), prefix, atomEl, suffix);
      cursor = replaceEnd;
      return true;
    }

    const leftLine = consumeTrailingBreak(html, cursor, token.start);
    const rightLine = consumeLeadingBreak(html, atomEnd, html.length);
    const replaceStart = leftLine ?? token.start;
    const replaceEnd = rightLine ?? atomEnd;
    out.push(
      html.slice(cursor, replaceStart),
      replaceStart > cursor && !html.slice(cursor, replaceStart).endsWith("\n") ? "\n" : "",
      atomEl,
    );
    cursor = replaceEnd;
    return true;
  };

  const suppressedUntilByTag = new Map<string, number>();

  for (let i = 0; i < tokens.length; i++) {
    const token = tokens[i]!;
    if (token.kind !== "open" || token.start < cursor) {
      continue;
    }

    const kind = kinds.get(token.tag);
    if (kind === "atom") {
      if (tryPlanAtom(i) && tokens[i + 1]?.kind === "close" && tokens[i + 1]!.end <= cursor) {
        i++;
      }
      continue;
    }

    if (i <= (suppressedUntilByTag.get(token.tag) ?? -1)) {
      continue;
    }

    if (
      kind !== "container" ||
      !allowContainers ||
      token.selfClosing ||
      token.inBlockquote ||
      token.inRestrictedBlock ||
      token.inInlineTag ||
      !isLeftBlockBoundary(html, token.start, token.plainP)
    ) {
      continue;
    }

    // 查找配对闭合标签；遇到同名嵌套开标签时跳过整个歧义平衡区间（对齐服务端非递归匹配）。
    let closeIndex = -1;
    let ambiguousSameTag = false;
    for (let j = i + 1; j < tokens.length; j++) {
      const candidate = tokens[j]!;
      if (candidate.tag !== token.tag) {
        continue;
      }

      if (candidate.kind === "open" && !candidate.selfClosing) {
        ambiguousSameTag = true;
        break;
      }

      if (candidate.kind === "close") {
        closeIndex = j;
        break;
      }
    }

    if (ambiguousSameTag) {
      let depth = 1;
      let suppressedUntil = tokens.length - 1;
      for (let k = i + 1; k < tokens.length; k++) {
        const candidate = tokens[k]!;
        if (candidate.tag !== token.tag) {
          continue;
        }
        if (candidate.kind === "open" && !candidate.selfClosing) {
          depth++;
        } else if (candidate.kind === "close") {
          depth--;
          if (depth <= 0) {
            suppressedUntil = k;
            break;
          }
        }
      }
      suppressedUntilByTag.set(token.tag, suppressedUntil);
      continue;
    }

    if (closeIndex < 0) {
      continue;
    }

    const close = tokens[closeIndex]!;
    if (
      close.inBlockquote ||
      close.inRestrictedBlock ||
      close.inInlineTag ||
      !isRightBlockBoundary(html, close.end, close.plainP)
    ) {
      continue;
    }

    const openP = token.plainP;
    const closeP = close.plainP;

    let outerStart = token.start;
    let innerStart = token.end;
    let innerPrefix = "";
    if (openP !== null && openP.closeStart >= 0) {
      if (!isOnlySpaces(html, openP.openEnd, token.start)) {
        continue;
      }

      outerStart = openP.openStart;
      if (openP === closeP) {
        if (!isOnlySpaces(html, close.end, openP.closeStart)) {
          continue;
        }
      } else if (isOnlySpaces(html, token.end, openP.closeStart)) {
        innerStart = openP.closeEnd;
      } else {
        const afterBr = consumeLeadingBreak(html, token.end, openP.closeStart);
        innerStart = afterBr ?? token.end;
        if (!isOnlySpaces(html, innerStart, openP.closeStart)) {
          innerPrefix = "<p>";
        }
      }
    }

    let innerEnd = close.start;
    let outerEnd = close.end;
    let innerSuffix = "";
    if (closeP !== null && closeP.closeStart >= 0 && closeP !== openP) {
      if (!isOnlySpaces(html, close.end, closeP.closeStart)) {
        continue;
      }

      outerEnd = closeP.closeEnd;
      if (isOnlySpaces(html, closeP.openEnd, close.start)) {
        innerEnd = closeP.openStart;
      } else {
        const beforeBr = consumeTrailingBreak(html, closeP.openEnd, close.start);
        innerEnd = beforeBr ?? close.start;
        if (!isOnlySpaces(html, closeP.openEnd, innerEnd)) {
          innerSuffix = "</p>";
        }
      }
    } else if (openP !== null && openP === closeP) {
      outerEnd = openP.closeEnd;
    }

    if (outerStart < cursor) {
      continue;
    }

    const openRaw = html.slice(token.start, token.end);
    const { attrs, args } = parseShortcodeArgs(token.rawArgs);
    const innerRaw = `${innerPrefix}${html.slice(innerStart, innerEnd)}${innerSuffix}`;
    const innerPrepared = autopFn(preprocessShortcodes(innerRaw, kinds, autopFn, false));

    out.push(
      html.slice(cursor, outerStart),
      buildContainerElementHtml(token.tag, attrs, args, openRaw, innerPrepared),
    );
    cursor = outerEnd;
    i = closeIndex;
  }

  out.push(html.slice(cursor));
  return out.join("");
}

/** 判断代码模式选区 [start, end] 是否处于或跨越已注册容器短代码内部，防止代码视图产出同名或跨类型嵌套。 */
export function isHtmlRangeInsideShortcodeContainer(
  html: string,
  start: number,
  end: number,
  kinds: ReadonlyMap<string, ClassicShortcodeKind>,
): boolean {
  if (kinds.size === 0 || !html.includes("[")) {
    return false;
  }

  const containerTags = new Set<string>();
  for (const [tag, kind] of kinds) {
    if (kind === "container") {
      containerTags.add(tag);
    }
  }
  if (containerTags.size === 0) {
    return false;
  }

  const tokens = scanShortcodeTokens(html, containerTags);
  const stack: Array<{ tag: string; start: number; end: number }> = [];
  for (const token of tokens) {
    if (token.kind === "open") {
      if (!token.selfClosing) {
        stack.push({ tag: token.tag, start: token.start, end: token.end });
      }
      continue;
    }

    for (let s = stack.length - 1; s >= 0; s--) {
      if (stack[s]!.tag !== token.tag) {
        continue;
      }

      const open = stack.splice(s, 1)[0]!;
      stack.length = s;
      const outerStart = open.start;
      const outerEnd = token.end;
      if (start === end) {
        if (start > outerStart && start < outerEnd) {
          return true;
        }
      } else if (start < outerEnd && end > outerStart) {
        return true;
      }
      break;
    }
  }

  // 未闭合的残缺开标签也覆盖其后直到末尾，防止包裹选区将其包在内部。
  for (const open of stack) {
    if (start >= open.start || end > open.start) {
      return true;
    }
  }

  return false;
}

/** 字数统计前剥离已知或已注册短代码标签（保留容器内部正文与转义文本）。 */
export function stripShortcodesForWordCount(html: string, tags: ReadonlySet<string>): string {
  if (tags.size === 0 || !html.includes("[")) {
    return html;
  }

  const out: string[] = [];
  let cursor = 0;
  let exemptTag: string | null = null;
  let exemptDepth = 0;

  for (let i = 0; i < html.length; ) {
    const ch = html[i]!;
    if (ch === "<") {
      if (html.startsWith("<!--", i)) {
        const end = html.indexOf("-->", i + 4);
        i = end >= 0 ? end + 3 : html.length;
        continue;
      }

      const tag = scanHtmlTag(html, i);
      if (tag !== null) {
        if (exemptTag !== null) {
          if (tag.name === exemptTag) {
            if (tag.isClose) {
              exemptDepth--;
              if (exemptDepth <= 0) exemptTag = null;
            } else if (!tag.isSelfClosing) {
              exemptDepth++;
            }
          }
        } else if (!tag.isClose && !tag.isSelfClosing && (tag.name === "pre" || tag.name === "code")) {
          exemptTag = tag.name;
          exemptDepth = 1;
        }
        i = tag.end;
        continue;
      }
      i++;
      continue;
    }

    if (exemptTag === null && ch === "[") {
      if (html[i + 1] === "[") {
        const escapedEnd = scanEscapedShortcodeEnd(html, i, tags);
        i = escapedEnd !== null ? escapedEnd : i + 2;
        continue;
      }

      if (html[i + 1] === "/") {
        const close = scanCloseShortcode(html, i, tags);
        if (close !== null) {
          out.push(html.slice(cursor, i));
          cursor = close.end;
          i = close.end;
          continue;
        }
      } else {
        const open = scanOpenShortcode(html, i, tags);
        if (open !== null) {
          out.push(html.slice(cursor, i));
          cursor = open.end;
          i = open.end;
          continue;
        }
      }
    }

    i++;
  }

  out.push(html.slice(cursor));
  return out.join("");
}

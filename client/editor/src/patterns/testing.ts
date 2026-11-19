/**
 * 测试用的假样板服务：列表、原样板、预览按表回答，创建按顺序发 ID；记录每次调用。
 * 还有服务端 core/pattern-ref 的定义（本地镜像里没有，测试里要自己加进定义表）。
 */
import type { BlockTree } from "@netpress/editor-sdk";
import type { BlockDefinition } from "../schema/definitions";
import {
  PATTERN_REF,
  type NewPattern,
  type PatternCategory,
  type PatternInfo,
  type PatternList,
  type PatternService,
} from "./service";

/** 服务端 GET /blocks 给的 core/pattern-ref（只写编辑器用得到的字段）。 */
export const PATTERN_REF_DEFINITION: BlockDefinition = {
  name: PATTERN_REF,
  title: "同步样板",
  category: "design",
  icon: "layout",
  attributes: { ref: { type: "integer", title: "样板" } },
  content: { kind: "none" },
  supports: { inserter: false },
  pluginId: "netpress",
};

/** 造一个样板；缺的字段按主题样板补。 */
export function patternInfo(
  partial: Partial<PatternInfo> & Pick<PatternInfo, "name" | "title">,
): PatternInfo {
  return {
    description: null,
    categories: [],
    keywords: [],
    source: "theme",
    synced: false,
    id: null,
    content: { v: 1, blocks: [] },
    ...partial,
  };
}

export interface FakePatternOptions {
  readonly items?: readonly PatternInfo[] | undefined;
  readonly categories?: readonly PatternCategory[] | undefined;
  /** 内容 ID → 原样板的区块树（read）；没列的抛错。 */
  readonly bodies?: Readonly<Record<number, BlockTree>> | undefined;
  /** 整树预览的 HTML；不给就失败（插入器退回区块名）。 */
  readonly preview?: ((tree: BlockTree) => string) | undefined;
  /** 创建失败时给的错（message 是给用户看的那句）。 */
  readonly createError?: string | undefined;
  /** 第一个新样板的 ID。 */
  readonly nextId?: number | undefined;
}

export interface FakePatternService extends PatternService {
  /** 调用记录：`list`、`preview`、`read:12`、`create:名字`。 */
  readonly calls: string[];
  /** 每次 create 收到的参数。 */
  readonly created: NewPattern[];
}

/** 建假服务。 */
export function fakePatternService(options: FakePatternOptions = {}): FakePatternService {
  const calls: string[] = [];
  const created: NewPattern[] = [];
  const listeners = new Set<(changedId?: number) => void>();
  let current: PatternList | null = null;
  let nextId = options.nextId ?? 100;
  const notify = () => {
    for (const listener of listeners) listener();
  };
  return {
    calls,
    created,
    available: true,
    canCreate: true,
    list() {
      calls.push("list");
      current ??= {
        items: [...(options.items ?? [])],
        categories: [...(options.categories ?? [])],
      };
      notify();
      return Promise.resolve(current);
    },
    loaded: () => current,
    subscribe(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    refresh(id) {
      for (const listener of listeners) listener(id);
    },
    preview(tree) {
      calls.push("preview");
      return options.preview
        ? Promise.resolve(options.preview(tree))
        : Promise.reject(new Error("没有预览"));
    },
    read(id) {
      calls.push(`read:${id}`);
      const body = options.bodies?.[id];
      return body ? Promise.resolve(body) : Promise.reject(new Error("找不到这个样板"));
    },
    reference(id) {
      const pattern = current?.items.find(item => item.id === id);
      return pattern ? Promise.resolve(pattern) : Promise.reject(new Error("找不到这个样板"));
    },
    readForDetach(id) {
      return this.read(id);
    },
    create(pattern) {
      calls.push(`create:${pattern.title}`);
      created.push(pattern);
      if (options.createError) return Promise.reject(new Error(options.createError));
      const id = nextId++;
      const info: PatternInfo = {
        name: `user/${id}`,
        title: pattern.title,
        description: null,
        categories: pattern.categories,
        keywords: [],
        source: "user",
        canEdit: true,
        synced: pattern.synced,
        id,
        content: { v: 1, blocks: pattern.blocks },
      };
      if (current) current = { ...current, items: [...current.items, info] };
      notify();
      return Promise.resolve(info);
    },
  };
}

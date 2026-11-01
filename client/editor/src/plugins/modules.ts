/**
 * 插件的区块编辑模块（38 决定 7、18「JS 编辑模块」）：区块定义的 `editor` 是插件 wwwroot 下 ES 模块的站内地址，
 * 画布第一次遇到这种区块时动态 import 它，默认导出要是 defineBlockEditor({...}) 的结果；
 * 取不到、不合法都当「没有编辑模块」（服务端预览兜底），只在控制台记一条。同一模块只取一次。
 */
import { isBlockEditor, type BlockEditorDefinition } from "@netpress/editor-sdk";
import type { BlockDefinition } from "../schema/definitions";

/** 动态 import（测试里换成假的）。 */
export type ModuleImporter = (url: string) => Promise<unknown>;

/** 编辑模块注册表。 */
export interface ModuleRegistry {
  /** 已取到的模块；没取过、取失败、定义没有 editor 都给 undefined。 */
  get(name: string): BlockEditorDefinition | undefined;
  /** 这个区块的模块已经试过取了（成功或失败）。 */
  settled(name: string): boolean;
  /** 取这个定义的模块（没有 editor 直接给 null）；同一区块只发一次请求。 */
  load(definition: BlockDefinition): Promise<BlockEditorDefinition | null>;
  /** 模块取回来（或失败）时通知；返回退订函数。 */
  subscribe(listener: (name: string) => void): () => void;
}

const defaultImporter: ModuleImporter = (url) => import(/* @vite-ignore */ url);

/** 编辑器样式表挂一次。 */
function ensureStyle(href: string): void {
  if (typeof document === "undefined") return;
  if (document.head.querySelector(`link[data-npe-plugin][href="${href}"]`)) return;
  const link = document.createElement("link");
  link.rel = "stylesheet";
  link.href = href;
  link.setAttribute("data-npe-plugin", "");
  document.head.appendChild(link);
}

/** 建注册表。 */
export function createModuleRegistry(importer: ModuleImporter = defaultImporter): ModuleRegistry {
  const loaded = new Map<string, BlockEditorDefinition | null>();
  const pending = new Map<string, Promise<BlockEditorDefinition | null>>();
  const listeners = new Set<(name: string) => void>();
  const notify = (name: string) => {
    for (const listener of listeners) listener(name);
  };
  return {
    get: (name) => loaded.get(name) ?? undefined,
    settled: (name) => loaded.has(name),
    load(definition) {
      const { name } = definition;
      const done = loaded.get(name);
      if (done !== undefined) return Promise.resolve(done);
      if (!definition.editor) {
        loaded.set(name, null);
        return Promise.resolve(null);
      }
      const inflight = pending.get(name);
      if (inflight) return inflight;
      const url = definition.editor;
      const style = definition.editorStyle;
      const promise = importer(url)
        .then((mod) => {
          const candidate = (mod as { default?: unknown } | null)?.default ?? mod;
          if (!isBlockEditor(candidate)) {
            console.warn(
              `[editor] 区块 ${name} 的编辑模块 ${url} 没有导出 defineBlockEditor 的结果，改用服务端预览`, // i18n: ignore — 开发诊断。
            );
            return null;
          }
          if (style) ensureStyle(style);
          return candidate;
        })
        .catch((error: unknown) => {
          console.warn(`[editor] 区块 ${name} 的编辑模块 ${url} 取不到，改用服务端预览`, error); // i18n: ignore — 开发诊断。
          return null;
        })
        .then((result) => {
          loaded.set(name, result);
          pending.delete(name);
          notify(name);
          return result;
        });
      pending.set(name, promise);
      return promise;
    },
    subscribe(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  };
}

/** 没有宿主时的空注册表：什么都没有。 */
export const nullModuleRegistry: ModuleRegistry = {
  get: () => undefined,
  settled: () => true,
  load: () => Promise.resolve(null),
  subscribe: () => () => {},
};

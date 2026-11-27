/**
 * 取区块定义：GET {apiBase}/blocks 的 items；失败或目录为空时向上抛错（fail-closed），
 * 避免可写编辑器在拿不到本站契约时退回过时的内置目录并覆盖正文。
 */
import type { BlockDefinition } from "./definitions";

export interface BlockCatalog {
  readonly items: readonly BlockDefinition[];
  readonly bindingEditors?: Readonly<Record<string, string>>;
}

export async function loadCatalog(
  apiBase: string,
  fetcher: typeof fetch = fetch,
): Promise<BlockCatalog> {
  const response = await fetcher(`${apiBase}/blocks`, {
    credentials: "same-origin",
    headers: { Accept: "application/json" },
  });
  if (!response.ok) throw new Error(`HTTP ${response.status}`);
  const body = (await response.json()) as BlockCatalog;
  if (!Array.isArray(body?.items) || body.items.length === 0) {
    throw new Error("定义列表是空的"); // i18n: ignore — 开发者诊断。
  }
  return body;
}

export async function loadDefinitions(apiBase: string, fetcher: typeof fetch = fetch) {
  return (await loadCatalog(apiBase, fetcher)).items;
}

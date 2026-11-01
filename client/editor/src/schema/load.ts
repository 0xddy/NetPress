/**
 * 取区块定义：GET {apiBase}/blocks 的 items；失败时退回内置镜像（能编辑核心区块，插件区块按未知保留）。
 * 编辑器与修订对比页共用。
 */
import { CORE_BLOCKS, type BlockDefinition } from "./definitions";

export async function loadDefinitions(
  apiBase: string,
  fetcher: typeof fetch = fetch,
): Promise<readonly BlockDefinition[]> {
  try {
    const response = await fetcher(`${apiBase}/blocks`, {
      credentials: "same-origin",
      headers: { Accept: "application/json" },
    });
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    const body = (await response.json()) as { items?: BlockDefinition[] };
    if (!body.items || body.items.length === 0) throw new Error("定义列表是空的"); // i18n: ignore — 仅记录到控制台的开发诊断。
    return body.items;
  } catch (error) {
    console.warn("[editor] 取不到区块定义，先用内置的核心区块", error); // i18n: ignore — 开发诊断。
    return CORE_BLOCKS;
  }
}

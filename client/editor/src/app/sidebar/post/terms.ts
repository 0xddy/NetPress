/**
 * 分类法面板要的那几次 REST（`/terms/{分类法}`）：搜索、按 ID 取名字、最常用、新建。
 * 都用 `apiFetch`（带 cookie 与防伪头），失败让调用方自己收（面板上只少几项，不弹错）。
 */
import { apiFetch } from "@netpress/editor-sdk";
import type { MountContext } from "../../../context";

/** 一个术语（面板上要的几项）。 */
export interface Term {
  readonly id: number;
  readonly name: string;
  readonly parentId: number | null;
}

interface TermJson {
  readonly id?: number;
  readonly name?: string;
  readonly parentId?: number | null;
}

interface PageJson {
  readonly items?: readonly TermJson[];
}

function read(json: TermJson): Term | null {
  if (typeof json.id !== "number" || typeof json.name !== "string") return null;
  return { id: json.id, name: json.name, parentId: json.parentId ?? null };
}

function list(body: PageJson): Term[] {
  return (body.items ?? []).map(read).filter((term): term is Term => term !== null);
}

function base(context: MountContext, taxonomy: string): string {
  return `${context.apiBase}/terms/${encodeURIComponent(taxonomy)}`;
}

/** 搜索术语（标记输入的候选）。 */
export async function searchTerms(
  context: MountContext,
  taxonomy: string,
  search: string,
  options: {
    readonly signal?: AbortSignal | undefined;
    readonly pageSize?: number | undefined;
  } = {},
): Promise<readonly Term[]> {
  const query = `?search=${encodeURIComponent(search)}&pageSize=${options.pageSize ?? 20}`;
  const body = await apiFetch<PageJson>(context, `${base(context, taxonomy)}${query}`, {
    ...(options.signal ? { signal: options.signal } : {}),
  });
  return list(body);
}

/** 最常用的几个术语（平铺分类法面板底下那一行）。 */
export async function mostUsedTerms(
  context: MountContext,
  taxonomy: string,
  count = 10,
): Promise<readonly Term[]> {
  const body = await apiFetch<PageJson>(
    context,
    `${base(context, taxonomy)}?order=count&hideEmpty=true&pageSize=${count}`,
  );
  return list(body);
}

/** 按 ID 取术语（打开时把已选的 ID 变成名字）。 */
export async function termsByIds(
  context: MountContext,
  taxonomy: string,
  ids: readonly number[],
): Promise<readonly Term[]> {
  const found: Term[] = [];
  for (const id of ids) {
    try {
      const json = await apiFetch<TermJson>(context, `${base(context, taxonomy)}/${id}`);
      const term = read(json);
      if (term) found.push(term);
    } catch {
      // 被删了或没权限：这一项就不显示名字
    }
  }
  return found;
}

/** 新建一个术语（「添加分类」「用逗号或回车分隔」里打了新名字）。 */
export async function createTerm(
  context: MountContext,
  taxonomy: string,
  name: string,
  parentId: number | null = null,
): Promise<Term | null> {
  const json = await apiFetch<TermJson>(context, base(context, taxonomy), {
    method: "POST",
    body: parentId === null ? { name } : { name, parentId },
  });
  return read(json);
}

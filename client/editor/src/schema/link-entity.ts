/** 已选中的站内内容，仅用作链接编辑器的预览线索。 */
export interface InlineLinkEntity {
  readonly id: number;
  readonly type: string;
}

export function inlineLinkEntity(id: unknown, type: unknown): InlineLinkEntity | undefined {
  if (typeof type !== "string" || !/^[a-z][a-z0-9_-]{0,63}$/.test(type)) return;
  const number = typeof id === "string" && /^\d+$/.test(id) ? Number(id) : id;
  if (typeof number === "number" && Number.isSafeInteger(number) && number > 0)
    return { id: number, type };
}

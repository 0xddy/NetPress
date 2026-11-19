import type { Node } from "prosemirror-model";

/** 区块 id：8 位 Crockford base32（小写），插入时生成、复制时重新生成；服务端保存时给缺的补上。 */
const ALPHABET = "0123456789abcdefghjkmnpqrstvwxyz";

/** 生成一个新 id。 */
export function newId(): string {
  const bytes = new Uint8Array(8);
  crypto.getRandomValues(bytes);
  let id = "";
  for (const byte of bytes) id += ALPHABET[byte % 32];
  return id;
}

/** 看起来像 id 的字符串（存量数据里的 id 不限格式，只要求非空）。 */
export function isId(value: unknown): value is string {
  return typeof value === "string" && value.length > 0 && value.length <= 64;
}

/** 按稳定 ID 定位区块，即使其他编辑改变了它的位置。 */
export function findById(doc: Node, id: string): { node: Node; pos: number } | null {
  let found: { node: Node; pos: number } | null = null;
  doc.descendants((node, pos) => {
    if (found) return false;
    if (node.attrs.id === id) {
      found = { node, pos };
      return false;
    }
    return true;
  });
  return found;
}

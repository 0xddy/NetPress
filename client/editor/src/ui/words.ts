/** 字数（中文按字、英文按词粗略数）：工具条与列表视图的页脚都用它。 */
export function countWords(text: string): number {
  const cjk = (text.match(/[㐀-鿿豈-﫿]/g) ?? []).length;
  const words = (text.replace(/[㐀-鿿豈-﫿]/g, " ").match(/[A-Za-z0-9_'-]+/g) ?? []).length;
  return cjk + words;
}

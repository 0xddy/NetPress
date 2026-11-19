/** 保留已有链接关系；新窗口按 WordPress 保存 noopener，移除相反的 opener。 */
export function linkRel(value: unknown, newTab: boolean): string | null {
  const tokens = new Set(
    (typeof value === "string" ? value.toLowerCase().split(/\s+/) : []).filter((token) =>
      /^[a-z][a-z0-9-]*$/.test(token),
    ),
  );
  if (newTab) {
    tokens.delete("opener");
    tokens.add("noopener");
  }
  return [...tokens].join(" ") || null;
}

/** 读取 localStorage；隐私模式或存储受限返回 null。 */
export function readStorage(key: string): string | null {
  try {
    return window.localStorage.getItem(key);
  } catch {
    return null;
  }
}

/** 写入 localStorage；隐私模式或配额满时安静忽略。 */
export function writeStorage(key: string, value: string): void {
  try {
    window.localStorage.setItem(key, value);
  } catch {
    // 存储不可用时仅在当前会话生效。
  }
}

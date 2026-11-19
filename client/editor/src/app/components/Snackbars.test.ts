import { afterEach, expect, it, vi } from "vitest";
import { createNotices, type SnackbarNotice } from "./Snackbars";

afterEach(() => vi.useRealTimers());

it("保存状态替换上一条，更新预览地址并重新计时，其他通知独立保留", () => {
  vi.useFakeTimers();
  const notices = createNotices();
  let current: readonly SnackbarNotice[] = [];
  const unsubscribe = notices.subscribe((list) => (current = list));
  notices.notify("草稿已保存。", { label: "查看预览", href: "/old" }, "editor-save");
  notices.notify("样式已复制到剪贴板。");
  vi.advanceTimersByTime(9000);
  notices.notify("草稿已保存。", { label: "查看预览", href: "/new" }, "editor-save");
  expect(current.map((notice) => notice.text)).toEqual(["样式已复制到剪贴板。", "草稿已保存。"]);
  expect(current[1]!.action?.href).toBe("/new");
  vi.advanceTimersByTime(1000);
  expect(current.map((notice) => notice.text)).toEqual(["草稿已保存。"]);
  notices.notify("文章已发布。", undefined, "editor-save");
  vi.advanceTimersByTime(9000);
  expect(current.map((notice) => notice.text)).toEqual(["文章已发布。"]);
  vi.advanceTimersByTime(1000);
  expect(current).toEqual([]);
  notices.notify("保存失败。", undefined, "editor-save");
  notices.dismiss(current[0]!.id);
  expect(current).toEqual([]);
  unsubscribe();
});

it("保存失败不会超时或被普通通知挤走，成功重试替换后恢复普通寿命", () => {
  vi.useFakeTimers();
  const notices = createNotices();
  let current: readonly SnackbarNotice[] = [];
  const unsubscribe = notices.subscribe((list) => (current = list));
  notices.notify("保存失败。", undefined, "editor-save", { persistent: true });
  for (let index = 0; index < 5; index++) notices.notify(`普通通知 ${index}`);
  expect(current.map((notice) => notice.text)).toEqual(["保存失败。", "普通通知 3", "普通通知 4"]);
  vi.advanceTimersByTime(11_000);
  expect(current.map((notice) => notice.text)).toEqual(["保存失败。"]);
  notices.notify("草稿已保存。", undefined, "editor-save");
  expect(current.map((notice) => notice.text)).toEqual(["草稿已保存。"]);
  vi.advanceTimersByTime(10_000);
  expect(current).toEqual([]);
  notices.notify("预览失败。", undefined, "editor-preview", { persistent: true });
  notices.dismissKey("editor-preview");
  expect(current).toEqual([]);
  unsubscribe();
});

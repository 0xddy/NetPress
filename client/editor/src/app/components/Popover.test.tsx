import { render } from "preact";
import { expect, it, vi } from "vitest";
import { Popover } from "./Popover";

it("弹层挂载及更新后立即响应 Escape 和外部点击，卸载后移除监听", () => {
  const host = document.createElement("div");
  const anchor = document.createElement("button");
  document.body.append(host, anchor);
  const firstClose = vi.fn();
  const nextClose = vi.fn();
  const show = (onClose: () => void) =>
    render(
      <Popover anchor={anchor} onClose={onClose}>
        <button type="button" role="menuitemcheckbox" disabled>
          固定选项
        </button>
        <button type="button">选择</button>
      </Popover>,
      host,
    );
  const escape = () =>
    document
      .querySelector(".npe-c-popover button:not(:disabled)")!
      .dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
  try {
    show(firstClose);
    expect(document.activeElement?.textContent).toBe("选择");
    escape();
    expect(firstClose).toHaveBeenCalledTimes(1);
    expect(document.activeElement).toBe(anchor);

    show(nextClose);
    escape();
    expect(firstClose).toHaveBeenCalledTimes(1);
    expect(nextClose).toHaveBeenCalledTimes(1);
    document.body.dispatchEvent(new MouseEvent("mousedown", { bubbles: true }));
    expect(nextClose).toHaveBeenCalledTimes(2);

    render(null, host);
    document.body.dispatchEvent(new MouseEvent("mousedown", { bubbles: true }));
    expect(nextClose).toHaveBeenCalledTimes(2);
  } finally {
    render(null, host);
    host.remove();
    anchor.remove();
  }
});

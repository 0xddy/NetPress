import { render } from "preact";
import { useRef, useState } from "preact/hooks";
import { act } from "preact/test-utils";
import { expect, it, vi } from "vitest";
import { Modal } from "./Modal";
import { MenuContent } from "./DropdownMenu";
import { place, Popover } from "./Popover";

it("文章格式弹层在同一侧按视口选择顶边或底边", () => {
  const position = (top: number) =>
    place(new DOMRect(1176, top, 248, 32), { width: 280, height: 340 }, "left-start", 36, {
      width: 1440,
      height: 900,
    });
  expect(position(565)).toEqual({ left: 860, top: 257, side: "left" });
  expect(position(485)).toEqual({ left: 860, top: 485, side: "left" });
});

it("弹层挂载及更新后立即响应 Escape 和外部点击，卸载后移除监听", () => {
  const host = document.createElement("div");
  const anchor = document.createElement("button");
  const modalHost = document.createElement("div");
  const article = document.createElement("div");
  article.className = "npe-app";
  article.setAttribute("inert", "");
  article.innerHTML = '<div class="npe-app__popovers"></div>';
  const template = document.createElement("div");
  template.className = "npe-app";
  const slot = document.createElement("div");
  slot.className = "npe-app__popovers";
  template.append(host, anchor, slot);
  document.body.append(article, template, modalHost);
  const firstClose = vi.fn();
  const nextClose = vi.fn();
  const show = (onClose: () => void, leadingGroup = true) =>
    render(
      <Popover anchor={anchor} onClose={onClose}>
        <MenuContent
          groups={[
            ...(leadingGroup ? [{ items: [{ id: "fixed", label: "固定选项", checked: false, disabled: true }] }] : []),
            { items: [{ id: "choose", label: "选择" }] },
          ]}
          onClose={onClose}
        />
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
    expect(slot.querySelector(".npe-c-popover")).not.toBeNull();
    expect(article.querySelector(".npe-c-popover")).toBeNull();
    const trigger = document.querySelector<HTMLButtonElement>(
      ".npe-c-popover button:not(:disabled)",
    )!;
    trigger.focus();
    const closeDialog = vi.fn();
    render(
      <Modal title="编辑" onClose={closeDialog} dismissOnEscape={false}>
        正文
      </Modal>,
      modalHost,
    );
    show(nextClose, false);
    expect(trigger.isConnected).toBe(true);
    document.activeElement!.dispatchEvent(
      new KeyboardEvent("keydown", { key: "Escape", bubbles: true }),
    );
    expect(closeDialog).not.toHaveBeenCalled();
    expect(nextClose).not.toHaveBeenCalled();
    render(null, modalHost);
    show(nextClose);
    expect(document.querySelector('[role="menuitem"]')).toBe(trigger);
    expect(document.activeElement).toBe(trigger);
    escape();
    expect(firstClose).toHaveBeenCalledTimes(1);
    expect(nextClose).toHaveBeenCalledTimes(1);
    document.body.dispatchEvent(new MouseEvent("mousedown", { bubbles: true }));
    expect(nextClose).toHaveBeenCalledTimes(2);

    render(null, host);
    document.body.dispatchEvent(new MouseEvent("mousedown", { bubbles: true }));
    expect(nextClose).toHaveBeenCalledTimes(2);
  } finally {
    render(null, modalHost);
    modalHost.remove();
    render(null, host);
    host.remove();
    anchor.remove();
    template.remove();
    article.remove();
  }
});

it("两级 portal 弹层内操作不关闭父层，Tab 循环与 Escape 逐层返回焦点", async () => {
  const host = document.createElement("div");
  const anchor = document.createElement("button");
  document.body.append(host, anchor);
  const closeParent = vi.fn();
  const rectangles = vi
    .spyOn(HTMLElement.prototype, "getClientRects")
    .mockReturnValue([new DOMRect()] as unknown as DOMRectList);
  function Nested() {
    const [open, setOpen] = useState(false);
    const childAnchor = useRef<HTMLButtonElement>(null);
    return (
      <Popover anchor={anchor} trapFocus onClose={closeParent}>
        <button type="button" ref={childAnchor} onClick={() => setOpen(true)}>
          自定义
        </button>
        <button type="button">清除</button>
        {open && (
          <Popover anchor={childAnchor.current} trapFocus onClose={() => setOpen(false)}>
            <button type="button">色相</button>
            <button type="button">复制</button>
          </Popover>
        )}
      </Popover>
    );
  }
  const button = (text: string) =>
    [...document.querySelectorAll<HTMLButtonElement>("button")].find(
      (element) => element.textContent === text,
    )!;
  try {
    await act(() => render(<Nested />, host));
    await act(() => button("自定义").click());
    expect(document.querySelectorAll(".npe-c-popover")).toHaveLength(2);
    expect(document.activeElement).toBe(button("色相"));
    button("色相").dispatchEvent(new MouseEvent("mousedown", { bubbles: true }));
    expect(closeParent).not.toHaveBeenCalled();
    button("复制").focus();
    button("复制").dispatchEvent(
      new KeyboardEvent("keydown", { key: "Tab", bubbles: true, cancelable: true }),
    );
    expect(document.activeElement).toBe(button("色相"));
    button("色相").dispatchEvent(
      new KeyboardEvent("keydown", { key: "Tab", shiftKey: true, bubbles: true, cancelable: true }),
    );
    expect(document.activeElement).toBe(button("复制"));
    await act(() => {
      button("复制").dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    });
    expect(document.querySelectorAll(".npe-c-popover")).toHaveLength(1);
    expect(closeParent).not.toHaveBeenCalled();
    expect(document.activeElement).toBe(button("自定义"));
    button("自定义").dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    expect(closeParent).toHaveBeenCalledTimes(1);
    expect(document.activeElement).toBe(anchor);
  } finally {
    render(null, host);
    rectangles.mockRestore();
    host.remove();
    anchor.remove();
  }
});

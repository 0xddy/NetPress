import { beforeEach, describe, expect, it } from "vitest";

// jsdom 没有 Element.animate：动画全部跳过，直接到终态——这里测的是开合的状态与还原，不是动画本身
const { closeDetails, init, openDetails } = await import("./slide");

init();

function click(el: Element): void {
  el.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, button: 0 }));
}

describe("details[data-np-slide]", () => {
  beforeEach(() => {
    document.body.innerHTML = `
      <details id="a" name="g" data-np-slide="150" open><summary>甲</summary><div>甲的内容</div></details>
      <details id="b" name="g" data-np-slide="150"><summary>乙</summary><div>乙的内容</div></details>
      <details id="c" data-np-slide><summary>编辑</summary><div class="panel">面板</div></details>`;
  });

  it("点 summary 接管开合", () => {
    const c = document.getElementById("c") as HTMLDetailsElement;
    click(c.querySelector("summary")!);
    expect(c.open).toBe(true);
    click(c.querySelector("summary")!);
    expect(c.open).toBe(false);
  });

  it("同名组里打开一个，其余收起，name 挂回去", async () => {
    const a = document.getElementById("a") as HTMLDetailsElement;
    const b = document.getElementById("b") as HTMLDetailsElement;
    await openDetails(b);
    expect(b.open).toBe(true);
    expect(a.open).toBe(false);
    expect(b.getAttribute("name")).toBe("g");
  });

  it("closeDetails 收起并去掉 is-closing", async () => {
    const a = document.getElementById("a") as HTMLDetailsElement;
    await closeDetails(a);
    expect(a.open).toBe(false);
    expect(a.classList.contains("is-closing")).toBe(false);
  });
});

describe("[data-np-slide-toggle] 与 [data-np-slide-cancel]", () => {
  beforeEach(() => {
    document.body.innerHTML = `
      <li data-np-slide-owner>
        <a href="/x?item=1" data-np-slide-toggle="s1" aria-expanded="false">编辑</a>
        <div id="s1" hidden>
          <input name="label" value="首页">
          <a href="/x" data-np-slide-cancel="s1">取消</a>
        </div>
      </li>`;
  });

  it("就地展开 / 收起，切 aria-expanded 与 is-open，不导航", () => {
    const toggle = document.querySelector<HTMLAnchorElement>("[data-np-slide-toggle]")!;
    const panel = document.getElementById("s1")!;
    const event = new MouseEvent("click", { bubbles: true, cancelable: true, button: 0 });
    toggle.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);
    expect(panel.hidden).toBe(false);
    expect(toggle.getAttribute("aria-expanded")).toBe("true");
    expect(document.querySelector("li")!.classList.contains("is-open")).toBe(true);
    click(toggle);
    expect(panel.hidden).toBe(true);
    expect(toggle.getAttribute("aria-expanded")).toBe("false");
  });

  it("取消：值还原成页面加载时的、直接藏起来", () => {
    const toggle = document.querySelector<HTMLAnchorElement>("[data-np-slide-toggle]")!;
    click(toggle);
    const input = document.querySelector<HTMLInputElement>("input[name=label]")!;
    input.value = "临时";
    click(document.querySelector("[data-np-slide-cancel]")!);
    expect(input.value).toBe("首页");
    expect(document.getElementById("s1")!.hidden).toBe(true);
    expect(toggle.getAttribute("aria-expanded")).toBe("false");
    expect(document.querySelector("li")!.classList.contains("is-open")).toBe(false);
  });
});

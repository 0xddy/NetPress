import { beforeEach, describe, expect, it } from "vitest";

// jsdom 没有 Element.animate：slideDown / slideUp 直接到终态——这里测的是 comment.js 的那几步（展开后聚焦、确定校验与改写、取消还原、焦点回到「编辑」）
const slide = await import("./slide");
const { init } = await import("./comment-edit");

slide.init();

function click(el: Element): void {
  el.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, button: 0 }));
}

const tick = (): Promise<void> => new Promise((resolve) => setTimeout(resolve, 0));

// 同服务端渲染的「保存」框（CommentEdit.razor）的两行
function render(): void {
  const months = Array.from({ length: 12 }, (_, i) => {
    const value = String(i + 1).padStart(2, "0");
    return `<option value="${value}" data-text="${i + 1} 月"${i === 9 ? " selected" : ""}>${i + 1} 月</option>`;
  }).join("");
  document.body.innerHTML = `
    <form data-np-comment-edit>
      <div class="pg-misc">
        <span data-np-cedit-label>提交于：<b>2026 年 10 月 25 日 15:14</b></span>
        <details class="pg-misc__edit" data-np-slide data-np-cedit-date>
          <summary>编辑<span class="np-sr">日期和时间</span></summary>
          <div class="pg-misc__panel">
            <fieldset data-np-cedit-wrap>
              <input name="aa" value="2026" /> 年 <select name="mm">${months}</select> <input name="jj" value="25" /> 日
              <input name="hh" value="15" />:<input name="mn" value="14" />
            </fieldset>
            <p><button type="button" data-np-cedit-ok>确定</button><button type="button" data-np-cedit-cancel>取消</button></p>
          </div>
        </details>
      </div>
      <div class="pg-misc">
        <span data-np-cedit-label>回复给：<b><a href="/p#comment-1">王磊</a></b></span>
        <details class="pg-misc__edit" data-np-slide data-np-cedit-parent>
          <summary>编辑<span class="np-sr">上级评论</span></summary>
          <fieldset class="pg-misc__panel">
            <label for="parent">上级评论</label>
            <select id="parent" name="parent">
              <option value="0">无（顶级评论）</option>
              <option value="1" data-author="王磊" selected>王磊: 登山杖选碳纤维还是铝合金？</option>
              <option value="2" data-author="张先生">张先生: 十一月上山还能露营吗？</option>
            </select>
            <p><button type="button" data-np-cedit-ok>确定</button><button type="button" data-np-cedit-cancel>取消</button></p>
          </fieldset>
        </details>
      </div>
      <textarea id="body"></textarea>
      <div data-np-qt="body"></div>
    </form>`;
  init();
}

const $ = <E extends Element = HTMLElement>(selector: string): E =>
  document.querySelector<E>(selector)!;

describe("编辑评论：提交于", () => {
  beforeEach(render);

  it("点「编辑」展开，展开完聚焦年", async () => {
    const details = $<HTMLDetailsElement>("details[data-np-cedit-date]");
    click(details.querySelector("summary")!);
    expect(details.open).toBe(true);
    await tick();
    expect(document.activeElement).toBe($("[name=aa]"));
  });

  it("确定：日期对不上标红、不收起；改对了改写那一行、收起、焦点回到「编辑」", async () => {
    const details = $<HTMLDetailsElement>("details[data-np-cedit-date]");
    click(details.querySelector("summary")!);
    $<HTMLSelectElement>("[name=mm]").value = "02";
    $<HTMLInputElement>("[name=jj]").value = "31";
    click(details.querySelector("[data-np-cedit-ok]")!);
    expect(details.open).toBe(true);
    expect($("[data-np-cedit-wrap]").classList.contains("is-invalid")).toBe(true);
    expect($("[name=jj]").getAttribute("aria-invalid")).toBe("true");

    // 时不在比对之列（同 comment.js）；时分补两位、日去掉前导零、月取 data-text
    $<HTMLSelectElement>("[name=mm]").value = "03";
    $<HTMLInputElement>("[name=jj]").value = "05";
    $<HTMLInputElement>("[name=hh]").value = "7";
    $<HTMLInputElement>("[name=mn]").value = "3";
    click(details.querySelector("[data-np-cedit-ok]")!);
    await tick();
    expect(details.open).toBe(false);
    expect($("[data-np-cedit-wrap]").classList.contains("is-invalid")).toBe(false);
    expect($("[name=jj]").hasAttribute("aria-invalid")).toBe(false);
    expect(details.parentElement!.querySelector("[data-np-cedit-label]")!.innerHTML).toBe(
      "提交于： <b>2026 年 3 月 5 日 07:03</b> ",
    );
    expect(document.activeElement).toBe(details.querySelector("summary"));
  });

  it("取消：值与那一行还原，收起，焦点回到「编辑」", async () => {
    const details = $<HTMLDetailsElement>("details[data-np-cedit-date]");
    const label = details.parentElement!.querySelector("[data-np-cedit-label]")!;
    click(details.querySelector("summary")!);
    $<HTMLInputElement>("[name=aa]").value = "2020";
    $<HTMLSelectElement>("[name=mm]").value = "01";
    click(details.querySelector("[data-np-cedit-ok]")!);
    expect(label.textContent).toBe("提交于： 2020 年 1 月 25 日 15:14 ");
    click(details.querySelector("summary")!);
    click(details.querySelector("[data-np-cedit-cancel]")!);
    await tick();
    expect(details.open).toBe(false);
    expect($<HTMLInputElement>("[name=aa]").value).toBe("2026");
    expect($<HTMLSelectElement>("[name=mm]").value).toBe("10");
    expect(label.innerHTML).toBe("提交于：<b>2026 年 10 月 25 日 15:14</b>");
    expect(document.activeElement).toBe(details.querySelector("summary"));
  });
});

describe("编辑评论：回复给", () => {
  beforeEach(render);

  it("展开后聚焦下拉；确定写作者名（选「无」写「无」），取消还原", async () => {
    const details = $<HTMLDetailsElement>("details[data-np-cedit-parent]");
    const label = details.parentElement!.querySelector("[data-np-cedit-label]")!;
    click(details.querySelector("summary")!);
    await tick();
    expect(document.activeElement).toBe($("#parent"));

    $<HTMLSelectElement>("#parent").value = "2";
    click(details.querySelector("[data-np-cedit-ok]")!);
    expect(label.innerHTML).toBe("回复给：<b>张先生</b>");
    expect(details.open).toBe(false);
    expect(document.activeElement).toBe(details.querySelector("summary"));

    click(details.querySelector("summary")!);
    $<HTMLSelectElement>("#parent").value = "0";
    click(details.querySelector("[data-np-cedit-ok]")!);
    expect(label.innerHTML).toBe("回复给：<b>无</b>");

    click(details.querySelector("summary")!);
    click(details.querySelector("[data-np-cedit-cancel]")!);
    expect($<HTMLSelectElement>("#parent").value).toBe("1");
    expect(label.innerHTML).toBe('回复给：<b><a href="/p#comment-1">王磊</a></b>');
  });
});

describe("编辑评论：快捷标签", () => {
  beforeEach(render);

  it("画出评论能存的行内标签与「关闭标签」", () => {
    const labels = Array.from(document.querySelectorAll("[data-np-qt] button")).map(
      (b) => b.textContent,
    );
    expect(labels).toEqual(["b", "i", "link", "del", "ins", "code", "关闭标签"]);
    init();
    expect(document.querySelectorAll("[data-np-qt] button")).toHaveLength(7);
  });
});

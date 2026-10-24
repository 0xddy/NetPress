import { render } from "preact";
import { act } from "preact/test-utils";
import { afterEach, describe, expect, it } from "vitest";
import { createCanvas } from "../canvas/create";
import { CORE_BLOCKS } from "../schema/definitions";
import { Bar } from "./Bar";
import { createStore } from "./store";

let mounts: HTMLElement[] = [];

function setup() {
  const host = document.createElement("div");
  const ui = document.createElement("div");
  document.body.append(host, ui);
  mounts.push(host, ui);
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: [{ id: "a", type: "core/paragraph", attrs: { text: "一段文字" } }] },
  });
  const store = createStore(canvas, null);
  canvas.view.setProps({
    dispatchTransaction(tr) {
      canvas.view.updateState(canvas.view.state.apply(tr));
      store.notify(tr);
    },
  });
  const said: string[] = [];
  // act 把 useEffect 冲掉：工具条是靠 useEditorState 订阅状态源才会重画的
  act(() => {
    render(
      <Bar
        store={store}
        inserterOpen={false}
        onInsert={() => {}}
        listViewOpen={false}
        onToggleListView={() => {}}
        onShortcuts={() => {}}
        announce={(text) => said.push(text)}
      />,
      ui,
    );
  });
  return { canvas, ui, said };
}

afterEach(() => {
  for (const el of mounts) el.remove();
  mounts = [];
});

function click(root: ParentNode, label: string): void {
  const button = root.querySelector<HTMLElement>(`[aria-label="${label}"]`);
  if (!button) throw new Error(`没有「${label}」`);
  act(() => {
    button.dispatchEvent(new MouseEvent("click", { bubbles: true }));
  });
}

describe("编辑器工具条", () => {
  it("撤销 / 重做播报一句；没东西可撤时按钮禁用", () => {
    const { canvas, ui, said } = setup();
    const undoButton = () => ui.querySelector<HTMLButtonElement>('[aria-label="撤销"]')!;
    expect(undoButton().disabled).toBe(true);

    act(() => {
      canvas.view.dispatch(canvas.view.state.tr.insertText("改", 1));
    });
    expect(undoButton().disabled).toBe(false);

    click(ui, "撤销");
    click(ui, "重做");
    expect(said).toEqual(["已撤销", "已重做"]);
    expect(canvas.view.state.doc.textContent).toBe("改一段文字");
  });
});

import type { VNode } from "preact";
import { render } from "preact";
import { act } from "preact/test-utils";
import { afterEach, describe, expect, it } from "vitest";
import { MediaControl } from "@netpress/editor-sdk";
import type { MediaValue } from "@netpress/editor-sdk";

const hosts: HTMLElement[] = [];

function mount(ui: VNode): HTMLElement {
  const host = document.createElement("div");
  document.body.append(host);
  hosts.push(host);
  act(() => {
    render(ui, host);
  });
  return host;
}

function button(host: HTMLElement, text: string): HTMLButtonElement {
  const found = [...host.querySelectorAll<HTMLButtonElement>("button")].find(
    (element) => element.textContent === text,
  );
  if (!found) throw new Error(`界面上没有「${text}」`);
  return found;
}

async function click(element: HTMLElement): Promise<void> {
  await act(async () => {
    element.dispatchEvent(new MouseEvent("click", { bubbles: true }));
    await Promise.resolve();
    await Promise.resolve();
  });
}

afterEach(() => {
  while (hosts.length > 0) render(null, hosts.pop()!);
  document.body.innerHTML = "";
  delete window.npui;
});

describe("媒体控件", () => {
  it("没选时画图标与「没有选」，按钮是「选择」", () => {
    window.npui = { pickMedia: () => Promise.resolve(null) };
    const host = mount(<MediaControl id="g-img" label="媒体" value={null} onChange={() => {}} />);
    expect(host.querySelector(".npe-pick__icon")).not.toBeNull();
    expect(host.querySelector(".npe-pick__name")?.textContent).toBe("没有选");
    expect(button(host, "选择")).not.toBeNull();
    expect(host.querySelector("span.np-label")?.textContent).toBe("媒体");
  });

  it("有媒体时画缩略图、文件名与尺寸，「移除」给 null", async () => {
    window.npui = { pickMedia: () => Promise.resolve(null) };
    const seen: (number | null)[] = [];
    const media: MediaValue = {
      id: 12,
      url: "/media/qinling.jpg",
      thumbUrl: "/media/qinling-thumb.jpg",
      name: "qinling-autumn.jpg",
      width: 2400,
      height: 1600,
    };
    const host = mount(
      <MediaControl
        id="g-img"
        label="媒体"
        value={12}
        media={media}
        onChange={(v) => seen.push(v)}
      />,
    );
    const img = host.querySelector<HTMLImageElement>("img.npe-pick__thumb");
    expect(img?.getAttribute("src")).toBe("/media/qinling-thumb.jpg");
    expect(host.querySelector(".npe-pick__name")?.textContent).toBe("qinling-autumn.jpg");
    expect(host.querySelector(".npe-pick__meta")?.textContent).toBe("2400 × 1600");
    await click(button(host, "移除"));
    expect(seen).toEqual([null]);
  });

  it("只有 ID 时显示「媒体 #id」", () => {
    window.npui = { pickMedia: () => Promise.resolve(null) };
    const host = mount(<MediaControl id="g-img" label="媒体" value={9} onChange={() => {}} />);
    expect(host.querySelector(".npe-pick__name")?.textContent).toBe("媒体 #9");
    expect(button(host, "更换")).not.toBeNull();
  });

  it("走 npui 的选择器：提交 ID 并把整项交出去", async () => {
    const asked: unknown[] = [];
    window.npui = {
      pickMedia: (options) => {
        asked.push(options);
        return Promise.resolve([
          {
            id: 7,
            url: "/media/a.jpg",
            thumbUrl: "/media/a-thumb.jpg",
            title: "照片 A",
            width: 800,
            height: 600,
          },
        ]);
      },
    };
    const ids: (number | null)[] = [];
    const picked: MediaValue[] = [];
    const host = mount(
      <MediaControl
        id="g-img"
        label="媒体"
        mime="image/"
        value={null}
        onChange={(v) => ids.push(v)}
        onPick={(m) => picked.push(m)}
      />,
    );
    await click(button(host, "选择"));
    expect(asked).toEqual([{ mime: "image/" }]);
    expect(ids).toEqual([7]);
    expect(picked).toEqual([
      {
        id: 7,
        url: "/media/a.jpg",
        thumbUrl: "/media/a-thumb.jpg",
        name: "照片 A",
        width: 800,
        height: 600,
      },
    ]);
  });

  it("取消选择什么都不提交", async () => {
    window.npui = { pickMedia: () => Promise.resolve(null) };
    const ids: (number | null)[] = [];
    const host = mount(
      <MediaControl id="g-img" label="媒体" value={null} onChange={(v) => ids.push(v)} />,
    );
    await click(button(host, "选择"));
    expect(ids).toEqual([]);
  });

  it("带上「上传至」，并把「附件显示设置」交出去", async () => {
    const asked: unknown[] = [];
    window.npui = {
      pickMedia: (options) => {
        asked.push(options);
        return Promise.resolve([
          {
            id: 7,
            url: "/media/a.jpg",
            title: "照片 A",
            width: 800,
            height: 600,
            variants: { thumbnail: { url: "/media/a-150x150.jpg", width: 150, height: 150 } },
            align: "left",
            link: "custom",
            linkUrl: "https://example.com/a",
            size: "thumbnail",
          },
        ]);
      },
    };
    const picked: MediaValue[] = [];
    const host = mount(
      <MediaControl
        id="g-img"
        label="媒体"
        mime="image/"
        attachedTo={42}
        value={null}
        onChange={() => {}}
        onPick={(m) => picked.push(m)}
      />,
    );
    await click(button(host, "选择"));
    expect(asked).toEqual([{ mime: "image/", attachedTo: 42 }]);
    expect(picked[0]?.display).toEqual({
      align: "left",
      link: "custom",
      linkUrl: "https://example.com/a",
      size: "thumbnail",
    });
    expect(picked[0]?.variants?.["thumbnail"]?.url).toBe("/media/a-150x150.jpg");
  });

  it("没有 npui 时退化成媒体 ID 输入框", () => {
    const ids: (number | null)[] = [];
    const host = mount(
      <MediaControl id="g-img" label="媒体" value={null} onChange={(v) => ids.push(v)} />,
    );
    expect(host.querySelector(".npe-pick")).toBeNull();
    const element = host.querySelector<HTMLInputElement>("input[type=number]");
    expect(element).not.toBeNull();
    expect(host.querySelector("label.np-label")?.getAttribute("for")).toBe("g-img");
    act(() => {
      element!.value = "15";
      element!.dispatchEvent(new Event("input", { bubbles: true }));
    });
    expect(ids).toEqual([15]);
  });
});

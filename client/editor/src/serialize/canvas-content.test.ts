import { cleanPastedHtml } from "../paste/html";
import { DOMParser, DOMSerializer } from "prosemirror-model";
import { describe, expect, it } from "vitest";
import { TABLE_CELL, TABLE_ROW } from "../schema/canvas";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema, nodeName } from "../schema/schema";
import { createCodec, docToTree, treeToDoc } from "./json";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));

function roundTrip(json: string): string {
  return JSON.stringify(docToTree(codec, treeToDoc(codec, JSON.parse(json))));
}

function html(json: string): string {
  const doc = treeToDoc(codec, JSON.parse(json));
  const container = document.createElement("div");
  container.appendChild(DOMSerializer.fromSchema(schema).serializeFragment(doc.content));
  return container.innerHTML;
}

describe("画布侧展开的内容往返", () => {
  it("媒体与文字保留唯一正文容器，DOM与JSON往返均不把媒体复制成子块", () => {
    const finite = { v: 1 as const, blocks: [
      { id: "details-finite", type: "core/details", attrs: { summary: "保留<strong>摘要</strong>", name: "互斥组", allowedBlocks: [] }, children: [{ id: "details-body", type: "core/paragraph", attrs: { text: "正文" } }] },
      { id: "tabs-finite", type: "core/tabs", children: [{ id: "tabs-list", type: "core/tab-list", attrs: { tabs: [{ label: "<em>标签</em>", extra: "保留" }] } }, { id: "tabs-panels", type: "core/tab-panels", children: [{ id: "tabs-panel", type: "core/tab-panel", attrs: { label: "<em>标签</em>" }, children: [{ id: "tab-body", type: "core/paragraph", attrs: { text: "内容" } }] }] }] },
      { id: "accordion-background", type: "core/accordion", attrs: { backgroundImage: { url: "/background.jpg", id: 9 }, backgroundSize: "contain", backgroundPosition: "25% 75%", backgroundRepeat: "no-repeat", backgroundAttachment: "fixed" }, children: [{ id: "background-item", type: "core/accordion-item", children: [{ id: "background-heading", type: "core/accordion-heading", attrs: { title: "标题" } }, { id: "background-panel", type: "core/accordion-panel", attrs: { allowedBlocks: [] }, children: [{ id: "background-existing", type: "core/heading", attrs: { text: "限制不会删除旧正文" } }] }] }] },
    ] };
    finite.blocks.push({ id: "file-native", type: "core/file", attrs: { media: 23, href: "/manual.pdf", fileName: "<strong>手册</strong>", downloadButtonText: "<em>下载</em>", textLinkHref: "/attachment/23", textLinkTarget: "_blank", displayPreview: true, previewHeight: 1800, fileId: "wp-block-file--media-file-native", future: { keep: true }, lock: { move: true } } } as typeof finite.blocks[number]);
    const finiteDoc = treeToDoc(codec, finite);
    expect(finiteDoc.firstChild!.firstChild!.type.name).toBe("np_details_summary");
    expect(finiteDoc.child(1).firstChild!.firstChild!.type.name).toBe("np_tab_label");
    expect(finiteDoc.child(3).childCount).toBe(2);
    expect(finiteDoc.child(3).firstChild!.type.allowsMarkType(schema.marks.link!)).toBe(false);
    expect(docToTree(codec, finiteDoc)).toEqual(finite);
    expect(docToTree(codec, finiteDoc).blocks[3]!.children).toBeUndefined();
    for (const previewHeight of [0, .5, 199.5, 2600.5]) {
      const stored = { v: 1 as const, blocks: [{ id: "file-height", type: "core/file", attrs: { href: "/height.pdf", previewHeight } }] };
      expect(docToTree(codec, treeToDoc(codec, stored))).toEqual(stored);
      const pastedFile = document.createElement("div");
      pastedFile.innerHTML = `<div class="wp-block-file"><object style="height:${previewHeight}px"></object><a href="/height.pdf">File</a><a download href="/height.pdf">Download</a></div>`;
      expect(DOMParser.fromSchema(schema).parse(pastedFile).firstChild!.attrs.previewHeight).toBe(previewHeight);
    }
    expect(docToTree(codec, treeToDoc(codec, { v: 1, blocks: [{ id: "empty-tabs", type: "core/tabs" }] })).blocks[0]!.children).toBeUndefined();
    const source = { v: 1, blocks: [{
      id: "media-text", type: "core/media-text",
      attrs: { mediaId: 7, mediaType: "image", mediaUrl: "/keep.jpg", mediaAlt: "保留图片", mediaPosition: "right", mediaWidth: 35, imageFill: true, focalPoint: { x: .25, y: .8 }, href: "/target", linkTarget: "_blank" },
      children: [{ id: "body", type: "core/paragraph", attrs: { text: "保留<strong>正文</strong>" } }],
    }] };
    const input = JSON.stringify(source);
    expect(JSON.parse(roundTrip(input))).toEqual(source);
    const container = document.createElement("div");
    container.innerHTML = cleanPastedHtml(html(input));
    const wrapper = container.querySelector<HTMLElement>(".np-media-text")!;
    expect(wrapper.firstElementChild!.className).toBe("np-media-text__content");
    expect(wrapper.style.gridTemplateColumns).toBe("auto 35%");
    expect(wrapper.querySelector("figure img")!.getAttribute("src")).toBe("/keep.jpg");
    const pasted = docToTree(codec, DOMParser.fromSchema(schema).parse(container));
    expect(pasted.blocks).toHaveLength(1);
    expect(pasted.blocks[0]!.type).toBe("core/media-text");
    expect(pasted.blocks[0]!.children).toHaveLength(1);
    expect(pasted.blocks[0]!.children![0]!.attrs!.text).toBe("保留<strong>正文</strong>");
    expect(pasted.blocks[0]!.attrs).toMatchObject({ mediaId: 7, mediaUrl: "/keep.jpg", mediaAlt: "保留图片", mediaWidth: 35, mediaPosition: "right", href: "/target", linkTarget: "_blank", focalPoint: { x: .25, y: .8 } });
  });

  it("跨行跨列的表格保留实际格和被覆盖的空行，粘贴再保存不补出额外单元格", () => {
    const container = document.createElement("div");
    container.innerHTML = cleanPastedHtml(
      '<table><thead><tr><th colspan="2" rowspan="9">表头</th></tr></thead><tbody><tr><td rowspan="0" colspan="2" class="has-text-align-right"><b>正文</b></td></tr><tr></tr></tbody></table>',
    );
    const tree = docToTree(codec, DOMParser.fromSchema(schema).parse(container));
    expect(tree.blocks[0]?.attrs?.rows).toEqual([
      { cells: ["表头"], spans: [{ colspan: 2 }] },
      {
        cells: ["<strong>正文</strong>"],
        alignments: ["right"],
        spans: [{ colspan: 2, rowspan: 2 }],
      },
      { cells: [] },
    ]);
    const stored = JSON.stringify(tree);
    expect(roundTrip(stored)).toBe(stored);
    expect(html(stored)).toContain(
      '<td class="has-text-align-right" colspan="2" rowspan="2"><strong>正文</strong></td>',
    );
  });
  it("图片的说明是节点内容，往返字节相同，空说明不输出", () => {
    const json =
      '{"v":1,"blocks":[{"id":"a","type":"core/image","attrs":{"src":"/a.png","alt":"图","caption":"秦岭 <strong>秋</strong>"}}]}';
    expect(roundTrip(json)).toBe(json);
    const doc = treeToDoc(codec, JSON.parse(json));
    const image = doc.child(0);
    expect(image.type.name).toBe(nodeName("core/image"));
    expect("caption" in image.attrs).toBe(false);
    expect(image.textContent).toBe("秦岭 秋");
    expect(image.isTextblock).toBe(true);

    const bare = '{"v":1,"blocks":[{"id":"b","type":"core/image","attrs":{"src":"/b.png"}}]}';
    expect(roundTrip(bare)).toBe(bare);
  });

  it("图片画成 figure > img + figcaption，带前台类名", () => {
    expect(
      html(
        '{"v":1,"blocks":[{"id":"a","type":"core/image","attrs":{"src":"/a.png","alt":"图","caption":"说","align":"wide"}}]}',
      ),
    ).toBe(
      '<figure class="npe-image np-image alignwide" data-align="wide"><img src="/a.png" alt="图" draggable="false"><figcaption class="npe-caption">说</figcaption></figure>',
    );
    const container = document.createElement("div");
    const attrs = {
      src: "/a.png",
      alt: "图",
      link: "/read",
      linkTarget: "_blank",
      rel: "ugc OpEnEr",
      linkClass: "from-archive",
    };
    container.innerHTML = cleanPastedHtml(
      html(JSON.stringify({ v: 1, blocks: [{ type: "core/image", attrs }] })),
    );
    expect(
      docToTree(codec, DOMParser.fromSchema(schema).parse(container)).blocks[0]?.attrs,
    ).toMatchObject({ ...attrs, rel: "ugc" });
  });

  it("图集的说明同样是内容；items 留在属性里", () => {
    const json =
      '{"v":1,"blocks":[{"id":"g","type":"core/gallery","attrs":{"items":[3,5],"columns":2,"caption":"<em>两张</em>"}}]}';
    const gallery = treeToDoc(codec, JSON.parse(json)).child(0);
    expect(gallery.attrs.items).toEqual([3, 5]);
    expect(gallery.textContent).toBe("两张");
    const upgraded = JSON.parse(roundTrip(json));
    const children = upgraded.blocks[0].children;
    expect(
      children.map((child: { type: string; attrs: { media: number } }) => [
        child.type,
        child.attrs.media,
      ]),
    ).toEqual([
      ["core/image", 3],
      ["core/image", 5],
    ]);
    expect(new Set(children.map((child: { id: string }) => child.id)).size).toBe(2);
    expect(upgraded.blocks[0].attrs).toEqual(JSON.parse(json).blocks[0].attrs);
    expect(roundTrip(JSON.stringify(upgraded))).toBe(JSON.stringify(upgraded));
    const container = document.createElement("div");
    container.innerHTML =
      '<figure class="wp-block-gallery columns-2"><figure><img src="/a.png"><figcaption>子说明</figcaption></figure><figure><img src="/b.png"></figure><figcaption>总说明</figcaption></figure>';
    const pasted = docToTree(codec, DOMParser.fromSchema(schema).parse(container)).blocks[0]!;
    expect(pasted.type).toBe("core/gallery");
    expect(pasted.attrs?.caption).toBe("总说明");
    expect(pasted.children?.map((child) => [child.attrs?.src, child.attrs?.caption])).toEqual([
      ["/a.png", "子说明"],
      ["/b.png", undefined],
    ]);
  });

  it("表格的 rows 变成行 / 格节点，往返字节相同；空表给 1 × 1", () => {
    const json =
      '{"v":1,"blocks":[{"id":"t","type":"core/table","attrs":{"rows":[{"cells":["甲","<strong>乙</strong>"]},{"cells":["1","2"]}],"hasHeader":true}}]}';
    expect(roundTrip(json)).toBe(json);
    const table = treeToDoc(codec, JSON.parse(json)).child(0);
    expect(table.childCount).toBe(2);
    expect(table.child(0).type.name).toBe(TABLE_ROW);
    expect(table.child(0).child(1).type.name).toBe(TABLE_CELL);
    expect(
      table
        .child(0)
        .child(1)
        .firstChild?.marks.map((m) => m.type.name),
    ).toEqual(["strong"]);
    expect("rows" in table.attrs).toBe(false);

    const empty = treeToDoc(
      codec,
      JSON.parse('{"v":1,"blocks":[{"id":"e","type":"core/table"}]}'),
    ).child(0);
    expect(empty.childCount).toBe(1);
    expect(empty.child(0).childCount).toBe(1);
    expect(
      docToTree(codec, treeToDoc(codec, { v: 1, blocks: [{ id: "e", type: "core/table" }] })),
    ).toEqual({
      v: 1,
      blocks: [{ id: "e", type: "core/table", attrs: { rows: [{ cells: [""] }] } }],
    });
  });

  it("表格画成 figure.np-block-table > table，保留表头、页脚与固定布局属性", () => {
    const container = document.createElement("div");
    container.innerHTML = html(
      '{"v":1,"blocks":[{"id":"t","type":"core/table","attrs":{"rows":[{"cells":["a","b"]}],"hasHeader":true}}]}',
    );
    expect(container.children).toHaveLength(1);
    const figure = container.firstElementChild!;
    expect(figure.tagName).toBe("FIGURE");
    expect(figure.className).toBe("np-block-table");
    expect(figure.children).toHaveLength(1);
    const table = figure.querySelector(":scope > table")!;
    expect(Object.fromEntries([...table.attributes].map(({ name, value }) => [name, value]))).toEqual({
      class: "npe-table np-table",
      "data-header": "",
      "data-footer-rows": "0",
      "data-fixed-layout": "false",
    });
    expect(table.innerHTML).toBe("<tbody><tr><td>a</td><td>b</td></tr></tbody>");
  });

  it("按钮组 / 按钮 / 多列 / 视频 / 嵌入也带前台类名", () => {
    const buttonsContainer = document.createElement("div");
    buttonsContainer.innerHTML = html(
      '{"v":1,"blocks":[{"id":"bs","type":"core/buttons","children":[{"id":"b1","type":"core/button","attrs":{"text":"去","url":"https://x","style":"outline"}}]}]}',
    );
    expect(buttonsContainer.children).toHaveLength(1);
    const buttons = buttonsContainer.firstElementChild!;
    expect(buttons.tagName).toBe("DIV");
    expect(buttons.getAttributeNames()).toEqual(["class"]);
    expect([...buttons.classList].filter((name) => !name.startsWith("np-layout-"))).toEqual([
      "npe-buttons", "np-buttons", "np-block-buttons", "is-layout-flex",
    ]);
    expect([...buttons.classList].filter((name) => name.startsWith("np-layout-"))).toHaveLength(1);
    // 外层承担默认 flex 布局，轮廓及其它外观留在可编辑的按钮上。
    expect(buttons.innerHTML).toBe(
      '<div class="np-button-box np-block-button-box"><span class="npe-button np-button np-block-button is-style-outline" data-url="https://x">去</span></div>',
    );
    for (const type of ["a", "button", "submit", "reset"]) {
      const tag = type === "a" ? "a" : "button";
      const source = `<div class="wp-block-buttons"><div class="wp-block-button" id="outer-anchor"><${tag} type="${type}" class="wp-block-button__link wp-element-button" title="说明" id="inner-anchor" onclick="bad()">按<strong>钮</strong></${tag}></div></div>`;
      for (const value of [source, cleanPastedHtml(source)]) {
        const container = document.createElement("div");
        container.innerHTML = value;
        const parsed = docToTree(codec, DOMParser.fromSchema(schema).parse(container));
        const button = parsed.blocks[0]!.children![0]!;
        expect(button.type).toBe("core/button");
        expect(button.attrs).toMatchObject({
          ...(type === "a" ? {} : { tagName: "button" }),
          anchor: "outer-anchor",
          title: "说明",
          text: "按<strong>钮</strong>",
        });
        expect(button.attrs?.type).toBe(type === "button" || type === "a" ? undefined : type);
        expect(button.attrs).not.toHaveProperty("url");
      }
      expect(cleanPastedHtml(source)).not.toContain("onclick");
      expect(cleanPastedHtml(source)).not.toContain('id="inner-anchor"');
      const invalid = document.createElement("div");
      invalid.innerHTML = cleanPastedHtml(source.replace('id="outer-anchor"', 'id="invalid id"'));
      expect(docToTree(codec, DOMParser.fromSchema(schema).parse(invalid)).blocks[0]!.children![0]!.attrs).not.toHaveProperty("anchor");
    }
    const rootOf = (source: string) => {
      const container = document.createElement("div");
      container.innerHTML = html(source);
      expect(container.childNodes).toHaveLength(1);
      return container.firstElementChild as HTMLElement;
    };
    const attributesOf = (element: Element) =>
      Object.fromEntries([...element.attributes].map(({ name, value }) => [name, value]));
    const columns = rootOf(
      '{"v":1,"blocks":[{"id":"c","type":"core/columns","attrs":{"verticalAlign":"center"},"children":[{"id":"c1","type":"core/column","attrs":{"width":"30%"},"children":[{"id":"p","type":"core/paragraph","attrs":{"text":"左"}}]}]}]}',
    );
    expect(columns.tagName).toBe("DIV");
    expect(attributesOf(columns)).toEqual({ class: "npe-columns np-columns", "data-vertical-align": "center" });
    expect(columns.childNodes).toHaveLength(1);
    const column = columns.firstElementChild as HTMLElement;
    expect(column.tagName).toBe("DIV");
    expect(column.getAttributeNames().sort()).toEqual(["class", "style"]);
    expect([...column.classList].filter((name) => !name.startsWith("np-layout-"))).toEqual([
      "npe-column", "np-column", "is-layout-flow",
    ]);
    expect([...column.classList].filter((name) => name.startsWith("np-layout-"))).toHaveLength(1);
    expect(column.style.length).toBe(1);
    expect(column.style.flexBasis).toBe("30%");
    expect(column.childNodes).toHaveLength(1);
    const paragraph = column.firstElementChild!;
    expect(paragraph.tagName).toBe("P");
    expect(attributesOf(paragraph)).toEqual({ class: "npe-p np-block-paragraph" });
    expect(paragraph.innerHTML).toBe("左");

    const videoFigure = rootOf(
      '{"v":1,"blocks":[{"id":"v","type":"core/video","attrs":{"src":"/v.mp4","poster":"/p.jpg"}}]}',
    );
    expect(videoFigure.tagName).toBe("FIGURE");
    expect(attributesOf(videoFigure)).toEqual({ class: "npe-video np-video" });
    expect([...videoFigure.children].map((child) => child.tagName)).toEqual(["VIDEO", "FIGCAPTION"]);
    expect(videoFigure.childNodes).toHaveLength(2);
    const video = videoFigure.firstElementChild!;
    expect(attributesOf(video)).toEqual({ src: "/v.mp4", poster: "/p.jpg", controls: "", playsinline: "" });
    expect(video.childNodes).toHaveLength(0);
    const caption = videoFigure.lastElementChild!;
    expect(attributesOf(caption)).toEqual({ class: "npe-caption" });
    expect(caption.childNodes).toHaveLength(0);

    const embed = rootOf(
      '{"v":1,"blocks":[{"id":"e","type":"core/embed","attrs":{"url":"https://www.youtube.com/watch?v=x","provider":"youtube"}}]}',
    );
    expect(embed.tagName).toBe("FIGURE");
    expect(attributesOf(embed)).toEqual({
      class: "npe-embed np-embed", "data-provider": "youtube", "data-url": "https://www.youtube.com/watch?v=x",
    });
    expect(embed.children).toHaveLength(0);
    expect(embed.textContent).toBe("https://www.youtube.com/watch?v=x");
  });
});

it("表格方向安全往返与 HTML 粘贴保留表头、数据格及原富文本", () => {
  const source =
    '<table><thead><tr><th style="text-align: right; color: red" onclick="bad()"><strong>题</strong></th><th align="LEFT">名</th></tr></thead><tbody><tr><td class="has-text-align-center extra"><a href="/x"><em>甲</em></a></td><td style="text-align: justify">乙</td></tr></tbody></table>';
  const clean = cleanPastedHtml(source);
  expect(clean).not.toContain("style=");
  expect(clean).not.toContain("onclick");
  expect(clean).not.toContain("extra");
  const body = document.createElement("div");
  body.innerHTML = clean;
  const doc = DOMParser.fromSchema(schema).parse(body);
  const tree = docToTree(codec, doc);
  expect(tree.blocks[0]!.attrs!.rows).toEqual([
    { cells: ["<strong>题</strong>", "名"], alignments: ["right", "left"] },
    { cells: ['<a href="/x"><em>甲</em></a>', "乙"], alignments: ["center", null] },
  ]);
  const saved = JSON.stringify(tree);
  expect(roundTrip(saved)).toBe(saved);
  expect(html(saved)).toContain('<td class="has-text-align-right"><strong>题</strong></td>');
  expect(html(saved)).toContain(
    '<td class="has-text-align-center"><a href="/x"><em>甲</em></a></td>',
  );
  const dirty = JSON.stringify({
    v: 1,
    blocks: [
      {
        id: "safe",
        type: "core/table",
        attrs: {
          rows: [
            { cells: ["a", "b"], alignments: ["invalid", "left", "right"] },
            { cells: ["c"], alignments: ["justify"] },
          ],
        },
      },
    ],
  });
  expect(JSON.parse(roundTrip(dirty)).blocks[0].attrs.rows).toEqual([
    { cells: ["a", "b"], alignments: [null, "left"] },
    { cells: ["c", ""] },
  ]);
});

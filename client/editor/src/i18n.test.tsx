import {
  RichTextControl,
  ServerPreview,
  setTranslations,
  type BlockTree,
} from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { expect, it } from "vitest";
import { COLUMNS_PRESETS } from "./canvas/columns";
import { createCanvas } from "./canvas/create";
import { FORMATS } from "./classic/commands";
import { categoryLabel } from "./inserter/catalog";
import { blockExample } from "./inserter/examples";
import { MEDIA_CATEGORIES } from "./inserter/media";
import { Inspector } from "./inspector/Inspector";
import { enumLabel } from "./inspector/labels";
import { nullMediaService } from "./media/service";
import { CORE_BLOCKS } from "./schema/definitions";
import { docToTree } from "./serialize/json";
import { BlockTools } from "./toolbar/BlockTools";
import { createStore } from "./ui/store";

it("站点挂载后使用当前译文，切换语言时重新读取标签和快捷键播报并保留正文", async () => {
  const paragraph = CORE_BLOCKS.find((definition) => definition.name === "core/paragraph")!;
  const host = document.createElement("div");
  const ui = document.createElement("div");
  document.body.append(host, ui);
  const tree: BlockTree = {
    v: 1,
    blocks: [
      { id: "a", type: "core/paragraph", attrs: { text: "段落" } },
      { id: "b", type: "core/paragraph", attrs: { text: "" } },
    ],
  };
  const said: string[] = [];
  setTranslations({
    locale: "en-US",
    domains: {
      netpress: {
        messages: {
          "Commands.Paragraph": "Paragraph",
          "Catalog.Text": "Text",
          "Image.Image": "Image",
          "Labels.Left": "Left",
          "Inspector.Sidebar": "Sidebar",
          "Main.Bold": "Bold",
          "Create.Content": "Body",
          "Columns.TwoEqualColumns": "Two equal columns",
          "Decorations.TypeToChooseABlock": "Type / to choose a block",
          "BlockPanel.Block": "Block {0}",
          "Service.UploadingIsNotAvailableHere": "Uploads are unavailable here",
          "Header.Undone": "Undone",
          "Examples.SectionHeading": "Section heading",
          "Preview.ThisBlock": "This block",
          "Preview.HasNoContentYetConfigureItInTheSettingsSidebar":
            "{0} has no content yet. Configure it in the inspector on the right.",
          "RichTextControl.BasicHTMLTagsAreAllowed": "You can use simple HTML tags",
        },
      },
    },
  });
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree,
    announce: (text) => said.push(text),
  });
  const store = createStore(canvas, null);
  const show = () =>
    render(
      <>
        <Inspector store={store} announce={(text) => said.push(text)} />
        <BlockTools store={store} container={host} fixed announce={(text) => said.push(text)} />
        <ServerPreview state={{ html: "", loading: false, error: null, refresh: () => {} }} />
        <RichTextControl id="i18n-rich-text" label="HTML" value="" onChange={() => {}} />
      </>,
      ui,
    );
  try {
    await act(show);
    expect(host.querySelector('[aria-label="Body"]')).not.toBeNull();
    expect(host.querySelector('[data-placeholder="Type / to choose a block"]')).not.toBeNull();
    expect(ui.querySelector('[aria-label="Sidebar"]')).not.toBeNull();
    expect(ui.querySelector('[aria-label="Bold"]')).not.toBeNull();
    expect(ui.textContent).toContain("Block 1");
    expect(ui.querySelector(".npe-preview--empty")!.textContent).toBe(
      "This block has no content yet. Configure it in the inspector on the right.",
    );
    expect(ui.querySelector("#i18n-rich-text-help")!.textContent).toBe(
      "You can use simple HTML tags",
    );
    expect(paragraph.title).toBe("Paragraph");
    expect(paragraph.attributes.text!.title).toBe("Text");
    expect(COLUMNS_PRESETS[0]!.label).toBe("Two equal columns");
    expect(FORMATS[0]!.label).toBe("Paragraph");
    expect(categoryLabel("text")).toBe("Text");
    expect(MEDIA_CATEGORIES.find((category) => category.key === "image")!.label).toBe("Image");
    expect(enumLabel("align", "left")).toBe("Left");
    expect(blockExample({ name: "core/heading" })!.blocks[0]!.attrs!.text).toBe("Section heading");
    expect(blockExample({ name: "core/code" })!.blocks[0]!.attrs!.text).toBe(
      'const greeting = "Hello";\nconsole.log(greeting);',
    );
    expect(
      blockExample({ name: "core/heading" }, { attributes: { text: "章节标题" } })!.blocks[0]!
        .attrs!.text,
    ).toBe("章节标题");
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks[0]!.attrs!.text).toBe("段落");
    await expect(nullMediaService.upload(new File([""], "image.png"))).rejects.toThrow(
      "Uploads are unavailable here",
    );

    setTranslations({
      locale: "de-DE",
      domains: {
        netpress: {
          messages: {
            "Commands.Paragraph": "Absatz",
            "Header.Undone": "Rückgängig",
            "Main.Bold": "Fett",
            "Examples.SectionHeading": "Abschnitt",
            "Preview.ThisBlock": "Dieser Block",
            "Preview.HasNoContentYetConfigureItInTheSettingsSidebar":
              "{0} hat noch keinen Inhalt. Im Inspektor rechts konfigurieren.",
            "RichTextControl.BasicHTMLTagsAreAllowed": "Einfache HTML-Tags sind erlaubt",
          },
        },
      },
    });
    canvas.view.dispatch(canvas.view.state.tr.insertText("改", 1));
    canvas.view.dom.dispatchEvent(
      new KeyboardEvent("keydown", { key: "z", ctrlKey: true, bubbles: true, cancelable: true }),
    );
    expect(said).toContain("Rückgängig");
    await act(show);
    expect(ui.querySelector('[aria-label="Fett"]')).not.toBeNull();
    expect(ui.querySelector(".npe-preview--empty")!.textContent).toBe(
      "Dieser Block hat noch keinen Inhalt. Im Inspektor rechts konfigurieren.",
    );
    expect(ui.querySelector("#i18n-rich-text-help")!.textContent).toBe(
      "Einfache HTML-Tags sind erlaubt",
    );
    expect(paragraph.title).toBe("Absatz");
    expect(FORMATS[0]!.label).toBe("Absatz");
    expect(blockExample({ name: "core/heading" })!.blocks[0]!.attrs!.text).toBe("Abschnitt");
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks[0]!.attrs!.text).toBe("段落");

    setTranslations(null);
    await act(show);
    expect(ui.querySelector('[aria-label="粗体"]')).not.toBeNull();
    expect(ui.querySelector(".npe-preview--empty")!.textContent).toBe(
      "这块还没有内容：在右侧检查器里设置。",
    );
    expect(ui.querySelector("#i18n-rich-text-help")!.textContent).toBe("可以写简单的 HTML 标签");
    expect(paragraph.title).toBe("段落");
    expect(paragraph.attributes.text!.title).toBe("文字");
    expect(FORMATS[0]!.label).toBe("段落");
    expect(blockExample({ name: "core/heading" })!.blocks[0]!.attrs!.text).toBe("章节标题");
  } finally {
    render(null, ui);
    canvas.destroy();
    host.remove();
    ui.remove();
    setTranslations(undefined);
  }
});

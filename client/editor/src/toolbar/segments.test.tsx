import { render } from "preact";
import { act } from "preact/test-utils";
import { __, setTranslations, type BindingEditorContext, type Block, type BlockTree } from "@netpress/editor-sdk";
import { closeHistory, redo, undo, undoDepth } from "prosemirror-history";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { CellSelection } from "prosemirror-tables";
import { afterEach, describe, expect, it, vi } from "vitest";
import { createCanvas, type Canvas, type CanvasOptions } from "../canvas/create";
import { fakeMediaService, mediaInfo } from "../media/testing";
import { createMediaService, type MediaService } from "../media/service";
import { CORE_BLOCKS, NAVIGATION_ROOT_BLOCKS, type BlockDefinition } from "../schema/definitions";
import { pasteBlockStyles } from "../canvas/styles";
import { BINDINGS_ATTR, nodeName } from "../schema/schema";
import { createStore } from "../ui/store";
import { BlockToolbar } from "./BlockToolbar";
import { BlockTools } from "./BlockTools";
import { QuoteFormatToolbar } from "./QuoteFormatToolbar";
import { QUOTE_FORMAT_EVENT, type QuoteFormatDetail } from "../canvas/quote-format";
import type { EditorView } from "prosemirror-view";
import { BlockPanel } from "../inspector/BlockPanel";
import { findById } from "../serialize/ids";
import { addGalleryImages } from "../canvas/views/gallery";
import { replaceImage } from "../canvas/image-replace";
import { AppContext, type AppServices } from "../app/services";
import { DateTimePicker } from "../app/sidebar/post/DateTimePicker";
import { createModuleRegistry } from "../plugins/modules";
import { buttonLinkEdit } from "./segments";
import { blockTarget, canInsertAt } from "../canvas/blocks";
import { addNavigationSubmenu } from "../canvas/navigation-menu";
import { bindingFieldValue } from "../bindings/field-edits";
import { dragSource, dropTarget, INDENT, moveTransaction, ROW_HEIGHT } from "../list-view/drag";
import { buildTree } from "../list-view/tree";

it("站点身份的块宽度与文本对齐独立，等级菜单遵循允许等级并可切回段落", async () => {
  const { canvas, ui, select } = await setupToolbar(BlockTools, fakeMediaService(), {
    v: 1, blocks: [
      { id: "title", type: "core/site-title", attrs: { levelOptions: [0, 1, 3] } },
      { id: "tagline", type: "core/site-tagline" },
    ],
  });
  try {
    await select("title");
    expect(labels(ui)).toContain(__("Announce.Alignment"));
    expect(labels(ui)).toContain(__("BlockTools.AlignText"));
    await press(ui, __("Announce.Alignment"));
    await press(document.body.querySelector<HTMLElement>('[role="menu"]')!, __("ButtonGroupLayout.FullWidth"));
    await press(ui, __("BlockTools.AlignText"));
    await press(document.body.querySelector<HTMLElement>('[role="menu"]')!, __("BlockTools.AlignTextCenter"));
    expect(canvas.view.state.doc.firstChild!.attrs).toMatchObject({ align: "full", textAlign: "center" });
    await press(ui, __("SiteIdentity.ChangeLevel"));
    let menu = document.body.querySelector<HTMLElement>('[role="menu"]')!;
    expect(menu.textContent).toContain("H3");
    expect(menu.textContent).not.toContain("H2");
    await press(menu, "H3");
    expect(canvas.view.state.doc.firstChild!.attrs.level).toBe(3);
    expect(canvas.view.dom.querySelector(".npe-site-identity h3")).not.toBeNull();
    await press(ui, __("SiteIdentity.ChangeLevel"));
    menu = document.body.querySelector<HTMLElement>('[role="menu"]')!;
    await press(menu, __("Commands.Paragraph"));
    expect(canvas.view.state.doc.firstChild!.attrs.level).toBe(0);
    expect(canvas.view.dom.querySelector(".npe-site-identity p")).not.toBeNull();
    expect(canvas.view.state.doc.firstChild!.attrs).toMatchObject({ align: "full", textAlign: "center" });
    await select("tagline");
    expect(labels(ui)).toContain(__("SiteIdentity.ChangeLevel"));
  } finally { render(null, ui); canvas.destroy(); }
});

it.each(["zh-CN", "en-US"])(
  "图片链接设置的 %s 帮助可聚焦打开，输入标签关联并持续保留焦点",
  async (locale) => {
    setTranslations(
      locale === "en-US"
        ? {
            locale,
            domains: {
              netpress: {
                messages: {
                  "ImageLink.Relation": "Link relation",
                  "ImageLink.RelationHelp":
                    "The <a>Link Relation</a> attribute defines the relationship between a linked resource and the current document.",
                  "ImageLink.LinkClass": "Link CSS class",
                  "ImageLink.OpenInNewWindow": "Open in new window",
                  "ImageLink.Settings": "Link settings",
                },
              },
            },
          }
        : null,
    );
    const { canvas, ui, select } = await setupToolbar(BlockTools, fakeMediaService(), {
      v: 1,
      blocks: [
        { id: "image", type: "core/image", attrs: { src: "/image.png", link: "/image.png" } },
      ],
    });
    const panel = () => dialog(__("Segments.ImageLink"));
    const input = (key: string) => {
      const label = [...panel().querySelectorAll<HTMLLabelElement>("label")].find(
        (element) => element.textContent === __(key),
      )!;
      const control = document.getElementById(label.htmlFor) as HTMLInputElement;
      expect(control).toBeInstanceOf(HTMLInputElement);
      expect(control.labels).toContain(label);
      return control;
    };
    try {
      await select("image");
      await press(ui, __("Common.Link"));
      await press(panel(), __("ImageLink.Settings"));
      const relation = input("ImageLink.Relation");
      const help = document.getElementById(relation.getAttribute("aria-describedby")!)!;
      const link = help.querySelector<HTMLAnchorElement>("a")!;
      expect(link.href).toBe("https://developer.mozilla.org/docs/Web/HTML/Attributes/rel");
      expect(link.target).toBe("_blank");
      expect(link.rel).toContain("noopener");
      expect(link.tabIndex).toBe(0);
      expect(link.querySelector("svg")).not.toBeNull();
      expect(help.textContent).toBe(
        locale === "en-US"
          ? "The Link Relation attribute defines the relationship between a linked resource and the current document."
          : "链接关系属性定义了链接资源与当前文档之间的关系。",
      );
      relation.focus();
      await fill(relation, "nofollow");
      expect(document.activeElement).toBe(relation);
      await fill(relation, "nofollow sponsored");
      expect(document.activeElement).toBe(relation);
      const css = input("ImageLink.LinkClass");
      css.focus();
      await fill(css, "custom");
      expect(document.activeElement).toBe(css);
      const target = input("ImageLink.OpenInNewWindow");
      target.focus();
      target.click();
      await flush();
      expect(document.activeElement).toBe(target);
      expect(canvas.view.state.doc.firstChild!.attrs).toMatchObject({
        rel: "nofollow sponsored",
        linkClass: "custom",
        linkTarget: "_blank",
      });
      link.focus();
      expect(document.activeElement).toBe(link);
    } finally {
      setTranslations(undefined);
      render(null, ui);
      canvas.destroy();
    }
  },
);

it("图库新标签页批量同步、单图链接设置覆盖、隐藏重置和新增继承保持一次撤销", async () => {
  const { canvas, store, ui } = await setupToolbar(BlockTools, fakeMediaService(), {
    v: 1,
    blocks: [
      {
        id: "gallery",
        type: "core/gallery",
        attrs: { linkTo: "media" },
        children: [
          {
            id: "a",
            type: "core/image",
            attrs: { src: "/a.png", link: "/a.png", rel: "nofollow noopener noreferrer sponsored" },
          },
          {
            id: "b",
            type: "core/image",
            attrs: { src: "/b.png", link: "/b.png", rel: "external ugc" },
          },
        ],
      },
    ],
  });
  const inspector = document.createElement("div");
  mounts.push(inspector);
  document.body.append(inspector);
  render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, inspector);
  const select = async (id: string) => {
    const found = findById(canvas.view.state.doc, id)!;
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, found.pos)),
    );
    await flush();
  };
  const attrs = (id: string) => findById(canvas.view.state.doc, id)!.node.attrs;
  const input = (root: ParentNode, label: string) => {
    const element = [...root.querySelectorAll<HTMLLabelElement>("label")].find(
      (item) => item.textContent === label,
    )!;
    return document.getElementById(element.htmlFor) as HTMLInputElement;
  };
  const toggle = async (root: ParentNode, label: string) => {
    input(root, label).click();
    await flush();
  };
  const panel = () => dialog(__("Segments.ImageLink"));
  const batch = async (label: string) => {
    await select("gallery");
    await press(ui, __("Common.Link"));
    [...document.body.querySelectorAll<HTMLButtonElement>('[role="menu"] button')]
      .find((button) => button.textContent?.startsWith(label))!
      .click();
    await flush();
  };
  const menu = async () => {
    inspector.querySelector<HTMLButtonElement>(".npe-gallery-settings__heading button")!.click();
    await flush();
    return document.body.querySelector<HTMLElement>('[role="menu"]')!;
  };
  try {
    await select("gallery");
    await toggle(inspector, __("GallerySettings.OpenInNewTab"));
    expect(attrs("gallery").linkTarget).toBe("_blank");
    expect(attrs("a")).toMatchObject({
      linkTarget: "_blank",
      rel: "nofollow  noreferrer sponsored",
    });
    expect(attrs("b")).toMatchObject({ linkTarget: "_blank", rel: "external ugc" });
    await select("a");
    expect(inspector.textContent).not.toContain(__("ImageLink.Relation"));
    await press(ui, __("Common.Link"));
    await press(panel(), __("ImageLink.Settings"));
    await fill(input(panel(), __("ImageLink.Relation")), "nofollow noopener noreferrer sponsored");
    await fill(input(panel(), __("ImageLink.LinkClass")), "image-link custom");
    expect(attrs("a").linkClass).toBe("image-link custom");
    await toggle(panel(), __("ImageLink.OpenInNewWindow"));
    expect(attrs("a")).toMatchObject({ linkTarget: null, rel: "nofollow noreferrer sponsored" });
    expect(attrs("b").linkTarget).toBe("_blank");
    expect(attrs("gallery").linkTarget).toBe("_blank");
    await fill(input(panel(), __("ImageLink.Relation")), "");
    await fill(input(panel(), __("ImageLink.LinkClass")), "");
    expect(attrs("a")).toMatchObject({ rel: null, linkClass: null });
    await escape(panel());
    await batch(__("ColorControl.None"));
    expect(inspector.textContent).not.toContain(__("GallerySettings.OpenInNewTab"));
    let reset = await menu();
    expect(
      [...reset.querySelectorAll("button")]
        .find((b) => b.textContent === __("GallerySettings.ResetAll"))!
        .getAttribute("aria-disabled"),
    ).toBe("true");
    await escape(reset);
    await batch(__("ImageLink.Enlarge"));
    expect(input(inspector, __("GallerySettings.OpenInNewTab")).checked).toBe(true);
    expect(attrs("a").linkTarget).toBeNull();
    expect(attrs("b").linkTarget).toBe("_blank");
    await toggle(inspector, __("GallerySettings.OpenInNewTab"));
    await toggle(inspector, __("GallerySettings.OpenInNewTab"));
    expect(attrs("a").linkTarget).toBe("_blank");
    canvas.view.dispatch(closeHistory(canvas.view.state.tr));
    expect(
      addGalleryImages("gallery", [mediaInfo(99)])(canvas.view.state, canvas.view.dispatch),
    ).toBe(true);
    expect(canvas.view.state.doc.firstChild!.child(2).attrs.linkTarget).toBe("_blank");
    await batch(__("ColorControl.None"));
    await toggle(inspector, __("GallerySettings.RandomOrder"));
    const before = canvas.view.state.doc;
    reset = await menu();
    clickText(reset, __("GallerySettings.ResetAll"));
    await flush();
    expect(attrs("gallery").linkTarget).toBeNull();
    expect(attrs("b").linkTarget).toBeNull();
    expect(canvas.view.state.doc.firstChild!.child(2).attrs.linkTarget).toBeNull();
    await restore(canvas);
    expect(canvas.view.state.doc.eq(before)).toBe(true);
    await batch(__("GalleryLink.ToMedia"));
    const beforeSingleReset = canvas.view.state.doc;
    reset = await menu();
    [...reset.querySelectorAll<HTMLButtonElement>("button")]
      .find((button) => button.textContent?.includes(__("GallerySettings.OpenInNewTab")))!
      .click();
    await flush();
    expect(attrs("gallery").linkTarget).toBeNull();
    expect(attrs("a").link).toBe("/a.png");
    await restore(canvas);
    expect(canvas.view.state.doc.eq(beforeSingleReset)).toBe(true);
    const bound = findById(canvas.view.state.doc, "a")!;
    canvas.view.dispatch(
      canvas.view.state.tr.setNodeMarkup(bound.pos, undefined, {
        ...bound.node.attrs,
        [BINDINGS_ATTR]: { rel: { source: "test/rel" } },
      }),
    );
    await flush();
    expect(input(inspector, __("GallerySettings.OpenInNewTab")).disabled).toBe(true);
  } finally {
    render(null, inspector);
    render(null, ui);
    canvas.destroy();
  }
});

it("图片链接与点击放大遵守主题覆盖、互斥、键盘回焦及稳定区块身份", async () => {
  // 同一查询始终返回同一订阅对象，仅跨断点派发媒体变化。
  let viewportWidth = 1000;
  const queries = new Map<string, EventTarget & { matches: boolean; media: string }>();
  const matches = (query: string) => query === "(max-width: 781px)" && viewportWidth <= 781;
  vi.stubGlobal("matchMedia", (query: string) => {
    if (!queries.has(query))
      queries.set(query, Object.assign(new EventTarget(), { matches: matches(query), media: query }));
    return queries.get(query) as MediaQueryList;
  });
  const resize = async (width: number) => {
    viewportWidth = width;
    vi.stubGlobal("innerWidth", width);
    for (const [query, media] of queries) {
      const next = matches(query);
      if (media.matches === next) continue;
      media.matches = next;
      media.dispatchEvent(new Event("change"));
    }
    window.dispatchEvent(new Event("resize"));
    await flush();
  };
  const media = fakeMediaService({
    items: { 7: mediaInfo(7, { attachmentUrl: "/attachment/7" }) },
    picks: [[mediaInfo(8, { url: "/replacement.png" })]],
  });
  const { canvas, store, ui, select } = await setupToolbar(BlockTools, media, {
    v: 1,
    blocks: [
      { id: "image", type: "core/image", attrs: { src: "/image.png", media: 7 } },
      { id: "other", type: "core/image", attrs: { src: "/other.png" } },
    ],
  });
  const panel = () => dialog(__("Segments.ImageLink"));
  const attrs = () => canvas.view.state.doc.firstChild!.attrs;
  const option = (key: string) =>
    [...panel().querySelectorAll<HTMLButtonElement>("button")].find((b) =>
      b.textContent?.startsWith(__(key)),
    )!;
  const open = async () => press(ui, __("Common.Link"));
  try {
    await select("image");
    await open();
    const settings = () => namedButton(panel(), __("ImageLink.Settings"));
    const setting = (key: string) => field(panel(), __(key));
    const expectCleanDraft = () => {
      expect(field(panel()).value).toBe("");
      expect(panel().querySelector('[role="alert"]')).toBeNull();
      expect(field(panel()).getAttribute("aria-invalid")).toBeNull();
      expect(field(panel()).getAttribute("aria-activedescendant")).toBeNull();
    };
    const invalidDraft = async () => {
      await fill(field(panel()), "javascript:alert(1)");
      const before = canvas.view.state.doc;
      await press(panel(), __("Linktoolbar.Apply"));
      expect(panel().querySelector('[role="alert"]')).not.toBeNull();
      expect(field(panel()).getAttribute("aria-invalid")).toBe("true");
      expect(canvas.view.state.doc.eq(before)).toBe(true);
    };
    const settingsValues = {
      linkTarget: "_blank",
      rel: "external sponsored",
      linkClass: "image-link",
    };
    const defaults = canvas.view.state.doc;
    expect(field(panel()).getAttribute("aria-label")).toBe(__("Linkoptions.URL"));
    for (const key of ["ImageLink.ToImage", "ImageLink.ToAttachment", "ImageLink.Enlarge"])
      expect(option(key)).toBeDefined();
    await press(panel(), __("ImageLink.Settings"));
    expect(settings().getAttribute("aria-expanded")).toBe("true");
    for (const key of ["ImageLink.ToImage", "ImageLink.ToAttachment", "ImageLink.Enlarge"])
      expect(option(key)).toBeUndefined();
    const target = setting("ImageLink.OpenInNewWindow");
    target.focus();
    target.click();
    await flush();
    expect(document.activeElement).toBe(target);
    expect(attrs()).toMatchObject({ link: "", linkTarget: "_blank" });
    const afterTarget = canvas.view.state.doc;
    const relation = setting("ImageLink.Relation");
    relation.focus();
    await fill(relation, settingsValues.rel);
    expect(document.activeElement).toBe(relation);
    expect(attrs().rel).toBe(settingsValues.rel);
    const afterRelation = canvas.view.state.doc;
    const css = setting("ImageLink.LinkClass");
    css.focus();
    await fill(css, settingsValues.linkClass);
    expect(document.activeElement).toBe(css);
    expect(attrs()).toMatchObject({ link: "", ...settingsValues });
    const afterSettings = canvas.view.state.doc;
    // 三项设置各有独立撤销边界，网址尚未应用时也直接保存。
    for (const previous of [afterRelation, afterTarget, defaults]) {
      await restore(canvas);
      expect(canvas.view.state.doc.eq(previous)).toBe(true);
    }
    for (const next of [afterTarget, afterRelation, afterSettings]) {
      expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
      await flush();
      expect(canvas.view.state.doc.eq(next)).toBe(true);
    }
    // 空网址交给原生必填校验，应用按钮保留顺序键盘焦点且不写入区块。
    const url = field(panel());
    const apply = namedButton(panel(), __("Linktoolbar.Apply"));
    expect(url.required).toBe(true);
    expect(url.validity.valueMissing).toBe(true);
    expect(apply.disabled).toBe(false);
    expect(apply.tabIndex).toBe(0);
    apply.focus();
    expect(document.activeElement).toBe(apply);
    const validity = vi.spyOn(url, "reportValidity");
    try {
      await press(panel(), __("Linktoolbar.Apply"));
      url.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true }));
      await flush();
      expect(validity).toHaveBeenCalledTimes(2);
      expect(validity.mock.results.map((result) => result.value)).toEqual([false, false]);
      expect(canvas.view.state.doc.eq(afterSettings)).toBe(true);
      expect(panel().querySelector('[role="alert"]')).toBeNull();
      expect(url.getAttribute("aria-invalid")).toBeNull();
    } finally {
      validity.mockRestore();
    }
    await press(panel(), __("ImageLink.Settings"));
    for (const key of ["ImageLink.ToImage", "ImageLink.ToAttachment", "ImageLink.Enlarge"])
      expect(option(key)).toBeDefined();
    await fill(field(panel()), "/cancelled-draft");
    await escape(panel());
    expect(attrs()).toMatchObject({ link: "", ...settingsValues });
    await open();
    expectCleanDraft();
    // 无效协议的自定义错误在 Escape 重开后也应清除。
    await invalidDraft();
    await escape(panel());
    await open();
    expectCleanDraft();
    expect(attrs()).toMatchObject({ link: "", ...settingsValues });
    await press(panel(), __("ImageLink.Settings"));
    expect(setting("ImageLink.OpenInNewWindow").checked).toBe(true);
    expect(setting("ImageLink.Relation").value).toBe(settingsValues.rel);
    expect(setting("ImageLink.LinkClass").value).toBe(settingsValues.linkClass);
    // 781/782 往返清理弹层草稿和设置展开态，同一断点内调整保持编辑。
    await fill(field(panel()), "/desktop-draft");
    await resize(900);
    await resize(782);
    expect(field(panel()).value).toBe("/desktop-draft");
    expect(settings().getAttribute("aria-expanded")).toBe("true");
    await invalidDraft();
    await resize(781);
    expect(panel()).toBeNull();
    expect(canvas.view.state.doc.eq(afterSettings)).toBe(true);
    await open();
    expectCleanDraft();
    expect(settings().getAttribute("aria-expanded")).toBe("false");
    await press(panel(), __("ImageLink.Settings"));
    expect(setting("ImageLink.OpenInNewWindow").checked).toBe(true);
    expect(setting("ImageLink.Relation").value).toBe(settingsValues.rel);
    expect(setting("ImageLink.LinkClass").value).toBe(settingsValues.linkClass);
    await fill(field(panel()), "/mobile-draft");
    await resize(780);
    expect(field(panel()).value).toBe("/mobile-draft");
    expect(settings().getAttribute("aria-expanded")).toBe("true");
    await invalidDraft();
    await resize(782);
    expect(panel()).toBeNull();
    expect(canvas.view.state.doc.eq(afterSettings)).toBe(true);
    await open();
    expectCleanDraft();
    expect(settings().getAttribute("aria-expanded")).toBe("false");
    await press(panel(), __("ImageLink.Settings"));
    expect(setting("ImageLink.OpenInNewWindow").checked).toBe(true);
    expect(setting("ImageLink.Relation").value).toBe(settingsValues.rel);
    expect(setting("ImageLink.LinkClass").value).toBe(settingsValues.linkClass);
    await fill(field(panel()), " /settings-target ");
    await press(panel(), __("Linktoolbar.Apply"));
    expect(attrs()).toMatchObject({ link: "/settings-target", ...settingsValues });
    await escape(panel());
    await open();
    await press(panel(), __("Common.Edit"));
    expect(field(panel()).value).toBe("/settings-target");
    await press(panel(), __("ImageLink.Settings"));
    expect(settings().getAttribute("aria-expanded")).toBe("true");
    expect(setting("ImageLink.Relation").value).toBe(settingsValues.rel);
    expect(setting("ImageLink.LinkClass").value).toBe(settingsValues.linkClass);
    expect(setting("ImageLink.OpenInNewWindow").checked).toBe(true);
    const savedLink = canvas.view.state.doc;
    await fill(field(panel()), "/discarded-edit");
    await resize(781);
    expect(panel()).toBeNull();
    expect(canvas.view.state.doc.eq(savedLink)).toBe(true);
    await open();
    expect(panel().querySelector("input")).toBeNull();
    expect(settings().getAttribute("aria-expanded")).toBe("false");
    await press(panel(), __("Common.Edit"));
    expect(field(panel()).value).toBe("/settings-target");
    await fill(field(panel()), "/discarded-mobile-edit");
    await resize(782);
    expect(panel()).toBeNull();
    expect(canvas.view.state.doc.eq(savedLink)).toBe(true);
    await open();
    expect(panel().querySelector("input")).toBeNull();
    await press(panel(), __("Common.Edit"));
    expect(field(panel()).value).toBe("/settings-target");
    await fill(field(panel()), "/settings-edited");
    await press(panel(), __("Linktoolbar.Apply"));
    expect(attrs()).toMatchObject({ link: "/settings-edited", ...settingsValues });
    await press(panel(), __("Linktoolbar.RemoveLink"));
    expect(attrs()).toMatchObject({ link: "", ...settingsValues });
    for (const link of ["/settings-edited", "/settings-target", ""]) {
      await restore(canvas);
      expect(attrs()).toMatchObject({ link, ...settingsValues });
    }
    expect(canvas.view.state.doc.eq(afterSettings)).toBe(true);
    // 单项设置绑定只锁住对应回退，仍允许未绑定的网址正常应用。
    await escape(panel());
    for (const key of ["linkTarget", "rel", "linkClass"] as const) {
      await patchBlock(canvas, { [BINDINGS_ATTR]: { [key]: { source: "test/settings" } } });
      await open();
      await press(panel(), __("ImageLink.Settings"));
      const target = setting("ImageLink.OpenInNewWindow");
      expect(target.disabled).toBe(key !== "linkClass");
      expect(setting("ImageLink.Relation").closest("fieldset")!.disabled).toBe(key === "rel");
      expect(setting("ImageLink.LinkClass").closest("fieldset")!.disabled).toBe(
        key === "linkClass",
      );
      if (key === "linkTarget") target.click();
      else
        await fill(
          setting(key === "rel" ? "ImageLink.Relation" : "ImageLink.LinkClass"),
          "blocked",
        );
      expect(attrs()).toMatchObject({ link: "", ...settingsValues });
      await fill(field(panel()), "/unbound-url");
      await press(panel(), __("Linktoolbar.Apply"));
      expect(attrs()).toMatchObject({ link: "/unbound-url", ...settingsValues });
      await restore(canvas);
      expect(attrs()).toMatchObject({ link: "", ...settingsValues });
      await escape(panel());
    }
    await patchBlock(canvas, { [BINDINGS_ATTR]: null });
    await open();
    expect(document.activeElement).toBe(field(panel()));
    option("ImageLink.Enlarge").focus();
    option("ImageLink.Enlarge").click();
    await flush();
    expect(attrs().lightbox).toEqual({ enabled: true });
    expect(attrs().link).toBe("");
    expect(document.activeElement).toBe(namedButton(panel(), __("ImageLink.DisableEnlarge")));
    expect(namedButton(ui, __("Common.Link")).getAttribute("aria-pressed")).toBe("true");
    await escape(panel());
    expect(panel()).toBeNull();
    expect(document.activeElement).toBe(namedButton(ui, __("Common.Link")));
    await open();
    await press(panel(), __("ImageLink.DisableEnlarge"));
    expect(attrs().lightbox).toEqual({ enabled: false });
    expect(document.activeElement).toBe(field(panel()));
    await press(panel(), __("ImageLink.ToAttachment"));
    expect(attrs().link).toBe("/attachment/7");
    expect(attrs().lightbox).toEqual({ enabled: false });
    await press(panel(), __("Common.Edit"));
    await fill(field(panel()), "");
    option("ImageLink.Enlarge").click();
    await flush();
    expect(attrs().link).toBe("");
    await restore(canvas);
    expect(attrs().link).toBe("/attachment/7");
    await press(panel(), __("Common.Edit"));
    expect(field(panel()).value).toBe("");
    await fill(field(panel()), "javascript:alert(1)");
    await press(panel(), __("Linktoolbar.Apply"));
    expect(panel().querySelector('[role="alert"]')).not.toBeNull();
    await fill(field(panel()), "/custom");
    field(panel()).dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true }));
    await flush();
    expect(attrs().link).toBe("/custom");
    expect(attrs().lightbox).toEqual({ enabled: false });
    await press(panel(), __("Common.Edit"));
    await fill(field(panel()), "");
    await press(panel(), __("ImageLink.ToImage"));
    expect(attrs().link).toBe("/media/7.png");
    expect(attrs().linkDestination).toBe("media");
    await press(panel(), __("Common.Edit"));
    option("ImageLink.Enlarge").click();
    await flush();
    await escape(panel());
    await press(ui, __("ImageReplace.Replace"));
    await press(imageReplacePanel(), __("ImageReplace.OpenLibrary"));
    expect(attrs().id).toBe("image");
    expect(attrs().src).toBe("/replacement.png");
    expect(attrs().lightbox).toEqual({ enabled: true });
    expect(canvas.view.dom.querySelector('[role="dialog"]')).toBeNull();
    store.setPalette({
      ...store.palette, imageLightboxEnabled: true,
      imageLightboxVariants: { blocked: false, enlarged: true },
    });
    await patchBlock(canvas, { link: "", lightbox: null, style: "enlarged", className: "is-style-blocked is-style-unknown" });
    await select("image");
    await open();
    expect(option("ImageLink.Enlarge")).toBeDefined();
    await escape(panel());
    await patchBlock(canvas, { className: "is-style-blocked is-style-enlarged" });
    await open();
    await press(panel(), __("ImageLink.DisableEnlarge"));
    expect(attrs().lightbox).toEqual({ enabled: false });
    expect(option("ImageLink.Enlarge")).toBeDefined();
    await press(panel(), __("Common.Default"));
    await flush();
    expect(attrs().lightbox).toBeNull();
    await escape(panel());
    store.setPalette({ ...store.palette, canEditImageLightbox: false });
    await flush();
    expect(namedButton(ui, __("Common.Link")).getAttribute("aria-pressed")).toBe("false");
    await open();
    expect(option("ImageLink.Enlarge")).toBeUndefined();
    await escape(panel());
    await patchBlock(canvas, { lightbox: { enabled: false } });
    await select("image");
    await open();
    const stale = option("ImageLink.Enlarge");
    await select("other");
    stale.click();
    await flush();
    expect(attrs().lightbox).toEqual({ enabled: false });
    expect(canvas.view.state.doc.child(1).attrs.lightbox).toBeNull();
    await select("image");
    await patchBlock(canvas, { [BINDINGS_ATTR]: { link: { source: "test/link" } } });
    await select("image");
    expect(namedButton(ui, __("Common.Link")).disabled).toBe(true);
    await patchBlock(canvas, { [BINDINGS_ATTR]: null, isDecorative: true });
    await select("image");
    expect(namedButton(ui, __("Common.Link"))).toBeUndefined();
    await patchBlock(canvas, { isDecorative: false });
    await select("image");
    canvas.view.setProps({ editable: () => false });
    store.notify();
    await flush();
    expect(namedButton(ui, __("Common.Link")).disabled).toBe(true);
  } finally {
    render(null, ui);
    canvas.destroy();
    vi.unstubAllGlobals();
  }
});

it("图库父链接四项批改真实图片，单图覆写、说明和导航外观独立保存且可撤销", async () => {
  const media = fakeMediaService({
    items: { 7: mediaInfo(7, { url: "/original.png", attachmentUrl: "/attachment/7" }) },
  });
  const { canvas, store, ui, select } = await setupToolbar(BlockTools, media, {
    v: 1,
    blocks: [
      {
        id: "gallery",
        type: "core/gallery",
        attrs: { caption: "总说明" },
        children: [
          {
            id: "a",
            type: "core/image",
            attrs: { media: 7, src: "/resized.png", caption: "单图说明" },
          },
          {
            id: "b",
            type: "core/image",
            attrs: { src: "https://example.test/external.png", isDecorative: true },
          },
        ],
      },
    ],
  });
  const attrs = (id: string) => findById(canvas.view.state.doc, id)!.node.attrs;
  const initial = canvas.view.state.doc.toJSON();
  const restoreGalleryLinks = async (mode: string) => {
    const changed = canvas.view.state.doc.toJSON();
    const parentOnly = structuredClone(initial);
    parentOnly.content[0].attrs.linkTo = mode;
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(canvas.view.state.doc.toJSON()).toEqual(parentOnly);
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(canvas.view.state.doc.toJSON()).toEqual(initial);
    expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(canvas.view.state.doc.toJSON()).toEqual(parentOnly);
    expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(canvas.view.state.doc.toJSON()).toEqual(changed);
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    expect(canvas.view.state.doc.toJSON()).toEqual(initial);
  };
  const batch = async (label: string) => {
    await select("gallery");
    await press(ui, __("Common.Link"));
    const menu = document.body.querySelector('[role="menu"]')!;
    [...menu.querySelectorAll<HTMLButtonElement>("button")]
      .find((button) => button.textContent?.startsWith(label))!
      .click();
    await flush();
  };
  try {
    await batch(__("GalleryLink.ToAttachment"));
    expect(attrs("a").link).toBe("/attachment/7");
    expect(attrs("a").linkDestination).toBe("attachment");
    await restoreGalleryLinks("attachment");
    await batch(__("GalleryLink.ToMedia"));
    expect(attrs("a").link).toBe("/original.png");
    expect(attrs("b").link).toBe("https://example.test/external.png");
    expect(attrs("b").isDecorative).toBe(true);
    expect(findById(canvas.view.state.doc, "a")!.node.textContent).toBe("单图说明");
    expect(canvas.view.state.doc.firstChild!.lastChild!.textContent).toBe("总说明");
    await restoreGalleryLinks("media");
    expect(attrs("gallery").linkTo).toBe("none");
    expect(attrs("a").link).toBe("");
    await batch(__("ImageLink.Enlarge"));
    expect(attrs("a").lightbox).toEqual({ enabled: true });
    expect(attrs("b").lightbox).toEqual({ enabled: true });
    const inspector = document.createElement("div");
    mounts.push(inspector);
    document.body.append(inspector);
    render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, inspector);
    await flush();
    const navigation = () => inspector.querySelector<HTMLElement>('[role="radiogroup"]')!;
    expect(navigation().querySelector('[aria-checked="true"]')!.textContent).toBe(
      __("GalleryLink.Icon"),
    );
    clickText(navigation(), __("GalleryLink.Both"));
    await flush();
    expect(attrs("gallery").navigationButtonType).toBe("both");
    const image = findById(canvas.view.state.doc, "a")!;
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, image.pos)),
    );
    await flush();
    await press(ui, __("Common.Link"));
    await press(dialog(__("Segments.ImageLink")), __("ImageLink.DisableEnlarge"));
    expect(attrs("a").lightbox).toEqual({ enabled: false });
    expect(attrs("gallery").linkTo).toBe("lightbox");
    await escape(dialog(__("Segments.ImageLink")));
    await batch(__("ImageLink.Enlarge"));
    expect(attrs("a").lightbox).toEqual({ enabled: true });
    await batch(__("ColorControl.None"));
    expect(attrs("a").linkDestination).toBe("none");
    expect(navigation()).toBeNull();
    store.setPalette({
      ...store.palette, imageLightboxEnabled: true,
      imageLightboxVariants: { "no-lightbox": false },
    });
    const variant = findById(canvas.view.state.doc, "a")!;
    canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(variant.pos, "style", "no-lightbox"));
    await batch(__("ImageLink.Enlarge"));
    expect(attrs("a").lightbox).toEqual({ enabled: true });
    expect(attrs("b").lightbox).toBeNull();
    await batch(__("GalleryLink.ToMedia"));
    expect(attrs("a").lightbox).toBeNull();
    expect(attrs("b").lightbox).toEqual({ enabled: false });
    store.setPalette({ ...store.palette, canEditImageLightbox: false });
    await press(ui, __("Common.Link"));
    const enlarge = [
      ...document.body.querySelectorAll<HTMLButtonElement>('[role="menu"] button'),
    ].find((button) => button.textContent?.startsWith(__("ImageLink.Enlarge")))!;
    expect(enlarge.disabled).toBe(true);
    await escape(document.body.querySelector<HTMLElement>('[role="menu"]')!);
    const bound = findById(canvas.view.state.doc, "a")!;
    canvas.view.dispatch(
      canvas.view.state.tr.setNodeMarkup(bound.pos, undefined, {
        ...bound.node.attrs,
        [BINDINGS_ATTR]: { link: { source: "test/link" } },
      }),
    );
    await flush();
    expect(namedButton(ui, __("Common.Link")).disabled).toBe(true);
    await select("gallery");
    canvas.view.setProps({ editable: () => false });
    store.notify();
    await flush();
    expect(namedButton(ui, __("Common.Link")).disabled).toBe(true);
  } finally {
    render(null, ui);
    canvas.destroy();
  }
});

it("图库链接媒体读取返回时切块或原图替换，拒绝迟到批改", async () => {
  const pending = deferred<ReturnType<typeof mediaInfo> | null>();
  let lookup = pending;
  const media = { ...fakeMediaService(), get: () => lookup.promise };
  const { canvas, ui, select } = await setupToolbar(BlockTools, media, {
    v: 1,
    blocks: [
      {
        id: "gallery",
        type: "core/gallery",
        children: [{ id: "a", type: "core/image", attrs: { media: 7, src: "/before.png" } }],
      },
      { id: "other", type: "core/paragraph", attrs: { text: "其他" } },
    ],
  });
  try {
    await select("gallery");
    await press(ui, __("Common.Link"));
    clickText(document.body.querySelector('[role="menu"]')!, __("GalleryLink.ToMedia"));
    await select("other");
    pending.resolve(mediaInfo(7));
    await flush();
    expect(findById(canvas.view.state.doc, "gallery")!.node.attrs.linkTo).toBe("none");
    expect(findById(canvas.view.state.doc, "a")!.node.attrs.link).toBe("");
    lookup = deferred<ReturnType<typeof mediaInfo> | null>();
    await select("gallery");
    await press(ui, __("Common.Link"));
    clickText(document.body.querySelector('[role="menu"]')!, __("GalleryLink.ToMedia"));
    const before = findById(canvas.view.state.doc, "a")!;
    canvas.view.dispatch(
      canvas.view.state.tr.setNodeMarkup(before.pos, undefined, {
        ...before.node.attrs,
        media: 8,
        src: "/replacement.png",
      }),
    );
    lookup.resolve(mediaInfo(7));
    await flush();
    expect(findById(canvas.view.state.doc, "gallery")!.node.attrs.linkTo).toBe("none");
    expect(findById(canvas.view.state.doc, "a")!.node.attrs.link).toBe("");
  } finally {
    render(null, ui);
    canvas.destroy();
  }
});

it("图片转封面保留说明，位置、全高恢复与替换重置均可撤销", async () => {
  const replacement = mediaInfo(83, { url: "/cover-new.png" });
  const media = fakeMediaService({ picks: [[replacement]] });
  const { canvas, ui, select } = await setupToolbar(BlockTools, media, {
    v: 1,
    blocks: [
      {
        id: "image",
        type: "core/image",
        attrs: { src: "/cover-old.png", caption: "<strong>说明</strong>" },
      },
    ],
  });
  try {
    await select("image");
    await press(ui, __("Cover.AddText"));
    expect(canvas.getTree().blocks[0]!.type).toBe("core/cover");
    expect(canvas.view.state.doc.firstChild!.textContent).toBe("说明");
    await press(ui, __("Cover.ContentPosition"));
    await press(document.body, "bottom right");
    expect(canvas.view.state.doc.firstChild!.attrs.contentPosition).toBe("bottom right");
    canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(0, "minHeight", "430px"));
    await flush();
    await press(ui, __("Cover.FullHeight"));
    expect(canvas.view.state.doc.firstChild!.attrs.minHeight).toBe("100vh");
    await press(ui, __("Cover.FullHeight"));
    expect(canvas.view.state.doc.firstChild!.attrs.minHeight).toBe("430px");
    await press(ui, __("ImageReplace.Replace"));
    await press(imageReplacePanel(), __("ImageReplace.OpenLibrary"));
    expect(canvas.view.state.doc.firstChild!.attrs.src).toBe("/cover-new.png");
    await press(ui, __("ImageReplace.Replace"));
    await press(imageReplacePanel(), __("ImageReplace.Reset"));
    expect(canvas.view.state.doc.firstChild!.attrs.src).toBe("");
    expect(canvas.view.state.doc.firstChild!.textContent).toBe("说明");
    undo(canvas.view.state, canvas.view.dispatch);
    expect(canvas.view.state.doc.firstChild!.attrs.src).toBe("/cover-new.png");
  } finally {
    render(null, ui);
    canvas.destroy();
  }
});

it("封面空态与替换共用图片视频媒体库，上传拦截错误类型并保留内容选区", async () => {
  const image = mediaInfo(81);
  const video = mediaInfo(82, { url: "/background.mp4", mimeType: "video/mp4" });
  const invalid = mediaInfo(83, { mimeType: "application/pdf" });
  const pick = vi
    .fn()
    .mockResolvedValueOnce([invalid])
    .mockResolvedValueOnce([video])
    .mockResolvedValueOnce([image])
    .mockResolvedValueOnce([video])
    .mockResolvedValueOnce([invalid]);
  const original = window.npui;
  window.npui = { pickMedia: pick };
  const fetcher = vi.fn(async (_input: RequestInfo | URL, options?: RequestInit) => {
    const file = (options?.body as FormData).get("file") as File;
    return new Response(
      JSON.stringify(mediaInfo(84, { url: `/media/${file.name}`, mimeType: file.type })),
      {
        headers: { "Content-Type": "application/json" },
      },
    );
  });
  const media = createMediaService(
    {
      apiBase: "/api/v1",
      csrf: { header: "X-CSRF", token: "test" },
      user: { id: 1, name: "编辑", capabilities: ["media:upload"] },
      locale: "zh-CN",
      page: { url: "/edit", title: "编辑", pluginId: "netpress" },
    },
    fetcher,
    7,
  );
  const { canvas, ui, select } = await setupToolbar(BlockTools, media, {
    v: 1,
    blocks: [{ id: "cover", type: "core/cover", attrs: {} }],
  });
  try {
    const before = canvas.getTree();
    const placeholderInput = canvas.view.dom.querySelector<HTMLInputElement>('input[type="file"]')!;
    expect(placeholderInput.accept).toBe("image/*,video/*");
    await press(canvas.view.dom, __("Cover.Library"));
    expect(canvas.getTree()).toEqual(before);
    await press(canvas.view.dom, __("Cover.Library"));
    expect(canvas.view.state.doc.firstChild!.attrs.backgroundType).toBe("video");
    expect(canvas.view.state.doc.firstChild!.childCount).toBe(1);
    await select("cover");
    const selection = canvas.view.state.selection.toJSON();
    const content = canvas.view.state.doc.firstChild!.content;
    for (const item of [image, video]) {
      await press(ui, __("ImageReplace.Replace"));
      await press(imageReplacePanel(), __("ImageReplace.OpenLibrary"));
      expect(canvas.view.state.doc.firstChild!.attrs).toMatchObject({
        media: item.id,
        src: item.url,
        backgroundType: item.mimeType.startsWith("video/") ? "video" : "image",
      });
      expect(canvas.view.state.selection.toJSON()).toEqual(selection);
    }
    const valid = canvas.getTree();
    await press(ui, __("ImageReplace.Replace"));
    await press(imageReplacePanel(), __("ImageReplace.OpenLibrary"));
    expect(canvas.getTree()).toEqual(valid);
    expect(imageReplacePanel().querySelector('[role="alert"]')!.textContent).toBe(
      __("Cover.UnsupportedMedia"),
    );
    for (const [name, type] of [
      ["bad.pdf", "application/pdf"],
      ["new.png", "image/png"],
      ["new.mp4", "video/mp4"],
    ] as const) {
      if (!imageReplacePanel()) await press(ui, __("ImageReplace.Replace"));
      await press(imageReplacePanel(), __("ImageReplace.Upload"));
      const input = ui.querySelector<HTMLInputElement>('input[type="file"]')!;
      expect(input.accept).toBe("image/*,video/*");
      Object.defineProperty(input, "files", {
        configurable: true,
        value: [new File(["data"], name, { type })],
      });
      input.dispatchEvent(new Event("change", { bubbles: true }));
      await flush();
      if (type === "application/pdf") {
        expect(fetcher).not.toHaveBeenCalled();
        expect(canvas.getTree()).toEqual(valid);
      } else {
        expect(canvas.view.state.doc.firstChild!.attrs.backgroundType).toBe(
          type.startsWith("video/") ? "video" : "image",
        );
        expect(canvas.view.state.doc.firstChild!.content.eq(content)).toBe(true);
        expect(canvas.view.state.selection.toJSON()).toEqual(selection);
        expect((fetcher.mock.lastCall![1]!.body as FormData).get("attachedTo")).toBe("7");
      }
    }
    expect(pick).toHaveBeenCalledTimes(5);
    for (const [options] of pick.mock.calls)
      expect(options).toEqual({ mimePrefixes: ["image/", "video/"], attachedTo: 7 });
  } finally {
    window.npui = original;
    render(null, ui);
    canvas.destroy();
  }
});

it("封面视频网址经过受信任解析，保留文字并支持重开、替换及清除", async () => {
  const url = "https://www.youtube.com/watch?v=abcdefghijk";
  const replacements = [
    mediaInfo(85, { url: "/replacement.mp4", mimeType: "video/mp4" }),
    mediaInfo(86),
  ];
  const media = fakeMediaService({
    picks: [null, ...replacements.map((item) => [item])],
    embeds: {
      [url]: {
        provider: "youtube",
        title: null,
        url,
        html: "",
        backgroundPlayerUrl: "https://www.youtube.com/embed/abcdefghijk?mute=1&loop=1",
      },
    },
  });
  const { canvas, ui, select } = await setupToolbar(BlockTools, media, {
    v: 1,
    blocks: [
      {
        id: "cover",
        type: "core/cover",
        attrs: {
          media: 5,
          src: "/old.png",
          useFeaturedImage: true,
          dimRatio: 70,
          hasParallax: true,
          isRepeated: true,
          focalPoint: { x: 0.2, y: 0.3 },
        },
        children: [{ id: "p", type: "core/paragraph", attrs: { text: "保留文字" } }],
      },
    ],
  });
  try {
    await select("cover");
    const before = canvas.getTree();
    const open = async () => {
      await press(
        ui,
        __(
          canvas.view.state.doc.firstChild!.attrs.useFeaturedImage
            ? "Cover.AddMedia"
            : "ImageReplace.Replace",
        ),
      );
      await press(imageReplacePanel(), __("Cover.EmbedVideoURL"));
      return dialog(__("Cover.VideoURL"));
    };
    let panel = await open();
    await fill(field(panel), url);
    await press(panel, __("ImageReplace.Cancel"));
    expect(canvas.getTree()).toEqual(before);
    panel = await open();
    await fill(field(panel), "https://unsupported.example/video");
    await press(panel, __("Cover.AddVideo"));
    expect(panel.querySelector('[role="alert"]')!.textContent).toBe(
      __("Cover.UnsupportedVideoURL"),
    );
    expect(canvas.getTree()).toEqual(before);
    await fill(field(panel), url);
    await press(panel, __("Cover.AddVideo"));
    expect(canvas.view.state.doc.firstChild!.attrs).toMatchObject({
      src: url,
      backgroundType: "embed-video",
      media: null,
      useFeaturedImage: false,
      hasParallax: false,
      isRepeated: false,
      focalPoint: null,
    });
    expect(canvas.view.state.doc.firstChild!.textContent).toBe("保留文字");
    expect(JSON.stringify(canvas.getTree())).not.toContain("backgroundPlayerUrl");
    expect(labels(ui)).not.toContain(__("Cover.CropBackground"));
    panel = await open();
    expect(field(panel).value).toBe(url);
    await press(panel, __("ImageReplace.Cancel"));
    await press(ui, __("ImageReplace.Replace"));
    await press(imageReplacePanel(), __("ImageReplace.OpenLibrary"));
    // 媒体选择取消仍保留视频，可继续清除。
    expect(canvas.view.state.doc.firstChild!.attrs.backgroundType).toBe("embed-video");
    await press(ui, __("ImageReplace.Replace"));
    await press(imageReplacePanel(), __("ImageReplace.Reset"));
    expect(canvas.view.state.doc.firstChild!.attrs).toMatchObject({
      src: "",
      backgroundType: "image",
      media: null,
      dimRatio: 70,
    });
    expect(canvas.view.state.doc.firstChild!.textContent).toBe("保留文字");
    await restore(canvas);
    expect(canvas.view.state.doc.firstChild!.attrs.backgroundType).toBe("embed-video");
    for (const item of replacements) {
      await press(ui, __("ImageReplace.Replace"));
      await press(imageReplacePanel(), __("ImageReplace.OpenLibrary"));
      expect(canvas.view.state.doc.firstChild!.attrs).toMatchObject({
        media: item.id,
        src: item.url,
        backgroundType: item.mimeType.startsWith("video/") ? "video" : "image",
      });
      expect(canvas.view.state.doc.firstChild!.textContent).toBe("保留文字");
    }
    panel = await open();
    await fill(field(panel), url);
    await press(panel, __("Cover.AddVideo"));
    expect(canvas.view.state.doc.firstChild!.attrs.backgroundType).toBe("embed-video");
  } finally {
    render(null, ui);
    canvas.destroy();
  }
});

it("空封面视频初始化段落，异步取消、切块、后加绑定与只读均不误写", async () => {
  const url = "https://vimeo.com/123456789";
  const embed = {
    provider: "vimeo",
    title: null,
    url,
    html: "",
    backgroundPlayerUrl: "https://player.vimeo.com/video/123456789?background=1",
  };
  const media = fakeMediaService();
  const lookup = vi.spyOn(media, "resolveEmbed");
  const { canvas, ui, select } = await setupToolbar(BlockTools, media, {
    v: 1,
    blocks: [
      { id: "cover", type: "core/cover", attrs: {} },
      { id: "other", type: "core/cover", attrs: {} },
    ],
  });
  try {
    await select("cover");
    const before = canvas.getTree();
    const submit = async () => {
      await select("cover");
      await press(ui, __("Cover.AddMedia"));
      await press(imageReplacePanel(), __("Cover.EmbedVideoURL"));
      const panel = dialog(__("Cover.VideoURL"));
      await fill(field(panel), url);
      await press(panel, __("Cover.AddVideo"));
      return panel;
    };
    for (const action of ["cancel", "switch", "binding", "readonly"] as const) {
      const pending = deferred<typeof embed | null>();
      lookup.mockReturnValueOnce(pending.promise);
      const panel = await submit();
      if (action === "cancel") await press(panel, __("ImageReplace.Cancel"));
      if (action === "switch") await select("other");
      if (action === "binding")
        await patchBlock(canvas, { [BINDINGS_ATTR]: { src: { source: "plugin/image" } } });
      if (action === "readonly") canvas.view.setProps({ editable: () => false });
      pending.resolve(embed);
      await flush();
      expect(canvas.view.state.doc.firstChild!.attrs.src).toBeNull();
      expect(canvas.view.state.doc.firstChild!.childCount).toBe(0);
      if (action === "switch") await select("cover");
      if (action === "binding" || action === "readonly") {
        await press(panel, __("ImageReplace.Cancel"));
        if (action === "binding") await patchBlock(canvas, { [BINDINGS_ATTR]: null });
        if (action === "readonly") canvas.view.setProps({ editable: () => true });
        await flush();
      }
    }
    const late = deferred<typeof embed | null>();
    lookup.mockReturnValueOnce(late.promise);
    const timers = vi.spyOn(globalThis, "setTimeout");
    const timedOut = await submit();
    const expire = timers.mock.calls.find(([, delay]) => delay === 15000)![0];
    timers.mockRestore();
    if (typeof expire === "function") expire();
    await flush();
    expect(timedOut.querySelector('[role="alert"]')!.textContent).toBe(__("Cover.VideoURLFailed"));
    late.resolve(embed);
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.src).toBeNull();
    await press(timedOut, __("ImageReplace.Cancel"));
    lookup.mockResolvedValueOnce(embed);
    await submit();
    expect(canvas.view.state.doc.firstChild!.attrs).toMatchObject({
      src: url,
      dimRatio: 50,
      backgroundType: "embed-video",
    });
    expect(canvas.view.state.doc.firstChild!.firstChild!.type.name).toBe("core_paragraph");
    await restore(canvas);
    expect(canvas.getTree().blocks[0]).toEqual(before.blocks[0]);
  } finally {
    render(null, ui);
    canvas.destroy();
  }
});

it("封面检查器独立切换固定与重复背景，启用固定清除焦点，焦点和遮罩可继续编辑", async () => {
  const { canvas, ui, store, select } = await setupToolbar(BlockTools, undefined, {
    v: 1,
    blocks: [
      {
        id: "cover",
        type: "core/cover",
        attrs: { src: "/background.png" },
        children: [{ id: "p", type: "core/paragraph", attrs: { text: "文字" } }],
      },
    ],
  });
  const inspector = document.createElement("div");
  document.body.append(inspector);
  mounts.push(inspector);
  try {
    await select("cover");
    render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, inspector);
    await flush();
    const toggle = async (suffix: string) => {
      inspector.querySelector<HTMLInputElement>(`#npe-cover-${suffix}`)!.click();
      await flush();
    };
    const focalX = () => inspector.querySelector<HTMLInputElement>("#npe-cover-focal-x")!;
    await fill(focalX(), "25");
    expect(canvas.view.state.doc.firstChild!.attrs.focalPoint).toEqual({ x: 0.25, y: 0.5 });
    await toggle("parallax");
    expect(canvas.view.state.doc.firstChild!.attrs).toMatchObject({
      hasParallax: true,
      isRepeated: false,
      focalPoint: null,
    });
    await toggle("repeated");
    expect(canvas.view.state.doc.firstChild!.attrs).toMatchObject({
      hasParallax: true,
      isRepeated: true,
      focalPoint: null,
    });
    await fill(focalX(), "75");
    expect(canvas.view.state.doc.firstChild!.attrs.focalPoint).toEqual({ x: 0.75, y: 0.5 });
    await toggle("repeated");
    expect(canvas.view.state.doc.firstChild!.attrs).toMatchObject({
      hasParallax: true,
      isRepeated: false,
      focalPoint: { x: 0.75, y: 0.5 },
    });
    await press(inspector, __("Cover.Styles"));
    await fill(inspector.querySelector<HTMLInputElement>("#npe-cover-dim")!, "30");
    expect(canvas.view.state.doc.firstChild!.attrs.dimRatio).toBe(30);
    undo(canvas.view.state, canvas.view.dispatch);
    expect(canvas.view.state.doc.firstChild!.attrs.dimRatio).toBe(100);
  } finally {
    render(null, inspector);
    render(null, ui);
    canvas.destroy();
  }
});

it("特色图封面通过添加媒体回退：取消不写，选图后单次撤销恢复特色模式和子块", async () => {
  const item = mediaInfo(95);
  const media = fakeMediaService({ picks: [null, [item]] });
  const { canvas, ui, select } = await setupToolbar(BlockTools, media, {
    v: 1,
    blocks: [
      {
        id: "featured",
        type: "core/cover",
        attrs: { useFeaturedImage: true },
        children: [{ id: "text", type: "core/paragraph", attrs: { text: "特色文字" } }],
      },
    ],
  });
  try {
    await select("featured");
    const before = canvas.getTree();
    await press(ui, __("Cover.AddMedia"));
    expect(imageReplacePanel().querySelector(".npe-image-replace__current")).toBeNull();
    await press(imageReplacePanel(), __("ImageReplace.OpenLibrary"));
    expect(canvas.getTree()).toEqual(before);
    await press(ui, __("Cover.AddMedia"));
    await press(imageReplacePanel(), __("ImageReplace.OpenLibrary"));
    expect(canvas.view.state.doc.firstChild!.attrs).toMatchObject({
      useFeaturedImage: false,
      media: 95,
      src: item.url,
    });
    expect(canvas.view.state.doc.firstChild!.textContent).toBe("特色文字");
    undo(canvas.view.state, canvas.view.dispatch);
    expect(canvas.getTree()).toEqual(before);
  } finally {
    render(null, ui);
    canvas.destroy();
  }
});

it("特色图封面按透明度取色，换图忽略过期结果且保留新旧手选遮罩", async ({ onTestFinished }) => {
  const older = mediaInfo(91);
  const newer = mediaInfo(92);
  const unreadable = mediaInfo(93);
  const replacement = mediaInfo(94);
  const pending = deferred<void>();
  const decode = vi.fn(function (this: HTMLImageElement) {
    const source = this.getAttribute("src");
    if (source === older.url) return pending.promise;
    if (source === unreadable.url) return Promise.reject(new DOMException("无法解码", "EncodingError"));
    return Promise.resolve();
  });
  const originalDecode = Object.getOwnPropertyDescriptor(HTMLImageElement.prototype, "decode");
  Object.defineProperty(HTMLImageElement.prototype, "decode", { configurable: true, value: decode });
  onTestFinished(() => {
    if (originalDecode) Object.defineProperty(HTMLImageElement.prototype, "decode", originalDecode);
    else Reflect.deleteProperty(HTMLImageElement.prototype, "decode");
  });
  const width = vi.spyOn(HTMLImageElement.prototype, "naturalWidth", "get").mockReturnValue(3);
  const height = vi.spyOn(HTMLImageElement.prototype, "naturalHeight", "get").mockReturnValue(1);
  const context = vi.spyOn(HTMLCanvasElement.prototype, "getContext").mockImplementation(() => {
    let source: string | null = null;
    return {
      drawImage(image: HTMLImageElement) { source = image.getAttribute("src"); },
      getImageData() {
        // 白色完全不透明，蓝色权重为其三分之一，透明绿像素无权重。
        const pixels = source === newer.url
          ? [255, 255, 255, 255, 0, 0, 255, 85, 0, 255, 0, 0]
          : [0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255];
        return { data: new Uint8ClampedArray(pixels) };
      },
    } as unknown as CanvasRenderingContext2D;
  });
  onTestFinished(() => {
    width.mockRestore();
    height.mockRestore();
    context.mockRestore();
  });

  let featured: number | null = older.id;
  const media = fakeMediaService({
    items: { [older.id]: older, [newer.id]: newer, [unreadable.id]: unreadable, [replacement.id]: replacement },
    picks: [[replacement]],
  });
  const { canvas, ui, select, store } = await setupToolbar(BlockTools, media, {
    v: 1,
    blocks: [
      {
        id: "cover",
        type: "core/cover",
        attrs: { src: "/original.png", dimRatio: 30 },
        children: [{ id: "caption", type: "core/paragraph", attrs: { text: "封面说明" } }],
      },
      {
        id: "manual",
        type: "core/cover",
        attrs: { useFeaturedImage: true, overlayColor: "ink", isUserOverlayColor: true, dimRatio: 20 },
      },
      {
        id: "legacy",
        type: "core/cover",
        attrs: { useFeaturedImage: true, customOverlayColor: "#000000", dimRatio: 20 },
      },
    ],
  }, CORE_BLOCKS, { featuredMediaId: () => featured });
  const { view } = canvas;
  const block = (id: string) => findById(view.state.doc, id)!.node;
  const attrs = () => block("cover").attrs;
  const changeFeatured = async (id: number | null) => {
    featured = id;
    canvas.events.dispatchEvent(new Event("npe:featured-media"));
    store.notify();
    await flush();
  };
  try {
    store.setPalette({
      colors: [{ slug: "ink", name: "墨色", value: "#000000" }],
      spacing: [], fontSizes: [], fontFamilies: [],
    });
    await select("cover");
    await press(ui, __("ImageReplace.Replace"));
    const toggle = () => namedButton(imageReplacePanel(), __("Cover.UseFeatured"));
    expect(toggle().getAttribute("aria-checked")).toBe("false");
    await press(imageReplacePanel(), __("Cover.UseFeatured"));
    expect(attrs()).toMatchObject({ useFeaturedImage: true, src: "", media: null, dimRatio: 30 });
    expect(decode.mock.contexts.map((image) => image.getAttribute("src"))).toEqual([
      older.url, older.url, older.url,
    ]);
    expect(undoDepth(view.state)).toBe(1);

    await changeFeatured(newer.id);
    expect(attrs()).toMatchObject({
      customOverlayColor: "#ddddff", isUserOverlayColor: false, isDark: false,
    });
    expect(view.dom.querySelector(".np-cover__media")?.getAttribute("src")).toBe(newer.url);
    expect(block("manual").attrs).toMatchObject({
      overlayColor: "ink", customOverlayColor: null, isUserOverlayColor: true, isDark: false,
    });
    expect(block("legacy").attrs).toMatchObject({
      overlayColor: null, customOverlayColor: "#000000", isUserOverlayColor: true, isDark: false,
    });
    const current = canvas.getTree();
    pending.resolve();
    await flush();
    expect(canvas.getTree()).toEqual(current);
    expect(undoDepth(view.state)).toBe(1);

    await changeFeatured(unreadable.id);
    expect(attrs()).toMatchObject({ customOverlayColor: "#FFF", isDark: false });
    await changeFeatured(null);
    expect(attrs()).toMatchObject({ customOverlayColor: "#FFF", isDark: false });
    await changeFeatured(newer.id);
    expect(canvas.getTree()).toEqual(current);

    await press(ui, __("ImageReplace.Replace"));
    expect(toggle().getAttribute("aria-checked")).toBe("true");
    await press(imageReplacePanel(), __("ImageReplace.OpenLibrary"));
    expect(attrs()).toMatchObject({
      useFeaturedImage: false, src: replacement.url, media: replacement.id,
      overlayColor: "ink", customOverlayColor: null, isDark: true, dimRatio: 30,
    });
    expect(undoDepth(view.state)).toBe(2);
    await restore(canvas);
    expect(canvas.getTree()).toEqual(current);
    expect(undoDepth(view.state)).toBe(1);

    await press(ui, __("ImageReplace.Replace"));
    await press(imageReplacePanel(), __("ImageReplace.Reset"));
    expect(attrs()).toMatchObject({
      useFeaturedImage: false, src: "", media: null, dimRatio: 30,
      overlayColor: null, customOverlayColor: null,
    });
    expect(block("cover").textContent).toBe("封面说明");
    await restore(canvas);
    expect(canvas.getTree()).toEqual(current);
    expect(undoDepth(view.state)).toBe(1);
  } finally {
    render(null, ui);
    canvas.destroy();
  }
});

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
let mounts: HTMLElement[] = [];

it("日期工具栏按站点时区编辑自定义值和文章实体，查询、修改与只读来源不误写", async () => {
  const definition: BlockDefinition = {
    name: "core/post-date",
    title: "日期",
    category: "theme",
    icon: "calendar",
    attributes: {
      datetime: { type: "string", default: null, bindable: true },
      displayType: { type: "enum", values: ["date", "modified"], default: "date" },
      textAlign: { type: "enum", values: ["left", "center", "right"], default: null },
      isLink: { type: "boolean", default: false },
    },
    content: { kind: "none" },
    supports: {},
  };
  const query: BlockDefinition = {
    name: "core/query",
    title: "查询",
    category: "theme",
    icon: "query",
    attributes: {},
    content: { kind: "blocks" },
    supports: {},
  };
  const original = "2026-11-03T13:22:00.000Z";
  const { canvas, store, ui, select } = await setupToolbar(
    BlockTools,
    undefined,
    {
      v: 1,
      blocks: [
        { id: "custom-date", type: "core/post-date", attrs: { datetime: original, isLink: true } },
        {
          id: "post-date",
          type: "core/post-date",
          bindings: { datetime: { source: "core/content", args: { key: "date" } } },
        },
        { id: "legacy-date", type: "core/post-date" },
        {
          id: "modified-date",
          type: "core/post-date",
          bindings: { datetime: { source: "core/content", args: { key: "modified" } } },
        },
        {
          id: "plugin-date",
          type: "core/post-date",
          bindings: { datetime: { source: "test/date" } },
        },
        {
          id: "query",
          type: "core/query",
          children: [{ id: "query-date", type: "core/post-date" }],
        },
        {
          id: "template",
          type: "core/post-template",
          children: [{ id: "template-date", type: "core/post-date" }],
        },
      ],
    },
    [...CORE_BLOCKS, definition, query, { ...query, name: "core/post-template" }],
  );
  const listeners = new Set<() => void>();
  let post = { id: 42, publishedAt: original, createdAt: original };
  const edit = vi.fn((patch: { publishedAt: string | null }) => {
    post = { ...post, ...patch } as typeof post;
    for (const listener of listeners) listener();
  });
  const app = {
    store,
    ui: { get: () => ({ zoomedOut: false }) },
    notices: { notify: vi.fn() },
    data: { site: { timeZone: "Asia/Shanghai", timeFormat: "HH:mm", weekStart: 1 } },
    post: {
      current: () => post,
      edit,
      subscribe(listener: () => void) {
        listeners.add(listener);
        return () => listeners.delete(listener);
      },
    },
  } as unknown as AppServices;
  render(
    <AppContext.Provider value={app}>
      <DateTimePicker
        value={{ year: 2026, month: 11, day: 3, hours: 21, minutes: 22 }}
        weekStart={1}
        twelveHour={false}
        onChange={() => {}}
      />
      <BlockTools store={store} container={canvas.view.dom.parentElement} announce={() => {}} />
    </AppContext.Provider>,
    ui,
  );
  const dateInput = (panel: ParentNode, key: string) =>
    [...panel.querySelectorAll<HTMLInputElement>("input")].find(
      (input) =>
        document.getElementById(input.getAttribute("aria-labelledby") ?? "")?.textContent ===
        __(key),
    )!;
  const changeNumber = async (input: HTMLInputElement, value: string) => {
    input.focus();
    input.value = value;
    input.dispatchEvent(new Event("change", { bubbles: true }));
    await flush();
  };
  try {
    await select("custom-date");
    await press(ui, __("BlockTools.AlignText"));
    await press(document.body.querySelector('[role="menu"]')!, __("BlockTools.AlignTextCenter"));
    expect(findById(store.state.doc, "custom-date")!.node.attrs.textAlign).toBe("center");
    expect(findById(store.state.doc, "custom-date")!.node.attrs.align).toBeUndefined();
    await press(ui, __("DateToolbar.ChangeDate"));
    let panel = dialog(__("DateToolbar.Date"));
    const hours = dateInput(panel, "DateTimePicker.Hour");
    expect(hours.value).toBe("21");
    const ids = [...document.querySelectorAll("[id]")].map((element) => element.id);
    expect(new Set(ids).size).toBe(ids.length);
    await changeNumber(hours, "20");
    expect(document.activeElement).toBe(hours);
    expect(findById(store.state.doc, "custom-date")!.node.attrs).toMatchObject({
      datetime: "2026-11-03T12:22:00.000Z",
      isLink: true,
    });
    expect(edit).not.toHaveBeenCalled();
    await escape(panel);
    expect(document.activeElement).toBe(namedButton(ui, __("DateToolbar.ChangeDate")));
    await restore(canvas);
    expect(findById(store.state.doc, "custom-date")!.node.attrs.datetime).toBe(original);
    await press(ui, __("DateToolbar.ChangeDate"));
    panel = dialog(__("DateToolbar.Date"));
    const day = [...panel.querySelectorAll<HTMLButtonElement>('[role="gridcell"]')].find(
      (button) => button.textContent === "4",
    )!;
    day.click();
    await flush();
    expect(findById(store.state.doc, "custom-date")!.node.attrs.datetime).toBe(
      "2026-11-04T13:22:00.000Z",
    );
    const before = Date.now();
    await press(panel, __("Rows.Now"));
    expect(
      Date.parse(findById(store.state.doc, "custom-date")!.node.attrs.datetime),
    ).toBeGreaterThanOrEqual(before);
    await escape(panel);
    for (const id of ["post-date", "legacy-date"]) {
      await select(id);
      await press(ui, __("DateToolbar.ChangeDate"));
      panel = dialog(__("DateToolbar.PublishDate"));
      await changeNumber(
        dateInput(panel, "DateTimePicker.Minute"),
        id === "post-date" ? "30" : "40",
      );
      expect(edit).toHaveBeenLastCalledWith({
        publishedAt: id === "post-date" ? "2026-11-03T13:30:00.000Z" : "2026-11-03T13:40:00.000Z",
      });
      expect(findById(store.state.doc, id)!.node.attrs.datetime).toBeNull();
      await press(panel, __("Rows.Now"));
      expect(edit).toHaveBeenLastCalledWith({ publishedAt: null });
      // 下一次循环继续从原始实体日期编辑。
      post = { ...post, publishedAt: original };
      for (const listener of listeners) listener();
      await escape(panel);
    }
    for (const id of ["modified-date", "plugin-date", "query-date", "template-date"]) {
      await select(id);
      expect(namedButton(ui, __("DateToolbar.ChangeDate"))).toBeUndefined();
    }
    await select("custom-date");
    canvas.view.setProps({ editable: () => false });
    store.notify();
    await flush();
    expect(namedButton(ui, __("DateToolbar.ChangeDate"))).toBeUndefined();
  } finally {
    render(null, ui);
    canvas.destroy();
  }
});

it("装饰图隐藏链接入口但保留替换，替换不回填媒体的替代文字", async () => {
  const replacement = mediaInfo(77, { url: "/new.png", alt: "媒体自身文案" });
  const media = fakeMediaService({ picks: [[replacement]], items: { 77: replacement } });
  const pick = vi.spyOn(media, "pick");
  const { canvas, ui, select } = await setupToolbar(BlockTools, media, {
    v: 1,
    blocks: [{ id: "image", type: "core/image", attrs: { src: "/old.png", isDecorative: true } }],
  });
  try {
    await select("image");
    expect(namedButton(ui, __("Common.Link"))).toBeUndefined();
    expect(namedButton(ui, __("VideoControls.AddCaption"))).toBeUndefined();
    expect(namedButton(ui, __("VideoControls.RemoveCaption"))).toBeUndefined();
    expect(namedButton(ui, "替换")).toBeDefined();
    await press(ui, "替换");
    expect(media.calls).not.toContain("pick:image/");
    await press(imageReplacePanel(), "打开媒体库");
    expect(pick).toHaveBeenCalledWith({ mime: "image/" });
    expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({
      src: "/new.png",
      media: 77,
      isDecorative: true,
    });
    expect(canvas.getTree().blocks[0]!.attrs).not.toHaveProperty("alt");
    expect(canvas.getTree().blocks[0]!.attrs).not.toHaveProperty("link");
    expect(canvas.view.dom.querySelector("img")!.getAttribute("role")).toBe("none");
  } finally {
    render(null, ui);
    canvas.destroy();
  }
});

const imageReplacePanel = () => document.body.querySelector<HTMLElement>(".npe-image-replace")!;

it("图片替换菜单：URL取消和应用、上传、重置撤销保留说明并清除旧地址回退", async () => {
  const media = fakeMediaService();
  const { canvas, ui, select } = await setupToolbar(BlockTools, media, {
    v: 1,
    blocks: [
      {
        id: "image",
        type: "core/image",
        attrs: {
          src: "/old.png",
          url: "/legacy.png",
          media: 7,
          caption: "保留说明",
          alt: "作者文案",
        },
      },
    ],
  });
  try {
    const open = () => press(ui, "替换");
    const attrs = () => canvas.getTree().blocks[0]!.attrs ?? {};
    await select("image");
    await open();
    expect(imageReplacePanel().querySelector('a[href="/old.png"]')).not.toBeNull();
    expect(namedButton(imageReplacePanel(), "复制链接")).toBeDefined();
    await press(imageReplacePanel(), "编辑链接");
    await fill(field(imageReplacePanel()), "/cancelled.png");
    await press(imageReplacePanel(), "取消");
    expect(attrs().src).toBe("/old.png");
    if (!imageReplacePanel()) await open();
    await press(imageReplacePanel(), "编辑链接");
    await fill(field(imageReplacePanel()), "javascript:alert(1)");
    await press(imageReplacePanel(), "应用");
    expect(attrs().src).toBe("/old.png");
    await fill(field(imageReplacePanel()), " /changed.png ");
    await press(imageReplacePanel(), "应用");
    expect(attrs()).toMatchObject({ src: "/changed.png", caption: "保留说明", alt: "作者文案" });
    expect(attrs().media).toBeUndefined();
    expect(attrs()).not.toHaveProperty("url");
    await open();
    const uploadClick = vi.spyOn(
      ui.querySelector<HTMLInputElement>('input[accept="image/*"]')!,
      "click",
    );
    await press(imageReplacePanel(), "上传");
    expect(uploadClick).toHaveBeenCalledOnce();
    const input = ui.querySelector<HTMLInputElement>('input[accept="image/*"]')!;
    Object.defineProperty(input, "files", {
      configurable: true,
      value: [new File(["PNG"], "new.png", { type: "image/png" })],
    });
    input.dispatchEvent(new Event("change", { bubbles: true }));
    await flush();
    expect(media.calls).toContain("upload:new.png");
    expect(attrs()).toMatchObject({ src: "/media/new.png", caption: "保留说明" });
    const beforeReset = canvas.getTree();
    await open();
    await press(imageReplacePanel(), "重置");
    expect(canvas.view.dom.querySelector("figure")?.getAttribute("data-state")).toBe("empty");
    expect(attrs()).not.toHaveProperty("src");
    expect(attrs()).not.toHaveProperty("url");
    expect(attrs()).not.toHaveProperty("caption");
    await restore(canvas);
    expect(canvas.getTree()).toEqual(beforeReset);
  } finally {
    render(null, ui);
    canvas.destroy();
  }
});

it("图片异步替换按稳定ID保存，切块不误写且后加绑定阻止上传覆盖", async () => {
  const picked = deferred<readonly ReturnType<typeof mediaInfo>[] | null>();
  const uploaded = deferred<ReturnType<typeof mediaInfo>>();
  const media = fakeMediaService({ upload: () => uploaded.promise });
  vi.spyOn(media, "pick").mockReturnValue(picked.promise);
  const neighbor: Block = { id: "neighbor", type: "core/image", attrs: { src: "/neighbor.png" } };
  const { canvas, ui, select } = await setupToolbar(BlockTools, media, {
    v: 1,
    blocks: [{ id: "image", type: "core/image", attrs: { src: "/old.png" } }, neighbor],
  });
  try {
    await select("image");
    await press(ui, "替换");
    await press(imageReplacePanel(), "打开媒体库");
    await select("neighbor");
    picked.resolve([mediaInfo(9, { url: "/late.png" })]);
    await flush();
    expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({ src: "/late.png", media: 9 });
    expect(canvas.getTree().blocks[1]).toEqual(neighbor);
    await select("image");
    await press(ui, "替换");
    await press(imageReplacePanel(), "上传");
    const input = ui.querySelector<HTMLInputElement>('input[accept="image/*"]')!;
    Object.defineProperty(input, "files", {
      configurable: true,
      value: [new File(["PNG"], "late.png", { type: "image/png" })],
    });
    input.dispatchEvent(new Event("change", { bubbles: true }));
    await flush();
    await patchBlock(canvas, { [BINDINGS_ATTR]: { src: { source: "plugin/image" } } });
    uploaded.resolve(mediaInfo(10, { url: "/bound-upload.png" }));
    await flush();
    expect(canvas.getTree().blocks[0]!.attrs!.src).toBe("/late.png");
    expect(canvas.getTree().blocks[1]).toEqual(neighbor);
    // ID 单独绑定也要阻止地址/媒体/重置替换，保留普通原文和绑定声明。
    await patchBlock(canvas, { [BINDINGS_ATTR]: { media: { source: "plugin/media" } } });
    const before = canvas.getTree();
    for (const replacement of [
      { kind: "url", url: "/manual.png" },
      { kind: "media", item: mediaInfo(11) },
      { kind: "reset" },
    ] as const) {
      expect(replaceImage("image", replacement)(canvas.view.state, canvas.view.dispatch)).toBe(
        false,
      );
    }
    expect(canvas.getTree()).toEqual(before);
    const replace = namedButton(ui, "替换");
    if (replace && !replace.disabled) {
      await press(ui, "替换");
      for (const action of ["打开媒体库", "上传", "重置", "编辑链接"])
        expect(namedButton(imageReplacePanel(), action).disabled).toBe(true);
    }
  } finally {
    render(null, ui);
    canvas.destroy();
  }
});

it("正文和代码的实际脚注菜单插入到选区末尾，编号与返回链接往返焦点并可撤销", async () => {
  for (const type of ["core/paragraph", "core/code"]) {
    const { canvas, ui } = await setupToolbar(BlockTools, undefined, {
      v: 1,
      blocks: [{ id: "source", type, attrs: { text: "甲乙丙" } }],
    });
    try {
      canvas.view.dispatch(
        canvas.view.state.tr.setSelection(TextSelection.create(canvas.view.state.doc, 1, 3)),
      );
      await flush();
      await press(ui, __("Common.More"));
      await press(document.body, __("Footnotes.Title"));
      await flush();
      const reference = canvas.view.dom.querySelector<HTMLElement>("sup[data-fn]")!;
      expect(reference).not.toBeNull();
      expect(canvas.view.state.doc.firstChild!.textContent).toBe("甲乙1丙");
      const id = reference.dataset.fn!,
        note = document.getElementById(id)!;
      expect(document.activeElement).toBe(note);
      expect(note.contains(document.getSelection()!.anchorNode)).toBe(true);
      const saved = canvas.getTree();
      expect(saved.blocks.at(-1)!.type).toBe("core/footnotes");
      expect(
        type === "core/code" ? saved.blocks[0]!.attrs!.formattedText : saved.blocks[0]!.attrs!.text,
      ).toContain("甲乙<sup");
      document.querySelector<HTMLAnchorElement>(`a[href="#${id}-link"]`)!.click();
      await flush();
      expect(canvas.view.hasFocus()).toBe(true);
      expect(canvas.view.state.selection.from).toBe(4);
      reference.querySelector("a")!.click();
      await flush();
      expect(document.activeElement).toBe(note);
      canvas.view.dispatch(closeHistory(canvas.view.state.tr));
      expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
      expect(canvas.getTree().blocks[0]).toEqual({ id: "source", type, attrs: { text: "甲乙丙" } });
      expect(canvas.getTree().blocks).toHaveLength(2);
      expect(canvas.getTree().blocks[1]!.type).toBe("core/footnotes");
      expect(canvas.view.state.doc.lastChild!.attrs.notes).toEqual([]);
    } finally {
      render(null, ui);
      canvas.destroy();
    }
  }
});

it("出处脚注沿用内部选区，注释格式栏编辑对应note并返回原出处", async () => {
  const { canvas, store, ui } = await setupToolbar(BlockTools, undefined, {
    v: 1,
    blocks: [
      {
        id: "q",
        type: "core/quote",
        attrs: { text: "正文不变", citation: "甲乙丙", citationFormat: "html" },
      },
    ],
  });
  const host = document.createElement("div");
  document.body.append(host);
  mounts.push(host);
  act(() => render(<QuoteFormatToolbar store={store} enabled announce={() => {}} />, host));
  await flush();
  let active: EditorView | undefined;
  const capture = (event: Event) => {
    const detail = (event as CustomEvent<QuoteFormatDetail>).detail;
    if (detail.action !== "close") active = detail.view;
  };
  canvas.view.dom.addEventListener(QUOTE_FORMAT_EVENT, capture);
  try {
    const cite = canvas.view.dom.querySelector<HTMLElement>("cite")!;
    cite.focus();
    await flush();
    const citationView = active!;
    citationView.dispatch(
      citationView.state.tr.setSelection(TextSelection.create(citationView.state.doc, 0, 2)),
    );
    await flush();
    await press(document.querySelector(".npe-quote-format")!, __("Common.More"));
    await press(document.body, __("Footnotes.Title"));
    await flush();
    expect(canvas.getTree().blocks[0]!.attrs!.text).toBe("正文不变");
    expect(canvas.getTree().blocks[0]!.attrs!.citation).toContain("甲乙<sup");
    const reference = cite.querySelector<HTMLElement>("sup[data-fn]")!,
      id = reference.dataset.fn!;
    const note = document.getElementById(id)!;
    expect(document.activeElement).toBe(note);
    const noteView = active!;
    expect(noteView.dom).toBe(note);
    const bar = document.querySelector<HTMLElement>(
      `.npe-quote-format[aria-label="${__("Footnotes.Title")}"]`,
    )!;
    expect(bar).not.toBeNull();
    await press(bar, __("Main.Bold"));
    noteView.dispatch(noteView.state.tr.insertText("注记"));
    await flush();
    expect(canvas.getTree().blocks.at(-1)!.attrs!.notes).toEqual([
      { id, content: "<strong>注记</strong>" },
    ]);
    document.querySelector<HTMLAnchorElement>(`a[href="#${id}-link"]`)!.click();
    await flush();
    expect(document.activeElement).toBe(cite);
    expect(citationView.state.selection.from).toBe(3);
    expect(canvas.getTree().blocks[0]!.attrs!.text).toBe("正文不变");
  } finally {
    canvas.view.dom.removeEventListener(QUOTE_FORMAT_EVENT, capture);
    render(null, host);
    render(null, ui);
    canvas.destroy();
  }
});

it("引文扩选尚未通知PM时，工具栏接收最后一个字并恢复原生选区", async () => {
  const { canvas, store, ui } = await setupToolbar(BlockTools, undefined, {
    v: 1,
    blocks: [{ id: "quote", type: "core/quote", attrs: { text: "正文", citation: "示例作者" } }],
  });
  const host = document.createElement("div");
  document.body.append(host);
  mounts.push(host);
  act(() => render(<QuoteFormatToolbar store={store} enabled announce={() => {}} />, host));
  await flush();
  let inner: EditorView | undefined;
  const capture = (event: Event) => {
    inner = (event as CustomEvent<QuoteFormatDetail>).detail.view;
  };
  canvas.view.dom.addEventListener(QUOTE_FORMAT_EVENT, capture);
  try {
    const cite = canvas.view.dom.querySelector<HTMLElement>("cite")!;
    cite.focus();
    await flush();
    inner!.dispatch(inner!.state.tr.setSelection(TextSelection.create(inner!.state.doc, 0, 3)));
    await flush();
    // 原生选区已扩到第四字，但 selectionchange 尚未交给内层 PM。
    const selection = document.getSelection()!;
    selection.setBaseAndExtent(cite.firstChild!, 0, cite.firstChild!, 4);
    expect(selection.toString()).toBe("示例作者");
    expect(inner!.state.selection.to).toBe(3);
    const bar = document.querySelector<HTMLElement>(".npe-quote-format")!;
    const bold = namedButton(bar, __("Main.Bold"));
    act(() => {
      bold.dispatchEvent(new MouseEvent("mousedown", { bubbles: true, cancelable: true }));
      bold.click();
    });
    await flush();
    expect(cite.querySelector("strong")?.textContent).toBe("示例作者");
    expect(inner!.state.selection.to).toBe(4);
    expect(selection.toString()).toBe("示例作者");
    expect(document.activeElement).toBe(cite);
    inner!.dispatch(inner!.state.tr.setSelection(TextSelection.create(inner!.state.doc, 0, 3)));
    await flush();
    const text = cite.querySelector("strong")!.firstChild!;
    selection.setBaseAndExtent(text, 0, text, 4);
    cite.dispatchEvent(new KeyboardEvent("keyup", { key: "ArrowRight", bubbles: true }));
    expect(inner!.state.selection.to).toBe(4);
    inner!.dispatch(inner!.state.tr.setSelection(TextSelection.create(inner!.state.doc, 0, 3)));
    await flush();
    selection.setBaseAndExtent(text, 4, text, 0);
    expect(inner!.state.selection.to).toBe(3);
    // 反向扩选后直接按格式快捷键，也不能使用上一次 selectionchange 的旧范围。
    cite.dispatchEvent(new KeyboardEvent("keydown", { key: "i", ctrlKey: true, bubbles: true }));
    await flush();
    expect(cite.querySelector("em")?.textContent).toBe("示例作者");
    expect(selection.toString()).toBe("示例作者");
    expect(inner!.state.selection.anchor).toBe(4);
    expect(inner!.state.selection.head).toBe(0);
    const italic = cite.querySelector("em")!.firstChild!;
    selection.setBaseAndExtent(italic, 0, italic, 2);
    cite.dispatchEvent(new MouseEvent("mouseup", { bubbles: true }));
    expect(inner!.state.selection.to).toBe(2);
    expect(canvas.getTree().blocks[0]!.attrs!.text).toBe("正文");
  } finally {
    canvas.view.dom.removeEventListener(QUOTE_FORMAT_EVENT, capture);
    render(null, host);
    render(null, ui);
    canvas.destroy();
  }
});

it("引文浮栏只格式化内部选区，空光标链接可插入地址并保留新窗口设置", async () => {
  const { canvas, store, select } = await setupToolbar(
    BlockTools,
    fakeMediaService({ picks: [[mediaInfo(15, { width: 80 })]] }),
    {
      v: 1,
      blocks: [{ id: "quote", type: "core/quote", attrs: { text: "保留正文" } }],
    },
  );
  const host = document.createElement("div");
  document.body.append(host);
  mounts.push(host);
  act(() => render(<QuoteFormatToolbar store={store} enabled announce={() => {}} />, host));
  await flush();
  let inner: EditorView | undefined;
  const capture = (event: Event) => {
    inner = (event as CustomEvent<QuoteFormatDetail>).detail.view;
  };
  canvas.view.dom.addEventListener(QUOTE_FORMAT_EVENT, capture);
  await select("quote");
  await press(document.body, __("Quote.AddCitation"));
  expect(inner).toBeDefined();
  const bar = () => document.querySelector<HTMLElement>(".npe-quote-format")!;
  expect(bar().querySelectorAll("button")).toHaveLength(4);
  expect([...bar().querySelectorAll("button")].every((button) => !button.disabled)).toBe(true);
  const cite = inner!.dom;
  vi.spyOn(cite, "getBoundingClientRect").mockReturnValue(new DOMRect(100, 200, 400, 20));
  window.dispatchEvent(new Event("scroll"));
  await flush();
  expect(bar().style.left).toBe("221px");
  expect(bar().style.top).toBe("142px");
  await press(bar(), __("Main.Bold"));
  await press(bar(), __("Main.Italic"));
  expect(inner!.state.storedMarks?.map((mark) => mark.type.name)).toEqual(["strong", "em"]);
  await press(bar(), __("Main.Bold"));
  await press(bar(), __("Main.Italic"));
  // 内部 Mod-K 事件不能打开正文链接或后台命令面板。
  cite.dispatchEvent(new KeyboardEvent("keydown", { key: "k", ctrlKey: true, bubbles: true }));
  await flush();
  const link = () => document.querySelector<HTMLElement>(".npe-wlink")!;
  await fill(field(link()), "javascript:alert(1)");
  link().querySelector<HTMLButtonElement>(".npe-wlink__submit")!.click();
  await flush();
  expect(link().querySelector('[role="alert"]')).not.toBeNull();
  expect(inner!.state.doc.textContent).toBe("");
  await fill(field(link()), "https://example.test/citation");
  link().querySelector<HTMLInputElement>('[type="checkbox"]')!.click();
  await flush();
  link().querySelector<HTMLButtonElement>(".npe-wlink__submit")!.click();
  await flush();
  expect(document.activeElement).toBe(cite);
  expect(inner!.state.doc.textContent).toBe("https://example.test/citation");
  expect(canvas.getTree().blocks[0]!.attrs!.text).toBe("保留正文");
  expect(canvas.getTree().blocks[0]!.attrs!.citation).toContain('target="_blank"');
  await press(bar(), __("Common.Link"));
  await press(link(), __("Common.Edit"));
  expect(link().querySelector<HTMLInputElement>('[type="checkbox"]')!.checked).toBe(true);
  link().dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
  await flush();
  inner!.dispatch(inner!.state.tr.setSelection(TextSelection.create(inner!.state.doc, 0, 5)));
  await flush();
  await press(bar(), __("Main.Bold"));
  expect(inner!.state.doc.rangeHasMark(0, 5, inner!.state.schema.marks.strong!)).toBe(true);
  expect(inner!.state.doc.textContent).toBe("https://example.test/citation");
  expect(canvas.getTree().blocks[0]!.attrs!.text).toBe("保留正文");
  await press(bar(), __("Common.More"));
  await press(document.body, __("BlockFormats.KeyboardInput"));
  expect(inner!.state.doc.rangeHasMark(0, 5, inner!.state.schema.marks.kbd!)).toBe(true);
  vi.spyOn(inner!, "coordsAtPos").mockImplementation((pos) => ({
    left: pos === 0 ? 400 : 450,
    right: pos === 0 ? 400 : 450,
    top: 300,
    bottom: 320,
  }));
  await press(bar(), __("Common.More"));
  await press(document.body, __("Common.Language"));
  const languageDialog = () =>
    document.querySelector<HTMLElement>(
      '[role="dialog"][aria-label="' + __("Common.Language") + '"]',
    )!;
  expect(languageDialog().style.left).toBe("400px");
  expect(languageDialog().style.top).toBe("328px");
  languageDialog().dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
  await flush();
  expect(languageDialog()).toBeNull();
  expect(inner!.state.selection.from).toBe(0);
  expect(inner!.state.selection.to).toBe(5);
  await press(bar(), __("Common.More"));
  await press(document.body, __("Common.Language"));
  const languageForm = document.querySelector<HTMLFormElement>(".npe-language")!;
  expect(languageForm.querySelector("select")!.value).toBe("ltr");
  await fill(languageForm.querySelector("input")!, "fr");
  languageForm.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
  await flush();
  expect(inner!.state.doc.rangeHasMark(0, 5, inner!.state.schema.marks.language!)).toBe(true);
  expect(canvas.getTree().blocks[0]!.attrs!.text).toBe("保留正文");
  expect(document.activeElement).toBe(cite);
  await press(bar(), __("Common.More"));
  await press(document.body, __("BlockFormats.InlineImage"));
  expect(canvas.getTree().blocks[0]!.attrs!.citation).toContain('class="wp-image-15"');
  expect(canvas.getTree().blocks[0]!.attrs!.citation).toContain("width: 80px;");
  expect(canvas.getTree().blocks[0]!.attrs!.text).toBe("保留正文");
  render(null, host);
  canvas.view.dom.removeEventListener(QUOTE_FORMAT_EVENT, capture);
  expect(document.querySelector(".npe-quote-format")).toBeNull();
  canvas.destroy();
});

it("代码选字可经正式工具栏加粗斜体链接及更多格式，保存重开仍为原始源码", async () => {
  const text = "  <tag>\n\n &\t文字";
  const { ui, canvas } = await setupToolbar(
    BlockTools,
    fakeMediaService({ picks: [[mediaInfo(16)]] }),
    {
      v: 1,
      blocks: [{ id: "code", type: "core/code", attrs: { text, language: "html" } }],
    },
  );
  const selectText = async (from: number, to: number) => {
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(TextSelection.create(canvas.view.state.doc, from, to)),
    );
    await flush();
  };
  await selectText(1, 5);
  expect(namedButton(ui, __("Main.Bold")).disabled).toBe(false);
  await press(ui, __("Main.Bold"));
  await selectText(5, 7);
  await press(ui, __("Main.Italic"));
  await selectText(7, 9);
  await press(ui, __("Common.Link"));
  const link = document.querySelector<HTMLElement>(".npe-wlink")!;
  await fill(field(link), "/code");
  link.querySelector<HTMLButtonElement>(".npe-wlink__submit")!.click();
  await flush();
  await selectText(10, 12);
  await press(ui, __("Common.More"));
  const menu = document.querySelector<HTMLElement>('[role="menu"]')!;
  [...menu.querySelectorAll<HTMLButtonElement>("button")]
    .find((button) => button.textContent?.startsWith(__("Main.Strikethrough")))!
    .click();
  await flush();
  await selectText(1, 5);
  await press(ui, __("Common.More"));
  const formatItems = [...document.querySelectorAll<HTMLButtonElement>('[role="menu"] button')];
  expect(formatItems.slice(0, 10).map((button) => button.textContent)).toEqual([
    __("BlockFormats.Superscript"),
    __("BlockFormats.Subscript"),
    expect.stringContaining(__("BlockFormats.InlineCode")),
    __("BlockFormats.InlineImage"),
    expect.stringContaining(__("Main.Strikethrough")),
    __("InlineMath.Title"),
    __("Footnotes.Title"),
    __("Common.Language"),
    __("BlockFormats.KeyboardInput"),
    __("BlockFormats.Highlight"),
  ]);
  await press(document.body, __("BlockFormats.KeyboardInput"));
  await press(ui, __("Common.More"));
  await press(document.body, __("Common.Language"));
  const language = document.querySelector<HTMLFormElement>(".npe-language")!;
  await fill(language.querySelector("input")!, "en");
  language.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
  await flush();
  const saved = canvas.getTree();
  expect(saved.blocks[0]!.attrs!.text).toBe(text);
  expect(saved.blocks[0]!.attrs!.formattedText).toContain("<strong>");
  expect(saved.blocks[0]!.attrs!.formattedText).toContain("<em>");
  expect(saved.blocks[0]!.attrs!.formattedText).toContain('href="/code"');
  expect(saved.blocks[0]!.attrs!.formattedText).toContain("<s>");
  expect(saved.blocks[0]!.attrs!.formattedText).toContain("<kbd>");
  expect(saved.blocks[0]!.attrs!.formattedText).toContain('<bdo lang="en" dir="ltr">');
  canvas.setTree(saved);
  expect(canvas.getTree()).toEqual(saved);
  expect(canvas.view.state.doc.firstChild!.textContent).toBe(text);
  await selectText(1, canvas.view.state.doc.content.size - 1);
  await press(ui, __("Common.More"));
  [...document.querySelectorAll<HTMLButtonElement>('[role="menu"] button')]
    .find((button) => button.textContent?.startsWith(__("Main.ClearFormatting")))!
    .click();
  await flush();
  expect(canvas.getTree().blocks[0]!.attrs).toEqual({ text, language: "html" });
  await selectText(1, 5);
  await press(ui, __("Common.More"));
  await press(document.body, __("BlockFormats.InlineImage"));
  expect(canvas.getTree().blocks[0]!.attrs!.text).toBe(text.slice(4));
  expect(canvas.getTree().blocks[0]!.attrs!.formattedText).toContain('class="wp-image-16"');
  expect(document.querySelector("form.npe-inline-image input")).not.toBeNull();
});

const DOC = {
  v: 1 as const,
  blocks: [
    { id: "img", type: "core/image", attrs: { src: "/a.png" } },
    {
      id: "l",
      type: "core/list",
      children: [
        { id: "i1", type: "core/list-item", attrs: { text: "一" } },
        { id: "i2", type: "core/list-item", attrs: { text: "二" } },
      ],
    },
    {
      id: "c",
      type: "core/columns",
      children: [
        { id: "c1", type: "core/column", children: [{ id: "p1", type: "core/paragraph" }] },
        { id: "c2", type: "core/column", children: [{ id: "p2", type: "core/paragraph" }] },
      ],
    },
    { id: "code", type: "core/code", attrs: { text: "x", language: "csharp" } },
    {
      id: "bs",
      type: "core/buttons",
      children: [{ id: "b1", type: "core/button", attrs: { text: "去", url: "https://x" } }],
    },
    { id: "g", type: "core/gallery", attrs: { items: [1], columns: 2 } },
    { id: "t", type: "core/table", attrs: { rows: [{ cells: ["a"] }] } },
  ],
};

/** 按稳定 ID 定位区块，包括实际选中的嵌套列表项。 */
function posOf(canvas: Canvas, id: string): number {
  return findById(canvas.view.state.doc, id)!.pos;
}

async function setupToolbar(
  Toolbar: typeof BlockTools,
  media: MediaService = fakeMediaService(),
  tree: BlockTree = DOC,
  definitions: readonly BlockDefinition[] = CORE_BLOCKS,
  options?: Pick<CanvasOptions, "bindingForm" | "plugins" | "featuredMediaId">,
) {
  const host = document.createElement("div");
  const ui = document.createElement("div");
  document.body.append(host, ui);
  mounts.push(host, ui);
  const said: string[] = [];
  const canvas = createCanvas(host, { ...options, definitions, tree, media });
  const store = createStore(canvas, null, media);
  const dispatch = canvas.view.props.dispatchTransaction!;
  canvas.view.setProps({
    dispatchTransaction(tr) {
      dispatch.call(canvas.view, tr);
      store.notify(tr);
    },
  });
  const select = async (id: string, inside = false) => {
    const pos = posOf(canvas, id);
    const sel = inside
      ? TextSelection.create(canvas.view.state.doc, pos + 2)
      : NodeSelection.create(canvas.view.state.doc, pos);
    canvas.view.dispatch(canvas.view.state.tr.setSelection(sel));
    await flush();
  };
  render(<Toolbar store={store} container={host} announce={(t) => said.push(t)} />, ui);
  await flush();
  return { canvas, store, ui, said, select };
}

afterEach(() => {
  for (const el of mounts) {
    render(null, el);
    el.remove();
  }
  mounts = [];
});

function labels(ui: ParentNode): string[] {
  return [...ui.querySelectorAll<HTMLElement>('[role="toolbar"] button')].map(
    (b) => b.getAttribute("aria-label") ?? b.textContent?.trim() ?? "",
  );
}

function clickText(root: ParentNode, text: string) {
  const button = [...root.querySelectorAll("button")].find((b) => b.textContent?.trim() === text);
  if (!button) throw new Error(`没有「${text}」`);
  button.dispatchEvent(new MouseEvent("click", { bubbles: true }));
}

it("切换父引用时引文按钮刷新，绑定变化同步禁用操作", async () => {
  const tree: BlockTree = {
    v: 1,
    blocks: [
      { id: "q1", type: "core/quote", attrs: { text: "正文", citation: "作者", align: "center" } },
      { id: "q2", type: "core/quote", attrs: { text: "另一引用" } },
    ],
  };
  const { ui, canvas, select } = await setupToolbar(BlockTools, undefined, tree);
  await select("q1");
  const menu = () => document.querySelector<HTMLElement>('[role="menu"]')!;
  expect(namedButton(ui, __("Quote.RemoveCitation"))).toBeDefined();
  await select("q2");
  expect(namedButton(ui, __("Quote.AddCitation"))).toBeDefined();
  await select("q1");
  expect(namedButton(ui, __("Quote.RemoveCitation"))).toBeDefined();
  // 宿主覆盖首次设置；这里保留再次选择清除这一独有分支。
  for (const [menuLabel, option, attribute] of [
    [__("Announce.Alignment"), __("LayoutPanel.WideWidth"), "align"],
    [__("BlockTools.AlignText"), __("BlockTools.AlignTextRight"), "textAlign"],
  ] as const) {
    for (let attempt = 0; attempt < 2; attempt++) {
      await press(ui, menuLabel);
      clickText(menu(), option);
      await flush();
      if (attempt === 0) expect(canvas.view.state.doc.firstChild!.attrs[attribute]).not.toBeNull();
    }
    expect(canvas.view.state.doc.firstChild!.attrs[attribute]).toBeNull();
  }
  const tr = canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {
    citation: { source: "test" },
    textAlign: { source: "test" },
    align: { source: "test" },
  });
  canvas.view.dispatch(tr);
  await flush();
  expect(namedButton(ui, __("Quote.RemoveCitation")).disabled).toBe(true);
  expect(namedButton(ui, __("BlockTools.AlignText")).disabled).toBe(true);
  await press(ui, __("Announce.Alignment"));
  expect(
    [...menu().querySelectorAll<HTMLButtonElement>('[role="menuitemradio"]')].every(
      (item) => item.disabled,
    ),
  ).toBe(true);
});

it("旧引用 registry 未声明 textAlign 时不提供文字对齐按钮", async () => {
  const definitions = CORE_BLOCKS.map((definition) => {
    if (definition.name !== "core/quote") return definition;
    const attributes = { ...definition.attributes };
    delete attributes.textAlign;
    return { ...definition, attributes };
  });
  const quote: Block = {
    id: "q",
    type: "core/quote",
    attrs: { text: "引用", align: "right", textAlign: "center" },
  };
  const { ui, select } = await setupToolbar(
    BlockTools,
    undefined,
    { v: 1, blocks: [quote] },
    definitions,
  );
  await select("q");
  expect(namedButton(ui, __("BlockTools.AlignText"))).toBeUndefined();
});

it("引用样式复制保留引文与绑定，隔离文字对齐和摆放语义", async () => {
  const source: Block = {
    id: "source",
    type: "core/quote",
    attrs: { text: "来源", citation: "来源作者", textAlign: "right", align: "wide" },
  };
  const paragraph: Block = {
    id: "paragraph",
    type: "core/paragraph",
    attrs: { text: "段落", align: "center" },
  };
  const { canvas } = await setupToolbar(BlockTools, undefined, {
    v: 1,
    blocks: [
      source,
      {
        id: "target",
        type: "core/quote",
        attrs: { text: "正文", citation: "保留作者", textAlign: "left", align: "left" },
      },
      {
        id: "bound",
        type: "core/quote",
        attrs: { text: "绑定", textAlign: "center" },
        bindings: { textAlign: { source: "test" } },
      },
      paragraph,
    ],
  });
  pasteBlockStyles(
    canvas.codec,
    ["target", "bound", "paragraph"],
    [source],
  )(canvas.view.state, canvas.view.dispatch);
  expect(canvas.getTree().blocks[1]!.attrs).toEqual({
    text: "正文",
    citation: "保留作者",
    textAlign: "right",
    align: "wide",
  });
  expect(canvas.getTree().blocks[2]!.attrs!.textAlign).toBe("center");
  expect(canvas.getTree().blocks[3]!.attrs!.align).toBe("center");
  pasteBlockStyles(canvas.codec, ["target"], [paragraph])(canvas.view.state, canvas.view.dispatch);
  expect(canvas.getTree().blocks[1]!.attrs!.align).toBe("wide");
  expect(canvas.getTree().blocks[1]!.attrs!.textAlign).toBe("right");
});

// 共用行为只跑正式工具栏；两种链接浮层的差异另在下方矩阵覆盖。
const neighbor = { id: "neighbor", type: "core/paragraph", attrs: { text: "邻块" } };
const track = { src: "/zh.vtt", label: "中文", plugin: "keep" };
const legacyTrack = { extension: "legacy", src: "javascript:legacy" };
function videoTree(attrs: Record<string, unknown> = {}, extra: Block = neighbor): BlockTree {
  return {
    v: 1,
    blocks: [
      { id: "video", type: "core/video", attrs: { src: "/v.mp4", tracks: [], ...attrs } },
      extra,
    ],
  };
}
function buttonTree(): BlockTree {
  return {
    v: 1,
    blocks: [
      {
        ...DOC.blocks[4]!,
        children: [
          {
            id: "b1",
            type: "core/button",
            attrs: {
              text: "<strong>去</strong>",
              url: "/first",
              target: "_blank",
              style: "outline",
              plugin: "keep",
            },
          },
          { id: "b2", type: "core/button", attrs: { text: "邻按钮", url: "/second" } },
        ],
      },
    ],
  };
}
function namedButton(root: ParentNode, label: string): HTMLButtonElement {
  return [...root.querySelectorAll<HTMLButtonElement>("button")].find(
    (button) => (button.getAttribute("aria-label") ?? button.textContent?.trim()) === label,
  )!;
}

it("媒体和文本工具栏编辑布局、链接、图片视频来源与特色图，迟到媒体选择重验来源", async () => {
  let finish: ((value: readonly ReturnType<typeof mediaInfo>[] | null) => void) | undefined;
  const media = fakeMediaService({ items: { 7: mediaInfo(7, { url: "/full.png", attachmentUrl: "/attachment/7" }) } });
  media.pick = () => new Promise((resolve) => { finish = resolve; });
  const { canvas, ui, select } = await setupToolbar(BlockTools, media, { v: 1, blocks: [
    { id: "mt", type: "core/media-text", attrs: { mediaId: 7, mediaUrl: "/original.png", mediaType: "image", mediaLink: "/attachment/7", rel: "sponsored", linkClass: "keep" },
      children: [{ id: "body", type: "core/paragraph", attrs: { text: "保留正文" } }] }, neighbor,
  ] });
  const current = () => findById(canvas.view.state.doc, "mt")!.node;
  const menu = () => dialog(__("ImageReplace.Replace"));
  try {
    await select("mt");
    await press(ui, __("MediaText.Right"));
    expect(current().attrs.mediaPosition).toBe("right");
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true); await flush();
    expect(current().attrs.mediaPosition).toBe("left");
    expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true); await flush();
    await press(ui, __("Common.VerticalAlignment"));
    await press(document.body.querySelector('[role="menu"]')!, __("ButtonGroupLayout.Bottom"));
    expect(current().attrs.verticalAlignment).toBe("bottom");
    const beforeLink = canvas.getTree();
    await press(ui, __("Common.Link"));
    let link = dialog(__("Segments.ImageLink"));
    await press(link, __("ImageLink.ToImage"));
    expect(current().attrs).toMatchObject({ href: "/full.png", linkDestination: "media", rel: "sponsored", linkClass: "keep" });
    expect(link.querySelector(".npe-image-link__summary a")!.textContent).toBe(__("ImageLink.ToImage"));
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true); await flush();
    expect(canvas.getTree()).toEqual(beforeLink);
    expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true); await flush();
    await press(link, __("Common.Edit"));
    expect(link.querySelector<HTMLInputElement>('[role="combobox"]')!.value).toBe("");
    const beforeCancel = canvas.getTree();
    await press(link, __("Linktoolbar.Apply"));
    expect(canvas.getTree()).toEqual(beforeCancel);
    expect(link.querySelector(".npe-image-link__summary a")!.textContent).toBe(__("ImageLink.ToImage"));
    await press(link, __("Common.Edit"));
    await press(link, __("ImageLink.ToAttachment"));
    expect(current().attrs).toMatchObject({ href: "/attachment/7", linkDestination: "attachment" });
    await press(link, __("ImageLink.Settings"));
    const newTab = () => link.querySelector<HTMLInputElement>('input[type="checkbox"]')!;
    newTab().click(); await flush();
    expect(current().attrs).toMatchObject({ linkTarget: "_blank", rel: "sponsored noopener" });
    const settingInput = (key: string) => {
      const label = [...link.querySelectorAll<HTMLLabelElement>("label")].find((item) => item.textContent === __(key))!;
      return document.getElementById(label.htmlFor) as HTMLInputElement;
    };
    await fill(settingInput("ImageLink.Relation"), "ugc sponsored noopener");
    await fill(settingInput("ImageLink.LinkClass"), "hero-link");
    expect(current().attrs.linkClass).toBe("hero-link");
    newTab().click(); await flush();
    expect(current().attrs).toMatchObject({ linkTarget: null, rel: "ugc sponsored" });
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true); await flush();
    expect(current().attrs).toMatchObject({ linkTarget: "_blank", rel: "ugc sponsored noopener" });
    expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true); await flush();
    await press(link, __("Linktoolbar.RemoveLink"));
    expect(current().attrs).toMatchObject({ href: "", linkDestination: "none", linkClass: "hero-link", rel: "ugc sponsored" });
    await press(link, __("ImageLink.Settings"));
    const beforeInvalid = canvas.getTree();
    await fill(link.querySelector<HTMLInputElement>('[role="combobox"]')!, "javascript:alert(1)");
    await press(link, __("Linktoolbar.Apply"));
    expect(link.querySelector('[role="alert"]')).not.toBeNull();
    expect(canvas.getTree()).toEqual(beforeInvalid);
    await escape(link);
    expect(document.activeElement).toBe(namedButton(ui, __("Common.Link")));
    await press(ui, __("Common.Link"));
    link = dialog(__("Segments.ImageLink"));
    await fill(link.querySelector("input")!, "https://example.com/image");
    await press(link, __("Linktoolbar.Apply"));
    expect(current().attrs).toMatchObject({ href: "https://example.com/image", linkDestination: "custom" });
    expect(link.querySelector(".npe-image-link__summary a")!.textContent).toBe("https://example.com/image");
    await escape(link);
    await press(ui, __("ImageReplace.Replace"));
    await press(menu(), __("ImageReplace.EditURL"));
    await fill(menu().querySelector("input")!, "/cancelled.png");
    await press(menu(), __("Common.Cancel"));
    expect(current().attrs.mediaUrl).toBe("/original.png");
    await press(menu(), __("ImageReplace.EditURL"));
    await fill(menu().querySelector("input")!, "/movie.mp4");
    const type = menu().querySelector("select")!;
    type.value = "video"; type.dispatchEvent(new Event("change", { bubbles: true })); await flush();
    await press(menu(), __("ImageReplace.Apply"));
    expect(current().attrs).toMatchObject({ mediaUrl: "/movie.mp4", mediaType: "video", href: null });
    expect(labels(ui)).not.toContain(__("Common.Link"));
    await press(ui, __("ImageReplace.Replace"));
    await press(menu(), __("Cover.UseFeatured"));
    expect(current().attrs).toMatchObject({ useFeaturedImage: true, mediaUrl: "", mediaId: null, imageFill: false });
    await press(ui, __("ImageReplace.Replace")); await press(menu(), __("ImageReplace.OpenLibrary"));
    expect(finish).toBeTypeOf("function");
    await select("neighbor");
    finish!([mediaInfo(42, { alt: "新图片" })]); await flush(); await flush();
    expect(current().attrs).toMatchObject({ mediaId: 42, mediaUrl: "/media/42.png", mediaAlt: "新图片", useFeaturedImage: false });
    await select("mt"); await press(ui, __("ImageReplace.Replace")); await press(menu(), __("ImageReplace.OpenLibrary"));
    const node = current(), pos = findById(canvas.view.state.doc, "mt")!.pos;
    canvas.view.dispatch(canvas.view.state.tr.setNodeMarkup(pos, undefined, { ...node.attrs, mediaUrl: "/changed.png" })); await flush();
    finish!([mediaInfo(43)]); await flush(); await flush();
    expect(current().attrs.mediaUrl).toBe("/changed.png");
    // 绑定曾接管来源后即使撤回，旧选择器也不能重新获得写入权。
    await select("neighbor"); await select("mt");
    await press(ui, __("ImageReplace.Replace")); await press(menu(), __("ImageReplace.OpenLibrary"));
    await patchBlock(canvas, { [BINDINGS_ATTR]: { mediaUrl: { source: "test/media-text" } } });
    await patchBlock(canvas, { [BINDINGS_ATTR]: null });
    finish!([mediaInfo(44)]); await flush(); await flush();
    expect(current().attrs).toMatchObject({ mediaId: 42, mediaUrl: "/changed.png" });
    expect(current().textContent).toBe("保留正文");
    canvas.view.setProps({ editable: () => false }); await select("neighbor"); await select("mt");
    expect(namedButton(ui, __("MediaText.Left")).disabled).toBe(true);
  } finally { render(null, ui); canvas.destroy(); }
});
async function press(root: ParentNode, label: string) {
  namedButton(root, label).click();
  await flush();
}
function dialog(label: string): HTMLElement {
  return document.body.querySelector<HTMLElement>(`[role="dialog"][aria-label="${label}"]`)!;
}
function field(root: ParentNode, label?: string): HTMLInputElement {
  const associated = [...root.querySelectorAll("label")].find((item) => item.textContent === label);
  return root.querySelector<HTMLInputElement>(associated ? `#${associated.htmlFor}` : "input")!;
}
async function fill(input: HTMLInputElement, value: string) {
  input.value = value;
  input.dispatchEvent(new Event("input", { bubbles: true }));
  await flush();
}
async function escape(root: HTMLElement) {
  root.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
  await flush();
}
async function restore(canvas: Canvas) {
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  await flush();
}
async function patchBlock(canvas: Canvas, attrs: Record<string, unknown>) {
  const node = canvas.view.state.doc.child(0);
  canvas.view.dispatch(
    canvas.view.state.tr.setNodeMarkup(0, undefined, { ...node.attrs, ...attrs }),
  );
  await flush();
}
async function sendFile(ui: ParentNode, name: string, type: string) {
  const accept = type === "text/vtt" ? "text/vtt,.vtt" : "video/*";
  const input = ui.querySelector<HTMLInputElement>(`input[accept="${accept}"]`)!;
  Object.defineProperty(input, "files", {
    configurable: true,
    value: [new File(["WEBVTT\n\n"], name, { type })],
  });
  input.dispatchEvent(new Event("change", { bubbles: true }));
  await flush();
}
function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}
const setupVideo = (media = fakeMediaService(), attrs: Record<string, unknown> = {}) =>
  setupToolbar(BlockTools, media, videoTree(attrs));
const tracksPanel = () => document.body.querySelector<HTMLElement>(".npe-video-tracks")!;
const replacePanel = () => document.body.querySelector<HTMLElement>(".npe-video-replace")!;

it("音轨：保留历史/并发字段，默认切换、撤销、取消及媒体新增", async () => {
  const media = fakeMediaService({
    picks: [[mediaInfo(8, { url: "/en.vtt", mimeType: "text/vtt" })]],
  });
  const tracks = [
    { ...track, id: 1, default: true },
    { id: 2, src: "/fr.vtt", label: "Français" },
    legacyTrack,
  ];
  const { ui, canvas, select } = await setupVideo(media, { tracks });
  const current = () => canvas.view.state.doc.child(0).attrs.tracks as Record<string, unknown>[];
  const editFrench = async () => {
    tracksPanel().querySelectorAll<HTMLButtonElement>("li button")[1]!.click();
    await flush();
  };
  await select("video");
  await press(ui, __("VideoTracks.Title"));
  expect(tracksPanel().contains(document.activeElement)).toBe(true);
  expect(tracksPanel().textContent).toContain(__("VideoTracks.LegacyTrack"));
  await editFrench();
  expect(document.activeElement).toBe(field(tracksPanel(), __("VideoTracks.Label")));
  await fill(field(tracksPanel(), __("VideoTracks.Label")), "French");
  await fill(field(tracksPanel(), __("VideoTracks.SourceLanguage")), "fr");
  const kind = tracksPanel().querySelector<HTMLSelectElement>("select")!;
  expect(kind.options).toHaveLength(5);
  kind.value = "captions";
  kind.dispatchEvent(new Event("change", { bubbles: true }));
  await flush();
  tracksPanel().querySelector<HTMLInputElement>('[role="switch"]')!.click();
  await flush();
  await patchBlock(canvas, {
    tracks: current().map((value, at) => (at === 1 ? { ...value, plugin: "later" } : value)),
  });
  await press(tracksPanel(), "应用");
  expect(current()).toEqual([
    { ...tracks[0], default: false },
    {
      ...tracks[1],
      label: "French",
      srcLang: "fr",
      kind: "captions",
      default: true,
      plugin: "later",
    },
    legacyTrack,
  ]);
  await restore(canvas);
  expect(current()[1]).toEqual({ ...tracks[1], plugin: "later" });
  await editFrench();
  await fill(field(tracksPanel(), __("VideoTracks.Label")), "cancelled");
  await escape(field(tracksPanel()));
  expect(current()[1]!.label).toBe("Français");
  await press(tracksPanel(), "打开媒体库");
  expect(media.calls).toContain("pick:text/vtt");
  expect(current()[3]).toMatchObject({ id: 8, src: "/en.vtt" });
  await escape(field(tracksPanel()));
  await press(tracksPanel(), "上传");
  await sendFile(ui, "new.vtt", "text/vtt");
  expect(media.calls).toContain("upload:new.vtt");
  expect(current()).toHaveLength(5);
  await press(tracksPanel(), __("VideoTracks.RemoveTrack"));
  expect(current()).toHaveLength(4);
  await restore(canvas);
  expect(current()).toHaveLength(5);
  expect(current()[2]).toEqual(legacyTrack);
  await escape(tracksPanel());
  expect(tracksPanel()).toBeNull();
  expect(document.activeElement).toBe(namedButton(ui, __("VideoTracks.Title")));
  expect(canvas.getTree().blocks[1]).toEqual(neighbor);
});

it("音轨：切换、绑定、关闭阻止异步误写，无权限没有新增入口", async () => {
  const firstPick = deferred<readonly ReturnType<typeof mediaInfo>[] | null>();
  const closedPick = deferred<readonly ReturnType<typeof mediaInfo>[] | null>();
  const upload = deferred<ReturnType<typeof mediaInfo>>();
  const media = fakeMediaService({ upload: () => upload.promise });
  vi.spyOn(media, "pick")
    .mockReturnValueOnce(firstPick.promise)
    .mockReturnValueOnce(closedPick.promise);
  const { ui, canvas, select } = await setupToolbar(
    BlockTools,
    media,
    videoTree({}, { id: "neighbor", type: "core/video", attrs: { src: "/other.mp4" } }),
  );
  const open = () => press(ui, __("VideoTracks.Title"));
  const untouched = canvas.getTree();
  await select("video");
  await open();
  expect(tracksPanel().textContent).toContain(__("VideoTracks.EmptyHelp"));
  await press(tracksPanel(), "打开媒体库");
  await select("neighbor");
  firstPick.resolve([mediaInfo(9, { mimeType: "text/vtt", url: "/late.vtt" })]);
  await flush();
  expect(canvas.getTree()).toEqual(untouched);
  await select("video");
  await open();
  await sendFile(ui, "late.vtt", "text/vtt");
  await patchBlock(canvas, { [BINDINGS_ATTR]: { tracks: { source: "plugin/tracks" } } });
  upload.resolve(mediaInfo(10, { mimeType: "text/vtt", url: "/late-upload.vtt" }));
  await flush();
  expect(canvas.view.state.doc.child(0).attrs.tracks).toEqual([]);
  expect(tracksPanel().querySelector('[role="alert"]')).not.toBeNull();
  await escape(tracksPanel());
  await patchBlock(canvas, { [BINDINGS_ATTR]: null });
  await open();
  await press(tracksPanel(), "打开媒体库");
  await escape(tracksPanel());
  closedPick.resolve([mediaInfo(11, { mimeType: "text/vtt", url: "/closed.vtt" })]);
  await flush();
  expect(canvas.getTree()).toEqual(untouched);
  Object.assign(media, { canPick: false, canUpload: false });
  await open();
  expect(tracksPanel().textContent).not.toMatch(/打开媒体库|上传/);
  await escape(tracksPanel());
  expect(ui.querySelector('[aria-label="封面"]')).toBeNull();
  expect(namedButton(ui, __("VideoControls.AddCaption")).disabled).toBe(false);
  await press(ui, __("VideoControls.Replace"));
  expect(replacePanel().textContent).not.toMatch(/打开媒体库|上传/);
  expect(namedButton(replacePanel(), __("VideoControls.EditMediaURL"))).toBeDefined();
  await patchBlock(canvas, { [BINDINGS_ATTR]: { poster: { source: "plugin/poster" } } });
  expect(namedButton(replacePanel(), "重置").disabled).toBe(true);
  await press(replacePanel(), "重置");
  expect(canvas.view.state.doc.child(0).attrs.src).toBe("/v.mp4");
});

it("视频：替换、危险URL拦截、上传、重置和说明撤销都保留正确边界", async () => {
  const media = fakeMediaService({
    picks: [[mediaInfo(42, { url: "/chosen.mp4", mimeType: "video/mp4" })]],
  });
  const { ui, canvas, select } = await setupVideo(media, {
    poster: "/poster.jpg",
    caption: "说明",
    tracks: [track],
  });
  const video = () => canvas.view.state.doc.child(0);
  const open = () => press(ui, __("VideoControls.Replace"));
  await select("video");
  await open();
  expect(media.calls).not.toContain("pick:video/");
  expect(replacePanel().contains(document.activeElement)).toBe(true);
  expect(replacePanel().querySelector('a[href="/v.mp4"]')?.getAttribute("rel")).toBe(
    "noopener noreferrer",
  );
  await escape(replacePanel());
  expect(document.activeElement).toBe(namedButton(ui, __("VideoControls.Replace")));
  await open();
  await press(replacePanel(), "打开媒体库");
  expect(media.calls).toContain("pick:video/");
  expect(video().attrs.src).toBe("/chosen.mp4");
  await open();
  await press(replacePanel(), __("VideoControls.EditMediaURL"));
  expect(document.activeElement).toBe(field(replacePanel()));
  await fill(field(replacePanel()), "javascript:alert(1)");
  await press(replacePanel(), "应用");
  expect(replacePanel().querySelector('[role="alert"]')).not.toBeNull();
  expect(video().attrs.src).toBe("/chosen.mp4");
  await fill(field(replacePanel()), "/url.mp4");
  await press(replacePanel(), "应用");
  expect(video().attrs).toMatchObject({ src: "/url.mp4", media: null });
  expect(canvas.view.hasFocus()).toBe(true);
  await open();
  await press(replacePanel(), "上传");
  await sendFile(ui, "new.mp4", "video/mp4");
  expect(media.calls).toContain("upload:new.mp4");
  expect(video().attrs.src).toBe("/media/new.mp4");
  const beforeReset = video();
  await open();
  await press(replacePanel(), "重置");
  expect(video().attrs).toMatchObject({ src: "", poster: "", media: null, tracks: [track] });
  expect(video().content.size).toBe(0);
  expect(canvas.view.hasFocus()).toBe(true);
  await restore(canvas);
  expect(video().eq(beforeReset)).toBe(true);
  canvas.view.dispatch(closeHistory(canvas.view.state.tr));
  await press(ui, __("VideoControls.RemoveCaption"));
  expect(video().content.size).toBe(0);
  await restore(canvas);
  expect(video().textContent).toBe("说明");
  await press(ui, __("VideoControls.RemoveCaption"));
  await press(ui, __("VideoControls.AddCaption"));
  expect(canvas.view.state.selection.from).toBe(1);
  expect(canvas.view.hasFocus()).toBe(true);
  expect(canvas.getTree().blocks[1]).toEqual(neighbor);
});

it("按钮：解除单个链接可撤销，保留正文、扩展属性与相邻按钮", async () => {
  const { ui, canvas, select } = await setupToolbar(BlockTools, undefined, buttonTree());
  await select("bs", true);
  const first = canvas.view.state.doc.child(0).child(0);
  canvas.view.dispatch(
    canvas.view.state.tr.setNodeMarkup(1, undefined, { ...first.attrs, rel: "external nofollow" }),
  );
  const before = canvas.getTree();
  await press(ui, "移除链接");
  const after = canvas.getTree();
  expect(after.blocks[0]!.children![0]!.attrs).toEqual({
    text: "<strong>去</strong>",
    style: "outline",
    plugin: "keep",
  });
  expect(after.blocks[0]!.children![1]).toEqual(before.blocks[0]!.children![1]);
  expect(canvas.view.hasFocus()).toBe(true);
  await restore(canvas);
  expect(canvas.getTree()).toEqual(before);
  for (const binding of ["target", "rel", "both"]) {
    const node = canvas.view.state.doc.child(0).child(0);
    const bindings = {
      ...(binding !== "rel" ? { target: { source: "test/target" } } : {}),
      ...(binding !== "target" ? { rel: { source: "test/rel" } } : {}),
    };
    canvas.view.dispatch(
      canvas.view.state.tr.setNodeMarkup(1, undefined, {
        ...node.attrs,
        [BINDINGS_ATTR]: bindings,
      }),
    );
    await flush();
    await press(ui, "移除链接");
    const attrs = canvas.view.state.doc.child(0).child(0).attrs;
    expect(attrs.url).toBe("");
    expect(attrs.target).toBe(binding === "rel" ? null : "_blank");
    expect(attrs.rel).toBe(binding === "target" ? null : "external nofollow");
    expect(canvas.getTree().blocks[0]!.children![0]!.bindings).toEqual(bindings);
    await restore(canvas);
  }
  await press(ui, "加一个按钮");
  expect(canvas.view.state.doc.child(0).childCount).toBe(3);
});

it.each(["core/paragraph", "core/heading"])(
  "%s：宽度与文字对齐并存，清空保留样式、旧类迁移及绑定受保护",
  async (type) => {
    const attrs = {
      text: "<strong>正文</strong>",
      align: "right",
      color: "#123456",
      plugin: "keep",
    };
    const { ui, canvas, select } = await setupToolbar(BlockTools, undefined, {
      v: 1,
      blocks: [{ id: "text", type, attrs }],
    });
    await select("text");
    canvas.view.dom.style.setProperty("--npa-wp-canvas-content-width", "620px");
    canvas.view.dom.style.setProperty("--npa-wp-canvas-wide-width", "1200px");
    await select("text");
    const width = __("Announce.Alignment");
    const text = __("BlockTools.AlignText");
    expect(labels(ui).indexOf(width)).toBeLessThan(labels(ui).indexOf(text));
    const menu = () => document.body.querySelector<HTMLElement>('[role="menu"]')!;
    const choose = async (value: string) => {
      await press(ui, width);
      [...menu().querySelectorAll<HTMLButtonElement>("button")]
        .find((item) => item.textContent?.startsWith(value))!
        .click();
      await flush();
    };
    await press(ui, width);
    expect(menu().textContent).toContain("620px");
    expect(menu().textContent).toContain("1200px");
    expect(menu().querySelector('[aria-checked="true"]')!.textContent).toContain(
      __("ButtonGroupLayout.None"),
    );
    await escape(menu());
    expect(document.activeElement).toBe(namedButton(ui, width));
    for (const [label, value] of [
      [__("LayoutPanel.WideWidth"), "wide"],
      [__("ButtonGroupLayout.FullWidth"), "full"],
      [__("ButtonGroupLayout.None"), null],
    ] as const) {
      await choose(label);
      expect(canvas.view.state.doc.child(0).attrs.blockWidth).toBe(value);
      expect(canvas.getTree().blocks[0]!.attrs).toMatchObject(attrs);
      expect(canvas.view.state.selection).toBeInstanceOf(NodeSelection);
      expect(canvas.view.hasFocus()).toBe(true);
      await press(ui, width);
      expect(menu().querySelector('[aria-checked="true"]')!.textContent).toContain(label);
      await escape(menu());
    }
    await choose(__("LayoutPanel.WideWidth"));
    await choose(__("LayoutPanel.WideWidth"));
    expect(canvas.view.state.doc.child(0).attrs.blockWidth).toBeNull();

    // 工具栏键盘顺序与视觉顺序一致，文字菜单不会改写区块宽度。
    namedButton(ui, width).focus();
    namedButton(ui, width).dispatchEvent(
      new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true }),
    );
    expect(document.activeElement).toBe(namedButton(ui, text));
    await choose(__("LayoutPanel.WideWidth"));
    await press(ui, text);
    await press(menu(), __("BlockTools.AlignTextCenter"));
    expect(canvas.view.state.doc.child(0).attrs).toMatchObject({
      blockWidth: "wide",
      align: "center",
    });
    await patchBlock(canvas, { blockWidth: null, className: "keep alignfull extra" });
    await press(ui, width);
    expect(menu().querySelector('[aria-checked="true"]')!.textContent).toContain(
      __("ButtonGroupLayout.FullWidth"),
    );
    await escape(menu());
    await patchBlock(canvas, { blockWidth: "wide" });
    await press(ui, width);
    expect(menu().querySelector('[aria-checked="true"]')!.textContent).toContain(
      __("LayoutPanel.WideWidth"),
    );
    await escape(menu());
    await choose(__("ButtonGroupLayout.None"));
    expect(canvas.view.state.doc.child(0).attrs).toMatchObject({
      blockWidth: null,
      className: "keep extra",
      align: "center",
    });
    await select("text", true);
    const selection = canvas.view.state.selection.toJSON();
    await patchBlock(canvas, { className: "alignwide keep alignfull extra" });
    await choose(__("ButtonGroupLayout.FullWidth"));
    expect(canvas.view.state.doc.child(0).attrs).toMatchObject({
      blockWidth: "full",
      className: "keep extra",
      align: "center",
    });
    expect(canvas.view.state.selection.toJSON()).toEqual(selection);
    await patchBlock(canvas, {
      className: "keep alignwide extra",
      [BINDINGS_ATTR]: { className: { source: "plugin/classes" } },
    });
    expect(namedButton(ui, width).disabled).toBe(true);
    await patchBlock(canvas, { className: "keep extra" });
    expect(namedButton(ui, width).disabled).toBe(false);
    await patchBlock(canvas, {
      [BINDINGS_ATTR]: { blockWidth: { source: "plugin/width" } },
    });
    expect(namedButton(ui, width).disabled).toBe(true);
    expect(namedButton(ui, text).disabled).toBe(false);
  },
);

it("文字宽度菜单只在正文或直接支持受限布局的父块中出现", async () => {
  const paragraphs = ["default", "constrained", "flex", "column", "nested"];
  const paragraph = (id: string): Block => ({ id, type: "core/paragraph", attrs: { text: id } });
  const tree: BlockTree = {
    v: 1,
    blocks: [
      ...paragraphs.slice(0, 3).map((id) => ({
        id: `group-${id}`,
        type: "core/group",
        attrs: { layout: { type: id } },
        children: [paragraph(id)],
      })),
      {
        id: "columns",
        type: "core/columns",
        children: [{ id: "col", type: "core/column", children: [paragraph("column")] }],
      },
      {
        id: "outer",
        type: "core/group",
        attrs: { layout: { type: "constrained" } },
        children: [
          {
            id: "inner",
            type: "core/group",
            attrs: { layout: { type: "default" } },
            children: [paragraph("nested")],
          },
        ],
      },
    ],
  };
  const { ui, canvas } = await setupToolbar(BlockTools, undefined, tree);
  for (const id of paragraphs) {
    let pos = -1;
    canvas.view.state.doc.descendants((node, offset) => {
      if (node.attrs.id === id) pos = offset;
    });
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(TextSelection.create(canvas.view.state.doc, pos + 1)),
    );
    await flush();
    expect(labels(ui).includes(__("Announce.Alignment"))).toBe(id === "constrained");
    expect(labels(ui)).toContain(__("BlockTools.AlignText"));
  }
});

it("按钮组：父子共享菜单，只改组布局，可逐次撤销并保护绑定及未知布局", async () => {
  const tree: BlockTree = {
    v: 1,
    blocks: [{ ...buttonTree().blocks[0]!, attrs: { layout: { plugin: "keep" } } }],
  };
  const { ui, canvas, select } = await setupToolbar(BlockTools, undefined, tree);
  await select("bs", true);
  const selected = canvas.view.state.selection.toJSON();
  const menu = () => document.body.querySelector<HTMLElement>('[role="menu"]')!;
  const choose = async (control: string, value: string) => {
    await press(ui, control);
    await press(menu(), value);
  };
  const width = __("Announce.Alignment");
  const justify = __("LayoutToolbar.ChangeItemsJustification");
  const vertical = __("ButtonGroupLayout.ChangeVertical");
  await press(ui, width);
  expect(
    menu().querySelector('[role="menuitemradio"][aria-checked="true"]')!.textContent,
  ).toContain(__("ButtonGroupLayout.None"));
  await escape(menu());
  await press(ui, vertical);
  expect(
    menu().querySelector('[role="menuitemradio"][aria-checked="true"]')!.textContent,
  ).toContain(__("ButtonGroupLayout.Center"));
  await escape(menu());
  // 三类设置都在子按钮选中时写父组，并各自形成一笔可撤销操作。
  for (const [control, value, expected] of [
    [width, __("LayoutPanel.WideWidth"), { align: "wide", layout: { plugin: "keep" } }],
    [
      justify,
      __("ButtonGroupLayout.SpaceBetween"),
      { layout: { plugin: "keep", type: "flex", justifyContent: "space-between" } },
    ],
    [
      vertical,
      __("ButtonGroupLayout.Bottom"),
      { layout: { plugin: "keep", type: "flex", verticalAlignment: "bottom" } },
    ],
  ] as const) {
    const before = canvas.getTree();
    await choose(control, value);
    expect(canvas.getTree().blocks[0]!.attrs).toMatchObject(expected);
    expect(canvas.getTree().blocks[0]!.children).toEqual(before.blocks[0]!.children);
    expect(canvas.view.state.selection.toJSON()).toEqual(selected);
    await restore(canvas);
    expect(canvas.getTree()).toEqual(before);
  }
  await choose(justify, __("LayoutPanel.JustifyItemsCenter"));
  await press(ui, justify);
  expect(menu().querySelector('[role="menuitemradio"]')).toBeNull();
  await press(menu(), __("LayoutPanel.JustifyItemsLeft"));
  expect(canvas.view.state.doc.child(0).attrs.layout).toEqual({ type: "flex", plugin: "keep" });
  await choose(vertical, __("ButtonGroupLayout.Top"));
  await choose(vertical, __("ButtonGroupLayout.Center"));
  expect(canvas.view.state.doc.child(0).attrs.layout).toEqual({ type: "flex", plugin: "keep" });
  await select("bs");
  await choose(width, __("ButtonGroupLayout.FullWidth"));
  expect(canvas.view.state.doc.child(0).attrs.align).toBe("full");
  await patchBlock(canvas, { layout: { type: "plugin/custom", plugin: "keep" } });
  expect(namedButton(ui, justify).disabled).toBe(true);
  expect(namedButton(ui, vertical).disabled).toBe(true);
  await patchBlock(canvas, {
    layout: { type: "flex" },
    [BINDINGS_ATTR]: { align: { source: "plugin/align" }, layout: { source: "plugin/layout" } },
  });
  expect(namedButton(ui, width).disabled).toBe(true);
  expect(namedButton(ui, justify).disabled).toBe(true);
  expect(namedButton(ui, vertical).disabled).toBe(true);
});

describe("工具栏共用区块控件", () => {
  const setup = (media = fakeMediaService()) => setupToolbar(BlockTools, media);

  it("图片：替换、双色、链接和说明切换；属性往返且保护绑定", async () => {
    const { ui, canvas, store, select } = await setup();
    await select("img");
    store.setPalette({
      ...store.palette,
      colors: [
        { slug: "yellow", name: "黄色", value: "#ffee58" },
        { slug: "purple", name: "紫色", value: "#503aa8" },
      ],
      duotones: [{ slug: "yellow-purple", name: "黄紫", shadow: "#ffee58", highlight: "#503aa8" }],
    });
    await flush();
    const duotone = () => document.body.querySelector<HTMLElement>(".npe-image-duotone")!;
    const attrs = () => canvas.view.state.doc.child(0).attrs;
    const original = canvas.getTree();
    const toolbarLabels = labels(ui);
    expect(toolbarLabels.indexOf(__("ImageDuotone.Apply"))).toBeLessThan(
      toolbarLabels.indexOf("链接"),
    );
    // 自绘图标仍保留图标按钮尺寸、无障碍名称和键盘悬停提示。
    for (const label of [__("ImageDuotone.Apply"), __("VideoControls.AddCaption")]) {
      const control = namedButton(ui, label);
      expect(control.classList.contains("has-icon")).toBe(true);
      expect(control.querySelector('svg[viewBox="0 0 24 24"][aria-hidden="true"]')).not.toBeNull();
      vi.useFakeTimers();
      try {
        await act(async () => {
          control.focus();
          await vi.advanceTimersByTimeAsync(700);
        });
        expect(control.querySelector('[role="tooltip"]')?.textContent).toBe(label);
        act(() => control.blur());
      } finally {
        vi.useRealTimers();
      }
    }
    const replaceGroup = namedButton(ui, __("ImageReplace.Replace")).parentElement!;
    expect(
      replaceGroup.previousElementSibling?.classList.contains("npe-wbt__group-separator"),
    ).toBe(true);
    await press(ui, __("ImageDuotone.Apply"));
    expect(duotone().contains(document.activeElement)).toBe(true);
    expect(canvas.getTree()).toEqual(original);
    await press(duotone(), __("ImageDuotone.Shadow"));
    await press(duotone(), "黄色");
    expect(attrs()).toMatchObject({ duotone: ["#ffee58", "#FFFFFF"], duotonePreset: null });
    await press(duotone(), __("ImageDuotone.Highlight"));
    const highlight = duotone().querySelector<HTMLElement>(
      '[role="group"][aria-label="' + __("ImageDuotone.Highlight") + '"]',
    )!;
    await press(highlight, "紫色");
    expect(attrs().duotone).toEqual(["#ffee58", "#503aa8"]);
    // 子取色器保留 alpha；Escape 只先关闭子层，再回到双色工具栏入口。
    highlight.querySelector<HTMLButtonElement>(".npe-color-palette__preview")!.click();
    await flush();
    const picker = document.body.querySelector<HTMLElement>(".npe-color-palette__picker")!;
    await fill(
      picker.querySelector<HTMLInputElement>(`[aria-label="${__("ColorPicker.HexColor")}"]`)!,
      "12345680",
    );
    expect(attrs().duotone).toEqual(["#ffee58", "#12345680"]);
    await escape(picker);
    expect(duotone()).not.toBeNull();
    await press(duotone(), "黄紫");
    expect(attrs()).toMatchObject({ duotone: null, duotonePreset: "yellow-purple" });
    await restore(canvas);
    expect(attrs()).toMatchObject({ duotone: ["#ffee58", "#12345680"], duotonePreset: null });
    await press(duotone(), __("RefControl.Clear"));
    expect(attrs()).toMatchObject({ duotone: null, duotonePreset: null });
    await restore(canvas);
    expect(attrs().duotone).toEqual(["#ffee58", "#12345680"]);
    await press(duotone(), __("ImageDuotone.Unset"));
    await press(highlight, "紫色");
    expect(attrs().duotone).toEqual(["#000000", "#503aa8"]);
    const global = { slug: "warm", name: "暖色", shadow: "#222222", highlight: "#dddddd" };
    store.setPalette({ ...store.palette, blockDuotones: { "core/image": global, "core/image/neutral": null } });
    await patchBlock(canvas, { style: "neutral" });
    await press(duotone(), __("RefControl.Clear"));
    const filter = () => canvas.view.dom.querySelector<HTMLImageElement>(".npe-image img")?.style.filter;
    expect(filter()).toBe("");
    await patchBlock(canvas, { style: null });
    expect(filter()).toContain("#np-duotone-");
    await press(duotone(), __("ImageDuotone.Unset"));
    expect(attrs().duotonePreset).toBe("unset");
    expect(filter()).toBe("");
    await press(duotone(), __("Common.Default"));
    expect(filter()).toContain("#np-duotone-");
    expect(canvas.view.dom.querySelectorAll(".npe-image__duotone")).toHaveLength(1);
    store.setPalette({ ...store.palette, blockDuotones: {} });
    expect(filter()).toBe("");
    await escape(duotone());
    expect(document.activeElement).toBe(namedButton(ui, __("ImageDuotone.Apply")));
    await press(ui, __("ImageDuotone.Apply"));
    const stalePreset = namedButton(duotone(), "黄紫");
    await select("l");
    expect(duotone()).toBeNull();
    stalePreset.click();
    expect(attrs().duotonePreset).toBeNull();
    await select("img");
    await patchBlock(canvas, { [BINDINGS_ATTR]: { duotone: { source: "plugin/color" } } });
    expect(namedButton(ui, __("ImageDuotone.Apply")).disabled).toBe(true);
    await patchBlock(canvas, { [BINDINGS_ATTR]: null });
    canvas.view.setProps({ editable: () => false });
    store.notify();
    await flush();
    expect(namedButton(ui, __("ImageDuotone.Apply")).disabled).toBe(true);
    canvas.view.setProps({ editable: () => true });
    store.notify();
    await flush();
    store.setPalette({ ...store.palette, supportsCustomDuotone: false });
    await flush();
    await press(ui, __("ImageDuotone.Apply"));
    expect(namedButton(duotone(), __("ImageDuotone.Shadow"))).toBeUndefined();
    await press(duotone(), "黄紫");
    expect(attrs().duotonePreset).toBe("yellow-purple");
    await escape(duotone());
    store.setPalette({ ...store.palette, duotones: [] });
    await flush();
    await press(ui, __("ImageDuotone.Apply"));
    await press(duotone(), __("RefControl.Clear"));
    await flush();
    expect(namedButton(ui, __("ImageDuotone.Apply"))).toBeUndefined();
    store.setPalette({ ...store.palette, supportsCustomDuotone: true });
    await flush();
    const source = attrs().src;
    await patchBlock(canvas, { src: "", media: null });
    expect(namedButton(ui, __("ImageDuotone.Apply"))).toBeUndefined();
    await patchBlock(canvas, { src: source });
    expect(labels(ui)).toEqual(expect.arrayContaining(["替换", "链接"]));
    ui.querySelector<HTMLElement>('[aria-label="链接"]')!.click();
    await flush();
    const dialog = document.body.querySelector<HTMLElement>('[role="dialog"]')!;
    expect(dialog.getAttribute("aria-label")).toBe("图片链接");
    const input = dialog.querySelector("input")!;
    input.value = "https://example.com/go";
    input.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    const apply = dialog.querySelector<HTMLElement>('[aria-label="应用"]');
    if (apply) apply.click();
    else clickText(dialog, "应用");
    await flush();
    expect(canvas.view.state.doc.child(0).attrs.link).toBe("https://example.com/go");
    expect(ui.querySelector('[role="dialog"]')).toBeNull();
    // 添加空说明只有选区变化；换块即关闭，输入后移除可单独撤销。
    await select("img");
    const beforeCaption = canvas.getTree();
    await press(ui, __("VideoControls.AddCaption"));
    expect(canvas.view.state.selection).toBeInstanceOf(TextSelection);
    expect(canvas.getTree()).toEqual(beforeCaption);
    expect(namedButton(ui, __("VideoControls.RemoveCaption")).getAttribute("aria-pressed")).toBe(
      "true",
    );
    await select("l");
    await select("img");
    expect(namedButton(ui, __("VideoControls.AddCaption"))).toBeDefined();
    await press(ui, __("VideoControls.AddCaption"));
    canvas.view.dispatch(canvas.view.state.tr.insertText("本地说明"));
    await flush();
    const withCaption = canvas.getTree();
    await press(ui, __("VideoControls.RemoveCaption"));
    expect(canvas.view.state.selection).toBeInstanceOf(NodeSelection);
    expect(canvas.view.state.doc.child(0).textContent).toBe("");
    await restore(canvas);
    expect(canvas.getTree()).toEqual(withCaption);
    await patchBlock(canvas, { [BINDINGS_ATTR]: { caption: { source: "plugin/caption" } } });
    expect(namedButton(ui, __("VideoControls.RemoveCaption")).disabled).toBe(true);
  });

  it("图片：「替换」菜单打开媒体库并换图", async () => {
    const media = fakeMediaService({ picks: [[mediaInfo(42, { alt: "新" })]] });
    const { ui, canvas, select } = await setup(media);
    await select("img");
    await press(ui, "替换");
    await press(imageReplacePanel(), "打开媒体库");
    expect(canvas.view.state.doc.child(0).attrs.media).toBe(42);
    expect(canvas.view.state.doc.child(0).attrs.src).toBe("/media/42.png");
  });

  it("列表：有序 / 无序与缩进", async () => {
    const { ui, canvas, select, said } = await setup();
    await select("i2", true);
    expect(labels(ui)).toEqual(expect.arrayContaining(["列表项", "增加缩进量", "减少缩进量"]));
    expect(ui.querySelector('[aria-label="无序"], [aria-label="顺序"]')).toBeNull();
    // 与 WP 相同，点击父级选择器后才显示整个列表的编号控制。
    ui.querySelector<HTMLButtonElement>(".npe-wbt__parent button")!.click();
    await flush();
    expect(canvas.view.state.selection).toBeInstanceOf(NodeSelection);
    expect(canvas.view.state.selection.from).toBe(posOf(canvas, "l"));
    expect(labels(ui)).toEqual(expect.arrayContaining(["无序", "顺序", "减少缩进量"]));
    expect(ui.querySelector('[aria-label="增加缩进量"]')).toBeNull();
    expect(ui.querySelector('[aria-label="无序"]')!.getAttribute("aria-pressed")).toBe("true");
    ui.querySelector<HTMLElement>('[aria-label="顺序"]')!.click();
    await flush();
    expect(canvas.view.state.doc.child(1).attrs.ordered).toBe(true);
    expect(said).toContain("已变成有序列表");
    await select("i2", true);
    const original = canvas.getTree();
    // 连续模拟点击不经过真实等待，为两个独立用户动作明确划分撤销边界。
    canvas.view.dispatch(closeHistory(canvas.view.state.tr));
    await press(ui, "增加缩进量");
    const nested = canvas.getTree();
    expect(nested.blocks[1]!.children).toHaveLength(1);
    expect(nested.blocks[1]!.children![0]!.children![0]!.children![0]!.id).toBe("i2");
    canvas.view.dispatch(closeHistory(canvas.view.state.tr));
    await press(ui, "减少缩进量");
    expect(canvas.getTree()).toEqual(original);
    await restore(canvas);
    expect(canvas.getTree()).toEqual(nested);
    await restore(canvas);
    expect(canvas.getTree()).toEqual(original);
  });

  it("多列：布局菜单显示当前预设并能换", async () => {
    const { ui, canvas, select } = await setup();
    await select("c");
    const button = [...ui.querySelectorAll("button")].find((b) =>
      b.textContent?.includes("两栏均分"),
    )!;
    expect(button).toBeDefined();
    button.click();
    await flush();
    expect(document.body.querySelector(".npe-c-menu")).not.toBeNull();
    expect(document.body.querySelector(".npe-menu")).toBeNull();
    clickText(document.body, "三栏均分");
    await flush();
    expect(canvas.view.state.doc.child(2).childCount).toBe(3);
  });

  it("代码：语言菜单显示当前语言", async () => {
    const { ui, canvas, select } = await setup();
    await select("code", true);
    expect(labels(ui)).toContain("语言：C#");
    const button = ui.querySelector<HTMLElement>('[aria-label="语言：C#"]')!;
    expect(button.textContent).toContain("C#");
    button.click();
    await flush();
    expect(
      document.body.querySelector('[role="menuitemradio"][aria-checked="true"]')!.textContent,
    ).toBe("C#");
    clickText(document.body.querySelector(".npe-c-menu")!, "TypeScript");
    await flush();
    expect(canvas.view.state.doc.child(3).attrs.language).toBe("typescript");
  });

  it("图集：添加与列数；表格：表格菜单", async () => {
    const media = fakeMediaService({ picks: [[mediaInfo(2), mediaInfo(3)]] });
    const { ui, canvas, select } = await setup(media);
    await select("g");
    expect(labels(ui)).toContain("添加");
    expect(ui.querySelector<HTMLElement>('[aria-label="列数：2 列"]')!.textContent).toContain(
      "2 列",
    );
    clickText(ui, "添加");
    await flush();
    const gallery = canvas.view.state.doc.child(5);
    const mediaIds: number[] = [];
    gallery.forEach((child) => {
      if (child.type.name === "core_image") mediaIds.push(child.attrs.media as number);
    });
    expect(mediaIds).toEqual([1, 2, 3]);

    await select("t");
    expect(labels(ui)).toContain(__("Table.EditTable"));
    ui.querySelector<HTMLElement>(`button[aria-label="${__("Table.EditTable")}"]`)!.click();
    await flush();
    const menu = document.body.querySelector(".npe-c-menu")!;
    expect(menu.querySelectorAll(".npe-c-menu__group")).toHaveLength(4);
    expect(Array.from(menu.querySelectorAll<HTMLButtonElement>("button"))
      .find(button => button.textContent?.trim() === __("Segments.InsertRowBelow"))?.disabled).toBe(true);
    expect(menu.querySelector('[role="menuitemcheckbox"]')!.getAttribute("aria-checked")).toBe(
      "false",
    );
    clickText(menu, "第一行是表头");
    await flush();
    expect(canvas.view.state.doc.child(6).attrs.hasHeader).toBe(true);
    canvas.view.dispatch(canvas.view.state.tr.setSelection(
      TextSelection.create(canvas.view.state.doc, posOf(canvas, "t") + 3),
    ));
    await flush();
    ui.querySelector<HTMLElement>(`button[aria-label="${__("Table.EditTable")}"]`)!.click();
    await flush();
    clickText(document.body.querySelector(".npe-c-menu")!, "在下方插入行");
    await flush();
    expect(canvas.view.state.doc.child(6).childCount).toBe(2);
    expect(canvas.view.state.doc.child(6).attrs.headerRowCount).toBe(2);
  });

  it("表格列对齐：无格选中时禁用，在格内可以选取方向并再次清除", async () => {
    const { ui, canvas, select } = await setup();
    await select("t");
    const alignmentButton = () =>
      ui.querySelector<HTMLButtonElement>('[aria-label="更改列对齐方式"]')!;
    expect(alignmentButton().disabled).toBe(true);
    const pos = posOf(canvas, "t");
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(TextSelection.create(canvas.view.state.doc, pos + 3)),
    );
    await flush();
    expect(alignmentButton().disabled).toBe(false);
    alignmentButton().click();
    await flush();
    clickText(document.body.querySelector('[role="menu"]')!, "列右对齐");
    await flush();
    expect(canvas.view.state.doc.child(6).child(0).child(0).attrs.align).toBe("right");
    alignmentButton().click();
    await flush();
    const option = [...document.body.querySelectorAll('[role="menuitemradio"]')].find(
      (item) => item.textContent?.trim() === "列右对齐",
    )!;
    expect(option.getAttribute("aria-checked")).toBe("true");
    clickText(document.body.querySelector('[role="menu"]')!, "列右对齐");
    await flush();
    expect(canvas.view.state.doc.child(6).child(0).child(0).attrs.align).toBeNull();
  });

  it("表格矩形选区：菜单合并后保留文字，只能拆分合并格且不修改另一张表", async () => {
    const { ui, canvas, store, select } = await setup();
    canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "t",
          type: "core/table",
          attrs: { rows: [{ cells: ["甲", "乙"] }, { cells: ["丙", "丁"] }] },
        },
        { id: "other", type: "core/table", attrs: { rows: [{ cells: ["旁表"] }] } },
      ],
    });
    store.notify();
    await select("t");
    const openMenu = async () => {
      ui.querySelector<HTMLElement>(`button[aria-label="${__("Table.EditTable")}"]`)!.click();
      await flush();
      return document.body.querySelector('[role="menu"]')!;
    };
    const action = (menu: Element, name: string) =>
      [...menu.querySelectorAll<HTMLButtonElement>("button")].find(
        (button) => button.textContent?.trim() === name,
      )!;
    let menu = await openMenu();
    expect(action(menu, "合并单元格").disabled).toBe(true);
    expect(action(menu, "拆分单元格").disabled).toBe(true);
    menu.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    await flush();
    const cells: number[] = [];
    canvas.view.state.doc.child(0).descendants((node, pos) => {
      if (node.type.spec.tableRole === "cell") cells.push(pos + 1);
    });
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(TextSelection.create(canvas.view.state.doc, cells[0]! + 2)),
    );
    const boundary = vi.spyOn(canvas.view, "endOfTextblock").mockReturnValue(true);
    canvas.view.dom.dispatchEvent(
      new KeyboardEvent("keydown", { key: "ArrowRight", shiftKey: true, bubbles: true }),
    );
    canvas.view.dom.dispatchEvent(
      new KeyboardEvent("keydown", { key: "ArrowDown", shiftKey: true, bubbles: true }),
    );
    boundary.mockRestore();
    expect(canvas.view.state.selection).toBeInstanceOf(CellSelection);
    await flush();
    expect(canvas.view.dom.querySelectorAll("td.selectedCell")).toHaveLength(4);
    menu = await openMenu();
    expect(action(menu, "合并单元格").disabled).toBe(false);
    action(menu, "合并单元格").click();
    await flush();
    const merged = canvas.view.state.doc.child(0).child(0).child(0);
    expect(merged.attrs.colspan).toBe(2);
    expect(merged.attrs.rowspan).toBe(2);
    for (const text of ["甲", "乙", "丙", "丁"]) expect(merged.textContent).toContain(text);
    menu = await openMenu();
    expect(action(menu, "合并单元格").disabled).toBe(true);
    expect(action(menu, "拆分单元格").disabled).toBe(false);
    action(menu, "拆分单元格").click();
    await flush();
    expect(canvas.view.state.doc.child(0).child(0).childCount).toBe(2);
    expect(canvas.view.state.doc.child(0).child(1).childCount).toBe(2);
    expect(canvas.view.state.doc.child(1).textContent).toBe("旁表");
    expect(canvas.view.state.doc.child(1).child(0).childCount).toBe(1);
  });

  it("写着当前值的按钮，名字里含看得见的那几个字", async () => {
    const { ui, select } = await setup();
    for (const [id, name] of [
      ["c", "布局"],
      ["g", "列数"],
      ["code", "语言"],
    ] as const) {
      await select(id);
      const button = [...ui.querySelectorAll<HTMLElement>('[role="toolbar"] button')].find((b) =>
        (b.getAttribute("aria-label") ?? "").startsWith(name),
      );
      expect(button, name).toBeDefined();
      const text = button!.textContent!.trim();
      expect(text).not.toBe("");
      // axe 的 label-content-name-mismatch：无障碍名必须含按钮上的可见文字
      expect(button!.getAttribute("aria-label")).toContain(text);
    }
  });
});

describe.each([
  ["WP", BlockTools],
  ["spike", BlockToolbar],
] as const)("%s 工具栏按区块换的那一段", (mode, Toolbar) => {
  const setup = (media = fakeMediaService()) => setupToolbar(Toolbar, media);

  it("按钮链接编辑：WP 先预览，spike 直接输入，均写属性而不嵌套链接", async () => {
    const { ui, canvas, select } = await setupToolbar(Toolbar, undefined, buttonTree());
    await select("bs", true);
    await press(ui, "链接（已设置）");
    const panel = dialog("按钮链接");
    if (mode === "WP") {
      expect(panel.querySelector('a[href="/first"]')).not.toBeNull();
      await press(panel, "编辑");
    }
    expect(document.activeElement).toBe(field(panel));
    await fill(field(panel), "/updated");
    await press(panel, "应用");
    expect(canvas.view.state.doc.child(0).child(0).attrs.url).toBe("/updated");
    expect(canvas.getTree().blocks[0]!.children![0]!.attrs!.text).toBe("<strong>去</strong>");
    if (mode === "WP") {
      expect(panel.querySelector('a[href="/updated"]')).not.toBeNull();
      await escape(panel);
    }
    expect(canvas.view.hasFocus()).toBe(true);
    // 原生应用关闭的新窗口选项会清命名窗口；未加载模块的绑定仍保留回退。
    for (const bound of [false, true]) {
      const pos = 1;
      const node = canvas.view.state.doc.child(0).child(0);
      canvas.view.dispatch(
        canvas.view.state.tr.setNodeMarkup(pos, undefined, {
          ...node.attrs,
          target: "named-frame",
          rel: "opener external",
          [BINDINGS_ATTR]: bound ? { target: { source: "test/target" } } : null,
        }),
      );
      await select("bs", true);
      const before = canvas.getTree().blocks[0]!.children![0]!;
      await press(ui, "链接（已设置）");
      const edit = dialog("按钮链接");
      if (mode === "WP") await press(edit, "编辑");
      expect(edit.querySelector<HTMLInputElement>('input[type="checkbox"]')!.disabled).toBe(bound);
      await fill(field(edit), bound ? "/bound-url" : "/named-url");
      await press(edit, "应用");
      const after = canvas.getTree().blocks[0]!.children![0]!;
      expect(after.attrs).toMatchObject({ rel: "opener external" });
      expect(after.attrs!.target).toBe(bound ? "named-frame" : undefined);
      expect(after.bindings).toEqual(before.bindings);
      expect(after.attrs!.url).toBe(bound ? "/bound-url" : "/named-url");
      if (mode === "WP") await escape(edit);
    }
    // nofollow 仅属于按钮；保留其它 rel 令牌，但关闭的新窗口选项清除 target。
    for (const target of [null, "_self", "named-frame"]) {
      for (const bound of [false, true]) {
        const node = canvas.view.state.doc.child(0).child(0);
        canvas.view.dispatch(
          canvas.view.state.tr.setNodeMarkup(1, undefined, {
            ...node.attrs,
            target,
            rel: "external nofollow ugc",
            [BINDINGS_ATTR]: bound ? { rel: { source: "test/rel" } } : null,
          }),
        );
        await select("bs", true);
        await press(ui, "链接（已设置）");
        const edit = dialog("按钮链接");
        if (mode === "WP") await press(edit, "编辑");
        const toggle = [...edit.querySelectorAll("label")]
          .find((label) => label.textContent === __("Link.MarkAsNofollow"))!
          .querySelector<HTMLInputElement>("input")!;
        expect(toggle.checked).toBe(true);
        expect(toggle.disabled).toBe(bound);
        if (!bound) {
          toggle.click();
          await flush();
        }
        await fill(field(edit), "/nofollow-url");
        await press(edit, "应用");
        const after = canvas.view.state.doc.child(0).child(0).attrs;
        expect(after.url).toBe("/nofollow-url");
        expect(after.target).toBeNull();
        expect(after.rel).toBe(bound ? "external nofollow ugc" : "external ugc");
        if (mode === "WP") await escape(edit);
        await restore(canvas);
        expect(canvas.view.state.doc.child(0).child(0).attrs.rel).toBe("external nofollow ugc");
      }
    }
    const node = canvas.view.state.doc.child(0).child(0);
    canvas.view.dispatch(
      canvas.view.state.tr.setNodeMarkup(1, undefined, {
        ...node.attrs,
        target: null,
        rel: "external ugc",
        [BINDINGS_ATTR]: null,
      }),
    );
    await select("bs", true);
    await press(ui, "链接（已设置）");
    const edit = dialog("按钮链接");
    if (mode === "WP") await press(edit, "编辑");
    for (const toggle of edit.querySelectorAll<HTMLInputElement>('input[type="checkbox"]'))
      toggle.click();
    await flush();
    await press(edit, "应用");
    expect(canvas.view.state.doc.child(0).child(0).attrs.target).toBe("_blank");
    expect(canvas.view.state.doc.child(0).child(0).attrs.rel).toBe(
      "external ugc noopener nofollow",
    );
    if (mode === "WP") await escape(edit);
    await press(ui, "链接（已设置）");
    const reopen = dialog("按钮链接");
    if (mode === "WP") await press(reopen, "编辑");
    reopen.querySelector<HTMLInputElement>('input[type="checkbox"]')!.click();
    await flush();
    await press(reopen, "应用");
    expect(canvas.view.state.doc.child(0).child(0).attrs.target).toBeNull();
    expect(canvas.view.state.doc.child(0).child(0).attrs.rel).toBe("external ugc nofollow");
    const current = canvas.view.state.doc.child(0).child(0);
    canvas.view.dispatch(
      canvas.view.state.tr.setNodeMarkup(1, undefined, { ...current.attrs, tagName: "button" }),
    );
    await flush();
    expect(namedButton(ui, __("Segments.LinkSet"))).toBeUndefined();
    expect(namedButton(ui, __("Common.Link"))).toBeUndefined();
    expect(namedButton(ui, __("Linktoolbar.RemoveLink"))).toBeUndefined();
    expect(namedButton(ui, __("Segments.AddAButton"))).toBeDefined();
    expect(canvas.getTree().blocks[0]!.children![0]!.attrs).not.toHaveProperty("url");
    await restore(canvas);
    expect(namedButton(ui, __("Segments.LinkSet"))).toBeDefined();
  });

  it("图片的版式宽度沿用 align，专属按钮使用统一零件", async () => {
    const { ui, canvas, select } = await setup();
    await select("img");
    expect(ui.querySelector('[aria-label="对齐文本"]')).toBeNull();
    const label = mode === "WP" ? "更改对齐方式" : "宽度：正文宽";
    ui.querySelector<HTMLElement>(`[aria-label="${label}"]`)!.click();
    await flush();
    clickText(document.body.querySelector('[role="menu"]')!, mode === "WP" ? "宽幅" : "宽");
    await flush();
    expect(canvas.view.state.doc.child(0).attrs.align).toBe("wide");
    expect(ui.querySelector('[aria-label="链接"]')!.classList.contains("npe-wbt__btn")).toBe(true);
    if (mode === "WP") {
      expect(ui.querySelector(".np-btn, .np-icon-btn, .npe-menu-host")).toBeNull();
      const items = [...ui.querySelectorAll<HTMLElement>("[data-npe-tb-item]")];
      expect(items.filter((item) => item.tabIndex === 0)).toHaveLength(1);
    }
  });
});

it("导航工具栏编辑属性链接并转换子菜单，标签富文本、邻项与绑定保持", async () => {
  const { canvas, ui, select } = await setupToolbar(BlockTools, fakeMediaService(), {
    v: 1,
    blocks: [
      {
        id: "menu",
        type: "core/navigation",
        children: [
          {
            id: "navitem",
            type: "core/navigation-link",
            attrs: { label: "<strong>栏目</strong>", url: "/first", rel: "external", kind: "post-type", entityType: "page", targetId: 42 },
          },
          { id: "next", type: "core/navigation-link", attrs: { label: "邻项", url: "/next" } },
        ],
      },
    ],
  });
  const item = () => canvas.getTree().blocks[0]!.children![0]!;
  await select("navitem");
  await press(ui, __("Common.Link"));
  const popup = () => document.body.querySelector<HTMLElement>(".npe-wlink")!;
  if (!popup().querySelector("input")) await press(popup(), __("Common.Edit"));
  await fill(field(popup()), "https://example.org/nav");
  popup().querySelector<HTMLInputElement>('[type="checkbox"]')!.click();
  await flush();
  popup().querySelector<HTMLButtonElement>(".npe-wlink__submit")!.click();
  await flush();
  expect(item().attrs).toMatchObject({
    url: "https://example.org/nav",
    opensInNewTab: true,
    label: "<strong>栏目</strong>",
    rel: "external",
    kind: "custom",
  });
  expect(item().attrs?.targetId).toBeUndefined();
  expect(item().attrs?.entityType).toBeUndefined();
  await press(ui, __("Navigation.AddSubmenu"));
  expect(item().type).toBe("core/navigation-submenu");
  expect(item().id).toBe("navitem");
  expect(item().children).toHaveLength(1);
  expect(canvas.getTree().blocks[0]!.children![1]!.id).toBe("next");
  expect(canvas.view.state.selection).toBeInstanceOf(NodeSelection);
  expect(canvas.view.state.selection.$from.nodeAfter!.attrs.id).toBe("navitem");
  await restore(canvas);
  expect(item().type).toBe("core/navigation-link");
  canvas.destroy();
});

it("导航层级按各菜单限制转换和插入，保留旧深树与拖入链接转换", async () => {
  const branch = (prefix: string, depth: number, last: number): Block[] => {
    const link = { id: `${prefix}-link-${depth}`, type: "core/navigation-link", attrs: { label: `链接 ${depth}` } };
    return depth === last ? [link] : [link, {
      id: `${prefix}-submenu-${depth + 1}`,
      type: "core/navigation-submenu",
      attrs: { label: `子菜单 ${depth + 1}` },
      children: branch(prefix, depth + 1, last),
    }];
  };
  const { canvas, ui, select } = await setupToolbar(BlockTools, undefined, { v: 1, blocks: [
    { id: "custom", type: "core/navigation", attrs: { maxNestingLevel: 2 }, children: branch("custom", 0, 3) },
    { id: "default", type: "core/navigation", children: branch("default", 0, 5) },
    { id: "zero", type: "core/navigation", attrs: { maxNestingLevel: 0 }, children: branch("zero", 0, 0) },
  ] });
  const standalone = createCanvas(document.createElement("div"), {
    definitions: CORE_BLOCKS, topLevelBlocks: NAVIGATION_ROOT_BLOCKS,
    tree: { v: 1, blocks: branch("standalone", 0, 5) },
  });
  const { view, codec } = canvas;
  const addSubmenu = __("Navigation.AddSubmenu");
  try {
    await select("custom-link-1");
    expect(namedButton(ui, addSubmenu).disabled).toBe(false);
    await press(ui, addSubmenu);
    expect(findById(view.state.doc, "custom-link-1")!.node.type.name).toBe(nodeName("core/navigation-submenu"));
    await restore(canvas);
    await select("default-link-4");
    expect(namedButton(ui, addSubmenu).disabled).toBe(false);
    for (const id of ["custom-link-2", "default-link-5", "zero-link-0"]) {
      await select(id);
      expect(labels(ui)).toContain(__("Common.Link"));
      expect(namedButton(ui, addSubmenu)).toBeUndefined();
      expect(addNavigationSubmenu(view.state, view.dispatch)).toBe(false);
    }

    const submenu = codec.schema.nodes[nodeName("core/navigation-submenu")]!;
    const link = codec.schema.nodes[nodeName("core/navigation-link")]!;
    const insertionAt = (id: string) => {
      const { pos, node } = findById(view.state.doc, id)!;
      return pos + node.nodeSize - 1;
    };
    expect(canInsertAt(view.state, insertionAt("custom-submenu-2"), submenu)).toBe(true);
    expect(canInsertAt(view.state, insertionAt("custom-submenu-3"), link)).toBe(true);
    expect(canInsertAt(view.state, insertionAt("custom-submenu-3"), submenu)).toBe(false);

    const rows = buildTree(codec, view.state.doc, new Set(["custom-submenu-1", "custom-submenu-2"]), "custom");
    const sourceIndex = rows.findIndex((row) => row.id === "custom-link-0");
    const targetIndex = rows.findIndex((row) => row.id === "custom-link-2");
    const source = dragSource(rows, sourceIndex, []);
    const target = rows[targetIndex]!;
    const drop = dropTarget(view.state, rows, source, {
      x: (target.depth + 3) * INDENT,
      y: (targetIndex - 1) * ROW_HEIGHT + ROW_HEIGHT - 4,
    }, null)!;
    expect(drop.parentPos).toBe(target.pos);
    view.dispatch(moveTransaction(view.state, source, drop)!);
    const converted = findById(view.state.doc, "custom-link-2")!.node;
    expect(converted.type).toBe(submenu);
    expect(converted.lastChild!.attrs.id).toBe("custom-link-0");

    for (const depth of [4, 5]) {
      const { state } = standalone.view;
      const pos = posOf(standalone, `standalone-link-${depth}`);
      standalone.view.dispatch(state.tr.setSelection(NodeSelection.create(state.doc, pos)));
      expect(addNavigationSubmenu(standalone.view.state)).toBe(depth === 4);
    }
  } finally {
    standalone.destroy();
    render(null, ui);
    canvas.destroy();
  }
});


it("页面列表完整加载旧页与百页层级，父级组合框重置、导航确认转换、撤销及缺父隔离", async () => {
  const { fetchPageList, convertPageList, setPageListParent, pageBranches, pageListData } = await import("../page-list");
  const pages = Array.from({ length: 106 }, (_, index) => ({ id: index + 1, parentId: index === 1 || index === 3 ? 1 : index === 2 ? 2 : null, title: index === 0 ? "旧页面 <&>" : `页面 ${index + 1}`, url: `/page-${index + 1}/` }));
  const request = vi.spyOn(globalThis, "fetch").mockImplementation(async (url) => {
    const page = Number(new URL(String(url), "https://example.test").searchParams.get("page"));
    return new Response(JSON.stringify({ items: pages.slice((page - 1) * 100, page * 100), page, pageSize: 100, total: 106, totalPages: 2 }), { status: 200 });
  });
  const tree: BlockTree = { v: 1, blocks: [
    { id: "standalone", type: "core/page-list", attrs: { parentPageID: 1 } },
    { id: "navigation", type: "core/navigation", children: [
      { id: "before", type: "core/navigation-link", attrs: { label: "之前", url: "/before" } },
      { id: "pages", type: "core/page-list", attrs: { author: { keep: true }, anchor: "page-index" } },
      { id: "after", type: "core/navigation-link", attrs: { label: "之后", url: "/after" } },
    ] },
  ] };
  const { canvas, ui, store, select } = await setupToolbar(BlockTools, undefined, tree);
  const sidebar = document.createElement("div"); document.body.append(sidebar); mounts.push(sidebar);
  render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, sidebar);
  try {
    await flush(); await flush(); await select("standalone");
    expect(request).toHaveBeenCalledTimes(2);
    expect(canvas.view.dom.querySelector(".npe-page-list")?.textContent).toContain("页面 3");
    expect(canvas.getTree().blocks[0]!.children).toBeUndefined();
    expect(namedButton(ui, __("Common.Edit"))).toBeUndefined();
    const combo = () => sidebar.querySelector<HTMLInputElement>('input[role="combobox"]')!;
    combo().dispatchEvent(new FocusEvent("focus", { bubbles: true }));
    await fill(combo(), "页面 4");
    combo().dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })); await flush();
    expect(canvas.getTree().blocks[0]!.attrs!.parentPageID).toBe(4);
    expect(canvas.view.dom.querySelector(".npe-page-list .npe-page-list__notice")).not.toBeNull();
    await press(sidebar, __("Common.Reset"));
    expect(canvas.getTree().blocks[0]!.attrs?.parentPageID).toBeUndefined();
    await select("pages");
    const original = canvas.getTree();
    await press(ui, __("Common.Edit"));
    expect(dialog(__("PageList.EditTitle"))).not.toBeNull();
    await press(dialog(__("PageList.EditTitle")), __("Common.Cancel"));
    expect(canvas.getTree()).toEqual(original);
    await press(ui, __("Common.Edit"));
    await press(dialog(__("PageList.EditTitle")), __("Common.Edit"));
    const menu = canvas.getTree().blocks[1]!;
    expect(menu.children![0]!.id).toBe("before"); expect(menu.children!.at(-1)!.id).toBe("after");
    expect(menu.children![1]).toMatchObject({ id: "pages", type: "core/navigation-submenu", attrs: { targetId: 1, kind: "post-type", entityType: "page", label: "旧页面 &lt;&amp;&gt;", author: { keep: true }, anchor: "page-index" } });
    expect(menu.children![1]!.children![0]!.children![0]!.attrs!.targetId).toBe(3);
    let count = 0; const visit = (blocks: readonly Block[]) => { for (const block of blocks) { if (block.attrs?.entityType === "page") count++; visit(block.children ?? []); } }; visit(menu.children!); expect(count).toBe(106);
    expect(canvas.view.state.selection).toBeInstanceOf(NodeSelection);
    expect(canvas.view.state.selection.from).toBe(posOf(canvas, "navigation"));
    await restore(canvas); expect(canvas.getTree()).toEqual(original);
    await select("pages");
    await press(sidebar, __("Common.Edit"));
    expect(document.body.querySelector('.npe-page-list-modal')).toBeNull();
    await restore(canvas); await select("pages");
    const found = findById(canvas.view.state.doc, "pages")!;
    canvas.view.dispatch(canvas.view.state.tr.setNodeMarkup(found.pos, undefined, { ...found.node.attrs, parentPageID: -1, npExtraAttrs: { wpPendingNavigationTarget: { sourceId: 777 }, plugin: "keep" } })); await flush();
    expect(canvas.getTree().blocks[1]!.children![1]!.attrs!.parentPageID).toBe(-1);
    expect(namedButton(ui, __("Common.Edit"))?.disabled).toBe(true);
    expect(convertPageList(canvas.codec, "pages", pages)(canvas.view.state)).toBe(false);
    expect(setPageListParent("pages", 1)(canvas.view.state, canvas.view.dispatch, canvas.view)).toBe(true); await flush();
    expect(canvas.getTree().blocks[1]!.children![1]!.attrs).not.toHaveProperty("wpPendingNavigationTarget");
    canvas.view.setProps({ editable: () => false }); store.notify(); await flush();
    expect(combo().disabled).toBe(true);
    expect(convertPageList(canvas.codec, "pages", pages)(canvas.view.state, canvas.view.dispatch, canvas.view)).toBe(false);
    expect(setPageListParent("pages", 0)(canvas.view.state, canvas.view.dispatch, canvas.view)).toBe(false);
    request.mockImplementation(async () => new Response(JSON.stringify({ items: [], page: 1, pageSize: 100, total: 106, totalPages: 2 }), { status: 200 }));
    await expect(fetchPageList("/incomplete")).rejects.toThrow();
    request.mockImplementation(async () => new Response("denied", { status: 403 }));
    await expect(fetchPageList("/forbidden")).rejects.toThrow();
    const failedHost = document.createElement("div");
    const failedCanvas = createCanvas(failedHost, { definitions: CORE_BLOCKS, tree: { v: 1, blocks: [{ id: "failed", type: "core/page-list" }] } });
    await flush(); await flush();
    expect(failedHost.querySelector('.npe-page-list [role="alert"]')).not.toBeNull();
    request.mockImplementation(async () => new Response(JSON.stringify({ items: [], page: 1, pageSize: 100, total: 0, totalPages: 0 }), { status: 200 }));
    const stop = pageListData(failedCanvas.view).subscribe(() => {});
    await flush(); await flush();
    expect(failedHost.querySelector('.npe-page-list [role="status"]')).not.toBeNull();
    expect(pageListData(failedCanvas.view).snapshot.status).toBe("ready");
    expect(failedCanvas.getTree().blocks[0]!.children).toBeUndefined();
    stop(); failedCanvas.destroy();
    const deep = Array.from({ length: 10000 }, (_, index) => ({ id: index + 1, parentId: index || null, title: `Deep ${index}`, url: `/deep-${index}` }));
    request.mockImplementation(async (url) => {
      const page = Number(new URL(String(url), "https://example.test").searchParams.get("page"));
      return new Response(JSON.stringify({ items: deep.slice((page - 1) * 100, page * 100), page, pageSize: 100, total: deep.length, totalPages: 100 }), { status: 200 });
    });
    const complete = await fetchPageList("/deep");
    let branches = pageBranches(complete, 0), depth = 0;
    while (branches[0]) { depth++; branches = branches[0].children; }
    expect(depth).toBe(10000);
    expect(pageBranches([{ id: 1, parentId: 2, title: "one", url: "/one" }, { id: 2, parentId: 1, title: "two", url: "/two" }], 1)[0]!.children).toEqual([]);
  } finally { request.mockRestore(); render(null, sidebar); canvas.destroy(); }
});

it("按钮链接按来源与原始属性分步撤销，保留回退且拒绝过期目标", async () => {
  const form = document.createElement("form");
  form.innerHTML = '<input name="field.label" data-np-binding-text="true" value="Shared label"><input name="field.url" data-np-binding-text="true" value="/source-url"><input name="field.target" data-np-binding-text="true" value="_blank"><input name="field.rel" data-np-binding-text="true" value="nofollow">';
  document.body.append(form); mounts.push(form);
  const field = (key: string) => form.elements.namedItem("field." + key) as HTMLInputElement;
  let allowed = true, invalid = false;
  const editor = {
    getValues: (context: BindingEditorContext) => context.getField(String(context.binding.args?.key)),
    canUserEditValue: () => allowed,
    setValues: (context: BindingEditorContext, value: string) => invalid ? { missing: value } : { [String(context.binding.args?.key)]: value },
    resetValues: (context: BindingEditorContext) => invalid ? { missing: undefined } : { [String(context.binding.args?.key)]: undefined },
  };
  const button = (id: string, attribute: string, readonly = false): Block => ({ id, type: "core/button", attrs: { text: "Fallback " + id, url: "/fallback-" + id, rel: "external", target: "named-frame" }, bindings: { [attribute]: { source: readonly ? "qa/readonly" : "qa/text", args: { key: attribute === "text" ? "label" : "url" } } } });
  const { canvas, ui, select, store } = await setupToolbar(BlockTools, undefined, { v: 1, blocks: [{ id: "buttons", type: "core/buttons", children: [button("label-one", "text"), button("label-two", "text"), button("label-ro", "text", true), button("url-one", "url"), button("url-two", "url"), button("url-ro", "url", true)] }] }, CORE_BLOCKS, {
    bindingForm: form,
    plugins: { modules: createModuleRegistry(), host: { apiBase: "/api/v1", csrf: { header: "X", token: "t" }, locale: "zh-CN", user: { id: 1, name: "QA", capabilities: [] }, contentId: 1, contentType: "post" }, bindingModules: { load: name => Promise.resolve(name === "qa/readonly" ? { getValues: editor.getValues } : name === "qa/option-denied" ? { ...editor, canUserEditValue: () => false } : editor) }, preview: { render: async block => ({ html: `<div><a class="npe-button" href="${field("url").value}">${block.bindings?.text ? field("label").value : block.attrs?.text}</a></div>`, cacheTags: [] }) } },
  });
  try {
    const raw = canvas.getTree();
    const attrs = (id: string) => findById(canvas.view.state.doc, id)!.node.attrs;
    const projected = () => [...canvas.view.dom.querySelectorAll<HTMLElement>('[data-np-bound-source]')];
    await vi.waitFor(() => expect(projected()).toHaveLength(3));
    expect(projected().map(n => n.textContent)).toEqual(["Shared label", "Shared label", "Shared label"]);
    const text = projected()[0]!;
    text.textContent = "Edited label"; text.dispatchEvent(new InputEvent("input", { bubbles: true }));
    expect(field("label").value).toBe("Edited label");
    expect(projected().every(n => n.textContent === "Edited label")).toBe(true);
    expect(projected()[2]!.getAttribute("aria-readonly")).toBe("true");
    expect(canvas.getTree()).toEqual(raw);
    canvas.view.dispatch(closeHistory(canvas.view.state.tr));
    await restore(canvas);
    expect(field("label").value).toBe("Shared label");
    await select("url-one");
    await press(ui, __("Segments.LinkSet"));
    let popup = dialog(__("Segments.ButtonLink"));
    expect(popup.querySelector('a[href="/source-url"]')).not.toBeNull();
    await press(popup, __("Common.Edit"));
    await fill(popup.querySelector<HTMLInputElement>('[role="combobox"]')!, "/updated-source");
    popup.querySelector<HTMLInputElement>('input[type="checkbox"]')!.click(); await flush();
    await press(popup, __("Linktoolbar.Apply"));
    expect(field("url").value).toBe("/updated-source");
    expect(attrs("url-one")).toMatchObject({ url: "/fallback-url-one", target: "_blank", rel: "external noopener" });
    expect(attrs("url-two").url).toBe("/fallback-url-two");
    await restore(canvas);
    expect(field("url").value).toBe("/updated-source");
    expect(attrs("url-one")).toMatchObject({ target: "named-frame", rel: "external" });
    await restore(canvas);
    expect(field("url").value).toBe("/source-url");
    expect(attrs("url-one")).toMatchObject({ url: "/fallback-url-one", target: "named-frame", rel: "external" });
    await press(ui, __("Segments.LinkSet"));
    popup = dialog(__("Segments.ButtonLink")); await press(popup, __("Common.Edit"));
    await fill(popup.querySelector<HTMLInputElement>('[role="combobox"]')!, "/invalid-batch");
    invalid = true; await press(popup, __("Linktoolbar.Apply"));
    expect(field("url").value).toBe("/source-url");
    expect(document.body.contains(popup)).toBe(true);
    invalid = false;
    // 同一站点继续核对来源开关、只读回退与移除链接，不另建平行夹具。
    const linkEdit = () => buttonLinkEdit(store, blockTarget(canvas.view.state)!, command => command(canvas.view.state, canvas.view.dispatch));
    for (const optionSource of ["qa/text", "qa/readonly", "qa/option-denied"]) {
      const pos = findById(canvas.view.state.doc, "url-one")!.pos;
      const bindings = {
        url: { source: "qa/text", args: { key: "url" } },
        target: { source: optionSource, args: { key: "target" } },
        rel: { source: optionSource, args: { key: "rel" } },
      };
      canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(pos, BINDINGS_ATTR, bindings).setMeta("addToHistory", false));
      await select("url-one");
      linkEdit(); await flush(); await flush();
      const baseline = canvas.getTree(), options = linkEdit();
      expect(options.newTab).toBe(true);
      expect(options.nofollow).toBe(true);
      expect(options.newTabDisabled).toBe(false);
      expect(options.nofollowDisabled).toBe(false);
      expect(options.onApply("/source-url", false, false)).toBe(true);
      if (optionSource === "qa/readonly") {
        expect(field("target").value).toBe("_blank");
        expect(field("rel").value).toBe("nofollow");
        expect(attrs("url-one")).toMatchObject({ target: null, rel: null });
        expect(linkEdit().newTab).toBe(true);
      } else {
        expect(bindingFieldValue(form, "target")).toBeUndefined();
        expect(bindingFieldValue(form, "rel")).toBeUndefined();
        expect(attrs("url-one")).toMatchObject({ target: "named-frame", rel: "external" });
        expect(linkEdit().newTab).toBe(false);
      }
      await restore(canvas);
      expect(canvas.getTree()).toEqual(baseline);
      expect(field("target").value).toBe("_blank");
      expect(field("rel").value).toBe("nofollow");
      expect(linkEdit().onRemove()).toBe(true);
      expect(bindingFieldValue(form, "url")).toBeUndefined();
      expect(attrs("url-one").url).toBe("/fallback-url-one");
      if (optionSource !== "qa/readonly") {
        expect(bindingFieldValue(form, "target")).toBeUndefined();
        expect(bindingFieldValue(form, "rel")).toBeUndefined();
        expect(canvas.getTree()).toEqual(baseline);
      }
      await restore(canvas);
      if (optionSource === "qa/readonly") {
        expect(canvas.getTree()).toEqual(baseline);
        expect(bindingFieldValue(form, "url")).toBeUndefined();
        await restore(canvas);
      }
      expect(canvas.getTree()).toEqual(baseline);
      expect(field("url").value).toBe("/source-url");
      expect(field("target").value).toBe("_blank");
      expect(field("rel").value).toBe("nofollow");
      const captured = linkEdit();
      canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(pos, BINDINGS_ATTR, { url: bindings.url }).setMeta("addToHistory", false));
      expect(captured.onApply("/stale-options", false, false)).toBe(false);
      expect(field("url").value).toBe("/source-url");
    }
    const stale = buttonLinkEdit(store, blockTarget(canvas.view.state)!, command => command(canvas.view.state, canvas.view.dispatch));
    await select("url-two"); stale.onApply("/wrong-target", true);
    expect(field("url").value).toBe("/source-url");
    await select("url-ro");
    expect(namedButton(ui, __("Segments.LinkSet"))).toBeUndefined();
    expect(namedButton(ui, __("Linktoolbar.RemoveLink"))).toBeUndefined();
    const position = findById(canvas.view.state.doc, "url-ro")!.pos;
    canvas.view.dispatch(canvas.view.state.tr.setSelection(TextSelection.create(canvas.view.state.doc, position + 1)).insertText("Independent "));
    expect(canvas.getTree().blocks[0]!.children![5]!.attrs!.text).toBe("Independent Fallback url-ro");
    expect(field("url").value).toBe("/source-url");
    allowed = false; await select("url-one"); store.notify(); await flush();
    expect(namedButton(ui, __("Segments.LinkSet"))).toBeUndefined();
    expect(new FormData(form).get("field.url")).toBe("/source-url");
    canvas.setTree(canvas.getTree()); await flush();
    expect(field("label").value).toBe("Shared label");
    expect(attrs("url-one").url).toBe("/fallback-url-one");
  } finally {
    render(null, ui);
    canvas.destroy();
  }
});

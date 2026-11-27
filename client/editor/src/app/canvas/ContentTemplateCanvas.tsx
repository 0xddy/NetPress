import { __, type BlockTree } from "@netpress/editor-sdk";
import { createPortal } from "preact";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import type { NodeViewConstructor } from "prosemirror-view";
import { createCanvas } from "../../canvas/create";
import { PostLeafView } from "../../canvas/views/post-leaf";
import { nodeName } from "../../schema/schema";
import { wrapperAttrs } from "../../schema/supports";
import { canvasTypographyStyle } from "../../schema/typography";
import { findById } from "../../serialize/ids";
import { FeaturedMediaTools } from "../../toolbar/PostFeaturedImageControls";
import { createStore } from "../../ui/store";
import type { ContentTemplate } from "../data";
import { useApp, usePost } from "../services";
import { PostTitle } from "./PostTitle";
import "./content-template.css";

/** 只从当前文章的模板层查找插槽。查询和部件自行管理它们的上下文。 */
function slots(tree: BlockTree) {
  const found = new Map<string, BlockTree["blocks"][number]>();
  const visit = (blocks: BlockTree["blocks"]) => {
    for (const block of blocks) {
      if (["core/post-content", "core/post-title", "core/post-featured-image"].includes(block.type) && !found.has(block.type))
        found.set(block.type, block);
      if (block.children && !["core/query", "core/terms-query", "core/comments", "core/template-part", "core/block"].includes(block.type))
        visit(block.children);
    }
  };
  visit(tree.blocks);
  return found;
}

export function ContentTemplateCanvas({ template, canvasHost, titleHost }: {
  readonly template: ContentTemplate;
  readonly canvasHost: HTMLElement;
  readonly titleHost: HTMLElement;
}) {
  const app = useApp();
  usePost(app.post);
  const mount = useRef<HTMLDivElement>(null);
  const [fields, setFields] = useState<{ title: HTMLElement | null; level: number; feature: HTMLElement | null } | null>(null);
  const primary = app.store.canvas;
  const id = app.post.current().id;

  useLayoutEffect(() => {
    const holder = mount.current;
    const frame = canvasHost.parentElement;
    if (!holder || !frame) return;
    const contextSlots = slots(template.body);
    const definitions = [...primary.codec.definitions.values()];
    const project = (name: string, className: string, original: NodeViewConstructor): NodeViewConstructor => (node, ...args) => {
      if (node.attrs.id !== contextSlots.get(name)?.id) return original(node, ...args);
      const definition = primary.codec.definitions.get(name)!;
      const attrs = wrapperAttrs(definition, node.attrs);
      const dom = document.createElement("div");
      dom.className = `${className} ${attrs.class ?? ""}`;
      dom.id = attrs.id ?? "";
      dom.dataset.block = name;
      dom.contentEditable = "false";
      dom.style.cssText = `${attrs.style ?? ""};${canvasTypographyStyle(definition, node.attrs) ?? ""}`;
      return { dom, stopEvent: () => true, ignoreMutation: () => true };
    };
    const titleName = nodeName("core/post-title"), contentName = nodeName("core/post-content"), featureName = nodeName("core/post-featured-image");
    const featureId = contextSlots.get("core/post-featured-image")?.id;
    let featuredView: PostLeafView | undefined;
    const view = createCanvas(holder, {
      definitions, tree: template.body, readOnly: true, isIsolatedEditor: true,
      regionNavigation: true, plugins: primary.plugins ?? undefined, media: primary.media,
      siteIdentity: primary.siteIdentity, patterns: primary.patterns, featuredMediaId: primary.featuredMediaId,
      featuredImage: primary.featuredImage, setFeaturedImage: primary.setFeaturedImage,
      projectViews: views => ({
        ...views,
        [titleName]: project("core/post-title", "np-post-title npe-template-context__title", views[titleName]!),
        [contentName]: project("core/post-content", "np-post-content entry-content npe-template-context__content", views[contentName]!),
        [featureName]: (node, ...args) => {
          const leaf = views[featureName]!(node, ...args);
          if (node.attrs.id === featureId && leaf instanceof PostLeafView) featuredView = leaf;
          return leaf;
        },
      }),
    });
    const display = createStore(view, app.context, primary.media);
    let palette = app.store.palette;
    display.setPalette(palette);
    const unsubscribe = app.store.subscribe(() => {
      if (palette === app.store.palette) return;
      palette = app.store.palette;
      display.setPalette(palette);
    });
    const target = (name: string) => {
      const block = contextSlots.get(name);
      const found = block && findById(view.view.state.doc, block.id);
      const element = found && view.view.nodeDOM(found.pos);
      return element instanceof HTMLElement ? element : null;
    };
    const content = target("core/post-content");
    titleHost.hidden = true;
    if (content) content.appendChild(canvasHost);
    else canvasHost.hidden = true;
    let feature: HTMLElement | null = null;
    if (featuredView && (primary.setFeaturedImage || primary.setFeaturedMediaId)) {
      const image = featuredView.dom;
      image.dataset.npeTemplateFeature = "";
      image.tabIndex = -1;
      image.addEventListener("mousedown", event => {
        if (event.button !== 0 || !(event.target instanceof Element) || !event.target.closest(".npe-post-featured-placeholder") ||
          event.target.closest(".npe-template-context__media-tools")) return;
        // 焦点驱动媒体按钮。只读模板的选区无需随这次点击改动。
        event.preventDefault();
        event.stopPropagation();
        image.focus({ preventScroll: true });
      }, { capture: true });
      feature = document.createElement("div");
      feature.className = "npe-template-context__media-tools";
      feature.addEventListener("mousedown", event => event.stopPropagation());
      featuredView.attachFeaturedMediaTools(feature);
    }
    setFields({ title: target("core/post-title"), level: Number(contextSlots.get("core/post-title")?.attrs?.level ?? 2), feature });
    return () => {
      unsubscribe();
      titleHost.hidden = false;
      canvasHost.hidden = false;
      frame.insertBefore(canvasHost, frame.firstChild);
      view.destroy();
    };
  }, [app.context, app.store, canvasHost, primary, template, titleHost]);

  const setFeaturedMediaId = primary.setFeaturedMediaId;
  const setFeaturedImage = primary.setFeaturedImage;
  const canEdit = () => !primary.view.isDestroyed && primary.view.editable && app.post.current().id === id &&
    app.ui.get().showContentTemplate && app.ui.get().contentTemplate === template;
  return <>
    <div ref={mount} class="npe-template-context" data-np-content-template={template.title} />
    {fields?.title && createPortal(<PostTitle templateLevel={fields.level} />, fields.title)}
    {fields?.feature && (setFeaturedImage || setFeaturedMediaId) && createPortal(
      <div role="toolbar" aria-label={__("PostSummary.FeaturedImage")}>
        <FeaturedMediaTools media={primary.media} featuredMediaId={primary.featuredMediaId}
          setFeaturedMediaId={setFeaturedMediaId ?? (next => setFeaturedImage?.({ mediaId: next, url: null, alt: null }))}
          featuredImage={primary.featuredImage} setFeaturedImage={setFeaturedImage}
          canEdit={canEdit} announce={app.announce} standalone directEmpty
          remove={() => {
            if (!canEdit()) return;
            if (setFeaturedImage) setFeaturedImage({ mediaId: null, url: null, alt: null });
            else setFeaturedMediaId?.(null);
          }}
          focus={() => fields.feature?.querySelector<HTMLButtonElement>("button")?.focus()} />
      </div>, fields.feature)}
  </>;
}

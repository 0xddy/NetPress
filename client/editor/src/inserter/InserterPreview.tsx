/**
 * 悬停预览（照 WordPress 的 InserterPreviewPanel）：鼠标停在区块网格的一项上，插入器右边 16px、顶上往下 16px
 * 出一张 280 宽的卡片——上面 248×144 的样例渲染（按 500 宽排版、body 留 24 内边距再缩放，内容矮时上下居中），
 * 没有样例就是灰底「无可用预览。」；下面是区块卡片：图标 + 名称 + 说明。样例有服务端渲染就用服务端的
 * （与前台一致），没有宿主或渲染失败时用画布节点本地序列化。
 */
import { createPortal } from "preact";
import { useEffect, useMemo, useState } from "preact/hooks";
import { sprintf, __, currentLocale, WpIcon } from "@netpress/editor-sdk";
import type { PatternService } from "../patterns/service";
import type { Codec } from "../serialize/json";
import { blockIcon, type CatalogItem } from "./catalog";
import { blockExample } from "./examples";
import { localHtml, PreviewFrame } from "./PreviewFrame";

/** 卡片宽 280、内边距 16：预览区 248 宽。 */
const PREVIEW_WIDTH = 248;
const PREVIEW_HEIGHT = 144;
const PREVIEW_VIEWPORT = 500;
const PREVIEW_PADDING = 24;

/** 弹出层落点（外壳的 .npe-app__popovers，没有就 body）。 */
export function popoverSlot(): HTMLElement {
  return document.querySelector<HTMLElement>(".npe-app__popovers") ?? document.body;
}

export interface InserterPreviewProps {
  readonly item: CatalogItem;
  readonly codec: Codec;
  readonly service: PatternService;
  /** 卡片左上角（视口坐标）。 */
  readonly top: number;
  readonly left: number;
}

/** 样例的 HTML：服务端渲染优先，退回本地序列化；没有样例给 null。 */
function useExampleHtml(item: CatalogItem, codec: Codec, service: PatternService): string | null {
  const locale = currentLocale();
  const tree = useMemo(
    () => blockExample(item.definition, item.variation),
    [item.definition, item.variation, locale],
  );
  const local = useMemo(() => (tree ? localHtml(codec, tree) : null), [codec, tree]);
  const [remote, setRemote] = useState<{ tree: unknown; html: string } | null>(null);
  useEffect(() => {
    if (!tree || !service.available) return;
    let alive = true;
    service.preview(tree).then(
      (html) => {
        if (alive && html.trim() !== "") setRemote({ tree, html });
      },
      () => {
        // 渲染不了就一直用本地的
      },
    );
    return () => {
      alive = false;
    };
  }, [service, tree]);
  if (!tree) return null;
  return remote && remote.tree === tree ? remote.html : local;
}

/** 悬停预览卡。 */
export function InserterPreview({ item, codec, service, top, left }: InserterPreviewProps) {
  const html = useExampleHtml(item, codec, service);
  return createPortal(
    <div
      class="npe-ins-preview"
      style={{ top: `${top}px`, left: `${left}px` }}
      role="tooltip"
      aria-label={sprintf(__("InserterPreview.PreviewOf"), item.title)}
    >
      <div class="npe-ins-preview__content">
        <div class="npe-ins-preview__area">
          {html ? (
            <PreviewFrame
              html={html}
              viewport={PREVIEW_VIEWPORT}
              width={PREVIEW_WIDTH}
              minHeight={PREVIEW_HEIGHT}
              padding={PREVIEW_PADDING}
              class="npe-ins-preview__frame"
            />
          ) : (
            <div class="npe-ins-preview__missing">{__("InserterPreview.NoPreviewAvailable")}</div>
          )}
        </div>
        <div class="npe-ins-card">
          <div class="npe-ins-card__head">
            <span class="npe-ins-card__icon" aria-hidden="true">
              <WpIcon name={blockIcon(item.icon)} />
            </span>
            <h2 class="npe-ins-card__title">{item.title}</h2>
            {item.plugin && <span class="npe-ins-card__badge">{__("PluginsPanel.Plugins")}</span>}
          </div>
          {item.description && <span class="npe-ins-card__description">{item.description}</span>}
        </div>
      </div>
    </div>,
    popoverSlot(),
  );
}

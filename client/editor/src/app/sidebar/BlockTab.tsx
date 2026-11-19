/**
 * 设置栏的「区块」标签（照 WordPress 的 block-editor-block-inspector）：上面一张区块卡（图标 + 名称 + 说明 +
 * 「第几个区块 / 来自哪个插件」），下面是这个区块的属性与 supports 面板，最后是「插件」面板（区块钩子）。
 * 卡片、面板与空态都由检查器的 BlockPanel 出（variant="sidebar"），这里只套壳与追加「插件」面板。
 */
import { BlockPanel } from "../../inspector/BlockPanel";
import { useApp } from "../services";
import { useUi } from "../ui";
import { PluginsPanel } from "./block/PluginsPanel";
import "./block/block.css";

/** 区块标签。 */
export function BlockTab() {
  const app = useApp();
  const ui = useUi(app.ui);
  return (
    <div class="npe-block-tab">
      <BlockPanel
        store={app.store}
        announce={app.announce}
        variant="sidebar"
        region={!!app.data.region && !app.overlayRoot}
        site={app.data.site}
        section={ui.zoomedOut ? "zoom" : undefined}
        styleViewport={ui.responsiveStyles && ui.device !== "desktop" ? `@${ui.device}` : undefined}
        footer={(target) => (
          <PluginsPanel store={app.store} target={target} announce={app.announce} />
        )}
      />
    </div>
  );
}

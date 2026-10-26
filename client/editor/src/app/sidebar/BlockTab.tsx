/**
 * 设置栏的「区块」标签：当前区块的卡片与设置（先沿用检查器的区块面板，样式随后照 WP 的 block-inspector 改）。
 */
import { BlockPanel } from "../../inspector/BlockPanel";
import { useApp } from "../services";

/** 区块标签。 */
export function BlockTab() {
  const app = useApp();
  return (
    <div class="npe-block-tab">
      <BlockPanel store={app.store} announce={app.announce} />
    </div>
  );
}

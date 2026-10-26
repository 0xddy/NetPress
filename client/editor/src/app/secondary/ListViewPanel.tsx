/**
 * 次栏里的文档概览（照 WordPress 的 editor-list-view-sidebar）：页签「列表显示 / 大纲」+ ×。
 * 外壳阶段先把原来的列表视图放进来。
 */
import { ListView } from "../../list-view/ListView";
import { Button } from "../components/Button";
import { useApp } from "../services";

/** 文档概览面板。 */
export function ListViewPanel({ onClose }: { readonly onClose: () => void }) {
  const app = useApp();
  return (
    <div class="npe-secondary__fill npe-list-view-panel">
      <div class="npe-secondary__head">
        <span class="npe-secondary__title">列表显示</span>
        <Button size="compact" icon="close-small" label="关闭" onClick={onClose} />
      </div>
      <div class="npe-secondary__body">
        <ListView store={app.store} onClose={onClose} announce={app.announce} />
      </div>
    </div>
  );
}

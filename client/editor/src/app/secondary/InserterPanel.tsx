/**
 * 次栏里的区块插入器（照 WordPress 的 editor-inserter-sidebar）：页签「区块 / 区块样板 / 媒体」+ ×，
 * 下面搜索框与按分类排的区块网格（每格 106×94）。外壳阶段先把原来的插入器面板放进来。
 */
import { useState } from "preact/hooks";
import { Inserter } from "../../inserter/Inserter";
import { Button } from "../components/Button";
import { useApp } from "../services";
import { useUi } from "../ui";

/** 插入器面板。 */
export function InserterPanel({ onClose }: { readonly onClose: () => void }) {
  const app = useApp();
  const ui = useUi(app.ui);
  const [host, setHost] = useState<HTMLDivElement | null>(null);
  return (
    <div class="npe-secondary__fill npe-inserter-panel">
      <div class="npe-secondary__head">
        <span class="npe-secondary__title">区块</span>
        <Button size="compact" icon="close-small" label="关闭区块插入器" onClick={onClose} />
      </div>
      <div class="npe-secondary__body" ref={setHost}>
        {host && (
          <Inserter
            store={app.store}
            at={ui.insertAt ?? undefined}
            anchor={{ top: 0, left: 0 }}
            container={host}
            onClose={onClose}
            announce={app.announce}
          />
        )}
      </div>
    </div>
  );
}

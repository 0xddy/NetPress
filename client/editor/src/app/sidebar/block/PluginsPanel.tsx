/**
 * 「插件」面板（42 第 4 周，照 WordPress 的区块钩子面板）：锚点区块的检查器里列出插件声明要自动加在它旁边的区块，
 * 按插件分组，每个一个开关——开 = 插进内容，关 = 从内容里移除并记进忽略表。
 * 列表由 canvas/hooked 给（契约在那里，这里只画界面）；一个都没有就不出这个面板。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import type { BlockTarget } from "../../../canvas/blocks";
import { hookedBlocksOf, setHookedBlock, type HookedBlockEntry } from "../../../canvas/hooked";
import type { EditorStore } from "../../../ui/store";
import { PanelBody } from "../../components/PanelBody";
import { ToggleControl } from "../controls/controls";

export interface PluginsPanelProps {
  readonly store: EditorStore;
  readonly target: BlockTarget;
  readonly announce: (text: string) => void;
}

/** 按插件分组（保持给过来的先后）。 */
export function groupByPlugin(
  entries: readonly HookedBlockEntry[],
): readonly { readonly pluginId: string; readonly entries: readonly HookedBlockEntry[] }[] {
  const groups: { pluginId: string; entries: HookedBlockEntry[] }[] = [];
  for (const entry of entries) {
    const found = groups.find((group) => group.pluginId === entry.pluginId);
    if (found) found.entries.push(entry);
    else groups.push({ pluginId: entry.pluginId, entries: [entry] });
  }
  return groups;
}

/** 插件面板。 */
export function PluginsPanel({ store, target, announce }: PluginsPanelProps) {
  // 开关之后要重读一次（插入 / 移除改了文档）
  const [tick, setTick] = useState(0);
  const entries = hookedBlocksOf(store, target);
  if (entries.length === 0) return null;
  const toggle = (entry: HookedBlockEntry, present: boolean) => {
    if (!setHookedBlock(store, target, entry.name, present)) return;
    announce(
      present
        ? sprintf(__("PluginsPanel.Added"), entry.title)
        : sprintf(__("PluginsPanel.Removed"), entry.title),
    );
    setTick(tick + 1);
  };
  return (
    <PanelBody title={__("PluginsPanel.Plugins")} class="npe-plugins-panel">
      <p class="npe-sb-help npe-plugins-panel__help">
        {__("PluginsPanel.ManageTheInclusionOfBlocksAutomaticallyAddedByPlugins")}
      </p>
      {groupByPlugin(entries).map((group) => (
        <div class="npe-plugins-panel__group" key={group.pluginId}>
          <h3 class="npe-plugins-panel__title">{group.pluginId}</h3>
          {group.entries.map((entry) => (
            <ToggleControl
              key={entry.name}
              label={entry.title}
              checked={entry.present}
              onChange={(present) => toggle(entry, present)}
            />
          ))}
        </div>
      ))}
    </PanelBody>
  );
}

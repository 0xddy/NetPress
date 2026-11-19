/**
 * 检查器（E5）：右栏一张卡，两个标签——「区块」（当前区块的设置）与「文档」（统计与大纲）。
 * 由外壳 portal 到宿主页面给的位置（data-np-inspector），工具条的「检查器」开关控制显隐。
 */
import { __ } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import type { EditorStore } from "../ui/store";
import { BlockPanel } from "./BlockPanel";
import { DocumentPanel } from "./document/DocumentPanel";
import "./inspector.css";

export type InspectorTab = "block" | "document";

export interface InspectorProps {
  readonly store: EditorStore;
  readonly announce: (text: string) => void;
}

/** 检查器。 */
export function Inspector({ store, announce }: InspectorProps) {
  const [tab, setTab] = useState<InspectorTab>("block");
  const item = (key: InspectorTab, label: string) => (
    <button
      type="button"
      class={`np-tabs__item ${tab === key ? "is-current" : ""}`}
      role="tab"
      aria-selected={tab === key}
      onClick={() => setTab(key)}
    >
      {label}
    </button>
  );
  return (
    <div class="np-card npe-insp" data-npe-inspector>
      <div class="np-tabs npe-insp__tabs" role="tablist" aria-label={__("Inspector.Sidebar")}>
        {item("block", __("InserterLibrary.Blocks"))}
        {item("document", __("Inspector.Documents"))}
      </div>
      <div role="tabpanel">
        {tab === "block" ? (
          <BlockPanel store={store} announce={announce} />
        ) : (
          <DocumentPanel store={store} />
        )}
      </div>
    </div>
  );
}

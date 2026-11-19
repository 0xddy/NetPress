import { __ } from "@netpress/editor-sdk";
import { useRef, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { Modal } from "../app/components/Modal";
import { Popover } from "../app/components/Popover";
import { useViewportMatch } from "../app/components/useViewportMatch";
import { isEmptyQuery } from "../canvas/views/query-block";
import { QueryDesignChoices, useQueryDesigns } from "../canvas/views/QueryDesignChoices";
import { replaceQueryDesign } from "../patterns/commands";
import { queryDesignContext } from "../patterns/query-design";
import type { PatternInfo } from "../patterns/service";
import { EXTRA_ATTRS } from "../schema/schema";
import type { EditorStore } from "../ui/store";
import { ToolbarButton } from "./ToolbarParts";

/** 查询工具栏的小样板浏览器；窄屏用可关闭的对话框承载同一列表。 */
export function QueryDesignTools({ store, node }: {
  readonly store: EditorStore;
  readonly node: Node;
}) {
  const { view, codec, patterns } = store.canvas;
  const context = queryDesignContext({ ...node.attrs, namespace: node.attrs[EXTRA_ATTRS]?.namespace });
  const choices = useQueryDesigns(patterns, context.namespace);
  const desktop = useViewportMatch("(min-width: 600px)");
  const [open, setOpen] = useState(false);
  const host = useRef<HTMLDivElement>(null);
  const trigger = host.current?.querySelector("button") ?? null;
  const id = node.attrs.id;
  if (!choices.length || typeof id !== "string") return null;
  const label = isEmptyQuery(node, codec) ? __("QueryDesign.ChoosePattern") : __("QueryDesign.Change");
  const close = () => setOpen(false);
  const apply = (pattern: PatternInfo) => {
    if (!replaceQueryDesign(codec, id, pattern)(view.state, view.dispatch, view)) return;
    close();
    if (!view.isDestroyed) view.focus();
  };
  const content = open && (
    <QueryDesignChoices
      service={patterns} patterns={choices} postType={context.postType} search={false}
      columns={desktop ? 2 : 1} width={desktop ? 240 : 320} onChoose={apply}
    />
  );
  return (
    <div class="npe-wbt__menu npe-query-design" ref={host}>
      <ToolbarButton label={label} aria-haspopup="dialog" aria-expanded={open}
        onClick={(event) => { event.currentTarget.focus(); setOpen(!open); }}>
        {label}
      </ToolbarButton>
      {open && (desktop
        ? <Popover anchor={trigger} label={label} role="dialog" placement="bottom-start"
            width={500} class="npe-query-design-popover" onClose={close} trapFocus>
            {content}
          </Popover>
        : <Modal title={label} onClose={close} size="fill" class="npe-query-design-popover" animate={false}
            initialFocus="[data-ins-item]">
            {content}
          </Modal>)}
    </div>
  );
}

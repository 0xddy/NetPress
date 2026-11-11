import type { BlockTree } from "@netpress/editor-sdk";
import { useEffect, useMemo, useRef, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { Popover } from "../app/components/Popover";
import { useViewportMatch } from "../app/components/useViewportMatch";
import { blockExample } from "../inserter/examples";
import { localHtml, PreviewFrame } from "../inserter/PreviewFrame";
import type { BlockDefinition } from "../schema/definitions";
import { blockOf, type Codec } from "../serialize/json";
import type { EditorStore } from "../ui/store";
import { blockStyleOptions } from "../canvas/styles";

function previewTree(codec: Codec, definition: BlockDefinition, node: Node, style: string, className: string | null): BlockTree {
  const attributes = { style: style || null, className };
  const example = blockExample(definition, { attributes });
  if (example) return example;
  const block = blockOf(codec, node);
  return { v: 1, blocks: [{ ...block, attrs: { ...block.attrs, ...attributes } }] };
}

export function BlockStyleMenuPreview({ codec, definition, node, style, className, anchor, dismiss }: {
  readonly codec: Codec;
  readonly definition: BlockDefinition;
  readonly node: Node;
  readonly style: string;
  readonly className: string | null;
  readonly anchor: HTMLElement;
  readonly dismiss: () => void;
}) {
  const desktop = useViewportMatch("(min-width: 782px)");
  const html = useMemo(() => desktop ? localHtml(codec, previewTree(codec, definition, node, style, className)) : "",
    [className, codec, definition, desktop, node, style]);
  const menu = anchor.closest<HTMLElement>(".npe-c-popover");
  return html ? <Popover anchor={anchor} anchorRect={menu ? () => menu.getBoundingClientRect() : undefined}
    placement="right-start" offset={16} width={300}
    class="npe-wbt__style-preview" role="tooltip" focusOnMount={false} onClose={dismiss}>
    <PreviewFrame html={html} viewport={601} width={300} minHeight={144} padding={24} />
  </Popover> : null;
}

export function BlockStylePicker({ definition, node, store, className, value, disabled, onChange }: {
  readonly definition: BlockDefinition;
  readonly node: Node;
  readonly store: EditorStore | undefined;
  readonly className: string | null;
  readonly value: string;
  readonly disabled: boolean;
  readonly onChange: (style: string) => void;
}) {
  const anchor = useRef<HTMLDivElement>(null);
  const desktop = useViewportMatch("(min-width: 782px)");
  const [hovered, setHovered] = useState<string | null>(null);
  const [preview, setPreview] = useState<string | null>(null);
  const [rendered, setRendered] = useState<{ tree: BlockTree; html: string } | null>(null);
  const codec = store?.canvas.codec;
  const service = store?.canvas.patterns;
  const clear = () => { setHovered(null); setPreview(null); };
  useEffect(() => {
    if (!desktop || disabled || hovered === null) return;
    const timer = window.setTimeout(() => setPreview(hovered), 250);
    return () => window.clearTimeout(timer);
  }, [desktop, disabled, hovered]);
  const tree = useMemo((): BlockTree | null => {
    if (!codec || preview === null || preview !== hovered || !desktop || disabled) return null;
    return previewTree(codec, definition, node, preview, className);
  }, [className, codec, definition, desktop, disabled, hovered, node, preview]);
  const local = useMemo(() => tree && codec ? localHtml(codec, tree) : "", [codec, tree]);
  useEffect(() => {
    if (!tree || definition.name !== "core/post-terms" || !service?.available) return;
    let active = true;
    void service.preview(tree).then(html => {
      if (active && html.trim()) setRendered({ tree, html });
    }, () => {});
    return () => { active = false; };
  }, [definition.name, service, tree]);
  const html = rendered && rendered.tree === tree ? rendered.html : local;
  const options = blockStyleOptions(definition);
  return (
    <div class="npe-styles npe-style-choices" ref={anchor}>
      {options.map(style => (
        <button type="button" key={style.name} class={`npe-style${style.name === value ? " is-current" : ""}`}
          aria-current={style.name === value} disabled={disabled}
          onMouseEnter={() => setHovered(style.name)} onMouseLeave={clear}
          onFocus={() => setHovered(style.name)} onBlur={clear}
          onClick={() => { clear(); onChange(style.name); }}>
          {style.label}
        </button>
      ))}
      {html && <Popover anchor={anchor.current} placement="left-start" offset={34} width={300}
        class="npe-style-preview" role="tooltip" focusOnMount={false} onClose={clear}>
        <PreviewFrame html={html} viewport={601} width={300} minHeight={144} padding={24} />
      </Popover>}
    </div>
  );
}

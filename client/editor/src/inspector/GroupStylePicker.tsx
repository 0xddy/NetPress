import { __ } from "@netpress/editor-sdk";
import { useEffect, useMemo, useRef, useState } from "preact/hooks";
import { Popover } from "../app/components/Popover";
import { useViewportMatch } from "../app/components/useViewportMatch";
import { blockExample } from "../inserter/examples";
import { localHtml, PreviewFrame } from "../inserter/PreviewFrame";
import type { BlockDefinition } from "../schema/definitions";
import type { Codec } from "../serialize/json";

export function GroupStylePicker({ definition, codec, value, disabled, onChange }: {
  readonly definition: BlockDefinition;
  readonly codec: Codec | undefined;
  readonly value: string;
  readonly disabled: boolean;
  readonly onChange: (style: string) => void;
}) {
  const anchor = useRef<HTMLDivElement>(null);
  const desktop = useViewportMatch("(min-width: 782px)");
  const [hovered, setHovered] = useState<string | null>(null);
  const [preview, setPreview] = useState<string | null>(null);
  const clear = () => { setHovered(null); setPreview(null); };
  useEffect(() => {
    if (!desktop || disabled || hovered === null) return;
    const timer = window.setTimeout(() => setPreview(hovered), 250);
    return () => window.clearTimeout(timer);
  }, [desktop, disabled, hovered]);
  const html = useMemo(() => {
    if (!codec || preview === null || preview !== hovered || !desktop || disabled) return "";
    const tree = blockExample(definition, { attributes: { style: preview || null } });
    return tree ? localHtml(codec, tree) : "";
  }, [codec, definition, desktop, disabled, hovered, preview]);
  const styles = definition.styles ?? [];
  const hasDefault = styles.some(style => style.name === "default");
  const current = value || (hasDefault ? "default" : "");
  const options = hasDefault ? styles : [{ name: "", label: __("Common.Default") }, ...styles];
  return (
    <div class="npe-styles npe-style-choices" ref={anchor}>
      {options.map(style => (
        <button type="button" key={style.name} class={`npe-style${style.name === current ? " is-current" : ""}`}
          aria-current={style.name === current} disabled={disabled}
          onMouseEnter={() => setHovered(style.name)} onMouseLeave={clear}
          onFocus={() => setHovered(style.name)} onBlur={clear}
          onClick={() => { clear(); onChange(style.name === "default" ? "" : style.name); }}>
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

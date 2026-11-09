import { __ } from "@netpress/editor-sdk";
import { useRef } from "preact/hooks";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { chooseFile, FILE_REPLACE_KEYS, fileWritable, replaceFile } from "../canvas/file";
import { safeAddress } from "../canvas/figure-html";
import { ToolbarButton } from "./ToolbarParts";
import type { SegmentProps } from "./segments";

function copyableAddress(href: unknown): string | null {
  if (typeof href !== "string" || !safeAddress(href)) return null;
  try {
    const url = new URL(href, document.baseURI);
    return url.protocol === "http:" || url.protocol === "https:" ? url.href : null;
  } catch {
    return null;
  }
}

/** 替换菜单只展示宿主实际支持的操作。 */
export function FileControls({ store, target, announce }: SegmentProps) {
  const input = useRef<HTMLInputElement>(null);
  const original = useRef(target.node);
  const view = store.canvas.view;
  const disabled = !fileWritable(view, target.node, FILE_REPLACE_KEYS, true);
  const href = target.node.attrs.href;
  const copyUrl = copyableAddress(href);
  const clipboard = navigator.clipboard;
  return <><DropdownMenu icon="replace" label={__("MediaControl.Replace")} groups={[{ items: [
    ...(store.media.canPick ? [{ id: "pick", label: __("Mediapicker.MediaLibrary"), disabled, onSelect: () => { void chooseFile(view, target.node, store.media, announce); } }] : []),
    ...(store.media.canUpload ? [{ id: "upload", label: __("Gallery.Upload"), disabled, onSelect: () => { original.current = target.node; input.current?.click(); } }] : []),
    { id: "reset", label: __("Common.Reset"), disabled: disabled || !target.node.attrs.href, onSelect: () => { replaceFile(view, target.node, null); } },
  ] }]} />
    {href && clipboard?.writeText && (
      <ToolbarButton
        icon="copy"
        label={__("AudioControls.CopyMediaURL")}
        disabled={!copyUrl}
        onClick={() => {
          if (!copyUrl) return;
          void clipboard.writeText(copyUrl)
            .then(() => announce(__("AudioControls.MediaURLCopied")))
            .catch(() => announce(__("AudioControls.CopyMediaURL")));
        }}
      />
    )}
    <input ref={input} type="file" hidden onChange={event => { const file = event.currentTarget.files?.[0]; event.currentTarget.value = ""; if (file) void chooseFile(view, original.current, store.media, announce, file); }} />
  </>;
}

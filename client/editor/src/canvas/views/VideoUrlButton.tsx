/** 视频空块的“从 URL 插入”操作。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useRef, useState } from "preact/hooks";
import { Button } from "../../app/components/Button";
import { Popover } from "../../app/components/Popover";
import { safeAddress } from "../figure-html";

export function VideoUrlButton({ onApply }: { onApply: (url: string) => void }) {
  const host = useRef<HTMLSpanElement>(null);
  const [open, setOpen] = useState(false);
  const [url, setUrl] = useState("");
  const [error, setError] = useState(false);
  const anchor = () => host.current?.querySelector("button") ?? null;
  const close = () => {
    setOpen(false);
    setError(false);
    setUrl("");
    anchor()?.focus();
  };
  return (
    <span ref={host}>
      <Button
        variant="secondary"
        aria-haspopup="dialog"
        aria-expanded={open}
        onClick={() => (open ? close() : setOpen(true))}
      >
        {__("Video.InsertURL")}
      </Button>
      {open && (
        <Popover
          role="dialog"
          anchor={anchor()}
          label={__("Video.InsertURL")}
          placement="bottom"
          width={320}
          offset={0}
          onClose={close}
          focusOnMount
        >
          <form
            class="npe-video-url"
            onSubmit={(event) => {
              event.preventDefault();
              if (!safeAddress(url.trim())) {
                setError(true);
                return;
              }
              close();
              onApply(url.trim());
            }}
          >
            <input
              aria-label={__("Video.PasteURL")}
              placeholder={__("Video.PasteURL")}
              value={url}
              aria-invalid={error}
              onInput={(event) => {
                setUrl(event.currentTarget.value);
                setError(false);
              }}
            />
            <button type="submit" aria-label={__("Linktoolbar.Apply")} disabled={!url.trim()}>
              <WpIcon name="keyboard-return" />
            </button>
            {error && <span role="alert">{__("LinkPopover.InvalidURL")}</span>}
          </form>
        </Popover>
      )}
    </span>
  );
}

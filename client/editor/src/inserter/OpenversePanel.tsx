/** Openverse 图片来源：先导入媒体库，无法下载时明确确认外部插入。 */
import { __ } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "../app/components/Button";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { Modal } from "../app/components/Modal";
import type { MediaService } from "../media/service";
import { gridKeyDown } from "./BlockTypesList";
import { mediaAttrs } from "./media";
import { downloadOpenverse, searchOpenverse, type OpenverseImage } from "./openverse";
import { SearchControl } from "./SearchControl";

interface OpenversePanelProps {
  readonly media: MediaService;
  readonly maxBytes: number;
  readonly signal: AbortSignal;
  readonly editable: boolean;
  readonly onInsert: (attrs: Record<string, unknown>, notice?: string) => void;
  readonly announce: (message: string) => void;
}

export function OpenversePanel({
  media,
  maxBytes,
  signal,
  editable,
  onInsert,
  announce,
}: OpenversePanelProps) {
  const [query, setQuery] = useState("");
  const [revision, setRevision] = useState(0);
  const [items, setItems] = useState<readonly OpenverseImage[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [pending, setPending] = useState<OpenverseImage | null>(null);
  const root = useRef<HTMLDivElement>(null);
  const search = useRef<HTMLInputElement>(null);
  const download = useRef<AbortController | null>(null);
  const working = useRef(false);
  const alive = useRef(true);
  const permitted = useRef(editable);
  permitted.current = editable;

  useLayoutEffect(() => {
    alive.current = true;
    working.current = false;
    setBusy(false);
    setPending(null);
    const abort = () => {
      download.current?.abort();
      setPending(null);
    };
    signal.addEventListener("abort", abort);
    return () => {
      alive.current = false;
      signal.removeEventListener("abort", abort);
      download.current?.abort();
    };
  }, [signal]);

  useLayoutEffect(() => {
    const controller = new AbortController();
    const abort = () => controller.abort();
    signal.addEventListener("abort", abort);
    setLoading(true);
    setItems([]);
    setError(null);
    const run = () => {
      if (signal.aborted) return;
      void searchOpenverse(query, controller.signal).then(
        (images) => {
          if (controller.signal.aborted || signal.aborted) return;
          setItems(images);
          setLoading(false);
        },
        () => {
          if (controller.signal.aborted || signal.aborted) return;
          setError(__("Openverse.SearchFailed"));
          setLoading(false);
        },
      );
    };
    const timer = query ? window.setTimeout(run, 250) : undefined;
    if (!query) run();
    return () => {
      window.clearTimeout(timer);
      controller.abort();
      signal.removeEventListener("abort", abort);
    };
  }, [query, revision, signal]);

  const canInsert = () => alive.current && !signal.aborted && permitted.current;
  const select = async (image: OpenverseImage) => {
    if (!canInsert() || working.current || pending) return;
    setError(null);
    if (!media.canUpload) {
      setPending(image);
      return;
    }
    working.current = true;
    setBusy(true);
    const controller = new AbortController();
    download.current = controller;
    try {
      let file: File;
      try {
        file = await downloadOpenverse(image, controller.signal, maxBytes);
      } catch {
        if (canInsert() && !controller.signal.aborted) setPending(image);
        return;
      }
      if (!canInsert() || controller.signal.aborted) return;
      // 上传失败要留在面板报错；外部确认仅处理下载失败或无上传权限。
      const uploaded = await media.upload(file, undefined, {
        caption: image.caption,
        signal: controller.signal,
      });
      if (canInsert() && !controller.signal.aborted)
        onInsert(
          { ...mediaAttrs("core/image", uploaded), caption: image.caption },
          __("Openverse.UploadedAndInserted"),
        );
    } catch (failure) {
      if (canInsert() && !controller.signal.aborted) {
        const message =
          failure instanceof Error && failure.message ? failure.message : __("Files.UploadFailed");
        setError(message);
        announce(message);
      }
    } finally {
      if (download.current === controller) {
        download.current = null;
        working.current = false;
        if (alive.current && !signal.aborted) setBusy(false);
      }
    }
  };

  return (
    <div
      class="npe-ins-panel__inner npe-ins-openverse"
      ref={root}
      onKeyDown={(event) => {
        if (gridKeyDown(event, root.current, search.current)) event.stopPropagation();
      }}
    >
      <div class="npe-ins-panel__search">
        <SearchControl
          value={query}
          onChange={setQuery}
          label={__("Openverse.SearchImages")}
          inputRef={search}
        />
      </div>
      {error && (
        <div class="npe-ins-media__notice" role="alert">
          <p>{error}</p>
          {!items.length && (
            <Button variant="secondary" onClick={() => setRevision((value) => value + 1)}>
              {__("Preview.Retry")}
            </Button>
          )}
        </div>
      )}
      {loading ? (
        <div class="npe-ins-empty" role="status">
          {__("MediaPanel.LoadingMedia")}
        </div>
      ) : !items.length && !error ? (
        <div class="npe-ins-empty" role="status">
          {__("CommandPalette.NoResultsFound")}
        </div>
      ) : (
        <div
          class="npe-ins-media"
          role="listbox"
          aria-label={__("Mediapicker.MediaList")}
          aria-busy={busy}
          data-ins-list=""
        >
          {items.map((image, index) => (
            <div class="npe-ins-media__card" key={image.id} role="presentation">
              <button
                type="button"
                role="option"
                aria-selected={false}
                aria-label={image.title}
                class="npe-ins-media__item"
                data-ins-item=""
                tabIndex={index === 0 ? 0 : -1}
                disabled={busy || !editable}
                onClick={() => void select(image)}
              >
                <img
                  class="npe-ins-media__thumb"
                  src={image.thumbnail}
                  alt={image.title}
                  loading="lazy"
                  referrerPolicy="no-referrer"
                />
              </button>
              <DropdownMenu
                icon="more-vertical"
                label={__("MoreMenu.Options")}
                class="npe-ins-media__options"
                groups={[
                  {
                    items: [
                      {
                        id: "report",
                        label: __("Openverse.ReportImage"),
                        href: image.reportUrl,
                        target: "_blank",
                      },
                    ],
                  },
                ]}
              />
            </div>
          ))}
        </div>
      )}
      {busy && (
        <div class="npe-ins-media__notice" role="status">
          {__("Chrome.Uploading")}
        </div>
      )}
      {pending && (
        <Modal
          title={__("Openverse.InsertExternalImage")}
          onClose={() => setPending(null)}
          class="npe-ins-external-dialog"
        >
          <p>{__("Openverse.ExternalImageExplanation")}</p>
          <p>{__("Openverse.ExternalImageWarning")}</p>
          <div class="npe-ins-media__detach-actions">
            <Button variant="tertiary" onClick={() => setPending(null)}>
              {__("Common.Cancel")}
            </Button>
            <Button
              variant="primary"
              disabled={!editable}
              onClick={() => {
                if (!canInsert() || working.current) return;
                working.current = true;
                onInsert({ src: pending.url, media: null, alt: "", caption: pending.caption });
                setPending(null);
                queueMicrotask(() => {
                  working.current = false;
                });
              }}
            >
              {__("Bar.Insert")}
            </Button>
          </div>
        </Modal>
      )}
    </div>
  );
}

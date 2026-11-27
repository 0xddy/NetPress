import { __ } from "@netpress/editor-sdk";
import { useRef, useState } from "preact/hooks";
import { Button } from "../app/components/Button";
import { Popover } from "../app/components/Popover";
import { PopoverHeader, TextControl } from "../app/sidebar/controls/controls";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import {
  chooseFeaturedMedia,
  editableFeaturedBlock,
  EMPTY_FEATURED_IMAGE,
  hasFeaturedImage,
  MAX_FEATURED_ALT_LENGTH,
  safeFeaturedUrl,
  type FeaturedImageState,
} from "../canvas/featured-media";
import type { MediaService } from "../media/service";
import { ToolbarMenu } from "./ToolbarParts";
import type { SegmentProps } from "./segments";

export function PostFeaturedImageControls({ store, target, announce }: SegmentProps) {
  const { view, featuredMediaId, setFeaturedMediaId, featuredImage, setFeaturedImage } = store.canvas;
  const id = String(target.node.attrs.id);
  if ((!setFeaturedImage && !setFeaturedMediaId) || !editableFeaturedBlock(view, id)) return null;
  const canEdit = () => !!editableFeaturedBlock(view, id);
  return (
    <FeaturedMediaTools
      media={store.media}
      featuredMediaId={featuredMediaId}
      setFeaturedMediaId={
        setFeaturedMediaId ?? ((next) => setFeaturedImage?.({ mediaId: next, url: null, alt: null }))
      }
      featuredImage={featuredImage}
      setFeaturedImage={setFeaturedImage}
      canEdit={canEdit}
      announce={announce}
      focus={() => view.focus()}
      remove={() => {
        if (!canEdit() || blockTarget(view.state)?.node.attrs.id !== id) return;
        setBlockAttrs({ isLink: false, linkTarget: "_self", rel: "", size: "large" })(
          view.state,
          view.dispatch,
          view,
        );
        if (setFeaturedImage) setFeaturedImage(EMPTY_FEATURED_IMAGE);
        else setFeaturedMediaId?.(null);
      }}
    />
  );
}

export function FeaturedMediaTools({
  media,
  featuredMediaId,
  setFeaturedMediaId,
  featuredImage,
  setFeaturedImage,
  canEdit,
  announce,
  remove,
  focus,
  standalone,
  directEmpty,
}: {
  readonly media: MediaService;
  readonly featuredMediaId?: (() => number | null) | undefined;
  readonly setFeaturedMediaId: (id: number | null) => void;
  readonly featuredImage?: (() => FeaturedImageState) | undefined;
  readonly setFeaturedImage?: ((next: FeaturedImageState) => void) | undefined;
  readonly canEdit: () => boolean;
  readonly announce: (message: string) => void;
  readonly remove: () => void;
  readonly focus: () => void;
  readonly standalone?: boolean;
  readonly directEmpty?: boolean;
}) {
  const host = useRef<HTMLDivElement>(null);
  const fileInput = useRef<HTMLInputElement>(null);
  const busy = useRef(false);
  const [pending, setPending] = useState(false);
  const [urlOpen, setUrlOpen] = useState(false);
  const [urlDraft, setUrlDraft] = useState("");
  const [altDraft, setAltDraft] = useState("");
  const [urlError, setUrlError] = useState<string | null>(null);

  const state: FeaturedImageState = featuredImage?.() ?? {
    mediaId: featuredMediaId?.() ?? null,
    url: null,
    alt: null,
  };
  const hasImage = hasFeaturedImage(state);
  const label = hasImage ? __("ImageReplace.Replace") : __("Content.SetFeaturedImage");

  const choose = async (file?: File) => {
    if (busy.current) return;
    busy.current = true;
    setPending(true);
    try {
      await chooseFeaturedMedia(
        { media, featuredMediaId, setFeaturedMediaId, featuredImage, setFeaturedImage },
        canEdit,
        file,
      );
    } catch (error) {
      announce(error instanceof Error ? error.message : __("ImageReplace.Failed"));
    } finally {
      busy.current = false;
      setPending(false);
    }
  };

  const openUrl = () => {
    setUrlDraft(state.url ?? "");
    setAltDraft(state.alt ?? "");
    setUrlError(null);
    setUrlOpen(true);
  };

  const applyUrl = () => {
    if (!canEdit() || !setFeaturedImage) return;
    const safe = safeFeaturedUrl(urlDraft);
    if (!safe) {
      setUrlError(__("ImageReplace.InvalidURL"));
      return;
    }
    const alt = altDraft.trim().slice(0, MAX_FEATURED_ALT_LENGTH);
    setFeaturedImage({ mediaId: null, url: safe, alt: alt || null });
    setUrlError(null);
    setUrlOpen(false);
    focus();
  };

  const items = [
    ...(media.canPick
      ? [{ id: "library", label: __("ImageReplace.OpenLibrary"), onSelect: () => void choose() }]
      : []),
    ...(media.canUpload
      ? [{ id: "upload", label: __("ImageReplace.Upload"), onSelect: () => fileInput.current?.click() }]
      : []),
    ...(setFeaturedImage
      ? [
          {
            id: "url",
            label: state.url ? __("ImageReplace.EditURL") : __("PostSummary.UseImageURL"),
            onSelect: openUrl,
          },
        ]
      : []),
    ...(hasImage ? [{ id: "remove", label: __("ImageReplace.Reset"), onSelect: remove }] : []),
  ];
  if (!items.length) return null;

  return (
    <div ref={host} style={{ display: "inline-flex", alignItems: "center" }}>
      {directEmpty && !hasImage ? (
        <Button
          class="npe-template-context__add-featured"
          variant="primary"
          icon="upload"
          label={label}
          disabled={pending}
          accessibleWhenDisabled
          onClick={() =>
            media.canPick
              ? void choose()
              : media.canUpload
                ? fileInput.current?.click()
                : openUrl()
          }
        />
      ) : (
        <ToolbarMenu
          label={label}
          text={label}
          disabled={pending}
          groups={[{ items }]}
          onClose={focus}
          tabIndex={standalone ? 0 : undefined}
        />
      )}
      {urlOpen && (
        <Popover
          anchor={host.current}
          placement="bottom-start"
          offset={8}
          width={320}
          role="dialog"
          label={state.url ? __("ImageReplace.EditURL") : __("PostSummary.UseImageURL")}
          onClose={() => {
            setUrlOpen(false);
            focus();
          }}
        >
          <form
            class="npe-sb-popover-body npe-post-featured__url-form"
            onSubmit={(event) => {
              event.preventDefault();
              applyUrl();
            }}
          >
            <PopoverHeader
              title={state.url ? __("ImageReplace.EditURL") : __("PostSummary.UseImageURL")}
              onClose={() => {
                setUrlOpen(false);
                focus();
              }}
            />
            <TextControl
              label={__("Common.URL")}
              type="url"
              value={urlDraft}
              placeholder={__("ImageReplace.PasteOrTypeURL")}
              maxLength={4096}
              onChange={(value) => {
                setUrlDraft(value);
                if (urlError) setUrlError(null);
              }}
            />
            <TextControl
              label={__("FeaturedImage.ImageDescription")}
              value={altDraft}
              maxLength={MAX_FEATURED_ALT_LENGTH}
              onChange={setAltDraft}
            />
            {urlError && (
              <p class="npe-post-featured__error" role="alert">
                {urlError}
              </p>
            )}
            <div class="npe-post-featured__url-actions">
              <Button type="submit" variant="primary" size="compact">
                {__("ImageReplace.Apply")}
              </Button>
              <Button
                variant="tertiary"
                size="compact"
                onClick={() => {
                  setUrlOpen(false);
                  focus();
                }}
              >
                {__("Common.Cancel")}
              </Button>
            </div>
          </form>
        </Popover>
      )}
      <input
        ref={fileInput}
        type="file"
        accept="image/*"
        hidden
        onChange={(event) => {
          const file = event.currentTarget.files?.[0];
          event.currentTarget.value = "";
          if (file) void choose(file);
        }}
      />
    </div>
  );
}

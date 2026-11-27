import { editPostText, closePostTextHistory, postTextHistoryKey } from "../../../canvas/post-text";
import {
  featuredImageKey,
  MAX_FEATURED_ALT_LENGTH,
  safeFeaturedUrl,
} from "../../../canvas/featured-media";
/**
 * 「文章」标签上半（照 WordPress 的 PostSummary）：文章卡（类型图标 + 标题 + ⋮）、特色图片、摘要、
 * 「28 字，阅读时间 1 分钟。」「上次编辑 4 分钟 前。」，再是状态 / 发布 / 别名…… 那几行与「移至回收站」。
 */
import { useEffect, useMemo, useRef, useState } from "preact/hooks";
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { Button } from "../../components/Button";
import { DropdownMenu, type MenuGroup } from "../../components/DropdownMenu";
import { Popover } from "../../components/Popover";
import { documentStats } from "../../../inspector/document/outline";
import { useApp, usePost } from "../../services";
import { useEditorState } from "../../../ui/store";
import { PopoverHeader, TextControl } from "../controls/controls";
import { contentInfoLabel, lastEditedLabel } from "./format";
import { useUi } from "../../ui";
import { PostRows } from "./rows";
import { PostActionDialog, type PostAction } from "./PostActionDialog";

/** NetPress 的类型图标名 → WordPress 的图标名。 */
const TYPE_ICONS: Readonly<Record<string, string>> = {
  posts: "post",
  post: "post",
  pages: "page",
  page: "page",
  patterns: "symbol",
  pattern: "symbol",
  media: "image",
  comments: "comment",
  menu: "list-view",
  templates: "layout",
};

/** 类型图标（认不出来的用「文章」）。 */
export function typeIcon(icon: string): string {
  return TYPE_ICONS[icon] ?? "post";
}

/** 文章卡：图标 + 标题 + ⋮。 */
function PostCard() {
  const app = useApp();
  usePost(app.post);
  const post = app.post.current();
  const label = app.data.type.label;
  const [action, setAction] = useState<PostAction | null>(null);
  const host = useRef<HTMLDivElement>(null);
  const openAction = (next: PostAction) => {
    // 菜单项即将卸载，先把回焦点交给仍在页面上的操作按钮。
    host.current?.querySelector<HTMLButtonElement>(".npe-c-dropdown > button")?.focus();
    setAction(next);
  };
  const groups: readonly MenuGroup[] = [
    {
      items: [
        ...(post.url
          ? [
              {
                id: "view",
                label: sprintf(__("Actions.View"), label),
                href: post.url,
                target: "_blank",
                icon: "external",
              },
            ]
          : []),
        { id: "rename", label: __("ListView.Rename"), onSelect: () => openAction("rename") },
      ],
    },
    {
      items:
        app.data.can.delete && post.id !== null
          ? [
              {
                id: "trash",
                label: __("PostSummary.MoveToTrash"),
                destructive: true,
                onSelect: () => openAction("card-trash"),
              },
            ]
          : [],
    },
  ];
  const hasMenu = groups.some((group) => group.items.length > 0);
  return (
    <div class="npe-post-card" ref={host}>
      <span class="npe-post-card__icon" aria-hidden="true">
        <WpIcon name={typeIcon(app.data.type.icon)} />
      </span>
      <h2 class="npe-post-card__title">{post.title.trim() || __("Header.Untitled")}</h2>
      {hasMenu && (
        <DropdownMenu icon="more-vertical" label={__("PostSummary.Actions")} groups={groups} />
      )}
      {action && <PostActionDialog action={action} onClose={() => setAction(null)} />}
    </div>
  );
}

/** 特色图片：支持媒体库选择与外部图片 URL（互斥），提供预览、替换、编辑 URL 与移除。 */
function FeaturedImage() {
  const app = useApp();
  usePost(app.post);
  const current = app.post.current();
  const id = current.featuredMediaId;
  const externalUrl = id === null ? current.featuredImageUrl : null;
  const externalAlt = id === null ? (current.featuredImageAlt ?? "") : "";
  const [mediaUrl, setMediaUrl] = useState<string | null>(null);
  const [mediaAlt, setMediaAlt] = useState("");
  const [urlOpen, setUrlOpen] = useState(false);
  const [urlDraft, setUrlDraft] = useState("");
  const [altDraft, setAltDraft] = useState("");
  const [urlError, setUrlError] = useState<string | null>(null);
  const [brokenUrl, setBrokenUrl] = useState<string | null>(null);
  const host = useRef<HTMLDivElement>(null);

  useEffect(() => {
    let alive = true;
    if (id === null) {
      setMediaUrl(null);
      setMediaAlt("");
      return () => {
        alive = false;
      };
    }
    void app.store.media.get(id).then((info) => {
      if (!alive) return;
      setMediaUrl(info?.url ?? null);
      setMediaAlt(info?.alt ?? "");
    });
    return () => {
      alive = false;
    };
  }, [app, id]);

  const previewUrl = id !== null ? mediaUrl : externalUrl;
  const previewAlt = id !== null ? mediaAlt : externalAlt;
  const hasImage = id !== null || !!externalUrl;

  useEffect(() => {
    setBrokenUrl(null);
  }, [previewUrl]);

  const pick = () => {
    const before = featuredImageKey({
      mediaId: current.featuredMediaId,
      url: current.featuredImageUrl,
      alt: current.featuredImageAlt,
    });
    void app.store.media
      .pick({
        mime: "image/",
        title: __("PostSummary.FeaturedImage"),
        button: __("PostSummary.SetFeaturedImage"),
        ...(app.post.current().id !== null ? { attachedTo: app.post.current().id! } : {}),
      })
      .then((chosen) => {
        const first = chosen?.[0];
        if (!first) return;
        const latest = app.post.current();
        if (
          featuredImageKey({
            mediaId: latest.featuredMediaId,
            url: latest.featuredImageUrl,
            alt: latest.featuredImageAlt,
          }) !== before
        )
          return;
        app.post.edit({
          featuredMediaId: first.id,
          featuredImageUrl: null,
          featuredImageAlt: null,
        });
        setUrlOpen(false);
      });
  };

  const openUrlPopover = () => {
    setUrlDraft(externalUrl ?? "");
    setAltDraft(externalAlt);
    setUrlError(null);
    setUrlOpen((open) => !open);
  };

  const applyUrl = () => {
    const safe = safeFeaturedUrl(urlDraft);
    if (!safe) {
      setUrlError(__("ImageReplace.InvalidURL"));
      return;
    }
    const alt = altDraft.trim().slice(0, MAX_FEATURED_ALT_LENGTH);
    app.post.edit({
      featuredMediaId: null,
      featuredImageUrl: safe,
      featuredImageAlt: alt || null,
    });
    setUrlError(null);
    setUrlOpen(false);
  };

  const remove = () => {
    app.post.edit({
      featuredMediaId: null,
      featuredImageUrl: null,
      featuredImageAlt: null,
    });
    setUrlOpen(false);
  };

  const urlPopover = urlOpen && (
    <Popover
      anchor={host.current}
      placement="left-start"
      offset={36}
      width={320}
      role="dialog"
      label={externalUrl ? __("ImageReplace.EditURL") : __("PostSummary.UseImageURL")}
      onClose={() => setUrlOpen(false)}
    >
      <form
        class="npe-sb-popover-body npe-post-featured__url-form"
        onSubmit={(event) => {
          event.preventDefault();
          applyUrl();
        }}
      >
        <PopoverHeader
          title={externalUrl ? __("ImageReplace.EditURL") : __("PostSummary.UseImageURL")}
          onClose={() => setUrlOpen(false)}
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
          <Button variant="tertiary" size="compact" onClick={() => setUrlOpen(false)}>
            {__("Common.Cancel")}
          </Button>
        </div>
      </form>
    </Popover>
  );

  if (!hasImage) {
    return (
      <div class="npe-post-featured" ref={host}>
        <Button variant="secondary" class="npe-post-featured__toggle" onClick={pick}>
          {__("Content.SetFeaturedImage")}
        </Button>
        <Button
          variant="link"
          class="npe-post-featured__url-trigger"
          aria-expanded={urlOpen}
          onClick={openUrlPopover}
        >
          {__("PostSummary.UseImageURL")}
        </Button>
        {urlPopover}
      </div>
    );
  }

  return (
    <div class="npe-post-featured" ref={host}>
      <div class="npe-post-featured__preview">
        {previewUrl && brokenUrl !== previewUrl && (
          <img
            class="npe-post-featured__image"
            src={previewUrl}
            alt={previewAlt}
            onError={() => setBrokenUrl(previewUrl)}
          />
        )}
        {previewUrl && brokenUrl === previewUrl && (
          <p class="npe-post-featured__fallback">{__("PostSummary.ImagePreviewFailed")}</p>
        )}
        <div class="npe-post-featured__actions">
          <Button size="compact" class="npe-post-featured__action" onClick={pick}>
            {__("PostSummary.Replace")}
          </Button>
          <Button
            size="compact"
            class="npe-post-featured__action"
            aria-expanded={urlOpen}
            onClick={openUrlPopover}
          >
            {externalUrl ? __("ImageReplace.EditURL") : __("Common.URL")}
          </Button>
          <Button size="compact" class="npe-post-featured__action" onClick={remove}>
            {__("MediaControl.Remove")}
          </Button>
        </div>
      </div>
      {urlPopover}
    </div>
  );
}

/** 摘要：一个链接按钮，点开弹出层里的文本框。 */
function Excerpt() {
  const app = useApp();
  usePost(app.post);
  const excerpt = app.post.current().excerpt ?? "";
  const [open, setOpen] = useState(false);
  const host = useRef<HTMLDivElement>(null);
  return (
    <div class="npe-post-excerpt" ref={host}>
      <Button variant="link" aria-expanded={open} onClick={() => setOpen((value) => !value)}>
        {excerpt.trim() || __("PostSummary.AddExcerpt")}
      </Button>
      {open && (
        <Popover
          anchor={host.current?.querySelector("button") ?? null}
          placement="left-start"
          offset={36}
          width={320}
          role="dialog"
          label={__("PostSummary.Excerpt")}
          onClose={() => setOpen(false)}
        >
          <div class="npe-sb-popover-body" onFocusCapture={() => closePostTextHistory(app.store.canvas.view)}
            onKeyDown={event => { if (app.store.canvas.postText) postTextHistoryKey(app.store.canvas.view, event); }}>
            <PopoverHeader title={__("PostSummary.Excerpt")} onClose={() => setOpen(false)} />
            <TextControl
              label={__("PostSummary.Excerpt")}
              hideLabel
              multiline
              value={excerpt}
              onChange={(value) => {
                const canvas = app.store.canvas;
                if (canvas.postText) editPostText(canvas.view, canvas.postText, "excerpt", value);
                else app.post.edit({ excerpt: value });
              }}
            />
          </div>
        </Popover>
      )}
    </div>
  );
}

/** 字数与上次编辑。 */
function ContentInfo() {
  const app = useApp();
  const post = usePost(app.post);
  const state = useEditorState(app.store);
  const stats = useMemo(
    () => documentStats(state.doc, app.store.canvas.codec),
    [state.doc, app.store.canvas.codec],
  );
  const words = contentInfoLabel(stats.words, stats.readingMinutes);
  const updatedAt = post.savedAt ?? post.record.updatedAt;
  return (
    <div class="npe-post-info">
      {words && <p class="npe-post-info__line">{words}</p>}
      {updatedAt !== null && <p class="npe-post-info__line">{lastEditedLabel(updatedAt)}</p>}
    </div>
  );
}

/** 「文章」标签上半。 */
export function PostSummary() {
  const app = useApp();
  const { inactivePanels } = useUi(app.ui);
  usePost(app.post);
  const [confirmTrash, setConfirmTrash] = useState(false);
  const supports = app.data.type.supports;
  return (
    <div class="npe-post-summary">
      <PostCard />
      {supports.includes("featuredImage") && !inactivePanels.includes("featured-image") && <FeaturedImage />}
      {supports.includes("excerpt") && !inactivePanels.includes("post-excerpt") && <Excerpt />}
      <ContentInfo />
      <PostRows app={app} />
      {app.data.can.delete && app.post.current().id !== null && (
        <Button
          variant="secondary"
          destructive
          class="npe-post-trash"
          onClick={(event) => {
            event.currentTarget.focus();
            setConfirmTrash(true);
          }}
        >
          {__("PostSummary.MoveToTrashBottom")}
        </Button>
      )}
      {confirmTrash && (
        <PostActionDialog action="bottom-trash" onClose={() => setConfirmTrash(false)} />
      )}
    </div>
  );
}

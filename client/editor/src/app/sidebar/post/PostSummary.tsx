import { editPostText, closePostTextHistory, postTextHistoryKey } from "../../../canvas/post-text";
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

/** 特色图片：没有时一个 40 高的描边按钮，有了换成预览图加「替换 / 移除」。 */
function FeaturedImage() {
  const app = useApp();
  usePost(app.post);
  const id = app.post.current().featuredMediaId;
  const [url, setUrl] = useState<string | null>(null);
  const [alt, setAlt] = useState("");
  useEffect(() => {
    let alive = true;
    if (id === null) {
      setUrl(null);
      return () => {
        alive = false;
      };
    }
    void app.store.media.get(id).then((info) => {
      if (!alive) return;
      setUrl(info?.url ?? null);
      setAlt(info?.alt ?? "");
    });
    return () => {
      alive = false;
    };
  }, [app, id]);

  const pick = () => {
    void app.store.media
      .pick({
        mime: "image/",
        title: __("PostSummary.FeaturedImage"),
        button: __("PostSummary.SetFeaturedImage"),
        ...(app.post.current().id !== null ? { attachedTo: app.post.current().id! } : {}),
      })
      .then((chosen) => {
        const first = chosen?.[0];
        if (first) app.post.edit({ featuredMediaId: first.id });
      });
  };

  if (id === null) {
    return (
      <div class="npe-post-featured">
        <Button variant="secondary" class="npe-post-featured__toggle" onClick={pick}>
          {__("Content.SetFeaturedImage")}
        </Button>
      </div>
    );
  }
  return (
    <div class="npe-post-featured">
      <div class="npe-post-featured__preview">
        {url && <img class="npe-post-featured__image" src={url} alt={alt} />}
        <div class="npe-post-featured__actions">
          <Button size="compact" class="npe-post-featured__action" onClick={pick}>
            {__("PostSummary.Replace")}
          </Button>
          <Button
            size="compact"
            class="npe-post-featured__action"
            onClick={() => app.post.edit({ featuredMediaId: null })}
          >
            {__("MediaControl.Remove")}
          </Button>
        </div>
      </div>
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

/**
 * 「文章」标签里的那一行行（照 WordPress 的 editor-post-panel__row）：左边 38% 宽的标签，右边一个主题色文字按钮，
 * 点开一个停在侧栏左边（left-start，距 36）的弹出层——标题 + × 加各自的内容：
 * 状态与可见性、发布时间、别名、作者、模板、讨论、父级、排序。改动都走 `app.post.edit(...)`，不立刻保存。
 */
import type { ComponentChildren } from "preact";
import { useContext, useEffect, useRef, useState } from "preact/hooks";
import { OpenVisualRevisions } from "../../../revisions/visual-navigation";
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { Button } from "../../components/Button";
import { MenuContent } from "../../components/DropdownMenu";
import { Popover } from "../../components/Popover";
import { setContentTemplateDisplay } from "../../content-templates";
import { RelatedEditorContext, relatedEditorUrl } from "../../related-editor";
import { useApp, usePost, type AppServices } from "../../services";
import { postFormats } from "../../post-formats";
import {
  CheckboxControl,
  PopoverHeader,
  RadioControl,
  SelectControl,
  TextControl,
  ToggleGroupControl,
} from "../controls/controls";
import { DateTimePicker } from "./DateTimePicker";
import { TemplateAssignmentDialog } from "./TemplateAssignmentDialog";
import { TemplateCreateDialog } from "./TemplateCreateDialog";
import { useUi } from "../../ui";
import { useEditorState } from "../../../ui/store";
import {
  STATUS_INFO,
  STATUS_ORDER,
  cleanForSlug,
  decodeSlug,
  fromZoned,
  is12Hour,
  permalinkPreview,
  safeZone,
  scheduleLabel,
  statusLabel,
  zonedParts,
} from "./format";
import "./post.css";

/** 弹出层离侧栏的距离（同 WP 的 offset 36）。 */
const OFFSET = 36;

export interface PostRowProps {
  readonly label: string;
  /** 按钮上的文字。 */
  readonly value: string;
  /** 值按钮的可访问名称，与 WordPress 参考中的操作名称一致。 */
  readonly accessibleLabel?: string | undefined;
  /** 按钮文字前的小图标（状态那一行）。 */
  readonly icon?: string | undefined;
  /** 弹出层的标题。 */
  readonly title: string;
  /** 弹出层标题行右边的动作（发布那一行的「现在」）。 */
  readonly actions?: ((close: () => void) => ComponentChildren) | undefined;
  readonly width?: number | undefined;
  readonly disabled?: boolean | undefined;
  readonly children: (close: () => void, trigger: HTMLButtonElement | null) => ComponentChildren;
}

/** 一行：标签 + 值按钮 + 弹出层。 */
export function PostRow({
  label,
  value,
  accessibleLabel,
  icon,
  title,
  actions,
  width = 320,
  disabled,
  children,
}: PostRowProps) {
  const [open, setOpen] = useState(false);
  const host = useRef<HTMLDivElement>(null);
  const trigger = () => host.current?.querySelector<HTMLButtonElement>(".npe-post-row__control > button") ?? null;
  const close = () => {
    setOpen(false);
    trigger()?.focus();
  };
  return (
    <div class="npe-post-row" ref={host}>
      <span class="npe-post-row__label">{label}</span>
      <div class="npe-post-row__control">
        <Button
          variant="tertiary"
          size="compact"
          label={accessibleLabel}
          icon={icon}
          iconSize={24}
          aria-expanded={open}
          disabled={disabled}
          onClick={() => setOpen((value) => !value)}
        >
          {value}
        </Button>
        {open && (
          <Popover
            anchor={host.current}
            placement="left-start"
            offset={OFFSET}
            onClose={close}
            width={width}
            role="dialog"
            label={title}
          >
            <div class="npe-sb-popover-body">
              <PopoverHeader title={title} onClose={close} actions={actions?.(close)} />
              {children(close, trigger())}
            </div>
          </Popover>
        )}
      </div>
    </div>
  );
}

/** 一天的毫秒数。 */
const DAY = 86400000;

/** 状态与可见性。 */
export function StatusRow() {
  const app = useApp();
  usePost(app.post);
  const post = app.post.current();
  const info = STATUS_INFO[post.status];
  const canPublish = app.data.can.publish;
  const sticky = app.data.type.supports.includes("sticky");
  const options = STATUS_ORDER.filter(
    (status) => canPublish || status === "draft" || status === "pending",
  ).map((status) => ({
    value: status,
    label: STATUS_INFO[status]?.label ?? status,
    description: STATUS_INFO[status]?.description,
  }));
  /** 换状态：计划要有将来的时间，发布要把将来的时间清掉，私密与密码互斥。 */
  const pick = (status: string) => {
    if (status === "scheduled") {
      const at = post.publishedAt ? Date.parse(post.publishedAt) : Number.NaN;
      const future = Number.isFinite(at) && at > Date.now();
      app.post.edit({
        status,
        ...(future ? {} : { publishedAt: new Date(Date.now() + DAY).toISOString() }),
      });
      return;
    }
    if (status === "published") {
      const at = post.publishedAt ? Date.parse(post.publishedAt) : Number.NaN;
      app.post.edit({
        status,
        ...(Number.isFinite(at) && at > Date.now() ? { publishedAt: null } : {}),
      });
      return;
    }
    if (status === "private") {
      app.post.edit({ status, password: null });
      return;
    }
    app.post.edit({ status });
  };
  return (
    <PostRow
      label={__("Rows.Status")}
      value={statusLabel(post.status)}
      accessibleLabel={sprintf(__("Rows.ChangeStatus"), statusLabel(post.status))}
      icon={info?.icon ?? "drafts"}
      title={__("Rows.StatusVisibility")}
    >
      {() => (
        <>
          <RadioControl
            label={__("Rows.Status")}
            options={options}
            selected={post.status}
            onChange={pick}
            class="npe-post-status__options"
          />
          {canPublish && (
            <div class="npe-post-status__section">
              <CheckboxControl
                label={__("Format.PasswordProtected")}
                help={__("Rows.OnlyVisibleToThoseWhoKnowThePassword")}
                checked={post.password !== null}
                onChange={(checked) =>
                  app.post.edit(
                    checked
                      ? {
                          password: "",
                          ...(post.status === "private" ? { status: "published" } : {}),
                        }
                      : { password: null },
                  )
                }
              />
              {post.password !== null && (
                <TextControl
                  class="npe-post-status__password"
                  label={__("Rows.Password")}
                  value={post.password}
                  placeholder={__("Rows.UseASecurePassword")}
                  onChange={(password) => app.post.edit({ password })}
                />
              )}
            </div>
          )}
          {sticky && (
            <div class="npe-post-status__section">
              <CheckboxControl
                label={__("Rows.Sticky")}
                help={__("Rows.StickThisPostToTheTopOfTheBlog")}
                checked={post.sticky}
                onChange={(checked) => app.post.edit({ sticky: checked })}
              />
            </div>
          )}
        </>
      )}
    </PostRow>
  );
}

/** 发布时间。 */
export function ScheduleRow() {
  const app = useApp();
  usePost(app.post);
  const [reset, setReset] = useState(0);
  const post = app.post.current();
  const zone = safeZone(app.data.site.timeZone);
  const parts = zonedParts(post.publishedAt ? new Date(post.publishedAt) : new Date(), zone);
  return (
    <PostRow
      label={__("Content.Publish")}
      value={scheduleLabel(post.publishedAt, zone)}
      accessibleLabel={sprintf(__("Rows.ChangeDate"), scheduleLabel(post.publishedAt, zone))}
      title={__("Content.Publish")}
      actions={() => (
        <Button
          variant="tertiary"
          size="small"
          disabled={post.publishedAt === null}
          onClick={() => {
            app.post.edit({ publishedAt: null });
            setReset((value) => value + 1);
          }}
        >
          {__("Rows.Now")}
        </Button>
      )}
    >
      {() => (
        <DateTimePicker
          key={reset}
          value={parts}
          weekStart={app.data.site.weekStart}
          twelveHour={is12Hour(app.data.site.timeFormat)}
          onChange={(next) => app.post.edit({ publishedAt: fromZoned(next, zone).toISOString() })}
        />
      )}
    </PostRow>
  );
}

/** 与内容存储在标题无法生成别名时采用的缺省值一致。 */
const UNTITLED_SLUG = "untitled";

/** 别名（固定链接的最后一段）。 */
export function SlugRow() {
  const app = useApp();
  usePost(app.post);
  const post = app.post.current();
  const [sample, setSample] = useState<{ title: string; slug: string } | null>(null);
  const { title } = post;
  const savedSlug = app.post.get().record.slug;
  const explicitSlug = decodeSlug(post.slug || savedSlug);
  const sampleUrl = app.data.urls.samplePermalink;
  useEffect(() => {
    if (explicitSlug || !sampleUrl) return;
    const controller = new AbortController();
    const timer = window.setTimeout(async () => {
      const body = new URLSearchParams({ type: app.data.type.name, title });
      if (!title.trim()) body.set("slug", UNTITLED_SLUG);
      try {
        const response = await fetch(sampleUrl, {
          method: "POST",
          body,
          headers: { [app.context.csrf.header]: app.context.csrf.token },
          signal: controller.signal,
        });
        if (!response.ok) return;
        const result = (await response.json()) as { slug: string };
        if (!controller.signal.aborted) setSample({ title, slug: result.slug || UNTITLED_SLUG });
      } catch {
        // 离线时仍显示标题预览，保存时由服务端生成最终别名。
      }
    }, 250);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, [app, explicitSlug, sampleUrl, title]);
  const slug =
    explicitSlug ||
    (sample?.title === title && sample.slug) ||
    cleanForSlug(title) ||
    UNTITLED_SLUG;
  const link = permalinkPreview(app.data.permalink, slug);
  return (
    <PostRow
      label={__("Rows.Slug")}
      value={slug}
      accessibleLabel={sprintf(__("Rows.ChangeLink"), slug)}
      title={__("Rows.Slug")}
    >
      {() => (
        <>
          <p class="npe-sb-help npe-post-slug__help">
            {__("Rows.CustomizeTheLastPartOfThePermalink")}
          </p>
          <SlugInput slug={slug} />
          {link && (
            <p class="npe-post-slug__link">
              {__("Rows.Permalink")}
              <br />
              <a href={link} target="_blank" rel="noopener">
                {link}
              </a>
            </p>
          )}
        </>
      )}
    </PostRow>
  );
}

/** 打开输入框只展示建议值；实际输入后才写入自定义别名。 */
function SlugInput({ slug }: { readonly slug: string }) {
  const app = useApp();
  const [input, setInput] = useState<string | null>(null);
  return (
    <TextControl
      label={__("Rows.Slug")}
      hideLabel
      value={input ?? slug}
      onChange={(value) => {
        setInput(value);
        app.post.edit({ slug: value });
      }}
      onBlur={(value) => {
        if (input !== null) app.post.edit({ slug: cleanForSlug(value) });
        setInput(null);
      }}
    />
  );
}

/** 作者。 */
export function AuthorRow() {
  const app = useApp();
  usePost(app.post);
  const post = app.post.current();
  const authors = app.data.authors;
  const current = authors.find((author) => author.id === post.authorId);
  const name = current?.name ?? __("Rows.NotSpecified");
  if (!app.data.can.editOthers || authors.length === 0) {
    return (
      <div class="npe-post-row">
        <span class="npe-post-row__label">{__("Rows.Author")}</span>
        <span class="npe-post-row__control">{name}</span>
      </div>
    );
  }
  return (
    <PostRow
      label={__("Rows.Author")}
      value={name}
      accessibleLabel={sprintf(__("Rows.ChangeAuthor"), name)}
      title={__("Rows.Author")}
    >
      {() => (
        <SelectControl
          label={__("Rows.Author")}
          hideLabel
          value={post.authorId === null ? "" : String(post.authorId)}
          options={authors.map((author) => ({ value: String(author.id), label: author.name }))}
          onChange={(value) => app.post.edit({ authorId: value === "" ? null : Number(value) })}
        />
      )}
    </PostRow>
  );
}

/** 模板。 */
export function TemplateRow() {
  const app = useApp();
  usePost(app.post);
  const ui = useUi(app.ui);
  const [choosing, setChoosing] = useState(false);
  const [creating, setCreating] = useState(false);
  const openEditor = useContext(RelatedEditorContext);
  const createTrigger = useRef<HTMLElement | null>(null);
  const post = app.post.current();
  const templates = app.data.templates;
  const value = post.template ?? "default";
  const current = templates.find((template) => template.value === value);
  const snapshot = ui.contentTemplate;
  const editUrl = openEditor && relatedEditorUrl(snapshot?.editUrl);
  const label = snapshot?.title ?? current?.label ?? (value === "default" ? __("ContentList.DefaultTemplate") : value);
  const select = (next: string) => {
    if (next !== value) app.post.edit({ template: next === "default" ? null : next });
  };
  return <>
    <PostRow
      label={__("Rows.Templates")}
      value={label}
      accessibleLabel={sprintf(__("Rows.TemplateOptions"), label)}
      title={__("Rows.Templates")}
    >
      {(close, trigger) => snapshot ? <>
        <MenuContent onClose={close} groups={[{ items: [
          {
            id: "edit-template", label: __("TemplateEditorPage.EditTemplate"),
            ...(editUrl && trigger ? { onSelect: () => openEditor?.(editUrl, trigger) }
              : { href: snapshot.editUrl, target: "_blank" }),
          },
          {
            id: "change-template", label: __("Rows.ChangeTemplate"),
            disabled: !snapshot.canChange,
            accessibleWhenDisabled: true,
            onSelect: () => setChoosing(true),
          },
          ...(snapshot.canAssign && value !== "default" ? [{
            id: "default-template", label: __("Rows.UseDefaultTemplate"), onSelect: () => select("default"),
          }] : []),
          ...(snapshot.canAssign && openEditor ? [{
            id: "create-template", label: __("Rows.CreateNewTemplate"), onSelect: () => {
              createTrigger.current = trigger;
              setCreating(true);
            },
          }] : []),
        ] }]} />
        <CheckboxControl label={__("Rows.ShowTemplate")} checked={ui.showContentTemplate}
          onChange={checked => {
            setContentTemplateDisplay(app, checked);
            close();
          }} />
      </> : <>
          {app.data.canUseContentTemplate && <p class="np-help" role="status">
            {snapshot === undefined ? __("ThemeDesign.PreviewLoading") : __("ThemeDesign.PreviewUnavailable")}
          </p>}
          {templates.length > 0 && !app.data.postsPage && (!app.data.canUseContentTemplate || snapshot === null) && <SelectControl
            label={__("Rows.Templates")}
            hideLabel
            value={value}
            options={templates}
            onChange={select}
          />}
      </>}
    </PostRow>
    {choosing && post.id !== null && <TemplateAssignmentDialog id={post.id} template={post.template}
      onClose={() => setChoosing(false)} onSelect={value => { select(value); setChoosing(false); }} />}
    {creating && post.id !== null && <TemplateCreateDialog id={post.id} onClose={() => setCreating(false)}
      onCreated={created => {
        select(created.slug);
        setCreating(false);
        if (createTrigger.current) openEditor?.(created.editUrl, createTrigger.current);
        app.announce(__("Rows.TemplateCreated"));
      }} />}
  </>;
}

/** 讨论（评论开不开）。 */
export function DiscussionRow() {
  const app = useApp();
  usePost(app.post);
  const post = app.post.current();
  return (
    <PostRow
      label={__("Rows.Discussion")}
      value={post.commentsOpen ? __("Rows.Open") : __("Rows.Closed")}
      accessibleLabel={sprintf(
        __("Rows.ChangeDiscussionSettings"),
        post.commentsOpen ? __("Rows.Open") : __("Rows.Closed"),
      )}
      title={__("Rows.Discussion")}
    >
      {() => (
        <ToggleGroupControl
          label={__("Rows.Comment")}
          hideLabel={false}
          isBlock
          value={post.commentsOpen ? "open" : "closed"}
          options={[
            { value: "open", label: __("Rows.Open") },
            { value: "closed", label: __("Rows.Closed") },
          ]}
          onChange={(value) => app.post.edit({ commentsOpen: value === "open" })}
        />
      )}
    </PostRow>
  );
}

/** 文章形式：改动留在本地，选择之后仍保持弹层打开。 */
export function PostFormatRow() {
  const app = useApp();
  usePost(app.post);
  useEditorState(app.store);
  const post = app.post.current();
  const supported = app.data.type.postFormats ?? [];
  const formats = postFormats();
  if (app.data.region || app.data.type.name !== "post" || !supported.length) return null;
  const options = formats.filter(
    (format) =>
      format.value === "standard" ||
      supported.includes(format.value) ||
      format.value === post.format ||
      format.value === app.post.get().record.format,
  );
  const value = formats.find((format) => format.value === post.format)?.label ?? post.format;
  const disabled = !app.store.canvas.view.editable;
  return (
    <PostRow
      label={__("Rows.PostFormat")}
      value={value}
      accessibleLabel={sprintf(__("Rows.ChangePostFormat"), value)}
      title={__("Rows.PostFormat")}
      width={280}
      disabled={disabled}
    >
      {() => (
        <RadioControl
          class="npe-post-format__options"
          label={__("Rows.PostFormat")}
          options={options.map((option) => ({ ...option, disabled }))}
          selected={post.format}
          onChange={(format) => {
            if (app.store.canvas.view.editable && format !== post.format) app.post.edit({ format });
          }}
        />
      )}
    </PostRow>
  );
}

/** 父级（层级类型）。 */
export function ParentRow() {
  const app = useApp();
  usePost(app.post);
  const post = app.post.current();
  const parents = app.data.parents ?? [];
  const current = parents.find((parent) => parent.id === post.parentId);
  return (
    <PostRow
      label={__("Rows.Parent")}
      value={current?.title ?? __("Rows.NoParent")}
      title={__("Rows.Parent")}
    >
      {() => (
        <SelectControl
          label={__("Rows.Parent")}
          hideLabel
          value={post.parentId === null ? "" : String(post.parentId)}
          options={[
            { value: "", label: __("Rows.NoParent") },
            ...parents.map((parent) => ({
              value: String(parent.id),
              label: `${" ".repeat(parent.depth * 3)}${parent.title}`,
            })),
          ]}
          onChange={(value) => app.post.edit({ parentId: value === "" ? null : Number(value) })}
        />
      )}
    </PostRow>
  );
}

/** 排序。 */
export function OrderRow() {
  const app = useApp();
  usePost(app.post);
  const post = app.post.current();
  return (
    <PostRow
      label={__("Rows.Order")}
      value={String(post.sortOrder)}
      title={__("Rows.Order")}
      width={248}
    >
      {() => (
        <TextControl
          label={__("Rows.Order")}
          hideLabel
          type="number"
          value={String(post.sortOrder)}
          onChange={(value) => app.post.edit({ sortOrder: Number(value) || 0 })}
          help={__("Rows.LowerNumbersAppearFirst")}
        />
      )}
    </PostRow>
  );
}

/** 同 WP PrivatePostLastRevision：至少两条正式修订才显示计数入口。 */
function RevisionsRow() {
  const app = useApp();
  const open = useContext(OpenVisualRevisions);
  usePost(app.post);
  const post = app.post.current();
  const url = app.data.urls.revisions;
  if (
    !app.data.type.supports.includes("revisions") ||
    !url ||
    post.id === null ||
    post.revisionCount < 2
  )
    return null;
  return (
    <div class="npe-post-row npe-post-revisions">
      <span class="npe-post-row__label">{__("Rows.Revisions")}</span>
      <div class="npe-post-row__control">
        <Button
          variant="tertiary"
          size="compact"
          onClick={open}
          disabled={Boolean(app.post.get().saving)}
          aria-label={sprintf(__("Rows.OpenRevisionsScreenCountRevisions"), post.revisionCount)}
        >
          {String(post.revisionCount)}
        </Button>
      </div>
    </div>
  );
}

/** 这个类型支持的那几行（按 WP 的顺序）。 */
export function PostRows({ app }: { readonly app: AppServices }) {
  const { inactivePanels } = useUi(app.ui);
  const { record } = usePost(app.post);
  const supports = app.data.type.supports;
  return (
    <div class="npe-post-rows">
      <StatusRow />
      <ScheduleRow />
      {app.data.permalink && <SlugRow />}
      {supports.includes("author") && <AuthorRow />}
      {(app.data.canUseContentTemplate || (app.data.templates.length > 0 && !app.data.postsPage)) && <TemplateRow />}
      {supports.includes("comments") && !inactivePanels.includes("discussion-panel") && <DiscussionRow />}
      <RevisionsRow />
      <PostFormatRow />
      {app.data.type.name === "pattern" && record.id !== null && (
        <div class="npe-post-row">
          <span class="npe-post-row__label">{__("PatternWorkspace.SyncStatus")}</span>
          <span class="npe-post-row__control">{record.fields.sync_status === "unsynced" ? __("PatternsPanel.NotSynced") : __("PatternsPanel.Synced")}</span>
        </div>
      )}
      {supports.includes("hierarchy") && (app.data.parents?.length ?? 0) > 0 && <ParentRow />}
      {supports.includes("ordering") && <OrderRow />}
    </div>
  );
}

/**
 * 可见性（同 WP 的 PostVisibility：公开 / 私密 / 密码保护）：发布前检查里用。
 * 映射到我们的状态与密码——私密 = status private，密码保护 = 有 password。
 */
export function VisibilityControl() {
  const app = useApp();
  usePost(app.post);
  const post = app.post.current();
  const value =
    post.status === "private" ? "private" : post.password !== null ? "password" : "public";
  const pick = (next: string) => {
    if (next === "private") {
      app.post.edit({ status: "private", password: null });
      return;
    }
    if (next === "password") {
      app.post.edit({
        password: post.password ?? "",
        ...(post.status === "private" ? { status: "published" } : {}),
      });
      return;
    }
    app.post.edit({
      password: null,
      ...(post.status === "private" ? { status: "published" } : {}),
    });
  };
  return (
    <>
      <RadioControl
        label={__("Rows.Visibility")}
        options={[
          {
            value: "public",
            label: __("Format.Public"),
            description: __("Format.VisibleToEveryone"),
          },
          {
            value: "private",
            label: __("Format.Private"),
            description: __("Format.OnlyVisibleToSiteAdminsAndEditors"),
          },
          {
            value: "password",
            label: __("Format.PasswordProtected"),
            description: __("Rows.OnlyVisibleToThoseWhoKnowThePassword"),
          },
        ]}
        selected={value}
        onChange={pick}
      />
      {value === "password" && (
        <TextControl
          class="npe-post-status__password"
          label={__("Rows.Password")}
          value={post.password ?? ""}
          placeholder={__("Rows.UseASecurePassword")}
          onChange={(password) => app.post.edit({ password })}
        />
      )}
    </>
  );
}

/** 状态那一行的小图标（发布面板的摘要也用）。 */
export function StatusIcon({ status }: { readonly status: string }) {
  return <WpIcon name={STATUS_INFO[status]?.icon ?? "drafts"} size={20} />;
}

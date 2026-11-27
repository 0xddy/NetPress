/**
 * 发布面板（照 WordPress 的 PostPublishPanel），盖住整个设置栏、从右边滑入（.1s）：
 * 「发布前检查」——顶上「取消」「发布」两个按钮，下面「您准备好发布了吗？」、站点卡片、可见性与发布两个可折叠摘要、
 * （还没分类时）「建议：指派一个分类」，底下「总是显示发布前检查。」；
 * 「发布之后」——「{标题} 现已上线。」、文章地址加「复制」、「查看文章」「添加新文章」。
 */
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { isFuture, publish } from "../actions";
import { Button } from "../components/Button";
import { PanelBody } from "../components/PanelBody";
import { useApp, usePendingUploads, usePost } from "../services";
import { useUi } from "../ui";
import { CheckboxControl, PopoverHeader, TextControl } from "./controls/controls";
import { DocumentPanels } from "./DocumentPanels";
import { DateTimePicker } from "./post/DateTimePicker";
import {
  fromZoned,
  is12Hour,
  safeZone,
  scheduleLabel,
  visibilityLabel,
  zonedParts,
} from "./post/format";
import { VisibilityControl } from "./post/rows";
import { FlatTerms } from "./post/Taxonomies";
import { prePublishEnabled, setPrePublishEnabled } from "./publish";
import "./publish.css";
import { SiteChangesPanel } from "./SiteChangesPanel";

/** 完整的、能看懂的地址：相对路径补上站点地址，%xx 解回来；没有地址给 null。 */
export function absoluteUrl(siteUrl: string, url: string | null): string | null {
  if (!url) return null;
  const full = /^https?:\/\//.test(url) ? url : `${siteUrl.replace(/\/$/, "")}${url}`;
  try {
    return decodeURI(full);
  } catch {
    return full;
  }
}

/** 发布面板。 */
export function PublishPanel() {
  const { publishPanel } = useUi(useApp().ui);
  if (publishPanel === null) return null;
  return publishPanel === "save" ? <SiteChangesPanel /> : <PublicationSteps step={publishPanel} />;
}

/** 当前步骤内可按 Tab 到达的控件。 */
function tabStops(panel: HTMLDivElement) {
  return [
    ...panel.querySelectorAll<HTMLElement>(
      "button, a[href], input:not([type=hidden]), select, textarea, [tabindex]",
    ),
  ].filter(
    (element) =>
      element.tabIndex >= 0 &&
      !element.matches(':disabled, input[type="radio"]:not(:checked)') &&
      !element.closest("[inert], [hidden]") &&
      element.getClientRects().length > 0 &&
      getComputedStyle(element).visibility === "visible",
  );
}

/** 发布前后使用同一个容器，以保留打开面板前的焦点。 */
function PublicationSteps({ step }: { readonly step: "pre" | "post" }) {
  const app = useApp();
  const panel = useRef<HTMLDivElement>(null);
  const close = () => app.ui.set({ publishPanel: null });

  useLayoutEffect(() => {
    const current = panel.current!;
    const doc = current.ownerDocument;
    const scope = current.closest(".npe-app");
    const active = doc.activeElement;
    const opener =
      active instanceof HTMLElement && active.closest(".npe-app") === scope && !current.contains(active)
        ? active
        : null;
    return () => {
      // 紧凑布局在这次渲染结束后才解除顶栏的 inert。
      queueMicrotask(() => {
        if (
          current.isConnected ||
          !scope?.isConnected ||
          scope.closest("[inert]") ||
          app.ui.get().publishPanel !== null
        ) {
          return;
        }
        const focused = doc.activeElement;
        if (focused && focused !== doc.body && focused !== doc.documentElement) return;
        if (opener?.isConnected && opener.closest(".npe-app") === scope && !opener.closest("[inert]")) {
          opener.focus({ preventScroll: true });
          if (doc.activeElement === opener) return;
        }
        scope
          .querySelector<HTMLElement>(":scope > .npe-app__header:not([inert]) .npe-header__publish")
          ?.focus({ preventScroll: true });
      });
    };
  }, [app.ui]);

  useLayoutEffect(() => {
    const current = panel.current!;
    const first =
      current.querySelector<HTMLElement>(
        ".npe-publish-panel__header button:not(:disabled, [aria-disabled=true])",
      ) ?? tabStops(current).find((element) => !element.matches("[aria-disabled=true]"));
    (first ?? current).focus({ preventScroll: true });
  }, [step]);

  return (
    <div
      class={`npe-publish-panel is-${step}`}
      ref={panel}
      tabIndex={-1}
      onKeyDown={(event) => {
        if (event.defaultPrevented || event.isComposing) return;
        if (event.key === "Escape" && app.post.get().saving === null) {
          event.preventDefault();
          event.stopPropagation();
          close();
          return;
        }
        if (event.key !== "Tab" || event.altKey || event.ctrlKey || event.metaKey) return;
        const current = event.currentTarget;
        if (!current.closest(".npe-app")?.querySelector(":scope > .npe-app__header[inert]")) return;
        // WebKit 的默认 Tab 顺序可能跳过按钮和链接。
        event.preventDefault();
        const stops = tabStops(current);
        const index = stops.findIndex((element) => element === current.ownerDocument.activeElement);
        const next = event.shiftKey
          ? (stops[index - 1] ?? stops.at(-1))
          : (stops[index + 1] ?? stops[0]);
        (next ?? current).focus();
      }}
    >
      {step === "post" ? <PostPublish onClose={close} /> : <PrePublish onClose={close} />}
    </div>
  );
}

/** 「{标题} 现已上线。」 */
function PostPublish({ onClose }: { readonly onClose: () => void }) {
  const app = useApp();
  const post = usePost(app.post);
  const record = post.record;
  const label = app.data.type.label;
  const zone = safeZone(app.data.site.timeZone);
  const scheduled = record.status === "scheduled";
  // 地址做成完整的（REST 给的是路径）并把 %xx 解回来，复制的也是这一份（同 WP 的 safeDecodeURIComponent）
  const link = absoluteUrl(app.data.site.url, record.url);
  const [copied, setCopied] = useState(false);
  const address = useRef<HTMLDivElement>(null);
  const attempt = useRef(0);
  const timer = useRef<number | undefined>(undefined);
  useLayoutEffect(() => {
    setCopied(false);
    return () => {
      attempt.current++;
      window.clearTimeout(timer.current);
    };
  }, [link]);

  const copy = async () => {
    if (!link) return;
    const current = ++attempt.current;
    window.clearTimeout(timer.current);
    setCopied(false);
    let written = false;
    try {
      const clipboard = navigator.clipboard;
      if (clipboard?.writeText) {
        await clipboard.writeText(link);
        written = true;
      }
    } catch {
      // 浏览器拒绝访问时仍可手工复制。
    }
    if (current !== attempt.current || app.ui.get().publishPanel !== "post") return;
    if (!written) {
      const input = address.current?.querySelector("input");
      input?.focus();
      input?.select();
      return;
    }
    setCopied(true);
    timer.current = window.setTimeout(() => setCopied(false), 4000);
  };
  // translators: {0} 是文章标题链接，{1} 是计划上线时间。
  const message = scheduled
    ? sprintf(
        __("PublishPanel.ScheduledItWillGoLiveOn"),
        "{0}",
        scheduleLabel(record.publishedAt, zone),
      )
    : __("PublishPanel.IsNowLive");
  return (
    <>
      <div class="npe-publish-panel__header">
        <h2 class="npe-publish-panel__header-title">
          {scheduled ? __("PublishPanel.Scheduled") : __("PublishPanel.Published")}
        </h2>
        <Button
          size="compact"
          icon="close-small"
          label={__("PublishPanel.ClosePanel")}
          onClick={onClose}
        />
      </div>
      <div class="npe-publish-panel__published">
        {message.split(/(\{0\})/).map((part, index) =>
          part === "{0}" ? (
            link ? (
              <a key={index} href={link} target="_blank" rel="noopener">
                {record.title.trim() || __("PublishPanel.NoTitle")}
              </a>
            ) : (
              <strong key={index}>{record.title.trim() || __("PublishPanel.NoTitle")}</strong>
            )
          ) : (
            part
          ),
        )}
      </div>
      <div class="npe-publish-panel__content">
        <p class="npe-publish-panel__lead">
          <strong>{__("PublishPanel.WhatSNext")}</strong>
        </p>
        {link && (
          <div class="npe-publish-panel__address" ref={address}>
            <TextControl
              label={sprintf(__("PublishPanel.Address"), label)}
              value={link}
              readOnly
              onFocus={(event) => (event.currentTarget as HTMLInputElement).select()}
            />
            <Button variant="secondary" onClick={() => void copy()}>
              {copied ? __("PublishPanel.Copied") : __("PublishPanel.Copy")}
            </Button>
          </div>
        )}
        <div class="npe-publish-panel__buttons">
          {!scheduled && link && (
            <Button variant="primary" href={link} target="_blank">
              {sprintf(__("Actions.View"), label)}
              <WpIcon name="external" size={20} />
            </Button>
          )}
          <Button variant={scheduled ? "primary" : "secondary"} href={app.data.urls.new}>
            {sprintf(__("PublishPanel.AddNew"), label)}
          </Button>
        </div>
      </div>
    </>
  );
}

/** 「您准备好发布了吗？」 */
function PrePublish({ onClose }: { readonly onClose: () => void }) {
  const app = useApp();
  const post = usePost(app.post);
  const uploading = usePendingUploads(app.store.canvas);
  const [scheduleReset, setScheduleReset] = useState(0);
  const record = app.post.current();
  const zone = safeZone(app.data.site.timeZone);
  const label = app.data.type.label;
  const can = app.data.can.publish;
  const scheduling = isFuture(record.publishedAt);
  const busy = post.saving === "publish";
  const always = prePublishEnabled(app.ui);
  const action = !can
    ? __("PublishButton.SubmitForReview")
    : scheduling
      ? __("PublishPanel.Schedule")
      : __("Content.Publish");
  const title = !can
    ? __("PublishPanel.AreYouReadyToSubmitForReview")
    : scheduling
      ? __("PublishPanel.AreYouReadyToSchedule")
      : __("PublishPanel.AreYouReadyToPublish");
  const body = !can
    ? __("PublishPanel.YourContentWillBeReviewedAndPublishedOnceApproved")
    : scheduling
      ? sprintf(__("PublishPanel.YourWillBePublishedAtTheSpecifiedDateAndTime"), label)
      : __("PublishPanel.DoubleCheckYourSettingsBeforePublishing");
  // 尚未添加标签时，按参考站在发布前建议补充关键词。
  const suggestion = app.data.taxonomies.find(
    (taxonomy) => !taxonomy.hierarchical && (record.terms[taxonomy.name]?.length ?? 0) === 0,
  );
  return (
    <>
      <div class="npe-publish-panel__header">
        <div class="npe-publish-panel__header-cancel">
          <Button
            variant="secondary"
            size="compact"
            disabled={busy}
            accessibleWhenDisabled
            onClick={onClose}
          >
            {__("Common.Cancel")}
          </Button>
        </div>
        <div class="npe-publish-panel__header-publish">
          <Button
            variant="primary"
            size="compact"
            busy={busy}
            disabled={busy || uploading}
            accessibleWhenDisabled
            title={uploading ? __("Files.WaitForUploadsBeforeSaving") : undefined}
            onClick={() => void publish(app)}
          >
            {busy ? __("PublishButton.Saving") : uploading ? __("Files.Uploading") : action}
          </Button>
        </div>
      </div>
      <div class="npe-publish-panel__content">
        <div class="npe-publish-panel__prepublish">
          {uploading && <p role="status">{__("Files.WaitForUploadsBeforeSaving")}</p>}
          <div>
            <strong>{title}</strong>
          </div>
          <p>{body}</p>
          <div class="npe-site-card">
            <span class="npe-site-card__icon" aria-hidden="true">
              <WpIcon name="globe" size={36} />
            </span>
            <span class="npe-site-card__info">
              <span class="npe-site-card__name">
                {app.data.site.name || __("PublishPanel.NoTitle")}
              </span>
              <span class="npe-site-card__home">
                {app.data.site.url.replace(/^https?:\/\//, "")}
              </span>
            </span>
          </div>
        </div>
        {can && (
          <>
            <PanelBody
              initialOpen={false}
              title={sprintf(
                __("PublishPanel.Visibility"),
                visibilityLabel(record.status, record.password),
              )}
            >
              <VisibilityControl />
            </PanelBody>
            <PanelBody
              initialOpen={false}
              title={sprintf(__("PublishPanel.Publish"), scheduleLabel(record.publishedAt, zone))}
            >
              <div class="npe-publish-panel__schedule">
                <PopoverHeader
                  title={__("Content.Publish")}
                  actions={
                    <Button
                      variant="tertiary"
                      size="small"
                      onClick={() => {
                        app.post.edit({ publishedAt: null });
                        setScheduleReset((value) => value + 1);
                      }}
                    >
                      {__("Rows.Now")}
                    </Button>
                  }
                />
                <DateTimePicker
                  key={scheduleReset}
                  value={zonedParts(
                    record.publishedAt ? new Date(record.publishedAt) : new Date(),
                    zone,
                  )}
                  weekStart={app.data.site.weekStart}
                  twelveHour={is12Hour(app.data.site.timeFormat)}
                  onChange={(next) =>
                    app.post.edit({ publishedAt: fromZoned(next, zone).toISOString() })
                  }
                />
              </div>
            </PanelBody>
          </>
        )}
        {suggestion && (
          <PanelBody
            initialOpen={false}
            title={sprintf(__("PublishPanel.SuggestionAdd"), suggestion.label)}
          >
            <p class="npe-publish-panel__recommendation">
              {sprintf(
                __("PublishPanel.CanHelpUsersAndSearchEnginesNavigateYourSiteAnd"),
                suggestion.label,
                label,
              )}
            </p>
            <FlatTerms taxonomy={suggestion} />
          </PanelBody>
        )}
        <DocumentPanels prePublish />
      </div>
      <div class="npe-publish-panel__footer">
        <CheckboxControl
          label={__("PublishPanel.AlwaysShowPrePublishChecks")}
          checked={always}
          onChange={(checked) => {
            setPrePublishEnabled(checked, app.ui);
          }}
        />
      </div>
    </>
  );
}

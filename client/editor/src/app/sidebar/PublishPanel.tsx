/**
 * 发布面板（照 WordPress 的 PostPublishPanel），盖住整个设置栏、从右边滑入（.1s）：
 * 「发布前检查」——顶上「取消」「发布」两个按钮，下面「您准备好发布了吗？」、站点卡片、可见性与发布两个可折叠摘要、
 * （还没分类时）「建议：指派一个分类」，底下「总是显示发布前检查。」；
 * 「发布之后」——「{标题} 现已上线。」、文章地址加「复制」、「查看文章」「添加新文章」。
 */
import { useEffect, useRef, useState } from "preact/hooks";
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { isFuture, publish } from "../actions";
import { Button } from "../components/Button";
import { PanelBody } from "../components/PanelBody";
import { useApp, usePost } from "../services";
import { useUi } from "../ui";
import { CheckboxControl, TextControl } from "./controls/controls";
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
  const ui = useUi(useApp().ui);
  return ui.publishPanel === "post" ? <PostPublish /> : <PrePublish />;
}

/** 「{标题} 现已上线。」 */
function PostPublish() {
  const app = useApp();
  const post = usePost(app.post);
  const record = post.record;
  const label = app.data.type.label;
  const zone = safeZone(app.data.site.timeZone);
  const scheduled = record.status === "scheduled";
  // 地址做成完整的（REST 给的是路径）并把 %xx 解回来，复制的也是这一份（同 WP 的 safeDecodeURIComponent）
  const link = absoluteUrl(app.data.site.url, record.url);
  const [copied, setCopied] = useState(false);
  const timer = useRef<number | undefined>(undefined);
  useEffect(() => () => window.clearTimeout(timer.current), []);
  const copy = () => {
    if (!link) return;
    void navigator.clipboard?.writeText(link);
    setCopied(true);
    window.clearTimeout(timer.current);
    timer.current = window.setTimeout(() => setCopied(false), 4000);
  };
  // translators: {0} 是文章标题链接，{1} 是计划上线时间。
  const message = scheduled
    ? sprintf(__("{0} 已计划。将在 {1} 上线。"), "{0}", scheduleLabel(record.publishedAt, zone))
    : __("{0} 现已上线。");
  return (
    <div class="npe-publish-panel is-post">
      <div class="npe-publish-panel__header">
        <h2 class="npe-publish-panel__header-title">{scheduled ? __("已计划") : __("已发布")}</h2>
        <Button
          size="compact"
          icon="close-small"
          label={__("关闭面板")}
          onClick={() => app.ui.set({ publishPanel: null })}
        />
      </div>
      <div class="npe-publish-panel__published">
        {message.split(/(\{0\})/).map((part, index) =>
          part === "{0}" ? (
            link ? (
              <a key={index} href={link} target="_blank" rel="noopener">
                {record.title.trim() || __("（无标题）")}
              </a>
            ) : (
              <strong key={index}>{record.title.trim() || __("（无标题）")}</strong>
            )
          ) : (
            part
          ),
        )}
      </div>
      <div class="npe-publish-panel__content">
        <p class="npe-publish-panel__lead">
          <strong>{__("下一步是什么？")}</strong>
        </p>
        {link && (
          <div class="npe-publish-panel__address">
            <TextControl
              label={sprintf(__("{0}地址"), label)}
              value={link}
              readOnly
              onFocus={(event) => (event.currentTarget as HTMLInputElement).select()}
            />
            <Button variant="secondary" onClick={copy}>
              {copied ? __("已复制！") : __("复制")}
            </Button>
          </div>
        )}
        <div class="npe-publish-panel__buttons">
          {!scheduled && link && (
            <Button variant="primary" href={link} target="_blank">
              {sprintf(__("查看{0}"), label)}
              <WpIcon name="external" size={20} />
            </Button>
          )}
          <Button variant={scheduled ? "primary" : "secondary"} href={app.data.urls.new}>
            {sprintf(__("添加新{0}"), label)}
          </Button>
        </div>
      </div>
    </div>
  );
}

/** 「您准备好发布了吗？」 */
function PrePublish() {
  const app = useApp();
  const post = usePost(app.post);
  const record = app.post.current();
  const zone = safeZone(app.data.site.timeZone);
  const label = app.data.type.label;
  const can = app.data.can.publish;
  const scheduling = isFuture(record.publishedAt);
  const busy = post.saving === "publish";
  const [always, setAlways] = useState(prePublishEnabled());
  const action = !can ? __("提交审核") : scheduling ? __("计划") : __("发布");
  const title = !can
    ? __("您准备好提交审核了吗？")
    : scheduling
      ? __("您准备好计划了吗？")
      : __("您准备好发布了吗？");
  const body = !can
    ? __("您的内容将被审核，通过后发布。")
    : scheduling
      ? sprintf(__("您的{0}会在指定的日期与时间发布。"), label)
      : __("请在发布前再次检查您的设置。");
  // 尚未添加标签时，按参考站在发布前建议补充关键词。
  const suggestion = app.data.taxonomies.find(
    (taxonomy) => !taxonomy.hierarchical && (record.terms[taxonomy.name]?.length ?? 0) === 0,
  );
  return (
    <div class="npe-publish-panel is-pre">
      <div class="npe-publish-panel__header">
        <div class="npe-publish-panel__header-cancel">
          <Button
            variant="secondary"
            size="compact"
            disabled={busy}
            accessibleWhenDisabled
            onClick={() => app.ui.set({ publishPanel: null })}
          >
            {__("取消")}
          </Button>
        </div>
        <div class="npe-publish-panel__header-publish">
          <Button
            variant="primary"
            size="compact"
            busy={busy}
            disabled={busy}
            accessibleWhenDisabled
            onClick={() => void publish(app)}
          >
            {busy ? __("正在保存…") : action}
          </Button>
        </div>
      </div>
      <div class="npe-publish-panel__content">
        <div class="npe-publish-panel__prepublish">
          <div>
            <strong>{title}</strong>
          </div>
          <p>{body}</p>
          <div class="npe-site-card">
            <span class="npe-site-card__icon" aria-hidden="true">
              <WpIcon name="globe" size={36} />
            </span>
            <span class="npe-site-card__info">
              <span class="npe-site-card__name">{app.data.site.name || __("（无标题）")}</span>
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
              title={sprintf(__("可见性：{0}"), visibilityLabel(record.status, record.password))}
            >
              <VisibilityControl />
            </PanelBody>
            <PanelBody
              initialOpen={false}
              title={sprintf(__("发布：{0}"), scheduleLabel(record.publishedAt, zone))}
            >
              <DateTimePicker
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
            </PanelBody>
          </>
        )}
        {suggestion && (
          <PanelBody initialOpen={false} title={sprintf(__("推荐：添加{0}"), suggestion.label)}>
            <p class="npe-publish-panel__recommendation">
              {sprintf(
                __(
                  "{0}可以帮助用户和搜索引擎导航您的站点并找到内容。请添加几个关键词来描述您的{1}。",
                ),
                suggestion.label,
                label,
              )}
            </p>
            <FlatTerms taxonomy={suggestion} />
          </PanelBody>
        )}
      </div>
      <div class="npe-publish-panel__footer">
        <CheckboxControl
          label={__("总是显示发布前检查。")}
          checked={always}
          onChange={(checked) => {
            setAlways(checked);
            setPrePublishEnabled(checked);
          }}
        />
      </div>
    </div>
  );
}

/**
 * 媒体控件：属性里存媒体 ID，一行 npe-pick（缩略图 + 文件名 + 尺寸 + 选择 / 移除）。
 * 选择走后台的 window.npui.pickMedia（规范 P11）；编辑器单独跑（没有 npui）时退化成一个媒体 ID 输入框。
 */
import { useState } from "preact/hooks";
import { mediaPicker } from "../host.js";
import { __, sprintf } from "../i18n.js";
import { Icon } from "../ui/icon.js";
import { describedBy, FieldFrame } from "./FieldFrame.js";
import type { MediaControlProps, MediaValue } from "./types.js";

/** 媒体控件。 */
export function MediaControl(props: MediaControlProps) {
  const [error, setError] = useState<string | null>(null);
  const off = props.disabled === true;
  const picker = mediaPicker();
  const media = props.media;

  // 没有宿主的选择器：只能手填 ID
  if (!picker) {
    return (
      <FieldFrame id={props.id} label={props.label} help={props.help}>
        <input
          class="np-input np-input--sm npe-num"
          id={props.id}
          type="number"
          min={1}
          value={props.value === null ? "" : String(props.value)}
          disabled={off}
          aria-label={sprintf(__("MediaControl.MediaID"), props.label)}
          aria-describedby={describedBy(props.id, props.help)}
          onInput={(event) => {
            const text = event.currentTarget.value.trim();
            if (text.length === 0) {
              props.onChange(null);
              return;
            }
            const id = Number(text);
            if (Number.isFinite(id) && id > 0) props.onChange(Math.trunc(id));
          }}
        />
      </FieldFrame>
    );
  }

  const open = async () => {
    setError(null);
    const chosen = await picker({
      ...(props.mime !== undefined ? { mime: props.mime } : {}),
      ...(props.attachedTo !== undefined ? { attachedTo: props.attachedTo } : {}),
    });
    const first = chosen?.[0];
    if (!first) return;
    props.onChange(first.id);
    const value: MediaValue = {
      id: first.id,
      url: first.url,
      thumbUrl: first.thumbUrl,
      name: first.title !== undefined && first.title.length > 0 ? first.title : first.fileName,
      width: first.width,
      height: first.height,
      variants: first.variants,
      // 「附件显示设置」：宿主给了这一块才有（非图片没有）
      display:
        first.align !== undefined
          ? {
              align: first.align,
              link: first.link ?? "none",
              linkUrl: first.linkUrl ?? "",
              size: first.size ?? "full",
            }
          : undefined,
    };
    props.onPick?.(value);
  };

  const thumb = media?.thumbUrl ?? media?.url;
  const size =
    media?.width !== undefined && media.height !== undefined
      ? `${media.width} × ${media.height}`
      : null;

  return (
    <FieldFrame id={props.id} label={props.label} help={props.help} htmlFor={false} error={error}>
      <div class="npe-pick" id={props.id}>
        {thumb !== undefined && thumb.length > 0 ? (
          <img class="npe-pick__thumb" src={thumb} alt="" />
        ) : (
          <span class="npe-pick__icon">
            <Icon name="media" size={18} />
          </span>
        )}
        <span class="npe-pick__text">
          <span class="npe-pick__name">{name(props.value, media)}</span>
          {size !== null && <span class="npe-pick__meta">{size}</span>}
        </span>
        <button
          type="button"
          class="np-btn np-btn--sm"
          disabled={off}
          onClick={() => {
            open().catch(() => setError(__("MediaControl.CouldNotOpenThePicker")));
          }}
        >
          {props.value === null ? __("MediaControl.Select") : __("MediaControl.Replace")}
        </button>
        {props.value !== null && (
          <button
            type="button"
            class="np-btn np-btn--sm np-btn--ghost"
            disabled={off}
            onClick={() => props.onChange(null)}
          >
            {__("MediaControl.Remove")}
          </button>
        )}
      </div>
    </FieldFrame>
  );
}

/** 一行里显示的名字。 */
function name(value: number | null, media: MediaValue | undefined): string {
  if (value === null) return __("MediaControl.NoneSelected");
  if (media?.name !== undefined && media.name.length > 0) return media.name;
  return sprintf(__("MediaControl.Media"), value);
}

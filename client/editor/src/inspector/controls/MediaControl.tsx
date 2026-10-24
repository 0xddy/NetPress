/**
 * 媒体控件：属性里存媒体 ID，一行 npe-pick（缩略图 + 文件名 + 尺寸 + 选择 / 移除）。
 * 选择走后台的 window.npui.pickMedia（规范 P11）；编辑器单独跑（没有 npui）时退化成一个媒体 ID 输入框。
 */
import { useState } from "preact/hooks";
import { Icon } from "../../ui/icon";
import { describedBy, FieldFrame } from "./FieldFrame";
import type { MediaControlProps, MediaValue } from "./types";

/** npui 选择器交回来的一项（npui 的 MediaChoice，这里只声明用得到的字段）。 */
interface MediaChoice {
  readonly id: number;
  readonly url?: string | undefined;
  readonly thumbUrl?: string | undefined;
  readonly title?: string | undefined;
  readonly fileName?: string | undefined;
  readonly width?: number | undefined;
  readonly height?: number | undefined;
}

declare global {
  interface Window {
    /** 后台的 NP/UI 行为层；编辑器只用媒体选择器。 */
    npui?:
      | {
          readonly pickMedia?: (options?: {
            mime?: string | undefined;
            multiple?: boolean | undefined;
          }) => Promise<readonly MediaChoice[] | null>;
        }
      | undefined;
  }
}

/** 媒体控件。 */
export function MediaControl(props: MediaControlProps) {
  const [error, setError] = useState<string | null>(null);
  const off = props.disabled === true;
  const picker = typeof window === "undefined" ? undefined : window.npui?.pickMedia;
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
          aria-label={`${props.label}（媒体 ID）`}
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
    const chosen = await picker(props.mime !== undefined ? { mime: props.mime } : {});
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
            open().catch(() => setError("选择器打不开"));
          }}
        >
          {props.value === null ? "选择" : "更换"}
        </button>
        {props.value !== null && (
          <button
            type="button"
            class="np-btn np-btn--sm np-btn--ghost"
            disabled={off}
            onClick={() => props.onChange(null)}
          >
            移除
          </button>
        )}
      </div>
    </FieldFrame>
  );
}

/** 一行里显示的名字。 */
function name(value: number | null, media: MediaValue | undefined): string {
  if (value === null) return "没有选";
  if (media?.name !== undefined && media.name.length > 0) return media.name;
  return `媒体 #${value}`;
}

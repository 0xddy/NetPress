import { __, apiFetch } from "@netpress/editor-sdk";
import { useRef, useState } from "preact/hooks";
import { normalizeHref } from "../canvas/marks";
import type { SearchHit } from "../content-search";
import { Button } from "./components/Button";
import { Popover } from "./components/Popover";
import { useApp } from "./services";

/** 页面先按明确选择创建，菜单链接仍由导航工作区复核保存。 */
export function NavigationPageCreator({ anchor, query, cancel, attach }: {
  readonly anchor: HTMLElement;
  readonly query: string;
  readonly cancel: () => void;
  readonly attach: (href: string, page: SearchHit) => boolean;
}) {
  const { context } = useApp();
  const canPublish = context.user.capabilities.includes("content:page:publish");
  const [title, setTitle] = useState(() => {
    const text = query.trim();
    return normalizeHref(text) && (/^[#./]|^[a-z][a-z\d+.-]*:/i.test(text) || /\.[a-z]{2,}(?:[/?#]|$)/i.test(text)) ? "" : text;
  });
  const [publish, setPublish] = useState(canPublish);
  const [saved, setSaved] = useState<SearchHit | null>(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const writing = useRef(false);
  const close = () => { if (!writing.current) cancel(); };
  const submit = async (event: SubmitEvent) => {
    event.preventDefault();
    const label = title.trim();
    if (writing.current || !label) return;
    writing.current = true;
    setBusy(true);
    setError("");
    try {
      const page = saved ?? await apiFetch<SearchHit>(context, `${context.apiBase}/content/page`, {
        method: "POST", body: { title: label, status: publish && canPublish ? "published" : "draft" },
      });
      setSaved(page);
      const href = normalizeHref(page.url ?? "");
      if (!href || !attach(href, page)) setError(__("Navigation.PageCreatedLinkFailed"));
    } catch {
      setError(__("Navigation.PageCreationFailed"));
    } finally {
      writing.current = false;
      setBusy(false);
    }
  };
  return <Popover anchor={anchor} placement="bottom-start" role="dialog" label={__("Navigation.CreatePage")}
    width={350} class="npe-navigation-page-create" trapFocus onClose={close} onEscape={close}>
    <div class="npe-c-popover__header">
      <Button icon="chevron-left" size="small" onClick={close} disabled={busy}>{__("Navigation.Back")}</Button>
      <h2 class="npe-sb-visually-hidden">{__("Navigation.CreatePage")}</h2>
    </div>
    <form onSubmit={(event) => void submit(event)}>
      <p class="npe-sb-visually-hidden">{__("Navigation.CreatePageDescription")}</p>
      <label>
        {__("Decorations.Title")}
        <input type="text" value={title} maxLength={512} disabled={busy || !!saved}
          placeholder={__("Header.Untitled")} onInput={(event) => setTitle(event.currentTarget.value)} />
      </label>
      <label class="npe-navigation-page-create__publish">
        <input type="checkbox" checked={publish} disabled={!canPublish || busy || !!saved}
          onChange={(event) => setPublish(event.currentTarget.checked)} />
        {__("Content.Publish")}
      </label>
      <p class="npe-navigation-page-create__help">{__("Navigation.CreatePageDraftHelp")}</p>
      {error && <p role="alert">{error}</p>}
      <div class="npe-wlink__actions">
        <Button type="button" variant="tertiary" onClick={close} disabled={busy}>{__("Common.Cancel")}</Button>
        <Button type="submit" variant="primary" busy={busy} disabled={busy || !title.trim() || (!!saved && !saved.url)}>
          {saved ? __("Navigation.AddLink") : __("Navigation.CreatePage")}
        </Button>
      </div>
    </form>
  </Popover>;
}

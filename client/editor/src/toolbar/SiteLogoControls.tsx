/** Logo 的选择、替换和移除共用媒体服务，避免把全站图片写成文章属性。 */
import { __ } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "../app/components/Button";
import { Popover } from "../app/components/Popover";
import { useViewportMatch } from "../app/components/useViewportMatch";
import { changeSiteLogo, siteLogoHasResizableAlignment, siteLogoMediaUpdated, siteLogoResizeQuery } from "../canvas/site-logo";
import { useSiteIdentity } from "../site-identity";
import type { EditorStore } from "../ui/store";
import { ImageCropControl } from "./ImageCropControl";
import { ImageDuotoneControl } from "./ImageDuotoneControl";
import { ToolbarButton } from "./ToolbarParts";
import type { SegmentProps } from "./segments";
import "./ImageReplaceMenu.css";

export function SiteLogoSegment(props: SegmentProps) {
  const identity = useSiteIdentity(props.store.canvas.siteIdentity);
  const snapshot = identity?.get();
  const desktop = useViewportMatch(siteLogoResizeQuery);
  return <>{!props.contentOnly && <><ImageDuotoneControl props={props} />
    {desktop && siteLogoHasResizableAlignment(props.target.node) && <ImageCropControl props={props} source={{ id: snapshot?.logoId ?? 0, editable: snapshot?.editable === true }}
      sync={(id, source, saved) => (state, dispatch, view) => {
        if (identity?.get().logoId !== source.id) return false;
        return changeSiteLogo(identity, id, saved.id)(state, dispatch, view);
      }}
      onSaved={(saved) => props.store.canvas.events.dispatchEvent(new CustomEvent(siteLogoMediaUpdated, { detail: saved }))} />}</>}<SiteLogoMediaControl store={props.store} id={String(props.target.node.attrs.id)} toolbar /></>;
}

export function SiteLogoMediaControl({ store, id, toolbar = false }: {
  readonly store: EditorStore; readonly id: string; readonly toolbar?: boolean;
}) {
  const identity = useSiteIdentity(store.canvas.siteIdentity);
  const snapshot = identity?.get();
  const editable = store.canvas.view.editable && snapshot?.editable === true;
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [preview, setPreview] = useState<{ url: string; fileName: string } | null>(null);
  const host = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const alive = useRef(true);
  const current = useRef(id); current.current = id;
  const fileTarget = useRef(id);
  const logoId = snapshot?.logoId ?? 0;
  useLayoutEffect(() => { alive.current = true; return () => { alive.current = false; }; }, []);
  useLayoutEffect(() => { setOpen(false); setError(""); setBusy(false); }, [id]);
  useLayoutEffect(() => {
    let cancelled = false; setPreview(null);
    if (logoId) void store.media.get(logoId).then((item) => { if (!cancelled) setPreview(item); }).catch(() => {});
    return () => { cancelled = true; };
  }, [logoId, store.media]);
  const apply = (target: string, value: number) => {
    if (!store.canvas.view.editable) return;
    changeSiteLogo(identity, target, value)(store.canvas.view.state, store.canvas.view.dispatch, store.canvas.view);
  };
  const choose = async (target: string, file?: File) => {
    if (busy || !editable || (file ? !store.media.canUpload : !store.media.canPick)) return;
    const before = identity?.get().logoId;
    setBusy(true); setError("");
    if (file) setOpen(false);
    try {
      if (file && !file.type.startsWith("image/")) throw new Error(__("ImageReplace.Unavailable"));
      const item = file ? await store.media.upload(file) : (await store.media.pick({ mime: "image/" }))?.[0];
      if (store.canvas.view.isDestroyed || !item || before !== identity?.get().logoId) return;
      if (!item.mimeType.startsWith("image/")) throw new Error(__("ImageReplace.Unavailable"));
      apply(target, item.id);
      if (!file && alive.current && current.current === target) {
        setOpen(false);
        store.canvas.view.focus();
      }
    } catch (reason) {
      if (alive.current && current.current === target) { setError(reason instanceof Error ? reason.message : __("ImageReplace.Failed")); setOpen(true); }
    } finally { if (alive.current && current.current === target) setBusy(false); }
  };
  useLayoutEffect(() => {
    const changed = (event: Event) => {
      const item = (event as CustomEvent<{ id: number; url: string; fileName: string }>).detail;
      if (item.id === identity?.get().logoId) setPreview(item);
    };
    store.canvas.events.addEventListener(siteLogoMediaUpdated, changed);
    return () => store.canvas.events.removeEventListener(siteLogoMediaUpdated, changed);
  }, [identity, store.canvas.events]);
  const label = logoId ? __("ImageReplace.Replace") : __("SiteLogo.Choose");
  if (toolbar && !snapshot?.editable) return null;
  return <div class="npe-wbt__menu" ref={host}>
    {!toolbar && preview && <img src={preview.url} alt="" style={{ maxWidth: "100%", maxHeight: "150px", objectFit: "contain" }} />}
    {!toolbar && preview && <p>{preview.fileName}</p>}
    {snapshot?.editable && (toolbar ? <ToolbarButton label={label} disabled={!editable || busy} aria-haspopup="dialog" aria-expanded={open} onClick={() => setOpen(!open)}>{label}</ToolbarButton>
      : <Button disabled={!editable || busy} aria-haspopup="dialog" aria-expanded={open} onClick={() => setOpen(!open)}>{label}</Button>)}
    <input ref={input} type="file" accept="image/*" hidden onChange={(event) => {
      const file = event.currentTarget.files?.[0]; event.currentTarget.value = "";
      if (file) void choose(fileTarget.current, file);
    }} />
    {busy && <p role="status">{__("Chrome.Uploading")}</p>}
    {open && <Popover anchor={host.current?.querySelector("button") ?? null} label={label} role="dialog" width={332} trapFocus onClose={() => { if (!busy) setOpen(false); }} class="npe-image-replace">
      <div class="npe-image-replace__actions" role="menu" aria-label={label} onKeyDown={(event) => {
        if (!["ArrowDown", "ArrowUp", "Home", "End"].includes(event.key)) return;
        const buttons = [...event.currentTarget.querySelectorAll<HTMLButtonElement>("button:not(:disabled)")];
        if (!buttons.length) return;
        event.preventDefault(); event.stopPropagation();
        const at = buttons.indexOf(document.activeElement as HTMLButtonElement);
        buttons[event.key === "Home" ? 0 : event.key === "End" ? buttons.length - 1 : (at + (event.key === "ArrowDown" ? 1 : -1) + buttons.length) % buttons.length]?.focus();
      }}>
        {store.media.canPick && <Button role="menuitem" disabled={!editable} onClick={() => void choose(id)}>{__("ImageReplace.OpenLibrary")}</Button>}
        {store.media.canUpload && <Button role="menuitem" disabled={!editable} onClick={() => { fileTarget.current = id; input.current?.click(); }}>{__("ImageReplace.Upload")}</Button>}
        {!!logoId && <Button role="menuitem" disabled={!editable} onClick={() => { apply(id, 0); setOpen(false); }}>{__("MediaControl.Remove")}</Button>}
      </div>
      {error && <p role="alert">{error}</p>}
    </Popover>}
  </div>;
}

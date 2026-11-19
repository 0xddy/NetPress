/** Logo 媒体属于站点草稿；块内尺寸、同步偏好与公共历史在同一事务中更新。 */
import type { Node } from "prosemirror-model";
import type { Command, EditorState } from "prosemirror-state";
import { closeHistory } from "prosemirror-history";
import { FieldEdit } from "../bindings/field-edits";
import { bindingsOf } from "../bindings/service";
import type { SiteIdentityStore } from "../site-identity";
import { findById } from "../serialize/ids";
import { setBlockMarkup } from "./blocks";
import { blockEditingMode } from "./editing-mode";

export const siteLogoResizeQuery = "(min-width: 782px)";
export const siteLogoDefaultWidth = 120;
// 二〇二五沿用原版编辑器的 580px 基准与站点标志的 2.5 倍上限。
const siteLogoMaxWidth = 1450;

export function siteLogoWidthBounds(naturalWidth: number | undefined, naturalHeight: number | undefined) {
  if (!naturalWidth || !naturalHeight) return null;
  const ratio = naturalWidth / naturalHeight;
  return { ratio, min: Math.min(siteLogoMaxWidth, Math.ceil(20 * Math.max(1, ratio))), max: siteLogoMaxWidth };
}

export function siteLogoHasResizableAlignment(node: Node): boolean {
  return node.attrs.align !== "wide" && node.attrs.align !== "full";
}

export function siteLogoSizeEditable(state: EditorState, pos: number, node: Node): boolean {
  return siteLogoHasResizableAlignment(node) && blockEditingMode(state, pos) === "default" && !bindingsOf(node).width;
}

export function changeSiteLogo(store: SiteIdentityStore | undefined, id: string, logoId: number,
  initial = false): Command {
  return (state, dispatch, view) => {
    const target = findById(state.doc, id);
    const snapshot = store?.get();
    if (!target || target.node.type.name !== "core_site_logo" || !snapshot?.editable || view?.editable === false ||
      !Number.isInteger(logoId) || logoId < 0) return false;
    const attrs = target.node.attrs;
    const sync = attrs.shouldSyncIcon === true || initial && attrs.shouldSyncIcon == null && !snapshot.iconId;
    if (dispatch) {
      const tr = closeHistory(state.tr);
      if (snapshot.logoId !== logoId) tr.step(new FieldEdit("logoId", String(snapshot.logoId), String(logoId), "site"));
      if (sync && snapshot.iconId !== logoId) tr.step(new FieldEdit("iconId", String(snapshot.iconId), String(logoId), "site"));
      if (!logoId || initial && attrs.shouldSyncIcon == null)
        setBlockMarkup(tr, target.pos, { ...attrs, ...(!logoId ? { width: null } : {}),
          ...(initial && attrs.shouldSyncIcon == null ? { shouldSyncIcon: sync } : {}) });
      if (tr.steps.length) dispatch(tr);
    }
    return true;
  };
}

export function syncSiteLogoIcon(store: SiteIdentityStore | undefined, id: string, sync: boolean): Command {
  return (state, dispatch, view) => {
    const target = findById(state.doc, id);
    const snapshot = store?.get();
    if (!target || target.node.type.name !== "core_site_logo" || !snapshot?.editable || view?.editable === false) return false;
    if (dispatch) {
      const tr = setBlockMarkup(closeHistory(state.tr), target.pos, { ...target.node.attrs, shouldSyncIcon: sync });
      const after = sync ? snapshot.logoId : 0;
      if (after !== snapshot.iconId) tr.step(new FieldEdit("iconId", String(snapshot.iconId), String(after), "site"));
      dispatch(tr);
    }
    return true;
  };
}

/** 已编辑的附件用于刷新同一会话的预览，无需把地址写入文章。 */
export const siteLogoMediaUpdated = "npe:site-logo-media-updated";

/** Logo 媒体属于站点草稿；块内尺寸、同步偏好与公共历史在同一事务中更新。 */
import type { Command } from "prosemirror-state";
import { closeHistory } from "prosemirror-history";
import { FieldEdit } from "../bindings/field-edits";
import type { SiteIdentityStore } from "../site-identity";
import { findById } from "../serialize/ids";
import { setBlockMarkup } from "./blocks";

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

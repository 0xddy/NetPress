import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import type { Command } from "prosemirror-state";
import { bindingControl, stageBindingValue, type BindingControlHost } from "../bindings/control";
import { BEFORE_BODY_HISTORY } from "../bindings/field-edits";
import { bindingsOf } from "../bindings/service";
import type { MediaInfo } from "../media/service";
import { imageAspectRatio, imageDimension, imageFocalPoint } from "../schema/dimensions";
import { findById } from "../serialize/ids";
import { setBlockMarkup } from "./blocks";
import { safeAddress } from "./figure-html";

export const IMAGE_DIMENSION_NAMES = [
  "width",
  "height",
  "aspectRatio",
  "scale",
  "focalPoint",
] as const;

/** 尺寸补丁只作用于打开控件时的图片和绑定身份；成组更新不允许部分成功。 */
export function setImageDimensions(
  expected: Node,
  patch: Readonly<Record<string, unknown>>,
  separateHistory = false,
): Command {
  const id = String(expected.attrs.id);
  const signature = JSON.stringify(bindingsOf(expected));
  return (state, dispatch, view) => {
    const target = findById(state.doc, id);
    if (
      !target ||
      target.node.type.name !== "core_image" ||
      view?.editable === false ||
      target.node.attrs.lock?.editing === true ||
      target.node.attrs.templateLock === "contentOnly" ||
      JSON.stringify(bindingsOf(target.node)) !== signature
    )
      return false;
    const bindings = bindingsOf(target.node);
    const entries = Object.entries(patch);
    if (
      !entries.length ||
      !entries.every(
        ([name, value]) =>
          !bindings[name] &&
          IMAGE_DIMENSION_NAMES.some((key) => key === name) &&
          (value == null ||
            (name === "width" || name === "height"
              ? imageDimension(value) !== null
              : name === "aspectRatio"
                ? imageAspectRatio(value) !== null
                : name === "scale"
                  ? value === "cover" || value === "contain"
                  : imageFocalPoint(value) !== null)),
      )
    )
      return false;
    if (
      dispatch &&
      entries.some(
        ([name, value]) => JSON.stringify(target.node.attrs[name]) !== JSON.stringify(value),
      )
    ) {
      const tr = separateHistory ? closeHistory(state.tr) : state.tr;
      dispatch(setBlockMarkup(tr, target.pos, { ...target.node.attrs, ...patch }));
    }
    return true;
  };
}

/** 分辨率只改变地址和尺寸档；来源字段与正文分别撤销，原始绑定回退保持不变。 */
export function setImageResolution(
  expected: Node,
  item: MediaInfo,
  size: string,
  host?: BindingControlHost,
  resetSettings = false,
): Command {
  const id = String(expected.attrs.id);
  const signature = JSON.stringify(bindingsOf(expected));
  return (state, dispatch, view) => {
    const target = findById(state.doc, id);
    if (
      !target ||
      target.node.type.name !== "core_image" ||
      view?.editable === false ||
      host?.view.editable === false ||
      target.node.attrs.lock?.editing === true ||
      target.node.attrs.templateLock === "contentOnly" ||
      target.node.attrs.media !== item.id ||
      JSON.stringify(bindingsOf(target.node)) !== signature ||
      !["thumbnail", "medium", "large", "full"].includes(size)
    )
      return false;
    const { node, pos } = target;
    const bindings = bindingsOf(node);
    if (bindings.media || bindings.size || (resetSettings && bindings.lightbox)) return false;
    const url = size === "full" ? item.url : item.variants?.[size]?.url;
    if (!url || !safeAddress(url)) return false;
    const source =
      bindings.src && host
        ? bindingControl(host, node, () => findById(host.view.state.doc, id)?.pos, "src")
        : undefined;
    if (bindings.src && !source?.editable()) return false;
    const fields = closeHistory(state.tr);
    if (bindings.src && !stageBindingValue(fields, host?.bindingForm, source, url)) return false;
    if (dispatch) {
      const body = setBlockMarkup(closeHistory(state.tr), pos, {
        ...node.attrs,
        size,
        ...(resetSettings ? { lightbox: null } : {}),
        ...(!bindings.src ? { src: url } : {}),
      });
      if (!body.doc.eq(state.doc))
        dispatch(fields.steps.length ? body.setMeta(BEFORE_BODY_HISTORY, fields) : body);
      else if (fields.steps.length) dispatch(fields);
    }
    return true;
  };
}

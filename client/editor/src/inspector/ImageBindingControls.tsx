/** 图片媒体侧栏：读取绑定来源，重置操作保留来源与区块各自的撤销边界。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useRef } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import type { Command } from "prosemirror-state";
import { bindingControl, stageBindingValue } from "../bindings/control";
import { bindingsOf } from "../bindings/service";
import { findById } from "../serialize/ids";
import { blockTarget } from "../canvas/blocks";
import { resetImageMedia, type ImageMediaReset } from "../canvas/image-media";
import { setImageDecorative } from "../canvas/image-decorative";
import { imageSource } from "../schema/schema";
import { Button } from "../app/components/Button";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { useViewportMatch } from "../app/components/useViewportMatch";
import { ImageReplaceMenu } from "../toolbar/ImageReplaceMenu";
import type { SegmentProps } from "../toolbar/segments";
import "./ImageBindingControls.css";

export function ImageMediaControl({
  props,
  prefix,
  onChange,
}: {
  readonly props: Omit<SegmentProps, "openLink">;
  readonly prefix: string;
  readonly onChange: (patch: Readonly<Record<string, unknown>>) => void;
}) {
  const { canvas } = props.store;
  const mobile = useViewportMatch("(max-width: 781px)");
  const node = props.target.node;
  const id = String(node.attrs.id);
  const bindings = bindingsOf(node);
  const signature = JSON.stringify(bindings);
  const identity = JSON.stringify([id, signature]);
  const currentIdentity = useRef(identity);
  currentIdentity.current = identity;
  const source = (attribute: string) =>
    bindingControl(canvas, node, () => findById(canvas.view.state.doc, id)?.pos, attribute);
  const image = source("src");
  const alt = source("alt");
  const imageValue = bindings.src ? (image?.read() ?? "") : imageSource(node.attrs);
  const altValue = bindings.alt ? (alt?.read() ?? "") : String(node.attrs.alt ?? "");
  const decorative = node.attrs.isDecorative === true;
  const showImage = !bindings.media && (!bindings.src || !!image?.editable());
  const showDecorative = !bindings.isDecorative && (!bindings.alt || !!alt?.editable());
  const reset = (part: ImageMediaReset) => resetImageMedia(node, part, canvas);
  // 事件必须仍属于当前选中的同一绑定；复用的旧 DOM 和菜单不能跨区块写入。
  const isCurrent = () => {
    if (canvas.view.isDestroyed || currentIdentity.current !== identity) return false;
    const target = blockTarget(canvas.view.state);
    return (
      !!target &&
      target.node.attrs.id === node.attrs.id &&
      JSON.stringify(bindingsOf(target.node)) === signature
    );
  };
  const guarded =
    (command: Command): Command =>
    (state, dispatch, view) =>
      isCurrent() && command(state, dispatch, view);
  const altEditable =
    canvas.view.editable &&
    node.attrs.lock?.editing !== true &&
    node.attrs.templateLock !== "contentOnly" &&
    (!bindings.alt || !!alt?.editable());
  const fields = [
    ...(showImage
      ? [
          {
            part: "image" as const,
            label: __("Image.Image"),
            modified: !!(imageValue || node.attrs.media),
          },
        ]
      : []),
    ...(!decorative
      ? [{ part: "alt" as const, label: __("Common.AlternativeText"), modified: !!altValue }]
      : []),
    ...(showDecorative
      ? [{ part: "decorative" as const, label: __("Image.Decorative"), modified: decorative }]
      : []),
  ];
  const altId = `${prefix}-alt`;
  const decorativeId = `${prefix}-isDecorative`;
  const decorativeCommand = guarded(setImageDecorative(!decorative, canvas));
  return (
    <section class="npe-image-media" aria-label={__("ImageBinding.Media")}>
      <div class="npe-image-media__heading">
        <h2>{__("ImageBinding.Media")}</h2>
        <DropdownMenu
          key={identity}
          label={__("ImageBinding.MediaOptions")}
          icon="more-vertical"
          placement={mobile ? "bottom-end" : "left-start"}
          popoverProps={{ offset: mobile ? 13 : 259, class: "npe-image-media-menu", width: 240 }}
          toggleProps={{ size: "small" }}
          groups={[
            {
              label: __("ImageBinding.Media"),
              items: fields.map((field) => ({
                id: field.part,
                label: field.label,
                ariaLabel: field.modified ? `${__("Common.Reset")} ${field.label}` : undefined,
                accessibleWhenDisabled: true,
                checked: field.modified ? undefined : true,
                shortcut: field.modified ? __("Common.Reset") : undefined,
                disabled: !field.modified || !props.can(guarded(reset(field.part))),
                onSelect: () => props.run(guarded(reset(field.part))),
              })),
            },
            {
              items: [
                {
                  id: "reset-all",
                  label: __("ImageBinding.ResetAll"),
                  accessibleWhenDisabled: true,
                  disabled:
                    !fields.some((field) => field.modified) || !props.can(guarded(reset("all"))),
                  onSelect: () => props.run(guarded(reset("all"))),
                },
              ],
            },
          ]}
        />
      </div>
      <div class="npe-image-media__fields">
        {showImage && (
          <div
            class="npe-image-add-control npe-image-media-row"
            role="group"
            aria-label={__("Image.Image")}
          >
            <ImageReplaceMenu props={{ ...props, openLink: () => {} }} variant="sidebar" />
            {!!(imageValue || node.attrs.media) && (
              <Button
                icon="reset"
                label={__("Common.Reset")}
                disabled={!props.can(guarded(reset("image")))}
                onClick={() => props.run(guarded(reset("image")))}
              />
            )}
          </div>
        )}
        {!decorative && (
          <div class="npe-image-media__alt">
            <label class="npe-sb-label" for={altId}>
              {__("Common.AlternativeText")}
            </label>
            <textarea
              id={altId}
              class="np-textarea npe-ta"
              value={altValue}
              readOnly={!altEditable}
              aria-describedby={`${altId}-help`}
              onInput={(event) => {
                if (!isCurrent() || !altEditable) {
                  event.currentTarget.value = altValue;
                  return;
                }
                if (!bindings.alt) {
                  onChange({ alt: event.currentTarget.value });
                  return;
                }
                const tr = closeHistory(canvas.view.state.tr);
                if (!stageBindingValue(tr, canvas.bindingForm, alt, event.currentTarget.value)) {
                  event.currentTarget.value = alt?.read() ?? "";
                  return;
                }
                canvas.view.dispatch(tr);
              }}
            />
            <p class="npe-sb-help" id={`${altId}-help`}>
              <a
                href="https://www.w3.org/WAI/tutorials/images/decision-tree/"
                target="_blank"
                rel="noopener noreferrer"
                aria-label={`${__("ImageBinding.AltHelp")}${__("Snackbars.OpensInANewWindow")}`}
              >
                {__("ImageBinding.AltHelp")} <WpIcon name="external" size={12} />
              </a>
            </p>
          </div>
        )}
        {showDecorative && (
          <div class="npe-sb-checkbox">
            <div class="npe-sb-checkbox__field">
              <span class="npe-sb-checkbox__box">
                <input
                  id={decorativeId}
                  class="npe-sb-checkbox__input"
                  type="checkbox"
                  checked={decorative}
                  disabled={!props.can(decorativeCommand)}
                  aria-describedby={`${decorativeId}-help`}
                  onChange={() => props.run(decorativeCommand)}
                />
                {decorative && (
                  <span class="npe-sb-checkbox__check" aria-hidden="true">
                    <WpIcon name="check" size={20} />
                  </span>
                )}
              </span>
              <label class="npe-sb-checkbox__label" for={decorativeId}>
                {__("Image.Decorative")}
              </label>
            </div>
            <p class="npe-sb-help npe-sb-checkbox__help" id={`${decorativeId}-help`}>
              {__("Image.DecorativeHelp")}
            </p>
          </div>
        )}
      </div>
    </section>
  );
}

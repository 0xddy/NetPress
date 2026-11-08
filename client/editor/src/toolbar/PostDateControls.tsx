/** 日期工具栏：自定义日期写区块，文章日期写当前实体，查询模板不借用外层文章。 */
import { __ } from "@netpress/editor-sdk";
import { useContext, useLayoutEffect, useRef, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import type { Node } from "prosemirror-model";
import type { EditorState } from "prosemirror-state";
import { Button } from "../app/components/Button";
import { Popover } from "../app/components/Popover";
import { AppContext } from "../app/services";
import { PopoverHeader } from "../app/sidebar/controls/controls";
import { DateTimePicker } from "../app/sidebar/post/DateTimePicker";
import { fromZoned, is12Hour, safeZone, zonedParts } from "../app/sidebar/post/format";
import { panelBindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs, setBlockMarkup } from "../canvas/blocks";
import { isPatternInstance } from "../canvas/editing-mode";
import { queryContext } from "../canvas/query";
import { findById } from "../serialize/ids";
import type { SegmentProps } from "./segments";
import { ToolbarButton, ToolbarMenu } from "./ToolbarParts";

/** 不引用检查器，避免工具栏与检查器互相加载。 */
function dateSource(node: Node, props: SegmentProps): "custom" | "post" | null {
  const binding = panelBindingsOf(node, props.definition).datetime;
  if (binding) {
    return binding.source === "core/content" && binding.args?.key === "date" ? "post" : null;
  }
  if (node.attrs.datetime || isPatternInstance(props.store.state)) return "custom";
  return node.attrs.displayType === "modified" ? null : "post";
}

/** 结果模板即使暂时脱离查询容器，也不能改写编辑页的外层实体。 */
function currentPostContext(state: EditorState, pos: number): boolean {
  if (queryContext(state, pos)) return false;
  const resolved = state.doc.resolve(pos);
  for (let depth = 1; depth <= resolved.depth; depth++)
    if (resolved.node(depth).type.name === "core_post_template") return false;
  return true;
}

export function PostDateControls(props: SegmentProps) {
  const attrs = props.target.node.attrs;
  const alignments = [
    { value: "left", label: __("BlockTools.AlignTextLeft"), icon: "align-left" },
    { value: "center", label: __("BlockTools.AlignTextCenter"), icon: "align-center" },
    { value: "right", label: __("BlockTools.AlignTextRight"), icon: "align-right" },
  ];
  const writable = props.store.canvas.view.editable;
  return (
    <>
      {props.definition.attributes.textAlign && (
        <ToolbarMenu
          label={__("BlockTools.AlignText")}
          icon={alignments.find((item) => item.value === attrs.textAlign)?.icon ?? "align-left"}
          disabled={!writable || !props.can(setBlockAttrs({ textAlign: null }))}
          onClose={() => props.store.canvas.view.focus()}
          groups={[
            {
              items: alignments.map((item) => ({
                id: item.value,
                label: item.label,
                icon: item.icon,
                radio: true,
                checked: attrs.textAlign === item.value,
                onSelect: () =>
                  props.run(
                    setBlockAttrs({
                      textAlign: attrs.textAlign === item.value ? null : item.value,
                    }),
                  ),
              })),
            },
          ]}
        />
      )}
      <PostDatePicker key={attrs.id} {...props} />
    </>
  );
}

function PostDatePicker(props: SegmentProps) {
  const app = useContext(AppContext);
  const [, refresh] = useState(0);
  useLayoutEffect(() => app?.post.subscribe(() => refresh((value) => value + 1)), [app]);
  const { store } = props;
  const { view } = store.canvas;
  const id: unknown = props.target.node.attrs.id;
  const host = useRef<HTMLDivElement>(null);
  const [open, setOpen] = useState(false);
  const [reset, setReset] = useState(0);
  const source = dateSource(props.target.node, props);
  const allowed =
    view.editable &&
    typeof id === "string" &&
    source !== null &&
    (source === "custom" ||
      (!!app && !app.data.region && currentPostContext(view.state, props.target.pos)));
  useLayoutEffect(() => {
    if (!allowed) setOpen(false);
  }, [allowed]);

  const close = () => {
    setOpen(false);
    host.current?.querySelector("button")?.focus();
  };
  const change = (value: string | null) => {
    // 弹层存活期间重新检查稳定 ID、选区和来源，防止异步焦点切换后改到另一篇文章。
    if (
      !allowed ||
      typeof id !== "string" ||
      !view.editable ||
      blockTarget(view.state)?.node.attrs.id !== id
    )
      return;
    const found = findById(view.state.doc, id);
    if (!found || dateSource(found.node, props) !== source) return;
    if (source === "post") {
      if (!app || app.data.region || !currentPostContext(view.state, found.pos)) return;
      app.post.edit({ publishedAt: value });
    } else {
      if (!value) return;
      view.dispatch(
        setBlockMarkup(closeHistory(view.state.tr), found.pos, {
          ...found.node.attrs,
          datetime: value,
        }),
      );
    }
  };
  if (!allowed) return null;

  const post = app?.post.current();
  const raw =
    source === "custom" ? props.target.node.attrs.datetime : (post?.publishedAt ?? post?.createdAt);
  const at = typeof raw === "string" ? new Date(raw) : new Date();
  const zone = safeZone(app?.data.site.timeZone);
  const title = source === "custom" ? __("DateToolbar.Date") : __("DateToolbar.PublishDate");
  return (
    <div class="npe-wbt__menu" ref={host}>
      <ToolbarButton
        label={__("DateToolbar.ChangeDate")}
        icon="calendar"
        aria-haspopup="dialog"
        aria-expanded={open}
        onClick={() => setOpen(!open)}
      />
      {open && (
        <Popover
          anchor={host.current?.querySelector("button") ?? null}
          placement="bottom-start"
          onClose={close}
          width={320}
          role="dialog"
          label={title}
        >
          <div class="npe-sb-popover-body">
            <PopoverHeader
              title={title}
              onClose={close}
              actions={
                <Button
                  variant="tertiary"
                  size="small"
                  disabled={source === "post" && post?.publishedAt === null}
                  onClick={() => {
                    change(source === "post" ? null : new Date().toISOString());
                    setReset((value) => value + 1);
                  }}
                >
                  {__("Rows.Now")}
                </Button>
              }
            />
            <DateTimePicker
              key={reset}
              value={zonedParts(Number.isNaN(at.getTime()) ? new Date() : at, zone)}
              weekStart={app?.data.site.weekStart ?? 0}
              twelveHour={is12Hour(app?.data.site.timeFormat ?? "HH:mm")}
              onChange={(next) => {
                const value = fromZoned(next, zone);
                if (!Number.isNaN(value.getTime())) change(value.toISOString());
              }}
            />
          </div>
        </Popover>
      )}
    </div>
  );
}

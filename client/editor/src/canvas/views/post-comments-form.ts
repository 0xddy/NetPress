import { __, sprintf, previewKey } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import type { EditorView, NodeView } from "prosemirror-view";
import { FieldEdit } from "../../bindings/field-edits";
import { hasBindings } from "../../bindings/service";
import { RelatedDiscussions } from "../../related-discussions";
import { POST_DISCUSSION_CHANGED } from "../../post-discussion";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { blockOf, type Codec } from "../../serialize/json";
import { queryContext, queryContextItems, queryPreviewBlock } from "../query";
import { el, notice, selectOnMouseDown } from "./chrome";
import type { ViewContext } from "./types";
import "./post-comments-form.css";

/** 评论表单只读示意；启用评论只记文章讨论历史，不改变区块正文。 */
export class PostCommentsFormView implements NodeView {
  readonly dom = document.createElement("div");
  private queryState:
    | {
        contentType: string;
        commentsOpen: boolean;
        supportsComments: boolean;
        ownerKey?: string;
        sameOwner: boolean;
        editable: boolean;
      }
    | undefined;
  private queryKey = "";
  private queryFailed = false;
  private controller: AbortController | undefined;
  private readonly discussionEvents: EventTarget;
  private readonly unsubscribeRelated: (() => void) | undefined;
  private readonly unsubscribe: (() => void) | undefined;
  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly definition: BlockDefinition,
    private readonly context: ViewContext,
    private readonly codec: Codec,
  ) {
    this.dom.contentEditable = "false";
    this.dom.dataset.block = definition.name;
    selectOnMouseDown(this.dom, view, getPos);
    this.dom.addEventListener("submit", (event) => event.preventDefault());
    this.dom.addEventListener("click", (event) => {
      if (event.target instanceof Element && event.target.closest('a, input[type="submit"]'))
        event.preventDefault();
    });
    this.discussionEvents =
      (context.discussion ?? context.queryDiscussion)?.changes ?? context.events;
    this.discussionEvents.addEventListener(POST_DISCUSSION_CHANGED, this.paint);
    this.unsubscribe = context.plugins?.preview.subscribe?.(() => {
      this.queryKey = "";
      this.refresh();
    });
    this.unsubscribeRelated = context.relatedDiscussions?.subscribe(this.paint);
    this.refresh();
  }
  /** 循环的真实文章不等于编辑页文章；未取得独立 owner 时绝不修改外层讨论。 */
  private discussion() {
    if (!queryContext(this.view.state, this.getPos())) return this.context.discussion;
    return this.queryState?.sameOwner
      ? (this.context.discussion ?? this.context.queryDiscussion)
      : undefined;
  }
  private readonly enable = () => {
    if (!this.view.editable || hasBindings(this.node)) return;
    const related =
      this.queryState?.ownerKey && this.context.relatedDiscussions?.read(this.queryState.ownerKey);
    if (related) {
      if (
        !this.queryState?.editable ||
        !related.owner.editable ||
        !this.queryState.supportsComments ||
        related.commentsOpen
      )
        return;
      this.view.dispatch(
        closeHistory(this.view.state.tr).step(
          new FieldEdit(related.key, "closed", "open", "relatedDiscussion"),
        ),
      );
      this.view.dispatch(closeHistory(this.view.state.tr));
      return;
    }
    const discussion = this.discussion();
    if (
      !discussion ||
      (this.queryState?.sameOwner &&
        (!this.queryState.editable || !this.queryState.supportsComments))
    )
      return;
    const state = discussion.get();
    if (!state.supportsComments || state.commentsOpen) return;
    this.view.dispatch(
      closeHistory(this.view.state.tr).step(
        new FieldEdit("commentsOpen", "closed", "open", "discussion"),
      ),
    );
    this.view.dispatch(closeHistory(this.view.state.tr));
  };
  private readonly paint = () => {
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    const selected = this.dom.classList.contains("ProseMirror-selectednode");
    this.dom.className = [
      "np-block-post-comments-form",
      "np-post-comments-form",
      "wp-block-post-comments-form",
      "npe-post-comments-form",
      attrs.class,
      hasBindings(this.node) ? "npe-bound-block" : "",
      selected ? "ProseMirror-selectednode" : "",
    ]
      .filter(Boolean)
      .join(" ");
    this.dom.style.cssText = attrs.style ?? "";
    if (attrs.id) this.dom.id = attrs.id;
    else this.dom.removeAttribute("id");
    if (["left", "center", "right"].includes(String(this.node.attrs.textAlign)))
      this.dom.style.textAlign = this.node.attrs.textAlign;
    const id = `npe-comment-${String(this.node.attrs.id)}`;
    this.dom.setAttribute("aria-describedby", `${id}-description`);
    this.dom.replaceChildren();
    const query = queryContext(this.view.state, this.getPos());
    const related =
      this.queryState?.ownerKey && this.context.relatedDiscussions?.read(this.queryState.ownerKey);
    const outer = this.discussion()?.get();
    const state = query
      ? this.queryState?.sameOwner
        ? outer && {
            ...outer,
            supportsComments: outer.supportsComments && this.queryState.supportsComments,
          }
        : related
          ? { ...this.queryState!, commentsOpen: related.commentsOpen }
          : this.queryState
      : this.discussion()?.get();
    if (query && this.queryFailed) {
      this.paintError();
      return;
    }
    if (query && this.context.plugins && !state) {
      this.dom.append(el("div", "npe-preview", __("Embed.LoadingPreview")));
      this.dom.setAttribute("aria-busy", "true");
      return;
    }
    this.dom.removeAttribute("aria-busy");
    if (state && !state.supportsComments) {
      this.dom.append(
        notice({
          tone: "warning",
          text: sprintf(__("PostCommentsForm.NotEnabledForType"), state.contentType),
          actions: [],
        }),
      );
    } else if (state && !state.commentsOpen) {
      const warning = notice({
        tone: "warning",
        text: __("PostCommentsForm.NotEnabledForItem"),
        actions: [],
      });
      if (!query || this.queryState?.sameOwner || this.queryState?.ownerKey) {
        const button = el(
          "button",
          "np-btn np-btn--primary",
          __("PostCommentsForm.EnableComments"),
        );
        button.type = "button";
        button.disabled =
          !this.view.editable ||
          hasBindings(this.node) ||
          (!!query && !this.queryState?.editable) ||
          (!!related && !related.owner.editable);
        // 窄屏下点击后才更新讨论状态；按下时让画布保留焦点，防止按钮移动到指针之外。
        button.addEventListener("mousedown", (event) => event.preventDefault());
        button.addEventListener("click", this.enable);
        warning.append(button);
      }
      this.dom.append(warning);
    } else {
      const respond = el("div", "comment-respond");
      respond.append(el("h3", "comment-reply-title", __("PostCommentsForm.LeaveReply")));
      const form = el("form", "comment-form");
      form.noValidate = true;
      const row = el("p");
      const label = el("label", "", __("Rows.Comment"));
      label.htmlFor = id;
      const textarea = el("textarea");
      textarea.id = id;
      textarea.name = "comment";
      textarea.cols = 45;
      textarea.rows = 8;
      textarea.readOnly = true;
      row.append(label, textarea);
      const submitRow = el("p", "form-submit wp-block-button");
      const submit = el("input", "wp-block-button__link wp-element-button");
      submit.type = "submit";
      submit.name = "submit";
      submit.value = __("Comments.PostComment");
      submit.setAttribute("aria-disabled", "true");
      submitRow.append(submit);
      form.append(row, submitRow);
      respond.append(form);
      this.dom.append(respond);
    }
    const description = el(
      "span",
      "npe-post-comments-form__description",
      __("PostCommentsForm.DisabledInEditor"),
    );
    description.id = `${id}-description`;
    this.dom.append(description);
  };
  /** 只读取查询选中文章的临时标记；服务器运行时表单不进入编辑 DOM。 */
  private refresh() {
    const query = queryContext(this.view.state, this.getPos());
    const preview = this.context.plugins?.preview;
    if (!query || !preview) {
      this.controller?.abort();
      this.queryKey = "";
      this.queryFailed = false;
      this.queryState = undefined;
      this.paint();
      return;
    }
    const block = queryPreviewBlock(this.codec, query, blockOf(this.codec, this.node));
    const indexes: number[] = [];
    for (let current: typeof query | null = query; current; current = current.parent)
      indexes.push(current.index);
    const key = `${previewKey(block)}:${indexes.join(",")}`;
    if (key === this.queryKey) {
      this.paint();
      return;
    }
    this.queryKey = key;
    this.controller?.abort();
    const controller = (this.controller = new AbortController());
    this.queryState = undefined;
    this.queryFailed = false;
    this.paint();
    void preview.render(block, controller.signal).then(
      (result) => {
        if (controller.signal.aborted) return;
        const items = queryContextItems(result.html, query);
        const item = items[Math.min(query.index, items.length - 1)];
        const owner = item?.querySelector<HTMLElement>("[data-np-comment-owner]");
        if (
          !owner ||
          !["open", "closed"].includes(owner.dataset.npCommentsOpen ?? "") ||
          !["true", "false"].includes(owner.dataset.npCommentsSupported ?? "")
        ) {
          this.failed();
          return;
        }
        const idText = owner.dataset.npCommentOwner ?? "";
        const versionText = owner.dataset.npCommentVersion ?? "";
        const id = Number(idText),
          version = Number(versionText);
        const contentType = owner.dataset.npCommentType ?? "";
        const valid =
          /^[1-9]\d*$/.test(idText) &&
          Number.isSafeInteger(id) &&
          /^(0|[1-9]\d*)$/.test(versionText) &&
          Number.isSafeInteger(version) &&
          !!contentType;
        const editable =
          valid &&
          owner.dataset.npCommentEditable === "true" &&
          owner.dataset.npCommentsSupported === "true";
        const outer = (this.context.discussion ?? this.context.queryDiscussion)?.get();
        const sameOwner = valid && outer?.contentId === id && outer.contentType === contentType;
        let ownerKey: string | undefined;
        if (
          valid &&
          ["true", "false"].includes(owner.dataset.npCommentEditable ?? "") &&
          !sameOwner &&
          this.context.relatedDiscussions
        ) {
          const snapshot = {
            id,
            type: contentType,
            title: owner.dataset.npCommentTitle ?? "",
            version,
            editable,
            commentsOpen: owner.dataset.npCommentsOpen === "open",
          };
          this.context.relatedDiscussions.seed(snapshot);
          ownerKey = RelatedDiscussions.key(snapshot);
        }
        if (
          valid &&
          !sameOwner &&
          this.context.relatedDiscussions?.read(RelatedDiscussions.key({ id, type: contentType }))
        )
          ownerKey = RelatedDiscussions.key({ id, type: contentType });
        this.queryState = {
          ...(ownerKey ? { ownerKey } : {}),
          sameOwner,
          editable,
          contentType: owner.dataset.npCommentType ?? "",
          commentsOpen: owner.dataset.npCommentsOpen === "open",
          supportsComments: owner.dataset.npCommentsSupported === "true",
        };
        this.paint();
      },
      () => {
        if (!controller.signal.aborted) this.failed();
      },
    );
  }
  private failed() {
    this.queryFailed = true;
    this.paint();
  }
  private paintError() {
    this.dom.removeAttribute("aria-busy");
    const error = notice({
      tone: "error",
      text: __("Preview.PreviewFailed"),
      actions: [
        {
          label: __("Preview.Retry"),
          onClick: () => {
            this.queryKey = "";
            this.refresh();
          },
        },
      ],
    });
    this.dom.replaceChildren(error);
  }
  update(node: Node) {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    this.node = node;
    this.refresh();
    return true;
  }
  selectNode() {
    this.dom.classList.add("ProseMirror-selectednode");
    this.paint();
  }
  deselectNode() {
    this.dom.classList.remove("ProseMirror-selectednode");
    this.paint();
  }
  stopEvent() {
    return true;
  }
  ignoreMutation() {
    return true;
  }
  destroy() {
    this.discussionEvents.removeEventListener(POST_DISCUSSION_CHANGED, this.paint);
    this.unsubscribe?.();
    this.unsubscribeRelated?.();
    this.controller?.abort();
  }
}

/** 分隔符的额外 CSS 与全局样式确认；应用只交给暂存服务。 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { Modal } from "../app/components/Modal";
import { Button } from "../app/components/Button";
import {
  hasSeparatorChanges,
  separatorGlobals,
  type SeparatorReviewRow,
} from "../app/separator-global";
import { bindingsOf } from "../bindings/service";
import { blockCssDeclarations } from "../schema/block-css";
import type { EditorStore } from "../ui/store";
import { describedBy, FieldFrame } from "./controls";
import "./SeparatorAdvanced.css";

/** 无权限时不呈现可编辑 CSS，但说明已有内容的保存行为。 */
export function SeparatorCss({
  store,
  node,
  prefix,
  onChange,
}: {
  readonly store: EditorStore | undefined;
  readonly node: Node;
  readonly prefix: string;
  readonly onChange: (name: string, value: unknown) => void;
}) {
  const value = typeof node.attrs.customCss === "string" ? node.attrs.customCss : "";
  if (!store?.context?.user.capabilities.includes("html:unfiltered"))
    return value ? <p class="np-help">{__("Separator.CssRemovedOnSave")}</p> : null;
  const id = `${prefix}-custom-css`;
  const help = __("Separator.CssHelp");
  const error =
    value.trim() && blockCssDeclarations(value) === null
      ? value.length > 8192
        ? __("Separator.CssTooLong")
        : __("Separator.CssInvalid")
      : null;
  return (
    <FieldFrame id={id} label={__("Separator.AdditionalCss")} help={help} error={error}>
      <textarea
        id={id}
        class="np-input npe-separator-css"
        rows={4}
        value={value}
        disabled={!!bindingsOf(node).customCss}
        spellcheck={false}
        aria-describedby={describedBy(id, help, error)}
        aria-invalid={error ? true : undefined}
        onInput={(event) => onChange("customCss", event.currentTarget.value || null)}
      />
    </FieldFrame>
  );
}

/** 带半选状态的全选框，表头和表尾共用选择集。 */
function SelectAll({
  count,
  total,
  onChange,
  label,
}: {
  readonly count: number;
  readonly total: number;
  readonly onChange: () => void;
  readonly label: string;
}) {
  const input = useRef<HTMLInputElement>(null);
  useLayoutEffect(() => {
    if (input.current) input.current.indeterminate = count > 0 && count < total;
  }, [count, total]);
  return (
    <input
      ref={input}
      type="checkbox"
      aria-label={label}
      checked={total > 0 && count === total}
      disabled={!total}
      onChange={onChange}
    />
  );
}

/** 全局样式读取可重试，关闭弹层使未完成的读取失效。 */
export function SeparatorGlobal({
  store,
  node,
}: {
  readonly store: EditorStore;
  readonly node: Node;
}) {
  const [open, setOpen] = useState(false);
  const [loading, setLoading] = useState(false);
  const [rows, setRows] = useState<readonly SeparatorReviewRow[]>([]);
  const [selected, setSelected] = useState<ReadonlySet<string>>(new Set());
  const [error, setError] = useState<string | null>(null);
  const request = useRef(0);
  useLayoutEffect(
    () => () => {
      request.current++;
    },
    [],
  );
  const close = () => {
    request.current++;
    setOpen(false);
  };
  const review = async () => {
    const token = ++request.current;
    setOpen(true);
    setLoading(true);
    setError(null);
    try {
      const result = await separatorGlobals(store).review(node);
      if (token !== request.current) return;
      setRows(result);
      setSelected(new Set(result.map((row) => row.id)));
    } catch {
      if (token === request.current) setError(__("Separator.GlobalLoadError"));
    } finally {
      if (token === request.current) setLoading(false);
    }
  };
  if (!store.context?.user.capabilities.includes("site:themes")) return null;
  const toggle = (id: string) => {
    const next = new Set(selected);
    if (next.has(id)) next.delete(id);
    else next.add(id);
    setSelected(next);
  };
  const all = () =>
    setSelected(selected.size === rows.length ? new Set() : new Set(rows.map((row) => row.id)));
  const apply = () => {
    try {
      if (
        separatorGlobals(store).apply(
          String(node.attrs.id),
          rows.filter((row) => selected.has(row.id)),
        )
      )
        close();
      else setError(__("Separator.GlobalApplyError"));
    } catch {
      setError(__("Separator.GlobalApplyError"));
    }
  };
  const labels = {
    background: __("Separator.BackgroundColor"),
    gradient: __("Separator.Gradient"),
    margin: __("Separator.Margin"),
  };
  return (
    <div class="npe-separator-global">
      <span class="np-label">{__("Announce.Style")}</span>
      <Button
        variant="secondary"
        disabled={!hasSeparatorChanges(node)}
        onClick={() => void review()}
      >
        {__("Separator.ApplyGlobally")}
      </Button>
      <p class="np-help">{__("Separator.GlobalHelp")}</p>
      {open && (
        <Modal
          title={__("Separator.GlobalTitle")}
          class="npe-separator-global-dialog"
          onClose={close}
          size="large"
        >
          <p class="npe-separator-review-description">{__("Separator.GlobalDescription")}</p>
          {loading ? (
            <p role="status">{__("Separator.GlobalLoading")}</p>
          ) : (
            <>
              {error && (
                <div role="alert">
                  <p>{error}</p>
                  <Button variant="secondary" onClick={() => void review()}>
                    {__("Separator.Retry")}
                  </Button>
                </div>
              )}
              {!error && (
                <>
                  <div class="npe-separator-review-scroll">
                    <table class="npe-separator-review">
                      <colgroup>
                        <col class="npe-separator-review-check" />
                        <col class="npe-separator-review-name" />
                        <col class="npe-separator-review-current" />
                        <col />
                      </colgroup>
                      <thead>
                        <tr>
                          <th>
                            <SelectAll
                              count={selected.size}
                              total={rows.length}
                              onChange={all}
                              label={__("Separator.SelectAll")}
                            />
                          </th>
                          <th scope="col">{__("Announce.Style")}</th>
                          <th scope="col">{__("Separator.Current")}</th>
                          <th scope="col">{__("Separator.New")}</th>
                        </tr>
                      </thead>
                      <tbody>
                        {rows.map((row) => (
                          <tr key={row.id} class={selected.has(row.id) ? "is-selected" : ""}>
                            <td>
                              <input
                                type="checkbox"
                                checked={selected.has(row.id)}
                                aria-label={labels[row.id]}
                                onChange={() => toggle(row.id)}
                              />
                            </td>
                            <th scope="row">{labels[row.id]}</th>
                            <td>{row.current || "—"}</td>
                            <td>{row.next || "—"}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                  <div class="npe-separator-review-footer">
                    <label>
                      <SelectAll
                        count={selected.size}
                        total={rows.length}
                        onChange={all}
                        label={__("Separator.SelectAll")}
                      />
                      <span aria-live="polite">
                        {sprintf(__("Separator.SelectedCount"), String(selected.size))}
                      </span>
                    </label>
                    <Button
                      variant="primary"
                      size="compact"
                      disabled={!selected.size}
                      onClick={apply}
                    >
                      {__("Separator.Apply")}
                    </Button>
                  </div>
                </>
              )}
            </>
          )}
        </Modal>
      )}
    </div>
  );
}

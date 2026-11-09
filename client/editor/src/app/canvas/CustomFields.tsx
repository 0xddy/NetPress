/** 独立保存的原生字符串元数据；不触碰类型字段或正文草稿。 */
import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";
import { __ } from "@netpress/editor-sdk";
import { useApp, usePost } from "../services";
import { useUi } from "../ui";
import { Button } from "../components/Button";
import "./custom-fields.css";

interface FieldRow {
  readonly id: number;
  readonly name: string;
  readonly value: string;
}

/** 可折叠的自定义字段元框，逐行操作只提交元数据。 */
export function CustomFields() {
  const app = useApp();
  const ui = useUi(app.ui);
  const post = usePost(app.post);
  const enabled = ui.customFieldsEnabled && app.data.type.supports.includes("customFields") && Boolean(app.post.saveCustomFields);
  const { id, customFields } = post.record;
  const keysUrl = `${app.context.apiBase}/content/${encodeURIComponent(app.data.type.name)}/custom-field-keys${id === null ? "" : `?id=${id}`}`;
  const sequence = useRef(0);
  const [rows, setRows] = useState<readonly FieldRow[]>(() =>
    Object.entries(customFields ?? {})
      .filter(([name]) => !name.startsWith("_"))
      .flatMap(([name, values]) =>
        values.map((value) => ({ id: sequence.current++, name, value })),
      ),
  );
  const saved = useRef(rows);
  const [publicNames, setPublicNames] = useState<{ url: string; names: readonly string[] } | null>(null);
  const [newName, setNewName] = useState("");
  const [selectedName, setSelectedName] = useState("");
  const [enteringNewName, setEnteringNewName] = useState(false);
  const input = useRef<HTMLInputElement>(null);
  const select = useRef<HTMLSelectElement>(null);
  const focusName = useRef(false);
  const [value, setValue] = useState("");
  const [open, setOpen] = useState(true);
  const [busy, setBusy] = useState(false);
  const pending = useRef(false);
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState(false);
  useEffect(() => {
    if (!enabled) return;
    const controller = new AbortController();
    const load = async () => {
      try {
        const response = await fetch(keysUrl, { credentials: "same-origin", signal: controller.signal });
        if (!response.ok) return;
        const names: unknown = await response.json();
        if (!controller.signal.aborted && Array.isArray(names)) {
          setPublicNames({ url: keysUrl, names: names.filter((name): name is string => typeof name === "string") });
        }
      } catch {
        // 旧宿主或网络故障时仍可使用已保存的名称或直接输入。
      }
    };
    void load();
    return () => controller.abort();
  }, [enabled, keysUrl]);

  const names = [...new Set([
    ...Object.keys(customFields ?? {}),
    ...(publicNames?.url === keysUrl ? publicNames.names : []),
  ])].filter((name) => name.length > 0 && !name.startsWith("_") && !Object.hasOwn(post.record.fields, name)).sort();
  const showNewName = enteringNewName || names.length === 0;
  const selection = names.includes(selectedName) ? selectedName : "";
  useLayoutEffect(() => {
    if (!focusName.current) return;
    focusName.current = false;
    (showNewName ? input.current : select.current)?.focus();
  }, [showNewName]);

  if (!enabled) return null;
  const disabled = busy || Boolean(post.saving);
  const change = (id: number, patch: Partial<FieldRow>) =>
    setRows((current) => current.map((row) => (row.id === id ? { ...row, ...patch } : row)));
  const persist = async (row: FieldRow, action: "update" | "delete" | "add") => {
    if (pending.current || app.post.get().saving) return;
    // 与存储层的 String.Trim 对齐，保留字段名中的其他字符。
    const name = row.name.replace(/^[\p{Z}\t-\r\u0085]+|[\p{Z}\t-\r\u0085]+$/gu, "");
    if (action !== "delete" && (!name || name.startsWith("_"))) {
      setError(true);
      setMessage(__("CustomFields.InvalidName"));
      return;
    }
    const submitted = { ...row, name };
    const next =
      action === "add"
        ? [...saved.current, submitted]
        : action === "delete"
          ? saved.current.filter((item) => item.id !== row.id)
          : saved.current.map((item) => (item.id === row.id ? submitted : item));
    const fields: Record<string, string[]> = Object.create(null) as Record<string, string[]>;
    for (const item of next) (fields[item.name] ??= []).push(item.value);
    pending.current = true;
    setBusy(true);
    setMessage(null);
    try {
      const outcome = await app.post.saveCustomFields!(fields);
      if (!outcome.ok) {
        setError(true);
        setMessage(outcome.message ?? __("Post.SavingFailed"));
        return;
      }
      saved.current = next;
      if (action === "delete") setRows((current) => current.filter((item) => item.id !== row.id));
      if (action === "add") {
        setRows((current) => [...current, submitted]);
        setNewName("");
        setSelectedName("");
        setEnteringNewName(false);
        setValue("");
      }
      if (action === "update") {
        setRows((current) => current.map((item) => (item.id === row.id ? submitted : item)));
      }
      setError(false);
      setMessage(__("CustomFields.Saved"));
    } catch (cause) {
      setError(true);
      setMessage(cause instanceof Error ? cause.message : __("Post.SavingFailed"));
    } finally {
      pending.current = false;
      setBusy(false);
    }
  };
  return (
    <section class="npe-custom-fields" aria-label={__("CustomFields.Title")} aria-busy={busy}>
      <h2>
        <button
          type="button"
          class="npe-custom-fields__toggle"
          aria-expanded={open}
          aria-controls="npe-custom-fields-body"
          onClick={() => setOpen(!open)}
        >
          {__("CustomFields.Title")}
          <span aria-hidden="true">{open ? "⌃" : "⌄"}</span>
        </button>
      </h2>
      <div id="npe-custom-fields-body" hidden={!open}>
        <div class="npe-custom-fields__body">
          {message && <p role={error ? "alert" : "status"}>{message}</p>}
          {rows.length > 0 && (
            <table>
              <thead>
                <tr>
                  <th scope="col">{__("CustomFields.Name")}</th>
                  <th scope="col">{__("CustomFields.Value")}</th>
                </tr>
              </thead>
              <tbody>
                {rows.map((row) => (
                  <tr key={row.id}>
                    <td>
                      <label class="npe-sb-visually-hidden" for={`npe-custom-name-${row.id}`}>
                        {__("CustomFields.Name")}
                      </label>
                      <input
                        id={`npe-custom-name-${row.id}`}
                        value={row.name}
                        disabled={disabled}
                        onInput={(event) => change(row.id, { name: event.currentTarget.value })}
                      />
                      <div class="npe-custom-fields__actions">
                        <Button
                          variant="secondary"
                          disabled={disabled}
                          onClick={() => void persist(row, "update")}
                        >
                          {__("CustomFields.Update")}
                        </Button>
                        <Button
                          variant="link"
                          destructive
                          disabled={disabled}
                          onClick={() => void persist(row, "delete")}
                        >
                          {__("CustomFields.Delete")}
                        </Button>
                      </div>
                    </td>
                    <td>
                      <label class="npe-sb-visually-hidden" for={`npe-custom-value-${row.id}`}>
                        {__("CustomFields.Value")}
                      </label>
                      <textarea
                        id={`npe-custom-value-${row.id}`}
                        value={row.value}
                        disabled={disabled}
                        onInput={(event) => change(row.id, { value: event.currentTarget.value })}
                      />
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
          <h3>{__("CustomFields.AddNew")}</h3>
          <div class="npe-custom-fields__new">
            <div class="npe-custom-fields__new-name">
              <label for="npe-custom-field-name">{__("CustomFields.Name")}</label>
              {showNewName ? (
                <input
                  id="npe-custom-field-name"
                  ref={input}
                  aria-label={names.length ? __("CustomFields.NewName") : undefined}
                  value={newName}
                  disabled={disabled}
                  onFocus={() => setEnteringNewName(true)}
                  onInput={(event) => {
                    setEnteringNewName(true);
                    setNewName(event.currentTarget.value);
                  }}
                />
              ) : (
                <select
                  id="npe-custom-field-name"
                  ref={select}
                  value={selection}
                  disabled={disabled}
                  onChange={(event) => setSelectedName(event.currentTarget.value)}
                >
                  <option value="">{__("CustomFields.SelectName")}</option>
                  {names.map((name) => <option key={name} value={name}>{name}</option>)}
                </select>
              )}
              {names.length > 0 && (
                <Button
                  class="npe-custom-fields__name-toggle"
                  variant="secondary"
                  size="small"
                  disabled={disabled}
                  onClick={() => {
                    focusName.current = true;
                    setEnteringNewName(!showNewName);
                  }}
                >
                  {showNewName ? __("Common.Cancel") : __("CustomFields.EnterNew")}
                </Button>
              )}
            </div>
            <label>
              {__("CustomFields.Value")}
              <textarea
                value={value}
                disabled={disabled}
                onInput={(event) => setValue(event.currentTarget.value)}
              />
            </label>
          </div>
          <Button
            variant="secondary"
            disabled={disabled}
            onClick={() => void persist({ id: sequence.current++, name: showNewName ? newName : selection, value }, "add")}
          >
            {__("CustomFields.Add")}
          </Button>
          <p>{__("CustomFields.Help")}</p>
        </div>
      </div>
    </section>
  );
}

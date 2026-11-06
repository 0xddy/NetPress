/** 独立保存的原生字符串元数据；不触碰类型字段或正文草稿。 */
import { useRef, useState } from "preact/hooks";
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
  const sequence = useRef(0);
  const [rows, setRows] = useState<readonly FieldRow[]>(() =>
    Object.entries(app.post.current().customFields ?? {})
      .filter(([name]) => !name.startsWith("_"))
      .flatMap(([name, values]) =>
        values.map((value) => ({ id: sequence.current++, name, value })),
      ),
  );
  const saved = useRef(rows);
  const [name, setName] = useState("");
  const [value, setValue] = useState("");
  const [open, setOpen] = useState(true);
  const [busy, setBusy] = useState(false);
  const pending = useRef(false);
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState(false);
  if (
    !ui.customFieldsEnabled ||
    !app.data.type.supports.includes("customFields") ||
    !app.post.saveCustomFields
  )
    return null;
  const disabled = busy || Boolean(post.saving);
  const change = (id: number, patch: Partial<FieldRow>) =>
    setRows((current) => current.map((row) => (row.id === id ? { ...row, ...patch } : row)));
  const persist = async (row: FieldRow, action: "update" | "delete" | "add") => {
    if (pending.current || app.post.get().saving) return;
    if (action !== "delete" && (!row.name.trim() || row.name.trim().startsWith("_"))) {
      setError(true);
      setMessage(__("CustomFields.InvalidName"));
      return;
    }
    const next =
      action === "add"
        ? [...saved.current, row]
        : action === "delete"
          ? saved.current.filter((item) => item.id !== row.id)
          : saved.current.map((item) => (item.id === row.id ? row : item));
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
        setRows((current) => [...current, row]);
        setName("");
        setValue("");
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
            <label>
              {__("CustomFields.Name")}
              <input
                value={name}
                disabled={disabled}
                onInput={(event) => setName(event.currentTarget.value)}
              />
            </label>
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
            onClick={() => void persist({ id: sequence.current++, name, value }, "add")}
          >
            {__("CustomFields.Add")}
          </Button>
          <p>{__("CustomFields.Help")}</p>
        </div>
      </div>
    </section>
  );
}

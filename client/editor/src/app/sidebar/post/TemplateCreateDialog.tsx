import { __, apiFetch } from "@netpress/editor-sdk";
import { useRef, useState } from "preact/hooks";
import { Button } from "../../components/Button";
import { Modal } from "../../components/Modal";
import { useApp } from "../../services";
import { TextControl } from "../controls/controls";

interface CreatedTemplate {
  readonly slug: string;
  readonly editUrl: string;
}

export function TemplateCreateDialog({ id, onClose, onCreated }: {
  readonly id: number;
  readonly onClose: () => void;
  readonly onCreated: (template: CreatedTemplate) => void;
}) {
  const app = useApp();
  const saving = useRef(false);
  const [title, setTitle] = useState("");
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const submit = async (event: Event) => {
    event.preventDefault();
    if (saving.current) return;
    saving.current = true;
    setPending(true);
    setError(null);
    try {
      const type = app.data.type.name;
      const created = await apiFetch<CreatedTemplate>(app.context,
        `${app.context.apiBase}/admin/template-workbench/content/${type}/${id}/templates`, { body: { title } });
      if (app.post.current().id === id) onCreated(created);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : __("Rows.TemplateCreateFailed"));
    } finally {
      saving.current = false;
      setPending(false);
    }
  };
  return <Modal title={__("Rows.CreateCustomTemplate")} size="small" onClose={onClose} initialFocus="input" busy={pending}>
    <form class="npe-post-template-create" onSubmit={submit}>
      <TextControl label={__("Rows.TemplateName")} placeholder={__("Rows.CustomTemplateName")} value={title}
        onChange={setTitle} readOnly={pending} maxLength={120} help={__("Rows.TemplateNameHelp")} />
      {error && <p role="alert">{error}</p>}
      <div class="npe-post-template-create__actions">
        <Button disabled={pending} onClick={onClose}>{__("Common.Cancel")}</Button>
        <Button type="submit" variant="primary" disabled={pending} busy={pending}>{__("AccountPage.Create")}</Button>
      </div>
    </form>
  </Modal>;
}

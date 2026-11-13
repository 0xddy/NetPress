let returnFocus;
const selection = new Set();

export function mountTemplateActions(root, signal, visit) {
  const workspace = root.querySelector('[data-np-template-workspace]');
  const dialog = workspace?.querySelector('[data-template-action-dialog]');
  if (!dialog) return;

  const form = dialog.querySelector('form');
  const title = form.elements.title;
  const cancel = form.querySelector('[data-template-cancel]');
  const confirm = form.querySelector('[data-template-confirm]');
  const items = form.querySelector('[data-template-action-items]');
  const error = form.querySelector('[data-template-action-error]');
  const controls = () => [...workspace.querySelectorAll('[data-template-select]')];
  const selected = () => controls().filter(row => selection.has(row.dataset.templateId));
  let operation;
  let busy = false;

  function showItems(rows) {
    items.replaceChildren(...rows.map(row => {
      const item = document.createElement('li');
      item.textContent = row.name;
      return item;
    }));
  }

  function updateSelection() {
    const bulk = workspace.querySelector('[data-template-bulk]');
    if (!bulk) return;
    const entries = controls();
    for (const row of entries) row.checked = selection.has(row.dataset.templateId);
    const rows = entries.filter(row => row.checked);
    const count = bulk.querySelector('[data-template-selection-count]');
    count.textContent = rows.length ? count.dataset.templateSelectionCount.replace('{0}', new Intl.NumberFormat(document.documentElement.lang).format(rows.length)) : count.dataset.templateTotal;
    bulk.querySelector('[data-template-clear]').hidden = rows.length === 0;
    for (const button of bulk.querySelectorAll('[data-template-action]')) {
      button.hidden = !rows.some(row => row.dataset.templateSelect === button.dataset.templateAction);
    }
    for (const all of workspace.querySelectorAll('[data-template-select-all]')) {
      all.checked = rows.length > 0 && rows.length === entries.length;
      all.indeterminate = rows.length > 0 && !all.checked;
      all.setAttribute('aria-label', all.checked ? all.dataset.deselectLabel : all.dataset.selectLabel);
    }
  }

  function focusRow(path) {
    const row = path && workspace.querySelector(`[data-np-template-item="${CSS.escape(path)}"]`);
    const trigger = row?.closest('li,tr')?.querySelector('[aria-haspopup="menu"]');
    (trigger ?? workspace.querySelector('input[type="search"]'))?.focus({ preventScroll: true });
  }

  if (returnFocus) {
    const { path, message } = returnFocus;
    returnFocus = undefined;
    focusRow(path);
    if (message) window.npui?.toast({ tone: 'success', text: message });
  }
  updateSelection();
  document.addEventListener('np:content-replaced', updateSelection, { signal });
  signal.addEventListener('abort', () => {
    if (location.pathname !== '/admin/site-editor/templates' && location.pathname !== '/admin/site-editor/templates/') selection.clear();
  }, { once: true });

  workspace.addEventListener('change', ({ target }) => {
    if (target.matches('[data-template-select-all]')) {
      selection.clear();
      if (target.checked) for (const row of controls()) selection.add(row.dataset.templateId);
    } else if (target.matches('[data-template-select]')) {
      if (target.checked) selection.add(target.dataset.templateId);
      else selection.delete(target.dataset.templateId);
    } else return;
    updateSelection();
  }, { signal });

  workspace.addEventListener('click', event => {
    if (event.target.closest('[data-template-clear]')) {
      const rows = selected();
      selection.clear();
      updateSelection();
      rows[0]?.focus({ preventScroll: true });
      return;
    }
    const trigger = event.target.closest('[data-template-action]');
    if (!trigger || busy || dialog.open) return;
    const kind = trigger.dataset.templateAction;
    const controls = trigger.dataset.templatePath ? [trigger] : selected().filter(row => row.dataset.templateSelect === kind);
    if (!controls.length) return;
    const rows = controls.map(({ dataset }) => ({
      path: dataset.templatePath, name: dataset.templateName, origin: dataset.templateOrigin,
      entityVersion: { id: Number(dataset.templateId), version: Number(dataset.templateVersion) },
    }));
    const menu = trigger.closest('[popover]');
    const focus = menu ? workspace.querySelector(`[popovertarget="${CSS.escape(menu.id)}"]`) : trigger;
    if (menu?.matches(':popover-open')) menu.hidePopover();
    operation = { kind, rows, focus, saved: [] };
    const label = trigger.textContent.trim();
    form.querySelector('[data-template-action-heading]').textContent = label;
    form.querySelector('[data-template-title-field]').hidden = kind !== 'rename';
    form.querySelector('[data-template-reset-message]').hidden = kind !== 'reset';
    form.querySelector('[data-template-delete-message]').hidden = kind !== 'delete';
    title.disabled = kind !== 'rename';
    title.value = kind === 'rename' ? rows[0].name : '';
    items.hidden = kind === 'rename';
    showItems(rows);
    error.hidden = true;
    confirm.textContent = kind === 'rename' ? confirm.dataset.saveLabel : label;
    dialog.showModal();
    if (kind === 'rename') title.select();
    else cancel.focus();
  }, { signal });

  cancel.addEventListener('click', () => dialog.close(), { signal });
  dialog.addEventListener('cancel', event => {
    if (busy) event.preventDefault();
  }, { signal });
  dialog.addEventListener('close', () => {
    const finished = operation;
    operation = undefined;
    if (!finished?.saved.length) {
      finished?.focus?.focus({ preventScroll: true });
      return;
    }
    const url = new URL(location.href);
    const path = url.searchParams.get('selected');
    const selected = finished.saved.find(row => row.path === path);
    if (finished.kind === 'reset' && selected?.origin) url.searchParams.set('selected', selected.origin);
    else if (finished.kind === 'delete' && selected) url.searchParams.delete('selected');
    const first = finished.saved[0];
    for (const row of finished.saved) {
      if (finished.kind !== 'rename') selection.delete(String(row.entityVersion.id));
    }
    const message = finished.kind === 'reset' ? (finished.saved.length === 1
      ? dialog.dataset.resetOne.replace('{0}', () => first.name)
      : dialog.dataset.resetMany.replace('{0}', new Intl.NumberFormat(document.documentElement.lang).format(finished.saved.length))) : null;
    returnFocus = { path: finished.kind === 'reset' ? first.origin : finished.kind === 'rename' ? first.path : null, message };
    visit(url.href, true);
  }, { signal });

  form.addEventListener('submit', async event => {
    event.preventDefault();
    if (busy || !operation) return;
    const csrf = document.querySelector('meta[name="np-csrf"]');
    const { kind, rows, saved } = operation;
    const rename = kind === 'rename';
    busy = confirm.disabled = cancel.disabled = true;
    error.hidden = true;
    try {
      const results = await Promise.allSettled(rows.map(async ({ path, entityVersion }) => {
        const query = new URLSearchParams({ path });
        const response = await fetch(`/api/v1/admin/template-workbench/${rename ? 'title' : 'reset'}?${query}`, {
          method: rename ? 'PUT' : 'POST', signal,
          headers: { 'Content-Type': 'application/json', [csrf.dataset.header || 'X-CSRF-Token']: csrf.content },
          body: JSON.stringify({ entityVersion, ...(rename && { title: title.value }) }),
        });
        if (!response.ok) throw Error(response.status === 409 ? dialog.dataset.conflict : dialog.dataset.error);
      }));
      if (signal.aborted) return;
      saved.push(...rows.filter((_, index) => results[index].status === 'fulfilled'));
      const failures = rows.flatMap((row, index) => results[index].status === 'rejected' ? [{ row, result: results[index] }] : []);
      if (!failures.length) {
        dialog.close();
        return;
      }
      operation.rows = failures.map(({ row }) => row);
      showItems(operation.rows);
      error.textContent = failures.map(({ row, result }) => `${row.name} — ${result.reason.message}`).join('\n');
      error.hidden = false;
    } finally {
      busy = confirm.disabled = cancel.disabled = false;
    }
  }, { signal });
  updateSelection();
}

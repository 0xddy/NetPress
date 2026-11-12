let returnFocus;

const checkbox = '[data-pattern-select]';
const selectAll = '[data-pattern-select-all]';
const deleteAction = '[data-pattern-action="delete"]';

function readRow(control) {
  const { patternId, patternName, patternVersion } = control.dataset;
  return { id: patternId ?? control.value, name: patternName, version: patternVersion };
}

function canDelete({ id, version }) {
  return /^[1-9]\d*$/.test(id) && /^\d+$/.test(version);
}

export function mountPatternSelection(root, signal, visit) {
  const workspace = root.querySelector('[data-np-pattern-workspace]');
  if (!workspace) return;

  const choices = () => [...workspace.querySelectorAll(`${checkbox}:not(:disabled)`)];

  function updateSelection() {
    const available = choices();
    const selected = available.filter(input => input.checked);
    for (const all of workspace.querySelectorAll(selectAll)) {
      all.checked = selected.length > 0 && selected.length === available.length;
      all.indeterminate = selected.length > 0 && !all.checked;
      all.disabled = available.length === 0;
    }

    const bulk = workspace.querySelector('[data-pattern-bulk]');
    if (!bulk) return;
    bulk.hidden = available.length === 0;
    const hasSelection = selected.length > 0;
    bulk.querySelector('[data-pattern-total]').hidden = hasSelection;
    bulk.querySelector('[data-pattern-clear-selection]').hidden = !hasSelection;
    const count = bulk.querySelector('[data-pattern-selected-count]');
    count.hidden = !hasSelection;
    const label = count.dataset.patternSelectedCount.replace('{0}', selected.length);
    if (count.textContent !== label) count.textContent = label;

    const exportLink = bulk.querySelector('[data-pattern-export]');
    if (exportLink) {
      exportLink.hidden = !hasSelection;
      const query = new URLSearchParams();
      for (const id of new Set(selected.map(input => input.value))) query.append('id', id);
      exportLink.href = exportLink.dataset.patternExport + '?' + query;
      exportLink.download = '';
    }
    const remove = bulk.querySelector(deleteAction);
    if (remove) remove.hidden = !selected.some(input => canDelete(readRow(input)));
  }

  function focusRow(id) {
    const input = choices().find(control => control.value === id);
    (input ?? workspace.querySelector('input[type="search"]'))?.focus({ preventScroll: true });
  }

  if (returnFocus?.address === location.pathname + location.search) {
    focusRow(returnFocus.id);
    returnFocus = undefined;
  }

  workspace.addEventListener('change', ({ target }) => {
    if (target.matches(selectAll)) {
      for (const input of choices()) input.checked = target.checked;
    } else if (!target.matches(checkbox)) return;
    updateSelection();
  }, { signal });

  workspace.addEventListener('click', event => {
    if (!event.target.closest('[data-pattern-clear-selection]')) return;
    event.preventDefault();
    const selected = choices().filter(input => input.checked);
    for (const input of selected) input.checked = false;
    updateSelection();
    selected[0]?.focus({ preventScroll: true });
  }, { signal });

  const observer = new MutationObserver(updateSelection);
  observer.observe(workspace, { childList: true, subtree: true });
  signal.addEventListener('abort', () => observer.disconnect(), { once: true });
  updateSelection();

  const dialog = root.querySelector('[data-pattern-delete-dialog]');
  if (!dialog) return;
  const form = dialog.querySelector('form');
  const cancel = form.querySelector('[data-pattern-delete-cancel]');
  const confirm = form.querySelector('[data-pattern-delete-confirm]');
  const items = form.querySelector('[data-pattern-delete-items]');
  const error = form.querySelector('[data-pattern-delete-error]');
  let operation;
  let busy = false;

  function showItems(rows) {
    items.replaceChildren(...rows.map(row => {
      const item = document.createElement('li');
      item.textContent = row.name;
      return item;
    }));
  }

  workspace.addEventListener('click', event => {
    const trigger = event.target.closest(deleteAction);
    if (!trigger || busy || dialog.open) return;
    const controls = trigger.dataset.patternId ? [trigger] : choices().filter(input => input.checked);
    const rows = controls.map(readRow).filter(canDelete);
    if (!rows.length) return;
    event.preventDefault();

    const menu = trigger.closest('[popover]');
    const focus = menu ? workspace.querySelector(`[popovertarget="${CSS.escape(menu.id)}"]`) : trigger;
    if (menu?.matches(':popover-open')) menu.hidePopover();
    operation = { rows, focus, attempted: false, deleted: new Set() };
    showItems(rows);
    error.hidden = true;
    dialog.showModal();
    cancel.focus();
  }, { signal });

  cancel.addEventListener('click', () => dialog.close(), { signal });
  dialog.addEventListener('cancel', event => {
    if (busy) event.preventDefault();
  }, { signal });
  dialog.addEventListener('close', () => {
    const finished = operation;
    operation = undefined;
    if (!finished?.attempted) {
      if (finished?.focus?.isConnected) finished.focus.focus({ preventScroll: true });
      return;
    }

    const url = new URL(location.href);
    const name = url.searchParams.get('name');
    if (name?.startsWith('user/') && finished.deleted.has(name.slice('user/'.length))) {
      url.searchParams.delete('name');
    }
    const id = finished.rows[0]?.id ?? choices().find(input => !finished.deleted.has(input.value))?.value;
    returnFocus = { address: url.pathname + url.search, id };
    visit(url.href, true);
  }, { signal });

  form.addEventListener('submit', async event => {
    event.preventDefault();
    if (busy || !operation) return;
    const csrf = document.querySelector('meta[name="np-csrf"]');
    if (!csrf?.content) {
      error.textContent = dialog.dataset.error;
      error.hidden = false;
      return;
    }

    const current = operation;
    current.attempted = true;
    busy = confirm.disabled = cancel.disabled = true;
    error.hidden = true;
    try {
      const results = await Promise.allSettled(current.rows.map(async row => {
        const response = await fetch('/api/v1/content/pattern/' + row.id, {
          method: 'DELETE', signal,
          headers: { [csrf.dataset.header || 'X-CSRF-Token']: csrf.content, 'If-Match': `W/"${row.version}"` },
        }).catch(() => null);
        if (!response?.ok) {
          const message = [409, 412].includes(response?.status) ? dialog.dataset.conflict : dialog.dataset.error;
          throw new Error(message);
        }
        current.deleted.add(row.id);
      }));
      if (signal.aborted) return;
      const failed = current.rows.flatMap((row, index) => {
        const result = results[index];
        return result.status === 'rejected' ? [{ row, message: result.reason.message }] : [];
      });
      current.rows = failed.map(item => item.row);
      if (!failed.length) {
        dialog.close();
        return;
      }

      showItems(current.rows);
      error.textContent = failed.map(({ row, message }) => `${row.name} — ${message}`).join('\n');
      error.hidden = false;
    } finally {
      busy = confirm.disabled = cancel.disabled = false;
    }
  }, { signal });
}

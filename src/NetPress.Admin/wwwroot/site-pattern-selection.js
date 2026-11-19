let returnFocus;

const checkbox = '[data-pattern-select]';
const selectAll = '[data-pattern-select-all]';
const action = operation => `[data-pattern-action="${operation}"]`;

function notifyPatternDeleted(id) {
  if (typeof BroadcastChannel !== 'function') return;
  const channel = new BroadcastChannel('netpress:patterns:/api/v1');
  channel.postMessage(Number(id));
  channel.close();
}

function readRow(control) {
  const { patternId, patternName, patternVersion, partSlug, partOperation } = control.dataset;
  return { id: patternId ?? control.value, name: patternName, version: patternVersion, part: partSlug, operation: partOperation };
}

function canApply(operation, row) {
  return (row.part ? row.operation === operation : operation === 'delete') &&
    /^[1-9]\d*$/.test(row.id) && /^\d+$/.test(row.version);
}

async function submitAction(dialog, row, operation, csrf, signal) {
  const headers = { [csrf.dataset.header || 'X-CSRF-Token']: csrf.content };
  const url = row.part ? dialog.dataset.partActionUrl : '/api/v1/content/pattern/' + row.id;
  const options = { method: 'DELETE', headers, signal };
  if (row.part) {
    headers.Accept = 'application/json';
    options.method = 'POST';
    options.body = new URLSearchParams({ operation, slug: row.part, expectedId: row.id, expectedVersion: row.version });
  } else {
    headers['If-Match'] = `W/"${row.version}"`;
  }
  const response = await fetch(url, options).catch(() => null);
  if (!response?.ok) {
    const stale = [404, 409, 412].includes(response?.status);
    throw new Error(stale ? dialog.dataset.conflict : dialog.dataset.error);
  }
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
    const rows = selected.map(readRow);
    for (const button of bulk.querySelectorAll('button[data-pattern-action]')) {
      button.hidden = !rows.some(row => canApply(button.dataset.patternAction, row));
    }
  }

  function focusRow(id) {
    const input = choices().find(control => control.value === id);
    (input ?? workspace.querySelector('input[type="search"]'))?.focus({ preventScroll: true });
  }

  if (returnFocus?.address === location.pathname + location.search) {
    if (returnFocus.selected) {
      for (const input of choices()) input.checked = returnFocus.selected.has(input.value);
    }
    focusRow(returnFocus.id);
    if (returnFocus.message) window.npui?.toast({ tone: 'success', text: returnFocus.message });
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
  const heading = form.querySelector('h2');
  const resetMessage = form.querySelector('[data-pattern-reset-message]');
  let operation;
  let busy = false;

  function showItems(rows) {
    items.replaceChildren(...rows.map(row => {
      const item = document.createElement('li');
      item.textContent = row.name;
      return item;
    }));
  }

  function showConfirmation(rows, resetting) {
    const patternDelete = !dialog.dataset.partActionUrl && !resetting;
    heading.textContent = resetting ? dialog.dataset.resetTitle : patternDelete
      ? rows.length === 1 ? dialog.dataset.deleteOne.replace('{0}', () => rows[0].name)
        : dialog.dataset.deleteMany.replace('{0}', new Intl.NumberFormat(document.documentElement.lang).format(rows.length))
      : dialog.dataset.deleteTitle;
    items.hidden = patternDelete && rows.length === 1;
    showItems(rows);
  }

  workspace.addEventListener('click', event => {
    const trigger = event.target.closest(`${action('delete')},${action('reset')}`);
    if (!trigger || busy || dialog.open) return;
    const type = trigger.dataset.patternAction;
    const controls = trigger.dataset.patternId ? [trigger] : choices().filter(input => input.checked);
    const rows = controls.map(readRow).filter(row => canApply(type, row));
    if (!rows.length) return;
    event.preventDefault();

    const menu = trigger.closest('[popover]');
    const focus = menu ? workspace.querySelector(`[popovertarget="${CSS.escape(menu.id)}"]`) : trigger;
    if (menu?.matches(':popover-open')) menu.hidePopover();
    operation = { type, rows, focus, attempted: false, applied: new Map() };
    const resetting = type === 'reset';
    confirm.textContent = resetting ? dialog.dataset.resetLabel : dialog.dataset.deleteLabel;
    confirm.classList.toggle('is-danger', !resetting);
    if (resetMessage) resetMessage.hidden = !resetting;
    showConfirmation(rows, resetting);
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
    if (name?.startsWith('user/') && finished.applied.has(name.slice('user/'.length))) {
      url.searchParams.delete('name');
    }
    const remaining = choices().filter(input => !finished.applied.has(input.value));
    const selected = new Set(remaining.filter(input => input.checked).map(input => input.value));
    const first = finished.rows[0];
    const id = first?.part ?? first?.id ?? selected.values().next().value ?? remaining[0]?.value;
    const [removed] = finished.applied.values();
    const message = !removed || dialog.dataset.partActionUrl ? null : finished.applied.size === 1
      ? dialog.dataset.deletedOne.replace('{0}', () => removed.name) : dialog.dataset.deletedMany;
    returnFocus = { address: url.pathname + url.search, id, selected, message };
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
      const failed = [];
      for (const row of current.rows) {
        try {
          await submitAction(dialog, row, current.type, csrf, signal);
          current.applied.set(row.part ?? row.id, row);
          if (!row.part) notifyPatternDeleted(row.id);
        } catch (failure) {
          failed.push({ row, message: failure.message });
        }
        if (signal.aborted) return;
      }
      current.rows = failed.map(item => item.row);
      if (!failed.length) {
        dialog.close();
        return;
      }

      showConfirmation(current.rows, current.type === 'reset');
      error.textContent = failed.map(({ row, message }) => `${row.name} — ${message}`).join('\n');
      error.hidden = false;
    } finally {
      busy = confirm.disabled = cancel.disabled = false;
    }
  }, { signal });
}

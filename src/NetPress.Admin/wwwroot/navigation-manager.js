// The manager edits shared records; references in posts are never rewritten.
let active = null;
let writing = false;
function root() { return document.querySelector('[data-np-navigation-manager]'); }
function visit(url, replaceHistoryEntry = false) {
  if (window.Blazor?.navigateTo) window.Blazor.navigateTo(url, { forceLoad: false, replaceHistoryEntry });
  else if (replaceHistoryEntry) window.location.replace(url);
  else window.location.assign(url);
}
function saveNotice(message) { try { sessionStorage.setItem('np-navigation-notice', message || ''); } catch {} }
function error(message, dialog) {
  const target = dialog?.querySelector('[data-nav-dialog-error]') || root()?.querySelector('[data-nav-error]');
  if (target) { target.textContent = message; target.hidden = false; }
}
async function write(action, title, dialog) {
  const page = root();
  if (!active || !page || writing) return;
  const { id, version } = active;
  const csrf = document.querySelector('meta[name="np-csrf"]');
  const headers = { 'Content-Type': 'application/json', 'If-Match': `W/"${version}"` };
  if (csrf) headers[csrf.dataset.header || 'X-CSRF-Token'] = csrf.content;
  const buttons = [...page.querySelectorAll('.pg-navigation-manager__actions button:enabled, [data-nav-form] button:enabled')];
  writing = true;
  buttons.forEach(button => button.disabled = true);
  try {
    const response = await fetch(action === 'duplicate' ? `/api/v1/navigation-menus/${id}/duplicate` : `/api/v1/content/navigation/${id}`, {
      method: action === 'delete' ? 'DELETE' : action === 'duplicate' ? 'POST' : 'PUT',
      credentials: 'same-origin', headers,
      ...(action === 'rename' ? { body: JSON.stringify({ title, version: Number(version) }) } : {})
    });
    if (!response.ok) {
      const problem = await response.json().catch(() => ({}));
      error([409, 412].includes(response.status) ? page.dataset.conflict : problem.detail || page.dataset.error, dialog);
      return;
    }
    if (action === 'delete') {
      saveNotice(page.dataset.deleted);
      visit('/admin/site-editor/navigation');
    } else {
      const content = await response.json();
      if (action === 'rename') saveNotice(page.dataset.renamed);
      if (action === 'rename' && window.location.pathname === '/admin/site-editor/navigation')
        visit(window.location.href, true);
      else
        visit(`/admin/site-editor/navigation/${content.id}`);
    }
  } catch (e) { error(page.dataset.error, dialog); }
  finally {
    writing = false;
    buttons.forEach(button => button.disabled = false);
  }
}
document.addEventListener('click', event => {
  const page = root();
  const target = event.target;
  if (!page || !(target instanceof Element)) return;
  for (const menu of page.querySelectorAll('[data-nav-actions][open]')) {
    if (!menu.contains(target)) menu.open = false;
  }
  const cancel = target.closest('[data-nav-cancel]');
  if (cancel) { cancel.closest('dialog').close(); return; }
  const button = target.closest('[data-nav-action]');
  if (!button) return;
  const row = button.closest('[data-nav-record]');
  active = { id: row.dataset.id, title: row.dataset.title, version: row.dataset.version };
  row.querySelector('details').open = false;
  const action = button.dataset.navAction;
  if (action === 'duplicate') { void write(action); return; }
  const dialog = page.querySelector(`[data-nav-dialog="${action}"]`);
  dialog.querySelector('[data-nav-dialog-error]').hidden = true;
  if (action === 'rename') dialog.querySelector('input').value = active.title;
  else dialog.querySelector('[data-nav-delete-name]').textContent = active.title;
  dialog.showModal();
  if (action === 'rename') { dialog.querySelector('input').focus(); dialog.querySelector('input').select(); }
  dialog.addEventListener('close', () => row.querySelector('summary').focus(), { once: true });
});
document.addEventListener('submit', event => {
  const form = event.target.closest('[data-nav-form]');
  if (!form) return;
  event.preventDefault();
  if (!form.reportValidity()) return;
  const title = form.querySelector('input')?.value.trim();
  if (form.dataset.navForm === 'rename' && !title) return;
  void write(form.dataset.navForm, title, form.closest('dialog'));
});
document.addEventListener('keydown', event => {
  const details = event.target instanceof Element && event.target.closest('[data-np-navigation-manager] [data-nav-actions]');
  if (!details) return;
  if (!details.open) {
    if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return;
    details.open = true;
  }
  if (event.key === 'Escape') {
    details.open = false;
    details.querySelector('summary').focus();
    event.preventDefault();
    return;
  }
  const items = [...details.querySelectorAll('button:enabled,a[href]')];
  if (!items.length) return;
  const at = items.indexOf(document.activeElement);
  const next = event.key === 'ArrowDown' ? (at + 1) % items.length : event.key === 'ArrowUp' ? (at <= 0 ? items.length - 1 : at - 1) : event.key === 'Home' ? 0 : event.key === 'End' ? items.length - 1 : null;
  if (next !== null) { event.preventDefault(); items[next].focus(); }
});
function notice() {
  const target = root()?.querySelector('[data-nav-notice]');
  if (!target) return;
  try { target.textContent = sessionStorage.getItem('np-navigation-notice') || ''; sessionStorage.removeItem('np-navigation-notice'); } catch {}
}
export default function mount(page) {
  notice();
  const fallback = page.querySelector('[data-nav-fallback]');
  if (!fallback) return;
  const retry = page.querySelector('[data-nav-fallback-retry]');
  const controller = new AbortController();
  const prepare = async () => {
    if (fallback.hasAttribute('aria-busy')) return;
    fallback.setAttribute('aria-busy', 'true');
    retry.hidden = true;
    page.querySelector('[data-nav-error]').hidden = true;
    const csrf = document.querySelector('meta[name="np-csrf"]');
    try {
      const response = await fetch(fallback.dataset.navFallback, {
        method: 'POST', credentials: 'same-origin', signal: controller.signal,
        headers: csrf ? { [csrf.dataset.header || 'X-CSRF-Token']: csrf.content } : {},
      });
      if (!response.ok) throw new Error(String(response.status));
      visit(window.location.href, true);
    } catch {
      if (controller.signal.aborted) return;
      fallback.removeAttribute('aria-busy');
      error(page.dataset.error);
      retry.hidden = false;
    }
  };
  retry.addEventListener('click', prepare);
  void prepare();
  return () => {
    controller.abort();
    retry.removeEventListener('click', prepare);
  };
}
document.addEventListener('blazor:enhancedload', notice);

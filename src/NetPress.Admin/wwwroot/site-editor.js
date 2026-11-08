// 站点目录菜单使用原生折叠控件，并在 Escape 时恢复焦点。
function handleMenuKey(event, menu) {
  if (!menu) return;
  if (event.key === 'Escape') {
    event.preventDefault();
    menu.open = false;
    menu.querySelector('summary').focus();
    return;
  }
  if (!['ArrowDown', 'ArrowUp', 'Home', 'End'].includes(event.key)) return;
  const items = [...menu.querySelectorAll('[role^=menuitem]')];
  if (!items.length) return;
  const at = items.indexOf(document.activeElement);
  const next = event.key === 'Home' ? 0 : event.key === 'End' ? items.length - 1
    : event.key === 'ArrowDown' ? (at + 1) % items.length : (at <= 0 ? items.length - 1 : at - 1);
  event.preventDefault();
  items[next].focus();
}

export default function mount(root) {
  const controller = new AbortController();
  const { signal } = controller;
  if (root.matches('[data-site-directory]')) {
    const operation = root.querySelector('dialog[data-site-pattern-op]');
    if (operation) {
      operation.close();
      operation.showModal();
      const cancel = operation.querySelector('[data-site-pattern-cancel]');
      operation.addEventListener('cancel', event => {
        event.preventDefault();
        cancel?.click();
      }, { signal });
      operation.addEventListener('keydown', event => {
        if (event.key !== 'Escape' || event.defaultPrevented) return;
        event.preventDefault();
        cancel?.click();
      }, { signal });
      operation.dataset.sitePatternReady = '';
    } else if (location.hash.startsWith('#np-template-part-')) {
      const trigger = document.getElementById(location.hash.slice(1));
      if (root.contains(trigger)) trigger.focus({ preventScroll: true });
    }
    root.addEventListener('click', event => {
      const opener = event.target.closest('[data-site-pattern-create]');
      if (!opener) return;
      const dialog = root.querySelector('#np-site-pattern-create');
      const menu = opener.closest('details');
      dialog.showModal();
      dialog.addEventListener('close', () => {
        menu.open = false;
        menu.querySelector('summary').focus();
      }, { once: true, signal });
    }, { signal });
    root.addEventListener('submit', event => {
      if (!event.target.matches('[data-site-pattern-create-form]')) return;
      const url = new URL(event.target.action);
      const query = root.querySelector('#np-pattern-search')?.value.trim();
      if (query) url.searchParams.set('q', query);
      else url.searchParams.delete('q');
      event.target.action = url.href;
    }, { signal });
    document.addEventListener('click', event => {
      const current = event.target.closest('[data-site-menu]');
      for (const menu of root.querySelectorAll('[data-site-menu][open]')) {
        if (menu !== current) menu.open = false;
      }
    }, { signal });
    root.addEventListener('keydown', event => handleMenuKey(event, event.target.closest('[data-site-menu][open]')), { signal });
    return () => controller.abort();
  }
  const page = root.querySelector('[data-site-pages]');
  if (!page) return () => controller.abort();
  const sidebar = () => root.querySelector('[data-site-sidebar]');
  const toggle = root.querySelector('[data-site-sidebar-toggle]');
  const csrf = document.querySelector('meta[name="np-csrf"]');
  const headers = { 'Content-Type': 'application/json' };
  if (csrf) headers[csrf.dataset.header || 'X-CSRF-Token'] = csrf.content;
  const utc = new Intl.DateTimeFormat('en-CA', {
    timeZone: page.dataset.zone, year: 'numeric', month: '2-digit', day: '2-digit',
    hour: '2-digit', minute: '2-digit', hourCycle: 'h23',
  });
  const displayDate = new Intl.DateTimeFormat(document.documentElement.lang || undefined, {
    timeZone: page.dataset.zone, dateStyle: 'medium', timeStyle: 'short',
  });
  let selected = null;
  let busy = false;
  let fieldPopup = null;

  function returnUrl() {
    return page.querySelector('[data-site-add-state]').dataset.return;
  }

  function closeMenus(except) {
    for (const menu of page.querySelectorAll('[data-site-menu][open]')) {
      if (menu !== except) menu.open = false;
    }
  }

  function localTime(instant) {
    const fields = Object.fromEntries(utc.formatToParts(instant).map(x => [x.type, x.value]));
    return fields.year + '-' + fields.month + '-' + fields.day + 'T' + fields.hour + ':' + fields.minute;
  }

  function siteInstant(value) {
    const local = value.replace(' ', 'T');
    const wall = Date.parse(local + 'Z');
    if (!Number.isFinite(wall)) return null;
    let instant = wall;
    for (let i = 0; i < 2; i++) {
      instant = wall - (Date.parse(localTime(new Date(instant)) + 'Z') - instant);
    }
    return localTime(new Date(instant)) === local ? new Date(instant).toISOString() : null;
  }

  function feedback(dialog, message) {
    const text = dialog.querySelector('[data-page-error]');
    text.textContent = message;
    text.hidden = !message;
  }

  function closeField(restoreFocus = false) {
    if (!fieldPopup) return;
    fieldPopup.panel.hidden = true;
    fieldPopup.button.setAttribute('aria-expanded', 'false');
    if (restoreFocus) fieldPopup.button.focus({ preventScroll: true });
    fieldPopup = null;
  }

  function openField(button) {
    if (fieldPopup?.button === button) {
      closeField(true);
      return;
    }
    closeField();
    const panel = button.parentElement.querySelector('[data-page-field-panel]');
    fieldPopup = { panel, button };
    panel.hidden = false;
    button.setAttribute('aria-expanded', 'true');
    (panel.querySelector('input:checked, input:not([type=radio]), select') || button).focus({ preventScroll: true });
    panel.scrollIntoView({ block: 'nearest' });
  }

  function summary(group) {
    const selected = group.querySelector('select');
    const choice = group.querySelector('input:checked');
    const text = group.querySelector('input:not([type=radio])');
    let label = selected?.selectedOptions[0]?.textContent || choice?.parentElement?.textContent || text?.value || '';
    if (text?.type === 'datetime-local' && text.value) {
      const value = siteInstant(text.value);
      if (value) label = displayDate.format(new Date(value));
    }
    group.querySelector('[data-page-summary]').textContent = label.trim() || '—';
  }

  function featured(form, record) {
    const field = form.querySelector('[data-page-featured]');
    const hasImage = Number.isSafeInteger(record.featuredMediaId) && record.featuredMediaId > 0;
    const thumb = field.querySelector('[data-np-media-thumb]');
    thumb.replaceChildren();
    const url = record.featuredMedia?.url;
    if (hasImage && typeof url === 'string' && url) {
      const image = document.createElement('img');
      image.src = url;
      image.alt = '';
      thumb.append(image);
    }
    for (const part of field.querySelectorAll('[data-np-media-when]')) {
      part.hidden = (part.dataset.npMediaWhen === 'set') !== hasImage;
    }
    field.querySelector('[data-np-media-clear]').hidden = !hasImage;
  }

  async function request(path, method, body, version) {
    const response = await fetch('/api/v1' + path, {
      method, credentials: 'same-origin', signal,
      headers: version === undefined ? headers : { ...headers, 'If-Match': 'W/"' + version + '"' },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    const result = await response.json().catch(() => ({}));
    if (!response.ok) throw Error([409, 412].includes(response.status)
      ? page.dataset.conflict : result.detail || result.title || page.dataset.writeError);
    return result;
  }

  async function quickRead(dialog, row) {
    const form = dialog.querySelector('form');
    const submit = form.querySelector('[type=submit]');
    const body = form.querySelector('.pg-site-editor__quick-body');
    busy = true;
    body.inert = true;
    submit.disabled = true;
    try {
      const record = await request('/content/page/' + row.id + '?context=edit&include=featured', 'GET');
      if (!dialog.open || selected !== row) return;
      row.version = record.version;
      for (const field of form.elements) {
        if (!field.name) continue;
        if (field.type === 'radio') field.checked = field.value === String(record[field.name]);
        else if (field.name === 'publishedAt') field.value = record.publishedAt ? localTime(new Date(record.publishedAt)) : '';
        else if (field.name === 'parentId') {
          let depth = null;
          for (const option of field.options) {
            const level = Number(option.dataset.level);
            if (depth !== null && level <= depth) depth = null;
            if (option.value === String(row.id)) depth = level;
            option.disabled = depth !== null;
          }
          field.value = String(record.parentId ?? 0);
        } else {
          const value = String(record[field.name] ?? '');
          if (field.tagName === 'SELECT' && ![...field.options].some(x => x.value === value)) {
            field.add(new Option(value, value));
          }
          field.value = value;
        }
      }
      featured(form, record);
      for (const group of form.querySelectorAll('[data-page-field]')) summary(group);
      form.querySelector('[data-page-quick-updated]').textContent = record.updatedAt
        ? page.dataset.updated.replace('{0}', displayDate.format(new Date(record.updatedAt))) : '';
      row.fields = new FormData(form);
      submit.disabled = false;
    } catch (error) {
      if (!signal.aborted) feedback(dialog, error.message);
    } finally {
      body.inert = false;
      busy = false;
    }
  }

  async function write(dialog, form, action) {
    if (busy) return;
    const row = selected;
    const submit = form.querySelector('[type=submit]');
    submit.disabled = true;
    feedback(dialog, '');
    busy = true;
    try {
      const fields = new FormData(form);
      const contentPath = row ? '/content/page/' + row.id : '/content/page';
      if (action === 'new') {
        const saved = await request(contentPath, 'POST', { title: fields.get('title').trim(), status: 'draft' });
        if (!Number.isSafeInteger(saved.id)) throw Error(page.dataset.writeError);
        location.assign('/admin/content/page/' + saved.id + '?editor=block&siteEditorBack=' + encodeURIComponent(returnUrl()));
      } else if (action === 'home' || action === 'posts') {
        const values = action === 'home'
          ? { frontPage: 'page', frontPageId: row.id, ...(row.posts ? { postsPageId: 0 } : {}) }
          : { postsPageId: row.id, ...(row.home ? { frontPage: 'posts', frontPageId: 0 } : {}) };
        await request('/settings/reading', 'PUT', values);
        location.assign(returnUrl());
      } else {
        let values = {};
        if (action === 'rename') values.title = fields.get('title').trim();
        else if (action === 'order') values.sortOrder = Number(fields.get('sortOrder'));
        else {
          for (const name of new Set([...fields.keys(), ...row.fields.keys()])) {
            const value = fields.get(name);
            if (value === row.fields.get(name)) continue;
            if (name === 'publishedAt') {
              const instant = value && siteInstant(value);
              if (!instant) throw Error(page.dataset.writeError);
              values[name] = instant;
            } else if (name === 'commentsOpen') values[name] = value === 'true';
            else values[name] = ['authorId', 'parentId', 'featuredMediaId'].includes(name) ? Number(value) : value;
          }
        }
        if (Object.keys(values).length) {
          await request(contentPath, 'PUT', { ...values, version: row.version }, row.version);
          location.assign(returnUrl());
        } else {
          dialog.close();
        }
      }
    } catch (error) {
      if (!signal.aborted) feedback(dialog, error.message);
    } finally {
      busy = false;
      submit.disabled = false;
    }
  }

  root.addEventListener('click', event => {
    const el = event.target;
    const fieldButton = el.closest('[data-page-field-toggle]');
    if (fieldButton && !busy) {
      openField(fieldButton);
      return;
    }
    if (el.closest('[data-page-field-close]')) {
      closeField(true);
      return;
    }
    if (fieldPopup && !fieldPopup.panel.contains(el)) closeField();
    if (el.closest('[data-site-sidebar-toggle]')) {
      const open = sidebar().classList.toggle('is-open');
      toggle.setAttribute('aria-expanded', String(open));
      if (open) sidebar().querySelector('[aria-current="page"]')?.focus();
      return;
    }
    if (el.closest('[data-page-cancel]')) {
      if (!busy) el.closest('dialog').close();
      return;
    }
    const trigger = el.closest('[data-page-open]');
    if (trigger && !busy) {
      const action = trigger.dataset.pageOpen;
      const dialog = page.querySelector(`[data-page-dialog="${action}"]`);
      if (!dialog) return;
      event.preventDefault();
      const form = dialog.querySelector('form');
      const row = trigger.closest('[data-page-id]');
      const focus = trigger.closest('details')?.querySelector('summary') ?? trigger;
      selected = row ? {
        id: Number(row.dataset.pageId), version: Number(row.dataset.pageVersion),
        home: row.dataset.pageHome === 'true', posts: row.dataset.pagePosts === 'true',
      } : null;
      form.reset();
      if (form.elements.title) form.elements.title.value = row?.dataset.pageTitle ?? '';
      if (form.elements.sortOrder) form.elements.sortOrder.value = row.dataset.pageOrder;
      const heading = dialog.querySelector('[data-page-dialog-name]');
      if (heading) heading.textContent = row.dataset.pageTitle;
      closeMenus();
      feedback(dialog, '');
      dialog.showModal();
      dialog.addEventListener('close', () => {
        closeField();
        focus.focus({ preventScroll: true });
      }, { once: true, signal });
      if (action === 'quick') void quickRead(dialog, selected);
      return;
    }
    closeMenus(el.closest('[data-site-menu]'));
  }, { signal });

  document.addEventListener('click', event => {
    if (!root.contains(event.target)) closeMenus();
  }, { signal });

  root.addEventListener('submit', event => {
    const form = event.target.closest('[data-page-write]');
    if (!form) return;
    event.preventDefault();
    if (form.reportValidity()) void write(form.closest('dialog'), form, form.dataset.pageWrite);
  }, { signal });

  root.addEventListener('change', event => {
    if (event.target.matches('[data-site-select-all]')) {
      for (const check of root.querySelectorAll('[data-site-select]')) check.checked = event.target.checked;
    }
  }, { signal });
  root.addEventListener('input', event => {
    const group = event.target.closest('[data-page-field]');
    if (group) summary(group);
  }, { signal });

  root.addEventListener('cancel', event => {
    if (busy && event.target.matches('[data-page-dialog]')) event.preventDefault();
  }, { signal, capture: true });

  root.addEventListener('keydown', event => {
    const menu = event.target.closest('[data-site-menu][open]');
    if (event.key === 'Escape' && fieldPopup) {
      event.preventDefault();
      event.stopPropagation();
      closeField(true);
    } else if (event.key === 'Escape' && !menu && sidebar().classList.contains('is-open')) {
      sidebar().classList.remove('is-open');
      toggle.setAttribute('aria-expanded', 'false');
      toggle.focus();
    } else {
      handleMenuKey(event, menu);
    }
  }, { signal });
  return () => controller.abort();
}

import { initSitePageDirectory, mountDirectoryCanvas, retainDirectorySearch } from './site-page-directory.js';
import { mountTemplateActions } from './site-template-actions.js';
import { mountPatternSelection } from './site-pattern-selection.js';
import { mountPatternCategoryPickers } from './pattern-category-picker.js';
import { mountTemplateAuthorFilter } from './site-template-author-filter.js';
import { mountPatternFilters } from './site-pattern-filters.js';

const bulkFields = ['status', 'publishedAt', 'authorId', 'commentsOpen'];
let patternAppearanceReturn;
let directoryAppearanceReturn;
let directoryColumnReturn;

function visit(url, replaceHistoryEntry = false) {
  if (window.Blazor?.navigateTo) window.Blazor.navigateTo(url, { forceLoad: false, replaceHistoryEntry });
  else if (replaceHistoryEntry) location.replace(url);
  else location.assign(url);
}

function isPlainClick(event) {
  return event.button === 0 && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey;
}

function directoryPreferenceWriter(root, signal) {
  const directory = root.querySelector('[data-directory-preferences]')?.dataset.directoryPreferences;
  const csrf = document.querySelector('meta[name="np-csrf"]');
  let queued = Promise.resolve();
  let latest = 0;
  return (keys, fields, next, reset = false) => {
    if (!directory || !csrf) {
      next();
      return;
    }
    const body = new URLSearchParams({ directory });
    if (reset) body.set('reset', '1');
    for (const key of keys) {
      body.append('field', key);
      for (const value of fields.getAll(key)) body.append(key, value);
    }
    const revision = ++latest;
    queued = queued.then(() => fetch('/admin/_actions/site-directory-view', {
      method: 'POST', body, headers: { [csrf.dataset.header || 'X-CSRF-Token']: csrf.content },
      keepalive: true, signal: AbortSignal.timeout(4000),
    })).catch(() => {});
    void queued.then(() => {
      if (!signal.aborted && revision === latest) next();
    });
  };
}

// 站点目录菜单使用原生折叠控件，并在 Escape 时恢复焦点。
function handleMenuKey(event, menu) {
  if (!menu) return;
  if (event.key === 'Escape') {
    event.preventDefault();
    if (menu.matches('[popover]')) {
      menu.hidePopover();
      document.getElementById(menu.dataset.npAnchor)?.focus();
    } else {
      menu.open = false;
      menu.querySelector('summary').focus();
    }
    return;
  }
  if (!['ArrowDown', 'ArrowUp', 'Home', 'End'].includes(event.key)) return;
  const items = [...menu.querySelectorAll('[role^=menuitem]:not(:disabled):not([aria-disabled=true])')];
  if (!items.length) return;
  const at = items.indexOf(document.activeElement);
  const next = event.key === 'Home' ? 0 : event.key === 'End' ? items.length - 1
    : event.key === 'ArrowDown' ? (at + 1) % items.length : (at <= 0 ? items.length - 1 : at - 1);
  event.preventDefault();
  items[next].focus();
}

function mountScaledThumbnails(root, signal, workspaceSelector, thumbnailSelector, frameSelector, viewportFor, fitHeight = false) {
  const workspace = root.querySelector(workspaceSelector);
  if (!workspace || !window.ResizeObserver) return;
  const observed = new Map();
  const resize = new ResizeObserver(entries => {
    for (const { target, contentRect } of entries) {
      const frame = observed.get(target);
      if (frame && contentRect.width > 0) {
        const viewport = viewportFor(frame);
        frame.style.width = `${viewport}px`;
        frame.style.height = `${fitHeight ? Math.ceil(contentRect.height * viewport / contentRect.width) : viewport}px`;
        frame.style.transform = `scale(${contentRect.width / viewport})`;
      }
    }
  });
  function observe() {
    const current = new Set(workspace.querySelectorAll(thumbnailSelector));
    for (const element of observed.keys()) {
      if (current.has(element)) continue;
      resize.unobserve(element);
      observed.delete(element);
    }
    for (const element of current) {
      const frame = element.querySelector(frameSelector);
      if (!frame || observed.get(element) === frame) continue;
      if (observed.has(element)) resize.unobserve(element);
      observed.set(element, frame);
      resize.observe(element);
    }
  }
  const mutations = new MutationObserver(observe);
  mutations.observe(workspace, { childList: true, subtree: true });
  observe();
  signal.addEventListener('abort', () => {
    mutations.disconnect();
    resize.disconnect();
  }, { once: true });
}

function mountDirectoryAppearance(root, signal) {
  const appearance = root.querySelector('[data-directory-appearance]');
  if (!appearance) return;
  const trigger = appearance.querySelector('summary');
  const dialog = appearance.querySelector('dialog');
  const narrow = matchMedia('(max-width: 782px)');
  const show = () => narrow.matches ? dialog.showModal() : dialog.show();
  const close = () => {
    if (!appearance.matches('[data-pattern-appearance]')) directoryAppearanceReturn = undefined;
    dialog.close();
    appearance.open = false;
    trigger.focus();
  };
  appearance.addEventListener('toggle', () => {
    if (appearance.open && !dialog.open) show();
    if (!appearance.open && dialog.open) dialog.close();
  }, { signal });
  narrow.addEventListener('change', () => {
    if (!appearance.open) return;
    dialog.close();
    show();
  }, { signal });
  dialog.querySelector('[data-directory-close-appearance]').addEventListener('click', close, { signal });
  dialog.addEventListener('cancel', event => {
    event.preventDefault();
    close();
  }, { signal });
  dialog.addEventListener('keydown', event => {
    if (event.key !== 'Escape') return;
    event.preventDefault();
    event.stopPropagation();
    close();
  }, { signal });
  signal.addEventListener('abort', () => dialog.close(), { once: true });
  return { appearance, dialog };
}

function mountDirectoryView(root, signal, remember) {
  const mounted = mountDirectoryAppearance(root, signal);
  if (!mounted) return;
  const { appearance, dialog } = mounted;
  if (appearance.matches('[data-pattern-appearance]')) {
    mountPatternAppearance(root, appearance, dialog, signal, remember);
    return;
  }
  const form = dialog.querySelector('[data-directory-view]');
  const slider = form.querySelector('[data-directory-preview-widths]');
  const sizeFor = slider ? mountTemplatePreviewSize(root, form, slider, signal) : null;
  const returned = directoryAppearanceReturn;
  directoryAppearanceReturn = undefined;
  if (returned?.url === location.pathname + location.search) {
    appearance.open = true;
    appearance.addEventListener('toggle', () => {
      if (appearance.open && returned.focus) {
        const control = [...dialog.querySelectorAll('input, select, button, [data-directory-reset]')]
          .find(input => directoryFocusKey(input) === returned.focus);
        control?.focus({ preventScroll: true });
      }
    }, { once: true, signal });
  }
  const search = root.querySelector('[role=search] input[name=q]');
  function updateView(url, control, keys, reset = false) {
    const term = search?.value.trim();
    if (term) url.searchParams.set('q', term);
    else url.searchParams.delete('q');
    remember(keys, url.searchParams, () => {
      if (dialog.open) directoryAppearanceReturn = { url: url.pathname + url.search, focus: directoryFocusKey(control) };
      visit(url.href, true);
    }, reset);
  }
  let changedControl;
  form.addEventListener('change', event => {
    changedControl = event.target;
    form.requestSubmit();
    changedControl = undefined;
  }, { signal });
  form.addEventListener('submit', event => {
    event.preventDefault();
    const fields = new FormData(form);
    if (changedControl === slider && sizeFor) fields.set('previewWidth', sizeFor());
    for (const field of form.querySelectorAll('[data-directory-visible-field]')) {
      if (field.checked === field.hasAttribute('data-directory-visible-when-checked'))
        fields.set(field.dataset.directoryVisibleField, '1');
    }
    const url = new URL(form.action);
    url.search = new URLSearchParams(fields).toString();
    const control = changedControl ?? event.submitter ?? document.activeElement;
    const field = control.dataset.directoryVisibleField || (control.matches('[data-directory-preview-widths]') ? 'previewWidth' : control.name);
    updateView(url, control, [field || 'property']);
  }, { signal });
  dialog.addEventListener('click', event => {
    const reset = event.target.closest('[data-directory-reset]');
    if (!reset || !isPlainClick(event)) return;
    event.preventDefault();
    updateView(new URL(reset.href), reset, [], true);
  }, { signal });
}

function mountTemplatePreviewSize(root, form, slider, signal) {
  const results = root.querySelector('[data-np-template-results="grid"]');
  const directory = results.closest('.pg-site-editor__directory');
  let selected = Number(form.elements.namedItem('previewWidth').value);
  const sizes = slider.dataset.directoryPreviewWidths.split(',').map(Number);
  const breakpoints = [1, 1, 1, 1112, 1636, 588];
  let available = sizes;
  const sizeFor = () => available[Number(slider.value)];
  const sync = () => {
    available = sizes.filter((_, index) => directory.clientWidth >= breakpoints[index]);
    if (!available.length) return;
    slider.max = String(available.length - 1);
    slider.value = String(Math.max(0, available.findLastIndex(value => value <= selected)));
    slider.setAttribute('aria-valuetext', `${sizeFor()} px`);
  };
  sync();
  if (window.ResizeObserver) {
    const observer = new ResizeObserver(sync);
    observer.observe(directory);
    signal.addEventListener('abort', () => observer.disconnect(), { once: true });
  }
  slider.addEventListener('input', () => {
    selected = sizeFor();
    slider.setAttribute('aria-valuetext', `${selected} px`);
    results.style.setProperty('--np-template-preview-width', `${selected}px`);
  }, { signal });
  return sizeFor;
}

function directoryFocusKey(input) {
  if (input.matches('[data-directory-reset]')) return 'reset';
  if (input.matches('button[type=submit]')) return 'apply';
  if (input.matches('[data-directory-preview-widths]')) return 'previewWidth';
  if (input.matches('[data-directory-visible-field]')) return input.dataset.directoryVisibleField;
  if (input.matches('input:is([type=radio], [type=checkbox])')) return input.name + ':' + input.value;
  return input.name || undefined;
}

function mountPatternAppearance(root, appearance, dialog, signal, remember) {
  if (patternAppearanceReturn === location.pathname + location.search) appearance.open = true;
  patternAppearanceReturn = undefined;
  const slider = dialog.querySelector('[data-pattern-preview-size]');
  if (!slider) return;
  const form = root.querySelector('#np-pattern-search-form');
  const widthField = form.elements.namedItem('previewWidth');
  const sizes = slider.dataset.patternPreviewSize.split(',').map(Number);
  const breakpoints = [1, 1, 1, 1112, 1636, 588];
  let available = [];
  const sync = width => {
    available = sizes.filter((_, index) => width >= breakpoints[index]);
    if (!available.length) return;
    const stored = Number(widthField.value);
    const selected = stored === 200 ? sizes[2] : stored;
    slider.max = String(available.length - 1);
    slider.value = String(Math.max(0, available.findLastIndex(value => value <= selected)));
    slider.setAttribute('aria-valuetext', `${available[Number(slider.value)]} px`);
  };
  const workspace = root.querySelector('[data-np-pattern-workspace]');
  sync(workspace.clientWidth + 48);
  if (window.ResizeObserver) {
    const observer = new ResizeObserver(([entry]) => sync(entry.contentRect.width + 48));
    observer.observe(workspace);
    signal.addEventListener('abort', () => observer.disconnect(), { once: true });
  }
  slider.addEventListener('input', () => {
    const width = available[Number(slider.value)];
    slider.setAttribute('aria-valuetext', `${width} px`);
    workspace.querySelector('.pg-pattern-workspace__results')?.style.setProperty('--np-pattern-card-width', `${width}px`);
  }, { signal });
  slider.addEventListener('change', () => {
    const width = available[Number(slider.value)];
    if (!width) return;
    widthField.value = String(width);
    widthField.disabled = width === sizes[2];
    remember(['previewWidth'], new FormData(form), () => form.requestSubmit());
  }, { signal });
}

export default function mount(root) {
  const controller = new AbortController();
  const { signal } = controller;
  const remember = directoryPreferenceWriter(root, signal);
  mountDirectoryCanvas(root, signal);
  mountDirectoryView(root, signal, remember);
  mountTemplateActions(root, signal, visit);
  mountTemplateAuthorFilter(root, signal, remember, visit);
  if (directoryColumnReturn) {
    const { url, attribute, key } = directoryColumnReturn;
    directoryColumnReturn = undefined;
    if (url === location.href) {
      const control = root.querySelector(`[${attribute}="${key}"]`) ?? root.querySelector('[role=search] input[name=q]');
      control?.focus({ preventScroll: true });
    }
  }
  root.addEventListener('keydown', event => {
    const menu = event.target.closest(':is([data-template-column-menu], [data-pattern-column-menu]):popover-open');
    if (menu) {
      handleMenuKey(event, menu);
      return;
    }
    const trigger = event.target.closest('[data-template-column], [data-pattern-column]');
    if (!trigger || !['ArrowDown', 'ArrowUp'].includes(event.key)) return;
    const panel = document.getElementById(trigger.getAttribute('popovertarget'));
    if (!panel) return;
    event.preventDefault();
    panel.showPopover({ source: trigger });
    handleMenuKey(event, panel);
  }, { signal });
  mountScaledThumbnails(root, signal, '[data-np-template-workspace]', '.pg-template-workspace__thumbnail:has(iframe[data-np-template-thumbnail])',
    'iframe[data-np-template-thumbnail]', () => 1200, true);
  root.addEventListener('click', event => {
    const choice = event.target.closest('[data-directory-layout] a, [data-pattern-layout-options] a');
    if (!choice || !isPlainClick(event)) return;
    const isTemplate = root.querySelector('[data-np-template-workspace]');
    const isPattern = root.querySelector('[data-directory-preferences="patterns"]');
    if (isTemplate || isPattern) retainDirectorySearch(root, choice, '[data-directory-layout] a, [data-pattern-layout-options] a');
    const url = new URL(choice.href);
    if (!url.searchParams.has('view')) url.searchParams.set('view', 'grid');
    event.preventDefault();
    const fields = ['view'];
    if (choice.getAttribute('aria-checked') !== 'true') {
      if (isTemplate || isPattern) fields.push('density', 'previewWidth');
      if (isTemplate) fields.push('hidePreview', 'showPreview');
    }
    remember(fields, url.searchParams, () => visit(url.href));
  }, { signal });
  root.addEventListener('change', event => {
    if (!event.target.matches('[data-directory-page]')) return;
    const url = event.target.selectedOptions[0]?.dataset.url;
    if (url) visit(url);
  }, { signal });
  if (root.matches('[data-site-directory]')) {
    if (root.querySelector('[data-np-pattern-workspace]')) {
      mountScaledThumbnails(root, signal, '[data-np-pattern-workspace]', '[data-pattern-thumbnail]',
        'iframe[data-pattern-viewport]', frame => Number(frame.dataset.patternViewport));
      mountPatternSelection(root, signal, visit);
      mountPatternCategoryPickers(root, signal);
      mountPatternFilters(root, signal, remember);
    }
    root.addEventListener('change', event => {
      const input = event.target;
      if (input.matches('[data-pattern-page]')) {
        const url = input.selectedOptions[0]?.dataset.url;
        if (url) visit(url);
        return;
      }
      const visibility = input.dataset.patternVisibleField;
      if (visibility) {
        const form = root.querySelector('#np-pattern-search-form');
        form.elements.namedItem(visibility).disabled = input.checked;
        remember([visibility], new FormData(form), () => form.requestSubmit());
        return;
      }
      if (!input.matches('[data-pattern-live-option]')) return;
      const form = input.form;
      if (!form) return;
      if (input.name === 'source') form.requestSubmit();
      else remember([input.name], new FormData(form), () => form.requestSubmit());
    }, { signal });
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
    } else if (/^#np-(?:template-part-|pattern-(?:user-|category-actions|actions-))/.test(location.hash)) {
      const target = document.getElementById(location.hash.slice(1));
      const trigger = root.contains(target) ? target : root.querySelector('#np-pattern-search');
      trigger?.focus({ preventScroll: true });
    }
    root.addEventListener('click', event => {
      if (root.querySelector('[data-np-template-workspace]')) {
        retainDirectorySearch(root, event.target, '[data-np-template-item], [data-site-template-edit], [data-site-page-canvas-edit], [data-template-filter-link], [data-site-directory-categories]');
      }
      if (root.querySelector('[data-directory-preferences="patterns"]')) {
        retainDirectorySearch(root, event.target, '[data-np-pattern-item]');
      }
      const change = event.target.closest('[data-template-column-change], [data-pattern-column-change]');
      if (change && isPlainClick(event)) {
        retainDirectorySearch(root, change, '[data-template-column-change], [data-pattern-column-change]');
        event.preventDefault();
        change.closest('[popover]')?.hidePopover();
        const url = new URL(change.href);
        const { templateColumnChange, patternColumnChange, templateColumnFocus, patternColumnFocus } = change.dataset;
        remember((templateColumnChange ?? patternColumnChange).split(' '), url.searchParams, () => {
          directoryColumnReturn = { url: url.href, attribute: templateColumnChange ? 'data-template-column' : 'data-pattern-column',
            key: templateColumnFocus ?? patternColumnFocus };
          visit(url.href, true);
        });
        return;
      }
      const reset = event.target.closest('[data-pattern-reset-view]');
      if (reset?.getAttribute('aria-disabled') === 'true') {
        event.preventDefault();
        return;
      }
      if (reset && isPlainClick(event)) {
        event.preventDefault();
        const url = new URL(reset.href);
        const form = root.querySelector('#np-pattern-search-form');
        for (const name of ['q', 'source']) {
          const value = form.elements.namedItem(name)?.value.trim();
          if (value && (name === 'q' || value !== 'all')) url.searchParams.set(name, value);
          else url.searchParams.delete(name);
        }
        remember([], url.searchParams, () => {
          const dialog = reset.closest('dialog');
          if (dialog.open) patternAppearanceReturn = url.pathname + url.search;
          dialog.close();
          visit(url.href);
        }, true);
        return;
      }
      const clear = event.target.closest('[data-pattern-clear]');
      if (clear && isPlainClick(event)) {
        event.preventDefault();
        const form = root.querySelector('#np-pattern-search-form');
        for (const name of ['sync', 'source']) {
          const field = form.elements.namedItem(name);
          if (field && (clear.dataset.patternClear === name || clear.dataset.patternClear === 'all')) field.value = 'all';
        }
        root.querySelector('.pg-pattern-workspace__filter summary')?.focus();
        if (clear.dataset.patternClear === 'source') form.requestSubmit();
        else remember(['sync'], new FormData(form), () => form.requestSubmit());
        return;
      }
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
  initSitePageDirectory(page, signal);
  const filterFields = ['author', 'authorOperator', 'dateFrom', 'dateTo', 'pageStatus'];
  root.addEventListener('submit', event => {
    const form = event.target;
    if (!form.matches('[data-site-page-filters]')) return;
    const url = new URL(form.action);
    url.search = new URLSearchParams(new FormData(form)).toString();
    event.preventDefault();
    remember(filterFields, url.searchParams, () => visit(url.href));
  }, { signal });
  root.addEventListener('click', event => {
    const clear = event.target.closest('[data-directory-clear-page-filters]');
    if (!clear || !isPlainClick(event)) return;
    const url = new URL(clear.href);
    event.preventDefault();
    remember(filterFields, url.searchParams, () => visit(url.href));
  }, { signal });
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
  let quick = null;
  let busy = false;
  let fieldPopup = null;
  const parentOptions = new WeakMap();

  function returnUrl() {
    const url = new URL(page.querySelector('[data-site-add-state]').dataset.return, location.href);
    return withoutQuickEdit(url);
  }

  function withoutQuickEdit(url) {
    if (url.searchParams.has('quickEdit')) {
      url.search = url.search.slice(1).split('&').filter(part => !new URLSearchParams(part).has('quickEdit')).join('&');
    }
    return url.pathname + url.search + url.hash;
  }

  function quickUrl(workspace) {
    const url = new URL(location.href);
    const base = withoutQuickEdit(url);
    const state = { ...history.state };
    if (workspace) {
      const ids = workspace.rows.map(row => row.id).join(',');
      url.search += (url.search ? '&' : '?') + 'quickEdit=' + ids;
      if (workspace.bulk) state.sitePageBulkQuick = ids;
      else delete state.sitePageBulkQuick;
    } else {
      delete state.sitePageBulkQuick;
    }
    history.replaceState(state, '', workspace ? url : base);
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
    const local = value.trim().replace(' ', 'T');
    if (!/^\d{4}-\d\d-\d\dT\d\d:\d\d$/.test(local)) return null;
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
    (panel.querySelector('input:checked:not(:disabled), input:not([type=radio]):not(:disabled), select:not(:disabled)')
      || panel.querySelector('input:not(:disabled)') || button).focus({ preventScroll: true });
    if (button.closest('[data-page-field="parentId"]') && quick) void searchParents(quick);
    panel.scrollIntoView({ block: 'nearest' });
  }

  function summary(group) {
    const selected = group.querySelector('select');
    const choice = group.querySelector('input[type=radio]:checked');
    const text = group.querySelector('input[name]:not([type=radio]):not([type=password])');
    let label = selected?.selectedOptions[0]?.textContent || choice?.dataset.pageStatusLabel
      || choice?.labels?.[0]?.textContent || text?.value || '';
    if ((text?.type === 'datetime-local' || text?.dataset.npDate === 'datetime') && text.value) {
      const value = siteInstant(text.value);
      if (value) label = displayDate.format(new Date(value));
    }
    const output = group.querySelector('[data-page-summary]');
    output.textContent = label.trim() || (group.dataset.pageMixed === 'true' ? quick?.dialog.dataset.mixedLabel : '') || '—';
  }

  function featured(form, record) {
    const field = form.querySelector('[data-page-featured]');
    const hasMedia = Number.isSafeInteger(record.featuredMediaId) && record.featuredMediaId > 0;
    const externalUrl = !hasMedia && typeof record.featuredImageUrl === 'string' ? record.featuredImageUrl.trim() : '';
    const hasImage = hasMedia || externalUrl.length > 0;
    const thumb = field.querySelector('[data-np-media-thumb]');
    thumb.replaceChildren();
    const url = hasMedia ? record.featuredMedia?.url : externalUrl;
    if (hasImage && typeof url === 'string' && url) {
      const image = document.createElement('img');
      image.src = url;
      image.alt = hasMedia ? '' : (record.featuredImageAlt || '');
      thumb.append(image);
    }
    for (const part of field.querySelectorAll('[data-np-media-when]')) {
      part.hidden = (part.dataset.npMediaWhen === 'set') !== hasImage;
    }
    field.querySelector('[data-np-media-clear]').hidden = !hasImage;
    const urlBox = field.querySelector('details[data-np-media-url-box]');
    if (urlBox) urlBox.open = externalUrl.length > 0;
    const altRow = field.querySelector('[data-np-media-alt-row]');
    if (altRow) altRow.hidden = externalUrl.length === 0;
  }

  async function request(path, method, body, version, requestSignal = signal) {
    const response = await fetch('/api/v1' + path, {
      method, credentials: 'same-origin', signal: requestSignal,
      headers: version === undefined ? headers : { ...headers, 'If-Match': 'W/"' + version + '"' },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    const result = await response.json().catch(() => ({}));
    if (!response.ok) {
      const message = [409, 412].includes(response.status)
        ? page.dataset.conflict : result.detail || result.title || page.dataset.writeError;
      throw Object.assign(Error(message), { status: response.status });
    }
    return result;
  }

  function quickPath(row) {
    return '/content/page/' + row.id + '?context=site-quick-edit';
  }

  function showSection(section, show) {
    if (!section) return;
    section.hidden = !show;
    for (const control of section.querySelectorAll('button, input, select')) control.disabled = !show;
  }

  function syncPassword(workspace) {
    const { form, bulk } = workspace;
    const toggle = form.querySelector('[data-page-password-toggle]');
    const input = form.querySelector('[data-page-password-value]');
    const show = !bulk && new FormData(form).get('status') !== 'private';
    showSection(toggle.closest('[data-page-single-only]'), show);
    input.hidden = input.disabled = !show || !toggle.checked;
  }

  function syncTemplate(workspace, record) {
    showSection(workspace.form.querySelector('[data-page-field="template"]'), !workspace.bulk && record.canEditTemplate === true);
  }

  function recordValue(record, name) {
    if (name === 'publishedAt') return record.publishedAt ? localTime(new Date(record.publishedAt)) : '';
    if (name === 'parentId' || name === 'featuredMediaId') return String(record[name] ?? 0);
    return String(record[name] ?? '');
  }

  function quickFields(workspace) {
    const fields = new FormData(workspace.form);
    if (fields.has('publishedAt')) fields.set('publishedAt', fields.get('publishedAt').trim().replace(' ', 'T'));
    return fields;
  }

  function fillQuick(workspace, records) {
    const { form, bulk } = workspace;
    const [record] = records;
    syncTemplate(workspace, record);
    for (const field of form.elements) {
      if (!field.name || field.name === 'password' || field.disabled) continue;
      const first = recordValue(record, field.name);
      const mixed = records.some(item => recordValue(item, field.name) !== first);
      const value = mixed ? '' : first;
      const group = field.closest('[data-page-field]');
      if (group) group.dataset.pageMixed = String(mixed);
      if (field.type === 'radio') {
        field.checked = field.value === value;
      } else if (field.tagName === 'SELECT') {
        for (const option of field.querySelectorAll('[data-page-temporary-option]')) option.remove();
        if (field.name === 'parentId') {
          if (!parentOptions.has(field)) parentOptions.set(field, [...field.options].map(option => option.cloneNode(true)));
          field.replaceChildren(...parentOptions.get(field).map(option => option.cloneNode(true)));
        }
        if (!Array.from(field.options).some(option => option.value === value)) {
          const option = new Option(mixed ? workspace.dialog.dataset.mixedLabel : value, value);
          option.dataset.pageTemporaryOption = '';
          field.prepend(option);
        }
        field.value = value;
      } else {
        field.value = field.dataset.npDate === 'datetime' ? value.replace('T', ' ') : value;
        if (field.name === 'publishedAt') {
          field.removeAttribute('aria-invalid');
          field.dispatchEvent(new Event('input', { bubbles: true }));
        }
      }
    }
    if (!bulk) {
      workspace.hasPassword = record.hasPassword === true;
      form.querySelector('[data-page-password-toggle]').checked = workspace.hasPassword;
      featured(form, record);
      form.querySelector('[data-page-quick-updated]').textContent = record.updatedAt
        ? page.dataset.updated.replace('{0}', displayDate.format(new Date(record.updatedAt))) : '';
      const parent = form.elements.parentId;
      if (parent) {
        const search = form.querySelector('[data-page-parent-search]');
        search.value = '';
        // 实际候选由有权限检查的搜索接口提供，SSR 数据仅用于当前父级名称。
        for (const option of [...parent.options]) {
          if (option.value !== '0' && !option.selected) option.remove();
        }
      }
    }
    syncPassword(workspace);
    for (const group of form.querySelectorAll('[data-page-field]')) summary(group);
    workspace.baseline = quickFields(workspace);
  }

  async function searchParents(workspace) {
    const { form, rows } = workspace;
    const search = form.querySelector('[data-page-parent-search]');
    const select = form.elements.parentId;
    if (!search || select.disabled) return;
    workspace.parentRequest?.abort();
    const pending = new AbortController();
    workspace.parentRequest = pending;
    try {
      const matches = await request(quickPath(rows[0]) + '&parentSearch=' + encodeURIComponent(search.value.trim()),
        'GET', undefined, undefined, AbortSignal.any([pending.signal, signal]));
      if (pending.signal.aborted || quick !== workspace) return;
      const current = select.value;
      const options = new Map([...select.options].filter(option => option.value === '0' || option.selected)
        .map(option => [option.value, option]));
      for (const match of matches) {
        options.set(String(match.id), new Option(match.title || String(match.id), String(match.id)));
      }
      select.replaceChildren(...options.values());
      select.value = current;
      summary(select.closest('[data-page-field]'));
    } catch (error) {
      if (!pending.signal.aborted && !signal.aborted && quick === workspace) feedback(workspace.dialog, error.message);
    }
  }

  function updateQuickFeedback(workspace) {
    const { dialog, rows, bulk, submit } = workspace;
    const errors = dialog.querySelector('[data-page-bulk-errors]');
    const failed = rows.filter(row => row.error);
    if (bulk) {
      dialog.querySelector('[data-page-dialog-name]').textContent =
        dialog.querySelector('[data-page-bulk-summary]').dataset.countLabel.replace('{0}', rows.length);
      errors.replaceChildren(...failed.map(row => {
        const item = document.createElement('li');
        item.textContent = row.title + ' — ' + row.error;
        return item;
      }));
      errors.hidden = !failed.length;
    } else {
      feedback(dialog, failed[0]?.error ?? '');
    }
    submit.textContent = failed.length ? dialog.dataset.retryLabel : workspace.doneLabel;
  }

  async function readQuickRecord(row) {
    const record = await request(quickPath(row) + '&include=featured', 'GET');
    if (record.id !== row.id || !Number.isSafeInteger(record.version)) throw Error(page.dataset.writeError);
    row.record = record;
    row.refresh = false;
  }

  function setQuickBusy(workspace, value) {
    busy = value;
    workspace.body.inert = value;
    workspace.submit.disabled = value;
  }

  async function quickRead(workspace) {
    setQuickBusy(workspace, true);
    try {
      const results = await Promise.allSettled(workspace.rows.map(readQuickRecord));
      if (signal.aborted || quick !== workspace || !workspace.dialog.open) return;
      const records = [];
      workspace.rows.forEach((row, index) => {
        const result = results[index];
        row.error = result.status === 'rejected' ? result.reason.message : '';
        if (row.record) records.push(row.record);
      });
      if (records.length) fillQuick(workspace, records);
      updateQuickFeedback(workspace);
    } catch (error) {
      if (!signal.aborted && quick === workspace) feedback(workspace.dialog, error.message);
    } finally {
      if (quick === workspace) {
        setQuickBusy(workspace, false);
        workspace.body.inert = !workspace.baseline;
      }
    }
  }

  function quickChanges(workspace) {
    const fields = quickFields(workspace);
    const values = {};
    for (const [name, value] of fields) {
      if (name === 'password' || value === workspace.baseline.get(name)) continue;
      if (workspace.bulk && (!bulkFields.includes(name) || value === '')) continue;
      if (name === 'publishedAt') {
        const instant = siteInstant(value);
        if (!instant) throw Error(page.dataset.writeError);
        values[name] = instant;
      } else if (name === 'commentsOpen') {
        values[name] = value === 'true';
      } else if (name === 'featuredImageUrl' || name === 'featuredImageAlt') {
        values[name] = value.trim();
      } else {
        values[name] = ['authorId', 'parentId', 'featuredMediaId'].includes(name) ? Number(value) : value;
      }
    }
    if (!workspace.bulk) {
      const toggle = workspace.form.querySelector('[data-page-password-toggle]');
      if (!toggle.disabled && toggle.checked && fields.get('password')) values.password = fields.get('password');
      else if (!toggle.disabled && !toggle.checked && workspace.hasPassword) values.password = '';
    }
    return values;
  }

  async function quickWrite(workspace) {
    if (!workspace.baseline) {
      await quickRead(workspace);
      return;
    }
    const { dialog, bulk } = workspace;
    const pending = [];
    const password = workspace.form.querySelector('[data-page-password-value]');
    const date = workspace.form.elements.publishedAt;
    if (date?.dataset.npDate) date.dispatchEvent(new Event('change', { bubbles: true }));
    if (!password.disabled && !workspace.hasPassword && !password.value) {
      const button = password.closest('[data-page-field]').querySelector('[data-page-field-toggle]');
      if (fieldPopup?.button !== button) openField(button);
      password.focus();
      password.required = true;
      password.reportValidity();
      password.required = false;
      return;
    }
    setQuickBusy(workspace, true);
    feedback(dialog, '');
    try {
      const changes = quickChanges(workspace);
      for (const row of workspace.rows) {
        if (quick !== workspace || !dialog.isConnected || signal.aborted) break;
        row.error = '';
        try {
          if (!Object.keys(changes).length) continue;
          const needsConfirmation = row.refresh;
          if (!row.record || needsConfirmation) await readQuickRecord(row);
          if (needsConfirmation) {
            row.error = page.dataset.conflict;
            pending.push(row);
            if (!bulk) syncTemplate(workspace, row.record);
            continue;
          }
          const values = Object.fromEntries(Object.entries(changes).filter(([name, value]) => {
            if (name === 'password') return value !== '' || row.record.hasPassword;
            const requested = name === 'publishedAt' ? localTime(new Date(value)) : String(value);
            return requested !== recordValue(row.record, name);
          }));
          if (!Object.keys(values).length) continue;
          const { version } = row.record;
          await request(quickPath(row), 'PUT', { ...values, version }, version);
          workspace.saved = true;
          if (bulk) setChecked(row.element, false);
        } catch (error) {
          row.error = error.message;
          pending.push(row);
          const conflict = error.status === 409 || error.status === 412;
          if (conflict || (!bulk && error.status === 422 && 'template' in changes)) {
            row.refresh = conflict;
            try {
              await readQuickRecord(row);
              if (!bulk) syncTemplate(workspace, row.record);
            } catch {
              // 若版本读回失败，后续点击只重新获取版本。
            }
          }
        }
      }
      if (signal.aborted || quick !== workspace || !dialog.isConnected) return;
      if (!pending.length) {
        dialog.close();
        return;
      }
      workspace.rows = pending;
      quickUrl(workspace);
      updateQuickFeedback(workspace);
    } catch (error) {
      if (!signal.aborted) feedback(dialog, error.message);
    } finally {
      if (quick === workspace) setQuickBusy(workspace, false);
    }
  }

  function setChecked(row, checked) {
    const checkbox = row.querySelector('[data-site-select]');
    if (checkbox && checkbox.checked !== checked) {
      checkbox.checked = checked;
      checkbox.dispatchEvent(new Event('change', { bubbles: true }));
    }
  }

  function pageChecks() {
    return [...page.querySelectorAll('[data-site-select]:not(:disabled)')];
  }

  function canApplyPageAction(check, action) {
    return action.startsWith('bulk:')
      ? check.closest('[data-page-can-edit="true"]') !== null
      : check.hasAttribute(`data-page-${action}`);
  }

  function eligiblePageChecks(action) {
    return pageChecks().filter(check => check.checked && canApplyPageAction(check, action));
  }

  function updatePageSelection() {
    const all = page.querySelector('[data-site-select-all]');
    const bulk = page.querySelector('[data-page-bulk]');
    if (!all || !bulk) return;
    const checks = pageChecks();
    const selectedChecks = checks.filter(check => check.checked);
    all.checked = checks.length > 0 && selectedChecks.length === checks.length;
    all.indeterminate = selectedChecks.length > 0 && !all.checked;
    bulk.hidden = selectedChecks.length === 0;
    const count = bulk.querySelector('[data-page-selected-count]');
    count.textContent = count.dataset.pageSelectedCount.replace('{0}', selectedChecks.length);
    for (const button of bulk.querySelectorAll('[data-page-bulk-action]')) {
      button.hidden = !selectedChecks.some(check => canApplyPageAction(check, button.dataset.pageBulkAction));
    }
    const quickButton = bulk.querySelector('[data-page-open="bulk-quick"]');
    if (quickButton) quickButton.hidden = !selectedChecks.some(check => check.closest('[data-page-can-edit="true"]'));
  }

  function quickRows() {
    return [...page.querySelectorAll('[data-page-id][data-page-can-edit="true"]')]
      .filter(row => !row.closest('[hidden]'));
  }

  function openQuick(elements, bulk, focus) {
    const dialog = page.querySelector('[data-page-dialog="quick"]');
    if (!dialog || !elements.length) return;
    const form = dialog.querySelector('form');
    const rows = elements.map(element => ({
      element, id: Number(element.dataset.pageId),
      title: element.querySelector('.pg-site-editor__name')?.textContent.trim() || element.dataset.pageTitle,
    }));
    const submit = form.querySelector('[type=submit]');
    const workspace = {
      dialog, form, bulk, rows, submit, body: form.querySelector('.pg-site-editor__quick-body'),
      doneLabel: submit.dataset.pageDoneLabel ?? submit.textContent,
    };
    submit.dataset.pageDoneLabel = workspace.doneLabel;
    submit.textContent = workspace.doneLabel;
    quick = workspace;
    form.reset();
    for (const section of form.querySelectorAll('[data-page-single-only]')) showSection(section, !bulk);
    syncTemplate(workspace, {});
    syncPassword(workspace);
    form.querySelector('[data-page-bulk-summary]').hidden = !bulk;
    dialog.querySelector('[data-page-dialog-name]').textContent = bulk
      ? form.querySelector('[data-page-bulk-summary]').dataset.countLabel.replace('{0}', rows.length) : rows[0].title;
    form.querySelector('[data-page-bulk-errors]').hidden = true;
    feedback(dialog, '');
    closeMenus();
    quickUrl(workspace);
    setQuickBusy(workspace, true);
    dialog.showModal();
    dialog.addEventListener('close', () => {
      workspace.parentRequest?.abort();
      if (quick !== workspace) return;
      closeField();
      quick = null;
      busy = false;
      quickUrl(null);
      if (workspace.saved) visit(location.href, true);
      else focus?.focus({ preventScroll: true });
    }, { once: true, signal });
    void quickRead(workspace);
  }

  async function write(dialog, form, action) {
    if (busy) return;
    if (action === 'quick') {
      if (quick?.dialog === dialog) await quickWrite(quick);
      return;
    }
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
        visit('/admin/pages/' + saved.id + '?editor=block&siteEditorBack=' + encodeURIComponent(returnUrl()));
      } else if (action === 'home' || action === 'posts') {
        const values = action === 'home'
          ? { frontPage: 'page', frontPageId: row.id }
          : { postsPageId: row.id };
        await request('/settings/reading', 'PUT', values);
        visit(returnUrl(), true);
      } else {
        const values = action === 'rename' ? { title: fields.get('title').trim() } : { sortOrder: Number(fields.get('sortOrder')) };
        await request(contentPath, 'PUT', { ...values, version: row.version }, row.version);
        visit(returnUrl(), true);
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
    retainDirectorySearch(page, el, '[data-site-page-pick], [data-site-page-canvas-edit], [data-page-id] a[data-enhance-nav=false]');
    const fieldButton = el.closest('[data-page-field-toggle]');
    if (fieldButton && !busy) {
      openField(fieldButton);
      return;
    }
    if (el.closest('[data-page-field-close]')) {
      closeField(true);
      return;
    }
    const calendar = el.closest('.np-picker--float');
    if (fieldPopup && !fieldPopup.panel.contains(el)
      && (!calendar || fieldPopup.panel.querySelector('[data-np-date]')?.getAttribute('aria-controls') !== calendar.id)) {
      closeField();
    }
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
    if (el.closest('[data-page-clear-selection]')) {
      for (const check of pageChecks()) check.checked = false;
      updatePageSelection();
      page.querySelector('[data-site-select-all]')?.focus({ preventScroll: true });
      return;
    }
    const deleteTrigger = el.closest('[data-page-delete-trigger]');
    if (deleteTrigger && !busy) {
      const dialog = page.querySelector('[data-page-dialog="delete"]');
      if (!dialog) return;
      const row = deleteTrigger.closest('[data-page-id]');
      const confirm = dialog.querySelector('[data-page-delete-confirm]');
      const focus = deleteTrigger.closest('details')?.querySelector('summary') ?? deleteTrigger;
      const count = eligiblePageChecks('delete').length;
      if (!row && !count) return;
      confirm.value = deleteTrigger.dataset.pageDeleteTrigger;
      if (row) delete confirm.dataset.pageBulkAction;
      else confirm.dataset.pageBulkAction = 'delete';
      dialog.querySelector('[data-page-delete-target]').textContent = row
        ? row.querySelector('.pg-site-editor__name').textContent
        : page.querySelector('[data-page-selected-count]').dataset.pageSelectedCount.replace('{0}', count);
      closeMenus();
      dialog.showModal();
      dialog.addEventListener('close', () => focus.focus({ preventScroll: true }), { once: true, signal });
      return;
    }
    const trigger = el.closest('[data-page-open]');
    if (trigger && !busy) {
      const action = trigger.dataset.pageOpen;
      if (action === 'quick' || action === 'bulk-quick') {
        event.preventDefault();
        const bulk = action === 'bulk-quick';
        const rows = quickRows().filter(row => bulk
          ? row.querySelector('[data-site-select]')?.checked
          : row === trigger.closest('[data-page-id]'));
        openQuick(rows, bulk, trigger.closest('details')?.querySelector('summary') ?? trigger);
        return;
      }
      const dialog = page.querySelector(`[data-page-dialog="${action}"]`);
      if (!dialog) return;
      event.preventDefault();
      const form = dialog.querySelector('form');
      const row = trigger.closest('[data-page-id]');
      const focus = trigger.closest('details')?.querySelector('summary') ?? trigger;
      selected = row ? {
        id: Number(row.dataset.pageId), version: Number(row.dataset.pageVersion),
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
      return;
    }
    closeMenus(el.closest('[data-site-menu]'));
  }, { signal });

  document.addEventListener('click', event => {
    if (!root.contains(event.target)) closeMenus();
  }, { signal });

  root.addEventListener('submit', event => {
    if (event.target.id === 'site-page-actions') {
      const ids = event.target.querySelector('[data-page-action-ids]');
      ids.replaceChildren();
      const action = event.submitter?.dataset.pageBulkAction;
      if (!action) return;
      const eligible = eligiblePageChecks(action);
      if (!eligible.length) {
        event.preventDefault();
        return;
      }
      for (const check of eligible) {
        const input = document.createElement('input');
        input.type = 'hidden';
        input.name = 'ids';
        input.value = check.value;
        ids.append(input);
      }
      return;
    }
    const form = event.target.closest('[data-page-write]');
    if (!form) return;
    event.preventDefault();
    if (form.reportValidity()) void write(form.closest('dialog'), form, form.dataset.pageWrite);
  }, { signal });

  root.addEventListener('change', event => {
    const all = page.querySelector('[data-site-select-all]');
    if (event.target === all) {
      for (const check of pageChecks()) check.checked = all.checked;
      updatePageSelection();
    } else if (event.target.matches('[data-site-select]')) {
      updatePageSelection();
    }
    if (quick && event.target.matches('[name=status], [data-page-password-toggle]')) syncPassword(quick);
    const group = event.target.closest('[data-page-field]');
    if (group) queueMicrotask(() => summary(group));
  }, { signal });
  root.addEventListener('input', event => {
    const group = event.target.closest('[data-page-field]');
    if (group) summary(group);
    if (quick && event.target.matches('[data-page-parent-search]')) void searchParents(quick);
  }, { signal });

  root.addEventListener('cancel', event => {
    if (busy && event.target.matches('[data-page-dialog]')) event.preventDefault();
  }, { signal, capture: true });

  root.addEventListener('keydown', event => {
    if (event.defaultPrevented || event.isComposing) return;
    if (event.key === 'Enter' && quick && event.target.matches('[data-page-parent-search]')) {
      event.preventDefault();
      void searchParents(quick);
      return;
    }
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

  document.addEventListener('np:content-replaced', () => {
    updatePageSelection();
    if (!quick || quick.dialog.isConnected) return;
    quick.parentRequest?.abort();
    closeField();
    quick = null;
    busy = false;
  }, { signal });

  updatePageSelection();
  const urlIds = new URL(location.href).searchParams.get('quickEdit');
  if (urlIds !== null) {
    const ids = urlIds.split(',');
    const rows = quickRows().filter(row => ids.includes(row.dataset.pageId));
    if (rows.length && page.querySelector('[data-page-dialog="quick"]')) {
      const bulk = ids.length > 1 || history.state?.sitePageBulkQuick === urlIds;
      if (bulk) rows.forEach(row => setChecked(row, true));
      const focus = bulk ? page.querySelector('[data-page-open="bulk-quick"]') : rows[0].querySelector('summary');
      openQuick(rows, bulk, focus);
    } else {
      quickUrl(null);
    }
  }
  return () => controller.abort();
}

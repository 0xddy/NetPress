const fields = ['authorFilter', 'author', 'authorOperator'];
let filterReturn;

export function mountTemplateAuthorFilter(root, signal, remember, visit) {
  const workspace = root.querySelector('[data-np-template-workspace]');
  if (!workspace) return;
  const panel = workspace.querySelector('[data-template-author-panel]');
  const form = panel?.querySelector('form');
  const authorSearch = form?.querySelector('[data-template-author-search]');
  const search = workspace.querySelector('#np-template-search');
  const bar = workspace.querySelector('[data-template-author-bar]');
  const chip = bar?.querySelector('[data-template-edit-author]');
  const toggle = workspace.querySelector('[data-template-author-toggle]');
  const trigger = workspace.querySelector('[data-template-author-trigger]');
  if (!bar || !search) return;
  workspace.dataset.templateAuthorReady = '';

  function filterOptions() {
    const query = authorSearch.value.trim().toLocaleLowerCase();
    const options = [...form.querySelectorAll('[data-template-author-option]')];
    for (const option of options) option.hidden = !option.textContent.trim().toLocaleLowerCase().includes(query);
    form.querySelector('[data-template-author-no-matches]').hidden = options.some(option => !option.hidden);
  }

  function syncReset() {
    const reset = bar.querySelector('[data-template-author-reset]');
    if (!bar.querySelector('[data-template-author-locked]')) return;
    if (search.value.trim()) reset.removeAttribute('aria-disabled');
    else reset.setAttribute('aria-disabled', 'true');
  }
  search.addEventListener('input', syncReset, { signal });
  document.addEventListener('np:content-replaced', syncReset, { signal });

  const returned = filterReturn;
  filterReturn = undefined;
  if (returned?.url === location.href) {
    if (panel && returned.focus) {
      panel.showPopover({ source: chip });
      authorSearch.value = returned.search;
      filterOptions();
      const control = returned.focus === 'author' ? form.querySelector('input[name=author]:checked') : form.elements.namedItem(returned.focus);
      (control ?? authorSearch).focus({ preventScroll: true });
    } else (chip ?? trigger ?? toggle ?? search).focus({ preventScroll: true });
  }

  function change(url, focus, clear = false) {
    const values = new URLSearchParams(url.searchParams);
    if (clear) for (const field of fields) values.delete(field);
    remember(fields, values, () => {
      filterReturn = { url: url.href, focus, search: authorSearch?.value ?? '' };
      visit(url.href, true);
    });
  }

  workspace.addEventListener('click', event => {
    const control = event.target.closest('[data-template-add-author], [data-template-author-clear], [data-template-author-reset], [data-template-author-toggle]');
    if (!control || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    const term = search.value.trim();
    if (control.getAttribute('aria-disabled') === 'true') return;
    if (control === toggle) {
      bar.hidden = !bar.hidden;
      toggle.setAttribute('aria-expanded', String(!bar.hidden));
      if (bar.hidden && panel?.matches(':popover-open')) panel.hidePopover();
      return;
    }
    control.closest('[popover]:popover-open')?.hidePopover();
    const adding = control.hasAttribute('data-template-add-author');
    const url = new URL(control.href);
    if (adding) {
      url.searchParams.delete('author');
      url.searchParams.delete('authorOperator');
    }
    if (term && !control.hasAttribute('data-template-author-reset')) url.searchParams.set('q', term);
    else url.searchParams.delete('q');
    url.searchParams.delete('page');
    change(url, adding ? 'search' : null, !adding);
  }, { signal });

  if (!form) return;
  authorSearch.addEventListener('input', filterOptions, { signal });
  form.addEventListener('change', event => {
    if (event.target.name === 'author' || event.target.name === 'authorOperator') form.requestSubmit();
  }, { signal });
  form.addEventListener('submit', event => {
    event.preventDefault();
    const url = new URL(form.action);
    const values = new URLSearchParams(new FormData(form));
    if (search.value.trim()) values.set('q', search.value.trim());
    else values.delete('q');
    url.search = values.toString();
    change(url, document.activeElement?.name || 'search');
  }, { signal });
  authorSearch.addEventListener('keydown', event => {
    if (event.key === 'Enter') event.preventDefault();
  }, { signal });
  panel.addEventListener('toggle', event => {
    if (event.newState === 'open' && !panel.contains(document.activeElement)) authorSearch.focus({ preventScroll: true });
  }, { signal });
}

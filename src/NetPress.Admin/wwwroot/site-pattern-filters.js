let categorySearch;

export function mountPatternFilters(root, signal, remember) {
  const bar = root.querySelector('[data-pattern-filters]');
  if (!bar) return;

  const form = root.querySelector('#np-pattern-search-form');
  const search = form.elements.namedItem('q');
  const reset = bar.querySelector('[data-pattern-clear=all]');
  const filters = [...bar.querySelectorAll('[data-pattern-filter]')];
  let pendingCategory;

  function updateReset() {
    const active = search.value.trim() || filters.some(filter => form.elements.namedItem(filter.dataset.patternFilter).value !== 'all');
    reset.setAttribute('aria-disabled', String(!active));
  }

  function updateFilter(filter, value) {
    const trigger = filter.querySelector('[data-pattern-filter-trigger]');
    const options = [...filter.querySelectorAll('[data-pattern-filter-option]')];
    const selected = options.find(option => option.dataset.patternFilterOption === value);
    for (const option of options) option.setAttribute('aria-selected', String(option === selected));
    trigger.querySelector('[data-pattern-filter-label]').textContent = selected?.dataset.patternFilterCaption ?? trigger.dataset.patternFilterDefault;
    if (value === 'all') delete trigger.dataset.filtered;
    else trigger.dataset.filtered = 'true';
    filter.querySelector('[data-pattern-clear]').hidden = value === 'all';
    form.elements.namedItem(filter.dataset.patternFilter).value = value;
  }

  function submit(sync) {
    updateReset();
    if (sync) remember(['sync'], new FormData(form), () => form.requestSubmit());
    else form.requestSubmit();
  }

  function focusOption(panel, key) {
    const options = [...panel.querySelectorAll('[data-pattern-filter-option]')];
    const current = options.indexOf(document.activeElement);
    const selected = options.findIndex(option => option.getAttribute('aria-selected') === 'true');
    const index = key === 'Home' ? 0 : key === 'End' ? options.length - 1 : current < 0
      ? Math.max(0, selected) : (current + (key === 'ArrowUp' ? -1 : 1) + options.length) % options.length;
    options[index]?.focus({ preventScroll: true });
  }

  for (const filter of filters) {
    const panel = filter.querySelector('[data-pattern-filter-options]');
    const trigger = filter.querySelector('[data-pattern-filter-trigger]');
    panel.addEventListener('toggle', event => {
      const open = event.newState === 'open';
      trigger.setAttribute('aria-expanded', String(open));
      if (open && !panel.contains(document.activeElement)) focusOption(panel);
    }, { signal });
  }

  bar.addEventListener('keydown', event => {
    const panel = event.target.closest('[data-pattern-filter-options]:popover-open');
    if (panel && event.key === 'Escape') {
      event.preventDefault();
      panel.hidePopover();
      panel.closest('[data-pattern-filter]').querySelector('[data-pattern-filter-trigger]').focus();
      return;
    }
    if (panel && event.key === ' ' && event.target.matches('[data-pattern-filter-option]')) {
      event.preventDefault();
      event.target.click();
      return;
    }
    if (!['ArrowDown', 'ArrowUp', 'Home', 'End'].includes(event.key)) return;
    if (panel) {
      event.preventDefault();
      focusOption(panel, event.key);
    } else if (event.target.matches('[data-pattern-filter-trigger]')) {
      event.preventDefault();
      const next = document.getElementById(event.target.getAttribute('popovertarget'));
      next.showPopover({ source: event.target });
      focusOption(next, event.key);
    }
  }, { signal });

  bar.addEventListener('click', event => {
    const control = event.target.closest('[data-pattern-filter-option], [data-pattern-clear]');
    if (!control || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    event.stopPropagation();
    if (control.getAttribute('aria-disabled') === 'true') return;
    const filter = control.closest('[data-pattern-filter]');
    if (filter) {
      const value = control.dataset.patternFilterOption ?? 'all';
      updateFilter(filter, value);
      if (!control.hasAttribute('data-pattern-filter-option')) filter.querySelector('[data-pattern-filter-trigger]').focus();
      submit(filter.dataset.patternFilter === 'sync');
      return;
    }
    for (const item of filters) updateFilter(item, 'all');
    search.value = '';
    reset.focus({ preventScroll: true });
    submit(true);
  }, { signal });

  root.addEventListener('click', event => {
    const link = event.target.closest('[data-pattern-catalog-category]');
    if (!link || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    if (link.href === location.href) {
      event.preventDefault();
      return;
    }
    pendingCategory = link.href;
    categorySearch = undefined;
  }, { signal });
  search.addEventListener('input', event => {
    updateReset();
    if (!pendingCategory) return;
    // 导航中的旧表单仍可输入，等目标分类的表单就绪后再提交。
    categorySearch = { href: pendingCategory, value: search.value };
    event.stopPropagation();
  }, { signal });
  search.addEventListener('keydown', event => {
    if (pendingCategory && event.key === 'Enter') event.preventDefault();
  }, { signal });
  search.addEventListener('keyup', event => {
    if (!pendingCategory || event.key !== 'Escape') return;
    search.value = '';
    categorySearch = undefined;
    updateReset();
    event.stopPropagation();
  }, { signal });

  const replay = categorySearch;
  categorySearch = undefined;
  if (replay?.href === location.href && replay.value) {
    search.value = replay.value;
    search.focus({ preventScroll: true });
    form.requestSubmit();
  }
  document.addEventListener('np:content-replaced', updateReset, { signal });
  updateReset();
}

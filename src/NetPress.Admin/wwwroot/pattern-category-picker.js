const pickerSelector = '[data-pattern-category-picker]';
const separator = /[,\uFF0C]/;

export function mountPatternCategoryPickers(root, signal) {
  const mounted = new WeakSet();
  function mount(picker) {
    if (mounted.has(picker)) return;
    mounted.add(picker);
    setupPicker(picker, signal);
  }

  for (const picker of root.querySelectorAll(pickerSelector)) mount(picker);
  const observer = new MutationObserver(records => {
    for (const record of records) {
      for (const node of record.addedNodes) {
        if (!(node instanceof Element)) continue;
        if (node.matches(pickerSelector)) mount(node);
        for (const picker of node.querySelectorAll(pickerSelector)) mount(picker);
      }
    }
  });
  observer.observe(root, { childList: true, subtree: true });
  signal.addEventListener('abort', () => observer.disconnect(), { once: true });
}

function setupPicker(picker, signal) {
  const input = picker.querySelector('[data-pattern-category-input]');
  const list = picker.querySelector('[data-pattern-category-suggestions]');
  const template = picker.querySelector('[data-pattern-category-template]');
  const source = picker.querySelector('[data-pattern-category-choices]');
  const fallback = picker.querySelector('[data-pattern-category-fallback]');
  const key = name => name.toLowerCase();
  const choices = new Map(Array.from(source.options, option => [key(option.value), option.value]));
  const selected = new Map();
  for (const token of picker.querySelectorAll('[data-pattern-category-token]')) {
    selected.set(key(token.querySelector('input').value), token);
    token.querySelector('[data-pattern-category-remove]').hidden = false;
  }

  const allowNew = picker.dataset.allowNew === 'true';
  let active = -1;
  if (fallback) {
    const id = fallback.id;
    fallback.removeAttribute('id');
    fallback.disabled = fallback.hidden = true;
    if (id) input.id = id;
    input.disabled = input.hidden = false;
    if (fallback.value) {
      input.value = fallback.value;
      fallback.value = '';
    }
  }
  input.removeAttribute('list');
  input.setAttribute('role', 'combobox');
  input.setAttribute('aria-autocomplete', 'list');
  input.setAttribute('aria-controls', list.id);
  closeList();

  function setActive(index) {
    active = index;
    for (const [at, option] of Array.from(list.children).entries()) {
      option.setAttribute('aria-selected', String(at === active));
    }
    const option = list.children[active];
    if (option) {
      input.setAttribute('aria-activedescendant', option.id);
      option.scrollIntoView({ block: 'nearest' });
    } else {
      input.removeAttribute('aria-activedescendant');
    }
  }

  function closeList() {
    list.hidden = true;
    input.setAttribute('aria-expanded', 'false');
    setActive(-1);
  }

  function showSuggestions() {
    const query = key(input.value.trim());
    const options = [...choices].filter(([name]) => !selected.has(name) && name.includes(query));
    list.replaceChildren(...options.map(([, name], index) => {
      const option = document.createElement('li');
      option.id = `${list.id}-${index}`;
      option.className = 'pg-pattern-category-picker__option';
      option.setAttribute('role', 'option');
      option.textContent = name;
      return option;
    }));
    list.hidden = options.length === 0;
    input.setAttribute('aria-expanded', String(!list.hidden));
    setActive(-1);
  }

  function insertToken(name) {
    const fragment = template.content.cloneNode(true);
    const token = fragment.querySelector('[data-pattern-category-token]');
    token.querySelector('[data-pattern-category-name]').textContent = name;
    token.querySelector('input').value = name;
    const remove = token.querySelector('[data-pattern-category-remove]');
    remove.hidden = false;
    remove.setAttribute('aria-label', picker.dataset.removeLabel.replace('{0}', () => name));
    input.before(fragment);
    selected.set(key(name), token);
  }

  function commit(value = input.value, exact = false) {
    const text = value.trim();
    if (!text) {
      input.setCustomValidity('');
      return true;
    }
    const names = exact || choices.has(key(text)) ? [text] : text.split(separator).map(name => name.trim()).filter(Boolean);
    const additions = new Map();
    for (const name of names) {
      const normalized = key(name);
      if (selected.has(normalized)) continue;
      if (name.length > input.maxLength) {
        input.setCustomValidity(picker.dataset.invalidLabel);
        return false;
      }
      const known = choices.get(normalized);
      if (!known && !allowNew) {
        input.setCustomValidity(picker.dataset.unknownLabel);
        return false;
      }
      additions.set(normalized, known ?? name);
    }
    if (selected.size + additions.size > 100) {
      input.setCustomValidity(picker.dataset.limitLabel);
      return false;
    }
    for (const name of additions.values()) insertToken(name);
    input.value = '';
    input.setCustomValidity('');
    if (document.activeElement === input) showSuggestions();
    return true;
  }

  input.addEventListener('focus', showSuggestions, { signal });
  input.addEventListener('blur', () => {
    commit();
    closeList();
  }, { signal });
  input.addEventListener('input', () => {
    input.setCustomValidity('');
    showSuggestions();
  }, { signal });
  input.addEventListener('beforeinput', event => {
    if (event.isComposing || event.inputType !== 'insertText' || !separator.test(event.data ?? '')) return;
    event.preventDefault();
    if (!commit()) input.reportValidity();
  }, { signal });

  input.addEventListener('keydown', event => {
    if (event.isComposing || event.keyCode === 229) return;
    if (event.key === 'Escape' && !list.hidden) {
      event.preventDefault();
      closeList();
    } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      if (list.hidden) showSuggestions();
      if (list.hidden) return;
      event.preventDefault();
      if (event.key === 'ArrowDown') setActive(Math.min(active + 1, list.children.length - 1));
      else setActive(active < 0 ? list.children.length - 1 : Math.max(active - 1, 0));
    } else if (event.key === 'Enter' || separator.test(event.key)) {
      event.preventDefault();
      const option = list.children[active];
      if (!commit(option?.textContent ?? input.value, Boolean(option))) input.reportValidity();
    } else if (event.key === 'Backspace' && !input.value && selected.size > 0) {
      const [name, token] = [...selected].at(-1);
      token.remove();
      selected.delete(name);
      showSuggestions();
    }
  }, { signal });

  list.addEventListener('pointerdown', event => event.preventDefault(), { signal });
  list.addEventListener('click', event => {
    const option = event.target.closest('[role="option"]');
    if (option && !commit(option.textContent, true)) input.reportValidity();
  }, { signal });
  picker.addEventListener('click', event => {
    const remove = event.target.closest('[data-pattern-category-remove]');
    if (!remove) return;
    const token = remove.closest('[data-pattern-category-token]');
    selected.delete(key(token.querySelector('input').value));
    token.remove();
    input.setCustomValidity('');
    input.focus();
  }, { signal });
  input.form?.addEventListener('submit', event => {
    if (commit()) return;
    event.preventDefault();
    input.reportValidity();
  }, { signal });
}

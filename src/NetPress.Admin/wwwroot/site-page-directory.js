const property = '[data-site-page-property]';

function updateMoveButtons(list) {
  const rows = [...list.querySelectorAll(property)];
  for (const [index, row] of rows.entries()) {
    row.querySelector('[data-site-page-move=up]').setAttribute('aria-disabled', String(index === 0));
    row.querySelector('[data-site-page-move=down]').setAttribute('aria-disabled', String(index === rows.length - 1));
  }
}

export function initSitePageDirectory(page, signal) {
  page.dataset.sitePageDirectoryReady = '';
  let dragged = null;
  let target = null;

  function clearDropTarget() {
    target?.removeAttribute('data-site-page-drop');
    target = null;
  }

  function endDrag() {
    dragged?.removeAttribute('data-site-page-property-dragging');
    dragged = null;
    clearDropTarget();
  }

  page.addEventListener('click', event => {
    const button = event.target.closest('[data-site-page-move]');
    if (!button || button.getAttribute('aria-disabled') === 'true') return;
    const row = button.closest(property);
    const up = button.dataset.sitePageMove === 'up';
    const adjacent = up ? row.previousElementSibling : row.nextElementSibling;
    if (!adjacent?.matches(property)) return;
    if (up) adjacent.before(row);
    else adjacent.after(row);
    updateMoveButtons(row.parentElement);
    button.focus({ preventScroll: true });
  }, { signal });

  page.addEventListener('dragstart', event => {
    const handle = event.target.closest('[data-site-page-property-handle]');
    if (!handle || !event.dataTransfer) return;
    dragged = handle.closest(property);
    dragged.dataset.sitePagePropertyDragging = '';
    event.dataTransfer.setData('text/plain', dragged.querySelector('input').value);
    event.dataTransfer.effectAllowed = 'move';
  }, { signal });

  page.addEventListener('dragover', event => {
    if (!dragged) return;
    const row = event.target.closest(property);
    if (row !== target) clearDropTarget();
    if (!row || row === dragged || row.parentElement !== dragged.parentElement) return;
    event.preventDefault();
    event.dataTransfer.dropEffect = 'move';
    const { top, height } = row.getBoundingClientRect();
    row.dataset.sitePageDrop = event.clientY < top + height / 2 ? 'before' : 'after';
    target = row;
  }, { signal });

  page.addEventListener('drop', event => {
    if (!dragged) return;
    const row = event.target.closest(property);
    if (row && row === target) {
      event.preventDefault();
      if (row.dataset.sitePageDrop === 'before') row.before(dragged);
      else row.after(dragged);
      updateMoveButtons(row.parentElement);
    }
    endDrag();
  }, { signal });

  page.addEventListener('dragend', endDrag, { signal });
  page.addEventListener('submit', event => {
    if (!event.target.matches('[data-site-page-filters]')) return;
    const trash = event.target.querySelector('[data-site-trash-filter]');
    if (trash) trash.disabled = event.target.querySelector('[name=pageStatus]:checked') !== null;
  }, { signal });
  signal.addEventListener('abort', () => {
    endDrag();
    delete page.dataset.sitePageDirectoryReady;
  }, { once: true });
}

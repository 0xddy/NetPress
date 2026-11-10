const property = '[data-site-page-property]';
const minimumPreviewWidth = 320;
let previewWidth;

export function mountPagePreview(root, signal) {
  const preview = root.querySelector('[data-site-page-preview]');
  if (!preview) {
    previewWidth = undefined;
    return;
  }
  const canvas = preview.querySelector('[data-site-page-canvas]');
  const template = canvas.querySelector('[data-site-page-preview-template]');
  const handle = canvas.querySelector('[data-site-page-resize]');
  const desktop = matchMedia('(min-width: 783px)');
  const direction = getComputedStyle(preview).direction === 'rtl' ? -1 : 1;
  let drag;

  function updateSize() {
    const maximum = preview.clientWidth;
    if (!maximum) return;
    const minimum = Math.min(minimumPreviewWidth, maximum);
    const width = Math.min(maximum, Math.max(minimum, previewWidth ?? maximum));
    canvas.style.setProperty('--np-page-preview-width', width + 'px');
    canvas.style.setProperty('--np-page-preview-height', Math.round(preview.clientHeight * width / maximum) + 'px');
    handle.hidden = maximum <= minimum;
    handle.setAttribute('aria-valuemin', String(minimum));
    handle.setAttribute('aria-valuemax', String(maximum));
    handle.setAttribute('aria-valuenow', String(Math.round(width)));
  }

  function setWidth(width) {
    const maximum = preview.clientWidth;
    previewWidth = width >= maximum ? undefined : Math.max(Math.min(minimumPreviewWidth, maximum), Math.round(width));
    updateSize();
  }

  function updateViewport() {
    const current = canvas.querySelector('iframe');
    if (desktop.matches) {
      const src = template.dataset.sitePagePreviewTemplate;
      if (current?.getAttribute('src') !== src) {
        // 每个预览创建新的浏览上下文，选页时不在浏览器历史里插入 iframe 导航。
        const frame = template.content.firstElementChild.cloneNode(true);
        frame.src = src;
        frame.dataset.sitePagePreviewSrc = src;
        current?.remove();
        canvas.prepend(frame);
      }
      updateSize();
    } else {
      current?.remove();
    }
  }

  handle.addEventListener('keydown', event => {
    if (event.key !== 'ArrowLeft' && event.key !== 'ArrowRight') return;
    event.preventDefault();
    const delta = (event.shiftKey ? 100 : 20) * (event.key === 'ArrowLeft' ? direction : -direction);
    setWidth(Number(handle.getAttribute('aria-valuenow')) + delta);
  }, { signal });
  handle.addEventListener('pointerdown', event => {
    if (event.button !== 0 || !event.isPrimary) return;
    drag = { id: event.pointerId, x: event.clientX, width: Number(handle.getAttribute('aria-valuenow')) };
    canvas.dataset.sitePageResizing = '';
    handle.setPointerCapture(drag.id);
  }, { signal });
  handle.addEventListener('pointermove', event => {
    if (event.pointerId === drag?.id) setWidth(drag.width + (drag.x - event.clientX) * direction * 2);
  }, { signal });
  handle.addEventListener('lostpointercapture', () => {
    drag = undefined;
    delete canvas.dataset.sitePageResizing;
  }, { signal });
  desktop.addEventListener('change', updateViewport, { signal });
  if (window.ResizeObserver) {
    const observer = new ResizeObserver(updateSize);
    observer.observe(preview);
    signal.addEventListener('abort', () => observer.disconnect(), { once: true });
  }
  updateViewport();
}

export function retainPageSearch(page, target) {
  const link = target.closest('[data-site-page-pick], [data-site-page-canvas-edit], [data-page-id] a[data-enhance-nav=false]');
  if (!link) return;
  const url = new URL(link.href);
  const back = url.searchParams.get('siteEditorBack');
  const directory = back ? new URL(back, location.origin) : url;
  const search = page.querySelector('[role=search] input[name=q]').value.trim();
  if ((directory.searchParams.get('q') ?? '') === search) return;
  if (search) directory.searchParams.set('q', search);
  else directory.searchParams.delete('q');
  directory.searchParams.delete('page');
  if (back) url.searchParams.set('siteEditorBack', directory.pathname + directory.search);
  link.href = url.href;
}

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

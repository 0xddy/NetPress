const property = '[data-site-page-property]';
const minimumPreviewWidth = 320;
const previewReferenceWidth = 1300;
const previewPhoneAspectRatio = 9 / 19.5;
const editSnapRemainder = 200;
let previewWidth;

export function mountDirectoryCanvas(root, signal) {
  const preview = root.querySelector('[data-site-page-preview]');
  if (!preview) {
    previewWidth = undefined;
    return;
  }
  const canvas = preview.querySelector('[data-site-page-canvas]');
  const template = canvas.querySelector('[data-site-page-preview-template]');
  const loading = canvas.querySelector('[data-site-page-preview-loading]');
  const handle = canvas.querySelector('[data-site-page-resize]');
  const desktop = matchMedia('(min-width: 783px)');
  const direction = getComputedStyle(preview).direction === 'rtl' ? -1 : 1;
  let drag;

  function clearDrag() {
    const active = drag;
    if (!active) return;
    drag = undefined;
    delete canvas.dataset.sitePageResizing;
    if (handle.hasPointerCapture(active.id)) handle.releasePointerCapture(active.id);
    return active;
  }

  function updateSize() {
    const maximum = preview.clientWidth;
    if (drag && drag.maximum !== maximum) clearDrag();
    if (!maximum) return;
    const minimum = Math.min(minimumPreviewWidth, maximum);
    const width = drag?.current ?? Math.min(maximum, Math.max(minimum, previewWidth ?? maximum));
    const height = preview.clientHeight;
    const ratio = maximum / (height || 1);
    const phoneWeight = 1 - Math.max(0, Math.min(1, (width - minimumPreviewWidth) / (previewReferenceWidth - minimumPreviewWidth)));
    const canvasHeight = width >= maximum ? height : Math.min(height, width / (ratio + (previewPhoneAspectRatio - ratio) * phoneWeight));
    canvas.style.setProperty('--np-page-preview-width', width + 'px');
    canvas.style.setProperty('--np-page-preview-height', Math.round(canvasHeight) + 'px');
    handle.hidden = maximum <= minimum;
    handle.setAttribute('aria-valuemin', String(minimum));
    handle.setAttribute('aria-valuemax', String(maximum));
    handle.setAttribute('aria-valuenow', String(Math.min(maximum, Math.round(width))));
  }

  function setWidth(width) {
    const maximum = preview.clientWidth;
    previewWidth = width >= maximum ? undefined : Math.max(Math.min(minimumPreviewWidth, maximum), Math.round(width));
    updateSize();
  }

  function watchFrame(frame) {
    if (!loading) return;
    const content = frame.contentDocument;
    loading.hidden = content?.readyState === 'complete' && content.URL !== 'about:blank';
    if (!loading.hidden) {
      frame.addEventListener('load', () => { loading.hidden = true; }, { once: true, signal });
    }
  }

  function updateViewport() {
    const current = canvas.querySelector('iframe');
    if (desktop.matches) {
      const src = template.dataset.sitePagePreviewTemplate;
      if (!src) current?.remove();
      else if (current?.getAttribute('src') !== src) {
        // 每个预览创建新的浏览上下文，选页时不在浏览器历史里插入 iframe 导航。
        const frame = template.content.firstElementChild.cloneNode(true);
        frame.src = src;
        frame.dataset.sitePagePreviewSrc = src;
        watchFrame(frame);
        current?.remove();
        canvas.prepend(frame);
      } else {
        watchFrame(current);
      }
      updateSize();
    } else {
      clearDrag();
      current?.remove();
    }
  }

  handle.addEventListener('keydown', event => {
    if (drag) {
      if (event.key === 'Escape') {
        event.preventDefault();
        clearDrag();
        updateSize();
      }
      return;
    }
    if (event.key !== 'ArrowLeft' && event.key !== 'ArrowRight') return;
    event.preventDefault();
    const delta = (event.shiftKey ? 100 : 20) * (event.key === 'ArrowLeft' ? direction : -direction);
    setWidth(Number(handle.getAttribute('aria-valuenow')) + delta);
  }, { signal });
  handle.addEventListener('pointerdown', event => {
    const maximum = preview.clientWidth;
    if (drag || !desktop.matches || maximum <= minimumPreviewWidth || event.button !== 0 || !event.isPrimary) return;
    const width = Number(handle.getAttribute('aria-valuenow'));
    drag = { id: event.pointerId, x: event.clientX, width, current: width, maximum };
    canvas.dataset.sitePageResizing = '';
    handle.setPointerCapture(drag.id);
  }, { signal });
  canvas.addEventListener('dragstart', event => {
    if (drag) event.preventDefault();
  }, { signal });
  handle.addEventListener('pointermove', event => {
    if (event.pointerId !== drag?.id) return;
    const maximum = preview.clientWidth;
    if (maximum !== drag.maximum) {
      updateSize();
      return;
    }
    const bounds = preview.getBoundingClientRect();
    const viewport = document.documentElement.clientWidth;
    const edge = direction === 1 ? bounds.right : viewport - bounds.left;
    const limit = Math.min(maximum * 1.5, edge);
    const distance = (drag.x - event.clientX) * direction;
    const toDefault = (maximum - drag.width) / 2;
    const delta = distance > toDefault ? distance + toDefault : distance * 2;
    drag.current = Math.round(Math.min(limit, Math.max(Math.min(minimumPreviewWidth, maximum), drag.width + delta)));
    updateSize();
  }, { signal });
  function endDrag(event, released) {
    if (event.pointerId !== drag?.id) return;
    const { current, maximum: startMaximum } = clearDrag();
    const maximum = preview.clientWidth;
    if (!released || !desktop.matches || !maximum || maximum !== startMaximum) {
      updateSize();
      return;
    }
    const edit = canvas.querySelector('[data-site-page-canvas-edit]');
    if (current > maximum && edit && document.documentElement.clientWidth - current <= editSnapRemainder) {
      edit.click();
      return;
    }
    setWidth(current);
  }
  handle.addEventListener('pointerup', event => endDrag(event, true), { signal });
  handle.addEventListener('pointercancel', event => endDrag(event, false), { signal });
  handle.addEventListener('lostpointercapture', event => endDrag(event, false), { signal });
  desktop.addEventListener('change', updateViewport, { signal });
  signal.addEventListener('abort', clearDrag, { once: true });
  if (window.ResizeObserver) {
    const observer = new ResizeObserver(updateSize);
    observer.observe(preview);
    signal.addEventListener('abort', () => observer.disconnect(), { once: true });
  }
  updateViewport();
}

export function retainDirectorySearch(page, target, selectors) {
  const link = target.closest(selectors);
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

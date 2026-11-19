/** 弹层跟随所属编辑画布，返回文章时可继续使用原外壳。 */
export function popoverSlot(anchor?: Element | null): HTMLElement {
  const doc = anchor?.ownerDocument ?? document;
  const shell = anchor?.closest(".npe-app") ?? doc.querySelector(".npe-app:not([inert])");
  return shell?.querySelector<HTMLElement>(":scope > .npe-app__popovers") ?? doc.body;
}

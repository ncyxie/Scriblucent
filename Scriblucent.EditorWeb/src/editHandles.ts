let nextHandle = 0;

/** The same contrast edge and accent ramp for every document resize handle. */
export function editHandleSvg(path: string): string {
  const gradient = `edit-handle-${++nextHandle}`;
  return `<svg viewBox="0 0 22 22" aria-hidden="true"><defs><linearGradient id="${gradient}" gradientUnits="userSpaceOnUse" x1="0" y1="0" x2="0" y2="22">`
    + '<stop offset="0" stop-color="var(--rim-top,var(--link))"/><stop offset=".42" stop-color="var(--rim-body,var(--link))"/><stop offset="1" stop-color="var(--rim-bottom,var(--link))"/></linearGradient></defs>'
    + `<path class="handle-contrast" d="${path}"/><path class="handle-accent" d="${path}" stroke="url(#${gradient})"/></svg>`;
}

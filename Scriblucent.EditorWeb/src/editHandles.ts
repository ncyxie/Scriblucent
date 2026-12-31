let nextHandle = 0;

/** The directional accent ramp for picture corner resize arcs. */
export function editHandleSvg(path: string): string {
  const gradient = `edit-handle-${++nextHandle}`;
  return `<svg viewBox="0 0 24 24" aria-hidden="true"><defs><linearGradient id="${gradient}" gradientUnits="userSpaceOnUse" x1="12" y1="4" x2="12" y2="20">`
    + '<stop offset="0" stop-color="var(--rim-top,var(--link))"/><stop offset=".42" stop-color="var(--rim-body,var(--link))"/><stop offset="1" stop-color="var(--rim-bottom,var(--link))"/></linearGradient></defs>'
    + `<path class="handle-accent" d="${path}" stroke="url(#${gradient})"/></svg>`;
}

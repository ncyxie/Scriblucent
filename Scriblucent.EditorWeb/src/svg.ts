const Units: Record<string, number> = { px: 1, pt: 4 / 3, pc: 16, in: 96, cm: 96 / 2.54, mm: 9.6 / 2.54 };
/** The longer side of the drawn picture, sharp at any size a note shows or prints it. */
const LongerSide = 2000;

/** The size an SVG has by itself, in CSS pixels: its own, or its view box's. */
export function svgSize(root: Element): { width: number; height: number; box: boolean } {
  const length = (name: string) => {
    const [, value, unit] = /^\s*\+?([\d.]+)\s*(px|pt|pc|in|cm|mm)?\s*$/.exec(root.getAttribute(name) ?? '') ?? [];
    return Number(value) * Units[unit ?? 'px'] || 0;
  };
  const [, , w = 0, h = 0] = (root.getAttribute('viewBox') ?? '').trim().split(/[\s,]+/).map(Number);
  const box = w > 0 && h > 0;
  const width = length('width'), height = length('height');
  if (width && height) return { width, height, box };
  if (!box) return { width: width || 300, height: height || 150, box };
  return width ? { width, height: width * h / w, box } : height ? { width: height * w / h, height, box } : { width: w, height: h, box };
}

/** An SVG drawn once as a PNG. As a picture it runs no script and reads nothing outside itself. */
export async function drawSvg(base64: string) {
  let text = new TextDecoder().decode(Uint8Array.from(atob(base64), c => c.charCodeAt(0)));
  if (!/<svg[^>]*\sxmlns\s*=/.test(text)) text = text.replace(/<svg\b/, '<svg xmlns="http://www.w3.org/2000/svg"');
  const root = new DOMParser().parseFromString(text, 'image/svg+xml').documentElement as unknown as SVGSVGElement;
  if (root.localName !== 'svg') throw Error('Not an SVG picture');
  const { width, height, box } = svgSize(root), scale = LongerSide / Math.max(width, height);
  const canvas = document.createElement('canvas');
  canvas.width = Math.max(1, Math.round(width * scale)); canvas.height = Math.max(1, Math.round(height * scale));
  if (!box) root.setAttribute('viewBox', `0 0 ${width} ${height}`);
  root.setAttribute('width', String(canvas.width)); root.setAttribute('height', String(canvas.height));
  for (const name of ['width', 'height', 'max-width', 'max-height']) root.style?.removeProperty(name);
  const image = new Image();
  image.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(new XMLSerializer().serializeToString(root));
  await image.decode();
  canvas.getContext('2d')!.drawImage(image, 0, 0, canvas.width, canvas.height);
  return { data: canvas.toDataURL('image/png').split(',')[1], width, height };
}

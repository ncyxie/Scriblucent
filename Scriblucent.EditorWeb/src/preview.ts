import { getDocument, GlobalWorkerOptions, type PDFDocumentProxy, type PDFDocumentLoadingTask, type RenderTask } from 'pdfjs-dist';
import { noteOptions } from './options';
import { smoothWheel } from './wheel';
GlobalWorkerOptions.workerSrc = 'pdfjs/pdf.worker.min.mjs';
const web = (window as unknown as { chrome: { webview: { postMessage: (v: unknown) => void; addEventListener: (name: string, f: (event: MessageEvent) => void) => void } } }).chrome.webview;
let pdf: PDFDocumentProxy | null = null, task: RenderTask | null = null, page = 1, zoom = 1, serial = 0;
let loading: PDFDocumentLoadingTask | null = null;
const content = document.querySelector<HTMLElement>('#content')!, tools = document.querySelector<HTMLElement>('#tools')!, status = document.querySelector<HTMLElement>('#status')!;
smoothWheel(content);
let labels: Record<string, string> = {};
const label = (key: string, fallback: string) => labels[key] ?? fallback;
function button(text: string, title: string, action: () => void) { const b = document.createElement('button'); b.textContent = text; b.title = title; b.setAttribute('aria-label', title); b.onclick = action; tools.append(b); return b; }
const indicator = document.createElement('span');
async function render() {
  if (!pdf) return; const generation = ++serial; task?.cancel();
  try {
    const sheet = await pdf.getPage(page); if (generation !== serial) return;
    const viewport = sheet.getViewport({ scale: 1 }); const ratio = Math.min(2, devicePixelRatio || 1), scale = Math.max(.1, (content.clientWidth - 32) / viewport.width) * zoom;
    const target = sheet.getViewport({ scale: scale * ratio }); const canvas = document.createElement('canvas'); canvas.width = Math.ceil(target.width); canvas.height = Math.ceil(target.height); canvas.style.width = `${target.width / ratio}px`; canvas.style.height = `${target.height / ratio}px`;
    const context = canvas.getContext('2d')!; task = sheet.render({ canvas, canvasContext: context, viewport: target }); await task.promise;
    if (generation === serial) { content.replaceChildren(canvas); indicator.textContent = `${page} / ${pdf.numPages}`; content.scrollTop = 0; }
    sheet.cleanup();
  } catch (error) { if (generation === serial && (error as Error).name !== 'RenderingCancelledException') { status.textContent = label('attachmentUnavailable', 'Preview unavailable. You can still save or open the original file.'); content.replaceChildren(status); } }
}
web.addEventListener('message', async event => {
  const { src, mime, options } = event.data; labels = options.menuStrings ?? {};
  noteOptions.reducedMotion = options.reducedMotion === true;
  for (const [name, value] of Object.entries(options.theme ?? {})) document.documentElement.style.setProperty(`--${name}`, String(value));
  web.postMessage('styled');
  if (mime === 'application/pdf') {
    tools.hidden = false;
    const previous = button('‹', label('previousPage', 'Previous page'), () => { if (page > 1) { page--; void render(); } });
    tools.append(indicator); const next = button('›', label('nextPage', 'Next page'), () => { if (pdf && page < pdf.numPages) { page++; void render(); } });
    button('−', label('zoomOut', 'Zoom out'), () => { zoom = Math.max(.5, zoom - .25); void render(); });
    button('+', label('zoomIn', 'Zoom in'), () => { zoom = Math.min(3, zoom + .25); void render(); });
    previous.disabled = next.disabled = true;
    try { loading = getDocument({ url: src, enableXfa: false, cMapUrl: 'pdfjs/cmaps/', cMapPacked: true, standardFontDataUrl: 'pdfjs/standard_fonts/', wasmUrl: 'pdfjs/wasm/' }); pdf = await loading.promise; previous.disabled = next.disabled = false; await render(); }
    catch { status.textContent = label('attachmentUnavailable', 'Preview unavailable. You can still save or open the original file.'); }
  } else if (mime === 'video/mp4' || mime === 'video/webm') {
    const video = document.createElement('video'); video.controls = true; video.preload = 'metadata'; video.src = src;
    video.addEventListener('error', () => { status.textContent = label('attachmentCannotPlay', 'This format cannot be played here. Save a copy or open it in another app.'); content.replaceChildren(status); }); content.replaceChildren(video);
  }
});
let frame = 0; new ResizeObserver(() => { cancelAnimationFrame(frame); frame = requestAnimationFrame(() => { if (pdf) void render(); }); }).observe(content);
document.addEventListener('keydown', event => { if (event.key === 'Escape') { event.preventDefault(); web.postMessage('close'); } });
document.addEventListener('wheel', event => { if (event.ctrlKey && pdf) { event.preventDefault(); zoom = Math.max(.5, Math.min(3, zoom + (event.deltaY < 0 ? .25 : -.25))); void render(); } }, { passive: false });
window.addEventListener('pagehide', () => { serial++; task?.cancel(); void loading?.destroy(); });
web.postMessage('ready');

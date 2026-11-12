import { Plugin } from '@tiptap/pm/state';
import { Decoration, DecorationSet, type EditorView } from '@tiptap/pm/view';
import { noteOptions } from './options';
import { TextBlockSelector } from './textBlocks';

export interface Exclusion { left: number; top: number; right: number; bottom: number; full: boolean }
export interface WrapBand { top: number; bottom: number; left: number; right: number }

/** Merge overlapping picture rectangles, never individual text lines or glyphs. */
export function wrapBands(rects: Exclusion[], width: number): WrapBand[] {
  const bands: WrapBand[] = [];
  for (const r of [...rects].sort((a,b) => a.top - b.top)) {
    const previous = bands.at(-1);
    let left = 0, right = 0;
    if (r.full) left = width;
    else if (width - r.right >= r.left) left = Math.max(0, r.right);
    else right = Math.max(0, width - r.left);
    if (previous && r.top < previous.bottom) {
      previous.bottom = Math.max(previous.bottom, r.bottom); previous.left = Math.max(previous.left,left); previous.right = Math.max(previous.right,right);
    } else bands.push({ top: Math.max(0,r.top), bottom: Math.max(0,r.bottom), left, right });
  }
  for (const b of bands) {
    b.left = Math.min(width,b.left); b.right = Math.min(width,b.right);
    if (width - b.left - b.right < 24) { b.left = width; b.right = 0; }
  }
  return bands;
}

const schedules = new WeakMap<EditorView, (immediate?:boolean) => void>();
export function refreshImageWrap(view: EditorView, immediate=false) { schedules.get(view)?.(immediate); }

/** Native floats consume rectangular exclusion bands; pictures remain at their authored offsets.
 * A cleared float per band avoids float-box collisions moving overlapping pictures themselves.
 * In a note without pictures, typing does no wrap work once the last bands are cleared. */
export function imageWrapPlugin(hasPictures: () => boolean, refreshChrome: (full?: boolean) => void) {
  return new Plugin<DecorationSet>({
    state: {
      init: () => DecorationSet.empty,
      apply(tr, previous) {
        const groups = tr.getMeta('pictureWrap') as { pos: number; width: number; bands: WrapBand[] }[] | undefined;
        if (!groups) return previous.map(tr.mapping,tr.doc);
        const decorations: Decoration[] = [];
        for (const group of groups) {
          let end = 0;
          for (const [index, band] of group.bands.entries()) {
            const gap = Math.max(0, band.top - end), height = Math.max(0, band.bottom - end);
            let first = true;
            for (const [side, width] of [['left',band.left],['right',band.right]] as const) {
              if (width <= 0) continue;
              const clear = first; first = false;
              const key = `${group.pos}:${index}:${side}:${width}:${height}:${gap}`;
              decorations.push(Decoration.widget(group.pos, () => {
                const float = document.createElement('span'); float.className = 'picture-wrap-band'; float.contentEditable = 'false';
                float.style.cssText = `float:${side};clear:${clear ? 'both' : 'none'};width:${width}px;height:${height}px;shape-outside:inset(${gap}px 0 0 0);pointer-events:none;user-select:none`;
                return float;
              },{ side: -1, key, ignoreSelection: true }));
            }
            end = band.bottom;
          }
        }
        return DecorationSet.create(tr.doc,decorations);
      },
    },
    props: { decorations(state) { return this.getState(state); } },
    view(view) {
      let frame = 0, destroyed = false, signature = '';
      const schedule = (immediate=false) => {
        if (destroyed) return;
        if (immediate) { cancelAnimationFrame(frame); frame=0; layout(); }
        else if (!frame) frame = requestAnimationFrame(layout);
      };
      const layout = () => {
        frame = 0; if (destroyed) return;
        if (!hasPictures() && signature === '[]') return;
        refreshChrome();
        const root = view.dom, zoom = noteOptions.zoom;
        const groups = new Map<HTMLElement,{ pos: number; width: number; rects: Exclusion[] }>();
        for (const picture of root.querySelectorAll<HTMLElement>('.note-picture[data-wrap="square"],.note-picture[data-wrap="topBottom"]')) {
          if (picture.dataset.positioning === 'canvas') continue; // Wait for coordinate conversion on load.
          const scope = picture.closest<HTMLElement>('td,th,[data-note-column],.note-callout-body,[data-toggle-body]') ?? root;
          let group = groups.get(scope);
          if (!group) {
            const style = getComputedStyle(scope);
            group = { pos: scope === root ? 0 : view.posAtDOM(scope,0),
              width: scope.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight), rects: [] };
            groups.set(scope,group);
          }
          const bounds = scope.getBoundingClientRect(), style = getComputedStyle(scope);
          const box = picture.querySelector<HTMLElement>('.picture-box')!.getBoundingClientRect();
          const paragraph = picture.closest<HTMLElement>(TextBlockSelector)!.getBoundingClientRect();
          const originX = bounds.left / zoom + parseFloat(style.paddingLeft), originY = bounds.top / zoom + parseFloat(style.paddingTop);
          const caption = picture.querySelector<HTMLElement>('.picture-caption');
          const cr = caption && !caption.hidden ? caption.getBoundingClientRect() : null;
          group.rects.push({ left: box.left / zoom - originX - 24, right: box.right / zoom - originX + 24,
            top: Math.max(picture.dataset.gesture ? 0 : paragraph.top / zoom - originY, Math.min(box.top,cr?.top ?? box.top) / zoom - originY - 24),
            bottom: Math.max(box.bottom,cr?.bottom ?? box.bottom) / zoom - originY + 24, full: picture.dataset.wrap === 'topBottom' });
        }
        const result = [...groups.values()].map(g => ({ pos:g.pos, width:g.width, bands:wrapBands(g.rects,g.width) }));
        const next = JSON.stringify(result.map(g => ({ ...g, bands:g.bands.map(b => Object.fromEntries(Object.entries(b).map(([k,v])=>[k,Math.round(v*4)/4]))) })));
        if (next === signature) return; signature = next;
        view.dispatch(view.state.tr.setMeta('pictureWrap',result).setMeta('addToHistory',false));
      };
      const observer = new ResizeObserver(()=>schedule()); observer.observe(view.dom);
      const viewport=view.dom.parentElement!, scroll=()=>refreshChrome(false);
      viewport.addEventListener('scroll',scroll,{passive:true});
      schedules.set(view,schedule); schedule();
      return { update(_view, previous) { if (view.state.doc !== previous.doc) schedule(); },
        destroy() { destroyed=true; cancelAnimationFrame(frame); observer.disconnect(); viewport.removeEventListener('scroll',scroll); schedules.delete(view); } };
    },
  });
}

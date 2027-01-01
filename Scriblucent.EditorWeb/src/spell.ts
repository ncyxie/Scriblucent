import { Extension, type Editor } from '@tiptap/core';
import type { Node as PMNode } from '@tiptap/pm/model';
import { Plugin } from '@tiptap/pm/state';
import { noteOptions } from './options';
import { blockText } from './text';
import { visiblePositions } from './viewport';

/**
 * Spell-check with the app's Hunspell dictionaries (SpellCheckService runs in the app): the page
 * sends the text of paragraphs it has no result for, visible ones first, 150 ms after typing
 * stops; unchanged paragraphs keep their result (their node is shared between versions), so
 * typing re-checks only what changed.
 *
 * Squiggles are drawn on a layer of their own over the text, as the old editor's were: drawn
 * inside the text, every one on screen was painted again with each keystroke, which made fast
 * typing lag. The layer scrolls with the text; typing removes only the edited paragraph's
 * squiggles (it is checked again when typing pauses) and moves those below it if its height
 * changed. Only text near the viewport gets squiggles, so a long note stays cheap.
 */

const CheckDelayMs = 150;
const BatchCharacters = 60000;
/** Text drawn around the viewport (positions), and how far drawn squiggles may stay behind. */
const Margin = 4000;
/** How much of the note goes along for the app to tell its languages by. */
const SampleCharacters = 20000;
const KeepMargin = 8000;
/** Squiggles for text scrolled into view are drawn once scrolling pauses this long: drawing
 * them during a fast scroll cost frames, and the text around the viewport is drawn ahead. */
const ScrollSettleMs = 150;
const WordPattern = /\p{L}(?:[\p{L}'’-]*\p{L})?/gu;

let enabled = false;
let generation = 0;
let keys = new WeakMap<PMNode, number>();
let nextKey = 1;
let results = new Map<number, number[]>();
const pending = new Set<number>();
let timer = 0;
type SpellRequest = { type: 'spellCheck'; generation: number; blocks: unknown[]; sample?: string; fresh?: boolean };
let send: (message: SpellRequest) => void = () => {};

export const onSpellRequest = (handler: (message: SpellRequest) => void) => { send = handler; };

function keyOf(node: PMNode): number {
  let key = keys.get(node);
  if (!key) { key = nextKey++; keys.set(node, key); }
  return key;
}

function visibleRange(editor: Editor): { from: number; to: number } {
  return visiblePositions(editor.view);
}

/** Starts or stops checking (the app's setting, language or word lists changed): everything is
 * checked again. */
export function resetSpelling(editor: Editor, on: boolean) {
  enabled = on;
  generation++;
  keys = new WeakMap();
  results = new Map();
  pending.clear();
  clearTimeout(timer);
  layers.get(editor)?.rebuild();
  if (enabled) scheduleSpelling(editor, 0);
}

export function scheduleSpelling(editor: Editor, delay = CheckDelayMs) {
  if (!enabled) return;
  clearTimeout(timer);
  timer = window.setTimeout(() => request(editor), delay);
}

function request(editor: Editor) {
  if (!enabled || editor.isDestroyed) return;
  const { from, to } = visibleRange(editor);
  // Whole when the note is short, else paragraphs from all over it.
  const step = Math.max(1, editor.state.doc.content.size / SampleCharacters);
  const sample: string[] = [];
  let nextSample = 0;
  const fresh = !results.size;
  const near: { key: number; text: string }[] = [];
  const far: { key: number; text: string }[] = [];
  editor.state.doc.descendants((node, pos) => {
    if (!node.isTextblock) return true;
    if (pos >= nextSample) { sample.push(blockText(node)); nextSample = pos + node.nodeSize * step; }
    const key = keyOf(node);
    if (results.has(key) || pending.has(key)) return false;
    const text = blockText(node);
    if (!/\p{L}/u.test(text)) { results.set(key, []); return false; }
    (pos + node.nodeSize >= from - Margin && pos <= to + Margin ? near : far).push({ key, text });
    return false;
  });
  let batch: { key: number; text: string }[] = [];
  let size = 0;
  let first = true;
  const flush = () => {
    if (!batch.length) return;
    for (const block of batch) pending.add(block.key);
    send({ type: 'spellCheck', generation, blocks: batch, ...(first ? { sample: sample.join('\n'), fresh } : {}) });
    first = false;
    batch = [];
    size = 0;
  };
  for (const block of [...near, ...far]) {
    batch.push(block);
    size += block.text.length;
    if (size >= BatchCharacters) flush();
  }
  flush();
}

/** Results from the app: [start, length, ...] per paragraph key; old generations are dropped. */
export function applySpelling(editor: Editor, message: { generation?: number; results?: { key: number; spans: number[] }[] }) {
  if (message.generation !== generation) return;
  const arrived = new Set<number>();
  for (const result of message.results ?? []) {
    pending.delete(result.key);
    results.set(result.key, result.spans ?? []);
    arrived.add(result.key);
  }
  layers.get(editor)?.draw(arrived);
}

/** The misspelled words of the note as checked so far (for probes and diagnostics). */
export function misspelledWords(editor: Editor): string[] {
  const words: string[] = [];
  editor.state.doc.descendants(node => {
    if (!node.isTextblock) return true;
    const spans = results.get(keys.get(node) ?? -1);
    if (spans?.length) {
      const text = blockText(node);
      for (let i = 0; i + 1 < spans.length; i += 2) words.push(text.slice(spans[i], spans[i] + spans[i + 1]));
    }
    return false;
  });
  return words;
}

/** The misspelling and the word at a document position (for the context menu). */
export function spellingAt(editor: Editor, pos: number) {
  const $pos = editor.state.doc.resolve(pos);
  const block = $pos.parent;
  if (!block.isTextblock) return {};
  const start = $pos.start();
  const offset = pos - start;
  const text = blockText(block);
  let word: { from: number; to: number; word: string } | undefined;
  for (const match of text.matchAll(WordPattern)) {
    if (match.index! <= offset && offset <= match.index! + match[0].length) {
      word = { from: start + match.index!, to: start + match.index! + match[0].length, word: match[0] };
      break;
    }
  }
  const spans = results.get(keys.get(block) ?? -1) ?? [];
  let misspelled: { from: number; to: number; word: string } | undefined;
  for (let i = 0; i + 1 < spans.length; i += 2) {
    if (spans[i] <= offset && offset <= spans[i] + spans[i + 1]) {
      misspelled = { from: start + spans[i], to: start + spans[i] + spans[i + 1], word: text.slice(spans[i], spans[i] + spans[i + 1]) };
      break;
    }
  }
  return { word, misspelled };
}

/** One paragraph's squiggles: a small layer of their own, moved (not drawn again) when the text
 * above changes height, and redrawn when the block's own box changes size or is replaced. */
interface Drawn { group: HTMLElement; element: HTMLElement; left: number; top: number; width: number; height: number; shiftX: number; shiftY: number }

/** Squiggle drawing per frame: a long note scrolled fast draws a little each frame instead of
 * stopping the scroll to draw a screenful at once. */
const DrawBudgetMs = 2;

/**
 * The squiggle layer of one editor. It keeps the squiggles of the paragraphs near the viewport:
 * scrolling drops those that leave and draws those that arrive (nearest first, a few at a time),
 * new results draw only their paragraphs, and an edit drops the edited paragraph's.
 */
class SquiggleLayer {
  private readonly layer: HTMLDivElement;
  private drawn = new Map<number, Drawn>();
  private queue: number[] = [];
  private drawing = false;
  private queued = false;
  private range: { from: number; to: number } | null = null;
  private layoutFrame = 0;
  private settleFrame = 0;

  constructor(private readonly editor: Editor) {
    this.layer = document.createElement('div');
    this.layer.className = 'spell-layer';
    this.layer.setAttribute('aria-hidden', 'true');
    editor.view.dom.parentElement?.appendChild(this.layer);
  }

  destroy() {
    cancelAnimationFrame(this.layoutFrame);
    cancelAnimationFrame(this.settleFrame);
    this.layer.remove();
  }

  /** Discard old geometry now; measure after responsive tables and width transitions settle. */
  invalidateLayout() {
    if (!enabled) return;
    cancelAnimationFrame(this.layoutFrame);
    cancelAnimationFrame(this.settleFrame);
    this.layoutFrame = 0;
    this.settleFrame = 0;
    this.layer.replaceChildren();
    this.drawn.clear(); this.queue = []; this.range = null;
    this.layoutFrame = requestAnimationFrame(() => {
      this.layoutFrame = 0;
      this.settleFrame = requestAnimationFrame(() => {
        this.settleFrame = 0;
        if (!this.editor.isDestroyed) this.rebuild();
      });
    });
  }

  /** Everything again (a reset, or the text moved: font, size, zoom, width). */
  rebuild() {
    this.layer.replaceChildren();
    this.drawn.clear();
    this.queue = [];
    this.range = null;
    this.ensure();
  }

  /** New results: their paragraphs are drawn again, if near the viewport. */
  draw(only: Set<number>) {
    for (const key of only) this.drop(key);
    this.ensure();
  }

  private drop(key: number) {
    const drawn = this.drawn.get(key);
    if (drawn) { drawn.group.remove(); this.drawn.delete(key); }
  }

  /** Keeps the paragraphs near the viewport drawn: the rest go, the missing ones are queued. */
  ensure() {
    if (this.layoutFrame || this.settleFrame) return;
    if (!enabled || this.editor.isDestroyed) {
      if (this.drawn.size) { this.layer.replaceChildren(); this.drawn.clear(); }
      this.queue = [];
      return;
    }
    const { state } = this.editor;
    const visible = visibleRange(this.editor);
    const from = Math.max(0, visible.from - Margin);
    const to = Math.min(state.doc.content.size, visible.to + Margin);
    this.range = { from, to };
    const middle = (visible.from + visible.to) / 2;
    const wanted: { key: number; distance: number }[] = [];
    const near = new Set<number>();
    state.doc.nodesBetween(from, to, (node, pos) => {
      if (!node.isTextblock) return true;
      const key = keyOf(node);
      near.add(key);
      if (!this.drawn.has(key) && results.get(key)?.length) wanted.push({ key, distance: Math.abs(pos - middle) });
      return false;
    });
    // Squiggles that scrolled away go when the page is idle: removing them while scrolling cost
    // more than keeping them a little longer.
    if (this.drawn.size > near.size) this.scheduleCleanup();
    this.queue = wanted.sort((a, b) => a.distance - b.distance).map(item => item.key);
    if (this.queue.length && !this.drawing) {
      this.drawing = true;
      requestAnimationFrame(() => this.drawSome());
    }
  }

  private cleanupQueued = false;

  private scheduleCleanup() {
    if (this.cleanupQueued) return;
    this.cleanupQueued = true;
    type Deadline = { timeRemaining: () => number };
    const idle = (window as { requestIdleCallback?: (callback: (deadline: Deadline) => void) => number }).requestIdleCallback;
    // A few at a time in idle moments: removing many at once was a long pause of its own.
    const run = (deadline?: Deadline) => {
      this.cleanupQueued = false;
      if (this.editor.isDestroyed || !this.range) return;
      const keep = new Set<number>();
      const { doc } = this.editor.state;
      doc.nodesBetween(Math.max(0, this.range.from - KeepMargin), Math.min(doc.content.size, this.range.to + KeepMargin), node => {
        if (!node.isTextblock) return true;
        const key = keys.get(node);
        if (key) keep.add(key);
        return false;
      });
      let removed = 0;
      for (const key of [...this.drawn.keys()]) {
        if (keep.has(key)) continue;
        if (removed >= 8 && (!deadline || deadline.timeRemaining() < 2)) { this.scheduleCleanup(); return; }
        this.drop(key);
        removed++;
      }
    };
    if (idle) idle(run); else window.setTimeout(() => run(), 300);
  }

  /** Draws queued paragraphs until this frame's budget is spent. */
  private drawSome() {
    this.drawing = false;
    if (!enabled || this.editor.isDestroyed || !this.range) return;
    const { view, state } = this.editor;
    const host = this.layer.parentElement!;
    const box = host.getBoundingClientRect();
    const left = host.scrollLeft - box.left;
    const top = host.scrollTop - box.top;
    const zoom = noteOptions.zoom || 1;
    const wanted = new Set(this.queue);
    const deadline = performance.now() + DrawBudgetMs;
    const fragment = document.createDocumentFragment();
    const positions = new Map<number, number>();
    state.doc.nodesBetween(this.range.from, this.range.to, (node, pos) => {
      if (!node.isTextblock) return true;
      const key = keys.get(node);
      if (key && wanted.has(key)) positions.set(key, pos);
      return false;
    });
    while (this.queue.length && performance.now() < deadline) {
      const key = this.queue.shift()!;
      const pos = positions.get(key);
      const spans = results.get(key);
      if (pos === undefined || !spans?.length || this.drawn.has(key)) continue;
      const element = view.nodeDOM(pos) as HTMLElement | null;
      if (!element) continue;
      const group = document.createElement('div');
      group.className = 'spell-block';
      for (let i = 0; i + 1 < spans.length; i += 2) {
        const range = document.createRange();
        try {
          const a = view.domAtPos(pos + 1 + spans[i]);
          const b = view.domAtPos(pos + 1 + spans[i] + spans[i + 1]);
          range.setStart(a.node, a.offset);
          range.setEnd(b.node, b.offset);
        } catch {
          continue;
        }
        for (const rect of range.getClientRects()) {
          if (rect.width < 1) continue;
          const piece = document.createElement('div');
          piece.style.cssText = `left:${rect.left + left}px;top:${rect.bottom + top - 3 * zoom}px;width:${rect.width}px;height:${3 * zoom}px;background-size:${4 * zoom}px ${3 * zoom}px`;
          group.appendChild(piece);
        }
      }
      if (group.firstChild) {
        fragment.appendChild(group);
        const rect = element.getBoundingClientRect();
        this.drawn.set(key, { group, element, left: rect.left + left, top: rect.top + top, width: rect.width, height: rect.height, shiftX: 0, shiftY: 0 });
      }
    }
    this.layer.appendChild(fragment);
    if (this.queue.length) {
      this.drawing = true;
      requestAnimationFrame(() => this.drawSome());
    }
  }

  /** After an edit: the edited paragraphs lose their squiggles, the rest follow their text. */
  changed() {
    if (this.queued || !this.drawn.size) return;
    this.queued = true;
    requestAnimationFrame(() => {
      this.queued = false;
      if (this.editor.isDestroyed || !this.range) return;
      const present = new Set<number>();
      const size = this.editor.state.doc.content.size;
      this.editor.state.doc.nodesBetween(Math.max(0, this.range.from - Margin), Math.min(size, this.range.to + Margin), node => {
        if (!node.isTextblock) return true;
        const key = keys.get(node);
        if (key) present.add(key);
        return false;
      });
      const host = this.layer.parentElement!;
      const box = host.getBoundingClientRect();
      const left = host.scrollLeft - box.left;
      const top = host.scrollTop - box.top;
      let needsRedraw = false;
      for (const [key, drawn] of this.drawn) {
        if (!present.has(key)) {
          this.drop(key);
          continue;
        }
        if (!drawn.element.isConnected) {
          this.drop(key);
          needsRedraw = true;
          continue;
        }
        const rect = drawn.element.getBoundingClientRect();
        if (Math.abs(rect.width - drawn.width) > 0.5 || Math.abs(rect.height - drawn.height) > 0.5) {
          this.drop(key);
          needsRedraw = true;
          continue;
        }
        const nowLeft = rect.left + left;
        const nowTop = rect.top + top;
        if (Math.abs(nowLeft - drawn.left) > 0.5 || Math.abs(nowTop - drawn.top) > 0.5) {
          drawn.shiftX += nowLeft - drawn.left;
          drawn.shiftY += nowTop - drawn.top;
          drawn.left = nowLeft;
          drawn.top = nowTop;
          drawn.group.style.transform = `translate(${drawn.shiftX}px, ${drawn.shiftY}px)`;
        }
      }
      if (needsRedraw) this.ensure();
    });
  }

  /** Scrolling: the paragraphs coming into view are drawn, those far behind dropped. */
  scrolled() {
    if (enabled) this.ensure();
  }
}

const layers = new WeakMap<Editor, SquiggleLayer>();

export const NoteSpelling = Extension.create({
  name: 'noteSpelling',
  addProseMirrorPlugins() {
    const editor = this.editor;
    let settle = 0;
    const onScroll = () => {
      if (!enabled) return;
      clearTimeout(settle);
      settle = window.setTimeout(() => {
        if (editor.isDestroyed) return;
        layers.get(editor)?.scrolled();
        scheduleSpelling(editor);
      }, ScrollSettleMs);
    };
    const onResize = () => layers.get(editor)?.invalidateLayout();
    return [
      new Plugin({
        view: () => {
          const layer = new SquiggleLayer(editor);
          layers.set(editor, layer);
          window.addEventListener('scroll', onScroll, { passive: true, capture: true });
          window.addEventListener('resize', onResize);
          // A host width can change without a window resize.
          // Ignore height-only changes: typing must keep the incremental drawing path.
          const widths = new WeakMap<Element, number>();
          const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(entries => {
            for (const entry of entries) {
              const previous = widths.get(entry.target);
              widths.set(entry.target, entry.contentRect.width);
              if (previous !== undefined && Math.abs(previous - entry.contentRect.width) > 0.1) onResize();
            }
          });
          observer?.observe(editor.view.dom);
          if (editor.view.dom.parentElement) observer?.observe(editor.view.dom.parentElement);
          return {
            update: (view, previous) => { if (view.state.doc !== previous.doc) layer.changed(); },
            destroy: () => {
              layer.destroy();
              observer?.disconnect();
              clearTimeout(settle);
              window.removeEventListener('scroll', onScroll, { capture: true });
              window.removeEventListener('resize', onResize);
            },
          };
        },
      }),
    ];
  },
  onUpdate() {
    scheduleSpelling(this.editor);
  },
});

/** The note's font, size, zoom or wrap changed: squiggles are drawn again where the text is now. */
export function relayoutSpelling(editor: Editor) {
  layers.get(editor)?.invalidateLayout();
}

import type { Node as PMNode } from '@tiptap/pm/model';
import { fontLineVariable, noteOptions } from './options';

/** The elements a note's paragraphs and headings render as, for finding the one a picture sits in. */
export const TextBlockSelector = 'p,h1,h2,h3,h4,h5,h6,[data-toggle-title]';

/** Heading 1-6 sizes, as multiples of the note's text size (editor.css). */
const defaultScales = [1.6, 1.35, 1.15, 1.05, 1, 0.9];
export const defaultHeadingScale = (level: number) => defaultScales[level - 1] ?? 1;
export const headingScale = (level: number) => noteOptions.headingStyles[level]?.scale ?? defaultHeadingScale(level);
export function headingLevel(block?: PMNode | null, parent?: PMNode | null): number {
  if (block?.type.name === 'heading') return block.attrs.level;
  return block?.type.name === 'toggleTitle' && parent?.type.name === 'toggle' ? parent.attrs.level : 0;
}

// Keep preferences outside ProseMirror's editable DOM. Removing a rule restores the
// original theme, including the lighter weight of collapsible titles.
let overrides: HTMLStyleElement | undefined;
export function showHeadings() {
  overrides?.remove();
  overrides = undefined;
  if (!Object.keys(noteOptions.headingStyles).length) return;
  overrides = document.createElement('style');
  document.head.append(overrides);
  const sheet = overrides.sheet!;
  for (let level = 1; level <= 6; level++) {
    const heading = noteOptions.headingStyles[level];
    if (!heading) continue;
    const selector = `.note-surface h${level}, .note-toggle[data-level="${level}"] > .toggle-content > [data-toggle-title]`;
    const index = sheet.insertRule(`${selector} {}`, sheet.cssRules.length);
    const { style } = sheet.cssRules[index] as CSSStyleRule;
    style.setProperty('--heading-scale', String(heading.scale));
    style.fontSize = `${heading.scale}em`;
    if (heading.fontFamily) {
      style.fontFamily = `"${heading.fontFamily}", "Note emoji", "Segoe UI Symbol", sans-serif`;
      style.lineHeight = `calc(var(--lh) * var(${fontLineVariable(heading.fontFamily)}, var(--note-line)))`;
    }
    if (!heading.bold) style.fontWeight = 'normal';
    if (heading.italic) style.fontStyle = 'italic';
    if (heading.underline) style.textDecoration = 'underline';
    if (heading.color) style.color = heading.color;
  }
}

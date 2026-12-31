import { Extension, commands as library, getMarkAttributes, getMarkType, type CommandProps } from '@tiptap/core';
import { Fragment, Slice, type Mark, type MarkType, type Node as PMNode, type Schema } from '@tiptap/pm/model';
import type { Transaction } from '@tiptap/pm/state';
import { Step, StepMap, StepResult, type Mappable } from '@tiptap/pm/transform';

/**
 * New marks or attributes on any number of blocks, as one step. The library's commands make a step
 * or two for every run of text, and each step copies the note's list of blocks; plugins then compare
 * every step with every other. In a note of 17,000 lines a new font size took minutes.
 *
 * No text moves, so positions (the selection, spelling marks, bookmarks) stay as they are.
 */
export class FormatStep extends Step {
  /** Whole top-level blocks from start to end become content, which is as long. */
  constructor(readonly start: number, readonly end: number, readonly content: Fragment) { super(); }
  apply(doc: PMNode) { return StepResult.fromReplace(doc, this.start, this.end, new Slice(this.content, 0, 0)); }
  invert(doc: PMNode) { return new FormatStep(this.start, this.end, doc.slice(this.start, this.end).content); }
  getMap() { return StepMap.empty; }
  map(mapping: Mappable) {
    const start = mapping.map(this.start, 1), end = mapping.map(this.end, -1);
    // Text came or went inside: the stored blocks are no longer the note's.
    return end - start === this.end - this.start ? new FormatStep(start, end, this.content) : null;
  }
  toJSON() { return { stepType: 'noteFormat', start: this.start, end: this.end, content: this.content.toJSON() }; }
  static fromJSON(schema: Schema, json: { start: number; end: number; content: unknown }) {
    return new FormatStep(json.start, json.end, Fragment.fromJSON(schema, json.content as never));
  }
}
Step.jsonID('noteFormat', FormatStep);

interface Change {
  /** The marks for a run of text or another inline node of the selection. */
  marks?: (node: PMNode, parent: PMNode) => readonly Mark[];
  /** Attributes to change on a block the selection touches. */
  attrs?: (block: PMNode) => Record<string, unknown> | null;
}

/** Changes what the selection holds, in one step; nothing when it all is so already. */
function reformat(tr: Transaction, change: Change): void {
  let doc = tr.doc;
  for (const { $from, $to } of tr.selection.ranges) {
    const from = $from.pos, to = $to.pos;
    if (from === to) continue;
    const rebuild = (node: PMNode, contentStart: number): PMNode => {
      const children: PMNode[] = [];
      let changed = false;
      node.forEach((child, offset) => {
        const pos = contentStart + offset, end = pos + child.nodeSize;
        if (end <= from || pos >= to) { children.push(child); return; }
        if (child.isInline) {
          const marks = change.marks?.(child, node);
          if (!marks || sameMarks(marks, child.marks)) { children.push(child); return; }
          changed = true;
          if (!child.isText) { children.push(child.mark(marks)); return; }
          const a = Math.max(from - pos, 0), b = Math.min(to, end) - pos;
          if (a > 0) children.push(child.cut(0, a));
          children.push(child.cut(a, b).mark(marks));
          if (b < child.nodeSize) children.push(child.cut(b));
          return;
        }
        let next = child.isLeaf ? child : rebuild(child, pos + 1);
        const attrs = change.attrs?.(child);
        if (attrs) next = child.type.create({ ...child.attrs, ...attrs }, next.content, child.marks);
        changed ||= next !== child;
        children.push(next);
      });
      return changed ? node.copy(Fragment.fromArray(children)) : node;
    };
    doc = rebuild(doc, 0);
  }
  if (doc === tr.doc) return;
  const { content: before } = tr.doc, { content: after } = doc;
  let first = 0, last = before.childCount - 1, start = 0, end = before.size;
  while (before.child(first) === after.child(first)) start += before.child(first++).nodeSize;
  while (before.child(last) === after.child(last)) end -= before.child(last--).nodeSize;
  const blocks: PMNode[] = [];
  for (let i = first; i <= last; i++) blocks.push(after.child(i));
  tr.step(new FormatStep(start, end, Fragment.fromArray(blocks)));
}

const sameMarks = (a: readonly Mark[], b: readonly Mark[]) => a.length === b.length && a.every((mark, i) => mark.eq(b[i]));
const without = (marks: readonly Mark[], drop: (mark: Mark) => boolean) => (marks.some(drop) ? marks.filter(mark => !drop(mark)) : marks);

function addMark({ tr }: CommandProps, type: MarkType, attributes: Record<string, unknown>) {
  reformat(tr, {
    marks: (node, parent) => (parent.type.allowsMarkType(type)
      ? type.create({ ...node.marks.find(mark => mark.type === type)?.attrs, ...attributes }).addToSet(node.marks) : node.marks),
    // An empty line among the words takes their letters too, and so their height; display formulas take a size.
    attrs: block => {
      if (type.name !== 'textStyle') return null;
      if (block.type.name === 'mathBlock' && attributes.fontSize !== undefined)
        return block.attrs.fontSize !== attributes.fontSize ? { fontSize: attributes.fontSize } : null;
      if (block.attrs.emptyMarks === undefined || block.content.size) return null;
      const marks = ((block.attrs.emptyMarks ?? []) as unknown[]).map(mark => tr.doc.type.schema.markFromJSON(mark));
      return { emptyMarks: type.create({ ...marks.find(mark => mark.type === type)?.attrs, ...attributes }).addToSet(marks).map(mark => mark.toJSON()) };
    },
  });
}

const AlignedBlocks = ['paragraph', 'heading', 'toggleTitle'];

function align(value: string | null) {
  return ({ tr, dispatch }: CommandProps) => {
    let found = false;
    for (const { $from, $to } of tr.selection.ranges) tr.doc.nodesBetween($from.pos, $to.pos, node => {
      found ||= AlignedBlocks.includes(node.type.name);
      return !found;
    });
    if (found && dispatch) {
      if (tr.selection.empty) {
        // A caret touches no text: its own block is the one meant.
        const { $from } = tr.selection;
        for (let depth = $from.depth; depth > 0; depth--) {
          const block = $from.node(depth);
          if (AlignedBlocks.includes(block.type.name)) tr.setNodeMarkup($from.before(depth), undefined, { ...block.attrs, textAlign: value });
        }
      } else reformat(tr, { attrs: block => (AlignedBlocks.includes(block.type.name) && block.attrs.textAlign !== value ? { textAlign: value } : null) });
    }
    return found;
  };
}

/** The library's formatting commands, doing the same to any amount of text in one step. Font, size,
 * colour, highlight, bold and the rest are all made of these. */
export const BulkFormatting = Extension.create({
  name: 'bulkFormatting',
  // Commands of the last extension win.
  priority: 1,
  addCommands: () => ({
    setMark: (typeOrName, attributes = {}) => props => {
      const type = getMarkType(typeOrName, props.state.schema);
      // Asked before the change: the answer is about the text as it is.
      let possible = library.setMark(typeOrName, attributes)({ ...props, dispatch: undefined });
      if (!possible && type.name === 'textStyle' && attributes.fontSize !== undefined && !props.state.selection.empty) {
        props.state.doc.nodesBetween(props.state.selection.from, props.state.selection.to, node => {
          if (node.type.name === 'mathBlock') possible = true;
          return !possible;
        });
      }
      if (!props.dispatch) return possible;
      if (props.tr.selection.empty) props.tr.addStoredMark(type.create({ ...getMarkAttributes(props.state, type), ...attributes }));
      else addMark(props, type, attributes);
      return possible;
    },
    unsetMark: (typeOrName, options) => props => {
      if (!props.dispatch || props.tr.selection.empty) return library.unsetMark(typeOrName, options)(props);
      const type = getMarkType(typeOrName, props.state.schema);
      reformat(props.tr, {
        marks: node => without(node.marks, mark => mark.type === type),
        attrs: block => (type.name === 'textStyle' && block.type.name === 'mathBlock' && block.attrs.fontSize != null ? { fontSize: null } : null),
      });
      props.tr.removeStoredMark(type);
      return true;
    },
    unsetAllMarks: (options = {}) => ({ tr, dispatch, editor }) => {
      const keep = options.ignoreClearable ? [] : editor.extensionManager.nonClearableMarks;
      if (dispatch && !tr.selection.empty) reformat(tr, {
        marks: node => without(node.marks, mark => !keep.includes(mark.type.name)),
        attrs: block => (block.type.name === 'mathBlock' && block.attrs.fontSize != null ? { fontSize: null } : null),
      });
      return true;
    },
    removeEmptyTextStyle: () => ({ tr }) => {
      reformat(tr, { marks: node => without(node.marks, mark => mark.type.name === 'textStyle' && !Object.values(mark.attrs).some(Boolean)) });
      return true;
    },
    setTextAlign: value => align(value),
    unsetTextAlign: () => align(null),
  }),
});

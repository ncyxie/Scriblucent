import { Node, mergeAttributes } from '@tiptap/core';
import { NodeSelection, Plugin, TextSelection, type EditorState } from '@tiptap/pm/state';
import { Decoration, DecorationSet } from '@tiptap/pm/view';
import { imageWrapPlugin } from './imageWrap';
import { pictureCount, pictureView, refreshPictureChrome } from './pictureView';
import { MediaOrigin, imageCommand, requestCaption, targetImageContext, validateImage } from './pictures';

/** The picture node: an inline atom whose wrap mode decides how text flows around it.
 * pictures.ts has its commands, pictureView.ts its look, pictureGesture.ts moving and resizing. */

/** Pictures and formulas inside a text selection are tinted, as text is. */
const Tint: Record<string, string> = { image: 'picture-in-selection', mathInline: 'formula-in-selection', mathBlock: 'formula-in-selection' };
function pictureSelection(state: EditorState) {
  const { selection, doc } = state;
  if (selection.empty || selection instanceof NodeSelection && selection.node.type.name in Tint) return DecorationSet.empty;
  const selected: Decoration[] = [];
  for (const { $from, $to } of selection.ranges) doc.nodesBetween($from.pos, $to.pos, (node, pos) => {
    if (node.type.name in Tint && pos >= $from.pos && pos + node.nodeSize <= $to.pos)
      selected.push(Decoration.node(pos, pos + node.nodeSize, { class: Tint[node.type.name] }));
  });
  return DecorationSet.create(doc, selected);
}

const isSelectedPicture = (state: EditorState) => state.selection instanceof NodeSelection && state.selection.node.type.name === 'image';
const after = (state: EditorState) => TextSelection.near(state.doc.resolve(state.selection.to));

export const NoteImage = Node.create({
  name: 'image',
  priority: 1100,
  group: 'inline',
  inline: true,
  atom: true,
  selectable: true,
  draggable: false,
  addAttributes: () => ({
    mediaId: { default: null }, src: { default: null }, width: { default: 200 }, height: { default: 150 },
    lockAspect: { default: true }, wrap: { default: 'inline' }, side: { default: null },
    positioning: { default: null },
    offsetX: { default: 0 }, offsetY: { default: 0 }, zIndex: { default: 0 }, caption: { default: null },
  }),
  parseHTML: () => [{ tag: 'span[data-note-picture]', getAttrs: element => {
    try {
      const attrs = JSON.parse(element.getAttribute('data-note-picture')!);
      validateImage(attrs);
      return attrs;
    } catch { return false; }
  } }],
  renderHTML: ({ node }) => ['span', { 'data-note-picture': JSON.stringify(node.attrs), 'data-media-id': node.attrs.mediaId },
    ['img', mergeAttributes({ src: MediaOrigin + encodeURIComponent(node.attrs.src), width: node.attrs.width, height: node.attrs.height, alt: node.attrs.caption?.text ?? '' })]],
  addNodeView() {
    return ({ editor, node, getPos }) => pictureView(editor, node, getPos);
  },
  addProseMirrorPlugins() {
    const editor = this.editor;
    return [
      imageWrapPlugin(() => pictureCount(editor) > 0, full => refreshPictureChrome(editor, full)),
      new Plugin<DecorationSet>({
        state: {
          init: (_config, state) => pictureSelection(state),
          apply: (tr, previous, oldState, state) => tr.docChanged || !tr.selection.eq(oldState.selection) ? pictureSelection(state) : previous,
        },
        props: {
          decorations(state) { return this.getState(state); },
          // A selected picture: Delete removes it, Escape leaves it, typing goes after it.
          handleKeyDown: (view, event) => {
            if (!isSelectedPicture(view.state)) return false;
            if (event.key === 'Delete' || event.key === 'Backspace') return imageCommand(editor, 'delete', {});
            if (event.key === 'Escape') { view.dispatch(view.state.tr.setSelection(after(view.state))); return true; }
            if (event.key === 'Enter' || event.key === 'Tab') view.dispatch(view.state.tr.setSelection(after(view.state)));
            return false;
          },
          handleTextInput: (view, _from, _to, text) => {
            if (!isSelectedPicture(view.state)) return false;
            view.dispatch(view.state.tr.setSelection(after(view.state)).insertText(text));
            return true;
          },
          handleDOMEvents: {
            dblclick: (_view, event) => {
              const picture = editor.isEditable && targetImageContext(editor, event.target);
              if (!picture) return false;
              requestCaption(picture.node.attrs.mediaId);
              return true;
            },
          },
        },
      }),
    ];
  },
});

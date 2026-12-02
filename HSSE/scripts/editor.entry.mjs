// Point d'entrée de l'éditeur riche (TipTap), empaqueté par esbuild dans wwwroot/lib/tiptap/editor.bundle.js.
// Expose window.DocuFlowEditor.create(element, options). Aucun eval : compatible avec la CSP.
import { Editor, Node, mergeAttributes } from "@tiptap/core";
import StarterKit from "@tiptap/starter-kit";
import { TableKit } from "@tiptap/extension-table";
import Image from "@tiptap/extension-image";
import { Placeholder } from "@tiptap/extensions";

// Encadré « Information / Attention / Danger » : <div class="doc-callout doc-callout--warning">…</div>
const Callout = Node.create({
  name: "callout",
  group: "block",
  content: "block+",
  defining: true,
  addAttributes() {
    return {
      variant: {
        default: "warning",
        parseHTML: (el) => (el.className.match(/doc-callout--(info|warning|danger)/) || [])[1] || "info",
        renderHTML: (attrs) => ({ class: `doc-callout doc-callout--${attrs.variant}` }),
      },
    };
  },
  parseHTML() {
    return [{ tag: "div.doc-callout" }];
  },
  renderHTML({ HTMLAttributes }) {
    return ["div", mergeAttributes(HTMLAttributes), 0];
  },
  addCommands() {
    return {
      setCallout: (variant) => ({ commands }) => commands.wrapIn(this.name, { variant }),
      unsetCallout: () => ({ commands }) => commands.lift(this.name),
    };
  },
});

function create(element, options = {}) {
  return new Editor({
    element,
    content: options.content || "",
    editable: options.editable !== false,
    extensions: [
      StarterKit.configure({
        heading: { levels: [3, 4] },
        codeBlock: false,
        code: false,
        link: { openOnClick: false, autolink: true, protocols: ["http", "https", "mailto"], defaultProtocol: "https" },
      }),
      TableKit.configure({ table: { resizable: false } }),
      Image.configure({ inline: false, allowBase64: false }),
      Placeholder.configure({ placeholder: options.placeholder || "Rédigez cette section…" }),
      Callout,
    ],
    editorProps: {
      attributes: { class: "doc-content editor-surface", "aria-label": options.label || "Contenu", role: "textbox", "aria-multiline": "true" },
    },
    onUpdate: ({ editor }) => options.onUpdate && options.onUpdate(editor),
    onFocus: ({ editor }) => options.onFocus && options.onFocus(editor),
    onSelectionUpdate: ({ editor }) => options.onSelection && options.onSelection(editor),
  });
}

window.DocuFlowEditor = { create };

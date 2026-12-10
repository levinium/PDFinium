// Reads a PDF back with pdf.js (Firefox's PDF engine, independent of PDFium) and prints what
// another reader sees, as JSON: pages, text, annotations, form values, document info and
// attached files. Usage: node readback.mjs <file.pdf> [password]
import { readFileSync } from 'node:fs';
import { getDocument } from 'pdfjs-dist/legacy/build/pdf.mjs';

const [file, password] = process.argv.slice(2);
const out = { pages: 0, text: [], annotations: [], fields: {}, info: {}, attachments: [], error: null };
try {
  const pdf = await getDocument({ data: new Uint8Array(readFileSync(file)), password, verbosity: 0, isEvalSupported: false }).promise;
  out.pages = pdf.numPages;
  for (let n = 1; n <= pdf.numPages; n++) {
    const page = await pdf.getPage(n);
    const content = await page.getTextContent();
    out.text.push(content.items.map(i => i.str).join(' ').replace(/\s+/g, ' ').trim());
    const annots = await page.getAnnotations();
    out.annotations.push(annots.map(a => ({
      subtype: a.subtype,
      field: a.fieldName ?? null,
      value: a.fieldValue ?? null,
      contents: a.contentsObj?.str ?? '',
      appearance: !!a.hasAppearance,
    })));
  }
  for (const [name, objects] of Object.entries((await pdf.getFieldObjects()) ?? {})) {
    out.fields[name] = objects.map(o => o.value);
  }
  const meta = await pdf.getMetadata();
  out.info = { title: meta.info?.Title ?? null, author: meta.info?.Author ?? null, encrypted: !!meta.info?.EncryptFilterName };
  out.attachments = Object.values((await pdf.getAttachments()) ?? {}).map(a => a.filename);
  await pdf.destroy();
} catch (e) {
  out.error = `${e.name}: ${e.message}`;
}
console.log(JSON.stringify(out));

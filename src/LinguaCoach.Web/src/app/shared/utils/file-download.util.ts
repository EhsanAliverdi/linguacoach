/** Small file download/read helpers — no existing shared util did this (every prior use, e.g.
 *  admin-ai-usage's CSV export, inlined the Blob→<a download>→revoke dance locally). Introduced
 *  for Lesson JSON export/import; reuse here rather than re-inlining. */

/** Triggers a browser "Save As" download for the given text content. */
export function downloadTextFile(filename: string, content: string, mimeType = 'application/octet-stream'): void {
  const blob = new Blob([content], { type: mimeType });
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = filename;
  a.click();
  URL.revokeObjectURL(url);
}

/** Pretty-prints `data` as JSON and downloads it as a `.json` file. */
export function downloadJsonFile(filename: string, data: unknown): void {
  downloadTextFile(filename, JSON.stringify(data, null, 2), 'application/json');
}

/** Reads a File's contents as text (promise wrapper around FileReader for older browsers that
 *  lack/mis-support File.text()). */
export function readFileAsText(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result ?? ''));
    reader.onerror = () => reject(reader.error ?? new Error('Failed to read file.'));
    reader.readAsText(file);
  });
}

/** Turns a title into a safe filename fragment (lowercase, alnum + hyphens only). */
export function slugifyForFilename(text: string): string {
  const slug = text
    .toLowerCase()
    .trim()
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-+|-+$/g, '');
  return slug || 'untitled';
}

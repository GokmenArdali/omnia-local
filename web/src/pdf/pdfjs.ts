import * as pdfjs from 'pdfjs-dist'
import type { PDFDocumentProxy, PDFPageProxy } from 'pdfjs-dist'
import workerUrl from 'pdfjs-dist/build/pdf.worker.min.mjs?url'

pdfjs.GlobalWorkerOptions.workerSrc = workerUrl

export type { PDFDocumentProxy, PDFPageProxy }

/** PDF'i açar. Parolalıysa `password` istenir; yanlışsa PasswordException fırlar. */
export async function openPdf(data: ArrayBuffer | string, password?: string): Promise<PDFDocumentProxy> {
  // pdf.js veriyi worker'a aktarır (buffer boşalır); bu yüzden kopyası verilir.
  const src = typeof data === 'string' ? { url: data } : { data: new Uint8Array(data.slice(0)) }
  return pdfjs.getDocument({ ...src, password }).promise
}

export function isPasswordError(e: unknown) {
  return e instanceof Error && e.name === 'PasswordException'
}

/** Sayfayı verilen genişliğe sığacak şekilde (veya ölçekle) tuvale çizer. */
export async function renderPage(page: PDFPageProxy, canvas: HTMLCanvasElement, scale: number) {
  const ratio = window.devicePixelRatio || 1
  const viewport = page.getViewport({ scale: scale * ratio })
  canvas.width = Math.floor(viewport.width)
  canvas.height = Math.floor(viewport.height)
  canvas.style.width = `${Math.floor(viewport.width / ratio)}px`
  canvas.style.height = `${Math.floor(viewport.height / ratio)}px`
  const task = page.render({ canvas, viewport })
  try {
    await task.promise
  } catch (e) {
    if (!(e instanceof Error && e.name === 'RenderingCancelledException')) throw e
  }
}

/** Sayfanın ekranda göründüğü haliyle (döndürme dahil) puan cinsinden boyutu. */
export function pageSize(page: PDFPageProxy) {
  const v = page.getViewport({ scale: 1 })
  return { width: v.width, height: v.height }
}

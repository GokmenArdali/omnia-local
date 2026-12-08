import {
  degrees, LineCapStyle, PDFCheckBox, PDFDocument, PDFDropdown, PDFHexString, PDFOptionList, PDFRadioGroup,
  PDFTextField, rgb, BlendMode, type PDFFont, type PDFPage, type RGB,
} from 'pdf-lib'
import fontkit from '@pdf-lib/fontkit'
import { ApiError } from '../api'

/*
 * Düzenleyici nesneleri sayfanın ekranda göründüğü haliyle (döndürme uygulanmış, kırpma kutusu)
 * puan cinsinden ve sol üst orijinli koordinatlarda tutulur. Kaydederken PDF koordinatlarına çevrilir.
 */

interface Base { id: string; page: number }
export interface Box { x: number; y: number; w: number; h: number }

export type Obj =
  | (Base & { kind: 'text'; x: number; y: number; text: string; size: number; color: string; font: string; bold: boolean })
  | (Base & Box & { kind: 'whiteout' })
  | (Base & Box & { kind: 'image'; src: string })
  | (Base & Box & { kind: 'mark'; style: 'highlight' | 'underline' | 'strike'; color: string })
  | (Base & { kind: 'ink'; points: [number, number][]; color: string; width: number })
  | (Base & Box & { kind: 'rect'; color: string; width: number })
  | (Base & { kind: 'arrow'; x1: number; y1: number; x2: number; y2: number; color: string; width: number })
  | (Base & { kind: 'note'; x: number; y: number; text: string })
  | (Base & Box & { kind: 'redact' })

export type FieldInfo =
  | { name: string; type: 'text'; value: string; multiline: boolean }
  | { name: string; type: 'check'; value: boolean }
  | { name: string; type: 'choice'; value: string; options: string[] }

export const LINE_HEIGHT = 1.2
export const ASCENT = 0.8

export const textLines = (text: string) => text.split('\n')

/** Metin kutusunun yaklaşık boyutu (seçim ve tıklama için). */
export function textBox(o: Extract<Obj, { kind: 'text' }>): Box {
  const lines = textLines(o.text)
  const longest = Math.max(1, ...lines.map((l) => l.length))
  return { x: o.x, y: o.y, w: longest * o.size * (o.bold ? 0.58 : 0.53), h: lines.length * o.size * LINE_HEIGHT }
}

export function hexToRgb(hex: string): RGB {
  const m = /^#?([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})$/i.exec(hex)
  if (!m) return rgb(0, 0, 0)
  return rgb(parseInt(m[1], 16) / 255, parseInt(m[2], 16) / 255, parseInt(m[3], 16) / 255)
}

// ---- Yazı tipleri (Windows'tan; Türkçe karakterler için gömülür) ----

const fontCache = new Map<string, Promise<ArrayBuffer>>()

export function fetchFont(name: string, bold: boolean) {
  const key = `${name}|${bold}`
  let p = fontCache.get(key)
  if (!p) {
    p = fetch(`/api/fonts/${encodeURIComponent(name)}?bold=${bold}`).then((r) => {
      if (!r.ok) throw new ApiError(`${name} yazı tipi yüklenemedi.`)
      return r.arrayBuffer()
    })
    p.catch(() => fontCache.delete(key))
    fontCache.set(key, p)
  }
  return p
}

async function fontEmbedder(doc: PDFDocument) {
  doc.registerFontkit(fontkit)
  const embedded = new Map<string, Promise<PDFFont>>()
  return (name: string, bold: boolean) => {
    const key = `${name}|${bold}`
    let f = embedded.get(key)
    if (!f) {
      f = fetchFont(name, bold).then((bytes) => doc.embedFont(bytes, { subset: true }))
      embedded.set(key, f)
    }
    return f
  }
}

// ---- Koordinat dönüşümü ----

/** Ekrandaki (sol üst orijinli) noktayı PDF kullanıcı koordinatına çevirir. */
function toPdf(page: PDFPage, x: number, y: number): [number, number] {
  const c = page.getCropBox()
  switch (((page.getRotation().angle % 360) + 360) % 360) {
    case 90: return [c.x + y, c.y + x]
    case 180: return [c.x + c.width - x, c.y + y]
    case 270: return [c.x + c.width - y, c.y + c.height - x]
    default: return [c.x + x, c.y + c.height - y]
  }
}

const rotationOf = (page: PDFPage) => ((page.getRotation().angle % 360) + 360) % 360

function pdfRect(page: PDFPage, b: Box) {
  const [x1, y1] = toPdf(page, b.x, b.y)
  const [x2, y2] = toPdf(page, b.x + b.w, b.y + b.h)
  return { x: Math.min(x1, x2), y: Math.min(y1, y2), width: Math.abs(x2 - x1), height: Math.abs(y2 - y1) }
}

function dataUrlBytes(src: string) {
  const base64 = src.slice(src.indexOf(',') + 1)
  const bin = atob(base64)
  const bytes = new Uint8Array(bin.length)
  for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i)
  return bytes
}

// ---- Kaydetme ----

export async function readFields(bytes: ArrayBuffer): Promise<FieldInfo[]> {
  try {
    const doc = await PDFDocument.load(bytes, { ignoreEncryption: true, updateMetadata: false })
    return doc.getForm().getFields().flatMap((f): FieldInfo[] => {
      const name = f.getName()
      if (f instanceof PDFTextField) return [{ name, type: 'text', value: f.getText() ?? '', multiline: f.isMultiline() }]
      if (f instanceof PDFCheckBox) return [{ name, type: 'check', value: f.isChecked() }]
      if (f instanceof PDFDropdown) return [{ name, type: 'choice', value: f.getSelected()[0] ?? '', options: f.getOptions() }]
      if (f instanceof PDFOptionList) return [{ name, type: 'choice', value: f.getSelected()[0] ?? '', options: f.getOptions() }]
      if (f instanceof PDFRadioGroup) return [{ name, type: 'choice', value: f.getSelected() ?? '', options: f.getOptions() }]
      return []
    })
  } catch {
    return []
  }
}

export async function isEncrypted(bytes: ArrayBuffer) {
  try {
    const doc = await PDFDocument.load(bytes, { ignoreEncryption: true, updateMetadata: false })
    return doc.isEncrypted
  } catch {
    return false
  }
}

/** Düzenlemeleri (karartma hariç) PDF'e işler. */
export async function buildPdf(original: ArrayBuffer, objs: Obj[], fields: FieldInfo[], defaultFont: string): Promise<Uint8Array> {
  const doc = await PDFDocument.load(original, { updateMetadata: false })
  const font = await fontEmbedder(doc)
  const pages = doc.getPages()

  for (const o of objs) {
    const page = pages[o.page]
    if (!page) continue
    const rot = rotationOf(page)
    switch (o.kind) {
      case 'whiteout':
        page.drawRectangle({ ...pdfRect(page, o), color: rgb(1, 1, 1) })
        break
      case 'redact':
        break // sunucuda gerçek karartma
      case 'text': {
        const f = await font(o.font, o.bold)
        textLines(o.text).forEach((line, i) => {
          if (!line) return
          const [x, y] = toPdf(page, o.x, o.y + o.size * ASCENT + i * o.size * LINE_HEIGHT)
          page.drawText(line, { x, y, size: o.size, font: f, color: hexToRgb(o.color), rotate: degrees(rot) })
        })
        break
      }
      case 'image': {
        const bytes = dataUrlBytes(o.src)
        const image = o.src.startsWith('data:image/jpeg') ? await doc.embedJpg(bytes) : await doc.embedPng(bytes)
        const [x, y] = toPdf(page, o.x, o.y + o.h)
        page.drawImage(image, { x, y, width: o.w, height: o.h, rotate: degrees(rot) })
        break
      }
      case 'mark': {
        const color = hexToRgb(o.color)
        if (o.style === 'highlight') {
          page.drawRectangle({ ...pdfRect(page, o), color, opacity: 0.4, blendMode: BlendMode.Multiply })
        } else {
          const yy = o.style === 'underline' ? o.y + o.h - 1 : o.y + o.h / 2
          const [x1, y1] = toPdf(page, o.x, yy)
          const [x2, y2] = toPdf(page, o.x + o.w, yy)
          page.drawLine({ start: { x: x1, y: y1 }, end: { x: x2, y: y2 }, thickness: Math.max(1, o.h / 14), color })
        }
        break
      }
      case 'rect':
        page.drawRectangle({ ...pdfRect(page, o), borderColor: hexToRgb(o.color), borderWidth: o.width })
        break
      case 'ink': {
        const color = hexToRgb(o.color)
        for (let i = 1; i < o.points.length; i++) {
          const [x1, y1] = toPdf(page, ...o.points[i - 1])
          const [x2, y2] = toPdf(page, ...o.points[i])
          page.drawLine({ start: { x: x1, y: y1 }, end: { x: x2, y: y2 }, thickness: o.width, color, lineCap: LineCapStyle.Round })
        }
        break
      }
      case 'arrow': {
        const color = hexToRgb(o.color)
        const line = (ax: number, ay: number, bx: number, by: number) => {
          const [x1, y1] = toPdf(page, ax, ay)
          const [x2, y2] = toPdf(page, bx, by)
          page.drawLine({ start: { x: x1, y: y1 }, end: { x: x2, y: y2 }, thickness: o.width, color, lineCap: LineCapStyle.Round })
        }
        line(o.x1, o.y1, o.x2, o.y2)
        for (const [hx, hy] of arrowHead(o)) line(o.x2, o.y2, hx, hy)
        break
      }
      case 'note': {
        const [x, y] = toPdf(page, o.x, o.y)
        const annot = doc.context.obj({
          Type: 'Annot', Subtype: 'Text', Rect: [x, y - 20, x + 20, y], Name: 'Comment', Open: false,
          C: [1, 0.82, 0.2], F: 4, Contents: PDFHexString.fromText(o.text), T: PDFHexString.fromText('Omnia'),
        })
        page.node.addAnnot(doc.context.register(annot))
        break
      }
    }
  }

  if (fields.length > 0) {
    const form = doc.getForm()
    for (const field of fields) {
      try {
        const f = form.getField(field.name)
        if (f instanceof PDFTextField && field.type === 'text') f.setText(field.value || undefined)
        else if (f instanceof PDFCheckBox && field.type === 'check') field.value ? f.check() : f.uncheck()
        else if ((f instanceof PDFDropdown || f instanceof PDFOptionList) && field.type === 'choice' && field.value) f.select(field.value)
        else if (f instanceof PDFRadioGroup && field.type === 'choice' && field.value) f.select(field.value)
      } catch {
        /* alan bulunamadı veya salt okunur */
      }
    }
    // Türkçe karakterler için alan görünümleri gömülü yazı tipiyle yeniden çizilir.
    form.updateFieldAppearances(await font(defaultFont, false))
  }

  return doc.save()
}

export function arrowHead(o: { x1: number; y1: number; x2: number; y2: number; width: number }): [number, number][] {
  const angle = Math.atan2(o.y2 - o.y1, o.x2 - o.x1)
  const len = 8 + o.width * 3
  return [angle + Math.PI * 0.82, angle - Math.PI * 0.82].map((a) => [o.x2 + Math.cos(a) * len, o.y2 + Math.sin(a) * len])
}

/** Karartma alanlarını sunucuya gönderir; sayfalar görüntüye çevrilip alanlar silinir. */
export async function applyRedactions(bytes: Uint8Array, rects: Extract<Obj, { kind: 'redact' }>[]): Promise<Uint8Array> {
  const form = new FormData()
  form.append('file', new Blob([bytes as BlobPart], { type: 'application/pdf' }), 'in.pdf')
  form.append('rects', JSON.stringify(rects.map((r) => ({ page: r.page + 1, x: r.x, y: r.y, w: r.w, h: r.h }))))
  const res = await fetch('/api/pdf/redact', { method: 'POST', headers: { 'X-Omnia': '1' }, body: form })
  if (!res.ok) {
    const data = await res.json().catch(() => ({}))
    throw new ApiError(data.error ?? 'Karartma uygulanamadı.', data.detail)
  }
  return new Uint8Array(await res.arrayBuffer())
}

/** Düzenlenmiş PDF'i çıktı klasörüne kaydeder (İşler'de görünür). */
export async function saveToOutput(bytes: Uint8Array, name: string): Promise<string> {
  const form = new FormData()
  form.append('files', new Blob([bytes as BlobPart], { type: 'application/pdf' }), name)
  const res = await fetch('/api/pdf/save', { method: 'POST', headers: { 'X-Omnia': '1' }, body: form })
  const data = await res.json().catch(() => ({}))
  if (!res.ok) throw new ApiError(data.error ?? 'Kaydedilemedi.', data.detail)
  return data.jobId
}

export function downloadBytes(bytes: Uint8Array, name: string) {
  const url = URL.createObjectURL(new Blob([bytes as BlobPart], { type: 'application/pdf' }))
  const a = document.createElement('a')
  a.href = url
  a.download = name
  a.click()
  setTimeout(() => URL.revokeObjectURL(url), 10_000)
}

// ---- Filigran ve sayfa numarası (Araçlar sekmesi) ----

export interface WatermarkOptions { text: string; size: number; opacity: number; color: string; diagonal: boolean; font: string }

export async function addWatermark(bytes: ArrayBuffer, o: WatermarkOptions): Promise<Uint8Array> {
  const doc = await PDFDocument.load(bytes, { updateMetadata: false })
  const f = await (await fontEmbedder(doc))(o.font, true)
  for (const page of doc.getPages()) {
    const c = page.getCropBox()
    const rot = rotationOf(page)
    const width = f.widthOfTextAtSize(o.text, o.size)
    const angle = (o.diagonal ? 45 : 0) + rot
    const rad = (angle * Math.PI) / 180
    // Metnin ortası sayfanın ortasına gelsin.
    const cx = c.x + c.width / 2
    const cy = c.y + c.height / 2
    const x = cx - (Math.cos(rad) * width) / 2 + (Math.sin(rad) * o.size) / 3
    const y = cy - (Math.sin(rad) * width) / 2 - (Math.cos(rad) * o.size) / 3
    page.drawText(o.text, { x, y, size: o.size, font: f, color: hexToRgb(o.color), opacity: o.opacity, rotate: degrees(angle) })
  }
  return doc.save()
}

export interface PageNumberOptions { format: string; position: 'bottom-center' | 'bottom-right' | 'bottom-left' | 'top-right'; size: number; start: number; skipFirst: boolean; font: string }

export async function addPageNumbers(bytes: ArrayBuffer, o: PageNumberOptions): Promise<Uint8Array> {
  const doc = await PDFDocument.load(bytes, { updateMetadata: false })
  const f = await (await fontEmbedder(doc))(o.font, false)
  const pages = doc.getPages()
  const total = pages.length - (o.skipFirst ? 1 : 0) + o.start - 1
  pages.forEach((page, i) => {
    if (o.skipFirst && i === 0) return
    const n = i + o.start - (o.skipFirst ? 1 : 0)
    const text = o.format.replace('{n}', String(n)).replace('{total}', String(total))
    const { width: pw, height: ph } = displaySize(page)
    const tw = f.widthOfTextAtSize(text, o.size)
    const margin = 28
    const dx = o.position.endsWith('right') ? pw - margin - tw : o.position.endsWith('left') ? margin : (pw - tw) / 2
    const dy = o.position.startsWith('top') ? margin + o.size : ph - margin
    const [x, y] = toPdf(page, dx, dy)
    page.drawText(text, { x, y, size: o.size, font: f, color: rgb(0.2, 0.2, 0.2), rotate: degrees(rotationOf(page)) })
  })
  return doc.save()
}

function displaySize(page: PDFPage) {
  const c = page.getCropBox()
  return rotationOf(page) % 180 === 0 ? { width: c.width, height: c.height } : { width: c.height, height: c.width }
}


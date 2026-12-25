"""Reads scanned pages with the text recogniser built into Windows. It works offline and costs nothing."""
from __future__ import annotations
import asyncio
import pymupdf

def words(page, zoom: float = 2.5) -> list[tuple[float, float, float, float, str]]:
    """(x0, y0, x1, y1, word) in page points. Empty when Windows has no English recogniser."""
    from winrt.windows.globalization import Language
    from winrt.windows.graphics.imaging import BitmapPixelFormat, SoftwareBitmap
    from winrt.windows.media.ocr import OcrEngine
    from winrt.windows.storage.streams import DataWriter
    px = page.get_pixmap(matrix=pymupdf.Matrix(zoom, zoom), colorspace=pymupdf.csGRAY, alpha=False); w, h = px.width, px.height
    data = px.samples if px.stride == w else b"".join(px.samples[y * px.stride:y * px.stride + w] for y in range(h))
    async def go():
        out = DataWriter(); out.write_bytes(data); bmp = SoftwareBitmap.create_copy_from_buffer(out.detach_buffer(), BitmapPixelFormat.GRAY8, w, h)
        engine = OcrEngine.try_create_from_language(Language("en-GB")) or OcrEngine.try_create_from_language(Language("en-US")) or OcrEngine.try_create_from_user_profile_languages()
        return await engine.recognize_async(bmp) if engine else None
    r = asyncio.run(go())
    return [(b.x / zoom, b.y / zoom, (b.x + b.width) / zoom, (b.y + b.height) / zoom, k.text) for l in (r.lines if r else []) for k in l.words for b in [k.bounding_rect]]

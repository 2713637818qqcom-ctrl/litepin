# -*- coding: utf-8 -*-
"""
LitePin local offline RapidOCR (PP-OCRv6) persistent worker.
Communicates via single-line UTF-8 JSON over stdin/stdout (no network ports).
All engine logs are redirected to stderr so stdout carries pure JSON responses.
"""
import io
import json
import logging
import os
import sys
import traceback

# Force UTF-8 on stdio on Windows
if hasattr(sys.stdin, "reconfigure"):
    sys.stdin.reconfigure(encoding="utf-8", errors="replace")
if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
if hasattr(sys.stderr, "reconfigure"):
    sys.stderr.reconfigure(encoding="utf-8", errors="replace")

# Redirect any library stdout chatter to stderr during import/init
_real_stdout = sys.stdout
sys.stdout = sys.stderr

logging.disable(logging.WARNING)

import numpy as np
from PIL import Image
from rapidocr import RapidOCR


def emit(obj):
    _real_stdout.write(json.dumps(obj, ensure_ascii=False) + "\n")
    _real_stdout.flush()


def quad_to_xywh(quad, offset_y=0.0):
    xs = [float(p[0]) for p in quad]
    ys = [float(p[1]) + offset_y for p in quad]
    x0 = min(xs)
    y0 = min(ys)
    x1 = max(xs)
    y1 = max(ys)
    return [round(x0, 1), round(y0, 1), round(max(1.0, x1 - x0), 1), round(max(1.0, y1 - y0), 1)]


def is_cjk(ch):
    code = ord(ch)
    return (
        (0x4E00 <= code <= 0x9FFF)
        or (0x3400 <= code <= 0x4DBF)
        or (0x3000 <= code <= 0x303F)
        or (0xFF00 <= code <= 0xFFEF)
        or (0x3040 <= code <= 0x30FF)
    )


def build_words_for_line(line_text, line_box_xywh, raw_words, offset_y):
    """Build character/word boxes with accurate spaceBefore flags."""
    words_out = []
    if raw_words:
        # Walk line_text to preserve exact spaces emitted by PP-OCR recognizer
        src = line_text or ""
        pos = 0
        line_h = max(8.0, line_box_xywh[3])
        prev_right = None
        prev_char = None

        for item in raw_words:
            tok = str(item[0])
            score = float(item[1]) if len(item) > 1 and item[1] is not None else 1.0
            quad = item[2] if len(item) > 2 else None
            if not tok or not tok.strip() or quad is None:
                continue
            # Filter obvious low-confidence ghost characters
            if score < 0.42 and len(raw_words) > 2:
                continue

            b = quad_to_xywh(quad, offset_y)
            space_before = False

            # Match token position in line_text to detect real spaces
            found = src.find(tok, pos)
            if found >= 0:
                between = src[pos:found]
                if " " in between or "\t" in between:
                    space_before = True
                pos = found + len(tok)
            elif prev_right is not None and prev_char is not None:
                gap = b[0] - prev_right
                if gap > line_h * 0.26 and not is_cjk(prev_char) and not is_cjk(tok[0]):
                    space_before = True

            if len(words_out) == 0:
                space_before = False

            words_out.append({"t": tok, "b": b, "s": space_before})
            prev_right = b[0] + b[2]
            prev_char = tok[-1]

    if not words_out and line_text:
        # Fallback: proportional subdivision of line_box
        lx, ly, lw, lh = line_box_xywh
        chars = list(line_text)
        weights = [1.0 if is_cjk(c) else (0.35 if c == " " else 0.55) for c in chars]
        total_w = sum(weights) or 1.0
        cx = lx
        pending_space = False
        for ch, wt in zip(chars, weights):
            cw = lw * (wt / total_w)
            if ch.isspace():
                pending_space = True
            else:
                words_out.append({
                    "t": ch,
                    "b": [round(cx, 1), round(ly, 1), round(max(1.0, cw), 1), round(lh, 1)],
                    "s": pending_space and len(words_out) > 0,
                })
                pending_space = False
            cx += cw

    return words_out


def recognize_array(engine, img_np, offset_y=0.0):
    res = engine(img_np, return_word_box=True)
    lines = []
    if res is None or not getattr(res, "txts", None):
        return lines

    txts = res.txts
    boxes = res.boxes
    scores = getattr(res, "scores", None)
    word_results = getattr(res, "word_results", None)

    for idx, (txt, box) in enumerate(zip(txts, boxes)):
        text = (txt or "").strip()
        if not text:
            continue
        sc = float(scores[idx]) if scores is not None and idx < len(scores) else 1.0
        if sc < 0.35:
            continue

        line_xywh = quad_to_xywh(box, offset_y)
        raw_words = word_results[idx] if (word_results is not None and idx < len(word_results)) else None
        words = build_words_for_line(text, line_xywh, raw_words, offset_y)
        if not words:
            continue

        lines.append({
            "text": text,
            "box": line_xywh,
            "words": words,
        })
    return lines


def append_dedup_lines(target, next_lines):
    if not next_lines:
        return
    if not target:
        target.extend(next_lines)
        return

    # Deduplicate overlapping lines from chunk seam using both text & Y overlap
    for nl in next_lines:
        ny = nl["box"][1]
        nh = nl["box"][3]
        ntxt = nl["text"]
        duplicate = False
        for existing in target[-8:]:
            ey = existing["box"][1]
            eh = existing["box"][3]
            if abs(ny - ey) < max(nh, eh) * 0.65 and (
                existing["text"] == ntxt
                or (len(ntxt) >= 4 and (ntxt in existing["text"] or existing["text"] in ntxt))
            ):
                duplicate = True
                break
        if not duplicate:
            target.append(nl)


def process_image(engine, img_path):
    with Image.open(img_path) as im:
        rgb = im.convert("RGB")
        w, h = rgb.size
        # Add clean 20px padding around small/edge text so edge lines are never clipped
        pad = 20
        chunk_max_h = 2000

        all_lines = []
        chunks = 0

        if h <= chunk_max_h:
            chunks = 1
            bg = rgb.getpixel((min(2, w - 1), min(2, h - 1)))
            canvas = Image.new("RGB", (w + pad * 2, h + pad * 2), bg)
            canvas.paste(rgb, (pad, pad))
            raw_lines = recognize_array(engine, np.array(canvas), offset_y=0.0)
            for ln in raw_lines:
                ln["box"][0] = round(max(0.0, ln["box"][0] - pad), 1)
                ln["box"][1] = round(max(0.0, ln["box"][1] - pad), 1)
                for wd in ln["words"]:
                    wd["b"][0] = round(max(0.0, wd["b"][0] - pad), 1)
                    wd["b"][1] = round(max(0.0, wd["b"][1] - pad), 1)
            all_lines.extend(raw_lines)
        else:
            overlap = 90
            y = 0
            bg = rgb.getpixel((min(2, w - 1), min(2, h - 1)))
            while y < h:
                ch = min(chunk_max_h, h - y)
                crop = rgb.crop((0, y, w, y + ch))
                canvas = Image.new("RGB", (w + pad * 2, ch + pad * 2), bg)
                canvas.paste(crop, (pad, pad))
                chunks += 1
                raw_lines = recognize_array(engine, np.array(canvas), offset_y=0.0)
                for ln in raw_lines:
                    ln["box"][0] = round(max(0.0, ln["box"][0] - pad), 1)
                    ln["box"][1] = round(max(0.0, ln["box"][1] - pad + y), 1)
                    for wd in ln["words"]:
                        wd["b"][0] = round(max(0.0, wd["b"][0] - pad), 1)
                        wd["b"][1] = round(max(0.0, wd["b"][1] - pad + y), 1)
                append_dedup_lines(all_lines, raw_lines)
                if y + ch >= h:
                    break
                y += (chunk_max_h - overlap)

    return {"ok": True, "chunks": chunks, "lines": all_lines}


def main():
    threads = min(8, max(2, os.cpu_count() or 4))
    engine = RapidOCR(params={
        "Global.use_cls": False,
        "EngineConfig.onnxruntime.intra_op_num_threads": threads,
    })
    emit({"ready": True})

    for raw in sys.stdin:
        line = raw.strip()
        if not line:
            continue
        try:
            req = json.loads(line)
        except Exception:
            emit({"ok": False, "error": "invalid json"})
            continue

        if req.get("cmd") == "quit":
            break

        img_path = req.get("path")
        if not img_path or not os.path.exists(img_path):
            emit({"ok": False, "error": "image file not found"})
            continue

        try:
            res = process_image(engine, img_path)
            emit(res)
        except Exception as exc:
            sys.stderr.write(traceback.format_exc() + "\n")
            emit({"ok": False, "error": str(exc)})


if __name__ == "__main__":
    main()

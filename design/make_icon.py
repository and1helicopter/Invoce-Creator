"""Рисует app.ico и значок Android. Запуск из корня проекта: python design/make_icon.py (нужен pymupdf)."""
import struct
import fitz

BLUE, WHITE, FOLD = (7/255, 93/255, 183/255), (1, 1, 1), (0.71, 0.82, 0.94)


def draw(size, color=BLUE, tile=True):
    page = fitz.open().new_page(width=256, height=256)
    small = size <= 24
    s = page.new_shape()
    if tile:
        s.draw_rect(fitz.Rect(4, 4, 252, 252), radius=0.22)
        s.finish(fill=color, color=None)
    l, t, r, b, f = (56, 32, 200, 224, 56) if small else (66, 40, 190, 216, 44)
    s.draw_polyline([(l, t), (r - f, t), (r, t + f), (r, b), (l, b), (l, t)])
    s.finish(fill=WHITE, color=WHITE, width=8, lineJoin=1)
    s.draw_polyline([(r - f, t), (r - f, t + f), (r, t + f), (r - f, t)])
    s.finish(fill=FOLD, color=FOLD, width=4, lineJoin=1)
    if small:
        for y in (128, 176):
            s.draw_rect(fitz.Rect(l + 24, y, r - 24, y + 20))
        s.finish(fill=color, color=None)
    s.commit()
    if not small:
        font = fitz.Font(fontfile="C:/Windows/Fonts/segoeuib.ttf")
        w = fitz.TextWriter(page.rect, color=color)
        w.append((128 - font.text_length("€", 124) / 2, 196), "€", font=font, fontsize=124)
        w.write_text(page)
    return page.get_pixmap(matrix=fitz.Matrix(size / 256, size / 256), alpha=True).tobytes("png")


sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
images = [draw(s) for s in sizes]
offset, head = 6 + 16 * len(sizes), struct.pack("<HHH", 0, 1, len(sizes))
for s, png in zip(sizes, images):
    head += struct.pack("<BBBBHHII", s % 256, s % 256, 0, 0, 1, 32, len(png), offset)
    offset += len(png)
with open("src/InvoiceCreator/app.ico", "wb") as f:
    f.write(head + b"".join(images))

# Android режет края значка под форму телефона, поэтому документ меньше и без подложки; фон задан в colors.xml.
GREEN = (11/255, 122/255, 85/255)
layer = fitz.open()
page = layer.new_page(width=432, height=432)
page.insert_image(fitz.Rect(56, 56, 376, 376), stream=draw(640, GREEN, tile=False))
page.get_pixmap(alpha=True).save("src/InvoiceCreator.Android/Resources/mipmap-xxxhdpi/appicon_foreground.png")

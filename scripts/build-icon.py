"""Preserve supplied Qiao artwork; generate crisp RGBA frames for Windows DPI sizes."""
from pathlib import Path
import argparse
import struct
import io
from PIL import Image, ImageFilter, ImageFont, ImageDraw

parser = argparse.ArgumentParser()
parser.add_argument('--source', type=Path, default=Path('Qiao_Sch.ico'))
parser.add_argument('--output', type=Path, default=Path('GUI/SCH-AI.Desktop/Assets/Qiao_Sch.ico'))
args = parser.parse_args()
source = Image.open(args.source).convert('RGBA')
frames = []
sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
for size in sizes:
    artwork = source.crop((18,18,238,238)) if size <= 48 else source
    frame = artwork.resize((size, size), Image.Resampling.LANCZOS)
    if size <= 64:
        frame = frame.filter(ImageFilter.UnsharpMask(radius=.45, percent=105, threshold=3))
    if size <= 48:
        mask = Image.new('L',(size*4,size*4))
        ImageDraw.Draw(mask).rounded_rectangle((0,0,size*4-1,size*4-1),radius=size*.65,fill=255)
        frame.putalpha(mask.resize((size,size),Image.Resampling.LANCZOS))
    if size <= 24:
        # Optical small-size version: remove 3D letter shadows and give each glyph
        # a distinct high-contrast stroke. Same word/palette, not a different logo.
        scale = 4
        tiny = Image.new('RGBA',(size*scale,size*scale))
        draw = ImageDraw.Draw(tiny)
        draw.rounded_rectangle((0,0,size*scale-1,size*scale-1),radius=size*.65,
                               fill=(15,43,99,255),outline=(81,132,209,255),width=2)
        font_path=Path('C:/Windows/Fonts/arialbd.ttf')
        font_size=int(size*.46*scale)
        font=ImageFont.truetype(str(font_path),font_size)
        while draw.textbbox((0,0),'Qiao',font=font)[2] > (size-2)*scale:
            font_size-=1; font=ImageFont.truetype(str(font_path),font_size)
        box=draw.textbbox((0,0),'Qiao',font=font)
        draw.text(((size*scale-box[2])/2,(size*scale-(box[3]-box[1]))/2-box[1]),'Qiao',font=font,fill='white')
        draw.line((size*.18*scale,size*.2*scale,size*.42*scale,size*.2*scale),fill=(91,147,222,255),width=2)
        draw.line((size*.58*scale,size*.8*scale,size*.82*scale,size*.8*scale),fill=(91,147,222,255),width=2)
        frame=tiny.resize((size,size),Image.Resampling.LANCZOS)
    stream = io.BytesIO()
    frame.save(stream, format='PNG')
    frames.append(stream.getvalue())
offset = 6 + 16 * len(frames)
entries = []
for size, frame in zip(sizes, frames):
    entries.append(struct.pack('<BBBBHHII', size if size < 256 else 0, size if size < 256 else 0,
                               0, 0, 1, 32, len(frame), offset))
    offset += len(frame)
args.output.parent.mkdir(parents=True, exist_ok=True)
args.output.write_bytes(struct.pack('<HHH', 0, 1, len(frames)) + b''.join(entries) + b''.join(frames))
check = Image.open(args.output)
assert check.ico.sizes() == {(n, n) for n in sizes}
print('Icon frames:', sizes, 'Output:', args.output)

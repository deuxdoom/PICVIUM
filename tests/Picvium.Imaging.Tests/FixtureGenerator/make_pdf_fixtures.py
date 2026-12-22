"""Independent ISO 32000 PDF fixtures. No PDFium or ImageMagick is used."""
from pathlib import Path


def pdf(objects):
    data = bytearray(b'%PDF-1.7\n%\xe2\xe3\xcf\xd3\n')
    offsets = [0]
    for i, obj in enumerate(objects, 1):
        offsets.append(len(data))
        data.extend(f'{i} 0 obj\n{obj}\nendobj\n'.encode('ascii'))
    xref = len(data)
    data.extend(f'xref\n0 {len(offsets)}\n0000000000 65535 f \n'.encode())
    for offset in offsets[1:]:
        data.extend(f'{offset:010d} 00000 n \n'.encode())
    data.extend(f'trailer\n<< /Size {len(offsets)} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n'.encode())
    return data


def stream(content):
    return f'<< /Length {len(content)} >>\nstream\n{content}\nendstream'


def long_page():
    content = '\n'.join(
        f'BT /F1 12 Tf 20 {y} Td (PDF sharpness 0123456789 - {y}) Tj ET\n'
        f'0.25 w 20 {y-8} m 280 {y-8} l S'
        for y in range(5900, 0, -100))
    return pdf([
        '<< /Type /Catalog /Pages 2 0 R >>',
        '<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 6000] /Contents 4 0 R '
        '/Resources << /Font << /F1 5 0 R >> >> >>',
        stream(content),
        '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>',
    ])


if __name__ == '__main__':
    folder = Path(__file__).resolve().parent.parent / 'Fixtures'
    (folder / 'pdf-long.pdf').write_bytes(long_page())
    quadrants = '1 0 0 rg 0 18 24 18 re f\n0 1 0 rg 24 18 24 18 re f\n0 0 1 rg 0 0 24 18 re f\n'
    objects = [
        '<< /Type /Catalog /Pages 2 0 R >>',
        '<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>',
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 48 36] /Contents 6 0 R >>',
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 48 36] /Rotate 90 /Contents 6 0 R >>',
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 48 36] /CropBox [0 18 24 36] /Contents 6 0 R >>',
        stream(quadrants),
    ]
    (folder / 'pdf-pages.pdf').write_bytes(pdf(objects))
    objects[0] = r'<< /Type /Catalog /Pages 2 0 R /OpenAction << /S /JavaScript /JS (app.alert\(1\)) >> >>'
    objects[2] = objects[2][:-2] + ' /AA << /O << /S /Launch /F (picvium-pdf-must-not-run.exe) >> >> >>'
    (folder / 'pdf-active.pdf').write_bytes(pdf(objects))
    from pypdf import PdfReader, PdfWriter
    writer = PdfWriter()
    writer.append(PdfReader(folder / 'pdf-pages.pdf'))
    writer.encrypt('picvium-test-password', algorithm='RC4-128')
    with (folder / 'pdf-password.pdf').open('wb') as output:
        writer.write(output)

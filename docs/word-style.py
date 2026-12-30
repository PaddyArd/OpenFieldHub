"""Styles the Word guides. Called by build-word.sh."""
import sys
from docx import Document
from docx.enum.style import WD_STYLE_TYPE
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Cm, Pt, RGBColor

BLUE, TEXT, MUTED = RGBColor(0x00, 0x65, 0x7C), RGBColor(0x0B, 0x1F, 0x3A), RGBColor(0x4A, 0x5B, 0x6D)


def font(style, name, size, colour=None, bold=None):
    style.font.name, style.font.size = name, Pt(size)
    fonts = style.element.get_or_add_rPr().get_or_add_rFonts()
    for key in list(fonts.attrib):
        if "Theme" in key or "theme" in key:
            del fonts.attrib[key]
    for key in ("w:ascii", "w:hAnsi", "w:cs", "w:eastAsia"):
        fonts.set(qn(key), name)
    if colour is not None:
        style.font.color.rgb = colour
    if bold is not None:
        style.font.bold = bold


def element(tag, **values):
    e = OxmlElement(tag)
    for key, value in values.items():
        e.set(qn("w:" + key), str(value))
    return e


def shade(properties, fill):
    for old in properties.findall(qn("w:shd")):
        properties.remove(old)
    properties.append(element("w:shd", val="clear", color="auto", fill=fill))


def reference(path):
    doc = Document(path)
    s = doc.styles
    for name in ("Normal", "Body Text", "First Paragraph", "Compact"):
        font(s[name], "Segoe UI", 10, TEXT)
    for name in ("Body Text", "First Paragraph"):
        s[name].paragraph_format.space_before, s[name].paragraph_format.space_after = Pt(0), Pt(7)
        s[name].paragraph_format.line_spacing = 1.15
    s["Compact"].paragraph_format.space_before = s["Compact"].paragraph_format.space_after = Pt(2)
    font(s["Title"], "Segoe UI Semibold", 26, BLUE, False)
    font(s["Subtitle"], "Segoe UI", 13, MUTED, False)
    for level, size in ((1, 17), (2, 13), (3, 11)):
        style = next(x for x in s if x.element.get(qn("w:styleId")) == f"Heading{level}")
        font(style, "Segoe UI Semibold", size, BLUE if level == 1 else TEXT, False)
        style.paragraph_format.space_before, style.paragraph_format.space_after = Pt(20 if level == 1 else 13), Pt(5)
        style.paragraph_format.keep_with_next = True
    font(s["Image Caption"], "Segoe UI", 9, MUTED)
    s["Image Caption"].font.italic = False
    s["Captioned Figure"].paragraph_format.keep_with_next = True
    font(s["Verbatim Char"], "Consolas", 9.5)
    code = s.add_style("Source Code", WD_STYLE_TYPE.PARAGRAPH)
    code.base_style = s["Normal"]
    font(code, "Consolas", 9, TEXT)
    code.paragraph_format.space_before, code.paragraph_format.space_after = Pt(3), Pt(9)
    shade(code.element.get_or_add_pPr(), "EBEFF2")
    font(s["Hyperlink"], "Segoe UI", 10, BLUE)
    doc.save(path)


def finish(path):
    doc = Document(path)
    for section in doc.sections:
        section.page_width, section.page_height = Cm(21), Cm(29.7)
        section.left_margin = section.right_margin = Cm(2.2)
        section.top_margin = section.bottom_margin = Cm(2)
        paragraph = section.footer.paragraphs[0]
        paragraph.text = f"{doc.core_properties.title}, OpenFieldHub    Page "
        for kind, text in (("begin", None), (None, "PAGE"), ("end", None)):
            run = paragraph.add_run()
            if kind:
                run._r.append(element("w:fldChar", fldCharType=kind))
            else:
                instruction = element("w:instrText")
                instruction.text = text
                run._r.append(instruction)
        for run in paragraph.runs:
            run.font.size, run.font.color.rgb = Pt(8.5), MUTED
    width = doc.sections[0].page_width - doc.sections[0].left_margin - doc.sections[0].right_margin

    for table in doc.tables:
        properties = table._tbl.tblPr
        for old in properties.findall(qn("w:tblW")):
            properties.remove(old)
        properties.append(element("w:tblW", w=5000, type="pct"))
        # Pandoc puts each picture with its caption in a table of its own.
        if table._tbl.findall(".//" + qn("w:drawing")):
            margins = element("w:tblCellMar")
            for side in ("left", "right"):
                margins.append(element("w:" + side, w=0, type="dxa"))
            properties.append(margins)
            continue
        borders = element("w:tblBorders")
        for side in ("top", "bottom", "insideH"):
            borders.append(element("w:" + side, val="single", sz=4, space=0, color="BCC7D0"))
        properties.append(borders)
        margins = element("w:tblCellMar")
        for side in ("top", "left", "bottom", "right"):
            margins.append(element("w:" + side, w=60 if side in ("top", "bottom") else 90, type="dxa"))
        properties.append(margins)
        for i, row in enumerate(table.rows):
            row_properties = row._tr.get_or_add_trPr()
            row_properties.append(element("w:cantSplit"))
            for cell in row.cells:
                if i == 0:
                    shade(cell._tc.get_or_add_tcPr(), "D3DCE3")
                    for paragraph in cell.paragraphs:
                        for run in paragraph.runs:
                            run.font.bold = True

    # Pictures at the full width of the text, and never higher than half a page.
    for shape in doc.inline_shapes:
        scale = min(width / shape.width, Cm(13) / shape.height)
        shape.width, shape.height = int(shape.width * scale), int(shape.height * scale)

    # Text that follows a table or a list needs some air.
    body = doc.element.body
    for paragraph in doc.paragraphs:
        before = paragraph._p.getprevious()
        if before is None or paragraph.style.name.startswith("Heading") or paragraph.style.name == "Compact":
            continue
        listed = before.tag == qn("w:p") and before.find(".//" + qn("w:numPr")) is not None and paragraph._p.find(".//" + qn("w:numPr")) is None
        if before.tag == qn("w:tbl") or listed:
            paragraph.paragraph_format.space_before = Pt(8)

    contents(doc, body.find(qn("w:sdt")))
    doc.save(path)


def contents(doc, field):
    """Replaces the contents field, which stays empty until Word updates it, with links to the headings."""
    last = field.getprevious()
    body = doc.element.body
    body.remove(field)
    for heading in [p for p in doc.paragraphs if p.style.element.get(qn("w:styleId")) in ("Heading1", "Heading2")]:
        mark = heading._p.find(qn("w:bookmarkStart"))
        if mark is None:
            mark = heading._p.getprevious()
        name = mark.get(qn("w:name"))
        assert name, heading.text
        line = doc.add_paragraph(style="Compact")
        line.paragraph_format.left_indent = Cm(0 if heading.style.element.get(qn("w:styleId")) == "Heading1" else 0.7)
        link = element("w:hyperlink", anchor=name, history=1)
        run = line.add_run(heading.text)
        run.font.color.rgb = BLUE
        link.append(run._r)
        line._p.append(link)
        last.addnext(line._p)
        last = line._p
    gap = doc.add_paragraph()
    last.addnext(gap._p)


{"reference": reference, "finish": finish}[sys.argv[1]](sys.argv[2])

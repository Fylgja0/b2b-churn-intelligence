"""
B2B Churn Intelligence — Akademik Final Raporu DOCX ve PDF Üreticisi.

docs/final-report/final-raporu.md yapısını ve doğrulanmış JSON/CSV/PNG/Python
kaynaklarını esas alarak A4, Times New Roman 12 pt, 1,5 satır aralıklı, iki yana
yaslı, kapak sayfalı, otomatik güncellenebilir içindekiler tablolu, sayfa numaralı
DOCX ve PDF çıktıları üretir.
"""

from __future__ import annotations

import json
import os
import re
import subprocess
import tempfile
import textwrap
import zipfile
from pathlib import Path
from typing import Any, Dict, List, Optional, Sequence, Tuple
from xml.sax.saxutils import escape

from PIL import Image
from pypdf import PdfReader

SCRIPT_DIR = Path(__file__).resolve().parent
REPO_ROOT = SCRIPT_DIR.parent.parent
EXPORTS_DIR = SCRIPT_DIR / "exports"
DOCX_PATH = EXPORTS_DIR / "B2B_Churn_Intelligence_Final_Rapor.docx"
PDF_PATH = EXPORTS_DIR / "B2B_Churn_Intelligence_Final_Rapor.pdf"

FIGURES_DIR = REPO_ROOT / "ml" / "reports" / "eda" / "figures"
CALIBRATION_FIG = REPO_ROOT / "ml" / "reports" / "modeling" / "experiments" / "probability_calibration" / "reliability_diagram.png"
HISTORICAL_DEMO_FIG = SCRIPT_DIR / "figures" / "historical_demo_prediction_run.png"

# A4 geometry: 210mm x 297mm = 11906 x 16838 twips; 2.5cm margins = 1417 twips
# Printable width = 11906 - 2*1417 = 9072 twips (~16.0 cm)
PAGE_W_TWIPS = 11906
PAGE_H_TWIPS = 16838
MARGIN_TWIPS = 1417
CONTENT_W_TWIPS = PAGE_W_TWIPS - 2 * MARGIN_TWIPS  # 9072 twips
EMU_PER_CM = 360000

NAVY = "1F3864"
SLATE = "2F5496"
DARK_TEXT = "1A1A1A"
MUTED = "595959"
ROW_ALT = "F4F6F9"
BORDER_HEX = "CBD5E1"
CODE_BG = "F6F8FA"
CODE_BORDER = "D0D7DE"


def extract_code_lines(rel_path: str, start_line: int, end_line: int, max_width: int = 86) -> str:
    """Read verbatim lines [start_line, end_line] (1-indexed) from a repo Python file."""
    full_path = REPO_ROOT / rel_path
    lines = full_path.read_text(encoding="utf-8").splitlines()
    selected = lines[start_line - 1 : end_line]
    wrapped: List[str] = []
    for line in selected:
        if len(line) <= max_width:
            wrapped.append(line)
        else:
            indent = len(line) - len(line.lstrip(" "))
            cont_indent = " " * min(indent + 4, 24)
            parts = textwrap.wrap(
                line,
                width=max_width,
                subsequent_indent=cont_indent,
                break_long_words=False,
                break_on_hyphens=False,
            )
            wrapped.extend(parts or [""])
    return "\n".join(wrapped)


class OOXMLDocBuilder:
    """Pure-Python OOXML (.docx) document builder with academic styling."""

    def __init__(self) -> None:
        self.body_parts: List[str] = []
        self.images: List[Tuple[str, Path, str]] = []  # (rId, path, media_name)
        self.toc_entries: List[Tuple[int, str, str]] = []  # (level, title, bookmark)
        self._img_counter = 0
        self._bm_counter = 0

    def add_raw(self, xml: str) -> None:
        self.body_parts.append(xml)

    def add_page_break(self) -> None:
        self.body_parts.append('<w:p><w:r><w:br w:type="page"/></w:r></w:p>')

    def _run_xml(
        self,
        text: str,
        bold: bool = False,
        italic: bool = False,
        size_half_pt: int = 24,
        color: str = DARK_TEXT,
        font: str = "Times New Roman",
    ) -> str:
        rpr = [
            f'<w:rFonts w:ascii="{font}" w:hAnsi="{font}" w:cs="{font}"/>',
            f'<w:sz w:val="{size_half_pt}"/>',
            f'<w:szCs w:val="{size_half_pt}"/>',
            f'<w:color w:val="{color}"/>',
        ]
        if bold:
            rpr.append("<w:b/>")
        if italic:
            rpr.append("<w:i/>")
        return f'<w:r><w:rPr>{"".join(rpr)}</w:rPr><w:t xml:space="preserve">{escape(text)}</w:t></w:r>'

    def _rich_runs(
        self,
        text: str,
        size_half_pt: int = 24,
        color: str = DARK_TEXT,
        italic_all: bool = False,
        bold_all: bool = False,
    ) -> str:
        """Parse **bold**, *italic*, and `code` inline markdown (including `code` inside **bold**) into OOXML runs."""
        token_re = re.compile(r"(\*\*[^*]+\*\*|`[^`]+`|\*[^*]+\*)")
        out: List[str] = []
        pos = 0
        for m in token_re.finditer(text):
            if m.start() > pos:
                out.append(
                    self._run_xml(
                        text[pos : m.start()],
                        bold=bold_all,
                        italic=italic_all,
                        size_half_pt=size_half_pt,
                        color=color,
                    )
                )
            tok = m.group(0)
            if tok.startswith("**"):
                inner = tok[2:-2]
                if "`" in inner:
                    out.append(
                        self._rich_runs(
                            inner,
                            size_half_pt=size_half_pt,
                            color=color,
                            italic_all=italic_all,
                            bold_all=True,
                        )
                    )
                else:
                    out.append(
                        self._run_xml(
                            inner,
                            bold=True,
                            italic=italic_all,
                            size_half_pt=size_half_pt,
                            color=color,
                        )
                    )
            elif tok.startswith("`"):
                out.append(
                    self._run_xml(
                        tok[1:-1],
                        bold=bold_all,
                        italic=False,
                        size_half_pt=max(16, size_half_pt - 3),
                        color="1E293B",
                        font="DejaVu Sans Mono",
                    )
                )
            elif tok.startswith("*"):
                out.append(
                    self._run_xml(
                        tok[1:-1],
                        bold=bold_all,
                        italic=True,
                        size_half_pt=size_half_pt,
                        color=color,
                    )
                )
            pos = m.end()
        if pos < len(text):
            out.append(
                self._run_xml(
                    text[pos:],
                    bold=bold_all,
                    italic=italic_all,
                    size_half_pt=size_half_pt,
                    color=color,
                )
            )
        return "".join(out)

    def add_heading(self, level: int, text: str, page_break_before: bool = False) -> None:
        self._bm_counter += 1
        bm_name = f"_TocSec{self._bm_counter}"
        self.toc_entries.append((level, text, bm_name))

        style_id = f"Heading{level}"
        ppr = [
            f'<w:pStyle w:val="{style_id}"/>',
            "<w:keepNext/>",
            "<w:keepLines/>",
        ]
        if page_break_before:
            ppr.append("<w:pageBreakBefore/>")

        size_map = {1: 28, 2: 26, 3: 24}
        color_map = {1: NAVY, 2: SLATE, 3: DARK_TEXT}
        runs = self._run_xml(text, bold=True, size_half_pt=size_map[level], color=color_map[level])
        self.body_parts.append(
            f'<w:p><w:pPr>{"".join(ppr)}</w:pPr>'
            f'<w:bookmarkStart w:id="{self._bm_counter}" w:name="{bm_name}"/>'
            f'{runs}'
            f'<w:bookmarkEnd w:id="{self._bm_counter}"/></w:p>'
        )

    def add_paragraph(
        self,
        text: str,
        align: str = "both",
        space_before: int = 0,
        space_after: int = 120,
        line_spacing: int = 360,
        italic_all: bool = False,
        size_half_pt: int = 24,
        color: str = DARK_TEXT,
        keep_next: bool = False,
    ) -> None:
        ppr = [
            f'<w:jc w:val="{align}"/>',
            f'<w:spacing w:before="{space_before}" w:after="{space_after}" w:line="{line_spacing}" w:lineRule="auto"/>',
        ]
        if keep_next:
            ppr.append("<w:keepNext/>")
        runs = self._rich_runs(text, size_half_pt=size_half_pt, color=color, italic_all=italic_all)
        self.body_parts.append(f'<w:p><w:pPr>{"".join(ppr)}</w:pPr>{runs}</w:p>')

    def add_bullet(self, text: str) -> None:
        ppr = (
            '<w:jc w:val="both"/>'
            '<w:ind w:left="420" w:hanging="220"/>'
            '<w:spacing w:before="0" w:after="80" w:line="360" w:lineRule="auto"/>'
        )
        bullet_run = self._run_xml("•  ", bold=True, size_half_pt=24, color=NAVY)
        runs = self._rich_runs(text, size_half_pt=24, color=DARK_TEXT)
        self.body_parts.append(f"<w:p><w:pPr>{ppr}</w:pPr>{bullet_run}{runs}</w:p>")

    def add_callout(self, title: str, text: str) -> None:
        ppr = (
            '<w:jc w:val="both"/>'
            '<w:ind w:left="200" w:right="200"/>'
            '<w:spacing w:before="100" w:after="140" w:line="320" w:lineRule="auto"/>'
            f'<w:shd w:val="clear" w:color="auto" w:fill="{ROW_ALT}"/>'
            f'<w:pBdr><w:left w:val="single" w:sz="18" w:space="8" w:color="{SLATE}"/></w:pBdr>'
            "<w:keepLines/>"
        )
        title_run = self._run_xml(f"{title}: ", bold=True, size_half_pt=22, color=NAVY)
        body_runs = self._rich_runs(text, size_half_pt=22, color=DARK_TEXT)
        self.body_parts.append(f"<w:p><w:pPr>{ppr}</w:pPr>{title_run}{body_runs}</w:p>")

    def add_table(
        self,
        caption: str,
        headers: Sequence[str],
        rows: Sequence[Sequence[str]],
        col_widths_twips: Sequence[int],
        alignments: Optional[Sequence[str]] = None,
        font_half_pt: int = 20,
    ) -> None:
        # Caption kept with table
        self.add_paragraph(
            caption,
            align="left",
            space_before=140,
            space_after=60,
            line_spacing=276,
            size_half_pt=22,
            color=NAVY,
            keep_next=True,
        )

        if alignments is None:
            alignments = ["left"] * len(headers)

        grid_cols = "".join(f'<w:gridCol w:w="{w}"/>' for w in col_widths_twips)
        tbl_pr = (
            "<w:tblPr>"
            f'<w:tblW w:w="{sum(col_widths_twips)}" w:type="dxa"/>'
            '<w:tblLayout w:type="fixed"/>'
            '<w:jc w:val="center"/>'
            "<w:tblBorders>"
            f'<w:top w:val="single" w:sz="8" w:space="0" w:color="{NAVY}"/>'
            f'<w:bottom w:val="single" w:sz="8" w:space="0" w:color="{NAVY}"/>'
            f'<w:insideH w:val="single" w:sz="4" w:space="0" w:color="{BORDER_HEX}"/>'
            f'<w:left w:val="none"/><w:right w:val="none"/><w:insideV w:val="none"/>'
            "</w:tblBorders>"
            "<w:tblCellMar>"
            '<w:top w:w="70" w:type="dxa"/><w:bottom w:w="70" w:type="dxa"/>'
            '<w:left w:w="90" w:type="dxa"/><w:right w:w="90" w:type="dxa"/>'
            "</w:tblCellMar>"
            "</w:tblPr>"
        )

        def make_row(cells: Sequence[str], is_header: bool, is_alt: bool) -> str:
            tr_pr = "<w:trPr><w:cantSplit/>" + ("<w:tblHeader/>" if is_header else "") + "</w:trPr>"
            tc_xml: List[str] = []
            for idx, cell_text in enumerate(cells):
                w = col_widths_twips[idx]
                jc = alignments[idx]
                shd = f'<w:shd w:val="clear" w:color="auto" w:fill="{NAVY}"/>' if is_header else (
                    f'<w:shd w:val="clear" w:color="auto" w:fill="{ROW_ALT}"/>' if is_alt else ""
                )
                tc_pr = f'<w:tcPr><w:tcW w:w="{w}" w:type="dxa"/>{shd}<w:vAlign w:val="center"/></w:tcPr>'
                if is_header:
                    runs = self._run_xml(cell_text, bold=True, size_half_pt=font_half_pt, color="FFFFFF")
                else:
                    runs = self._rich_runs(cell_text, size_half_pt=font_half_pt, color=DARK_TEXT)
                p = (
                    f'<w:p><w:pPr><w:jc w:val="{jc}"/>'
                    '<w:spacing w:before="0" w:after="0" w:line="240" w:lineRule="auto"/></w:pPr>'
                    f"{runs}</w:p>"
                )
                tc_xml.append(f"<w:tc>{tc_pr}{p}</w:tc>")
            return f"<w:tr>{tr_pr}{''.join(tc_xml)}</w:tr>"

        row_xmls = [make_row(headers, is_header=True, is_alt=False)]
        for r_idx, row in enumerate(rows):
            row_xmls.append(make_row(row, is_header=False, is_alt=(r_idx % 2 == 1)))

        self.body_parts.append(f"<w:tbl>{tbl_pr}<w:tblGrid>{grid_cols}</w:tblGrid>{''.join(row_xmls)}</w:tbl>")
        # Small breathing space after table
        self.body_parts.append('<w:p><w:pPr><w:spacing w:before="0" w:after="80" w:line="240" w:lineRule="auto"/></w:pPr></w:p>')

    def add_figure(self, img_path: Path, caption: str, max_width_cm: float = 14.5, max_height_cm: float = 9.2) -> None:
        if not img_path.exists():
            raise FileNotFoundError(f"Figure not found: {img_path}")
        self._img_counter += 1
        r_id = f"rIdImg{self._img_counter}"
        media_name = f"image{self._img_counter}{img_path.suffix.lower()}"
        self.images.append((r_id, img_path, media_name))

        with Image.open(img_path) as im:
            px_w, px_h = im.size
        aspect = px_h / px_w
        width_cm = max_width_cm
        height_cm = width_cm * aspect
        if height_cm > max_height_cm:
            height_cm = max_height_cm
            width_cm = height_cm / aspect

        cx = int(round(width_cm * EMU_PER_CM))
        cy = int(round(height_cm * EMU_PER_CM))
        doc_pr_id = 100 + self._img_counter

        drawing = (
            '<w:p><w:pPr><w:jc w:val="center"/><w:keepNext/>'
            '<w:spacing w:before="120" w:after="60" w:line="240" w:lineRule="auto"/></w:pPr>'
            "<w:r><w:drawing>"
            '<wp:inline distT="0" distB="0" distL="0" distR="0">'
            f'<wp:extent cx="{cx}" cy="{cy}"/>'
            '<wp:effectExtent l="0" t="0" r="0" b="0"/>'
            f'<wp:docPr id="{doc_pr_id}" name="Figure {self._img_counter}"/>'
            "<wp:cNvGraphicFramePr>"
            '<a:graphicFrameLocks xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" noChangeAspect="1"/>'
            "</wp:cNvGraphicFramePr>"
            '<a:graphic xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">'
            '<a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/picture">'
            '<pic:pic xmlns:pic="http://schemas.openxmlformats.org/drawingml/2006/picture">'
            "<pic:nvPicPr>"
            f'<pic:cNvPr id="{doc_pr_id}" name="{escape(media_name)}"/>'
            "<pic:cNvPicPr/>"
            "</pic:nvPicPr>"
            "<pic:blipFill>"
            f'<a:blip r:embed="{r_id}"/>'
            "<a:stretch><a:fillRect/></a:stretch>"
            "</pic:blipFill>"
            "<pic:spPr>"
            f'<a:xfrm><a:off x="0" y="0"/><a:ext cx="{cx}" cy="{cy}"/></a:xfrm>'
            '<a:prstGeom prst="rect"><a:avLst/></a:prstGeom>'
            "</pic:spPr>"
            "</pic:pic>"
            "</a:graphicData>"
            "</a:graphic>"
            "</wp:inline>"
            "</w:drawing></w:r></w:p>"
        )
        self.body_parts.append(drawing)
        self.add_paragraph(
            caption,
            align="center",
            space_before=0,
            space_after=140,
            line_spacing=276,
            italic_all=True,
            size_half_pt=20,
            color=MUTED,
        )

    def add_code_block(self, title: str, code_text: str) -> None:
        self.add_paragraph(
            title,
            align="left",
            space_before=120,
            space_after=40,
            line_spacing=276,
            size_half_pt=22,
            color=NAVY,
            keep_next=True,
        )
        lines = code_text.splitlines()
        for idx, line in enumerate(lines):
            is_first = idx == 0
            is_last = idx == len(lines) - 1
            bdr_top = f'<w:top w:val="single" w:sz="4" w:space="4" w:color="{CODE_BORDER}"/>' if is_first else ""
            bdr_bot = f'<w:bottom w:val="single" w:sz="4" w:space="4" w:color="{CODE_BORDER}"/>' if is_last else ""
            ppr = (
                '<w:jc w:val="left"/>'
                '<w:ind w:left="100" w:right="100"/>'
                f'<w:spacing w:before="{40 if is_first else 0}" w:after="{100 if is_last else 0}" w:line="220" w:lineRule="auto"/>'
                f'<w:shd w:val="clear" w:color="auto" w:fill="{CODE_BG}"/>'
                f'<w:pBdr>{bdr_top}{bdr_bot}'
                f'<w:left w:val="single" w:sz="12" w:space="6" w:color="{SLATE}"/>'
                f'<w:right w:val="single" w:sz="4" w:space="6" w:color="{CODE_BORDER}"/></w:pBdr>'
            )
            run = self._run_xml(line if line else " ", size_half_pt=17, color="1E293B", font="DejaVu Sans Mono")
            self.body_parts.append(f"<w:p><w:pPr>{ppr}</w:pPr>{run}</w:p>")

    def build_toc_block(self, page_map: Optional[Dict[str, int]] = None) -> str:
        """Build an auto-updatable Word TOC field with pre-populated, verified page numbers."""
        parts: List[str] = []
        parts.append(
            f'<w:p><w:pPr><w:jc w:val="left"/><w:spacing w:before="0" w:after="160" w:line="276" w:lineRule="auto"/>'
            f'<w:pBdr><w:bottom w:val="single" w:sz="12" w:space="4" w:color="{NAVY}"/></w:pBdr></w:pPr>'
            + self._run_xml("İÇİNDEKİLER", bold=True, size_half_pt=28, color=NAVY)
            + "</w:p>"
        )
        # Begin TOC field
        parts.append(
            '<w:p><w:pPr><w:spacing w:before="0" w:after="40" w:line="240" w:lineRule="auto"/></w:pPr>'
            '<w:r><w:fldChar w:fldCharType="begin" w:dirty="true"/></w:r>'
            '<w:r><w:instrText xml:space="preserve"> TOC \\o "1-3" \\h \\z \\u </w:instrText></w:r>'
            '<w:r><w:fldChar w:fldCharType="separate"/></w:r></w:p>'
        )
        for level, title, bm in self.toc_entries:
            indent = (level - 1) * 320
            pg_str = str(page_map[bm]) if (page_map and bm in page_map) else "..."
            ppr = (
                f'<w:ind w:left="{indent}"/>'
                f'<w:tabs><w:tab w:val="right" w:leader="dot" w:pos="{CONTENT_W_TWIPS}"/></w:tabs>'
                f'<w:spacing w:before="{40 if level == 1 else 10}" w:after="30" w:line="276" w:lineRule="auto"/>'
            )
            title_run = self._run_xml(
                title,
                bold=(level == 1),
                size_half_pt=22 if level == 1 else 21,
                color=NAVY if level == 1 else DARK_TEXT,
            )
            tab_run = '<w:r><w:tab/></w:r>'
            pg_run = self._run_xml(pg_str, bold=(level == 1), size_half_pt=21, color=DARK_TEXT)
            parts.append(
                f'<w:p><w:pPr>{ppr}</w:pPr>'
                f'<w:hyperlink w:anchor="{bm}" w:history="1">{title_run}{tab_run}{pg_run}</w:hyperlink></w:p>'
            )
        # End TOC field
        parts.append(
            '<w:p><w:pPr><w:spacing w:before="0" w:after="0" w:line="240" w:lineRule="auto"/></w:pPr>'
            '<w:r><w:fldChar w:fldCharType="end"/></w:r></w:p>'
        )
        parts.append('<w:p><w:r><w:br w:type="page"/></w:r></w:p>')
        return "".join(parts)

    def save(self, out_path: Path, cover_xml: str, page_map: Optional[Dict[str, int]] = None) -> None:
        out_path.parent.mkdir(parents=True, exist_ok=True)
        toc_xml = self.build_toc_block(page_map=page_map)

        sect_pr = (
            "<w:sectPr>"
            '<w:headerReference w:type="default" r:id="rIdHdr1"/>'
            '<w:footerReference w:type="default" r:id="rIdFtr1"/>'
            "<w:titlePg/>"
            f'<w:pgSz w:w="{PAGE_W_TWIPS}" w:h="{PAGE_H_TWIPS}"/>'
            f'<w:pgMar w:top="{MARGIN_TWIPS}" w:right="{MARGIN_TWIPS}" w:bottom="{MARGIN_TWIPS}" '
            f'w:left="{MARGIN_TWIPS}" w:header="708" w:footer="708" w:gutter="0"/>'
            "</w:sectPr>"
        )

        document_xml = (
            '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
            '<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main" '
            'xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" '
            'xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing">'
            f"<w:body>{cover_xml}{toc_xml}{''.join(self.body_parts)}{sect_pr}</w:body>"
            "</w:document>"
        )

        styles_xml = f"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
  <w:docDefaults>
    <w:rPrDefault>
      <w:rPr>
        <w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/>
        <w:sz w:val="24"/><w:szCs w:val="24"/>
        <w:lang w:val="tr-TR"/>
      </w:rPr>
    </w:rPrDefault>
  </w:docDefaults>
  <w:style w:type="paragraph" w:default="1" w:styleId="Normal">
    <w:name w:val="Normal"/>
    <w:pPr><w:jc w:val="both"/><w:spacing w:line="360" w:lineRule="auto"/></w:pPr>
  </w:style>
  <w:style w:type="paragraph" w:styleId="Heading1">
    <w:name w:val="heading 1"/><w:basedOn w:val="Normal"/><w:qFormat/>
    <w:pPr><w:keepNext/><w:keepLines/><w:spacing w:before="240" w:after="100" w:line="276" w:lineRule="auto"/><w:outlineLvl w:val="0"/></w:pPr>
    <w:rPr><w:b/><w:color w:val="{NAVY}"/><w:sz w:val="28"/><w:szCs w:val="28"/></w:rPr>
  </w:style>
  <w:style w:type="paragraph" w:styleId="Heading2">
    <w:name w:val="heading 2"/><w:basedOn w:val="Normal"/><w:qFormat/>
    <w:pPr><w:keepNext/><w:keepLines/><w:spacing w:before="180" w:after="80" w:line="276" w:lineRule="auto"/><w:outlineLvl w:val="1"/></w:pPr>
    <w:rPr><w:b/><w:color w:val="{SLATE}"/><w:sz w:val="26"/><w:szCs w:val="26"/></w:rPr>
  </w:style>
  <w:style w:type="paragraph" w:styleId="Heading3">
    <w:name w:val="heading 3"/><w:basedOn w:val="Normal"/><w:qFormat/>
    <w:pPr><w:keepNext/><w:keepLines/><w:spacing w:before="140" w:after="60" w:line="276" w:lineRule="auto"/><w:outlineLvl w:val="2"/></w:pPr>
    <w:rPr><w:b/><w:color w:val="{DARK_TEXT}"/><w:sz w:val="24"/><w:szCs w:val="24"/></w:rPr>
  </w:style>
</w:styles>"""

        header_xml = f"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<w:hdr xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
  <w:p>
    <w:pPr><w:jc w:val="right"/><w:pBdr><w:bottom w:val="single" w:sz="4" w:space="4" w:color="{BORDER_HEX}"/></w:pBdr></w:pPr>
    <w:r><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/><w:i/><w:sz w:val="18"/><w:color w:val="{MUTED}"/></w:rPr>
    <w:t>B2B Müşteri Terk Analitiği — Churn Intelligence SaaS (Final Raporu)</w:t></w:r>
  </w:p>
</w:hdr>"""

        footer_xml = f"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<w:ftr xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
  <w:p>
    <w:pPr><w:jc w:val="center"/><w:pBdr><w:top w:val="single" w:sz="4" w:space="4" w:color="{BORDER_HEX}"/></w:pBdr></w:pPr>
    <w:r><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/><w:sz w:val="20"/><w:color w:val="{MUTED}"/></w:rPr><w:t xml:space="preserve">Sayfa </w:t></w:r>
    <w:r><w:fldChar w:fldCharType="begin"/></w:r>
    <w:r><w:instrText xml:space="preserve"> PAGE </w:instrText></w:r>
    <w:r><w:fldChar w:fldCharType="separate"/></w:r>
    <w:r><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/><w:sz w:val="20"/><w:color w:val="{MUTED}"/></w:rPr><w:t>1</w:t></w:r>
    <w:r><w:fldChar w:fldCharType="end"/></w:r>
    <w:r><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/><w:sz w:val="20"/><w:color w:val="{MUTED}"/></w:rPr><w:t xml:space="preserve"> / </w:t></w:r>
    <w:r><w:fldChar w:fldCharType="begin"/></w:r>
    <w:r><w:instrText xml:space="preserve"> NUMPAGES </w:instrText></w:r>
    <w:r><w:fldChar w:fldCharType="separate"/></w:r>
    <w:r><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman" w:cs="Times New Roman"/><w:sz w:val="20"/><w:color w:val="{MUTED}"/></w:rPr><w:t>1</w:t></w:r>
    <w:r><w:fldChar w:fldCharType="end"/></w:r>
  </w:p>
</w:ftr>"""

        settings_xml = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<w:settings xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
  <w:updateFields w:val="true"/>
</w:settings>"""

        img_rels = "".join(
            f'<Relationship Id="{r_id}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/{media_name}"/>'
            for r_id, _, media_name in self.images
        )
        doc_rels_xml = (
            '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
            '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
            '<Relationship Id="rIdStyles" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>'
            '<Relationship Id="rIdSettings" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/settings" Target="settings.xml"/>'
            '<Relationship Id="rIdHdr1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/header" Target="header1.xml"/>'
            '<Relationship Id="rIdFtr1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/footer" Target="footer1.xml"/>'
            f"{img_rels}"
            "</Relationships>"
        )

        root_rels_xml = (
            '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
            '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
            '<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>'
            "</Relationships>"
        )

        content_types_xml = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
  <Default Extension="xml" ContentType="application/xml"/>
  <Default Extension="png" ContentType="image/png"/>
  <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
  <Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/>
  <Override PartName="/word/settings.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml"/>
  <Override PartName="/word/header1.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.header+xml"/>
  <Override PartName="/word/footer1.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml"/>
</Types>"""

        with zipfile.ZipFile(out_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
            zf.writestr("[Content_Types].xml", content_types_xml)
            zf.writestr("_rels/.rels", root_rels_xml)
            zf.writestr("word/_rels/document.xml.rels", doc_rels_xml)
            zf.writestr("word/document.xml", document_xml)
            zf.writestr("word/styles.xml", styles_xml)
            zf.writestr("word/settings.xml", settings_xml)
            zf.writestr("word/header1.xml", header_xml)
            zf.writestr("word/footer1.xml", footer_xml)
            for _, img_path, media_name in self.images:
                zf.write(img_path, f"word/media/{media_name}")


def build_cover_xml(doc: OOXMLDocBuilder) -> str:
    """Build professional academic cover page using verified metadata and explicit blanks for unknown fields."""
    parts: List[str] = []

    def p_center(text: str, size: int, bold: bool = False, color: str = DARK_TEXT, before: int = 0, after: int = 120) -> str:
        return (
            f'<w:p><w:pPr><w:jc w:val="center"/>'
            f'<w:spacing w:before="{before}" w:after="{after}" w:line="320" w:lineRule="auto"/></w:pPr>'
            + doc._run_xml(text, bold=bold, size_half_pt=size, color=color)
            + "</w:p>"
        )

    parts.append(p_center("MANİSA CELAL BAYAR ÜNİVERSİTESİ", size=32, bold=True, color=NAVY, before=600, after=100))
    parts.append(p_center("BÜYÜK VERİ ANALİSTLİĞİ PROGRAMI", size=26, bold=True, color=SLATE, before=0, after=600))

    # Horizontal divider
    parts.append(
        f'<w:p><w:pPr><w:pBdr><w:bottom w:val="single" w:sz="18" w:space="6" w:color="{NAVY}"/></w:pBdr>'
        '<w:spacing w:before="200" w:after="600"/></w:pPr></w:p>'
    )

    parts.append(
        p_center(
            "B2B MÜŞTERİ TERK ANALİTİĞİ:\nCHURN TAHMİNİ VE KARAR DESTEK SİSTEMİNİN GELİŞTİRİLMESİ",
            size=34,
            bold=True,
            color=NAVY,
            before=200,
            after=220,
        )
    )
    parts.append(
        p_center(
            "Final Proje Raporu (B2B Churn Intelligence SaaS — MVP)",
            size=24,
            bold=False,
            color=MUTED,
            before=0,
            after=700,
        )
    )

    # Metadata box (centered table)
    meta_rows = [
        ("Öğrenci Adı Soyadı", "Ahmetcan Bağlı"),
        ("Öğrenci Numarası", "[Öğrenci Numarası Giriniz]"),
        ("Program", "Büyük Veri Analistliği"),
        ("Ders Kodu", "[Ders Kodu Giriniz]"),
        ("Ders Adı", "Uygulamalı Veri Analizi"),
        ("Öğretim Elemanı", "[Öğretim Elemanı Unvanı ve Adı Giriniz]"),
        ("Proje Deposu", "Fylgja0/b2b-churn-intelligence"),
        ("Tarih", "Aralık 2026"),
    ]
    w1, w2 = 3000, 5000
    tbl_pr = (
        "<w:tblPr>"
        f'<w:tblW w:w="{w1 + w2}" w:type="dxa"/>'
        '<w:tblLayout w:type="fixed"/><w:jc w:val="center"/>'
        "<w:tblBorders>"
        f'<w:top w:val="single" w:sz="8" w:space="0" w:color="{NAVY}"/>'
        f'<w:bottom w:val="single" w:sz="8" w:space="0" w:color="{NAVY}"/>'
        f'<w:insideH w:val="single" w:sz="4" w:space="0" w:color="{BORDER_HEX}"/>'
        '<w:left w:val="none"/><w:right w:val="none"/><w:insideV w:val="none"/>'
        "</w:tblBorders>"
        '<w:tblCellMar><w:top w:w="90" w:type="dxa"/><w:bottom w:w="90" w:type="dxa"/>'
        '<w:left w:w="120" w:type="dxa"/><w:right w:w="120" w:type="dxa"/></w:tblCellMar>'
        "</w:tblPr>"
    )
    row_xmls: List[str] = []
    for k, v in meta_rows:
        is_placeholder = v.startswith("[")
        r1 = doc._run_xml(k, bold=True, size_half_pt=24, color=NAVY)
        r2 = doc._run_xml(v, bold=False, italic=is_placeholder, size_half_pt=24, color=MUTED if is_placeholder else DARK_TEXT)
        row_xmls.append(
            "<w:tr><w:trPr><w:cantSplit/></w:trPr>"
            f'<w:tc><w:tcPr><w:tcW w:w="{w1}" w:type="dxa"/><w:shd w:val="clear" w:color="auto" w:fill="{ROW_ALT}"/></w:tcPr>'
            f'<w:p><w:pPr><w:jc w:val="left"/><w:spacing w:before="0" w:after="0" w:line="276" w:lineRule="auto"/></w:pPr>{r1}</w:p></w:tc>'
            f'<w:tc><w:tcPr><w:tcW w:w="{w2}" w:type="dxa"/></w:tcPr>'
            f'<w:p><w:pPr><w:jc w:val="left"/><w:spacing w:before="0" w:after="0" w:line="276" w:lineRule="auto"/></w:pPr>{r2}</w:p></w:tc>'
            "</w:tr>"
        )
    parts.append(f'<w:tbl>{tbl_pr}<w:tblGrid><w:gridCol w:w="{w1}"/><w:gridCol w:w="{w2}"/></w:tblGrid>{"".join(row_xmls)}</w:tbl>')

    parts.append(p_center("MANİSA — ARALIK 2026", size=24, bold=True, color=NAVY, before=1100, after=0))
    parts.append('<w:p><w:r><w:br w:type="page"/></w:r></w:p>')
    return "".join(parts)


def populate_report(doc: OOXMLDocBuilder) -> None:
    """Populate all 7 sections faithfully from verified repository artifacts and final-raporu.md."""
    # Section 1
    doc.add_heading(1, "1. Giriş")
    doc.add_paragraph(
        "Abonelik tabanlı B2B (Business-to-Business) yazılım (SaaS) şirketlerinde gelir sürekliliğinin "
        "temel belirleyicisi mevcut müşterilerin elde tutulmasıdır. Yeni bir kurumsal müşteri kazanmanın "
        "satış, pazarlama ve devreye alma (onboarding) maliyeti, mevcut bir müşteriyi elde tutma maliyetinden "
        "belirgin biçimde yüksektir. Buna karşın müşteri başarı (Customer Success) ekipleri sınırlı operasyonel "
        "kapasiteye sahiptir ve tüm müşteri portföyüne eş zamanlı proaktif müdahale uygulayamaz."
    )
    doc.add_paragraph(
        "Bu çalışma, B2B SaaS müşteri kaybı (*customer churn*) problemini yalnızca bir sınıflandırma modeli "
        "olarak değil; veri hazırlama, keşifsel veri analizi (EDA), zaman noktasına duyarlı (*point-in-time*) "
        "özellik mühendisliği, metodolojik doğrulama, model yönetişimi (*model governance*) ve insan denetimli "
        "(*human-in-the-loop*) müdahale iş akışını bir araya getiren uçtan uca bir karar destek platformu olarak "
        "ele almaktadır."
    )
    doc.add_paragraph(
        "Bu çalışmada başarının ölçütü yalnızca tek bir model skoru değildir. Veri setinin yapısal sınırlarını "
        "doğru teşhis etmek, veri sızıntısını (*target leakage*) önlemek, çapraz doğrulama ile zamansal geri "
        "test sonuçlarını dürüst biçimde ayrıştırmak ve mevcut verinin üretim ortamı için neden yetersiz "
        "olduğunu kanıtlarıyla belgelemek projenin temel bilimsel katkıları arasındadır."
    )

    # Section 2
    doc.add_heading(1, "2. Problem Tanımı")
    doc.add_heading(2, "2.1. B2B Churn Kavramı ve İş Açısından Önemi")
    doc.add_paragraph(
        "B2B SaaS bağlamında müşteri terki (*churn*), aktif bir abonelik sözleşmesinin belirli bir ileri zaman "
        "ufku (örneğin 90, 180 veya 365 gün) içinde iptal edilmesi olarak tanımlanır. Özellikle orta ölçekli "
        "(*mid-market*) ve kurumsal (*Enterprise*) segmentlerde tek bir hesabın kaybı, yüksek Aylık Yinelenen "
        "Gelir (*Monthly Recurring Revenue — MRR*) kaybına yol açar."
    )
    doc.add_paragraph("Müşteri kaybının operasyonel yönetimi iki temel soruyu yanıtlamayı gerektirir:")
    doc.add_bullet(
        "Belirli bir gözlem tarihinde (T0) aktif olan müşteriler arasından hangileri önümüzdeki dönem içinde iptal riski taşımaktadır?"
    )
    doc.add_bullet(
        "Sınırlı ekip kapasitesi (örneğin portföyün en riskli ilk %5, %10, %15 veya %20'si — Top-K) hangi müşterilere önceliklendirilmeli ve alınan müdahale kararları denetlenebilir biçimde nasıl izlenmelidir?"
    )

    doc.add_heading(2, "2.2. Veri Seti Seçimi, Güçlü ve Zayıf Yönleri")
    doc.add_paragraph(
        "Projede kamuya açık, ilişkisel çok tablolu yapısı nedeniyle *Analytics Engineering — SaaS Subscriptions "
        "& Customer Churn Dataset v1.0.0* (Creative Commons Attribution 4.0 International — CC BY 4.0) veri seti "
        "seçilmiştir. Veri seti 2023-01-01 ile 2025-12-31 dönemini kapsayan 5 ilişkisel CSV tablosundan "
        "(`plans`, `accounts`, `subscriptions`, `invoices`, `payments`) oluşmaktadır."
    )
    doc.add_paragraph("**Güçlü Yönleri:**", space_after=40)
    doc.add_bullet("Çok tablolu gerçekçi SaaS ilişkisel şeması (planlar, hesaplar, abonelikler, faturalar, ödemeler) sunar.")
    doc.add_bullet("Abonelik başlangıç (`started_at`) ve bitiş (`ended_at`) tarihleri sayesinde zaman noktasına duyarlı (T0) kohort ve çoklu tahmin ufku (90/180/365 gün) tasarımına olanak tanır.")
    doc.add_bullet("Mükerrer kayıtlar, eksik `region` değerleri ve kısmi fatura kapsamı gibi gerçek dünya veri kalitesi problemlerini içerir.")

    doc.add_paragraph("**Zayıf Yönleri ve Sınırlılıkları:**", space_before=80, space_after=40)
    doc.add_bullet("Sentetik bir veri setidir; gerçek müşteri davranışını temsil etmez.")
    doc.add_bullet("Ürün kullanım telemetrisi (aktif kullanıcı sayısı, oturum sıklığı, özellik benimseme), destek talepleri (ticket) ve NPS/CSAT gibi güçlü davranışsal sinyaller veri setinde **bulunmamaktadır**.")
    doc.add_bullet("`invoices.csv` ve `payments.csv` kayıtları toplam 2.000 aboneliğin yalnızca ilk 120'sini (%6,00 fatura, %5,90 ödeme kapsamı) kapsamaktadır.")
    doc.add_bullet("`region`, `segment`, `plan_name`, `mrr` ve `seats` alanları için tarihsel değişiklik geçmişi (historical snapshot / SCD Type 2) bulunmamaktadır.")
    doc.add_bullet("Veri kapsamının `2025-12-31` tarihine kadar eksiksiz yakalandığı kaynak tarafından beyan edilmiş olup (`declared_by_source`) bağımsız bir dış sistemle doğrulanmamıştır (`independently_verified = false`).")

    # Section 3
    doc.add_heading(1, "3. Veri Ön İşleme ve Keşifsel Veri Analizi (EDA)", page_break_before=True)
    doc.add_heading(2, "3.1. Veri Temizleme, Mükerrer Kayıtlar ve Otomatik Doğrulama")
    doc.add_paragraph(
        "Ham tablolar `ml/src/data/preprocess.py` akışıyla deterministik olarak temizlenmiş ve "
        "`ml/src/data/validation.py` ile 39 otomatik doğrulama kontrolünden geçirilmiştir (39/39 başarılı, 0 başarısız)."
    )
    doc.add_table(
        caption="Tablo 3.1. Kaynak Tabloların Temizleme ve Mükerrer Kayıt Özeti",
        headers=["Tablo", "Ham Satır", "Temiz Satır", "Silinen Mükerrer", "Birincil Anahtar", "Düzeltmeler"],
        rows=[
            ["`plans`", "5", "4", "1", "`plan_id` (tekil)", "0 boşluk, 0 harf, 0 tarih"],
            ["`accounts`", "2.001", "2.000", "1", "`account_id` (tekil)", "1 boşluk, 0 harf, 1 ISO-dışı tarih"],
            ["`subscriptions`", "2.001", "2.000", "1", "`subscription_id` (tekil)", "1 boşluk, 1 harf, 1 ISO-dışı tarih"],
            ["`invoices`", "2.001", "2.000", "1", "`invoice_id` (tekil)", "1 boşluk, 1 harf, 1 ISO-dışı tarih"],
            ["`payments`", "2.001", "2.000", "1", "`payment_id` (tekil)", "1 boşluk, 1 harf, 1 ISO-dışı tarih"],
        ],
        col_widths_twips=[1600, 880, 880, 1100, 2000, 2612],
        alignments=["left", "right", "right", "right", "left", "left"],
        font_half_pt=19,
    )
    doc.add_bullet("**Birebir İlişki Doğrulaması:** Temizlenmiş `accounts` (2.000) ve `subscriptions` (2.000) tabloları arasında tam 1:1 ilişki vardır (0 yetim yabancı anahtar).")
    doc.add_bullet(
        "**Eksik Bölge (`region`) Politikası:** 479 kayıt (%23,95) eksiktir. Ki-kare bağımsızlık testlerinde eksik bölge durumu ile `churn` (p = 0,7158), `segment` (p = 0,9229), `acquisition_channel` (p = 0,7571) ve `plan_name` (p = 0,7111) arasında alfa = 0,05 düzeyinde anlamlı ilişki bulunmamıştır (minimum beklenen hücre frekansı 24,91 >= 5). Ancak bu bulgu MCAR kanıtı olmadığından eksik değerler yapay olarak doldurulmamış, `NULL` korunmuştur."
    )
    doc.add_bullet(
        "**Aktif Aboneliklerde Boş `ended_at`:** 1.590 kayıt boştur (`NULL`). Bu durum eksik veri değildir; aktif 1.590 aboneliğin veri kesim tarihi (`2025-12-31`) itibarıyla hâlâ devam ettiğini gösteren yapısal bir durumdur."
    )
    doc.add_figure(
        FIGURES_DIR / "08_missing_values_matrix.png",
        "Şekil 1. Temizlenmiş Kaynak Tablolarda Eksik Değer Oranları",
        max_width_cm=14.2,
        max_height_cm=7.2,
    )

    doc.add_heading(2, "3.2. Tanımlayıcı İstatistikler")
    doc.add_paragraph(
        "Birleştirilmiş 2.000 hesap/abonelik düzeyindeki EDA veri seti (`account_level_eda_dataset.csv`) üzerinde "
        "iş açısından anlamlı sayısal değişkenler için hesaplanan tanımlayıcı istatistikler (mod ve aralık / "
        "range = maks - min dahil) Tablo 3.2'de sunulmuştur."
    )
    doc.add_table(
        caption="Tablo 3.2. Sayısal Değişkenler İçin Tanımlayıcı İstatistikler (n = 2.000)",
        headers=["Değişken", "n", "Eks.", "Ort.", "Med.", "Mod", "Std.", "Min", "Q1", "Q3", "Maks", "Aralık"],
        rows=[
            ["`mrr` ($)", "2.000", "0", "337,38", "199,00", "49,00", "568,67", "49,00", "49,00", "223,00", "2.595,00", "2.546,00"],
            ["`seats`", "2.000", "0", "36,90", "8,00", "4,00", "81,61", "1,00", "4,00", "23,00", "524,00", "523,00"],
            ["`additional_seats`", "2.000", "0", "1,32", "0,00", "0,00", "4,50", "0,00", "0,00", "0,00", "33,00", "33,00"],
            ["`monthly_price` ($)", "2.000", "0", "328,57", "199,00", "49,00", "564,05", "49,00", "49,00", "199,00", "2.499,00", "2.450,00"],
            ["`included_seats`", "2.000", "0", "48,68", "20,00", "5,00", "110,19", "5,00", "5,00", "20,00", "500,00", "495,00"],
            ["`tenure_days`*", "1.999", "1", "500,03", "464,00", "132,00", "279,57", "67,00", "258,00", "718,00", "1.088,00", "1.021,00"],
        ],
        col_widths_twips=[1852, 560, 520, 650, 650, 630, 650, 600, 650, 660, 825, 825],
        alignments=["left", "right", "right", "right", "right", "right", "right", "right", "right", "right", "right", "right"],
        font_half_pt=16,
    )
    doc.add_paragraph(
        "*Not: `tenure_days` değişkenindeki 1 eksik gözlem, `started_at` alanı boş olan tek kayıttan kaynaklanır. "
        "`mrr`, `seats` ve `additional_seats` değişkenleri güçlü biçimde sağa çarpıktır; ortalamanın medyandan ve "
        "moddan belirgin biçimde büyük olması Scale ($799) ve Enterprise ($2.499) paketlerinin etkisini göstermektedir.",
        italic_all=True,
        size_half_pt=21,
        color=MUTED,
    )

    doc.add_heading(2, "3.3. IQR Yöntemiyle Aykırı Değer Analizi")
    doc.add_paragraph(
        "Sayısal değişkenlerde Çeyrekler Arası Açıklık (IQR = Q3 - Q1) yöntemiyle alt sınır (Q1 - 1,5 × IQR) ve "
        "üst sınır (Q3 + 1,5 × IQR) hesaplanmıştır (Tablo 3.3). Gözlemler kesinlikle yalnızca '< alt sınır' veya "
        "'> üst sınır' koşuluyla değerlendirilmiş, sınır üzerindeki değerler aykırı sayılmamıştır."
    )
    doc.add_table(
        caption="Tablo 3.3. IQR Yöntemiyle Aykırı Değer Analizi Sonuçları",
        headers=["Değişken", "Q1", "Q3", "IQR", "Alt Sınır", "Üst Sınır", "Aykırı (n)", "Aykırı Değer Oranı (%)"],
        rows=[
            ["`mrr`", "49,00", "223,00", "174,00", "-212,00", "484,00", "376", "%18,80"],
            ["`seats`", "4,00", "23,00", "19,00", "-24,50", "51,50", "338", "%16,90"],
            ["`additional_seats`", "0,00", "0,00", "0,00", "0,00", "0,00", "456", "%22,80"],
            ["`monthly_price`", "49,00", "199,00", "150,00", "-176,00", "424,00", "376", "%18,80"],
            ["`included_seats`", "5,00", "20,00", "15,00", "-17,50", "42,50", "376", "%18,80"],
            ["`tenure_days`", "258,00", "718,00", "460,00", "-432,00", "1.408,00", "0", "%0,00"],
        ],
        col_widths_twips=[1952, 840, 840, 840, 1000, 1050, 950, 1600],
        alignments=["left", "right", "right", "right", "right", "right", "right", "right"],
        font_half_pt=19,
    )
    doc.add_callout(
        "İş Bağlamı ve Veri Koruma Notu",
        "Aykırı olarak işaretlenen hiçbir gözlem otomatik olarak silinmemiş veya kırpılmamıştır. `mrr`, `monthly_price` ve `included_seats` üst sınırı üzerindeki 376 kayıt, tam olarak Scale (272) ve Enterprise (104) planlarındaki geçerli B2B müşterileridir. `additional_seats` değişkeninde Q1 = Q3 = 0 olduğundan ek koltuk alan 456 müşteri istatistiksel olarak üst sınır dışında görünmektedir; bu kayıtlar hatalı veri değil, büyüme davranışını temsil eden geçerli iş verisidir.",
    )
    doc.add_figure(
        FIGURES_DIR / "13_numeric_boxplots_iqr.png",
        "Şekil 2. Sayısal Değişkenlerde IQR Tabanlı Aykırı Değer Kutu Grafikleri",
        max_width_cm=15.0,
        max_height_cm=9.0,
    )

    doc.add_heading(2, "3.4. Pearson ve Spearman Korelasyon Analizi")
    doc.add_paragraph(
        "Korelasyon analizinde metodolojik hijyen gereği tanımlayıcı ID sütunları (`subscription_id`, `account_id`, "
        "`plan_id`), hedef değişken (`churn`), veri sızıntısı içeren `tenure_days` ve yalnızca %6,0 kapsama sahip "
        "fatura/ödeme sütunları özellik matrisinden **hariç tutulmuştur**. Analize giren 5 özellikte eksik değer "
        "bulunmadığından tüm çiftler n = 2.000 tam gözlem üzerinden hesaplanmıştır (Tablo 3.4 ve Tablo 3.5)."
    )
    doc.add_table(
        caption="Tablo 3.4. Sayısal Özellikler Pearson Doğrusal Korelasyon Matrisi (n = 2.000)",
        headers=["Değişken", "MRR", "Seats", "Add. Seats", "Monthly Price", "Included Seats"],
        rows=[
            ["`mrr`", "1,0000", "0,9456", "0,2218", "0,9989", "0,9825"],
            ["`seats`", "0,9456", "1,0000", "0,2515", "0,9429", "0,9457"],
            ["`additional_seats`", "0,2218", "0,2515", "1,0000", "0,1757", "0,1107"],
            ["`monthly_price`", "0,9989", "0,9429", "0,1757", "1,0000", "0,9867"],
            ["`included_seats`", "0,9825", "0,9457", "0,1107", "0,9867", "1,0000"],
        ],
        col_widths_twips=[2152, 1200, 1200, 1420, 1550, 1550],
        alignments=["left", "right", "right", "right", "right", "right"],
        font_half_pt=19,
    )
    doc.add_table(
        caption="Tablo 3.5. Sayısal Özellikler Spearman Monotonik Sıra Korelasyon Matrisi (n = 2.000)",
        headers=["Değişken", "MRR", "Seats", "Add. Seats", "Monthly Price", "Included Seats"],
        rows=[
            ["`mrr`", "1,0000", "0,9618", "0,4130", "0,9611", "0,9611"],
            ["`seats`", "0,9618", "1,0000", "0,3973", "0,9244", "0,9244"],
            ["`additional_seats`", "0,4130", "0,3973", "1,0000", "0,1809", "0,1809"],
            ["`monthly_price`", "0,9611", "0,9244", "0,1809", "1,0000", "1,0000"],
            ["`included_seats`", "0,9611", "0,9244", "0,1809", "1,0000", "1,0000"],
        ],
        col_widths_twips=[2152, 1200, 1200, 1420, 1550, 1550],
        alignments=["left", "right", "right", "right", "right", "right"],
        font_half_pt=19,
    )
    doc.add_bullet(
        "**Hedef (`churn`) İlişkisi (Ayrı Değerlendirme):** Sayısal sözleşme özellikleri ile `churn` arasındaki keşifsel korelasyonlar sıfıra yakındır (`mrr`: Pearson 0,0183 / Spearman 0,0132; `seats`: 0,0139 / 0,0091; `additional_seats`: -0,0186 / 0,0100; `monthly_price`: 0,0193 / 0,0064; `included_seats`: 0,0222 / 0,0064)."
    )
    doc.add_bullet(
        "**Veri Sızıntısı Uyarısı (`tenure_days`):** `tenure_days` ile `churn` arasında Pearson -0,2632, Spearman -0,2492 (n = 1.999) negatif korelasyon görünmektedir; ancak bu ilişki iptal edilenlerde `ended_at - started_at`, aktiflerde `2025-12-31 - started_at` kullanılmasından kaynaklanan **hedef sızıntısıdır**."
    )
    doc.add_callout(
        "Nedensellik Uyarısı",
        "Pearson doğrusal, Spearman ise monotonik sıra ilişkisini ölçer. Korelasyon katsayıları yalnızca istatistiksel birlikteliği gösterir; hiçbir koşulda nedensellik (causation) anlamına gelmez.",
    )
    doc.add_figure(
        FIGURES_DIR / "14_pearson_correlation_heatmap.png",
        "Şekil 3. Sayısal Özellikler Pearson Doğrusal Korelasyon Isı Haritası",
        max_width_cm=12.2,
        max_height_cm=8.8,
    )
    doc.add_figure(
        FIGURES_DIR / "15_spearman_correlation_heatmap.png",
        "Şekil 4. Sayısal Özellikler Spearman Sıra Korelasyon Isı Haritası",
        max_width_cm=12.2,
        max_height_cm=8.8,
    )

    doc.add_heading(2, "3.5. Churn Dağılımı, Plan Analizi ve Fatura Kapsam Sınırlılığı")
    doc.add_paragraph(
        "Genel veri setinde 2.000 aboneliğin **1.590'ı aktif (%79,50)**, **410'u iptal edilmiştir (%20,50)**. "
        "Plan bazında en yüksek churn oranı `Enterprise` (%25,00, 26/104), segment bazında en düşük churn "
        "`mid_market` (%17,16, 81/472), edinme kanalında ise en düşük churn `partner` (%18,00) ve `referral` "
        "(%18,48) kanallarında gözlenmiştir. En kritik veri kalitesi bulgusu ise **%6,0 fatura kapsamıdır**: "
        "2.000 fatura kaydı yalnızca ilk 120 aboneliğe (`S000001`–`S000120`) aittir; kalan 1.880 abonelikte "
        "(%94,00) fatura ve ödeme geçmişi yoktur."
    )
    doc.add_figure(
        FIGURES_DIR / "01_churn_distribution.png",
        "Şekil 5. Genel Müşteri Terk (Churn) ve Aktif Abonelik Dağılımı",
        max_width_cm=14.0,
        max_height_cm=6.8,
    )
    doc.add_figure(
        FIGURES_DIR / "02_churn_by_plan.png",
        "Şekil 6. Abonelik Planı Bazında Müşteri Hacmi ve Churn Oranı",
        max_width_cm=13.5,
        max_height_cm=7.2,
    )
    doc.add_figure(
        FIGURES_DIR / "12_invoice_coverage_breakdown.png",
        "Şekil 7. Fatura Kapsam Dengesizliği (%6,0 Kapsam — İlk 120 Abonelik)",
        max_width_cm=14.0,
        max_height_cm=6.8,
    )

    # Section 4
    doc.add_heading(1, "4. Modelleme", page_break_before=True)
    doc.add_heading(2, "4.1. Zaman Noktasına Duyarlı (T0) Modelleme Veri Seti ve Özellik Seti (v1.1.0)")
    doc.add_paragraph(
        "Hedef sızıntısını önlemek için `ml/src/features/build_features.py` ile gözlem tarihi `T0 = 2024-12-31` "
        "ve veri kesim tarihi `2025-12-31` olarak sabitlenmiştir. Bu tarihte aktif olan **1.242 abonelik** "
        "kohorta alınmıştır (`target_churn_90d`: 56 pozitif [%4,51]; `target_churn_180d`: 108 pozitif [%8,70]; "
        "birincil hedef `target_churn_365d`: 182 pozitif [%14,65])."
    )
    doc.add_bullet("**Kullanılan 6 Özellik (`region_excluded`):** `segment`, `acquisition_channel`, `plan_name` (kategorik); `account_age_days_at_t0`, `subscription_tenure_days_at_t0`, `subscription_start_month` (sayısal).")
    doc.add_bullet("**`region_included` Senaryosu (7 Özellik):** Yukarıdaki 6 özelliğe ek olarak `region`.")
    doc.add_bullet("**Hariç Tutulanlar:** `ended_at`, `status`, `churn`, `tenure_days` (hedef sızıntısı); `mrr`, `seats`, `additional_seats` (T0 tarihsel anlık görüntüsü doğrulanamadı); fatura/ödeme sütunları (%6 kapsam); ID sütunları.")

    doc.add_heading(2, "4.2. Kullanılan Algoritmalar ve Değerlendirme Metrikleri")
    doc.add_paragraph(
        "Dört model ailesi aynı `StratifiedKFold(n_splits=5, shuffle=True, random_state=42)` bölünmeleri üzerinde "
        "karşılaştırılmıştır: **Dummy Classifier** (eğitim pozitif oranı referansı), **Logistic Regression** "
        "(L2 doğrusal taban model), **Random Forest** ve **Gradient Boosting** (`n_estimators=100`, `learning_rate=0.1`, "
        "`max_depth=3`, `min_samples_leaf=1`, `random_state=42`). Sınıf dengesizliği için `BalancedSampleWeightClassifier` "
        "ve olasılık kalibrasyonu için 5-fold OOF Sigmoid (Platt Scaling, `CalibratedClassifierCV(..., ensemble=False)`) "
        "uygulanmıştır."
    )
    doc.add_bullet("**Average Precision (AP / PR-AUC):** Dengesiz sınıflarda pozitif sınıfı üst sıralara taşıma başarısını ölçen birincil sıralama metriğidir.")
    doc.add_bullet("**ROC-AUC:** Rastgele bir pozitif örneğin negatif örnekten yüksek skor alma olasılığını ölçer (0,50 = rastgele tahmin).")
    doc.add_bullet("**Brier Score ve Log Loss:** Olasılık tahmin hatasını ölçer (düşük değer daha iyidir).")
    doc.add_bullet("**Top-K Precision / Lift:** En yüksek riskli ilk %K müşterideki isabet oranı ve baz orana göre kaldıraç katsayısıdır.")

    doc.add_heading(2, "4.3. Model Karşılaştırması (Tablo 1 — 2024 Kohortu 5-Fold Stratified CV, n = 1.242)")
    doc.add_paragraph(
        "Tablo 1'deki `Mean ± Std` değerleri 5 fold üzerindeki deneysel dağılımı özetler; güven aralığı veya "
        "istatistiksel anlamlılık testi değildir. Nested hiperparametre optimizasyonunda 17 adaylı ızgara araması, "
        "4 Gradient Boosting konfigürasyonunun hiçbirinde dış CV AP skorunu sabit baseline parametrelere kıyasla "
        "iyileştirememiştir (`balanced_gb_region_excluded`: baseline 0,1907 vs tuned 0,1771)."
    )
    doc.add_table(
        caption="Tablo 1. Farklı Modellerin Performans Karşılaştırması (2024 Kohortu 5-Fold Stratified CV, target_churn_365d)",
        headers=["Senaryo", "Model / Konfigürasyon", "Kalib.", "AP (Mean ± Std)", "ROC-AUC", "Brier", "Log Loss"],
        rows=[
            ["`region_included`", "`dummy` (Referans)", "Yok", "0,1465 ± 0,0019", "0,5000 ± 0,0000", "0,1251", "—"],
            ["`region_included`", "`logistic_regression`", "Yok", "0,1768 ± 0,0224", "0,5498 ± 0,0207", "0,1258", "—"],
            ["`region_included`", "`random_forest`", "Yok", "0,1684 ± 0,0154", "0,5483 ± 0,0329", "0,1443", "—"],
            ["`region_included`", "`gradient_boosting`", "Yok", "0,1875 ± 0,0246", "0,5844 ± 0,0522", "0,1339", "0,4400"],
            ["`region_excluded`", "`logistic_regression`", "Yok", "0,1805 ± 0,0175", "0,5614 ± 0,0211", "0,1251", "0,4159"],
            ["`region_excluded`", "`random_forest`", "Yok", "0,1785 ± 0,0201", "0,5596 ± 0,0228", "0,1496", "—"],
            ["`region_excluded`", "`gradient_boosting`", "Yok", "0,1774 ± 0,0268", "0,5816 ± 0,0563", "0,1343", "0,4380"],
            ["`region_excluded`", "`balanced_gb_region_excluded`", "Yok", "0,1907 ± 0,0154", "0,5927 ± 0,0454", "0,2093", "0,5942"],
            ["`region_excluded`", "**`balanced_gb_region_excluded` (Final)**", "**Sigmoid**", "**0,1907 ± 0,0154**", "**0,5927 ± 0,0454**", "**0,1234**", "**0,4081**"],
        ],
        col_widths_twips=[1680, 2242, 900, 1380, 1380, 745, 745],
        alignments=["left", "left", "center", "right", "right", "right", "right"],
        font_half_pt=17,
    )
    if CALIBRATION_FIG.exists():
        doc.add_figure(
            CALIBRATION_FIG,
            "Şekil 8. 5-Fold OOF Olasılık Kalibrasyonu Güvenilirlik Diyagramı (Sigmoid vs. Isotonic)",
            max_width_cm=13.2,
            max_height_cm=8.5,
        )

    doc.add_heading(2, "4.4. Hesap-Ayrık Zamansal Geri Test ve Final Prototip Ayrımı")
    doc.add_callout(
        "Kritik Metodolojik Ayrım",
        "Final prototip artifact (`1.0.0-prototype`, `balanced_gb_region_excluded`, Sigmoid kalibrasyonlu, 2024 kohortu ile eğitilmiş) ile zamansal geri testte seçilen model (`baseline_gb_region_included__baseline`, kalibrasyonsuz, 2023 kohortu ile eğitilmiş) FARKLI model konfigürasyonlarıdır ve raporlamada kesinlikle birbirinden ayrılmıştır.",
    )
    doc.add_paragraph(
        "Zamansal geri testte eğitim kohortu `T0 = 2023-12-31` (660 satır, 128 pozitif / %19,39; etiket penceresi "
        "bitişi `2024-12-30 < 2024-12-31`), hesap-ayrık test kohortu ise `T0 = 2024-12-31` (532 ortak hesap "
        "çıkarıldıktan sonra **710 satır**, 129 pozitif / %18,17; 0 ortak hesap) olarak kurulmuştur. 2024 kohortu "
        "önceki CV deneylerinde zaten kullanıldığından bu test **dokunulmamış bağımsız dış holdout değildir** (Tablo 2)."
    )
    doc.add_table(
        caption="Tablo 2. Hesap-Ayrık Zamansal Geri Test Sonuçları (n = 710, 129 Pozitif / %18,17)",
        headers=["Metrik", "Seçilen Model (baseline_gb)", "Dummy Prior Referansı (0,1939)", "Fark (Model - Ref.)"],
        rows=[
            ["**Average Precision (AP)**", "**0,1952**", "0,1817", "+0,0135"],
            ["**ROC-AUC**", "**0,4927**", "0,5000", "-0,0073"],
            ["Brier Score *(kalibrasyonsuz, düşük iyi)*", "0,1630", "0,1488", "+0,0142"],
            ["Log Loss *(kalibrasyonsuz, düşük iyi)*", "0,5266", "0,4744", "+0,0522"],
        ],
        col_widths_twips=[2872, 2400, 2100, 1700],
        alignments=["left", "right", "right", "right"],
        font_half_pt=19,
    )
    doc.add_paragraph(
        "Top-K kapasite değerlendirmesinde Top-5% (35 hesap) Precision 0,2000 (1,10x lift), Top-10% (71 hesap) "
        "0,1831 (1,01x lift), Top-15% (106 hesap) 0,1981 (1,09x lift) ve Top-20% (142 hesap) 0,1761 (0,97x lift) "
        "elde edilmiştir. Bu sonuçlar güçlü bir üretim ayırt ediciliğini desteklememektedir."
    )

    doc.add_heading(2, "4.5. Uygulamada Tarihsel Prototip Tahmin Çalıştırması")
    doc.add_paragraph(
        "Geliştirilen **Churn Intelligence SaaS** yerel demo ortamında (`compose.demo.yaml`), `1.0.0-prototype` "
        "modeliyle `T0 = 2024-12-31` gözlem tarihi ve `2025-12-31` veri kesim tarihi için çalıştırılan başarılı "
        "tarihsel tahmin simülasyonu (**1.242** skorlanan abonelik) Şekil 9'da gösterilmiştir. Bu ekran görüntüsü "
        "uçtan uca platform entegrasyonunu kanıtlar; arayüzdeki prototip uyarılarında da açıkça belirtildiği gibi "
        "**canlı üretim tahmini veya doğrulanmış üretim başarısı değildir**."
    )
    if HISTORICAL_DEMO_FIG.exists():
        doc.add_figure(
            HISTORICAL_DEMO_FIG,
            "Şekil 9. Uygulamada Başarılı Tarihsel Prototip Tahmin Çalıştırması (T0 = 2024-12-31, Kesim: 2025-12-31, 1.242 Kayıt — Prototip Demo)",
            max_width_cm=15.8,
            max_height_cm=12.0,
        )

    # Section 5
    doc.add_heading(1, "5. Sonuçlar ve Yorumlar")
    doc.add_heading(2, "5.1. Veri Setinin Üretim Kullanımı İçin Neden Yeterli Olmadığı")
    doc.add_paragraph(
        "Veri hazırlık denetimi (`data_readiness_audit.md`) sonucunda genel üretim modeli adaylığı **`blocked`** "
        "olarak sınıflandırılmıştır:"
    )
    doc.add_bullet("Zamansal geri testte ROC-AUC (0,4927), Brier (0,1630) ve Log Loss (0,5266) sabit baz oran referansını geçememektedir; AP artışı (+0,0135) sınırlıdır.")
    doc.add_bullet("Davranışsal ürün kullanım verileri, destek talepleri ve tam kapsamlı fatura/ödeme geçmişi (%6,0 kapsam) kaynak veride yoktur.")
    doc.add_bullet("Statik alanlar (`region`, `segment`, `plan_name`) için tarihsel anlık görüntü doğrulaması yoktur ve kaynak kapsamı bağımsız olarak doğrulanmamıştır.")
    doc.add_bullet("Dokunulmamış bağımsız dış test seti bulunmamaktadır. Bu nedenle `1.0.0-prototype` modeli yalnızca tarihsel simülasyon/demo adayı (`prototype_historical_demo_candidate`) olarak dondurulmuştur.")

    doc.add_heading(2, "5.2. Karar Destek Platformu Mimarisi ve Kullanıcı Akışı")
    doc.add_paragraph(
        "Geliştirilen **Churn Intelligence SaaS** MVP platformu dört katmanlı güvenli mimari üzerine kuruludur:"
    )
    doc.add_bullet("**Next.js Frontend + BFF Katmanı:** HttpOnly cookie tabanlı oturum yönetimi, Origin/CSRF koruması ve rol duyarlı Türkçe arayüz. Tarihsel demo çalıştırmalarında `T0 = 2024-12-31`, kesim tarihi `2025-12-31` ve üretim doğrulaması bulunmadığı açıkça etiketlenir.")
    doc.add_bullet("**ASP.NET Core (.NET 10) Backend API:** Çok kiracılı (multi-tenant) izolasyon (`TenantResolutionMiddleware`, EF Core global query filter, yazma izolasyonu), 4 seviyeli rol yetkilendirmesi (`Owner`, `Admin`, `Analyst`, `Viewer`), üretimde fail-closed açık kayıt kontrolü ve auth rate limiting.")
    doc.add_bullet("**PostgreSQL Veritabanı:** Kiracı bazlı composite FK kısıtları, `InterventionEvent` değiştirilemez (append-only) olay geçmişi ve tek aktif model sürümü kısıtı.")
    doc.add_bullet("**FastAPI ML Inference Servisi ve İnsan Denetimli Müdahale:** Sistem otomatik e-posta göndermez veya otomatik indirim uygulamaz. Her tahmin çağrısında `model_version` ve `artifact_sha256` doğrulanır; Top-K kapasite önerileri yetkili kullanıcıya atanarak durum geçişleri ve `PredictionOutcome` kayıtları izlenir.")

    doc.add_heading(2, "5.3. Gelecek Çalışma Önerileri")
    doc.add_bullet("Gerçek B2B SaaS üretim telemetrisi (aktif kullanıcı oranı, özellik kullanımı, destek talebi yoğunluğu, %100 kapsamlı ödeme geçmişi) ile yeni veri toplama hattı kurulması.")
    doc.add_bullet("Abonelik ve plan değişiklikleri için tarihsel anlık görüntü (SCD Type 2) saklanması.")
    doc.add_bullet("Dokunulmamış ileri tarihli dış holdout kohortu üzerinde zamansal doğrulama sonrasında model yönetişim CLI'ı ile üretim onay sürecinin işletilmesi.")
    doc.add_bullet("Canlı dağıtım öncesinde SMTP tabanlı e-posta doğrulama, parola sıfırlama ve HTTPS reverse proxy altyapısının tamamlanması.")

    # Section 6
    doc.add_heading(1, "6. Kaynakça")
    refs = [
        "1. Analytics Engineering. SaaS Subscriptions & Customer Churn Dataset v1.0.0. Creative Commons Attribution 4.0 International (CC BY 4.0). https://www.analyticsengineering.com/datasets/saas-subscriptions",
        "2. Breiman, L. (2001). Random Forests. Machine Learning, 45(1), 5–32.",
        "3. Friedman, J. H. (2001). Greedy Function Approximation: A Gradient Boosting Machine. Annals of Statistics, 29(5), 1189–1232.",
        "4. Platt, J. C. (1999). Probabilistic Outputs for Support Vector Machines and Comparisons to Regularized Likelihood Methods. Advances in Large Margin Classifiers, MIT Press, 61–74.",
        "5. Saito, T., & Rehmsmeier, M. (2015). The Precision-Recall Plot Is More Informative than the ROC Plot When Evaluating Binary Classifiers on Imbalanced Datasets. PLOS ONE, 10(3), e0118432.",
        "6. Pedregosa, F., Varoquaux, G., Gramfort, A., et al. (2011). Scikit-learn: Machine Learning in Python. Journal of Machine Learning Research, 12, 2825–2830.",
        "7. NIST Special Publication 800-63B. Digital Identity Guidelines: Authentication and Lifecycle Management.",
    ]
    for ref in refs:
        doc.add_paragraph(ref, align="both", space_after=80, line_spacing=320, size_half_pt=22)

    # Section 7: EK-1 Python Codes (Real verbatim excerpts from repository)
    doc.add_heading(1, "7. EK-1: Python Kodları", page_break_before=True)
    doc.add_paragraph(
        "Bu ekte yalnızca veri temizleme, istatistiksel EDA, zaman noktası (T0) özellik üretimi, final prototip "
        "model eğitimi ve hesap-ayrık zamansal geri test süreçlerini temsil eden gerçek Python kaynak kodlarından "
        "seçilmiş okunabilir bölümler yer almaktadır. Backend (.NET 10) ve Frontend (Next.js) uygulama kodları kapsam "
        "dışında tutulmuştur."
    )

    doc.add_code_block(
        "EK-1.1. Veri Temizleme ve Mükerrer Kaldırma — ml/src/data/preprocess.py (satır 101–141)",
        extract_code_lines("ml/src/data/preprocess.py", 101, 141),
    )
    doc.add_code_block(
        "EK-1.2. Tanımlayıcı İstatistikler ve IQR Aykırı Değer Analizi — ml/src/eda/statistics.py (satır 105–186)",
        extract_code_lines("ml/src/eda/statistics.py", 105, 186),
    )
    doc.add_code_block(
        "EK-1.3. Pearson/Spearman Korelasyon ve ID/Sızıntı Hariç Tutma — ml/src/eda/statistics.py (satır 254–335)",
        extract_code_lines("ml/src/eda/statistics.py", 254, 335),
    )
    doc.add_code_block(
        "EK-1.4. Zaman Noktası (T0) Kohort ve Tutarlılık Denetimi — ml/src/features/build_features.py (satır 231–274)",
        extract_code_lines("ml/src/features/build_features.py", 231, 274),
    )
    doc.add_code_block(
        "EK-1.5. Final Prototip Model ve Sigmoid Kalibrasyon — ml/src/models/build_final_model.py (satır 221–265)",
        extract_code_lines("ml/src/models/build_final_model.py", 221, 265),
    )
    doc.add_code_block(
        "EK-1.6. Hesap-Ayrık Zamansal Geri Test Değerlendirmesi — ml/src/evaluation/run_temporal_backtest.py (satır 854–913)",
        extract_code_lines("ml/src/evaluation/run_temporal_backtest.py", 854, 913),
    )


def convert_docx_to_pdf(docx_path: Path, pdf_out_dir: Path) -> Path:
    """Convert DOCX to PDF using LibreOffice headless with an isolated temp user profile."""
    pdf_out_dir.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="lo_profile_") as tmp_profile:
        cmd = [
            "soffice",
            "--headless",
            f"-env:UserInstallation=file://{tmp_profile}",
            "--convert-to",
            "pdf",
            "--outdir",
            str(pdf_out_dir),
            str(docx_path),
        ]
        proc = subprocess.run(cmd, capture_output=True, text=True, check=False)
        if proc.returncode != 0:
            raise RuntimeError(f"LibreOffice conversion failed ({proc.returncode}): {proc.stderr}\n{proc.stdout}")
    pdf_path = pdf_out_dir / f"{docx_path.stem}.pdf"
    if not pdf_path.exists():
        raise FileNotFoundError(f"Expected PDF was not generated: {pdf_path}")
    return pdf_path


def extract_toc_page_numbers(pdf_path: Path, toc_entries: Sequence[Tuple[int, str, str]]) -> Dict[str, int]:
    """Detect exact 1-based page numbers for every heading from the rendered PDF (skipping cover & TOC pages)."""
    reader = PdfReader(str(pdf_path))
    page_texts = [(idx + 1, (page.extract_text() or "")) for idx, page in enumerate(reader.pages)]
    page_map: Dict[str, int] = {}
    search_start_page = 3  # Page 1 = Cover, Page 2 = TOC
    for _, title, bm in toc_entries:
        normalized_title = " ".join(title.split())
        found_page: Optional[int] = None
        for pno, text in page_texts:
            if pno < search_start_page:
                continue
            compact = " ".join(text.split())
            if normalized_title in compact:
                found_page = pno
                break
        if found_page is not None:
            page_map[bm] = found_page
            search_start_page = found_page
    return page_map


def main() -> None:
    EXPORTS_DIR.mkdir(parents=True, exist_ok=True)

    # Pass 1: Build DOCX with placeholder TOC page numbers and render PDF to measure exact heading pages
    doc1 = OOXMLDocBuilder()
    cover1 = build_cover_xml(doc1)
    populate_report(doc1)
    doc1.save(DOCX_PATH, cover_xml=cover1, page_map=None)
    pdf_pass1 = convert_docx_to_pdf(DOCX_PATH, EXPORTS_DIR)
    page_map = extract_toc_page_numbers(pdf_pass1, doc1.toc_entries)

    # Pass 2: Rebuild DOCX with exact verified TOC page numbers and re-export final PDF
    doc2 = OOXMLDocBuilder()
    cover2 = build_cover_xml(doc2)
    populate_report(doc2)
    doc2.save(DOCX_PATH, cover_xml=cover2, page_map=page_map)
    pdf_final = convert_docx_to_pdf(DOCX_PATH, EXPORTS_DIR)

    reader = PdfReader(str(pdf_final))
    print(f"DOCX generated: {DOCX_PATH} ({DOCX_PATH.stat().st_size:,} bytes)")
    print(f"PDF generated:  {pdf_final} ({pdf_final.stat().st_size:,} bytes, {len(reader.pages)} pages)")
    print("Verified TOC page numbers:")
    for _, title, bm in doc2.toc_entries:
        print(f"  p.{page_map.get(bm, '?'):>2}  {title}")


if __name__ == "__main__":
    main()

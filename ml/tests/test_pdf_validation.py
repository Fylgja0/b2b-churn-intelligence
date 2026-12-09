"""Focused unit tests for pure-Python PDF single-page validation."""

from pathlib import Path

import pytest
from pypdf import PdfWriter

from ml.src.eda.build_bulgu_raporu import verify_pdf_single_page


def _write_blank_pdf(path: Path, page_count: int) -> Path:
    writer = PdfWriter()
    for _ in range(page_count):
        writer.add_blank_page(width=595, height=842)
    with path.open("wb") as handle:
        writer.write(handle)
    return path


def test_verify_pdf_single_page_returns_one_for_single_page_pdf(tmp_path: Path) -> None:
    pdf_path = _write_blank_pdf(tmp_path / "single_page.pdf", page_count=1)

    assert verify_pdf_single_page(pdf_path) == 1


def test_verify_pdf_single_page_raises_value_error_for_two_page_pdf(tmp_path: Path) -> None:
    pdf_path = _write_blank_pdf(tmp_path / "two_pages.pdf", page_count=2)

    with pytest.raises(ValueError) as exc_info:
        verify_pdf_single_page(pdf_path)

    message = str(exc_info.value)
    assert "1 sayfa" in message
    assert "2 sayfa" in message

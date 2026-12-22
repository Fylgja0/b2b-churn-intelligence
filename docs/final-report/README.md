# Akademik Teslim Raporu — B2B Churn Intelligence

Bu dizin, **B2B Müşteri Terk (Churn) ve Müdahale Öneri Platformu — Churn Intelligence SaaS** projesi için Türkçe akademik teslim raporunun tek kaynak (single-source) Markdown yapısını içerir.

- **Ana Rapor Dosyası:** [`final-raporu.md`](./final-raporu.md)
- **Teslim Hedefi:** 28 Aralık 2026

## Biçimlendirme Yönergesi (Word / PDF Aktarımı İçin)

Ders yönergesindeki biçimsel beklentilere uyum için `final-raporu.md` dosyası Word (`.docx`) veya PDF'e aktarılırken aşağıdaki stil ayarları uygulanmalıdır:

- **Yazı Tipi ve Boyutu:** Times New Roman, 12 punto (kod blokları için tek aralıklı / monospace 9–10 punto)
- **Satır Aralığı:** 1,5 satır aralığı
- **Hizalama:** İki yana yaslama (Justified)
- **Sayfa Numaraları:** Alt bilgi (footer) sağ alt veya ortada sayfa numarası
- **Tablo ve Şekiller:** `final-raporu.md` içindeki grafik yolları `ml/reports/eda/figures/` ve `docs/final-report/figures/historical_demo_prediction_run.png` dosyalarına işaret eder; dışa aktarım betiği ayrıca `ml/reports/modeling/experiments/probability_calibration/reliability_diagram.png` grafiğini gömer.

### Word (`.docx`) ve PDF Dışa Aktarımı

Bu dizindeki [`build_final_report_exports.py`](./build_final_report_exports.py) betiği, `docs/final-report/exports/B2B_Churn_Intelligence_Final_Rapor.docx` ve `.pdf` çıktılarını (Git'te izlenmez) ders biçimlendirme yönergesine uygun şekilde üretir:

```bash
python3 docs/final-report/build_final_report_exports.py
```

İsteğe bağlı Pandoc dönüştürme komutu:

```bash
pandoc docs/final-report/final-raporu.md \
  --from=gfm \
  --to=docx \
  --resource-path=.:docs/final-report/figures:ml/reports/eda/figures:ml/reports/modeling/experiments/probability_calibration \
  -o docs/final-report/exports/B2B_Churn_Intelligence_Final_Raporu.docx
```

> [!NOTE]
> Rapordaki tüm sayısal tablolar ve metrikler doğrudan bu repodaki doğrulanmış JSON/CSV rapor çıktılarından alınmıştır; tahmini veya yapay sonuç içermez.

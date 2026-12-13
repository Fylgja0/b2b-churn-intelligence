# ADR-0007: Account-Disjoint Temporal Model Değerlendirme ve Metodolojik Sınırlar

- **Durum:** Kabul Edildi (Uygulandı — geriye dönük kayıt)
- **Tarih:** 2026-12-10

## Bağlam

İlk modelleme deneyleri `T0 = 2024-12-31` kohortu üzerinde 5-fold rastgele `StratifiedKFold` ile yürütülmüştür. Ancak abonelik churn tahmini zamansal bir problemdir; aynı hesapların farklı zaman dilimlerinde hem eğitimde hem testte yer alması veya rastgele bölme yapılması genelleme performansını iyimser gösterebilir.

## Karar

- `ml/src/evaluation/build_temporal_validation.py` ile zamansal ve hesap bazında ayrık (*account-disjoint*) bir bölünme oluşturulmuştur:
  - Eğitim: `T0 = 2023-12-31` (`660` satır, `128` pozitif, `%19.39`).
  - Test: `T0 = 2024-12-31` kohortundan ortak `532` hesap çıkarılarak `710` satır (`129` pozitif, `%18.17`; `0` hesap/abonelik çakışması).
- `ml/src/evaluation/run_temporal_backtest.py` ile eğitim CV'sinde birinci olan aday (`baseline_gb_region_included__baseline`, kalibrasyonsuz) 710 satırlık test kohortunda Dummy Prior referansına karşı değerlendirilmiştir:
  - **AP:** `0.1952` (Dummy Prior: `0.1817`, `+0.0135`)
  - **ROC-AUC:** `0.4927` (Dummy Prior: `0.5000`, `-0.0073`)
  - **Brier Score:** `0.1630` (Dummy Prior: `0.1488`, daha kötü)
  - **Log Loss:** `0.5266` (Dummy Prior: `0.4744`, daha kötü)
- Bu değerlendirme mevcut `.joblib` prototip model artifact'ını değiştirmez ve `is_independent_external_holdout: false` olarak işaretlenir.

## Gerekçe

- Zamansal backtest, mevcut 6–7 özellikli statik veri setiyle modelin üretim düzeyinde genelleme kanıtı sunmadığını şeffaf biçimde ortaya koymuştur.
- Test kohortunun (`2024`) daha önceki deneylerde zaten kullanılmış olması, kaynak olay eksiksizliğinin bağımsız doğrulanmamış olması (`independently_verified: false`) ve `region`/`segment`/`plan_name` alanlarında zaman içi değişmezlik varsayımı nedeniyle bu sonuç bağımsız dış holdout olarak sunulmamalıdır.

## Sonuçlar ve Ödünleşimler

- **Olumlu:** Model performansının abartılmasını önleyen dürüst bilimsel raporlama; [ADR-0006](ADR-0006-model-governance-and-prototype-safety.md) kapsamındaki prototip koruma kurallarına doğrudan kanıt sağlar.
- **Ödünleşim:** Üretime `validated` model çıkarmak için yeni, zenginleştirilmiş davranışsal veriler ve daha önce hiç kullanılmamış gerçek bir dış holdout doğrulaması gereklidir.

## İlgili PR ve Kaynaklar

- **PR:** PR #30 (Account-disjoint temporal validation split), PR #31 (Temporal backtest evaluation pipeline)
- **Kaynak:** [`ml/README.md`](../../ml/README.md), [`ml/reports/modeling/temporal_validation/evaluation/temporal_backtest_report.md`](../../ml/reports/modeling/temporal_validation/evaluation/temporal_backtest_report.md)

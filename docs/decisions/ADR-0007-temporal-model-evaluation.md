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
- **Kontrollü Özellik Mühendisliği Deneyi (PR #39):** `ml/src/evaluation/run_feature_engineering_experiment.py` ile aktivasyon gecikmesi, döngüsel başlangıç ayı ve logaritmik kıdem dönüşümleri yalnızca `T0 = 2023-12-31` eğitim kohortu (`660` satır, 5-fold CV) üzerinde test edilmiştir; 2024 hesap-ayrık test kohortuna dokunulmamış ve tutarlı iyileşme görülmediğinden üretim özellik manifesti değiştirilmemiştir.
- **ML Veri Hazırlık ve Zaman Noktası (Point-in-Time) Denetimi (PR #40):** `ml/src/evaluation/audit_data_readiness.py` ile veri seti salt-okunur olarak denetlenmiş ve üç açık yönetişim kararı kayıt altına alınmıştır:
  - `exploratory_research_status`: `allowed_with_constraints` (yalnızca eğitim içi CV; 2024 kohortu bağımsız holdout sayılmaz).
  - `production_candidate_status`: `blocked` (`source_coverage.independently_verified = false`, bağımsız dış holdout yok ve özelliklerin tarihsel anlık görüntü doğrulaması eksik).
  - `billing_feature_eligibility`: `restricted_to_subset_only` (fatura/ödeme kayıtları yalnızca `120/2000` [`%6.00`] aboneliği kapsar; tüm popülasyona genellenemez).
  - Tüm raporlarda `T0`-sınırlı tarih türetimi (`verified_from_t0_bounded_source_date`) ile bağımsız kaynak olay güvenilirliği (`unverified_source_capture` / `unverified_without_historical_snapshot`) birbirinden açıkça ayrılır.

## Gerekçe

- Zamansal backtest, kontrollü özellik mühendisliği deneyi ve veri hazırlık denetimi birlikte değerlendirildiğinde mevcut 6–7 özellikli statik veri setiyle modelin üretim düzeyinde genelleme kanıtı sunmadığı şeffaf biçimde ortaya konmuştur.
- Test kohortunun (`2024`) daha önceki deneylerde zaten kullanılmış olması, kaynak olay eksiksizliğinin bağımsız doğrulanmamış olması (`independently_verified: false`) ve `region`/`segment`/`plan_name` alanlarında zaman içi değişmezlik varsayımı nedeniyle bu sonuç bağımsız dış holdout olarak sunulmamalıdır.

## Sonuçlar ve Ödünleşimler

- **Olumlu:** Model performansının abartılmasını önleyen dürüst bilimsel raporlama; özellik sızıntısı (leakage) ile kaynak güvenilirliği arasındaki ayrımın netleşmesi; [ADR-0006](ADR-0006-model-governance-and-prototype-safety.md) kapsamındaki prototip koruma kurallarına doğrudan kanıt sağlanması.
- **Ödünleşim:** Üretime `validated` model çıkarmak için yeni, zenginleştirilmiş davranışsal veriler, tarihsel anlık görüntü (snapshot) doğrulaması ve daha önce hiç kullanılmamış gerçek bir dış holdout doğrulaması gereklidir.

## İlgili PR ve Kaynaklar

- **PR:** PR #30 (Account-disjoint temporal validation split), PR #31 (Temporal backtest evaluation pipeline), PR #39 (Controlled feature engineering experiment), PR #40 (ML data readiness & point-in-time audit)
- **Kaynak:** [`ml/README.md`](../../ml/README.md), [`ml/reports/modeling/temporal_validation/evaluation/temporal_backtest_report.md`](../../ml/reports/modeling/temporal_validation/evaluation/temporal_backtest_report.md), [`ml/reports/modeling/temporal_validation/feature_engineering/feature_engineering_report.md`](../../ml/reports/modeling/temporal_validation/feature_engineering/feature_engineering_report.md), [`ml/reports/modeling/data_readiness/data_readiness_audit.md`](../../ml/reports/modeling/data_readiness/data_readiness_audit.md)

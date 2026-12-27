# ADR-0008: İnsan Denetimli Top-K Müdahale Önerileri ve Otomatik Aksiyonlardan Kaçınma

- **Durum:** Kabul Edildi (Uygulandı — geriye dönük kayıt)
- **Tarih:** 2026-12-09

## Bağlam

Churn olasılık skorları tek başına operasyonel değer üretmez; ancak B2B müşteri ilişkilerinde ML skoruna dayanarak otomatik e-posta, indirim veya sözleşme değişikliği uygulamak hem yanlış pozitif maliyeti hem de müşteri güveni açısından yüksek risk taşır. Ayrıca sabit bir `0.5` olasılık eşiği kalibre olasılıklarda pratik olarak sıfır pozitif üretmektedir.

## Karar

- **Kapasite Tabanlı Top-K Önceliklendirme ve Açıklanabilir 5 Öneri Tipi:** Müdahale karar motoru (`InterventionDecisionService` + `InterventionRecommendationRuleEngine`), sabit `0.5` olasılık eşiği yerine ekip kapasitesine göre tanımlı Top-K (`%5`, `%10`, `%15`, `%20`) dilimlerinden deterministik ve açıklanabilir kural motoruyla 5 farklı öneri tipi üretir: `executive_outreach`, `csm_check_in`, `onboarding_check_in`, `plan_value_review` ve varsayılan `retention_review`. Her öneri eşleşen kural kodu, öncelik düzeyi, gerekçe ve önerilen aksiyon metniyle sunulur.
- **Operasyonel Kalıcı Müdahale vs Salt Okunur Demo Önizlemesi:**
  - **Operasyonel akış** yalnızca tamamlanmış ve `validated` modelle üretilmiş operasyonel çalıştırmalarda geçerlidir; öneriler veritabanına idempotent biçimde yazılır (`POST .../recommendations/generate`), aktif tenant üyelerine atanır ve yalnızca açık kullanıcı eylemleriyle `pending` → `in_progress` → `completed` / `dismissed` durumlarından geçer (`concurrency_version` optimistic concurrency).
  - **Tarihsel prototip demo önizlemesi** (`GET .../recommendations/preview`) yalnızca tamamlanmış `historical_demo` çalıştırmaları için salt okunur Top-K listesi (`IsPreviewOnly`, `IsDemo`, `IsReadOnlyPreview`) üretir; veritabanına `intervention_recommendations` veya `intervention_events` kaydı yazmaz ve atama/durum/iletişim/sonuç işlemlerine izin vermez.
- **Append-Only Denetim İzi:** Tüm operasyonel sistem (`created`, `assigned`, `status_changed`, `completed`, `dismissed`) ve kullanıcı (`contacted`, `offer_sent`) olayları değiştirilemez/silinemez `intervention_events` tablosuna kaydedilir.
- **Otomatik Müşteri Aksiyonu Yoktur:** Platform hiçbir müşteriye otomatik kampanya, e-posta veya indirim göndermez.

## Gerekçe

- Top-K yaklaşımı, müşteri başarı (*Customer Success*) ekibinin gerçek inceleme kapasitesine doğrudan uyum sağlar; 5 açıklanabilir öneri tipi segment, plan, MRR, koltuk sayısı ve abonelik kıdemine göre operatöre somut eylem yönlendirmesi sunar.
- İnsan onayı ve append-only olay geçmişi, hem hesap verebilirlik hem de sonradan `PredictionOutcome` ile etki ölçümü için temiz veri sağlar.
- Demo önizlemesinin kalıcı yazma akışından ayrılması, sergi ve geliştirme ortamlarında kural motorunun canlı gösterilmesine olanak tanırken operasyonel kayıt bütünlüğünü korur.

## Sonuçlar ve Ödünleşimler

- **Olumlu:** Yanlış pozitif kaynaklı otomatik müşteri hasarının önlenmesi, açıklanabilir 5 tipli karar desteği, net operasyonel/demo ayrımı ve tam denetim izi.
- **Ödünleşim:** Müşteri temaslarının yürütülmesi ve sisteme kaydedilmesi manuel operatör etkileşimi gerektirir; CRM/e-posta otomasyonu mevcut kapsam dışındadır.

## İlgili PR ve Kaynaklar

- **PR:** PR #27 (Intervention decision workflow), PR #33 (Interventions & Outcomes UI + Member selector), PR #46 (Read-only demo Top-K preview), PR #47 (5-type explainable intervention rule engine)
- **Kaynak:** [`docs/operations/intervention-decision-workflow.md`](../operations/intervention-decision-workflow.md), [`docs/operations/prediction-outcome-management.md`](../operations/prediction-outcome-management.md), [`backend/src/ChurnIntelligence.Domain/Interventions/InterventionRecommendationRuleEngine.cs`](../../backend/src/ChurnIntelligence.Domain/Interventions/InterventionRecommendationRuleEngine.cs)

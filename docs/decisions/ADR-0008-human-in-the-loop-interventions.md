# ADR-0008: İnsan Denetimli Top-K Müdahale Önerileri ve Otomatik Aksiyonlardan Kaçınma

- **Durum:** Kabul Edildi (Uygulandı — geriye dönük kayıt)
- **Tarih:** 2026-12-09

## Bağlam

Churn olasılık skorları tek başına operasyonel değer üretmez; ancak B2B müşteri ilişkilerinde ML skoruna dayanarak otomatik e-posta, indirim veya sözleşme değişikliği uygulamak hem yanlış pozitif maliyeti hem de müşteri güveni açısından yüksek risk taşır. Ayrıca sabit bir `0.5` olasılık eşiği kalibre olasılıklarda pratik olarak sıfır pozitif üretmektedir.

## Karar

- **Kapasite Tabanlı Top-K Önceliklendirme:** Müdahale karar motoru (`InterventionDecisionService`), uydurma risk kategorileri ("Yüksek/Orta/Düşük") veya sabit `0.5` eşiği yerine ekip kapasitesine göre tanımlı Top-K (`%5`, `%10`, `%15`, `%20`) dilimlerinden idempotent biçimde `retention_review` önerileri üretir.
- **İnsan Denetimli Yaşam Döngüsü (*Human-in-the-Loop*):** Öneriler aktif tenant üyelerine atanır ve yalnızca açık kullanıcı eylemleriyle `pending` → `in_progress` → `completed` / `dismissed` durumlarından geçer. Eşzamanlı güncellemeler `concurrency_version` optimistic concurrency ile korunur.
- **Append-Only Denetim İzi:** Tüm sistem (`created`, `assigned`, `status_changed`, `completed`, `dismissed`) ve kullanıcı (`contacted`, `offer_sent`) olayları değiştirilemez/silinemez `intervention_events` tablosuna kaydedilir.
- **Otomatik Müşteri Aksiyonu Yoktur:** Platform hiçbir müşteriye otomatik kampanya, e-posta veya indirim göndermez.

## Gerekçe

- Top-K yaklaşımı, müşteri başarı (*Customer Success*) ekibinin gerçek inceleme kapasitesine doğrudan uyum sağlar.
- İnsan onayı ve append-only olay geçmişi, hem hesap verebilirlik hem de sonradan `PredictionOutcome` ile etki ölçümü için temiz veri sağlar.

## Sonuçlar ve Ödünleşimler

- **Olumlu:** Yanlış pozitif kaynaklı otomatik müşteri hasarının önlenmesi, net operasyonel iş akışı ve tam denetim izi.
- **Ödünleşim:** Müşteri temaslarının yürütülmesi ve sisteme kaydedilmesi manuel operatör etkileşimi gerektirir; CRM/e-posta otomasyonu mevcut kapsam dışındadır.

## İlgili PR ve Kaynaklar

- **PR:** PR #27 (Intervention decision workflow), PR #33 (Interventions & Outcomes UI + Member selector)
- **Kaynak:** [`docs/operations/intervention-decision-workflow.md`](../operations/intervention-decision-workflow.md), [`docs/operations/prediction-outcome-management.md`](../operations/prediction-outcome-management.md)

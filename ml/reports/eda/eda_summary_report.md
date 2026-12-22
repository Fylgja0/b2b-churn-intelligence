# Keşifsel Veri Analizi (EDA) Kapsamlı Özet Raporu

## 1. Yönetici Özeti (Executive Summary)

- **Toplam Müşteri / Abonelik Sayısı**: 2,000
- **Aktif Abonelikler**: 1,590 (%79.50)
- **Müşteri Kaybı (Churn) Sayısı**: 410 (%20.50)
- **Veri Seti Kapsamı**: 2023-01-01 ile 2025-12-31 tarihleri arasındaki sentetik SaaS B2B verisi.
- **Lisans**: Creative Commons Attribution 4.0 International (CC BY 4.0)

## 2. Ana Analiz Bulguları

### 2.1. Plan Bazlı Churn Analizi
| Plan | Toplam Müşteri | Churn Sayısı | Churn Oranı (%) |
|---|---:|---:|---:|
| `Enterprise` | 104 | 26 | %25.00 |
| `Growth` | 669 | 138 | %20.63 |
| `Scale` | 272 | 52 | %19.12 |
| `Starter` | 955 | 194 | %20.31 |

> **Gözlem**: En yüksek churn oranı %25.00 ile `Enterprise` paketindedir. Kurumsal seviyedeki yüksek MRR kayıplarını engellemek için müşteri başarı (Customer Success) müdahaleleri önceliklendirilmelidir.

### 2.2. Segment Bazlı Churn Analizi
| Segment | Toplam Müşteri | Churn Sayısı | Churn Oranı (%) |
|---|---:|---:|---:|
| `SMB` | 1,407 | 303 | %21.54 |
| `enterprise` | 121 | 26 | %21.49 |
| `mid_market` | 472 | 81 | %17.16 |

> **Gözlem**: En düşük churn %17.16 ile `mid_market` segmentindedir. `SMB` segmenti hacim olarak veri setinin %70.35'ini oluşturmakta ve %21.54 churn oranına sahiptir.

### 2.3. Coğrafi Bölge ve Eksik Bölge Analizi (Ki-kare Bağımsızlık Testleri)
| Bölge | Toplam Müşteri | Churn Sayısı | Churn Oranı (%) |
|---|---:|---:|---:|
| `APAC` | 500 | 108 | %21.60 |
| `EMEA` | 520 | 99 | %19.04 |
| `LATAM` | 501 | 102 | %20.36 |
| `Missing` | 479 | 101 | %21.09 |

#### Eksik Bölge ile Gözlemlenebilir Değişkenler Arasındaki Ki-kare Bağımsızlık Testleri

Hesaplanan parametreler: $\chi^2$ test istatistiği, serbestlik derecesi (dof), p-değeri (`correction=False`), minimum beklenen hücre frekansı ve Ki-kare varsayım kontrolü (beklenen frekansı < 5 olan hücre sayısı):

| Değişken | $\chi^2$ İstatistiği | dof | p-değeri | Min. Beklenen Frekans | Hücre (< 5) | Varsayım Durumu |
|---|---:|---:|---:|---:|:---:|:---:|
| `churn` | 0.1325 | 1 | 0.7158 | 98.19 | 0/4 | Karşılandı ✅ |
| `segment` | 0.1604 | 2 | 0.9229 | 28.98 | 0/6 | Karşılandı ✅ |
| `acquisition_channel` | 1.8838 | 4 | 0.7571 | 92.21 | 0/10 | Karşılandı ✅ |
| `plan_name` | 1.3764 | 3 | 0.7111 | 24.91 | 0/8 | Karşılandı ✅ |

> **İstatistiksel Yorum ve Metodolojik Sınırlar (Eksik Veri Mekanizması)**:
> - **p-değeri Analizi**: $\alpha = 0.05$ anlamlılık düzeyinde incelendiğinde, hesaplanan p-değerleri (0.7111 ile 0.9229 aralığında) tüm test edilen değişkenler için anlamlılık eşiğinin üzerindedir. Bu durum, eksik bölge bilgisi ile test edilen değişkenler arasında istatistiksel olarak anlamlı bir ilişki bulunamadığını gösterir.
> - **Varsayım Kontrolü**: Minimum beklenen hücre frekanslarının tamamı (en düşüğü 24.91) 5 eşiğinin üzerindedir ve beklenen frekansı 5'in altında olan hücre yoktur. Cochran varsayımları tüm testlerde tam olarak karşılanmaktadır.
> - **Önemli Metodolojik Uyarı**: Raporlanan p-değerleri keşifsel ve ham p-değerleridir; çoklu karşılaştırma (multiple testing) düzeltmesi uygulanmamıştır. En önemlisi, **gözlemlenebilir değişkenlerle anlamlı bir ilişki bulunamaması (bağımlılık olmaması), eksikliğin tamamen rastgele (MCAR - Missing Completely At Random) olduğunun kanıtı değildir**. Gözlemlenemeyen faktörlerin (unobserved confounders) eksiklik sürecini etkileyip etkilemediği bu veri setiyle test edilemez. Bu nedenle eksiklik mekanizması mevcut veriler ışığında **belirsiz / kanıtlanmamış** olarak değerlendirilmeli, eksik değerler yapay varsayımlarla doldurulmamalıdır.

### 2.4. Edinme Kanalı (Acquisition Channel) Bazlı Churn Analizi
| Kanal | Toplam Müşteri | Churn Sayısı | Churn Oranı (%) |
|---|---:|---:|---:|
| `organic` | 385 | 87 | %22.60 |
| `outbound` | 389 | 87 | %22.37 |
| `paid_search` | 404 | 86 | %21.29 |
| `partner` | 400 | 72 | %18.00 |
| `referral` | 422 | 78 | %18.48 |

> **Gözlem**: `partner` (%18.00) ve `referral` (%18.48) kanalları en yüksek sadakate sahiptir. `organic` (%22.60) ve `outbound` (%22.37) kanallarında müşteri kaybı belirgin biçimde daha yüksektir.

### 2.5. Gelir (MRR) ve Süre (Tenure) Analizi
- **MRR**: İptal edilen (churn) müşterilerin ortalama sözleşmeli MRR değeri (\$357.90), aktif müşterilerin ortalamasından (\$332.08) bir miktar daha yüksektir. Bunun sebebi churn eden az sayıdaki Enterprise müşterisinin ortalamayı yukarı çekmesidir. Medyan MRR her iki grupta da \$199.00 seviyesindedir.
- **Tenure**: Churn eden müşteriler ortalama 355 gün (medyan 344 gün) sonra ayrılmaktadır. Kayıplar özellikle 6. ve 12. aylar arasında yoğunlaşmaktadır.
- **Tenure Değişkeni ve Hedef Sızıntısı (Target Leakage) Uyarısı**:
  - Veri setindeki `tenure_days` değişkeni, iptal edilmiş aboneliklerde `ended_at - started_at`, aktif aboneliklerde ise gözlem kesim tarihi olan `2025-12-31` ile `started_at` arasındaki fark olarak hesaplanmıştır (farklı referans tarihleri kullanılmıştır).
  - Bu hesaplama tanımlayıcı keşifsel analiz (EDA) amacıyla uygundur.
  - Ancak **bir churn tahmin modelinde doğrudan girdi özniteliği olarak kullanılması durumunda Hedef Sızıntısına (Target Leakage) yol açar**; çünkü iptal tarihi (`ended_at`) gelecekte gerçekleşen hedef olayın bilgisini içerir.
  - Gelecekte makine öğrenmesi modeli eğitilmeden önce tahminin yapılacağı zaman noktası ($T_0$ / observation window) sabitlenmeli ve tenure yalnızca $T_0$ anına kadar geçen süre olarak türetilmelidir.

### 2.6. Sayısal Değişkenler İçin Tanımlayıcı İstatistikler

| Değişken | Gözlem (n) | Eksik | Ortalama | Medyan | Std. Sapma | Min | Q1 (%25) | Q3 (%75) | Maks |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `mrr` (MRR (\$)) | 2,000 | 0 | 337.38 | 199.00 | 568.67 | 49.00 | 49.00 | 223.00 | 2,595.00 |
| `seats` (Koltuk Sayısı) | 2,000 | 0 | 36.90 | 8.00 | 81.61 | 1.00 | 4.00 | 23.00 | 524.00 |
| `additional_seats` (Ek Koltuk Sayısı) | 2,000 | 0 | 1.32 | 0.00 | 4.50 | 0.00 | 0.00 | 0.00 | 33.00 |
| `monthly_price` (Aylık Liste Fiyatı (\$)) | 2,000 | 0 | 328.57 | 199.00 | 564.05 | 49.00 | 49.00 | 199.00 | 2,499.00 |
| `included_seats` (Dahil Koltuk Sayısı) | 2,000 | 0 | 48.68 | 20.00 | 110.19 | 5.00 | 5.00 | 20.00 | 500.00 |
| `tenure_days` (Abonelik Süresi (Gün)) | 1,999 | 1 | 500.03 | 464.00 | 279.57 | 67.00 | 258.00 | 718.00 | 1,088.00 |

> **Not**: `tenure_days` değişkenindeki 1 eksik gözlem, `subscriptions.started_at` değeri eksik olan tek kayıttan kaynaklanmaktadır. `mrr`, `seats` ve `additional_seats` değişkenlerinde sağa çarpık (right-skewed) dağılım gözlenmektedir; ortalama değerlerin medyandan belirgin biçimde yüksek olması Scale ve Enterprise paketlerinin etkisini yansıtmaktadır.

### 2.7. IQR Yöntemiyle Aykırı Değer Analizi

| Değişken | Q1 | Q3 | IQR | Alt Sınır | Üst Sınır | Aykırı Sayısı | Aykırı Değer Oranı (%) |
|---|---:|---:|---:|---:|---:|---:|---:|
| `mrr` | 49.00 | 223.00 | 174.00 | -212.00 | 484.00 | 376 | %18.80 |
| `seats` | 4.00 | 23.00 | 19.00 | -24.50 | 51.50 | 338 | %16.90 |
| `additional_seats` | 0.00 | 0.00 | 0.00 | 0.00 | 0.00 | 456 | %22.80 |
| `monthly_price` | 49.00 | 199.00 | 150.00 | -176.00 | 424.00 | 376 | %18.80 |
| `included_seats` | 5.00 | 20.00 | 15.00 | -17.50 | 42.50 | 376 | %18.80 |
| `tenure_days` | 258.00 | 718.00 | 460.00 | -432.00 | 1,408.00 | 0 | %0.00 |

> **İş Bağlamı ve Veri Koruma Notu**: IQR sınırları dışında kalan gözlemler otomatik olarak silinmemiş veya kırpılmamıştır. B2B SaaS yapısında Scale ve Enterprise paketleri ile yüksek ek koltuk talepleri doğal olarak dağılımın üst kuyruğunda yer alır; bu nedenle aykırı değerler hatalı veri olarak değil, iş bağlamı içinde değerlendirilmelidir.
> Özellikle `additional_seats` değişkeninde Q1 ve Q3 değerleri `0.00` (IQR = `0.00`) olduğundan sıfırdan büyük her ek koltuk kaydı istatistiksel olarak IQR üst sınırının dışında görünmektedir; benzer biçimde `mrr` ve `monthly_price` üst sınırları üzerindeki gözlemler Scale ve Enterprise aboneliklerini temsil eder. Bu gözlemler hatalı veri değildir ve kesinlikle silinmemiş ya da kırpılmamıştır.

### 2.8. Sayısal Özellikler Korelasyon Analizi (Pearson ve Spearman)

- **Analize Dahil Edilen Sayısal Özellikler**: `mrr`, `seats`, `additional_seats`, `monthly_price`, `included_seats`
- **Hariç Tutulan Tanımlayıcı (ID) Sütunları**: `subscription_id`, `account_id`, `plan_id`
- **Hariç Tutulan Hedef / Sızıntı Sütunları**: `churn`, `tenure_days`
- **Hariç Tutulan Sabit / Sıfır Varyanslı Sütunlar**: Yok
- **Eksik Değer İşleme**: Çiftler arası tam gözlem (pairwise complete observations) uygulanmıştır; analize dahil edilen 5 temel özellikte eksik gözlem bulunmamaktadır (tüm çiftler için $n = 2{,}000$). Fatura/ödeme sütunları yalnızca %6.0 kapsama sahip olduğundan tüm popülasyonu temsil eden korelasyon matrisine alınmamıştır.

#### Pearson Korelasyon Matrisi (Doğrusal İlişki)

| Değişken | `mrr` | `seats` | `additional_seats` | `monthly_price` | `included_seats` |
|---|---:|---:|---:|---:|---:|
| `mrr` | 1.0000 | 0.9456 | 0.2218 | 0.9989 | 0.9825 |
| `seats` | 0.9456 | 1.0000 | 0.2515 | 0.9429 | 0.9457 |
| `additional_seats` | 0.2218 | 0.2515 | 1.0000 | 0.1757 | 0.1107 |
| `monthly_price` | 0.9989 | 0.9429 | 0.1757 | 1.0000 | 0.9867 |
| `included_seats` | 0.9825 | 0.9457 | 0.1107 | 0.9867 | 1.0000 |

#### Spearman Korelasyon Matrisi (Monotonik Sıra İlişkisi)

| Değişken | `mrr` | `seats` | `additional_seats` | `monthly_price` | `included_seats` |
|---|---:|---:|---:|---:|---:|
| `mrr` | 1.0000 | 0.9618 | 0.4130 | 0.9611 | 0.9611 |
| `seats` | 0.9618 | 1.0000 | 0.3973 | 0.9244 | 0.9244 |
| `additional_seats` | 0.4130 | 0.3973 | 1.0000 | 0.1809 | 0.1809 |
| `monthly_price` | 0.9611 | 0.9244 | 0.1809 | 1.0000 | 1.0000 |
| `included_seats` | 0.9611 | 0.9244 | 0.1809 | 1.0000 | 1.0000 |

#### Hedef (`churn`) ve Veri Sızıntısı Değişkenlerinin Ayrı Değerlendirmesi

| Özellik | Çift Sayısı (n) | Pearson (`churn`) | Spearman (`churn`) |
|---|---:|---:|---:|
| `mrr` | 2,000 | 0.0183 | 0.0132 |
| `seats` | 2,000 | 0.0139 | 0.0091 |
| `additional_seats` | 2,000 | -0.0186 | 0.0100 |
| `monthly_price` | 2,000 | 0.0193 | 0.0064 |
| `included_seats` | 2,000 | 0.0222 | 0.0064 |

- **Veri Sızıntısı Değerlendirmesi (`tenure_days` vs `churn`)**: Pearson = `-0.2632`, Spearman = `-0.2492` ($n = 1,999$). 'tenure_days' değişkeni iptal edilen aboneliklerde ended_at tarihini kullandığı için hedef sızıntısı (target leakage) içerir. Modelleme özellik korelasyon matrisinden hariç tutulmuştur.

> **Nedensellik Uyarısı**: Pearson doğrusal, Spearman ise monotonik sıra ilişkisini ölçer. Korelasyon katsayıları istatistiksel birlikteliği gösterir; hiçbir koşulda nedensellik (causation) anlamına gelmez.

## 3. Veri Seti Sınırlılıkları ve Kritik Fatura Analizi

### 3.1. Fatura ve Ödeme Verisi Kapsam Sınırlılığı (Invoice Coverage Disparity)
- `invoices.csv` dosyasında yer alan 2,000 fatura kaydı yalnızca ilk 120 abonelik (`S000001` - `S000120`) ile ilişkilidir.
- Geriye kalan 1,880 abonelik (%94.0) için herhangi bir fatura veya ödeme geçmişi bulunmamaktadır.
- **120 Aboneliklik Fatura Kohortu Analizi**:
  - Faturası bulunan abonelik sayısı: 120
  - Başarısız ödeme denemesi yaşayan abonelik: 86
  - Başarısız ödeme yaşayan grupta churn oranı: %18.60
  - Başarısız ödeme yaşamayan grupta churn oranı: %23.53
- **Model Eğitimi Açısından Kritik Not**: Fatura ve ödeme özellikleri tüm popülasyonu temsil etmemektedir. İleride makine öğrenmesi modeli eğitilirken, ödeme özelliklerinin sadece %6'lık bir alt grupta var olduğu dikkate alınmalı; genel modelde bu değişkenler doğrudan kullanılmamalı veya eksiklik durumu özel olarak kodlanmalıdır.

### 3.2. Veri Kalitesi Bütünlüğü ve Üretim Uygunluğu Ayrımı
- **Mükerrer Kayıt Temizliği**: Kaynak tablolardan temizlenen mükerrer satır sayıları: `plans` (1), `accounts` (1), `subscriptions` (1), `invoices` (1), `payments` (1).
- **Eksik Bölge (`region`) Değerleri**: 479 kayıt (%23.95); yapay olarak doldurulmamış, `NULL` korunmuştur.
- **Aktif Aboneliklerde Boş `ended_at` Anlamı**: 1,590 boş `ended_at` kaydı (1,590 aktif abonelik). Aktif aboneliklerde ended_at sütununun boş (NULL) olması eksik veri değil, aboneliğin veri kesim tarihi (2025-12-31) itibarıyla hâlâ aktif olduğunu gösteren yapısal bir durumdur.
- **Fatura ve Ödeme Kapsamı**: Fatura kapsamı 120/2,000 (%6.00); ödeme kapsamı 118/2,000 (%5.90).
- **Otomatik Veri Doğrulama Kontrolleri**: 39/39 kontrol geçti (başarısız: 0).
- **Araştırma Kullanımı ile Üretim Model Eğitimi Ayrımı**: Veri seti keşifsel araştırma ve tarihsel simülasyon analizi için kısıtları belgelenerek kullanılabilir durumdadır (allowed_with_constraints); ancak bağımsız dış doğrulama seti bulunmaması, tarihsel öznitelik anlık görüntülerinin olmaması ve fatura verisinin yalnızca %6.0 kapsamda kalması nedeniyle genel üretim modeli eğitimi için yeterli değildir (blocked).

## 4. Oluşturulan Grafikler Listesi

Tüm grafikler yüksek çözünürlükte (300 DPI) `ml/reports/eda/figures/` dizinine kaydedilmiştir:
1. `01_churn_distribution.png`: Churn ve aktif hesap hacim ve oran dağılımı (Bar & Donut).
2. `02_churn_by_plan.png`: Plan bazında abone sayısı ve churn oranı grafiği.
3. `03_churn_by_segment.png`: Müşteri segmenti bazında hacim ve churn oranı grafiği.
4. `04_churn_by_region.png`: Coğrafi bölgelere ve eksik bölgeye göre churn dağılımı.
5. `05_churn_by_acquisition_channel.png`: Müşteri edinme kanalı bazlı churn oranı analizi.
6. `06_mrr_distribution_by_churn.png`: Churn durumuna göre MRR dağılımı (Boxplot ve KDE Yoğunluk).
7. `07_tenure_distribution_by_churn.png`: Churn süresi ve müşteri kalma süresi analizi (Tenure Days).
8. `08_missing_values_matrix.png`: Tablo sütunları bazında eksik değer oranları grafiği.
9. `09_numeric_distributions.png`: Koltuk sayısı, MRR, liste fiyatı ve ek koltuk dağılımları.
10. `10_monthly_churn_trend.png`: 2023-2025 aylık iptal hacmi (cancellation count / volume) trendi.
11. `11_payment_failures_vs_churn_cohort.png`: 120 abonelik fatura kohortunda ödeme başarısızlıkları ve churn ilişkisi.
12. `12_invoice_coverage_breakdown.png`: Fatura kapsamındaki %6'lık kısıt ve kohort karşılaştırması.
13. `13_numeric_boxplots_iqr.png`: Sayısal değişkenler için IQR sınırları ve aykırı değer sayılarıyla Türkçe kutu grafikleri.
14. `14_pearson_correlation_heatmap.png`: Sayısal özellikler arası Pearson doğrusal korelasyon ısı haritası (Türkçe).
15. `15_spearman_correlation_heatmap.png`: Sayısal özellikler arası Spearman monotonik sıra korelasyon ısı haritası (Türkçe).

> [!NOTE]
> **Aylık İptal Grafiği Notu**: `10_monthly_churn_trend.png` grafiği aylık churn oranını değil, iptal edilen abonelik sayısını (hacmini) göstermektedir. Her ay risk altındaki aktif müşteri tabanı sabit ve net tanımlanmadığından bir oran türetilmemiştir. Mevcut sentetik veride mevsimsellik veya nedensellik hakkında yeterli kanıt bulunmadığından kesin çıkarımlardan kaçınılmalıdır.

## 5. Lisans ve Kaynak Gösterimi

Attribution: Analytics Engineering, "SaaS Subscriptions & Customer Churn Dataset v1.0.0". https://www.analyticsengineering.com/datasets/saas-subscriptions (CC BY 4.0)
# CorpPulse Power BI paneli

Soru: **Ciro büyürken marj neden düşüyor ve nakit nerede takılı?**
Veri sentetiktir. Referans tarihi SQL view'larıyla aynı: 1 Aralık 2026.

## 1. Veriyi al
1. Power BI Desktop > **Veri al > Excel çalışma kitabı** > `CorpPulse_PowerBI_Veri.xlsx`
2. Dört tabloyu (mavi başlıklı tablo simgeli olanları) işaretle > **Yükle**
3. Tablo adlarının sonuna rakam eklendiyse (`FaturaSatirlari4` gibi) sil: `Musteriler`, `Urunler`, `Faturalar`, `FaturaSatirlari`
4. Tablo görünümünde `FaturaTarihi`, `VadeTarihi`, `OdemeTarihi` ve `KayitTarihi` sayı görünüyorsa **Sütun araçları > Veri türü > Tarih** yap
5. **Tasarla > Temayı içeri aktarma** > `CorpPulse_Tema.json`

## 2. Takvim tablosu
**Modelleme > Yeni tablo**, yapıştır:

```dax
Takvim =
ADDCOLUMNS (
    CALENDAR ( DATE ( 2025, 12, 1 ), DATE ( 2026, 11, 30 ) ),
    "Ay", FORMAT ( [Date], "yyyy-MM" )
)
```

## 3. İlişkiler (Model görünümü)
İlk üçü otomatik kurulmuş olabilir. Eksik olanı sütunu sürükleyerek kur. Hepsi 1'e çok, filtre yönü tek.

| 1 tarafı | Çok tarafı |
|---|---|
| Musteriler[MusteriID] | Faturalar[MusteriID] |
| Faturalar[FaturaID] | FaturaSatirlari[FaturaID] |
| Urunler[UrunID] | FaturaSatirlari[UrunID] |
| Takvim[Date] | Faturalar[FaturaTarihi] |

## 4. Ölçüler
`FaturaSatirlari` tablosuna sağ tıkla > **Yeni ölçü**. Her birini ayrı ayrı, bu sırayla ekle.

```dax
Net Ciro = SUMX ( FaturaSatirlari, FaturaSatirlari[Miktar] * FaturaSatirlari[BirimFiyat] * ( 1 - FaturaSatirlari[IndirimOrani] ) )
```
```dax
Net Kar = [Net Ciro] - SUMX ( FaturaSatirlari, FaturaSatirlari[Miktar] * FaturaSatirlari[SatisAniMaliyeti] )
```
```dax
Net Marj = DIVIDE ( [Net Kar], [Net Ciro] )
```
```dax
Gecikmis Alacak = CALCULATE ( [Net Ciro], Faturalar[Durum] = "Overdue" )
```
```dax
Gecikmis Fatura = CALCULATE ( COUNTROWS ( Faturalar ), Faturalar[Durum] = "Overdue" )
```
```dax
Kayip Riski Musteri =
COUNTROWS (
    FILTER (
        Musteriler,
        VAR SonSiparis = CALCULATE ( MAX ( Faturalar[FaturaTarihi] ) )
        RETURN
            Musteriler[Aktif] = 1
                && ( ISBLANK ( SonSiparis ) || DATEDIFF ( SonSiparis, DATE ( 2026, 12, 1 ), DAY ) > 90 )
    )
)
```

`Net Marj` ölçüsünü seçip **Ölçü araçları > %** ile yüzde yap.

## 5. Sayfa düzeni
- **Üst sıra, kart:** Net Ciro, Net Marj, Gecikmis Alacak, Gecikmis Fatura, Kayip Riski Musteri
- **Sol orta, çizgi ve kümelenmiş sütun grafiği:** X = Takvim[Ay], sütun = Net Ciro, çizgi = Net Marj
- **Sol alt, kümelenmiş çubuk:** Y = Urunler[Urun], X = Net Kar
- **Sağ, kümelenmiş çubuk:** Y = Musteriler[Musteri], X = Gecikmis Alacak, filtre: Üst N = 10, değer = Gecikmis Alacak
- **Dilimleyici:** Musteriler[Segment]

Başlıklara sonucu yaz: "Ciro arttı, net marj düştü", "POS donanımı zarar ettiriyor", "Gecikmiş borcu en yüksek 10 müşteri".

## 6. Kontrol
Dilimleyicide seçim yokken şu değerleri görmelisin:

| Ölçü | Değer |
|---|---|
| Net Ciro | 51.377.194 TL |
| Net Marj | %46,2 |
| Gecikmis Alacak | 7.107.346 TL |
| Gecikmis Fatura | 133 |
| Kayip Riski Musteri | 5 |
| POS Terminal Hardware, Net Kar | -219.273 TL |

Tutmuyorsa önce ilişkilere bak. Her ayda aynı ciro çıkıyorsa Takvim ilişkisi eksiktir.

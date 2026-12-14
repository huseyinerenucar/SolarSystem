# Kontrat şartları ve ödeme kuralları (Aşama 5.1–5.2)

Yol haritası 5.1: kısmi teslimler, her miktarın bir kez sayılması, kalan talebi aşan kısmın ödenmemesi. 5.2: hasar oranında kesinti, erken teslim primi, gecikme cezası. Tasarım belgesi §10: aynı 10 tonluk kontrat için iki araç farklı zamanlarda yük getirir, alana ulaşan her miktar bir kez sayılır; hasarlı ve erken teslimde ödeme hasar oranında düşer, erken teslim primi eklenir, kaçan sıvı veya gaz teslim edilen miktardan düşer.

## Dosyalar

Yalnız bunlar: `Assets/Scripts/Contracts/ContractTerms.cs`, `Assets/Tests/EditMode/ContractTermsTests.cs`. `DeliveryContract.cs` ve `Company.cs` değişmez (başka iş onlara dokunuyor).

## İstenen

- Saf C#: `ContractTerms` (gereken miktar kg, birim ödeme ya da toplam ödeme, son tarih, erken prim oranı ve eşiği, gecikme cezası oranı/gün ve tavanı) ve `ContractLedger` (teslim kayıtları).
- `Deliver(string lotId, double quantity, double damageFraction, double lostQuantity, double time)`: aynı `lotId` ikinci kez sayılmaz; talebi aşan miktar kabul edilmez ve ödenmez; kaçan miktar teslimden düşer. Dönen değer: kabul edilen miktar ve bu teslimin ödemesi.
- Para `long` (en küçük birim); yuvarlama kuralı tek yerde, belgelenmiş.
- Tamamlanma ve toplam ödeme; durum dışa alınıp geri yüklenebilir.

## Testler

- §10 senaryoları birebir: iki araç, 6 t + 6 t → 10 t sayılır, 2 t ödenmez; aynı lot iki kez → bir kez.
- %20 hasar → o lotun ödemesi %20 düşer; erken teslim primi; gecikme cezası tavanı.
- Sıvı kaybı teslim edilen miktardan düşer.

## Kapsam dışı

Sahne bileşeni, şirket hesabı, arayüz.

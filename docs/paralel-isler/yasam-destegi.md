# Yaşam desteği çekirdeği (Aşama 6.2)

3.4 (basınçlı giysi) yapıldı: `SuitOxygen`, `SuitedDriver` ve `LifeSupportPoint` aynı klasördedir. Bu paket onları değiştirmez; birimleri (kg, s, W) ve metabolik güce bağlı oksijen hesabını (`SuitOxygen.OxygenPerJoule`) izler.

Yol haritası 6.2 (kabin, oksijen, CO₂ giderimi, su, yiyecek). Tasarım belgesi §9 ve §10: gözetimsiz sefer ileri sarılırken sürücünün oksijeni uyarı eşiğine inince ileri sarma durur ve uyarı gösterilir.

## Dosyalar

Yalnız bunlar: `Assets/Scripts/LifeSupport/` altında yeni dosyalar, `Assets/Tests/EditMode/LifeSupportTests.cs`.

## İstenen

- Saf C# model: tüketilebilir kaynaklar (O₂ kg, su kg, yiyecek kg), CO₂ birikimi ve giderici kapasitesi (kg/gün), kişi başı tüketim (NASA BVAD değerleri: O₂ ~0,82 kg/gün, CO₂ ~1,04 kg/gün, içme+yiyecek suyu ~2,5 kg/gün, kuru yiyecek ~0,6 kg/gün; kaynağı kod yorumuna yaz). Etkinlik çarpanı (dinlenme, sürüş, EVA).
- `Step(double dt)` büyük dt’de de doğru (kaynaklar doğrusal azalır; sıfırda kesilir, aşırı tüketim olmaz).
- `TimeUntil(resource, threshold)`: mevcut tüketimle eşiğe kalan süre (planlayıcı için tahmin). Ölüm koşulu: O₂ biter ya da CO₂ kısmi basıncı sınırı aşar (durum enum’u).
- Saat bağlantısı: `Assets/Scripts/Time/GameClock.cs` içindeki `AddMonitor`/`RemoveMonitor` ile, uyarı eşiği geçilince ileri sarmayı durduran bir monitörü kuran küçük bir yardımcı (`LifeSupportAlarms`). `GameClock` dosyasını değiştirme; nasıl kullanıldığını mevcut testlerden (`Assets/Tests/EditMode`) öğren.
- Durum dışa alınıp geri yüklenebilir olmalı (kayda bağlama sonra).

## Testler

- Bir kişi, 1 gün: tüketim değerleri tam.
- 10 gün tek adım ile 864 000 adım aynı sonuç (göreli 1e-9).
- `TimeUntil` doğru; kaynak bitince durum `Dead`/`Critical` ve değerler negatif olmaz.
- Saat ileri sararken O₂ eşiği geçilince `GameClock` ileri sarmayı durdurur (monitör testi).

## Kapsam dışı

Isı ve kabin sıcaklığı (ısı çekirdeğine sonra bağlanır), arayüz, sahne, ölümün itibar sonuçları.

# Yüzeyde güneş açısı ve gün (Aşama 6.5)

Yol haritası Aşama 6.5: N-cisim simülasyonundan yüzeydeki güneş açısı ve gece. Tasarım belgesi §10: Ay’ın yakın yüzündeki üsten Dünya gökte yerinde kalır, gündüz yaklaşık 2 gün sürer (oyun ölçeğinde).

## Dosyalar

Yalnız bunlar: `Assets/Scripts/Lighting/SolarGeometry.cs`, `Assets/Tests/EditMode/SolarGeometryTests.cs`.

## İstenen

- Saf statik C# (`Vector3D`, `QuaternionD` kullan; `Assets/Scripts/Math`). Girdi: cismin merkezi, cismin dönüşü (cisim eksenlerinden dünyaya), Güneş’in konumu, yüzey noktası enlem/boylam (derece). Enlem/boylamın cisim eksenlerindeki tanımı `MoonSurface.Drop` ile aynı olmalı: `Assets/Scripts/Terrain/MoonSurface.cs` dosyasını oku ve aynı dönüşümü kullan (gerekirse oradaki dönüşümü kopyalama, ortak bir yardımcıyı yalnız bu yeni dosyada tanımla ve nasıl paylaşılabileceğini raporda yaz).
- Çıktılar: güneş yükseklik açısı ve azimutu (derece, kuzeyden doğuya), gündüz mü, Güneş diskinin ufuk üstündeki kesri (disk yarıçapı açısal olarak verilir).
- `SolarDayLength(...)`: cismin dönüş hızı ve Güneş’e göre yörünge hareketinden ortalama güneş günü (sinodik dönem).

## Testler

- Ekvator, öğle noktası: yükseklik 90°. Gece yarısı noktası: −90°. Kutup: ~0° (eksen eğikliği 0 iken).
- Kilitli Ay (dönüş = yörünge hızı): güneş günü sinodik aya eşit (Güneş’e göre yörünge açısal hızı ile).
- Disk kesri ufukta 0,5, tamamen altında 0, tamamen üstünde 1.

## Kapsam dışı

Işık bileşenlerini değiştirmek, sahne, gölgelendirici.

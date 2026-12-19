# Transfer pencereleri (Aşama 12.1)

Yol haritası 12.1: transfer pencerelerinin N-cisim simülasyonundan hesaplanması; 12.4: 30 dakikalık Dünya günü. Simülasyon `Assets/Scripts/NBodySimulation.cs` (Velocity Verlet, `double`), durum `CelestialBody` içinde `Vector3D`.

## Dosyalar

Yalnız bunlar: `Assets/Scripts/Orbits/Transfer/*.cs`, `Assets/Tests/EditMode/TransferTests.cs`. Mevcut simülasyon dosyaları değişmez.

## İstenen

- Lambert çözücü (Izzo 2015 ya da evrensel değişkenler), `double`, tek ve çok devirli, kısa/uzun yol. Saf C#.
- Kepler yayılımı (iki cisim, evrensel değişkenler) testler ve ilk tahmin için.
- Pencere tarayıcı: kalkış ve varış cisimleri için `Func<double, (Vector3D r, Vector3D v)>` efemeris temsilcileri alır (sahnedeki N-cisim durumundan ya da önceden kaydedilmiş tablodan beslenecek), kalkış zamanı × uçuş süresi ızgarasında Δv (kalkış + varış) üretir, en iyi pencereleri döndürür. İş parçacığına uygun, sahneye dokunmaz.
- Merkezi cismin μ değeri parametre; oyunun ölçeği (1:48) değerleri çağıran taraftan gelir.

## Testler

- Lambert: Vallado/Curtis ders kitabı örnekleri (ör. Curtis Örnek 5.2) 1e-6 göreli.
- Kepler yayılımı ileri ve geri birim dönüşü; dairesel yörüngede periyot.
- Basit iki dairesel yörünge arasında tarayıcının Hohmann Δv’sini ve faz açısını bulması.

## Kapsam dışı

Roket, sahne, arayüz, yörünge çizimi.

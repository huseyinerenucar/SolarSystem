# Kaya alanı: kare maliyeti, belirme ve çarpışma (inceleme 2026-12-18)

Bağlam: `CLAUDE.md` içindeki “Moon rocks” ve “Terrain” paragrafları, yol haritasının “Ay kayaları” bölümü. `RockField` (sahnede “Moon Rocks”) kayaları kameranın çevresinde küp-küre hücreleri halinde üretir ve `Graphics.RenderMeshInstanced` ile çizer. Dağılım `RockDistribution` içindedir ve deterministiktir (aynı hücre aynı kayalar); bu değişmez.

## Dosyalar

Yalnız bunlar: `Assets/Scripts/Rocks/RockField.cs`, `Assets/Scripts/Rocks/RockFieldSettings.cs`, `Assets/Scripts/Rocks/` altında yeni dosyalar (ör. `RockSelection.cs`, `RockColliders.cs`), testler: `Assets/Tests/EditMode/` altında yeni dosya(lar). `RockDistribution.cs`’ye yalnız çarpışma için gereken salt okunur bir yardımcı eklenebilir; ürettiği kayalar bit bit aynı kalmalı (mevcut testleri geçer).

Dokunma: gölgelendiriciler (`LunarRock.shader` dahil), `Assets/Scripts/Terrain/*`, `Assets/Scripts/Vehicles/*`, `Assets/Scripts/Frames/*`, `RockFieldSettings` asset’i ve sahne (yeni alanların kod içi varsayılanı doğru olmalı; asset’e yazılacak değer varsa raporda söyle).

## İstenen

1. **Kare başına seçim.** Şimdi her kare, görünür her hücrenin her kayası için yönetilen kodda uzaklık, LOD, `Matrix4x4.TRS`, matris çarpımı ve `List.Add` çalışıyor; partilerin hepsi tek birleşik `worldBounds` ile çiziliyor.
   - Kaya başına seçim ve matris kurulumu Burst işine taşınsın (hücre verisi `NativeArray`; yerel matris hücre üretilirken bir kez hesaplanıp saklanabilir, kare başına yalnız seçim ve `localToWorld` kalır). İş aynı karede tamamlanabilir; amaç yönetilen döngüyü kaldırmaktır.
   - Kamera, gövde dönüşümü, Güneş yönü ve yüklü hücre kümesi değişmediyse partiler yeniden kurulmasın.
   - Çizim sınırları parti başına (ya da hücre grubu başına) hesaplansın ki gölge basamakları ve kamera ayıklayabilsin.
   - Kare başına yönetilen ayırma olmamalı (listeler ve diziler yeniden kullanılır).
   - Görünen sonuç aynı kalır: aynı kayalar, aynı LOD ve gölge kuralları (2. maddenin sönümü dışında).
2. **Belirme.** Kayalar `viewDistancePerDiameter` (300 çap) sınırında birden beliriyor. Sınırın son bölümünde (ör. son %15’i, ayarlanabilir) kaya ölçeği 0’dan 1’e yumuşakça büyüsün; ölçek yalnız çizim matrisine uygulanır (çarpışma ve `QueryRocks` etkilenmez), kaya zemine oturduğu noktadan büyür (yere gömülü kalan taban sabit). Gölgelendirici değişmez.
3. **Üretim.** Hücre üretimi ana iş parçacığında kare başına 4 ms’ye kadar harcıyor (`RockFieldSettings`). Kaya yerleşiminin `TerrainGroundQuery` çağrıları dahil bir işe taşınması mümkünse taşı (sonuç bit bit aynı kalmalı); `TerrainGroundQuery` iş içinden güvenle çağrılamıyorsa dokunma ve nedenini raporda yaz.
4. **Çarpışma.** Kayaların çarpışması yok; `QueryRocks` hiçbir yerden çağrılmıyor ve araçlar blokların içinden geçiyor.
   - Yeni bir bileşen (`RockColliders`), izlenen her araç gövdesinin çevresindeki (ör. 30 m + kaya yarıçapı) ve çapı bir eşiğin (varsayılan 0,3 m, ayarlanabilir) üstündeki kayalar için havuzdan çarpıştırıcı sağlar ve uzaklaşınca geri alır. Araç listesi için `DriveStation.All` ve/veya terrain akıtıcısının izlediği gövdeler kullanılabilir; `Assets/Scripts/Vehicles` ve `Terrain` dosyalarını değiştirmeden.
   - Çarpıştırıcı biçimi: kaya varyantının LOD2 ağından `MeshCollider` (convex) tercih edilir; ağ okunamıyorsa kayanın ölçülerine oturan kutu ya da küre. Kaya zemine pinlenir: `CLAUDE.md` “Pin colliders on a body’s surface with `SurfaceAnchor`” kuralı; çarpıştırıcılar Ay gövdesinin çocuğu yapılmaz.
   - Araç bir fizik adasındaysa (`PhysicsIsland`) çarpıştırıcılar o adanın sahnesinde ve çerçevesinde olmalı (`PhysicsIsland.FrameOf`/`PhysicsOf`); ilk sürümde yalnız ana sahnedeki araçları kapsamak kabul edilir, sınır raporda yazılır.
   - Hücre henüz yüklenmemişse (kamera uzakta, araç adada) kayalar `RockDistribution`’dan doğrudan üretilebilmeli: çarpışma kameraya bağlı olmamalı. Çizilen kaya ile çarpışan kaya aynı konum, dönüş ve ölçekte olmalı.
   - Tekerlek modeli (`SuspensionVehicle`) zemini küre taramasıyla bulur ve varsayılan toprağı kullanır; kayaya `GroundSurface` ile sert zemin (`Soil.Hard`) verilebiliyorsa ver (`Assets/Scripts/Vehicles`’ı değiştirmeden).
   - Kayıt: kayalar deterministik olduğu için kaydedilmez; yüklemeden sonra çarpıştırıcılar yeniden kurulur. Çarpıştırıcı nesneleri `SaveId` taşımaz.
   - Adım kapısı: araç, çevresindeki kaya çarpıştırıcıları hazır olmadan kayaların içine girmemeli. Çarpıştırıcılar eşzamanlı kuruluyorsa kapı gerekmez; değilse `SimulationLoop.IStepGate` kullan.

## Testler

EditMode (saf kısımlar): seçim işi eski yönetilen döngüyle aynı kaya kümesini, LOD’u ve gölge sınıfını verir (döngünün bir kopyası testte referans olarak durabilir); sönüm ölçeği sınırda 0, bandın başında 1, monoton; çarpışma için seçilen kaya kümesi `QueryRocks`/`RockDistribution` ile tutarlı ve çap eşiğine uyar; kare başına seçimde ayırma yok (`GC.GetAllocatedBytesForCurrentThread` ile kaba denetim, ısınmadan sonra).

PlayMode testi yazabilirsen (`Assets/Tests/PlayMode/RockCollisionTests.cs`; burada çalıştıramazsın): küçük bir test Ay’ında bir kayanın üstüne bırakılan gövde kayanın üstünde durur, kaya yokken zemine iner. Kurulum için `SurfaceDropTests`’i izle.

## Rapor

Sahnede ya da asset’te yapılması gerekenleri (bileşeni “Moon Rocks” nesnesine eklemek, yeni ayar değerleri) açıkça say. Ölçemediğin her şeyi (kare süresi, çöp, görsel sonuç) “ölçülmedi” diye yaz.

## Kapsam dışı

Kaya gölgelendiricisi ve dither geçişi, yol bulma, kaya hasarı, 25,6 m’den büyük bloklar, `RockDistribution` dağılım değişiklikleri.

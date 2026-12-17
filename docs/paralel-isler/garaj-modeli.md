# Garaj editörünün saf modeli (Aşama 4.2)

4.1 (parça stoğu) yapıldı. Araç tasarımı `Assets/Scripts/Parts/VehicleDesign.cs` içindedir: parçalar 0,125 m’lik ızgarada (`PartDefinition.GridSnap`), `PlacedPart.turns` çeyrek dönüşlerle (`Quaternion.Euler(turns * 90)`), bağlantı karşılıklı bakan ve çakışan bağlantı noktalarıyla (`Attached`, `Compatible`, `PartDefinition.CoincidentDistance`), `Validate()` hataları liste olarak döner. Parçalar `Assets/Scripts/Editor/PartCatalogueBuilder.cs` içinde tanımlıdır (kirişler, platform, batarya, iki tekerlek, koltuk, kamera, alıcı, direk; başlangıç araçları `Chassis`). Bu paket garaj ekranının arkasındaki, Unity sahnesine dokunmayan modeli yazar; ekran, montaj süresi ve kayıt başka bir pakettedir.

Hareketli parçalar kapsam dışıdır (Aşama 1.9 yapılmadı; `Validate` onları zaten reddeder).

## Dosyalar

Yalnız bunlar: `Assets/Scripts/Parts/` altında yeni dosyalar (`CubeRotations.cs`, `GarageDraft.cs`, `SubAssembly.cs`, gerekirse başka küçük yardımcılar), `Assets/Scripts/Parts/VehicleDesign.cs` (yalnız aşağıdaki bağlantı denetimi değişikliği), `Assets/Tests/EditMode/GarageDraftTests.cs`. Başka dosyayı değiştirme; özellikle `Assets/Scripts/Vehicles`, `Assets/Scripts/Stock`, sahne ve asset’ler başka bir paketin.

## İstenen

1. **`CubeRotations` (statik).** Küpün 24 yönelimi. Her yönelimin kanonik `Vector3Int turns` değeri (her bileşen 0–3, aynı dönüşü veren `turns` değerleri için tek bir temsilci; `Quaternion.Euler(turns * 90)` ile aynı dönüş). `Canonical(Vector3Int turns)`, `Turn(Vector3Int turns, Vector3Int axis, int quarterTurns)`: aracın eksenlerinde (dünya ekseninde değil, aracın x/y/z’sinde) bir çeyrek dönüş uygular ve kanonik sonucu verir; gimbal kilidi olmadan (tamsayı matrislerle çalış, açı toplamayla değil). `Mirror(...)` için gereken yardımcılar.
2. **`GarageDraft`.** Bir `PartCatalogue` ve bir `VehicleDesign` ile başlar, üzerinde düzenlenen taslağı tutar (`Design`, her zaman yeni bir kopya verir). Taslak geçici olarak geçersiz olabilir (bağlantısız parça, çakışma); `Errors` her değişiklikten sonra `Validate` sonucunu verir.
   - `Place(PlacedPart)`, `Remove(int index)`, `Move(int index, Vector3Int cell, Vector3Int turns)`; `Undo()`/`Redo()` (her biri bir adım; yeni değişiklik redo’yu siler). Parça sırası korunur: kaldırılan parçanın yerini kimse almaz, yeni parça sona eklenir, taşınan parça sırasını korur (tekerlek numaraları sıraya bağlıdır).
   - **Seçme:** `Pick(Ray rayInVehicleAxes, out int index, out Vector3 point, out Vector3 normal)`: aracın eksenlerinde verilen ışının çarptığı ilk parçayı bulur; parça kutuları `PartShape.Bounds` (görünür şekiller, collider olmayanlar dahil) ve tekerlekler için `WheelSpec.Travel` (lastik ayrı çizildiği için). Saf matematik (ışın–eksene hizalı kutu), PhysX yok. `normal` çarpılan yüzün dış normali (eksene hizalı).
   - **Yakalama:** `Snap(string part, Vector3Int turns, int hitIndex, Vector3 hitPoint, out PlacedPart placed)`: yeni parçanın (verilen yönelimde) boşta bir bağlantı noktasının, çarpılan parçanın boşta ve uyumlu bir bağlantı noktasıyla karşılıklı bakıp çakıştığı ızgara hücrelerini arar; isabet noktasına en yakını seçer. Yalnız çarpılan parçanın noktaları aday olur (ekranda hayalet parçanın aracın öbür ucuna zıplamaması için). Hücre `GridSnap` katıdır; yuvarlamadan sonra kalan fark `CoincidentDistance`’tan büyükse aday sayılmaz (`snapToGrid == false` noktalar için). “Boşta” = başka bir parçanın noktasıyla eşleşmemiş.
   - **Aynalama:** `Mirror(PlacedPart p, out PlacedPart mirrored)`: aracın x = 0 düzlemine göre aynadaki karşılığını bulur. 24 yönelim içinde, parçanın yerel x’e göre yansıtılmış hâliyle örtüşeni arar; karşılaştırılacaklar: bütün şekil kutuları (collider olsun olmasın), bağlantı noktaları (konum, normal, tür), `clearance`, `cargoSpace`, `functionPoint`, ağırlık merkezi, tekerlekte `wheel.mount` ve `Travel`. Hiçbiri uymuyorsa (kiral parça) false. Birden fazla uyuyorsa yukarısını ve ileri yönünü koruyan, sonra en küçük kanonik `turns`. Parça x = 0 üzerindeyse ve aynası kendisiyse false değil, kendisi döner. `PlaceMirrored(PlacedPart)`: parçayı ve aynasını tek adımda (tek undo) koyar; ayna kendisiyle aynıysa veya parçanın rolü tek olmalıysa (koltuk, kamera, alıcı) yalnız bir tane.
   - **Alt montaj:** `SubAssembly` (ad, parçalar; hücreler bir referans hücresine göre). `Capture(name, IEnumerable<int> indices)` taslaktan alır. `SnapSubAssembly(SubAssembly, Vector3Int turns, int hitIndex, Vector3 hitPoint, out List<PlacedPart>)`: alt montajın kendi içinde eşleşmemiş dış noktaları için `Snap` ile aynı kural; bütün parçalar birlikte döner. `PlaceAll(List<PlacedPart>)` tek undo adımı. `SubAssembly` için `Write(SaveWriter)`/`Read(SaveReader)` (`Assets/Scripts/Save` içindeki `SaveWriter`/`SaveReader`; okurken bozuk veri `InvalidDataException`).
   - Bağlantı noktasının kullanılıp kullanılmadığını ve çakışmaları hesaplamak için `VehicleDesign`’daki kuralları kullan (aynı toleranslar); kodu çoğaltmak yerine gerekirse `VehicleDesign`’da public/internal yardımcı aç.
3. **`VehicleDesign.CheckConnections`.** Şimdi arama `parts[0]`’dan başlar; ilk parça kopunca aracın geri kalanı “bağlı değil” görünür. En büyük bağlı grubu (parça sayısı; eşitse ilk parçayı içeren) esas al ve ondan kopuk parçaları raporla. Mesaj biçimi aynı kalsın.

Kod ve yorumlar İngilizce, açık düzyazı; mevcut dosyaların üslubunu izle (XML yorumları, `var`, kısa yöntemler). Unity API’si yalnız `Vector3`, `Bounds`, `Ray`, `Quaternion` gibi değer türleri için; MonoBehaviour yok.

## Testler (`GarageDraftTests`, EditMode)

Katalog için `PartCatalogue.Main` kullan (mevcut EditMode testleri, ör. `VehicleDesignTests`, nasıl kullandığını gösterir).
- `CubeRotations`: 24 farklı dönüş; her `turns` (0–3)³ için `Canonical` aynı dönüşü verir; `Turn` dört kez aynı eksende uygulanınca başa döner; x etrafında 90° sonra y etrafında 90° gimbal kilidi olmadan doğru.
- Başlangıç aracından sağ tekerleği kaldır: `Errors` boş değil (tekerlek sayısı/ağırlık merkezi); `Undo` sonrası tasarım başlangıçla `SameParts`; `Redo` yeniden kaldırır.
- Sağ ön tekerlek kaldırıldıktan sonra tekerleğin lastiğine bakan ışınla `Pick`, sol ön tekerleği bulur (lastik kutusu); kirişin üstüne inen ışın kirişi ve +y normalini verir.
- `Snap`: sağ ön tekerlek kaldırılıp yerine `Snap` ile aynı yönelimde konduğunda hücre ve dönüş başlangıçtakiyle aynı ve taslak geçerli.
- `Mirror`: başlangıç aracının sağ tekerleklerinin aynası sol tekerleklerin `cell`/dönüşünü verir (`starter-manned` içinde `(-6,0,10)` dönüş `(0,2,0)`); x = 0’daki çapraz kirişin aynası kendisi; kamera ve koltuk ayna yerleştirmede tek kalır.
- Alt montaj: başlangıç aracının bir tekerleğini alt montaj olarak al, kaldır, aynı yere `SnapSubAssembly` ile koy, geçerli; yaz–oku bayt bayt aynı.
- `CheckConnections`: `parts[0]` (bir kiriş) kaldırılmış taslakta yalnız gerçekten kopan parçalar raporlanır.
- Bütün yeni kodun bir oturumu 100 parça için 1 ms’den kısa sürer (`Pick` + `Snap`; kaba bir zaman sınırı yeterli).

## Kapsam dışı

Arayüz, kamera, hayalet çizimi, montaj süresi, stok ve kayıt bağlantısı, hareketli parçalar, yeni parça tanımları.

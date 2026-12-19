# Takip kamerasının nesnelerden kaçınması (inceleme 2026-12-18)

Bağlam: `CLAUDE.md` içindeki “Driving” paragrafı. `VehicleCamera` aracı dışarıdan izler; `Boom` kameranın ne kadar geriye gidebileceğini yalnız yükseklik alanına bakarak bulur (`station.surface.Altitude`). Üste Rover 1’e bağlanınca kamera komşu nesnenin (öbür araç, üs direği, depo kulübesi) içine giriyor ve ekranı düz yüzeyler kaplıyor; yeni oyunun ilk görüntüsü de bu yoldan geliyor (`PlayerFleet.startCameraAtBase`).

## Dosyalar

Yalnız `Assets/Scripts/Driving/VehicleCamera.cs` ve yeni test dosyası `Assets/Tests/PlayMode/VehicleCameraTests.cs`.

Dokunma: `PlayerDriver.cs`, `Garage.cs`, `PlayerFleet.cs`, `DriveStation.cs`, sahne ve asset’ler.

## İstenen

1. Dış görünümde kamera kolu, zemine ek olarak sahnedeki çarpıştırıcılara da bakar: pivot noktasından geriye doğru bir küre taraması (yarıçap yakın düzlemi örtecek kadar, ör. 0,3 m, ayarlanabilir) ilk isabette kolu kısaltır. İzlenen aracın kendi çarpıştırıcıları (kökündeki gövdeye bağlı olanlar) ve tetikleyiciler sayılmaz.
2. Tarama aracın bulunduğu fizik sahnesinde yapılır: `CLAUDE.md` kuralı “Code that … casts against PhysX must ask for its scene’s (`PhysicsIsland.PhysicsOf`), not `Physics.*`”. Kamera aracı ana sahneye getiriyor olsa da doğru sahneyi sor.
3. Kol kısalırken ve uzarken sıçrama olmaz: kısalma anında, uzama yumuşak (ör. üstel, yarım saniyelik zaman sabiti; oyun saatine değil gerçek zamana bağlı, çünkü kamera duraklatılmış oyunda da çalışır). Mevcut zemin kuralı (`groundClearance`) aynen kalır; sonuç ikisinin küçüğüdür.
4. Garaj görünümü (`Showroom`) ve araç üstü kamera (`camera mount`) davranışı değişmez; garajda kol kısalması istenmiyorsa (parça eklerken kamera titrememeli) yalnız izlenen aracın dışındaki nesneler sayıldığı için sorun çıkmamalı, yine de denetle.
5. Kare başına yönetilen ayırma olmaz (`SphereCastNonAlloc` ya da `PhysicsScene.SphereCast` ile sabit tampon).

## Testler

`VehicleCameraTests` (PlayMode; burada çalıştıramazsın, derlenmesi yeter; kurulum için `DrivingTests`’in küçük test dünyasını izle ama o fikstüre ekleme, kendi küçük kurulumunu yap): aracın arkasına, kolun yolu üstüne bir kutu çarpıştırıcı konunca kamera kutunun önünde kalır (kamera konumu kutunun sınırları içinde değil ve pivot ile kutu arasında); kutu kaldırılınca kol tam uzunluğa döner; aracın kendi çarpıştırıcıları kolu kısaltmaz.

## Kapsam dışı

Yakın düzlem kırpma sönümü, kamera sarsıntısı, serbest kamera, garaj kamerası değişiklikleri.

# Başarısız yüklemenin geri alınması (inceleme 2026-12-18)

Bağlam: `CLAUDE.md` içindeki “Save and contracts” paragrafı ve yol haritasının 1.5 ve 2.4 maddeleri. `GameSave.Restore` kaydı önce ayrıştırır ve doğrular (`Parse`), sonra uygular. Uygulama sırasında spawn edilmiş varlıklar yok edilir ve fabrikalardan yeniden kurulur; bileşenlerin `ReadState` çağrıları bundan sonra çalışır ve istisna atabilir (`InvalidDataException`: `Cargo.Read`, `PartStock.ReadState`, `AssemblyJob.Read`, `RouteDriver.ReadState`; `InvalidOperationException`: `SuspensionVehicle.ReadState`, `PartTrade.Adopt`). Ön denetim (`SaveRegistry.TryGetCheck`) yalnız `VehicleAssembly` için var. Sonuç: bozuk ya da uyumsuz bir kayıtta `SaveController` “Load failed” yazar ama dünya yarı yüklenmiş kalır; `Loaded` olayı, referans ataması ve `loop.ResetAfterLoad()` atlanır.

## Dosyalar

Yalnız bunlar: `Assets/Scripts/Save/GameSave.cs`, `Assets/Scripts/Save/SaveController.cs`, `Assets/Scripts/Driving/PlayerDriver.cs` (yalnız `OnLoaded`), yeni test dosyası `Assets/Tests/PlayMode/SaveRollbackTests.cs` (gerekirse `Assets/Tests/EditMode` altında yeni bir dosya).

Dokunma: `Assets/Scripts/Cargo/*`, `Assets/Scripts/Contracts/*`, `Assets/Scripts/Stock/*`, `SuspensionVehicle.cs`, `VehicleAssembly.cs`, `SaveId.cs` içindeki mevcut ön denetim (kalır), kayıt biçimi (`GameSave.Version` 6 kalır; hiçbir blok değişmez), sahne ve asset’ler.

## İstenen

1. **Geri alma.** `Restore` yıkıcı aşamaya girmeden önce o anki oyunu bellekte yakalar (`Capture`; sabit `savedUtc` gerekmez). Uygulama aşamasında herhangi bir istisna çıkarsa bu anlık görüntü geri yüklenir ve özgün istisna, kaydın uygulanamadığını ve önceki durumun geri getirildiğini söyleyen bir `InvalidDataException` içinde (iç istisna olarak) yeniden atılır. Geri yükleme de başarısız olursa bu ayrıca ve açıkça bildirilir (iki hata da görünür); sessizce yutma. Geri alma yolu yinelenmez (geri yükleme kendi içinde yeni bir geri almayı tetiklemez).
   - Yakalama maliyeti: `SaveBudget` 16 araçta kayıt süresini ölçüyor; yükleme başına bir ek yakalama kabul edilir. Yakalama, `Parse` başarıyla bittikten sonra yapılmalı (bozuk dosyada boşuna yakalama olmasın).
   - `Capture`’ın çağrılabildiği koşullar (adımlar arası, hazır olma) `Restore` için zaten geçerli olmalı; değilse nedenini raporda yaz.
2. **`Loaded` dinleyicileri.** `Loaded?.Invoke(loop)` içindeki bir istisna da 1. maddenin yoluna girer (geri alınır). Dinleyicilerin sırasını değiştirme.
3. **Spawn edilmiş varlıkta daha yeni bileşen sürümü.** Şimdi yalnız uyarıyla atlanıyor (`Restore` içinde `version > StateVersion`): durum sessizce eksik kalır. Bu da uygulama hatası sayılmalı (istisna → geri alma). Yerleştirilmiş varlıklar için `CheckStateVersions` zaten `Parse`’ta reddediyor; o davranış değişmez. “Bileşen artık yok” uyarısı (anahtar bulunamadı) olduğu gibi kalır.
4. **`SaveController`.** `QuickLoad` bütün yükleme hatalarını yakalayıp bildirir: geri alındıysa “Load failed: … (game unchanged)”, geri alma da başarısızsa bunu ayrı ve açık söyler. XML yorumundaki “a save that does not validate leaves the game and the files unchanged” cümlesi artık uygulama hataları için de doğru olmalı.
5. **Kinematik kamera.** Garaj açıkken (kamera araca bağlıyken) alınan kayıt, serbest kameradayken yüklenince kamera gövdesi kinematik kalır: `VehicleCamera.Attach` gövdeyi kinematik yapar, `GameSave` bayrağı kaydeder ve geri kurar, `PlayerDriver.OnLoaded` yalnız `Attached` ise `Release` çağırır. `OnLoaded` sonunda kamera bir araca bağlı değilse gövde kinematik olmamalı. `VehicleCamera.cs`’ye dokunma (başka paketin); gereken şey orada public değilse `PlayerDriver` içinde çöz.

## Testler

`SaveRollbackTests` (PlayMode; burada çalıştıramazsın, derlenmesi yeter; kurulum için `SaveLoadTests` ve `SaveStateTests`’i izle, küçük bir test dünyası kur, gerçek sahneyi yükleme):

- `ReadState`’i istisna atan bir test bileşeni taşıyan spawn edilmiş varlıkla alınmış kayıt: `Restore` istisna atar; sonrasında oyunun yakalanan durumu yüklemeden önceki yakalamayla bayt bayt aynıdır (sabit `savedUtc`), spawn edilmiş varlıklar yerindedir, saat ve döngü çalışır.
- `Loaded` dinleyicisi istisna atınca aynı sonuç.
- Daha yeni sürümlü spawn edilmiş bileşen durumu: reddedilir ve geri alınır.
- Geçerli kayıt eskisi gibi yüklenir (mevcut testler bunu zaten kapsıyorsa yenisini ekleme).

## Kapsam dışı

Her `ISaveable` için ayrı ön denetim, kayıt anahtarlarının değiştirilmesi, arazi sürümünün kayda yazılması, `Loaded` sırasının açık listeye çevrilmesi, kayıt yuvası arayüzü (bunlar yol haritasında 5.4’e bağlı).

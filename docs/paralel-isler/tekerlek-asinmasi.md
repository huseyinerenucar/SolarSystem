# Tekerlek aşınması ve garajda yenileme (Aşama 4.3)

Aşama 4.3’ün (katı yük; regolit tozunun aşındırması) tekerlek kısmı. Saf model hazır: `Assets/Scripts/Vehicles/WheelWear.cs` (`Add`, `Grip`, `Carry`, `LifeDistance`, `LifeSlipWork`, `ScrapAt`). Bu paket onu araca, tadilata, garaja ve kayda bağlar. Yükle ilgili kısım (kopan yük, hasar, teslim) başka bir pakette, aynı anda yazılıyor.

Önce oku: `CLAUDE.md` (Architecture: Vehicles, Part stock and trade, Garage, Save and contracts), `Assets/Scripts/Vehicles/SuspensionVehicle.cs`, `VehicleAssembly.cs`, `Assets/Scripts/Stock/` (`RefitBill`, `AssemblyJob`, `PartTrade`, `PartStock`), `Assets/Scripts/Garage/Garage.cs`, `Assets/Scripts/UI Scripts/GarageView.cs`.

## Dosyalar

Yalnız bunlar: `Assets/Scripts/Vehicles/SuspensionVehicle.cs`, `Assets/Scripts/Vehicles/VehicleAssembly.cs`, `Assets/Scripts/Vehicles/WheelWear.cs` (gerekirse küçük ek), `Assets/Scripts/Stock/*` (`RefitBill`, `AssemblyJob`, `PartTrade`, `PartStock`), `Assets/Scripts/Garage/Garage.cs`, `Assets/Scripts/UI Scripts/GarageView.cs`, gerekiyorsa `Assets/UI/UIDocument_Main.uxml` (yalnız garaj paneline bir satır), `README.md` (yalnız yeni tuş), yeni `Assets/Tests/EditMode/WheelWearTests.cs`, yeni `Assets/Tests/PlayMode/WheelWearPlayTests.cs`.

Dokunma: `Assets/Scripts/Cargo/*`, `Assets/Scripts/Contracts/*`, `Assets/Scripts/Driving/*`, `ContractView.cs`, `Assets/Tests/PlayMode/CargoTests.cs`, `docs/yol-haritasi.md`, `CLAUDE.md`, sahne ve asset dosyaları. `VehicleAssembly` içinde yük yöntemlerine (`TryPlaceCargo`, `TieDownAt`, `ReweighInMotion`) dokunma.

## İstenen

1. **Tekerlek başına aşınma.** `SuspensionVehicle.Wheel.Wear` (0–1, `internal set`; testler için `public void SetWear(int wheel, float wear)`). `SolveTyres` sonunda, yerdeki her tekerlek için ve yalnız gevşek zeminde (`Soil`’un sert zemin/regolit ayrımına bak; sert zeminde aşınma yok):
   - yuvarlanma mesafesi `|GroundSpeed| · dt`;
   - kayma işi: boyuna `|jForward / dt · (Spin · r − u)| · dt` ve yanal `|jSide / dt · v_side| · dt` (çözülen adımın başındaki hızlarla; işaretlere değil büyüklüğe bak, negatif iş olmaz);
   - `w.Wear = WheelWear.Add(w.Wear, distance, slipWork)`.
   - Çekiş sınırı: `w.TractionLimit = traction * WheelWear.Grip(w.Wear)`.
   Uyuyan ya da kinematik araçta hiçbir şey değişmez. Aşınma sıfırken sonuçlar bit bit eskisiyle aynı kalmalı (`Grip(0) == 1f` çarpımı zararsızdır; başka hesap sırası değiştirme).
2. **Kayıt.** `SuspensionVehicle.StateVersion` 3: tekerlek başına `Wear` en sona yazılır; 1 ve 2 sürümleri okunmaya devam eder (aşınma 0).
3. **Tadilatta aşınma korunur.** `VehicleAssembly.Build` tekerlekleri yeniden kurar; `Refit` öncesi tekerlek aşınmalarını tasarım parça sırasına göre al, `WheelWear.Carry(eski, aşınma, yeni, isWheel, out scrapped)` ile taşı, yeni tekerleklere yaz. Yardımcılar: `public float[] WheelWearByPart()` (tasarımdaki her parça için; tekerlek olmayanlar 0) ve `public float WearOf(int partIndex)`. Yüklemede (`ReadState`) tasarım yeniden kurulursa aşınma zaten `SuspensionVehicle` bloğundan gelir; sıra bozulmasın.
4. **Hurda.** Tadilat bitince (`PartTrade.FinishAssemblies` → `VehicleAssembly.Refit`) sökülen ve `scrapped` içinde sayılan tekerlekler atölyeye geri dönmez (defterden düşer); bildirimi (“1 worn wheel scrapped”) `TimeControl.Notify` ya da mevcut iş bildirimi yoluyla ver. `RefitBill`’in garajda gösterdiği “geri verilecek” listesi de hurdaları düşmeli. İptalde hiçbir şey hurdaya çıkmaz.
5. **Yenileme işi.** `PartTrade.StartRenewal(VehicleAssembly)`: aşınması `WheelWear.ScrapAt` ve üstü olan her tekerlek için atölyede aynı parçadan bir yeni tekerlek ister (eksikse hiçbir şey değişmeden reddeder ve eksikleri söyler); parçalar işin stok yerine ayrılır, araç kilitlenir, süre `AssemblyLabour` ile (her tekerlek sökme + takma). Bitince o tekerleklerin aşınması 0 olur, eskileri hurdadır. Tasarım değişmez, bu yüzden mevcut “aynı tasarım reddedilir” kuralına takılmamalı. İptal parçaları geri verir. `AssemblyJob` bunu kaydeder; `PartStock` durum sürümü 3, sürüm 2 okunur.
6. **Garaj.** `N` tuşu yenileme işini başlatır (`Garage`); `GarageView` her tekerleğin aşınmasını yüzde olarak ve hurda sınırını geçenleri işaretli gösterir, yenilemenin ne isteyeceğini (kaç tekerlek, süre) yazar. Mevcut üsluba uy (element adlarıyla bağlama, `PointerOverride` testleri bozulmasın).

Kod ve yorumlar İngilizce düzyazı; mevcut dosyaların üslubu (XML yorumları, kısa yöntemler). `FixedUpdate` yok. Fizik değişiklikleri adımlar arasında (`LateUpdate`), olay geri çağrısında değil. Yeni `.cs` dosyalarına `.meta` yazma; Unity üretir.

## Testler

- `WheelWearTests` (EditMode): `Add` iki katkıyı toplar ve 1’de kırpar; `Grip` 1’den `WornGrip`’e doğrusal; `Carry`: yerinde kalan tekerlek aşınmasını korur, yeri değişen aynı tür tekerlek aşınmasını taşır (tadilat bedava tamir değildir), eklenen tekerlek yenidir, sökülen ve `ScrapAt` üstü tekerlek hurdaya sayılır, altındaki sayılmaz. Katalog için `PartCatalogue.Main` ve başlangıç tasarımları (`GarageDraftTests` nasıl kullandığına bak).
- `WheelWearPlayTests` (PlayMode, `public partial class DrivingTests` içinde; `AssemblyJobTests.cs` ve `PartTradeTests.cs` kalıbını izle): (a) regolitte sürülen araçta aşınma artar, park hâlinde artmaz, kayıt–yükleme aşınmayı bayt bayt korur; (b) `SetWear` ile aşındırılmış tekerlekte `TractionLimit` aynı yükte daha düşüktür; (c) yenileme işi zaman alır, aracı kilitler, bitince aşınma 0 ve atölyeden bir tekerlek eksilir; stok yoksa reddedilir; (d) aşınmış tekerleği söken tadilat onu atölyeye geri vermez.
  Bu testleri çalıştıramazsın (Unity yok); `Tools/Agents/Compile-Check.ps1` derlemesi geçmeli. Olay ateşlendikten sonra saat durur: `loop.SetSpeed(1f)`.

## Kapsam dışı

Mafsal ve conta aşınması (hareketli parçalar yok), toz birikimi, aşınmanın görseli, parça fiyatı, yük kodu.

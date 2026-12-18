# Garaj ve parça ticareti düzeltmeleri (inceleme 2026-12-18)

Aşama 4.1 ve 4.2’nin incelemesinde bulunan hatalar. Bağlam: `CLAUDE.md` içindeki “Part stock and trade” ve “Garage” paragrafları. Her madde küçük ve yerinde bir düzeltmedir; yeniden düzenleme yapma. `agent/wheel-wear` dalı da `Garage.cs`, `GarageView.cs` ve `PartTrade.cs` dosyalarına dokunuyor ve sonra birleştirilecek: değişikliklerini dar tut, satırları taşıma, biçimlendirme değiştirme.

## Dosyalar

Yalnız bunlar: `Assets/Scripts/Garage/Garage.cs`, `Assets/Scripts/UI Scripts/GarageView.cs`, `Assets/Scripts/UI Scripts/PartsView.cs`, `Assets/Scripts/Stock/PartTrade.cs`, gerekirse `Assets/Scripts/Time/GameClock.cs` (yalnız 4. madde için küçük bir yardımcı), `Assets/Scripts/Parts/GarageDraft.cs` (yalnız 2. madde için gerekirse), testler: `Assets/Tests/EditMode/GarageDraftTests.cs`, `Assets/Tests/EditMode/PartStockTests.cs`, `Assets/Tests/PlayMode/AssemblyJobTests.cs`, `Assets/Tests/PlayMode/PartTradeTests.cs`.

Dokunma: `Assets/Scripts/Cargo/*`, `Assets/Scripts/Contracts/*`, `ContractView.cs`, `Assets/Tests/PlayMode/CargoTests.cs`, `SuspensionVehicle.cs`, `VehicleAssembly.cs`, `AssemblyJob.cs`, `PartStock.cs` (başka işlerin elinde), sahne ve asset’ler.

## İstenen

1. **Garaj açıkken biten iş.** Süren işi olan araçta garaj açılabilir; `Draft` yalnız `Garage.Open`’da kurulur. İleri sarılıp iş bitince `Job` null olur ama taslak işten önceki tasarımda kalır: ekran yeni parçaları “sökülecek” gösterir ve Enter işi geri alan yeni bir iş başlatır. Aracın tasarımı taslağın çıkış tasarımından farklılaşınca (iş bitti ya da iptal edildi) taslak, seçim ve hayalet yeniden kurulmalı. `CancelWork` bunu zaten yapıyor; aynı yolu kullan.
2. **Eskiyen seçim.** Shift+tık ile seçilen parça dizinleri (`picked`) geri al/yineleden sonra geçersiz kalabilir; “Save group” (`Draft.Capture`) `ArgumentOutOfRangeException` atar ya da yanlış parçaları kaydeder. Geri al ve yinelede (tuş ve düğme yolu) seçimi temizle; `Capture` geçersiz dizinde istisna yerine açık bir hata dönsün ya da çağıran denetlesin.
3. **Panelin üstündeki tık.** Garajda işaretçi yalnız `Garage_Panel` üstündeyken engelleniyor; parça paneli ya da zaman paneli tıklanınca aynı tık arkadaki araca parça koyar ya da söker. İşaretçi herhangi bir UI Toolkit öğesinin üstündeyse (`panel.Pick`) garaj tıklamayı yok saymalı. `PointerOverride` (testlerin kullandığı yol) çalışmaya devam etmeli.
4. **“Refit done” toleransı.** `GameClock` olayı `e.Time <= now + step·1e-6` ile ateşler; `PartTrade.FinishAssemblies` ise `loop.Clock.Time < job.end` ile bekler. `job.end = now + saniye` toplamı ile `ticks·0.02` çarpımı 1 ulp ayrışınca olay saati durdurur ama iş bitmez; araç saat yeniden çalışana kadar “Refit under way” kalır. İki yer aynı kuralı kullanmalı (ör. `GameClock`’ta tek bir “vadesi geldi mi” yardımcısı, ya da işin olayın ateşlenmesiyle vadesi gelmiş sayılması). Değişim yine `LateUpdate`’te, olay geri çağrısının dışında yapılır.
5. **Taşınamayan teklifler.** `deck-1000`, `battery-1000` ve `beam-box-250-1000-al` satışta, ama hiçbir oyuncu aracının yük yerine sığmıyor; oyuncu öder, depoda “Nothing waiting here fits on this vehicle” görür, iade yok. Parça paneli, oyuncunun hiçbir aracının boş haldeki yük yerine sandıklanmış olarak sığmayan teklifleri satırda işaretlemeli (ör. “too large for your vehicles”); Buy düğmesi çalışmaya devam eder (parça ileride daha büyük araçla alınabilir). Sığma hesabı için mevcut `PartPacking` ve `PartDefinition.cargoSpace` kullanılır; saf C# bir yardımcı olsun ki EditMode testi yazılabilsin.
6. **Depo ve atölye yönü.** Depo üsten 2,2 km uzakta, ufuk yaklaşık 350 m’de; yön ve uzaklık göstergesi yok. Parça paneline, `ContractView`’in teslim alanı için yazdığı satırın benzeri iki satır ekle: depoya ve atölyeye uzaklık ve yön (sürülen araca, araç yoksa kameraya göre). `ContractView.cs`’yi değiştirme; oradaki hesap bir yardımcıysa çağır, değilse aynı hesabı `PartsView`/`PartTrade` içinde yaz. `Garage_Panel`/UXML’e dokunma: satırlar mevcut etiketlere metin olarak eklenir; UXML değişikliği gerekiyorsa yapma, raporda yaz.
7. **Kare başına ayırma.** `PartTrade` her `LateUpdate`’te `Jobs.ToArray()` çağırıyor; iş yokken ayırma olmasın.

## Testler

- EditMode: `GarageDraftTests` içinde geri alınmış taslakta geçersiz dizinle `Capture`; `PartStockTests` içinde 5. maddenin yardımcısı (başlangıç araçlarının yük yerine tekerlek sığar, 1 m’lik güverte sığmaz).
- PlayMode (`AssemblyJobTests`, mevcut testlerin kurulumunu izle; bunları burada çalıştıramazsın, derlenmeleri yeter): garaj açıkken iş bitince taslağın yeni tasarımdan kurulduğu ve Enter’ın yeni iş başlatmadığı; işin, olayın saati durdurduğu karede bittiği (uç değer: toplamı 1 ulp kayan bir süre, ör. 344,4 s).

## Kapsam dışı

Garajın yeniden düzenlenmesi, `PartTrade`’in bölünmesi, iade ya da stok yenileme, yeni parça ya da araç, UXML ve sahne değişiklikleri.

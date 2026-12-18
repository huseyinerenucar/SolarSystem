# Paralel çalışma: Claude, Codex ve Gemini

Bu belge yol haritasındaki işlerin hangilerinin aynı anda yürütülebileceğini ve bunun için kurulan araçları anlatır. İş paketlerinin görev metinleri [paralel-isler/](paralel-isler/) altındadır.

## Kısıtlar

- **Tek Unity editörü.** Unity bir proje klasörünü bir kez açar. `Library` 26 GB ve disk neredeyse dolu, bu yüzden her worktree için ayrı bir Unity kopyası kurulamaz. Testler, sahne, prefab, gölgelendirici ve asset işleri ana checkout’taki editörde, sırayla yapılır.
- **Unity’siz derleme.** [Compile-Check.ps1](../Tools/Agents/Compile-Check.ps1), Unity’nin ana checkout’ta ürettiği `.csproj` dosyalarını alır, kaynakları istenen klasöre (bir worktree’ye) yöneltir, paket projelerini `Library/ScriptAssemblies` içindeki DLL’lerle değiştirir ve `dotnet build` çalıştırır. Dört proje assembly’si yaklaşık 7 s’de derlenir. Yalnız C# derlemesini denetler; testleri çalıştırmaz. Ana checkout’ta Unity bir paket ya da assembly tanımı değiştirirse `.csproj` dosyaları yeniden üretilmelidir (editör açıkken kendiliğinden olur).
- **Git LFS.** Worktree’ler LFS dosyalarını işaretçi olarak bırakır (`GIT_LFS_SKIP_SMUDGE`); dokular 1,7 GB’tır ve kod işleri onlara ihtiyaç duymaz. Claude’un kendi `isolation: "worktree"` alt ajanları LFS dosyalarını kopyalar; disk dar olduğu için onlar da [New-AgentWorktree.ps1](../Tools/Agents/New-AgentWorktree.ps1) ile açılan worktree’de çalıştırılmalıdır.
- **Taban.** Worktree’ler son commit’ten açılır. Commit edilmemiş değişiklikler worktree’de yoktur: paralel işlere başlamadan önce bunlar commit edilmelidir, yoksa ajanlar eski kodu görür ve birleştirmede çakışma çıkar.

## Araçlar

Hepsi `Tools/Agents` altında, Windows PowerShell 5.1 ile çalışır. Ajan kayıtları `Logs/Agents` altına yazılır (git dışı).

| Betik                                                                              | İş                                                                                                                                                                                                                                                                              |
| ---------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `Quota.ps1`                                                                        | Gemini haftalık kotası (`agy usage`) ve Codex 5 saatlik ve haftalık kullanımı. Büyük bir devirden önce bakılır.                                                                                                                                                                 |
| `Ask.ps1 -Agents codex,gemini -Effort high -Prompt "..."`                          | Salt okunur ikinci görüş. Birden çok ajan paralel çalışır; her cevap `Logs/Agents/<zaman>-<ajan>.answer.md` dosyasına da yazılır.                                                                                                                                               |
| `New-AgentWorktree.ps1 -Name x`                                                    | `.claude/worktrees/x` üzerinde `agent/x` dalı (LFS’siz).                                                                                                                                                                                                                        |
| `Delegate.ps1 -Name x -TaskFile docs/paralel-isler/x.md -Agent codex -Effort high` | Görevi bir worktree’de Codex ya da Gemini’ye yazdırır, derler, hata varsa ajana geri verir (en fazla 2 tur), sonucu `agent/x` dalına commit eder ve `Logs/Agents/x.report.md` raporunu yazar. İtmez, birleştirmez. Arka planda çalıştırılır; birden çoğu aynı anda çalışabilir. |
| `Compile-Check.ps1 [-Root yol] [-Assemblies ...]`                                  | Unity’siz derleme denetimi.                                                                                                                                                                                                                                                     |

Ajan adları: `codex` (zor kodlama), `codex-cheap` (basit işler, olgu soruları), `gemini` (görüntü ve ses, tasarım görüşü), `gemini-low`. Her adın hangi modeli çalıştırdığı yalnız [Common.ps1](../Tools/Agents/Common.ps1) içinde yazar; yeni bir model çıkınca orası güncellenir.

## Oturumlar arası uyum

Aynı anda birkaç Claude oturumu bu çalışma ağacında ve tek Unity editöründe çalışabilir. Kurallar [Session-Guard.ps1](../Tools/Agents/Session-Guard.ps1) ile kanca olarak zorlanır ([.claude/settings.json](../.claude/settings.json)); kanca bir çağrıyı reddederse nedenini ve ne yapılacağını söyler.

- **Editör kilidi.** Editörün durumunu değiştiren komut (test koşusu, Play Mode, yeniden derleme, `script eval`, görüntü alma, `Run-Tests.ps1`, batch mode) oturumu için kilidi alır. Kilit başka oturumdayken böyle bir komut reddedilir: komutu sürerken, son editör komutundan 2 dakika sonrasına kadar ve editör Play Mode’da bırakılmışsa 15 dakikaya kadar. Okuma (`editor status`, `console get`, `test status`) her zaman serbesttir; derleme hatası için editör gerekmez (`Compile-Check.ps1`). Kimin tuttuğu: `powershell -File Tools/Agents/Session-Guard.ps1 -Status`; işi biten oturum `-Release` ile hemen bırakabilir. Hangi komutun kilit aldığını `-Classify '<komut>'` söyler; eşleştirme değişince [Test-SessionGuard.ps1](../Tools/Agents/Test-SessionGuard.ps1) koşulur (komut adını yalnız metin olarak içeren commit mesajı ya da `echo` kilit almaz).
- **Başkasının Play Mode’una ve test koşusuna dokunma.** Editörü Play Mode’da ya da koşuda bulan oturum onu durdurmaz; bekler ya da sorar. Kendi açtığı Play Mode’u işi bitince kapatır ve sahneyi kayıtlı bırakır. Başkasının kaydedilmemiş sahne değişikliğini kaydetmez (`test run --save` kullanmaz).
- **Play Mode’da yapılan değişiklik kaybolur.** Sahne ve asset düzenlemesi Play Mode dışında yapılır; kanca, editör oynarken sahne ya da asset değiştiren `script eval` çağrısını reddeder. Editör, Play Mode sürerken betikleri derlemez (“Recompile After Finished Playing”, `EditorPrefs` `ScriptCompilationDuringPlay` = 1): bir oturumun dosya kaydetmesi başkasının test koşusunu kesmez, değişiklik Play Mode bitince derlenir.
- **Dosya sahipliği.** Ana çalışma ağacında bir dosyayı ilk düzenleyen oturum onu sahiplenir. Değişiklik commit edilmeden başka bir oturum aynı dosyayı düzenlemek isterse ilk deneme reddedilir ve sahibi söylenir: önce anlaşılır (`ListAgents`, `SendMessage`) ya da iş worktree’de yapılır; aynı düzenleme yinelenirse geçer ve dosya el değiştirir. Kabuk komutuyla yazılan dosyalar (`sed`, betik) bu denetimden geçmez: başka oturumun dosyasına böyle de yazılmaz.
- **Dallar.** Bir işi devreden oturum o dalın sahibidir ve birleştirmeyi o yapar. Dal yalnız `git merge` ile alınır; yama olarak uygulanırsa git bunu bilmez ve dal ikinci kez birleştirilmeye kalkılır. Başka türlü alınmışsa dal ve worktree hemen silinir ya da diğer oturumlara bildirilir. Başka oturumun görev dosyasında adı geçen bir dalın durumu değişince o oturuma haber verilir.
- **Commit.** Çalışma ağacında birkaç oturumun commit edilmemiş işi bir arada durur: her oturum yalnız kendi dosyalarını yol vererek ekler (`git add <yol>`), `git add -A` ve başkasının dosyasını geri alma ya da biçimlendirme yok.
- **Ortak belgeler hemen commit edilir.** `CLAUDE.md`, `README.md` ve `docs/` altındaki belgeleri birkaç oturum düzenler ve bir dosya parça parça commit edilemez. Bu yüzden bir belgeyi düzenleyen oturum o değişikliği iş bitmeden, hemen ve yalnız o yolu vererek commit eder; belge commit edilmemiş değişiklikle bekletilmez. Böylece sıradaki oturumun düzenlemesi reddedilmez ve her oturumun metni kendi commit’inde kalır. Kanca, başkasının commit edilmemiş belgesini düzenlemek isteyene bunu söyler.
- **Git kimliği.** Depoda yerel `user.name` ve `user.email` ayarlıdır (`git config --local`); commit için yazar ortam değişkeni verilmez.
- **Haberleşme.** Oturum başında `git status`, `git worktree list` ve `-Status` ile başkalarının işi görülür. Engellenen ya da başkasının işini etkileyecek bir şey yapacak oturum `ListAgents` ile oturumları bulur ve `SendMessage` ile yazar; sessizlik onay değildir.

## Akış

1. **Seçim.** Aşağıdaki tablodan birbirinin dosyalarına dokunmayan işler seçilir. Kota `Quota.ps1` ile kontrol edilir.
2. **Devir.** Her iş için `Delegate.ps1` arka planda başlatılır (ya da Claude alt ajanı aynı worktree’de çalışır). Ajan yalnız görev metninin saydığı dosyalara dokunur, `.meta`, sahne ve prefab yazmaz.
3. **Denetim.** Rapor ve `git diff main...agent/x` okunur. Gerekirse diğer modele salt okunur gözden geçirme yaptırılır (`Ask.ps1 -Agents codex-cheap`). Ajan çıktısı denetlenmeden kullanıcıya “bitti” denmez.
4. **Birleştirme ve test.** Dal ana checkout’ta birleştirilir (kullanıcı onayıyla), Unity `.meta` dosyalarını üretir, Unity CLI ile (`unity command script recompile`, `console get --level error`, `test run`; komutlar [CLAUDE.md](../CLAUDE.md)’de) derlenir ve EditMode/PlayMode testleri çalıştırılır. Sahneye bağlama gibi editör işleri bu adımda yapılır.
5. **Belge.** Yol haritasında ilgili madde güncellenir; hangi modelin hangi parçayı yaptığı yazılır.

## İş paketleri

Aşamaların durumu [yol haritasında](yol-haritasi.md) yazar (her maddenin _Yapıldı_ notu). Buradaki tablolar yalnız paketlerin durumunu tutar.

### Dalga 1: bağımsız, saf C# (aynı anda)

| Paket                                                         | Yol haritası   | Dosyalar (sahiplik)                                         | Önerilen ajan       | Bağımlılık                                                 |
| ------------------------------------------------------------- | -------------- | ----------------------------------------------------------- | ------------------- | ---------------------------------------------------------- |
| [isi-cekirdegi](paralel-isler/isi-cekirdegi.md)               | 6.1            | `Assets/Scripts/Thermal/`, `Assets/Tests/EditMode/Thermal*` | codex, high         | yok                                                        |
| [gun-isigi](paralel-isler/gun-isigi.md)                       | 6.5            | `Assets/Scripts/Lighting/SolarGeometry.cs`, testi           | codex-cheap, medium | yok                                                        |
| [yasam-destegi](paralel-isler/yasam-destegi.md)               | 6.2 (çekirdek) | `Assets/Scripts/LifeSupport/` (yeni dosyalar), testleri     | codex, medium       | 3.4 _yapıldı (Claude, ana checkout)_; ısıya sonra bağlanır |
| [odeme-kurallari](paralel-isler/odeme-kurallari.md)           | 5.1–5.2        | `Assets/Scripts/Contracts/ContractTerms.cs`, testi          | codex, medium       | yok; mevcut `DeliveryContract`/`Company` değişmez          |
| [parca-tanimi](paralel-isler/parca-tanimi.md)                 | 3.1            | `Assets/Scripts/Parts/`, testi                              | codex, high         | _Yapıldı (Claude, ana checkout)._ 3.5 bunun üstüne kuruldu |
| [transfer-pencereleri](paralel-isler/transfer-pencereleri.md) | 12.1           | `Assets/Scripts/Orbits/Transfer/`, testi                    | codex, high         | yok                                                        |

Her biri ayrı klasöre yazar; ortak dosya değiştirmez. Birleştirme sırası önemsizdir.

### Dalga 2: karar ya da dalga 1 gerektirenler

| İş                        | Neden bekliyor                                                                               | Paralel parça                                                                                                                          |
| ------------------------- | -------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------- |
| 8.2 Firmware dili         | Tasarım belgesi §11: dilin gerçekçiliği açık                                                 | Önce `Ask.ps1 -Agents codex,gemini` ile iki dil önerisi; kullanıcı seçince yorumlayıcı + VM tek pakettir (`Assets/Scripts/Firmware/`). |
| Kabul senaryoları → test  | Oksijen eşiğinde ileri sarmanın durması yasam-destegi’ne, “gündüz ~2 gün” gun-isigi’ne bağlı | Senaryo başına bir test dosyası; PlayMode olanlar ana editörde.                                                                        |
| 6.2 kabin/giysi sıcaklığı | isi-cekirdegi ve yasam-destegi birleşince                                                    | Yaşam desteğini ısı ağına bağlayan küçük paket.                                                                                        |
| 6.6 Sefer planlayıcısı    | yasam-destegi ve enerji parçaları                                                            | Tahmin hesabı saf C#.                                                                                                                  |

### Dalga 3: inceleme düzeltmeleri (2026-12-18)

Bulgular [yol haritasının “İnceleme bulguları” bölümünde](yol-haritasi.md). Paketler mevcut kodu değiştirir; dosyaları birbirine ve süren 4.3 işine (`Assets/Scripts/Cargo`, `Contracts`, `SuspensionVehicle`, `VehicleAssembly`) değmeyecek şekilde ayrıldı. PlayMode testleri birleştirmeden sonra ana editörde koşulur.

| Paket                                                                     | Dosyalar (sahiplik)                                                              | Ajan          | Dal                        |
| ------------------------------------------------------------------------- | -------------------------------------------------------------------------------- | ------------- | -------------------------- |
| [garaj-ticaret-duzeltmeleri](paralel-isler/garaj-ticaret-duzeltmeleri.md) | `Garage.cs`, `GarageView.cs`, `PartsView.cs`, `PartTrade.cs`, testleri           | Claude        | `agent/garage-trade-fixes` |
| [kayit-geri-alma](paralel-isler/kayit-geri-alma.md)                       | `GameSave.cs`, `SaveController.cs`, `PlayerDriver.OnLoaded`, `SaveRollbackTests` | Claude        | `agent/save-rollback`      |
| [kaya-alani](paralel-isler/kaya-alani.md)                                 | `Assets/Scripts/Rocks/`, testleri (kaya çarpışması dahil)                        | codex, high   | `agent/rock-field`         |
| [arazi-agaci-butcesi](paralel-isler/arazi-agaci-butcesi.md)               | `TerrainQuadtree.cs`, testi                                                      | Claude        | `agent/quadtree-budget`    |
| [arac-kamerasi](paralel-isler/arac-kamerasi.md)                           | `VehicleCamera.cs`, `VehicleCameraTests`                                         | codex, medium | `agent/vehicle-camera`     |

`agent/wheel-wear` da `Garage.cs`, `GarageView.cs` ve `PartTrade.cs` dosyalarına dokunur: `garage-trade-fixes` ile ikinci birleştirilen çakışmaları çözer.

### Paralel yapılmayacaklar

- Sahne, prefab, UI Toolkit belgesi, paket ekleme (ör. yerelleştirme için Unity Localization): ana editörde, sırayla.
- Aynı dosyaya dokunan iki iş (ör. `SuspensionVehicle` ayarı ile araç kontrolü).
- Görsel doğrulama gerektiren grafik işleri: ekran görüntüsü süpürmesi tek editörde yapılır; görüntü değerlendirmesi Gemini’ye verilebilir.

### Model seçimi

- Kodlama devirleri Codex’e. Kotası biten ajana iş verilmez (`Quota.ps1`).
- Gemini: ekran görüntüsü ve ses değerlendirmesi, tasarım soruları için ikinci görüş.
- Zor kararlar: ikisine de `Ask.ps1` ile sorulur, cevaplar Claude tarafından tartılır.
- Claude alt ajanları: Unity editörü gerektirmeyen ama projenin bağlamını çok kullanan işler (ör. mevcut kodu değiştiren yeniden düzenleme), yine `New-AgentWorktree.ps1` worktree’sinde.

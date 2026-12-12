# SolarSystem — Geliştirme yol haritası

Bu plan [oyun tasarımı belgesindeki](oyun-tasarimi.md) hedefleri mevcut Unity projesinden yola çıkarak sıralar. Her aşama bir öncekinin üzerine kurulur ve sonunda oynanarak ya da otomatik testle denenebilen bir sonuç bırakır. Aşamaların içindeki maddeler yaklaşık uygulama sırasındadır. Plan, Gemini ve Codex’in gözden geçirmesiyle düzeltildi.

## Mevcut durum

| Var                                                                  | Eksik                                                                                                                                          |
| -------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------- |
| Çift hassasiyetli N-cisim simülasyonu (Güneş, Dünya, Ay; 1:48 ölçek) | Simülasyondan bağımsız bir oyun saati. Simülasyon adımı şu an `fixedDeltaTime × zaman hızı`.                                                   |
| Ay’ın Dünya’ya kütleçekimsel kilidi, düzeltilmiş yörünge yönleri     | Ay’a sabit çerçeve yalnızca prototip (Aşama 1.1); zaman hızı 1×’ten büyükken PhysX hızlanmıyor                                                 |
| Floating origin, serbest kamera, zaman hızı arayüzü                  | Araç ölçeğinde arazi. Ay şu an tek bir küre ağı ve tek bir çarpışma ağı; `LODHandler` bu ağın convex ayarını kamera LOD’una göre değiştiriyor. |
| Compute shader ile Ay arazisi, üç LOD ağı                            | Oyun kodu: araç, yük, kontrat, şirket, kayıt                                                                                                   |
| URP, Input System, UI Toolkit                                        | Proje kodu için test assembly’leri                                                                                                             |
| Ay yüzeyinde bilimsel veriye dayalı kaya dağılımı (aşağıya bakın)    | Kayalar için çarpışma ve yol bulma                                                                                                             |

Ay, N-cisim çerçevesinde başlangıç noktasından yaklaşık 3 milyar metre uzakta ve yaklaşık 4,2 km/s hızla hareket ediyor. Bu uzaklıkta iki komşu `float` değeri arasında 256 m fark vardır. Bu yüzden yörünge durumu `double` olarak kalmalı, araç fiziği ise metre ölçeğinde, Ay’a göre sabit bir çerçevede çalışmalıdır.

## Aşama 0 — Temizlik ve kararlar

1. Bekleyen yerel değişiklikleri gözden geçirip commit etmek. _Yapıldı (`3c25442`):_ `.mcp.json` erişim anahtarı içerdiği için `.gitignore`’a eklendi. Sahnenin Play Mode’dan sonra kirli görünmesi içerik değişikliği bırakmıyordu.
2. Konsoldaki mevcut hataları gidermek. _Yapıldı:_ `LODHandler` ve `CelestialBodyGenerator` artık 362 bin köşeli arazi çarpışma ağını convex yapmıyor (kinematik gövdede gerek yoktu). Çalışmayan `CustomPostProcessing` devre dışı; yerine URP Global Volume (Bloom, ACES tonemapping) eklendi. `UIConverters` içindeki, sürüm derlemesini bozan editör kodu düzeltildi. Kalan: kameranın yakın/uzak düzlem oranından gelen “Screen position out of view frustum” hatası (Aşama 1.8) ve Unity AI paketinin abonelik uyarısı.
3. Açık kalan ölçek kararları: Ay yörüngesinin dışmerkezliği. _Karar:_ Dünya’nın 30 dakikalık günü korunur; oyuncu oturum içinde gün geçişlerini görür (tasarım belgesi, “Dünya’nın günü”). Kilit, Dünya’nın yönünü her adımda izlediği için dışmerkezlik Dünya’yı gökte oynatmaz.
4. Assembly yapısı. _Yapıldı:_ `SolarSystem`, `SolarSystem.Editor`, `SolarSystem.Tests.EditMode`; ilk testler `Vector3D` için. Yörünge, yüzey fiziği, oyun ve arayüz için ayrı assembly’ler, ilgili kod yazılırken açılır.

## Aşama 1 — Teknik denemeler

Tam sistemleri kurmadan önce en riskli varsayımlar küçük prototiplerle denenir. Her denemenin sonucu bir karar olarak bu belgeye yazılır. Bir deneme başarısız olursa tasarım belgesi buna göre güncellenir.

1. **Ay’a sabit fizik çerçevesi.** Yörünge durumu `double` olarak kalır; PhysX, Ay ile birlikte dönen ve metre ölçeğinde bölgelere ayrılmış bir çerçevede çalışır. Konum ve hız dönüşümleri tanımlanır. Başlangıç noktası kaydırılırken gövdeler, eklemler ve çarpışma ağları aynı fizik adımları arasında birlikte taşınır; kaydırma `Update` yerine fizik adımına bağlanır. _Test:_ Yüklü bir araç, Ay merkezine doğru yerçekimiyle tekerlek teması kopmadan bir kaydırma sınırını geçer.

   _Yapıldı (prototip):_ Tek sahne vardır; sahne, Ay’a yaklaşınca Ay ile birlikte dönen çerçeveye geçer. Sahnedeki p noktası dünyada C + Q(p + L)’dir: C Ay’ın merkezi, Q Ay’ın yönelimi, L çerçeve çapası (sahne başlangıcının Ay eksenlerindeki yeri). Ay sahnede durağandır; gövdesi taşınmaz, yerine konur. Matematik [ReferenceFrame.cs](../Assets/Scripts/Frames/ReferenceFrame.cs) ve `QuaternionD` içindedir; geçerli çerçeve `SceneFrame.Current`’tır.
   - `FloatingOriginController` artık `FixedUpdate`’te, N-cisim adımından sonra ve PhysX adımından önce çalışır. Referans nesne (araç ya da kamera) Ay’a 2 yarıçaptan yakınsa Ay’a sabit çerçeveye, 3 yarıçaptan uzaksa eylemsiz çerçeveye geçer. Geçişte dinamik gövdelerin hızı v′ = R⁻¹[v − v_Ay − Ω×(x − x_Ay)], açısal hızı ω′ = R⁻¹(ω − Ω) ile dönüştürülür.
   - Kaydırma eşiği 1000 m. Kaydırma, Ay’a sabit çerçevede çapayı, eylemsiz çerçevede merkezi değiştirir. Ardından sahne kökleri taşınır, gökcisimleri `double` durumlarından yeniden yerleştirilir ve `Physics.SyncTransforms` çağrılır. Eklem çapaları gövdelerin yerel uzayında olduğu için öteleme onları bozmaz.
   - `Physics.gravity` sıfırdır. `GravityBody` her gövdeye N-cisim yerçekimini sahne çerçevesinde uygular: çerçevenin ivmesi çıkarılır, Coriolis ve merkezkaç terimleri eklenir.
   - `SurfaceAnchor`, bir sahne kökünü (arazi parçası, bina) Ay üzerindeki `double` bir noktaya bağlar ve her çerçeve değişiminde yeniden yerleştirir. Ay merkezinden 36 km uzaktaki bir çarpıştırıcının `float` hassasiyeti yaklaşık 4 mm’dir. Bu, 1 mm’lik temas payından büyük olduğu için tekerlekler 36 km’lik küre çarpıştırıcıda titreşip temasını kaybetti. Araç fiziği yerel, çapalanmış parçalar ister; bu Aşama 1.3’ün işidir. Ay’ın mevcut çarpışma ağı da aynı hassasiyettedir.
   - Yıldız alanı, çerçevenin ters dönüşüyle çizilir; serbest kamera, çerçeve değişince dünya yönünü korur.
   - _Test:_ `SurfaceFrameVehicleTests` (PlayMode) 800 kg yüklü, dört menteşe tekerlekli bir aracı 1/6 g’de 5 m kaydırma eşiğiyle 20 s sürer: 13 kaydırma, 66 m yol, hiçbir adımda tekerlek teması kopmadı. Kaydırma adımlarındaki hız değişimi sıradan adımlardakini geçmiyor ve sonuç çerçevesiz koşuyla aynı. `ReferenceFrameTests` dönüşümlerin gidiş-dönüşünü, Ay uzaklığında milimetre hassasiyetini ve Coriolis terimini dener. Gerçek sahnede kamera Ay yüzeyine inince çerçeve değişti; arazi, kayalar ve ışık doğru göründü, konsolda hata yoktu.
   - _Sınırlar:_ Zaman hızı 1×’ten büyükken PhysX’in hızlanmaması Aşama 1.2’de çözüldü. Çerçeve geçişinde `ArticulationBody` için `TeleportRoot` gerekir; henüz yoktur. Ay’ın dönüşü yavaş olduğundan (yaklaşık 1,8×10⁻⁵ rad/s) Coriolis yüzeyde ihmal edilebilir. Ancak yörüngede birkaç yarıçapta yaklaşık %3’tür ve hesaba katılır. Kamera yerçekimi almaz; serbest uçar.

2. **Hareket hâlindeki araçla ileri sarma.** Yörünge simülasyonu kendi alt adımlarıyla, ortak bir olay saatine göre ilerler. Gözetimsiz araçlar görüntülenmeden, değiştirilmemiş 1× fizik adımlarının toplu çalıştırılmasıyla (`PhysicsScene.Simulate`) ilerler; adımlar arasında olaylar denetlenir. Toplu fizik yeterince hızlı değilse, doğrulanmış bir kinematik yolculuk modeli seçilir. _Test:_ Bir saatlik sefer, birbiriyle yarışan olaylarla ileri sarılır ve ilk uyarıda durur. Oyuncu aracın kontrolünü alınca saat 1×’e döner.

   _Yapıldı (prototip):_ Fizik artık betikle sürülür (`Physics.simulationMode = Script`). Sahnede tek bir [SimulationLoop](../Assets/Scripts/Time/SimulationLoop.cs) vardır; `Update` içinde 20 ms’lik (50 Hz) adımlar çalıştırır. Her adım sırasıyla: bir Velocity Verlet N-cisim adımı, kaydırma denetimi (`FloatingOriginController.Tick`), `GravityBody.ApplyAll`, `Physics.Simulate(0,02)`, ardından saatin bir tık ilerlemesi. Yörünge ve araç fiziği böylece aynı adımı paylaşır; araç fiziği hiçbir zaman büyütülmüş adımla çalışmaz. Sahnede döngü yoksa (eski testler) `NBodySimulation`, `GravityBody` ve `FloatingOriginController` eskisi gibi `FixedUpdate`’te çalışır (`SimulationLoop.Driving` denetimi).
   - [GameClock](../Assets/Scripts/Time/GameClock.cs) saf C#’tır ve EditMode’da test edilir. Zaman, başlangıç + tık sayısı × adım olarak tutulur; toplama hatası birikmez. Adım `float` 0,02f değil, ondalık 0,02 olarak sayılır; aksi hâlde 120 000 adımda bir adım kayıyordu. Kipler: duraklatılmış, gerçek zaman (1×), ileri sarma.
   - Olaylar iki türlüdür: zamanlanmış olaylar, zamanlarından sonraki ilk adım sınırında tetiklenir; izleyiciler (ör. oksijen düşük) yanlıştan doğruya geçtikleri adımda tetiklenir, koşul sürdükçe yeniden tetiklenmez. Aynı adımdaki olaylar zamana, önceliğe ve eklenme sırasına göre sıralanır. İleri sarmadayken bir olay tetiklenirse saat duraklar ve olaylar bildirilir; gerçek zamanda saat durmaz. İleri sarma başlarken zamanı geçmiş bir olay, bir adım daha atılmadan durdurur. `TakeControl()` saati 1×’e döndürür.
   - İleri sarmada döngü her karede hız × gerçek süre kadar adım atar, ama kare bütçesini (12 ms) aşmaz; bütçenin yetmediği simüle süre ertelenmez, düşülür. `GravityBody` yoksa (yalnız yörüngeler) ara adımlar sahneye yazılmaz, yalnız karenin son adımı tam çalışır.
   - _Ölçüm (editörde, tek araç: 6 gövde, eklemler, 4 tekerlek):_ saniyede yaklaşık 10 500 fizik adımı, yani gerçek zamanın yaklaşık 210 katı. Bir saatlik sefer yaklaşık 17 s’de ileri sarılır. Toplu fizik tek araç için yeterlidir; kinematik yolculuk modeline gerek yok. Çok araçlı bütçe Aşama 1.6’da ölçülecek. Gerçek sahnede (araçsız) 1000× ileri sarma kare başına 0,7 ms sürdü; 10 000 simüle saniyede bağıl enerji hatası 9×10⁻¹⁴.
   - _Test:_ `FastForwardTests` (PlayMode) Aşama 1.1’in yüklü aracını 50 m kaydırma eşiğiyle sürer. Oksijen izleyicisi 1500,01 s’de, zamanlanmış teslim olayı 2400 s’de tetiklenir; iptal edilmiş bir olay araya konur. İleri sarma tam 1500,02 s’de, 75 001. adımdan sonra durdu; tek bildirim geldi, 376 m yol, 7 kaydırma, hiçbir adımda tekerlek teması kopmadı. Duraklatılmışken saat ilerlemedi. Sürdürünce uyarı yinelenmedi ve saat tam 2400 s’de durdu. Kontrol alınınca saat yaklaşık 1× aktı. İkinci test, 60 s’lik adımları tek karede toplu çalıştırıp 22 kareye yayılmış ileri sarmayla karşılaştırır: sonuç birebir aynı (0,000 mm). `GameClockTests` (EditMode) tık matematiğini, adım sınırını, sıralamayı, izleyici kenarını ve kipleri dener.
   - Danışılan modeller: Gemini (gemini-4-hydrogen-high) ve Codex (gpt-6.2-sol) ikisi de `Update`’ten sürülen betik kipli tek döngü, tam sayı tıklı saat ve fizikle kilitli yörünge adımı önerdi. Gemini 1 kHz yerine 50–100 Hz’i ve kaydırmalardan sonra `SyncTransforms`’u vurguladı. Codex, hazır olayın adım atılmadan denetlenmesini, testte tam durma adımını ve tek bildirimi önerdi; rakipler için kinematik modelin “tam fiziksel” kuralıyla çeliştiğini belirtti.
   - _Sınırlar sonrası düzeltmeler:_ `ProjectSettings/TimeManager.asset` 0,02 s yapıldı. Ay’a sabit çerçeveye Euler terimi (−dΩ/dt × r) eklendi: `CelestialBody.worldAngularAcceleration`, Ay’ın Dünya’ya kilitli dönüşünün adımdan adıma değişiminden hesaplanır ve test edilir; yüzeyde g’nin yaklaşık 10⁻⁶’sı kadardır. Ekrandaki göstergede saat kipi, istenen ve gerçekleşen hız (`SimulationLoop.ActualRate`) görünür; bütçe istenen hıza yetmezse fark görülür. `PhysicsStepRuleTests`, `FixedUpdate` yazan bileşenleri yalnızca bilinen yedek yollarla sınırlar. Sahneye `SimulationLoop` eklendi; gerçek sahnede 1000× istenen hızda gerçekleşen hız 1000×, kare başına 0,6 ms.
   - _Sınırlar:_ Betik kipinde Unity’nin Rigidbody ara değerlemesi çalışmaz; görünen gövdeler bunun yerine `InterpolatedBody` kullanır (aşağıda). `WaitForFixedUpdate` ve diğer `FixedUpdate` kodları döngünün adımlarıyla hizalı değildir; fizik adımına bağlı yeni kod `SimulationLoop.BeforePhysicsStep`/`AfterPhysicsStep` kullanmalıdır. Aynı oturumda yeniden kurulan PhysX sahneleri yalnızca iki kurulumda bir birebir tekrarlanır: simetrik araç yerleşirken yaklaşık 0,04 mm ayna görüntüsü konuma düşer ve 60 s’de fark 6 mm olur. Büyük olasılıkla PhysX, yok edilen nesnelerin yuvalarını ters sırayla geri kullanır; ileri sarma bu farka katkı yapmaz (aynı kurulum sırasıyla 0,000 mm). Enhanced determinism, editör açıkken değiştirildiğinde etkisizdi. Hata ayıklama kamerası adım yerine karede hareket eder, böylece saat duraklatılmışken de uçar. İleri sarma tek araçla saniyede yaklaşık 10 500 adım (yaklaşık 210×) yapar.
   - _Sonraki işler (Aşama 1.2’den kalan):_
     - **Görsel ara değerleme.** _Yapıldı:_ [InterpolatedBody](../Assets/Scripts/Time/InterpolatedBody.cs) gövdeyi son iki fizik adımı arasında çizer. Gövdenin kendi transform’una yazılmaz; çizim, çarpıştırıcısız bir görsel çocukta yapılır (verilmezse gövdenin mesh renderer’ları bu çocuğa kopyalanır, asılları gizlenir). Bu yüzden fizik sonucu bileşenden etkilenmez. Saklanan iki poz sahne koordinatıdır; `SceneFrame.Changed` ile kaydırmada ve çerçeve geçişinde `double` ile yeni çerçeveye taşınır. `SimulationLoop.InterpolationAlpha` 1×’te biriktiricinin adıma oranıdır, ileri sarmada 1’dir (son adım çizilir), duraklatılmışken değişmez; duraklatma artık biriktiriciyi sıfırlamaz. Işınlamadan sonra `Snap()` çağrılır. _Test:_ `InterpolatedBodyTests` (PlayMode) aracı yaklaşık 2 m/s ile 5 s boyunca 144 Hz karelerle sürer: üç kaydırma oldu; ham fizik pozu karelerin %65’inde durdu, çizilen poz ise her karede 14,06 mm ilerledi (kareden kareye değişim ölçülemeyecek kadar küçük, kaydırma kareleri dahil). İleri sarmada çizim fizik pozuyla aynı. Gerçek sahnede 1000× ve 1× arasında geçişte konsolda hata yok. _Sınır:_ Araca bağlı kamera (Aşama 3) çizilen pozu izlemelidir, gövdenin transform’unu değil.
     - **Yeniden kurulan sahnede tekrarlanabilirlik** (Aşama 1.5 ile): nesneleri sabit sırayla kurmak, enhanced determinism’i editör yeniden başlatıldıktan sonra denemek ve aynı kaydın iki kez yüklenince aynı sonucu verdiğini ölçmek.
     - **Filo için ileri sarma bütçesi** (Aşama 1.6 ile): uyuyan gövdeler, uzaktaki araçlar için ayrı `PhysicsScene`, ileri sarmada görüntülemenin kapatılması. Hedef, çok araçla da gece/gündüz geçişini birkaç saniyede atlayabilmek.
     - **Arayüzde gerçekleşen hız** (Aşama 2.1 ile): hata ayıklama göstergesindeki istenen/gerçekleşen hız ana arayüze taşınır; bütçe yetmediğinde oyuncuya gösterilir.
     - **Elle kamera denetimi:** Play Mode’da duraklatılmış, 1× ve ileri sarılan saatte kamera klavye ve fareyle sürülerek denenir (otomatik denetim yalnızca kodu çağırdı).

3. **Arazi parçaları.** Tam quadtree’den önce küp yüzeyi sınırında iki komşu parça kurulur. Yükseklik verisi tek, sürümlü bir kaynaktan gelir; görüntü, çarpışma, yol bulma ve görüş hattı aynı veriyi kullanır. Çarpışma parçaları kameraya göre değil, hareket eden her aracın önüne göre önceden hazırlanır ve araç temas ettiği sürece bellekte kalır. Çarpışma ağı pişirme işlemi ana iş parçacığını dondurmamalıdır. _Test:_ Parça sınırında çatlak yok, pişirme kaynaklı takılma yok.
4. **Tekerlek ve eklem kararlılığı.** Unity `WheelCollider` ile ışın tabanlı özel süspansiyon 1/6 g’de karşılaştırılır. Uzun modüler şasilerde ve yüksek kütle oranlarında eklem kararlılığı denenir. _Test:_ Kaymadan, frenden ve dengesiz yükten sonra araç kararlı kalır.
5. **Hareket hâlinde kayıt.** Kayıt fizik adımı sınırında alınır: kalıcı kimlikler, konum ve hızlar, uyku durumu, eklem ve yük durumu, rastgele sayı üreteci, bekleyen olaylar. Nesneler sabit bir sırayla yeniden kurulur. _Test:_ Araç kayarken ve teslim alanının içindeyken kaydedilip yüklenir; ödeme iki kez yapılmaz.
6. **Filo bütçesi.** Geçerli bir araç kurup onu kameradan uzakta süren tek bir rakip prototipi. Ardından dağınık ve bir arada toplanmış çok sayıda araçla işlemci, bellek, arazi akışı ve ileri sarma bütçeleri ölçülür. Önce görüntüleme ve planlama maliyeti azaltılır; fiziksel sürüş, çarpışma ve kaza sonuçları korunur.
7. **Yüzey–yörünge–yüzey aktarımı.** Bir yükün yüzey çerçevesinden yörünge çerçevesine ve tekrar yüzeye aktarılması, çerçeve dönüşü dahil.
8. **Kamera ve derinlik hassasiyeti.** Kamera şu an 0,1 m ile 1,9×10¹¹ m arasını tek bir derinlik aralığında çiziyor. Araç ölçeğindeki yakın sahne ile gökcisimleri ayrı çizilir (kamera yığını veya ölçekli uzay), kamera her zaman başlangıç noktasına yakın tutulur.

## Aşama 2 — Teknik temel

Denemelerde seçilen yöntemler üretim koduna dönüştürülür.

1. **Oyun saati.** Duraklatma, 1× ve olay tabanlı ileri sarma. Arayüzdeki zaman hızı seçenekleri bu modele uyarlanır.
2. **Yüzey çerçevesi, yerçekimi ve floating origin.**
3. **Parçalı arazi.** Bütün Ay yüzeyi için quadtree; mevcut compute shader üretimiyle aynı krater ve yükseklik verisi.
4. **Kayıt altyapısı.** Sürümlü biçim; her yeni sistem kayda sürüm artışıyla eklenir.
5. **Performans bütçeleri.** Araç başına fizik ve arazi bütçesi tanımlanır ve sonraki her aşamada ölçülür.

_Bitti sayılır:_ Ay’ın herhangi bir noktasına bırakılan bir araç doğru yerçekimiyle durur, saatlerce ileri sarılır, kaydedilip yüklenir.

## Aşama 3 — Araç çekirdeği ve ilk teslimat

1. **Parça sistemi.** Parça tanımları (ScriptableObject): profil, malzeme, kütle, rijitlik, dayanım, maliyet; bağlantı noktaları ve eklemler.
2. **Tekerlek ve süspansiyon.** 1/6 g’de düşük tutunma, regolit sürtünmesi, eğimde devrilme.
3. **Sürücülü kontrol.** Koltuk, yerel kontroller ve Input System bağlamaları. `DebugMovementScript` serbest kameraya dönüşür; araç kamerası eklenir.
4. **Basınçlı giysi.** İlk aracın sürücüsü için en basit oksijen ve giysi modeli.
5. **Başlangıç aracı.** Modüler parçalardan kurulmuş, sökülüp değiştirilebilen hazır araç.
6. **Basit kontrat ve teslim alanı.** Katı yük, araca bağlama, alana girince teslim, ödeme.

_Bitti sayılır:_ Kabul senaryosundaki ilk iş: hazır araçla kısa teslimat yapılır.

## Aşama 4 — Atölye, parça stoğu ve katı yük

1. **Parça stoğu.** Satın alınabilirlik, mülkiyet ve fiziksel konum ayrı izlenir. Tedarikçi üssünde bekleyen parça, taşınana kadar atölyeye girmez.
2. **Atölye editörü.** Üste söküp takma, şasi uzatma, destek taşıma, alt montajları kaydetme ve aynalama. Montaj zaman alır, araç bu sırada sefere çıkamaz. Sökülen sağlam parçalar yeniden kullanılır.
3. **Katı yük.** Şekil, ağırlık merkezi, sabitleme, hasar modeli; regolit tozunun aşındırması.
4. **İkinci iş.** Uzun kiriş görevi ve en az bir geçerli başlangıç çözümü.

_Bitti sayılır:_ Kabul senaryosundaki ilk iki iş baştan sona oynanır.

## Aşama 5 — Kontrat ve şirket ekonomisi

1. **Kontrat panosu.** Yük türü, miktar veya ölçüler, çıkış ve teslim noktası, ödeme, süre şartı. Kısmi teslimler, her miktarın bir kez sayılması, kalan talebi aşan kısmın ödenmemesi.
2. **Ödeme kuralları.** Hasar oranında kesinti, erken teslim primi, gecikme cezası.
3. **Şirket.** Para, maaş ve fazla mesai, üs ve araç bakımı, kredi ve faiz, iflas.
4. **Kayıt.** Şirket, stok, kontratlar ve araçlar kayda girer.

## Aşama 6 — Yaşam desteği, enerji, ısı ve gece

1. **Ortak ısı çekirdeği.** Vakumda iletim ve ışınım, güneş ısınması, gece soğuması. Sıvı tanklar, yaşam desteği ve elektronik aynı modeli kullanır.
2. **Çalışan ve sürücü.** Kabin, oksijen, CO₂ giderimi, sıcaklık, su, yiyecek, dinlenme.
3. **Ölüm ve sonuçları.** Oksijen biterse çalışan ölür; itibar, ceza ve personel kaybı.
4. **Enerji parçaları.** Güneş paneli, batarya, yakıt hücresi, küçük nükleer kaynak; şarj ve yakıt ikmali.
5. **Gün ışığı.** N-cisim simülasyonundan yüzeydeki güneş açısı ve gece.
6. **Sefer planlayıcısı.** Gidiş, dönüş ve ikmal; hangi kaynağın nerede tükeneceği; tahmin ile ölçümün ayrı gösterilmesi.
7. **Üssün ihtiyaçları.** Oksijen, yiyecek, personel ve enerji tüketimi; başka üslerden satın alma veya taşıma.

## Aşama 7 — Sıvı ve gaz yük

1. **Tanklar.** Kesitler, uç kapaklar, iç bölmeler; hazır ticari tanklar.
2. **Sıvı.** Doluluk ve ivmeye bağlı çalkalanma; suyun ısıtma ve basınç ihtiyacı; kriyojenik buharlaşma, basınç ve tahliye (ısı çekirdeğini kullanır).
3. **Gaz.** Çalışma basıncı, çeper gerilmesi (geniş kesit cezası), sızıntı, yırtılma.

## Aşama 8 — Elektronik çekirdeği, firmware ve uzaktan kontrol

Tasarım belgesine göre uzaktan sürüş araçta elektronik ve kontrol yazılımı gerektirir; bu yüzden bu ikisi birlikte kurulur.

1. **Bileşen kataloğu.** Batarya, işlemci, RAM, program belleği, sensörler, haberleşme arabirimleri; COTS parçalar.
2. **Firmware dili.** Söz diziminin kesinleştirilmesi, yorumlayıcı, işlemci hızı ve bellek sınırları, olay tabanlı yürütme, kayıt ve merkeze gönderim; editörde ücretsiz hata denetimi.
3. **Görüş hattı ve haberleşme.** Parçalı arazi üzerinde görüş hesabı, anten, alıcı-verici, kule, röle uydusu.
4. **Kameradan motora tek yol.** Görüntü yakalama, kodlama, işlemci, röle atlamaları, gösterim ve komut uygulama; uçtan uca gecikme takılı donanımdan hesaplanır.
5. **Uzaktan sürüş ve bağlantı kaybı.** Oyuncunun yazdığı bekleme, geri dönme veya devam etme davranışı.
6. **Merkezin bilgisi.** Telemetri, son bildirilen konum ve zaman, konumu hiç iletilmemiş araçlar, kurtarma araması.

## Aşama 9 — Gelişmiş elektronik

1. **Otonom sürüş.** Sensörler ve firmware ile arazide sürüş.
2. **PCB tasarımı.** Bileşen yerleşimi, fiziksel boyut, üretim.
3. **Isı ve arıza.** Çalışma aralığı ve bedeli, arıza riski, dahili ve harici sensörler.
4. **Simülatör.** Ücretli test ortamı, ısı haritası, gecikme ve sinyal kesintisi denemeleri, komutun nerede kesildiğinin izlenmesi.
5. **Firmware lisansı.** Sürümleri kaydetme, seri üretim, şirketler arası alım satım.

## Aşama 10 — Üretim ve araştırma

1. **Üretim planı.** Malzeme, personel, tezgâh, vardiya, bitiş zamanı; istasyon kapasitesi.
2. **Yorgunluk ve kusur.** Fazla mesai ve kuralların etkisi; tasarım kusuru ile örneğe özgü üretim kusuru.
3. **Araştırma.** Teknoloji seviyeleri, tasarım puanı bütçesi.
4. **Entegre tasarımı.** CPU ve RAM için kaydırıcılı tasarım, ücretsiz deneme, ücretli simülasyon ve prototip, seri üretim.

## Aşama 11 — Rakip şirketler

Aşama 1’deki rakip prototipi ve filo bütçesi üzerine kurulur.

1. **Teklif ve kontrat dağıtımı.**
2. **Araç tasarlayan yapay zekâ.** Yük gereksinimlerinden parça seçen ve araç kuran sistem.
3. **Sürüş yapay zekâsı.** Arazide yol bulma ve engelden kaçınma.
4. **Olaylar.** Yakıtı biten veya devrilen rakip araç, kurtarma kontratları, rakibin tedarikçi veya taşeron olması. Uzaktaki araçlarda da bu olaylar fiziksel olarak oluşur.

## Aşama 12 — Dünya–Ay roket etabı

1. Transfer pencerelerinin N-cisim simülasyonundan hesaplanması.
2. Roket etabı, kalkış ve iniş noktaları, yük aktarımı (Aşama 1.7’deki deneme üzerine).
3. Yüzey aracı, roket ve varış aracı zinciri; şirketin tek etabı üstlenmesi.
4. **30 dakikalık Dünya günü.** Kalkış ve yörünge tasarımı bu günle yapılır: ekvatorda merkezkaç g’nin %17’si, doğuya kalkışta yörünge hızının yaklaşık %40’ı kazanılır, yer eşzamanlı yörünge yaklaşık 1,8 Dünya yarıçapındadır. Haberleşme uyduları bu yörüngeye göre yerleştirilir. Yüksek ileri sarma hızında Dünya’nın dönüşü kareler arasında örnekleme hatası (geriye dönüyor gibi görünme) gösterebilir; gerekirse görüntü bulanıklaştırılır veya dönüş ara değerlenir.

## Aşama 13 — Bütünleştirme ve sürüm

1. Yeni oyun ayarları: sermaye, stok, çalışan ve araç seçimi.
2. Öğretici akış ve denge.
3. Sürüm derlemesi.
4. **Sürüm koşulu:** Tasarım belgesinin bütün kabul senaryoları geçer; Ay’ın tamamına erişim ve bir saatlik sürüş performans bütçeleri içinde kalır.

## Araç zinciri

Görsel kalite ana hedef olduğu için içerik üretimi tekrarlanabilir olmalı: her model ve doku, kaynak dosyası ve onu üreten betikle birlikte saklanır.

| İş                                                                   | Araç                                                                                                                                                        | Durum                                                                     |
| -------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------- |
| Mekanik parçalar, araçlar, üs modülleri                              | Blender 5.2 LTS; `bpy` betikleri arka planda çalışır, resmî Blender Lab MCP canlı inceleme için                                                             | Kuruldu                                                                   |
| Tekrarlanan PBR malzemeler (regolit, alüminyum, ısı yalıtım folyosu) | Material Maker 1.8 (MIT), komut satırından dışa aktarım                                                                                                     | Kuruldu                                                                   |
| Taranmış kaya ve toprak dokuları                                     | Poly Haven ve ambientCG (CC0), API ile                                                                                                                      | Önerildi                                                                  |
| Ay renk ve yükseklik verisi                                          | NASA SVS CGI Moon Kit (16k renk, 64 piksel/derece yükseklik), `SourceData/` altında; gerekirse USGS LOLA 118 m DEM                                          | İndirildi                                                                 |
| Kaya ve yardımcı objeler                                             | Blender’da prosedürel üretim (geometry nodes / `bpy` betikleri), NASA verisi ve CC0 dokularla. Ücretli yapay zekâ üreticileri (Tripo, Meshy) kullanılmıyor. | Karar verildi                                                             |
| Unity içi doğrulama                                                  | Unity MCP (Ivan Murzak), Edit Mode / Play Mode testleri, Performance Testing paketi, sabit kamera ekran görüntüleri                                         | Kuruldu (Play Mode testleri ve ekran görüntüsü karşılaştırması yapılacak) |
| Model içe aktarma denetimi                                           | Ölçek, pivot, LOD, collider ve doku ayarlarını denetleyen `AssetPostprocessor`                                                                              | Yapılacak                                                                 |
| GPU incelemesi                                                       | RenderDoc                                                                                                                                                   | Önerildi                                                                  |

Nalana (Blender tabanlı, bulut yapay zekâlı modelleme uygulaması) değerlendirildi ve alınmadı: komut satırı, API veya MCP desteği yok, sonuçları tekrar üretilemiyor, kredi ile çalışıyor ve lisansı ticari dağıtım için belirsiz. Ayrıca GPL gereği yayımlaması gereken Blender çatalının bağlantısı çalışmıyor. Coplay paketi kaldırıldı (yerini Aura aldı; Unity MCP aynı işi yapıyor). Büyük doku ve model dosyaları için Git LFS gerekir: `.gitignore` şu an bütün `.png` dosyalarını dışarıda bırakıyor.

## Ay kayaları

Kayalar `Tools/Blender/lunar_rock.py` ile prosedürel olarak üretilir (12 varyant, üçer LOD, aşınma 0 köşeli – 1 yuvarlak). Unity’de `Tools > Rocks > Build Rock Library` menüsü malzemeleri ve `RockLibrary` asset’ini kurar. `RockField` (sahnede “Moon Rocks”) kayaları kameranın çevresinde hücre hücre üretir ve GPU instancing ile çizer. Aynı hücre her zaman aynı kayaları verir.

Dağılım `RockFieldSettings` içindeki yayımlanmış verilere dayanır:

- **Boyut dağılımı.** Kümülatif sayı N(≥D) bir kuvvet yasasıdır. 1 m altında üs −2 (Surveyor fotoğrafları), üstünde −2,5 (yörünge sayımları; literatürde −1,5 ile −3,6 arası). Ağ olarak çizilen en küçük kaya 0,1 m. Daha küçük parçalar zemin dokusuna aittir.
- **Arka plan.** LRO Diviner’a göre 1 m ve üstü kayalar yüzeyin ortalama %0,4’ünü kaplar (Bandfield 2011). Bu ortalamayı genç krater ejektası yükseltir, bu yüzden kraterler arası düzlükte %0,2 kullanılır. Bu, m² başına yaklaşık 0,0005 adet 1 m+ kaya ve 0,05 adet 0,1 m+ kaya demektir. Değer 2 km ölçekli gürültüyle 0,4–1,6 kat değişir. 15°–35° eğimlerde yoğunluk üç katına kadar çıkar.
- **Krater ejektası.** Ejektanın kaya bolluğu krater yaşıyla yaş^−0,46 oranında azalır ve yaklaşık 1 milyar yılda kaybolur (Ghent 2014). 10 milyon yaşındaki bir kraterin kenarında kaplama %8, üst sınır %30. Yoğunluk kenarda en yüksek, krater tabanında kenarın %30’u, dışarıda r^−3 ile azalır ve 5 krater yarıçapında biter. En büyük blok kenarda K·D^(2/3), K = 0,25, D krater çapı (Moore 1971). Örnek: 1 km çaplı krater için yaklaşık 25 m.
- **Sınırlar.** En büyük ağ sınıfı 12,8–25,6 m. Daha büyük bloklar için ayrı varyant gerekir. Çarpışma ve yol bulma araç aşamasında `RockField.QueryRocks` üzerinden eklenecek.

## Ay yüzeyi ışıklandırması

Proje Linear renk uzayında çalışır. Ay arazisi `SolarSystem/Lunar Regolith` gölgelendiricisini kullanır (`Assets/Graphics/Shaders/Moon.shader`). Eski malzemenin beyaz albedosu ve Blinn-Phong parlaklığı (shininess 256) kaldırıldı. Güneş yönündeki beyaz parlama bu parlaklıktan geliyordu.

- **Yansıma.** Lunar-Lambert fonksiyonu (McEwen 1991), L(g) katsayıları USGS ISIS’teki gibi. Karşıt konum parlaması Hapke biçiminde (B0 = 1, h = 0,07) ve exp(−0,5·g) ile birlikte ayın tümleşik faz eğrisine uyar: 90°’de 0,24. Aynı model C# tarafında `LunarPhotometry` içinde, testlerle birlikte.
- **Albedo ve renk.** Normal albedo yaylada 0,14, denizde (mare) 0,075. Denizler yüzeyin %16’sı (`MoonShading.mareSurfaceFraction`), ortalama ayın geometrik albedosuna (0,12) yakın. Renk, Ay’ın B−V değeri 0,92 ile Güneş’in 0,656 arasındaki farktan: doğrusal (1,106; 0,987; 0,815).
- **Güneş.** `SunShadowCaster` 128 klx ve 5772 K kullanır. URP’de pozlama ayarı olmadığı için yoğunluk pozlamayı taşır: E / (1,2·2^EV100) / π.
- **Pozlama.** `LunarSurfaceLighting` kameranın baktığı zemini ölçer (yansıyan ışık ölçeri, K = 12,5) ve tonemapper’ın orta grisi 0,18 için 0,79 EV açar. Sonuç güneşe sırtı dönük bakışta yaklaşık EV 13,9, yan bakışta EV 12. Apollo fotoğrafları 1/250 s’de f/11 ile f/5,6 arasında çekildi (EV100 15,5–13,6).
- **Ortam ışığı.** Atmosfer yok. Gölgeleri yalnızca aydınlık zeminden yansıyan ışık doldurur: ρ·I·sin(e)·(1 − n·yukarı)/2, küresel harmoniklerin ilk iki bandında. Yakın yüzeyde Dünya ışığı da bu sondaya eklenir (kayalar için). Pozlama ve ortam ışığı 2–20 km irtifada söner.
- **Tonemapping.** Neutral (ACES rengi kaydırıyordu).
- **Genç kraterler.** Uzay ayrışması taze regoliti zamanla koyulaştırır ve kızartır; ejektanın optik olgunluğu yaklaşık 1 milyar yılda çevresine eşitlenir (Grier ve ark. 2001), bu yüzden yalnız Kopernik dönemi kraterlerinin ışınları vardır. Krater yaşları kayalarla aynı kaynaktan gelir (`RockDistribution.CraterAge`, `MoonShading.craterAges`). Olgunlaşmamışlık exp(−yaş / 250 My). Eşiği (0,02) geçen kraterler (500’ün yaklaşık 145’i) bir tampon ile gölgelendiriciye gider. Albedo en fazla 1 + 1,2·I kat artar (taze ejekta olgun yüzeyin yaklaşık iki katı), kırmızılık %40 azalır. Sürekli ejekta örtüsü kenardan sonra r⁻³ ile azalır. Işınlar krater yarıçapının 4–30 katına uzanır (Tycho’nunki yaklaşık 35 kat). Işın gürültüsünün ince oktavları piksel boyutuna yaklaşınca ortalamasına söner.
- **Kayalar.** Kayalar arazinin ışık modelini paylaşır: `SolarSystem/Lunar Rock` (`LunarRock.shader`) ve `Moon.shader` aynı `LunarLighting.hlsl` dosyasını kullanır (lunar-Lambert, karşıt konum parlaması, Dünya ışığı, zemin yansıması). Önceden kayalar URP/Lit ile çiziliyordu: dokunun ortalama doğrusal parlaklığı ~0,10, renk nötr griydi ve (yukarıdaki katman hatası yüzünden) Güneş’i almıyorlardı; ekran görüntüsünde sıcak tonlu zeminin üstünde koyu gri lekeler gibi duruyorlardı. Şimdi doku yalnızca deseni verir: albedo = `_RockAlbedo` · (doku parlaklığı / dokunun ortalaması), renk zeminle aynı tayf tonundan. Albedo aşınmaya göre taze kayada 0,25, aşınmışta 0,17 (`LunarPhotometry.RockAlbedo`), olgun yayla toprağı 0,14’tür: kayalar üzerlerindeki toz örtüsü yüzünden zeminden biraz açıktır, LROC görüntülerinde taze bloklar çevrelerinden belirgin parlaktır. Taze kaya daha az kızıldır (ton kaybı 0,4·(1 − aşınma)), çünkü uzay ayrışması yüzeyi zamanla kızartır. `Build Rock Library` her varyant için doku ortalamasını GPU’da ölçüp malzemeye yazar. Ölçüm (kaya piksellerinde kaya/zemin ekran parlaklığı, kayalar açık ve kapalı iki kareden): Güneş 44° yanda 0,93, 19° yanda 0,88, 20° karşıda 0,95, 10° arkada (karşıt konum) 1,07, 2° ufukta 1,04, gece (Dünya ışığı) 0,93. Oran 1’in biraz altında kalır, çünkü kayaların gölgeli yüzleri de sayılır. Denizdeki kayalar aynı kaya/toprak karşıtlığını korur: albedo `LunarPhotometry.RockGroundScale(mare)` ile 0,075/0,14 oranına kadar düşer. Mare ağırlığı arazi gölgelendiricisindeki smoothstep’in aynısıdır (`LunarPhotometry.MareWeight`, eşik ve kenar genişliği arazi malzemesinden). `RockField` her kayanın altındaki biyom değerini LOD0 ağından okur (`MeshSurfaceSampler`, uv0.w) ve kayaları beş zemin düzeyine ayırır; her düzey `_GroundAlbedoScale` değerini bir MaterialPropertyBlock ile verir. Bir deniz noktasında (Güneş 24°) kaya/zemin oranı yayla albedosuyla 1,54, ölçekle 0,91. _Sınır:_ krater yaşı henüz kaya aşınmasını etkilemiyor: ejekta kayaları her zaman taze varyantlardan seçilir.
- **Eğimler.** 15–35° eğimli yamaçlar %25’e kadar parlaktır: aşağı kayan malzeme taze regoliti açıkta tutar.
- **Yakın doku.** Ağ çözünürlüğünün (yaklaşık 230 m) altındaki küçük kraterler için `Craters.tif` normal haritası nesne uzayında, metre ölçeğinde 420 m ve 37 m karolarla üç düzlemli yansıtılır (whiteout karışımı, güç 0,4 ve 0,3). Doku koordinatı Ay merkezinden değil, kameraya yakın bir başlangıçtan ölçülür: `CelestialBodyGenerator` her kamera çiziminden önce kamerayı 1024 m’lik ızgaraya yuvarlar, başlangıcı `_DetailOriginWS` olarak, her karo ölçeğinin kesirli karo konumunu `_DetailOriginTiles` olarak (double ile hesaplanmış) verir. Önceden koordinat merkezden yaklaşık 5·10⁴ karo uzaktaydı; float adımı orada birkaç teksel olduğu için normaller bloklanıyordu, doku da Point filtreliydi. Düşük Güneş’te zeminde görülen bloklu siyah lekeler buydu, gölge haritası değil: ışığın gölgeleri kapatılınca koyu piksel oranı değişmedi, detay normali kapatılınca %14’ten %9’a düştü. Şimdi doku trilinear (aniso 8) ve bikübik (dört bilineer örnekle B-spline) örneklenir; kalan koyu alanlar Güneş’e sırtı dönük krater duvarlarıdır.
- **Yıldızlar.** Her yıldızın gerçek kadiri var: log10 N(<m) = 0,95 + 0,45m (6,5 kadirden parlak yaklaşık 8000 yıldız), en parlağı Sirius (−1,46). Aydınlanma E = 2,54·10⁻⁶·10^(−0,4m) lüks. Gölgelendirici bunu pozlamayla çarpıp piksel katı açısına böler, yani aydınlık yüzeyle aynı birimde çizer. Yıldızlar sonsuzdaki birkaç piksellik noktalar olarak uzak düzlemde, derinlik testiyle çizilir; gezegenler ve arazi onları örter. Eski parlaklık hilesi (arka plan rengine göre söndürme) ve çift çizim kaldırıldı.
- **Uzayda pozlama.** `SunShadowCaster` görüşteki en parlak güneşli cismi ölçer (gezegen albedosu 0,3, Ay 0,12, Güneş kendi parlaklığıyla). Cisim 2–40 piksel çapa büyüdükçe ölçüme hâkim olur; görüşte güneşli cisim yoksa pozlama karanlık gök değerine (EV −5) açılır. Ufkun altındaki cisimler (gece tarafında Güneş) başka bir cismin arkasında kaldığı için sayılmaz. Sonuç: derin uzayda ve gece tarafında yıldızlar görünür, aydınlık yüzeye veya güneşli bir gezegene bakarken görünmez. Pozlama `_CameraExposure` genel gölgelendirici değeri olarak yayınlanır.
- **Parlama ve göz uyumu.** Uzayda saçılan hava olmadığı için parlama yalnızca mercekten ve gözden gelir; enerjinin ~%1–3'ü kadardır, aşırı pozlanmış bir gezegenin kenarı keskin kalır, Güneş'in parlaması birkaç derecede söner. Bu yüzden URP Bloom'un girişi 6'da kırpılır (önceden 65472), yoğunluk 0,1, scatter 0,5'tir; Güneş gölgelendiricisinin çıkışı 1000'de kırpılır. Önceki ayarla yıldız pozlamasındaki bir gezegen ekranın yarısını kaplayan bir sise dönüşüyordu. Pozlama bir kameranın otomatik pozlaması gibi asimetriktir: aydınlığa 0,15 s, karanlığa 0,5 s zaman sabitiyle. Gözün tam karanlık uyumu dakikalar sürer; onu izlemek her gezegen bakışından sonra yıldızları o kadar süre gizlerdi. 1,5 s'de yıldızlar oyuncuya fazla yavaş geliyordu. Ölçer, diskin kadrajdaki payını disk konisindeki yönleri tek tek ekrana izdüşürerek bulur: kadraj kenarında perspektif diski açısal yarıçapının çok ötesine uzatır, merkezi kadraj dışında kalan bir gezegen ekranın bir dilimini kaplayabilir. Önceki doğrusal yaklaşım bu dilimi görmüyor, pozlama karanlık göğe düşüyor ve Dünya beyaza patlıyordu. Her örnek, gördüğü yüzey noktasının parlaklığını da verir: Ay için lunar-Lambert (gece yüzünde Dünya ışığıyla birlikte), gezegenler için Lambert, Güneş için disk parlaklığı. Ölçer en parlak örneğin yüzde birinden parlak örneklerin ortalamasını alır: güneşli kısım görünüyorsa onu, görünmüyorsa Dünya ışığını. Böylece yarım ay dolunaydan ~3 durak açık pozlanır, bir otomatik pozlamanın yapacağı gibi. Önceki ölçer her evrede dolunay parlaklığını varsayıyordu; yakından bakılan yarım Ay koyu kalıyor, Dünya ışığıyla aydınlanan gece yüzü ise EV −5'te beyaza patlıyordu. Pozlama denetimi (`.ai-game-dev/snippets/ExposureAudit.cs`) Dünya ve Ay çevresinde 1,5/5/30 yarıçap, üç Güneş açısı ve üç kadraj konumunda kırpılmayı, aydınlık kısmın ortancasını ve gök parlaklığını ölçer. Bulutsuz okyanusun ortancası ~25–30'dur, Blue Marble'daki açık okyanus kadar.
- **Güneş parlaması.** Gözün içindeki saçılmanın oluşturduğu peçe `SunGlare` ile çizilir. Formül CIE 146:2002 genel yeti kaybı parlama denklemidir (Vos ve van den Berg): L/E = 10/θ³ + (5/θ² + 0,1p/θ)(1 + (yaş/62,5)⁴) + 0,0025p, θ derece, E göz bebeği düzlemindeki aydınlanma. Varsayılan göz 30 yaşında ve orta pigmentli (p = 0,5); 5°–15° arasında bu yaklaşık 7/θ²'dir, Güneş ışığının ≈%6'sı. Önce k = 3 ile düz 1/θ² kullanılmıştı; Gemini ve GPT ikisi de bunun genç bir göz için ~2,5 kat zayıf olduğunu, kaplamalı bir kamera merceğine denk geldiğini söyledi. Kaş ve göz kapağı gölgesi piksel başına kesilmez, E'ye işlenir: E = 128 klx · cos(bakış–Güneş açısı) · gölge (55°–85° arasında söner) · diskin görünen payı. Peçenin yalnızca yakın kısmı ışık olarak çizilir: exp(−(θ/20°)²) ağırlığıyla ve sabit 0,0025p terimi olmadan. CIE denklemi kontrast kaybını verir; kaynaktan uzaktaki geniş, düz peçeyi yerel uyum ve açıklık sabitliği siyah zemin sayar, gök yine siyah görünür, yalnızca sönük yıldızlar kaybolur (Spencer ve ark. 1995; Ritschel ve ark. 2009). Gemini ve GPT de böyle söyledi: Güneş 65°–75° yandayken tüm ekranı kaplayan gri pus yanlıştı. 25°–35° arasında smoothstep ile kesmek de halka bıraktı; Gauss sönümü bırakmaz. Peçenin tamamı (60°–100° arasında sönerek) gözün uyumunu yükseltir: `SunGlare` görüş alanındaki ortalama peçe parlaklığını 5×5 ışınla hesaplar, `SunShadowCaster` bunu ortalama ölçer gibi (K = 12,5) pozlamaya taban yapar; pozlama yüksek kalır, yıldızlar gizlenir. GPT tabanı kaldırıp yalnızca yıldız eşiğini yükseltmeyi önerdi; taban kalmasa Güneş kadrajın hemen dışındayken yakın hale yine beyaza patlar. Bu olmadan Güneş kadrajdan çıkar çıkmaz ölçüm karanlık göğe (EV −5) geçiyor, peçe beyaza patlıyordu. EV 16'da Güneş'in ~2° yakını beyaza doyar (beyaz çekirdek ~4° çapında; 0,54°'lik disk 13 pikseldir, bloom katkısı küçüktür); bu, o pozlamada gerçek gözde de böyledir. Kamerada dithering açıktır; kapalıyken halede 8 bitlik bantlar görünüyordu. Güneş diski başka bir gökcismince örtüldükçe parlama oranla azalır, gölgede tamamen kapanır.
- **Dünya ışığı.** Dünya’yı geometrik albedosu 0,367 olan bir Lambert küresi sayarız: E = 0,367·E☉·(R⊕/d)²·Φ(α), Φ(α) = (sin α + (π − α) cos α)/π. Tam Dünya’da (yeni Ay) bu ~12,9 lükstür; ölçülen Dünya ışığı da 10 lüks mertebesindedir. Renk güneş ışığından biraz mavidir. `LunarSurfaceLighting` yönü ve rengi `_EarthshineDirection` / `_EarthshineColor` olarak yayınlar. Regolit ve kaya gölgelendiricileri bunu Güneş’le aynı lunar-Lambert modeliyle uygular. Gece tarafında yüzey ölçeri Dünya ışığıyla aydınlanan zemini ölçer (tam Dünya altında EV ≈ 0, uzun pozlamalı bir fotoğraf gibi). Görüşteki parlak cisimler (Dünya) yine sayılır. Gölge haritası ufkun altındaki Güneş’i küçük kayalardan uzak tutamadığından, Güneş ufkun altındayken kayaların rendering layer’ı (bit 1) güneş ışığından çıkarılır. URP ışığın katmanlarını `Light.renderingLayerMask`’tan değil `UniversalAdditionalLightData.renderingLayers`’tan okur; önceki kod yalnız ilkini değiştiriyordu, güneşin maskesi hep 1 kaldı ve URP/Lit kayalar gündüz de Güneş’i hiç almadı. Dünya ışığının gölgesi yoktur.
- **Ay ışığı.** Dünya’nın gece tarafı Ay’ın gerçek yönünden ve evresinden aydınlanır: E = 0,12·E☉·(R☾/d)²·10^(−0,4·Δm), Δm = 0,026|α| + 4·10⁻⁹·α⁴ (α derece, Allen’ın Astrophysical Quantities’indeki gözlenen evre eğrisi). Dolunayda ~0,31 lüks (ölçülen 0,1–0,3), dördünde bunun ~%9’u, yeni ayda sıfır. Üstüne aysız gecenin yıldız ve hava ışıması (~0,002 lüks) eklenir. `LunarSurfaceLighting` yönü ve değeri `_MoonlightDirection` / `_MoonlightIlluminance` / `_NightSkyIlluminance` olarak yayınlar; arazi ve okyanus gölgelendiricileri bunu Lambert olarak uygular, okyanus artık gece tarafında simsiyah değil, albedosu kadar koyudur. Uzay ölçeri gezegenin gece yüzünde ay ışığını da sayar: dolunay altında Dünya’nın gece yüzü EV ≈ −3’te, uzun pozlamalı fotoğraflardaki gibi gündüz renginde görünür; yeni ay ve dördünde pozlama karanlık göğe (EV −5) kalır, zemin koyu, şehir ışıkları baskındır. Önceki sabit 0,1 lüks her evrede ve her yönden aynıydı.
- **Gece görüşü.** Kamera ölçeri karanlık sahneyi orta griye çeker; ay ışığındaki Dünya bu yüzden gündüz gibi görünüyordu (uzun pozlamalı bir fotoğrafta da öyle görünür: Artemis II’nin “Hello, World” karesi EV100 −3’tür). Göz böyle görmez. İki adım ekledik. (1) Gece anahtarı: 1 cd/m² altındaki uyum parlaklığında pozlama Krawczyk’in uyarlanabilir anahtarını izler, k = 1,03 − 2/(2 + log10(La + 1)), gündüz anahtarı 0,18’e oranla (`SunShadowCaster.NightKeyStops`). EV100 2,5 üstünde etkisi yoktur, karanlık gökte (EV −5) ~2,5 durak koyulaştırır. Yıldızlar `_StarExposure` ile bu anahtarsız uyum pozlamasını kullanır: anahtar yaygın yüzeylerin nasıl göründüğünü anlatır, yıldız ise bir noktadır ve görünürlüğü gözün uyumlu eşiğine bağlıdır. (2) Mezopik görme: `SolarSystem/Mesopic Vision` tam ekran geçişi (URP Full Screen Pass, son işlemden önce) her pikselin sahne parlaklığına göre rengi azaltır. CIE mezopik aralığı 0,005–5 cd/m²’dir; log10 parlaklıkta smoothstep ile renk tutulur, yerine çubuk hücre duyarlığıyla ağırlıklı gri gelir (Purkinje kayması), yalnızca geçişte hafif soğuk ton. Ay ışığındaki zemin (~0,01 cd/m²) neredeyse gri, şehir ışıkları (1 cd/m²) rengini çoğunlukla korur. Gemini ve Codex ile tartışıldı; ikisi de bu yolu önerdi.
- **Dünya ve Güneş malzemeleri (Linear).** Güneş `SolarSystem/Sun Photosphere` gölgelendiricisini kullanır: diskin ortalama parlaklığı 1,6·10⁹ cd/m², kenar kararması u = 0,6, renk 5772 K, değer `_CameraExposure` ile çarpılır; disk her pozlamada beyaza doyar ve bloom verir. Önceki malzeme URP Lit idi, sabit emisyonu pozlamadan bağımsızdı. Dünya arazisinde sabit gece rengi, pozlamadan bağımsız şehir ışıkları ve 0,5 merkezli kontrast kaldırıldı: gece tarafı ay ışığı (aşağıda) ve şehir ışığı (1 cd/m²) olarak `_CameraExposure` ile çarpılır, kontrast 0,18 orta gri etrafında çarpımsal uygulanır. Okyanus artık ışık rengiyle çarpılır ve yarı-Lambert yerine Lambert kullanır, böylece gece tarafını aydınlatmaz. Veri dokuları (Dünya normal haritaları, göl maskesi, gürültü, kıyı haritası) sRGB’den çıkarıldı; Linear uzayda gama açılımı onları bozuyordu.
- **Eksikler.** Dünya’da bulut ve atmosfer yok (atmosfer efekti URP’de çalışmayan `OnRenderImage` zincirinde). Bu yüzden Dünya, 0,3 albedo için ölçülen pozlamada biraz koyu görünür. Dünya renk karolarının bazıları (yeşil olanlar) diğerleriyle renk olarak uyuşmuyor; bu doku içeriği sorunu. Eski `_CraterRay` dokusu ve ejekta UV’leri artık kullanılmıyor.

## Aşamalar arası işler

- **Test.** Her aşamanın kabul senaryoları otomatik teste dönüştürülür.
- **Performans.** Aşama 2’de tanımlanan bütçeler her aşamada ölçülür.
- **Belge.** Tasarım belgesinin §9 bölümündeki açık konular, ilgili aşama başlamadan kararlaştırılır.

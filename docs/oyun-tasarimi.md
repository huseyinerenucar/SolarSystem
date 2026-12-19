# SolarSystem — Oyun tasarımı

Oyunun adı **So!ogistics**’tir (§1). Oyuncu bir ülkeye bağlı, Ay’da çalışan bir nakliye şirketi kurar. Temel karar, belirli bir yükü iki nokta arasında hangi araçla, kaç seferde, ne kadar sürede ve hangi maliyetle taşıyacağıdır. Aynı araç ve çalışanlar hem şirket üssünü ikmal etmek hem de müşterilere hizmet vermek için kullanılır. İlerleyen aşamalarda oyuncu, yüzey araçlarına ve roketlere farklı taşıma etapları verebilir.

Bu belge **hedeflenen oynanışı** tanımlar. Bunların ne kadarının yapıldığı [yol haritasında](yol-haritasi.md) yazar. Kurulum ve mevcut kontroller [README](../README.md), kodun bugünkü mimarisi [geliştirici rehberi](../CLAUDE.md) içindedir. Aşağıdaki örnekler kuralların nasıl oynanabileceğini gösterir. Henüz kararlaştırılmamış ayrıntılar son bölümde toplanmıştır.

## Oyun yapısı, ölçek ve zaman

- **Tek oyunculu.** Her ülkenin tek bir şirketi vardır; oyuncunun seçmediği 14 ülkenin şirketini yapay zekâ yönetir (§2). Kayıt yereldir.
- **Ölçek.** Güneş, Dünya ve Ay sahnedeki gibi 1:48 ölçeklidir; araçlar ve yükler gerçek boyuttadır. Ay’ın çevresi yaklaşık 227 km’dir. 1,7 m yükseklikten ufuk yaklaşık 350 m’dedir, bu yüzden yüzey eğriliği belirgindir ve uzaktan kontrol için röle ağı erkenden gerekir.
- **Harita.** Ay yüzeyinin tamamı oyunun başından itibaren erişilebilirdir. Tipik bir sefer 1× hızda bir saat veya daha uzun sürer; Ay’ın öbür ucuna 15 km/s hızla yaklaşık 7,5 saatte gidilir.
- **Gün ve gece.** Gün ışığını N-cisim simülasyonu belirler. Ay, Dünya’ya kütleçekimsel olarak kilitlidir: dönüşü yörüngesine eşittir. Bu ölçekte bir Ay günü yaklaşık 4 Dünya günü, gece yaklaşık 2 gün sürer. Dünya yakın yüzden gökte sabit görünür, uzak yüzden hiç görünmez; uzak yüzde Dünya ile haberleşme röle uydusu gerektirir. İleride roket transfer pencereleri de aynı simülasyondan hesaplanır.
- **Dünya’nın günü.** Dünya’nın günü 1:48 oranında kısaltılmış hâliyle yaklaşık 30 dakikadır; böylece oyuncu bir oyun oturumunda Dünya’da gün geçişlerini görür. Yörünge süreleri ise yalnızca √48 ≈ 6,9 kat kısalır, bu yüzden Dünya yörüngelere göre yaklaşık 7 kat hızlı döner. Sonuçları bilerek kabul edilir: ekvatorda merkezkaç yerçekiminin yaklaşık %17’sidir; doğuya fırlatma yörünge hızının yaklaşık %40’ını kazandırır; eş zamanlı (durağan) yörünge yaklaşık 1,8 Dünya yarıçapındadır. Roket etabı ve haberleşme uyduları bu değerlere göre tasarlanır.
- **Zaman.** Şirket saati her an duraklatılabilir. Oyuncu bir aracı sürerken saat 1× akar. Gözetimsiz seferler, üretim, tüketim ve rakip işleri olay tabanlı ileri sarılır; kaynak uyarısı, arıza veya bağlantı kaybı gibi bir olayda ileri sarma durur. Araç fiziği hızlandırılmış adımla çalıştırılmaz.
- **Kontrol.** Sürücülü bir araç doğrudan sürülür. Uzaktan ve otonom sürüş donanım, yazılım ve haberleşme gerektirir (§8).
- **Enerji.** Güneş paneli, batarya, yakıt hücresi ve küçük nükleer kaynak birer parçadır; her birinin kütlesi, maliyeti ve gece davranışı farklıdır. Araçlar şarj veya yakıt ikmali ister. Ay gecesi bir planlama kısıtıdır.
- **Ekonomi.** Gelir kontratlardan ve madencilikten gelir (§4). Düzenli giderler maaş ve fazla mesai ücreti, üs ve araç bakımı, oksijen, yiyecek, su ve enerji tüketimidir. Oyuncu kredi alabilir; ödenemeyen borç iflasa yol açar.
- **Kapsam.** İlk sürüm belgedeki bütün sistemleri hedefler. Bütün sistemler ve oyuncuyla aynı kurallara bağlı rakipler geliştirme süresini en çok etkileyen kararlardır.

## 1. Açılış, ana menü ve dil

- **Logo.** Açılışta WordArt’a benzeyen bir yazıyla “So!ogistics” görünür. “!” işareti bir l’ye benzer; yazı hem “Sologistics” hem “So! Logistics” diye okunabilir. İşaretin küçük l’ye mi büyük L’ye mi benzeyeceği henüz seçilmedi.
- **Ana menü.** Standart bir ana menüdür (yeni oyun, kayıt yükleme, ayarlar, çıkış). Arka planda oyun içinden, hafif bulanık bir Ay görüntüsü ve hareket eden çeşitli uzay araçları görünür. Düğmeler mevcut zaman düğmeleriyle aynı görünümdedir (buzlu cam, seçili düğme yeşil).
- **Dil.** Windows’un dili oyunda varsa oyun o dille açılır, yoksa İngilizce açılır. Dil ayarlardan değiştirilebilir.

## 2. Yeni oyun: karakter, şirket ve ülke

**Yeni Oyun** sırasıyla karakter oluşturmayı, şirket kurmayı ve ülke seçimini açar; ardından oyun eğitimle başlar (§3).

### Karakter

Oyuncunun karakteri şirketin başındaki kişi ve şirketin ilk çalışanıdır. Oyuncu kadın veya erkek seçer; bu seçim yalnızca görünüşü değiştirir. Yetenekler **sabit bir puan havuzundan** dağıtılır ve oyun içinde deneyimle artar. Karakter ilk çalışan olduğu için yetenekler en çok teknoloji geliştirmenin ve yeni araç üretiminin hızını ve kalitesini etkiler.

| Yetenek                  | Etkisi (öneri)                                                                              |
| ------------------------ | ------------------------------------------------------------------------------------------- |
| Karizma                  | Şirketin dışına: kontrat pazarlığı, yatırımcılar, ülkelerle ilişkiler                       |
| Elektrik-elektronik müh. | Güç sistemleri, batarya ve sensör araştırmasının hızı; araç elektroniğinin kalitesi         |
| Bilgisayar mühendisliği  | Kontrol yazılımı ve otonom sürüş araştırması (§8); siber güvenlik                           |
| Makine mühendisliği      | Şasi, süspansiyon, motor ve hareketli parçaların kalitesi; araç üretim hızı                 |
| Sosyal iletişim          | Şirketin içine: çalışanların istekleri ve morali, işe alma; yardım isteğinin kabul edilmesi |
| Sürüş                    | Karakter sürerken aracın daha az aşınması; test sürüşlerinin araç ayarına katkısı           |

_Öneri:_ Her yetenek 1–10 arasındadır, hepsi 1’den başlar ve oyuncu 18 puan dağıtır. Havuzun büyüklüğü ve deneyimin artış hızı açık.

### Şirket ve ülke

Oyuncu şirketin adını ve bağlı olduğu ülkeyi seçer. Ülke seçilince altında oyunun zorluğu ile o ülkenin oyun başındaki dostları ve rakipleri yazar. Her ülkenin Ay’da bir şirket üssü vardır.

Zorluğu para, teknoloji, Ay’daki konum, Ay üssünün gelişmişliği, çalışanların istekleri ve ülkeye özgü artılar belirler; ülke seçimi bunların başlangıç değerlerini değiştirir. Kolay ülkelerin şirketleri diğerlerinden yalnızca bir iki teknoloji öndedir. **Konumların değeri zamanla değişir:** başta en iyi sanılan bölgeler en iyi çıkmayabilir.

İlişkiler karşılıklıdır (A, B’nin rakibiyse B de A’nın rakibidir) ve oyun boyunca değişebilir (§4). Başlangıç ilişkileri gerçek dünyadaki iki Ay bloğuna dayanır: ABD’nin öncülüğündeki Artemis Anlaşmaları ve Çin ile Rusya’nın ILRS projesi (Güney Afrika da katıldı). Blokların içinde bölgesel ve ticari rekabetler vardır.

| Ülke                      | Zorluk    | Başlangıç dostları            | Başlangıç rakipleri     |
| ------------------------- | --------- | ----------------------------- | ----------------------- |
| ABD                       | Kolay     | İsrail, Kanada, Avustralya    | Çin, Rusya              |
| Çin                       | Kolay     | Rusya, Güney Afrika, Brezilya | ABD, Hindistan, Japonya |
| Rusya                     | Kolay     | Çin                           | ABD, ESU, Kanada        |
| ESU (Avrupa Uzay Birliği) | Kolay     | Kanada, Japonya               | Rusya                   |
| Hindistan                 | Orta      | Japonya, BAE                  | Çin                     |
| Japonya                   | Orta      | ESU, Hindistan, Avustralya    | Çin, Güney Kore         |
| Güney Kore                | Orta      | BAE, Türkiye                  | Japonya                 |
| Birleşik Arap Emirlikleri | Orta      | Hindistan, Güney Kore         | Suudi Arabistan         |
| Kanada                    | Zor       | ABD, ESU                      | Rusya                   |
| Avustralya                | Zor       | ABD, Japonya                  | Brezilya, Güney Afrika  |
| Türkiye                   | Zor       | Güney Kore, Suudi Arabistan   | İsrail                  |
| İsrail                    | Zor       | ABD                           | Türkiye                 |
| Brezilya                  | Aşırı zor | Çin, Güney Afrika             | Avustralya              |
| Suudi Arabistan           | Aşırı zor | Türkiye                       | BAE                     |
| Güney Afrika              | Aşırı zor | Çin, Brezilya                 | Avustralya              |

### Ülke artıları ve ilk araçlar

Ülke artıları ekonomi ve teknoloji tarafındadır; araç fiziğini değiştirmezler. Zor ülkelerin artıları bilerek dardır. İlk araçların her birinin bir artısı ve bir eksisi vardır; üretim kolaylığı ve süresi de dengenin parçasıdır. **Her başlangıç aracı eğitimin ilk kargosunu taşıyabilir.**

| Ülke            | Ülke artısı                                                                            | İlk araç                | Aracın artısı                                                       | Aracın eksisi                                       | Üretim     |
| --------------- | -------------------------------------------------------------------------------------- | ----------------------- | ------------------------------------------------------------------- | --------------------------------------------------- | ---------- |
| ABD             | Fırlatma maliyeti düşük, yük kapasitesi yüksek                                         | İnsanlı, 2 kişilik      | Geniş kargo kasası, hızlı                                           | Enerji tüketimi yüksek; yaşam desteği menzili kısa  | Orta       |
| Çin             | Araç ve modül üretimi hızlı ve ucuz                                                    | İnsansız, 6 tekerlek    | Ucuz; ikinci araç erken üretilir                                    | Yavaş                                               | Kolay      |
| Rusya           | Dayanıklı araçlar, ucuz bakım ve onarım; nükleer güç (RTG) erken açılır                | İnsansız, 8 tekerlek    | Çok dayanıklı; RTG ısıtıcıyla geceyi atlatır                        | Ağır, yavaş, kargosu az                             | Zor, yavaş |
| ESU             | Araştırma hızlı; dostlardan daha çok ortak kontrat                                     | İnsanlı                 | Modüler kasa (kargo ya da sensör), iyi süspansiyon                  | Onarımı pahalı                                      | Orta-zor   |
| Hindistan       | İşletme ve maaş giderleri düşük; kutup keşfi kolay                                     | İnsansız, hafif         | Çok ucuz, güneş panelli                                             | Kargosu küçük, gövdesi ince                         | Çok kolay  |
| Japonya         | Hassas iniş; robotik bakım                                                             | İnsanlı, basınçlı kabin | İnsanlı araçlar içinde en uzun menzil                               | Ağır, pahalı                                        | Zor, yavaş |
| Güney Kore      | Batarya kapasitesi ve şarj hızı yüksek                                                 | İnsansız                | Büyük batarya, uzun menzil                                          | Soğukta batarya verimi düşer, şarjı uzun            | Orta       |
| BAE             | Başlangıç fonu yüksek, ucuz kredi; yabancı uzmanı kolay işe alır                       | İnsansız, küçük         | İyi kamera ve sensörler; bölgelerin gerçek değerini erken görür     | Kargosu çok küçük                                   | Kolay      |
| Kanada          | Yükleme ve boşaltma hızlı; kurtarma operasyonları ucuz                                 | İnsanlı                 | Robot kol: kargoyu kendisi yükler, başka araçları çekip kurtarır    | Kol ağır ve enerji harcar                           | Zor, yavaş |
| Avustralya      | Kaynak çıkarma verimli; otonom maden araçları ucuz                                     | İnsansız                | Kepçeyle yüzeyden kaynak toplar                                     | Yavaş, engebede zorlanır                            | Orta       |
| Türkiye         | İnsansız araç yazılımı hızlı ve ucuz gelişir; rakiplerle ilişki yavaş bozulur          | İnsansıza yakın         | Kısmi otopilot: sinyal kesilince rotayı kısa süre sürdürür          | Sensör hasar alınca otopilot kapanır; gövdesi hafif | Orta       |
| İsrail          | Siber güvenlik: sabotaja ve araç ele geçirmeye dayanıklı; elektronik araştırması hızlı | İnsansız, kompakt       | Şifreli iletişim; uzaktan ele geçirilemez, röle sızmasına dayanıklı | Kargosu az, parçaları pahalı                        | Zor, yavaş |
| Brezilya        | Fırlatma yakıtı ve maliyeti düşük (ekvatora yakın üs)                                  | İnsanlı                 | Basit, ucuz, onarımı kolay                                          | Yavaş, süspansiyonu zayıf                           | Çok kolay  |
| Suudi Arabistan | Yakıt ve enerji ucuz                                                                   | İnsanlı                 | Yakıt hücresiyle uzun enerji                                        | Yakıt ikmali gerekir, ağır                          | Orta-zor   |
| Güney Afrika    | Cevher işleme verimli; değerli metaller daha çok kazandırır                            | İnsansız                | Spektrometreyle değerli metal tespit eder                           | Yavaş, kargosu küçük                                | Orta       |

**İnsanlı ve insansız araçlar.** İnsanlı araç insanın sürüş becerisini kullanır, ama insanı riske atar; oksijen, su ve besin taşır ve bunlar bitmesin diye çok uzağa gidemez (§9). İnsansız araç insanı riske atmaz ve yaşam desteği taşımadığı için uzağa gidebilir; buna karşılık iletişim sağlanmalı ve araç doğru şekilde otonomlaştırılmalıdır (§8). İnsanlı araçta kamera aracı dışarıdan gösterir; insansız araçta görüntü aracın üzerindeki kameranın yerinden gelir. İnsansız başlangıç araçlarında kamera, haberleşme ve uzaktan sürüş yazılımı hazır gelir.

## 3. Şirket, üs ve eğitim

Oyuncu ülkesinin Ay’daki şirket üssüyle başlar. Üssün oksijene, yiyeceğe, personele ve araç üretim malzemelerine ihtiyacı vardır. Personel sayısı hem tüketimi hem üretim kapasitesini etkiler. Oyuncu başka üslerden kaynak satın alabilir, kendi aracıyla getirebilir veya taşımayı başka bir şirkete verebilir. Kapasite, zaman ve kaynaklar uygunsa tek yolculukta birden fazla kontrata ve kendi üssünün ikmaline hizmet edebilir.

Başlangıç koşulları ülkeye göre değişir (§2). Başlangıçta küçük bir Ay üssü, sınırlı stok, az çeşitte temel araç parçası ve ülkenin sökülüp değiştirilebilen başlangıç aracı vardır.

**Eğitim atlanamaz.** Şirket kurulunca oyun bir eğitimle başlar. Eğitim Ay’daki diğer ülkelerin şirketlerini, oyuncunun üssünü ve başlangıç aracını gösterir. Oyuncu aracı kendisi sürer.

1. **İlk kontrat.** Dost bir ülkenin şirketi basit bir kontrat teklif eder; eğitim onu kabul ettirir. Oyuncu katı, kolay taşınan bir kargoyu üssün yakınındaki bir noktaya götürür. Başlamadan önce aracı değiştirmesi gerekmez.
2. **Araca sığmayan kargo.** Eğitim bitmeden ikinci bir kargo kontratı gelir; bu kargo mevcut araçla taşınamaz. Bugünkü seçim: dost bir şirketin 1,2 m genişliğindeki röle anteni sandığı; gereken parça tedarikçinin yük rafıdır.
3. **Parça satın alma.** Eğitici, ilk kontratın parasıyla gerekli parçayı düşman olmayan bir şirketin üssünden ya da deposundan aldırır.
4. **Parçayı getirme.** Oyuncu parçayı aracıyla alıp üsse döner (§6: satın alınan parça taşınana kadar atölyeye girmez).
5. **Montaj ve teslimat.** Parça, eğiticinin yönlendirmesiyle garaj ekranında araca takılır; ikinci kargo taşınır.
6. **Üs geliştirme ve teknoloji.** Kazanılan parayla üste temel ve basit bir şey geliştirilir; bu geliştirme bir teknolojiyi açar. Eğitim burada biter. Neyin geliştirileceği açık (§11).

Eğitimden sonraki işlerde görevin başarısı belirli bir parçayı takmaya değil, yükü güvenle taşıyabilmeye bağlıdır. Oyuncu yükü önceden inceleyebilir ve çözümü mevcut modüler parçalarla kurabilir; örneğin uzun bir kiriş için desteklerin arası açılır.

## 4. Kontratlar ve rekabet

Oyuncu kontrat seçerken yük türünü, miktarını veya tekil yükün ölçülerini, çıkış noktasını, teslim alanını, ödemeyi ve varsa süre şartını görebilmelidir. **Sefer sayısını tamamen oyuncu belirler.** Örneğin 10 ton su, bir tankerle tek seferde, küçük bir araçla birkaç seferde veya birden fazla araçla taşınabilir. Teslim edilen miktar kalan talepten düşer. Tek parça bir yükün boyutları ise araca fiziksel bir sınır koyar.

Normal kontratta aktarım otomatiktir. **Yükü işaretli teslim alanına getirmek yeterlidir.** Yük araç üzerindeyken teslim edilebilir. Ödeme yükün durumuna ve süreye bağlıdır: hasarlı yük hasar oranında kesinti alır, kaçan sıvı veya gaz teslim edilen miktardan düşer, erken teslim ek ödeme getirir ve gecikme ödemeyi azaltır. Alana ulaşan her miktar bir kez sayılır ve kalan talebi aşan kısım ödenmez. Oyuncudan istasyona uygun bağlantı araması, tanktan elle sıvı aktarması veya kasayı vinçle indirmesi beklenmez. Vinç, çekici, rampa veya tutucu kullanmak, devrilmiş bir aracı kaldırmak gibi özel görevlerde anlam kazanır.

Rakip şirketler de araç çalıştırır, kontrat alır ve işi daha verimli, düşük maliyetle tamamlamak için yarışır. Rakipler oyuncuyla aynı kurallara bağlıdır: araçlarını aynı kurallarla tasarlar ve sürer. Aynı şirket bir işte rakip, başka bir işte tedarikçi veya taşeron olabilir. Yakıtı biten veya devrilen bir rakip aracın yükünü kurtarmak, sahadaki olaydan doğan acil bir kontrat örneğidir. Oyuncunun kendi şirketi de yardım satın alabilir. Dünya ile Ay arasındaki ve ileride gezegenler arası nakliyede yüzey aracı yükü kalkış noktasına getirir, roket gezegenler arası etabı üstlenir, varışta başka bir araç son teslimatı yapar. Şirket bu zincirin tek etabını da üstlenebilir.

**Uzaktaki araçlar.** Otonom çalıştığı doğrulanmış bir araç, yakınında başka bir araç yokken ayrıntılı fizikle sürülmez. Yükü, aracın o arazide ulaşabildiği hızla rota boyunca taşınmış sayılır. Haberleşme, önüne çıkan yeni bir engel, yakıt ve arıza gibi durumlar araç hareket ettiriliyormuş gibi doğru hesaplanır ve sonucu uygulanır. Bir araç, kendisine verilen bir işi sürücü müdahalesi olmadan baştan sona yaptığında ve bu sırada kendi ihtiyaçları (elektrik, yakıt vb.) karşılandığında o iş için otonom çalıştığı doğrulanmış sayılır; örneğin bir üsten ötekine oksijen getirip su götürmek. Doğrulama işe bağlıdır: araç doğrulandığı işi fiziksiz yapabilir. Araç ekranda görünebilecek uzaklığa girince, ya da oyuncu onu kamerayla izleyince, fiziğe döner ve hareketi görünür. Görünme, kameranın baktığı yöne değil uzaklığa ve ufka göre değerlendirilir; böylece kamera dönünce araçlar fiziğe geçmek için beklemez. Fiziksiz bir araç, fizikteki başka bir aracın çarpabileceği kadar yaklaştığında da fiziğe döner. Doğrulandığı rotanın üstüne sonradan bina, kazı ya da başka bir engel konursa araç oraya takılabileceği için o engele varmadan fiziğe döner; işi yeniden doğrulanana kadar o rotada fizikle sürülür. Bu kural oyuncunun ve rakiplerin araçlarına aynı şekilde uygulanır. Sürücülü araç her zaman sürülebilir, ama sürekli gereken malzemeleri otomatik taşımayan şirket, oyuncu sürmeye yetişse bile rekabette geride kalır; bu, insanlı araçların başlıca dezavantajıdır.

### Ülke ilişkileri

Başlangıç ilişkileri §2’deki tablodadır. İlişkiler kontratlar, ihaleler ve olaylarla değişir.

- **Dost şirketler** birbirine daha sık ve daha kârlı kontrat teklif eder. Biri yardım isterse diğeri kaynak, araç kurtarma, para veya teknoloji yardımı verebilir.
- **Rakip şirketler** birbirine kolay kolay kontrat önermez; önerdikleri daha zor koşulludur. Sabotaj yapabilir, araç bozabilir, kaynak veya araç çalabilirler. Rakiplerin bu eylemleri de fizikseldir: çalınan araç gerçekten sürülüp götürülür.

### Ay ağı

Malzemeler ve teknolojiler şirketler arasında Ay ağı üzerinden alınıp satılır. Teknoloji satışı fiziksel taşıma gerektirmez. Malzeme satın alınırken teslimat ağ üzerinden bir taşıyıcıya verilebilir ya da oyuncu malzemeyi kendi aracıyla taşımayı seçebilir; satın alınan malzeme taşınana kadar satıcının üssünde bekler (§6).

### Madencilik

Şirketler Ay’dan kaynak çıkarır, işler ve satar; madencilik kontratlarla birlikte ikinci gelir kaynağıdır. Bölgelerin gerçek değeri keşifle ortaya çıkar ve zamanla değişir (§2). Çıkarma iki yolla yapılır: sondaj noktasından ve araziyi kalıcı olarak kazarak (çukur açılır). Yakınında araç olmadığı için fizikle simüle edilmeyen bir maden makinesi de, normalde ne kadar kazıyorsa arazi o kadar kazılır. Çıkarılan kaynak, satılmadan ya da işlenmeden önce fiziksel olarak taşınır; bu yüzden madencilik nakliye işini besler. Rakipler kaynak çalabilir (yukarıda).

## 5. Yük fiziği ve mekanik tasarım

Araç, oyuncunun malzeme seçip birleştirdiği **küçük modüler parçalardan** oluşur. Başlangıç aracı da aynı kurala uyar. Aynı profil farklı malzemelerde farklı kütle, rijitlik, dayanım ve maliyet sunabilir. Oyuncu yükün boyuna göre şasiyi uzatabilir, yükün ağırlık merkezine göre destekleri taşıyabilir veya kritik bir bölümü güçlendirebilir. Modüler araç kurma ve yükün tasarımı yönlendirmesi bakımından konuşulan referans [Mars First Logistics](https://store.steampowered.com/app/1532200/Mars_First_Logistics/) oyunudur. Bu oyundan alınan, türün mekaniğidir (küçük parçalardan araç kurup fizikle yük taşımak). Parça tasarımları, görsel stil, arayüz ve isimler So!ogistics’e özgüdür.

Parçalar lego parçaları gibi birleştirilir ve **bir ızgaraya oturur**; montaj garaj ekranında yapılır (§6). Römork gibi bütün hâlinde gelen hazır parçalar yoktur. **Hareketli parçalar** da vardır: menteşe, piston, vinç, dönen platform ve programlanabilen servolar. Servoların nasıl programlandığı §8’dedir.

| Yük  | Tasarım kararı                                                                                                         | Seferdeki etkisi                                                                                                                                                                                                                       |
| ---- | ---------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Katı | Yükün şekli, kasa boyutu, destek aralığı, sabitleme ve ağırlık merkezinin konumu                                       | Uzun bir parça dönüşlerde daha çok yer kaplar. Yüksek yerleştirilmiş bir kasa eğimde devrilme riskini artırır.                                                                                                                         |
| Sıvı | Sıvıyla uyumlu tank malzemesi, tank geometrisi, doluluk oranı, çalkalanma önleyici iç bölmeler ve gerektiğinde yalıtım | Kısmen dolu tankta ani fren veya dönüş yük dağılımını değiştirir. Kriyojenik bir sıvıda çevreden gelen ısı buharlaşmaya ve taşınabilir sıvı miktarının azalmasına yol açabilir. Su ve sıvı oksijen farklı taşıma çözümleri gerektirir. |
| Gaz  | Çalışma basıncı, gövde ve kapak dayanımı, tank kütlesi ve darbe koruması                                               | Daha ağır tank faydalı yük kapasitesini azaltır. Çarpışmada hasar ve yüke bağlı olarak sızıntı, tank yırtılması veya patlama riski doğar.                                                                                              |

Oyuncu tankı **kısa gövde kesitleri, uç kapakları ve isteğe bağlı iç bölmelerle** kurar. Kesit eklemek tankı uzatır. Daha geniş çaplı kesit seçmek, benzer hacmi daha kısa bir şasiye sığdırabilir; ancak aynı basınç ve et kalınlığında çap büyüdükçe çeper gerilmesi artar, bu yüzden geniş kesit daha kalın ve ağır bir gövde ister. Hazır ticari tank da satın alınabilir.

Ay ortamı taşıma kurallarını değiştirir. Çekim yaklaşık 1/6 g olduğundan ağırlık azalır ama atalet aynı kalır: tutunma ve fren gücü düşer, sabitlenmemiş yük daha kolay kayar. Regolit tozu tekerlek, mafsal ve contaları aşındırır. Vakumda su kaynar, gecede donar; su tankı da basınç ve ısıtma ister. Kapalı bir kriyojenik tankta buharlaşma basıncı yükseltir; basıncı düşürmek için yapılan tahliye sıvı kaybına yol açar.

## 6. Parça stoğu, atölye ve şirket saati

Bir parçanın satın alınabilir hale gelmesi, mülkiyeti ve fiziksel konumu ayrı ayrı izlenir. Parça düşman olmayan bir şirketin üssünden veya deposundan satın alınır; rakip şirketler satış yapmaz ya da çok zor koşullar ister (§4). Tedarikçiden satın alınan parça teslim alınacağı üste bekler. Kendi araçları veya taşeron onu şirket üssüne getirdiğinde atölye stoğuna girer. Oyuncu bir müşteri teslimatından dönerken kendi yedek parçalarını da taşıyabilir.

Şirket saati tasarım sırasında da duraklatılabilir. Saat akarken oyuncu çizim yapıyorsa rakipler, kontrat süreleri ve yaşam desteği de aynı saatle ilerler. **Fiziksel modifikasyon, araç ve gerekli parçalar şirket üssündeyken yapılır.** Parçalar garaj ekranında menüden seçilip ızgaraya takılır. Montaj zaman alır, araç bu sırada sefere çıkamaz. Sökülen sağlam parçalar aynı montajda yeniden kullanılabilir, artanlar stoğa döner.

Üretim planı gerekli malzemeleri, personeli, tezgâhları, vardiyaları ve beklenen bitiş zamanını dikkate alır. İkinci vardiya tezgâhın kullanılabileceği saatleri uzatır. Tek bir iş istasyonuna daha çok çalışan atamanın getirisi o istasyonun kapasitesiyle sınırlıdır. Çalışma saatlerini, fazla mesaiyi ve şirket kurallarını oyuncu belirler. Aşırı mesai veya katı kurallar yorgunluğu artırır. Bunun üretimdeki sonucu PCB’de aralıklı arızaya yol açan soğuk lehim ya da üretilen mekanik parçada daha düşük dayanım olabilir. Tasarım kusuru bir modeli etkilerken, üretim kusuru aynı modelin belirli bir örneğinde görülebilir.

## 7. Elektronik, araştırma ve hazır ticari parçalar

Oyuncu bataryadan işlemciye, RAM’e, program belleğine, sensörlere ve haberleşme arabirimlerine kadar araç elektroniğini seçer, PCB’yi tasarlar ve ürettirir. Kartın yeteneklerini takılan bileşenlerin gerçek özellikleri belirler. CPU işlem hızı, kontrol ve sensör işleme sıklığını etkiler. Program belleği yazılımın sığabileceği boyutu, RAM kapasitesi aynı anda işlenebilen veriyi, RAM hızı belleğe erişim performansını sınırlar. Bileşenlerin fiziksel boyutu kart yerleşimini etkiler.

**Hazır ticari parçalar (COTS)** şirket ilgili teknolojiyi araştırmadan da satın alınabilir ve kendi tasarımlarında kullanılabilir. Benzer özelliklerdeki hazır çözüm pahalıdır. Parçanın teknoloji seviyesi yükseldikçe fiyatı artar ve daha nadir bulunur. Bir adet satın alınmış gelişmiş işlemci bir karta takılabilir. Aynı karttan üç tane üretmek üç fiziksel işlemci gerektirir. Şirket teknoloji geliştirdikçe kendi kartlarının yanı sıra CPU ve RAM entegrelerini de tasarlayıp üretebilir.

Entegre tasarımında araştırma seviyesi, her yeni modelin **tasarım puanı bütçesini** ve ulaşılabilir özellik sınırlarını belirler. Oyuncu RPG karakter özellikleri dağıtır gibi kaydırıcılarla seçim yapar. RAM için örnekler kapasite, erişim hızı ve fiziksel küçültmedir. Farklı dağılımları denemek şirket puanını veya parasını tüketmez. Simülasyon ve fiziksel prototip maliyetlidir. Oyuncu seçtiği modeli kaydedip seri üretebilir.

Araştırma teknoloji seviyeleriyle ilerler. Karakterin yetenekleri ilgili dalların araştırma hızını ve üretilen araçların kalitesini etkiler (§2). Kolay ülkeler bir iki teknoloji önde başlar. Bilmediği bir teknolojiyi şirket araştırabilir, Ay ağından satın alabilir (§4) veya kendi rölelerinden geçen haberleşmeye sızarak çözümleyebilir (§8).

### Sıcaklık ve arıza

Malzeme ve üretim teknolojisi mümkün sıcaklık aralığını belirler. Oyuncu bu sınırlar içinde alt ve üst çalışma sıcaklığını tasarım tercihi olarak ayarlar. Aralığı genişletmenin bedeli vardır: maliyet, kütle, güç tüketimi veya tasarım puanı. Gerçek parça sıcaklığı ise gezegen ortamına, araçtaki konumuna ve çalışma koşullarına bağlıdır. Vakumda hava yoktur; parçalar ısıyı yalnızca iletimle ve ışınımla verir. **Alt veya üst sınır ne kadar aşılırsa arıza riski o kadar artar.** Küçük bir aşımda her örnek anında bozulmaz. Geçici hataya örnek olarak RAM okuma hatası veya soğukta başlatma güçlüğü kullanılabilir.

Dahili sıcaklık sensörü entegre tasarımında seçilebilir bir özelliktir. COTS parçasının kataloğu bu özelliği gösterir. Dahili sensör kendi entegresini, harici sensör yerleştirildiği noktayı ölçer. Örneğin kartın kenarındaki sensör, RAM’deki sıcaklık artışını geç algılayabilir. Sensörü okuyup yükü azaltacak veya uyarı verecek davranışı oyuncunun yazılımı belirler.

## 8. Kontrol, yazılım ve haberleşme

Yeni araç tasarımına otomatik bir sürüş programı atanmaz. Koltuk ve yerel kontrolleri olan bir araç ise programsız da sürücüyle doğrudan sürülebilir. Başlangıç aracı ülkeye göre insanlı ya da insansızdır ve önceden yapılandırılmıştır (§2). Oyuncu aracı kendisi sürer: insanlı aracı yerel olarak, insansız aracı üsten uzaktan. Haritada rota verip aracı kendi başına göndermek yalnızca çok gelişmiş araçlarla mümkündür. Aşağıdaki yöntemler aynı araçta birleştirilebilir.

| Kullanım      | Gerekli donanım ve davranış                                                                                                                                                                                                                                                                                                                                                                                                                       |
| ------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Uzaktan sürüş | Kamera, çalışır haberleşme bağlantısı, komutları işleyecek elektronik ve uygun kontrol yazılımı gerekir. Oyuncu tuşların etkisini tanımlar. Operatör Ay üssündedir. Gecikme uçtan uca hesaplanır: görüntünün yakalanması, kodlanması, araç işlemcisinde işlenmesi, röle atlamaları, merkezde gösterilmesi ve komutun araçta uygulanması. Ay yüzeyinde radyo yayılma süresi ihmal edilebilir; gecikmeyi takılı elektronik ve röle sayısı belirler. |
| Otonom sürüş  | Araç görev için gereken sensörleri ve araçta çalışan yazılımı kullanarak karar alır. Radyo olmadan da çalışabilir.                                                                                                                                                                                                                                                                                                                                |
| Yerel sürüş   | Araçta bir çalışan ve yerel sürüş kontrolleri bulunur. Haberleşme olmadan insan kontrolü bu yolla mümkündür. Çalışanın yaşam gereksinimleri sefer boyunca hesaba katılır.                                                                                                                                                                                                                                                                         |

Haberleşme tasarımı anten, alıcı-verici, modülasyon ve IP/adres ayarlarını kapsar. Oyuncu önceden kurduğu anten kulelerini veya röle uydularını kullanabilir. Ufuk yakın olduğundan bağlantı, arazi ve yüzey eğriliği tarafından kolayca kesilir. Geçerli bir yol kalmadığında uzaktan kontrol kesilir. Oyuncu bağlantı kaybında bekleme, geri dönme veya göreve devam etme davranışı yazmışsa araç bunu yerel olarak yürütür. Sistem yeni tasarıma kendiliğinden bir güvenli duruş programı eklemez. Haberleşmesiz tasarlanmış otonom aracın görevi bir bağlantı gerektirmez.

**Uzaktan sürüşün kuralları.** İnsansız araç ancak üsse ya da bir röleye bağlıyken sürülebilir. Ay’ın arka yüzü, krater dipleri ve tepelerin ardı sinyali keser. Sinyal kesilince araç durur ya da otopilotunun yapabildiği kadarını yapar (ör. Türkiye’nin başlangıç aracındaki kısmi otopilot). Operatör Ay üssündedir; 1:48 ölçekte Dünya–Ay mesafesi yaklaşık 8000 km olduğundan Dünya üzerinden geçen bir bağlantıda bile ışık gecikmesi gidiş-dönüş yaklaşık 0,05 s’dir, gecikmeyi asıl takılı elektronik ve röle sayısı belirler.

**Başka şirketlerin röleleri.** Bağlantı başka bir şirketin rölesinden geçiyorsa o şirkete ücret ödenir. Rölenin sahibi içinden geçen haberleşme verisine sızarak kendi bilmediği bir teknolojiyi çözümleyebilir. Kendi rölesini kurmak veya iletişimi şifrelemek bu riski azaltır (İsrail’in ülke artısı).

**Hareketli parçaların programlanması.** Servo, menteşe, piston ve vinç gibi parçalar teknoloji seviyelerine göre açılan yollarla kontrol edilir:

| Seviye | Yöntem          | Açıklama                                                                                     |
| ------ | --------------- | -------------------------------------------------------------------------------------------- |
| 1      | Tuş atama       | Her parça bir tuşa veya tuş çiftine bağlanır, hedef açıya veya konuma gider.                 |
| 1      | Sıralı komutlar | “Kolu 45°’ye indir, kıskacı kapat, kolu kaldır” gibi bir dizi tek tuşla çalışır.             |
| 2      | Alt seviye dil  | Firmware ilk olarak donanıma yakın, zor bir dille yazılır (kayıtçılar, portlar, sıçramalar). |
| 3      | Üst seviye dil  | Aşağıdaki örnekteki gibi okunur, olay tabanlı metin dili.                                    |
| 4      | Blok kodlama    | Görsel bloklarla sensör okuyan, koşula bağlı davranışlar (“yük algılanınca kapat”).          |
| Son    | Haritadan rota  | Araç verilen rotayı kendi başına sürer.                                                      |

**Kodlama zordan kolaya ilerler:** önce alt seviye dil açılır, araştırma ilerledikçe üst seviye dil ve en son blok kodlama gelir. Her seviye aynı firmware’i yazar; kolay araç daha hızlı yazdırır ama yeni bir yetenek eklemez. Önceki seviyeler açık kalır.

Tuş atama ve sıralı komutlar aynı seviyededir: ikisi birlikte de, ayrı ayrı da araştırılıp açılabilir; biri ötekinin önkoşulu değildir. Bilgisayar mühendisliği yeteneği bu dalı hızlandırır.

Firmware oyuna özgü bir dille yazılır; dilin seviyeleri yukarıdaki tablodadır. Kod, takılı donanımın izin verdiği ölçüde yazıldığı gibi çalışır. Aşağıdaki örnek üst seviye dilde, olay tabanlı bir anlatımdır. Dilin sözdizimi henüz kesinleşmemiştir.

```text
her 10 saniyede
    kaydet("RAM sıcaklığı", ram.sıcaklık)

ram.sıcaklık 80 dereceyi yukarı geçtiğinde
    kaydet("RAM sıcaklık uyarısı", ram.sıcaklık)
```

Hangi ölçümün, hangi sıklıkta ve hangi koşulda saklanacağını oyuncu programlar. Canlı ölçüm, yerel kayıt ve merkeze gönderim ayrı işlemlerdir. Başarılı otonom sürüş veya yakıt tasarrufu yazılımı bir firmware sürümü olarak kaydedilebilir, çip/modüle yüklenip seri üretilebilir ve başka araçlarda kullanılabilir. Şirketler firmware kullanım haklarını alıp satabilir veya lisanslayabilir.

### Simülatör, telemetri ve konum bilgisi

Oyuncu üretimden veya seferden önce **ücretli simülatörde** aracını test edebilir. Sıcaklık, sinyal kesilmesi ve gecikme gibi koşullar denenebilir. Tasarımcı ısı haritasında bütün parçaların gerçek sıcaklığını görür. Araç yazılımı simülatörde de gerçek seferde de yalnızca takılı sensörleri okur. Gerçek seferde operatörün görebileceği telemetri ayrıca iletişim bağlantısına bağlıdır. Bağlantı kesildiğinde merkez son ölçümün zamanını gösterir. Yerel ölçüm ve kayıt, oyuncunun programına göre araç üzerinde devam edebilir.

| Araçtaki imkân                            | Şirket merkezi ne bilir?                                                                                                                          |
| ----------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------- |
| Konumlama sensörü var, haberleşme yok     | Araç konumunu kendi içinde kullanabilir. Merkeze konum ulaşmaz.                                                                                   |
| Haberleşme var, konumlama sensörü yok     | Araç mesaj veya yardım çağrısı gönderebilir. Mesaj tek başına haritada koordinat oluşturmaz.                                                      |
| İkisi de var, yazılım koordinatı iletiyor | Merkez kendisine ulaşan konumu ve ölçüm zamanını gösterir. Bağlantı kopunca son bildirim, zamanı ile kalır.                                       |
| Konum hiç iletilmemiş                     | Haritada araç işareti görünmez. Merkez verdiği emri, planlanan rotayı ve beklenen dönüşü bilir. Araç dönmezse aramayı bu bilgilerle başlatabilir. |

## 9. Sürücü ve yaşam desteği

Bir çalışan araçtayken koltuk ve yerel kontrollerin yanında basınçlı/solunabilir ortam, oksijen, karbondioksit giderimi, uygun sıcaklık ve enerji gerekir. Sefer süresine göre su, yiyecek ve dinlenme de planlanır. Kısa bir seferde basınçlı giysi ve kendi yaşam desteği, uzun bir hatta kabin ve araç kaynakları kullanılabilir. Sürücü seferdeyken üste çalışamaz. Yaşam desteği insanlı araçların menzilini sınırlar; insansız araçların bu sınırı yoktur, ama haberleşme ve otonomluk gerektirirler (§2, §8).

Planlayıcı gidiş, dönüş ve varsa ikmali birlikte değerlendirir. Hangi kaynağın nerede tükenmesinin beklendiğini gösterir. Satın alınmış dönüş ikmaliyle henüz bulunması gereken ikmal ayırt edilebilir olmalıdır. **Öngörülen yetersizlik kalkışı engellemez.** Oyuncu ikmal ekleyebilir, rotayı kısaltabilir, geri dönebilir veya riski alabilir. Oksijen biterse çalışan ölür; şirket itibar kaybı, ceza ve personel kaybıyla karşılaşır. Tüketime dayalı menzil tahmini, gerçek zamanlı sensör ölçümünden ayrı gösterilir. Ölçülmeyen bir sızıntı tahmini yanıltabilir.

## 10. Geliştirme için kabul senaryoları

Aşağıdaki senaryolar hedef davranışı sınamak içindir. Uygulanmış veya çalıştırılmış test sonuçları değildir.

| Koşul ve işlem                                                               | Beklenen sonuç                                                                                                                                                                                                       |
| ---------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Herhangi bir ülkeyle yeni oyun başlatılır ve eğitim oynanır.                 | İlk kargo ülkenin başlangıç aracıyla taşınır. İkinci kargo için parça düşman olmayan bir şirketten alınıp getirilir, garajda takılır ve kargo teslim edilir. Üs geliştirmesi bir teknolojiyi açar. Eğitim atlanamaz. |
| İnsansız başlangıç aracı olan bir ülke seçilir.                              | Araç üsten uzaktan sürülür; eğitim rotası üssün kapsamasında kalır.                                                                                                                                                  |
| Windows dili oyunda olmayan bir dildir.                                      | Oyun İngilizce açılır; dil ayarlardan değiştirilebilir.                                                                                                                                                              |
| Yeni oyunda bir ülke seçilir.                                                | Altında zorluk, başlangıç dostları ve rakipleri görünür; tablodaki ilişkiler karşılıklıdır.                                                                                                                          |
| Uzaktan sürülen araç başka bir şirketin rölesini kullanır.                   | Röle sahibine ücret ödenir; şifresiz iletişimde röle sahibi bilmediği bir teknolojiyi çözümleyebilir.                                                                                                                |
| Tuş atama araştırılır, sıralı komutlar araştırılmaz.                         | Tuş atama açılır; sıralı komutlar kapalı kalır. Tersi de mümkündür.                                                                                                                                                  |
| Aynı 10 tonluk kontrat için iki araç farklı zamanlarda yük getirir.          | Alana ulaşan her miktar bir kez sayılır. Toplam hedefe ulaşınca kontrat tamamlanır.                                                                                                                                  |
| Gelişmiş bir COTS işlemci araştırılmadan satın alınır, sonra üsse taşınır.   | Satın alma mümkündür. İşlemci ancak teslim alınıp üsse geldiğinde fiziksel montaja girer. Sökülürse sağlam örnek yeniden kullanılabilir.                                                                             |
| Aynı teknolojiyle iki RAM modeli çizilir, biri simüle edilir.                | Her model araştırmanın sağladığı bütçeyi kullanır. Çizim denemesi ücretsizdir. Simülasyon için ücret ödenir.                                                                                                         |
| Sensörsüz bir RAM ısınırken kartın kenarında harici sensör vardır.           | Simülatör iki noktayı ayrı gösterir. Firmware yalnızca harici sensörü okuyabilir. Çalışma sınırının daha fazla aşılması arıza riskini artırır.                                                                       |
| Uzaktan sürülen araç röle kapsamasından çıkar.                               | Yeni uzaktan komut ulaşmaz. Araçtaki otonom kod çalışmayı sürdürebilir. Merkezde yalnızca önceden alınmış bilgiler kalır.                                                                                            |
| Haberleşmesiz bir araç gecikir.                                              | Konum sensörü takılı olsa bile merkez canlı konumu göremez. Saha araması planlanan rotadan başlayabilir.                                                                                                             |
| Dönüş için sürücü oksijeni yetersiz görünen bir sefer planlanır.             | Planlayıcı açığı gösterir. Oyuncu kalkabilir ve dönüş ikmalinin riskini üstlenebilir. Oksijen biterse çalışan ölür ve şirket itibar, ceza ve personel kaybı yaşar.                                                   |
| Yük hasarlı ve süre şartından erken teslim edilir.                           | Ödeme hasar oranında düşer ve erken teslim primi eklenir. Kaçan sıvı veya gaz teslim edilen miktardan düşer.                                                                                                         |
| Gözetimsiz bir sefer ileri sarılırken sürücünün oksijeni uyarı eşiğine iner. | İleri sarma durur ve uyarı gösterilir. Oyuncu bir aracı sürerken saat 1× akar.                                                                                                                                       |
| Ay’ın yakın yüzündeki üsten günler boyunca gökyüzü izlenir.                  | Dünya gökte yerinde kalır. Gün ve gece N-cisim simülasyonundan gelir; gündüz yaklaşık 2 gün sürer.                                                                                                                   |

## 11. Görüşülen öneriler ve açık ayrıntılar

- Logodaki “!” işaretinin küçük l’ye mi büyük L’ye mi benzeyeceği seçilmedi.
- Yetenek puan havuzunun büyüklüğü, deneyimin yetenekleri ne hızla artırdığı ve karakterin kendisinin sefere çıkıp çıkamayacağı (ölebilir mi) açık.
- Eğitim sonundaki üs geliştirmesi (garaj/atölye, depo, güneş paneli, anten gibi temel bir şey) ve açtığı teknoloji açık.
- Madencilik oyuna girer; sondaj ve araziyi kalıcı kazma birlikte vardır. Hangi kaynakların olduğu, nasıl bulunup çıkarıldığı (sondaj, kepçe, araç parçaları), işlenmesi ve fiyatları açık.
- İlişkilerin hangi olaylarla ne kadar değiştiği, sabotaj ve çalmanın kuralları (oyuncu da yapabilir mi, yakalanma ve ceza) ve Ay ağındaki fiyatlar açık.
- Röle sızmasıyla teknoloji çözümlemenin olasılığı ve hangi verinin hangi teknolojiyi açığa çıkardığı açık.
- Alt seviye dilin ne kadar gerçekçi olacağı (gerçek bir komut kümesine mi benzer) ve seviyeler arasında yazılmış kodun dönüştürülüp dönüştürülmeyeceği açık.
- Başlangıç ayarlarında sermaye, parça stoğu, çalışan ve araç ayrı ayrı seçilebilir (ülke seçimi bunların varsayılanını verir). Uzun kiriş ve dönüşte parça satın alma birer görev örneğidir.
- Alt montajları kaydetme, aynalama ve başka araçta yeniden kullanma önerildi. Araç seferdeyken değişiklik çizimini hazırlamak da değerlendirilebilir. Fiziksel montajın üste yapılması kararlaştırıldı.
- COTS nadirliği tedarikçi sayısına, stok adedine veya teslim süresine yansıyabilir. Fiyatlar, araştırma ilerleyişi, kontratların rakipler arasında nasıl dağıtılacağı, lisans bedelleri ve simülatörün ücret tarifesi açık.
- Sıcaklık sınırının aşılma miktarı arıza riskini belirler. Maruz kalma süresinin katkısı, geçici hatanın kalıcı hasara dönüşme koşulları ve parça bazındaki belirtiler ayarlanacak. Simülatör, üretim sonrası kalite kontrol ve sahadaki arıza kaydı teşhis için ayrı fırsatlar sunabilir.
- Yerel kayıtlar için kalıcı bellek, ölçüm anının otomatik kaydı, tahmini kayıt süresi ve bellek dolunca eski verinin üzerine yazma veya kritik olaylara yer ayırma seçenekleri önerildi.
- Dahili sensörün sabit bir tasarım puanı bedeli olması önerildi. Editör sensörsüz bir model için yazılmış sıcaklık okumasını ücretsiz tespit edebilir. Simülatörde tuştan antene, alıcıdan yazılıma ve motora kadar bir komutun nerede kesildiğini izlemek arıza teşhisini kolaylaştırabilir.
- §7’deki “şirket puanı” ve “fiziksel prototip” tanımlanmadı. Sıcaklık aralığını genişletmenin bedelinin hangi kaynaktan ödeneceği ayarlanacak.
- Uzaktaki araçlar (§4): “ekranda görünebilecek uzaklık” sayısal olarak (ör. aracın ekranda kaç piksel kapladığı) Aşama 2.5 ölçümleriyle belirlenecek.
- Bağlantı koptuğunda eski komutların geçerlilik süresi, operatör komutu ile yerel koruma kodunun önceliği ve bağımsız acil durum vericisinin özellikleri açık. Kurtarma arayüzü yalnızca şirketin gerçekten edindiği bilgilerle çalışmalı.

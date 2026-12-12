# SolarSystem — Oyun tasarımı

Oyuncu Ay’da bir nakliye şirketi kurar. Temel karar, belirli bir yükü iki nokta arasında hangi araçla, kaç seferde, ne kadar sürede ve hangi maliyetle taşıyacağıdır. Aynı araç ve çalışanlar hem şirket üssünü ikmal etmek hem de müşterilere hizmet vermek için kullanılır. İlerleyen aşamalarda oyuncu, yüzey araçlarına ve roketlere farklı taşıma etapları verebilir.

Bu belge **hedeflenen oynanışı** tanımlar. Mevcut Unity sahnesi Güneş, Dünya ve Ay’ın hareketini, araziyi, serbest kamerayı ve zaman kontrollerini içerir. Kurulum ve mevcut kontroller [README](../README.md), teknik giriş noktaları [geliştirici rehberi](../CLAUDE.md) içindedir. Aşağıdaki örnekler kuralların nasıl oynanabileceğini gösterir. Henüz kararlaştırılmamış ayrıntılar son bölümde toplanmıştır.

## Oyun yapısı, ölçek ve zaman

- **Tek oyunculu.** Rakip şirketleri yapay zekâ yönetir. Kayıt yereldir.
- **Ölçek.** Güneş, Dünya ve Ay sahnedeki gibi 1:48 ölçeklidir; araçlar ve yükler gerçek boyuttadır. Ay’ın çevresi yaklaşık 227 km’dir. 1,7 m yükseklikten ufuk yaklaşık 350 m’dedir, bu yüzden yüzey eğriliği belirgindir ve uzaktan kontrol için röle ağı erkenden gerekir.
- **Harita.** Ay yüzeyinin tamamı oyunun başından itibaren erişilebilirdir. Tipik bir sefer 1× hızda bir saat veya daha uzun sürer; Ay’ın öbür ucuna 15 km/s hızla yaklaşık 7,5 saatte gidilir.
- **Gün ve gece.** Gün ışığını N-cisim simülasyonu belirler. Ay, Dünya’ya kütleçekimsel olarak kilitlidir: dönüşü yörüngesine eşittir. Bu ölçekte bir Ay günü yaklaşık 4 Dünya günü, gece yaklaşık 2 gün sürer. Dünya yakın yüzden gökte sabit görünür, uzak yüzden hiç görünmez; uzak yüzde Dünya ile haberleşme röle uydusu gerektirir. İleride roket transfer pencereleri de aynı simülasyondan hesaplanır.
- **Dünya’nın günü.** Dünya’nın günü 1:48 oranında kısaltılmış hâliyle yaklaşık 30 dakikadır; böylece oyuncu bir oyun oturumunda Dünya’da gün geçişlerini görür. Yörünge süreleri ise yalnızca √48 ≈ 6,9 kat kısalır, bu yüzden Dünya yörüngelere göre yaklaşık 7 kat hızlı döner. Sonuçları bilerek kabul edilir: ekvatorda merkezkaç yerçekiminin yaklaşık %17’sidir; doğuya fırlatma yörünge hızının yaklaşık %40’ını kazandırır; eş zamanlı (durağan) yörünge yaklaşık 1,8 Dünya yarıçapındadır. Roket etabı ve haberleşme uyduları bu değerlere göre tasarlanır.
- **Zaman.** Şirket saati her an duraklatılabilir. Oyuncu bir aracı sürerken saat 1× akar. Gözetimsiz seferler, üretim, tüketim ve rakip işleri olay tabanlı ileri sarılır; kaynak uyarısı, arıza veya bağlantı kaybı gibi bir olayda ileri sarma durur. Araç fiziği hızlandırılmış adımla çalıştırılmaz.
- **Kontrol.** Sürücülü bir araç doğrudan sürülür. Uzaktan ve otonom sürüş donanım, yazılım ve haberleşme gerektirir (§6).
- **Enerji.** Güneş paneli, batarya, yakıt hücresi ve küçük nükleer kaynak birer parçadır; her birinin kütlesi, maliyeti ve gece davranışı farklıdır. Araçlar şarj veya yakıt ikmali ister. Ay gecesi bir planlama kısıtıdır.
- **Ekonomi.** Gelir kontratlardan gelir. Düzenli giderler maaş ve fazla mesai ücreti, üs ve araç bakımı, oksijen, yiyecek, su ve enerji tüketimidir. Oyuncu kredi alabilir; ödenemeyen borç iflasa yol açar.
- **Kapsam.** İlk sürüm belgedeki bütün sistemleri hedefler. Bütün sistemler ve tam fiziksel rakipler geliştirme süresini en çok etkileyen kararlardır.

## 1. Şirket, üs ve ilk iki iş

Oyuncu şirketini kurar, arazi ve temel binayla başlar. Üssün oksijene, yiyeceğe, personele ve araç üretim malzemelerine ihtiyacı vardır. Personel sayısı hem tüketimi hem üretim kapasitesini etkiler. Oyuncu başka üslerden kaynak satın alabilir, kendi aracıyla getirebilir veya taşımayı başka bir şirkete verebilir. Kapasite, zaman ve kaynaklar uygunsa tek yolculukta birden fazla kontrata ve kendi üssünün ikmaline hizmet edebilir.

Yeni oyun ayarlarından başlangıç koşulları değiştirilebilir. **Varsayılan başlangıçta** küçük bir Ay üssü, sınırlı stok, az çeşitte temel araç parçası ve sökülüp değiştirilebilen çalışır bir araç vardır.

1. **İlk iş kısa bir teslimattır.** Hazır araç sürücülüdür: basınçlı giysili bir çalışan onu doğrudan sürer, bu iş için röle gerekmez. Oyuncu yükle teslim alanına girer. Başlamadan önce aracı değiştirmesi gerekmez.
2. **İkinci iş tasarım gerektirir.** Yükün fiziksel özellikleri yüzünden aynı araç ilk haliyle işi tamamlayamaz. Örneğin uzun bir kiriş için desteklerin arasını açmak gerekir. Oyuncu yükü önceden inceleyebilir ve çözümü mevcut modüler parçalarla kurabilir. Görevin başarısı belirli bir parçayı takmasına değil, yükü güvenle taşıyabilmesine bağlıdır.

## 2. Kontratlar ve rekabet

Oyuncu kontrat seçerken yük türünü, miktarını veya tekil yükün ölçülerini, çıkış noktasını, teslim alanını, ödemeyi ve varsa süre şartını görebilmelidir. **Sefer sayısını tamamen oyuncu belirler.** Örneğin 10 ton su, bir tankerle tek seferde, küçük bir araçla birkaç seferde veya birden fazla araçla taşınabilir. Teslim edilen miktar kalan talepten düşer. Tek parça bir yükün boyutları ise araca fiziksel bir sınır koyar.

Normal kontratta aktarım otomatiktir. **Yükü işaretli teslim alanına getirmek yeterlidir.** Yük araç üzerindeyken teslim edilebilir. Ödeme yükün durumuna ve süreye bağlıdır: hasarlı yük hasar oranında kesinti alır, kaçan sıvı veya gaz teslim edilen miktardan düşer, erken teslim ek ödeme getirir ve gecikme ödemeyi azaltır. Alana ulaşan her miktar bir kez sayılır ve kalan talebi aşan kısım ödenmez. Oyuncudan istasyona uygun bağlantı araması, tanktan elle sıvı aktarması veya kasayı vinçle indirmesi beklenmez. Vinç, çekici, rampa veya tutucu kullanmak, devrilmiş bir aracı kaldırmak gibi özel görevlerde anlam kazanır.

Rakip şirketler de araç çalıştırır, kontrat alır ve işi daha verimli, düşük maliyetle tamamlamak için yarışır. Rakipler tam fizikseldir: kendi araçlarını oyuncuyla aynı kurallarla tasarlar ve fiziksel olarak sürer. Aynı şirket bir işte rakip, başka bir işte tedarikçi veya taşeron olabilir. Yakıtı biten veya devrilen bir rakip aracın yükünü kurtarmak, sahadaki olaydan doğan acil bir kontrat örneğidir. Oyuncunun kendi şirketi de yardım satın alabilir. Dünya ile Ay arasındaki ve ileride gezegenler arası nakliyede yüzey aracı yükü kalkış noktasına getirir, roket gezegenler arası etabı üstlenir, varışta başka bir araç son teslimatı yapar. Şirket bu zincirin tek etabını da üstlenebilir.

## 3. Yük fiziği ve mekanik tasarım

Araç, oyuncunun malzeme seçip birleştirdiği **küçük modüler parçalardan** oluşur. Başlangıç aracı da aynı kurala uyar. Aynı profil farklı malzemelerde farklı kütle, rijitlik, dayanım ve maliyet sunabilir. Oyuncu yükün boyuna göre şasiyi uzatabilir, yükün ağırlık merkezine göre destekleri taşıyabilir veya kritik bir bölümü güçlendirebilir. Modüler araç kurma ve yükün tasarımı yönlendirmesi bakımından konuşulan referans [Mars First Logistics](https://store.steampowered.com/app/1532200/Mars_First_Logistics/) oyunudur.

| Yük  | Tasarım kararı                                                                                                         | Seferdeki etkisi                                                                                                                                                                                                                       |
| ---- | ---------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Katı | Yükün şekli, kasa boyutu, destek aralığı, sabitleme ve ağırlık merkezinin konumu                                       | Uzun bir parça dönüşlerde daha çok yer kaplar. Yüksek yerleştirilmiş bir kasa eğimde devrilme riskini artırır.                                                                                                                         |
| Sıvı | Sıvıyla uyumlu tank malzemesi, tank geometrisi, doluluk oranı, çalkalanma önleyici iç bölmeler ve gerektiğinde yalıtım | Kısmen dolu tankta ani fren veya dönüş yük dağılımını değiştirir. Kriyojenik bir sıvıda çevreden gelen ısı buharlaşmaya ve taşınabilir sıvı miktarının azalmasına yol açabilir. Su ve sıvı oksijen farklı taşıma çözümleri gerektirir. |
| Gaz  | Çalışma basıncı, gövde ve kapak dayanımı, tank kütlesi ve darbe koruması                                               | Daha ağır tank faydalı yük kapasitesini azaltır. Çarpışmada hasar ve yüke bağlı olarak sızıntı, tank yırtılması veya patlama riski doğar.                                                                                              |

Oyuncu tankı **kısa gövde kesitleri, uç kapakları ve isteğe bağlı iç bölmelerle** kurar. Kesit eklemek tankı uzatır. Daha geniş çaplı kesit seçmek, benzer hacmi daha kısa bir şasiye sığdırabilir; ancak aynı basınç ve et kalınlığında çap büyüdükçe çeper gerilmesi artar, bu yüzden geniş kesit daha kalın ve ağır bir gövde ister. Hazır ticari tank da satın alınabilir.

Ay ortamı taşıma kurallarını değiştirir. Çekim yaklaşık 1/6 g olduğundan ağırlık azalır ama atalet aynı kalır: tutunma ve fren gücü düşer, sabitlenmemiş yük daha kolay kayar. Regolit tozu tekerlek, mafsal ve contaları aşındırır. Vakumda su kaynar, gecede donar; su tankı da basınç ve ısıtma ister. Kapalı bir kriyojenik tankta buharlaşma basıncı yükseltir; basıncı düşürmek için yapılan tahliye sıvı kaybına yol açar.

## 4. Parça stoğu, atölye ve şirket saati

Bir parçanın satın alınabilir hale gelmesi, mülkiyeti ve fiziksel konumu ayrı ayrı izlenir. Tedarikçiden satın alınan parça teslim alınacağı üste bekler. Kendi araçları veya taşeron onu şirket üssüne getirdiğinde atölye stoğuna girer. Oyuncu bir müşteri teslimatından dönerken kendi yedek parçalarını da taşıyabilir.

Şirket saati tasarım sırasında da duraklatılabilir. Saat akarken oyuncu çizim yapıyorsa rakipler, kontrat süreleri ve yaşam desteği de aynı saatle ilerler. **Fiziksel modifikasyon, araç ve gerekli parçalar şirket üssündeyken yapılır.** Montaj zaman alır, araç bu sırada sefere çıkamaz. Sökülen sağlam parçalar aynı montajda yeniden kullanılabilir, artanlar stoğa döner.

Üretim planı gerekli malzemeleri, personeli, tezgâhları, vardiyaları ve beklenen bitiş zamanını dikkate alır. İkinci vardiya tezgâhın kullanılabileceği saatleri uzatır. Tek bir iş istasyonuna daha çok çalışan atamanın getirisi o istasyonun kapasitesiyle sınırlıdır. Çalışma saatlerini, fazla mesaiyi ve şirket kurallarını oyuncu belirler. Aşırı mesai veya katı kurallar yorgunluğu artırır. Bunun üretimdeki sonucu PCB’de aralıklı arızaya yol açan soğuk lehim ya da üretilen mekanik parçada daha düşük dayanım olabilir. Tasarım kusuru bir modeli etkilerken, üretim kusuru aynı modelin belirli bir örneğinde görülebilir.

## 5. Elektronik, araştırma ve hazır ticari parçalar

Oyuncu bataryadan işlemciye, RAM’e, program belleğine, sensörlere ve haberleşme arabirimlerine kadar araç elektroniğini seçer, PCB’yi tasarlar ve ürettirir. Kartın yeteneklerini takılan bileşenlerin gerçek özellikleri belirler. CPU işlem hızı, kontrol ve sensör işleme sıklığını etkiler. Program belleği yazılımın sığabileceği boyutu, RAM kapasitesi aynı anda işlenebilen veriyi, RAM hızı belleğe erişim performansını sınırlar. Bileşenlerin fiziksel boyutu kart yerleşimini etkiler.

**Hazır ticari parçalar (COTS)** şirket ilgili teknolojiyi araştırmadan da satın alınabilir ve kendi tasarımlarında kullanılabilir. Benzer özelliklerdeki hazır çözüm pahalıdır. Parçanın teknoloji seviyesi yükseldikçe fiyatı artar ve daha nadir bulunur. Bir adet satın alınmış gelişmiş işlemci bir karta takılabilir. Aynı karttan üç tane üretmek üç fiziksel işlemci gerektirir. Şirket teknoloji geliştirdikçe kendi kartlarının yanı sıra CPU ve RAM entegrelerini de tasarlayıp üretebilir.

Entegre tasarımında araştırma seviyesi, her yeni modelin **tasarım puanı bütçesini** ve ulaşılabilir özellik sınırlarını belirler. Oyuncu RPG karakter özellikleri dağıtır gibi kaydırıcılarla seçim yapar. RAM için örnekler kapasite, erişim hızı ve fiziksel küçültmedir. Farklı dağılımları denemek şirket puanını veya parasını tüketmez. Simülasyon ve fiziksel prototip maliyetlidir. Oyuncu seçtiği modeli kaydedip seri üretebilir.

### Sıcaklık ve arıza

Malzeme ve üretim teknolojisi mümkün sıcaklık aralığını belirler. Oyuncu bu sınırlar içinde alt ve üst çalışma sıcaklığını tasarım tercihi olarak ayarlar. Aralığı genişletmenin bedeli vardır: maliyet, kütle, güç tüketimi veya tasarım puanı. Gerçek parça sıcaklığı ise gezegen ortamına, araçtaki konumuna ve çalışma koşullarına bağlıdır. Vakumda hava yoktur; parçalar ısıyı yalnızca iletimle ve ışınımla verir. **Alt veya üst sınır ne kadar aşılırsa arıza riski o kadar artar.** Küçük bir aşımda her örnek anında bozulmaz. Geçici hataya örnek olarak RAM okuma hatası veya soğukta başlatma güçlüğü kullanılabilir.

Dahili sıcaklık sensörü entegre tasarımında seçilebilir bir özelliktir. COTS parçasının kataloğu bu özelliği gösterir. Dahili sensör kendi entegresini, harici sensör yerleştirildiği noktayı ölçer. Örneğin kartın kenarındaki sensör, RAM’deki sıcaklık artışını geç algılayabilir. Sensörü okuyup yükü azaltacak veya uyarı verecek davranışı oyuncunun yazılımı belirler.

## 6. Kontrol, yazılım ve haberleşme

Yeni araç tasarımına otomatik bir sürüş programı atanmaz. Koltuk ve yerel kontrolleri olan bir araç ise programsız da sürücüyle doğrudan sürülebilir. İlk teslimat için verilen hazır araç sürücülüdür ve önceden yapılandırılmıştır. Aşağıdaki yöntemler aynı araçta birleştirilebilir.

| Kullanım      | Gerekli donanım ve davranış                                                                                                                                                                                                                                                                                                                                                                                                                       |
| ------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Uzaktan sürüş | Kamera, çalışır haberleşme bağlantısı, komutları işleyecek elektronik ve uygun kontrol yazılımı gerekir. Oyuncu tuşların etkisini tanımlar. Operatör Ay üssündedir. Gecikme uçtan uca hesaplanır: görüntünün yakalanması, kodlanması, araç işlemcisinde işlenmesi, röle atlamaları, merkezde gösterilmesi ve komutun araçta uygulanması. Ay yüzeyinde radyo yayılma süresi ihmal edilebilir; gecikmeyi takılı elektronik ve röle sayısı belirler. |
| Otonom sürüş  | Araç görev için gereken sensörleri ve araçta çalışan yazılımı kullanarak karar alır. Radyo olmadan da çalışabilir.                                                                                                                                                                                                                                                                                                                                |
| Yerel sürüş   | Araçta bir çalışan ve yerel sürüş kontrolleri bulunur. Haberleşme olmadan insan kontrolü bu yolla mümkündür. Çalışanın yaşam gereksinimleri sefer boyunca hesaba katılır.                                                                                                                                                                                                                                                                         |

Haberleşme tasarımı anten, alıcı-verici, modülasyon ve IP/adres ayarlarını kapsar. Oyuncu önceden kurduğu anten kulelerini veya röle uydularını kullanabilir. Ufuk yakın olduğundan bağlantı, arazi ve yüzey eğriliği tarafından kolayca kesilir. Geçerli bir yol kalmadığında uzaktan kontrol kesilir. Oyuncu bağlantı kaybında bekleme, geri dönme veya göreve devam etme davranışı yazmışsa araç bunu yerel olarak yürütür. Sistem yeni tasarıma kendiliğinden bir güvenli duruş programı eklemez. Haberleşmesiz tasarlanmış otonom aracın görevi bir bağlantı gerektirmez.

Firmware, programlama deneyimi az olan oyuncunun okuyabileceği özel bir dille yazılır. Kod, takılı donanımın izin verdiği ölçüde yazıldığı gibi çalışır. Aşağıdaki örnek olay tabanlı bir anlatımdır. Dilin sözdizimi henüz kesinleşmemiştir.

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

## 7. Sürücü ve yaşam desteği

Bir çalışan araçtayken koltuk ve yerel kontrollerin yanında basınçlı/solunabilir ortam, oksijen, karbondioksit giderimi, uygun sıcaklık ve enerji gerekir. Sefer süresine göre su, yiyecek ve dinlenme de planlanır. Kısa bir seferde basınçlı giysi ve kendi yaşam desteği, uzun bir hatta kabin ve araç kaynakları kullanılabilir. Sürücü seferdeyken üste çalışamaz.

Planlayıcı gidiş, dönüş ve varsa ikmali birlikte değerlendirir. Hangi kaynağın nerede tükenmesinin beklendiğini gösterir. Satın alınmış dönüş ikmaliyle henüz bulunması gereken ikmal ayırt edilebilir olmalıdır. **Öngörülen yetersizlik kalkışı engellemez.** Oyuncu ikmal ekleyebilir, rotayı kısaltabilir, geri dönebilir veya riski alabilir. Oksijen biterse çalışan ölür; şirket itibar kaybı, ceza ve personel kaybıyla karşılaşır. Tüketime dayalı menzil tahmini, gerçek zamanlı sensör ölçümünden ayrı gösterilir. Ölçülmeyen bir sızıntı tahmini yanıltabilir.

## 8. Geliştirme için kabul senaryoları

Aşağıdaki senaryolar hedef davranışı sınamak içindir. Uygulanmış veya çalıştırılmış test sonuçları değildir.

| Koşul ve işlem                                                               | Beklenen sonuç                                                                                                                                                     |
| ---------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| Varsayılan oyunda önce kısa teslimat, ardından tasarım gerektiren iş alınır. | İlk iş hazır araçla tamamlanır. İkinci yük için araç üste modifiye edilir. En az bir geçerli başlangıç çözümü vardır.                                              |
| Aynı 10 tonluk kontrat için iki araç farklı zamanlarda yük getirir.          | Alana ulaşan her miktar bir kez sayılır. Toplam hedefe ulaşınca kontrat tamamlanır.                                                                                |
| Gelişmiş bir COTS işlemci araştırılmadan satın alınır, sonra üsse taşınır.   | Satın alma mümkündür. İşlemci ancak teslim alınıp üsse geldiğinde fiziksel montaja girer. Sökülürse sağlam örnek yeniden kullanılabilir.                           |
| Aynı teknolojiyle iki RAM modeli çizilir, biri simüle edilir.                | Her model araştırmanın sağladığı bütçeyi kullanır. Çizim denemesi ücretsizdir. Simülasyon için ücret ödenir.                                                       |
| Sensörsüz bir RAM ısınırken kartın kenarında harici sensör vardır.           | Simülatör iki noktayı ayrı gösterir. Firmware yalnızca harici sensörü okuyabilir. Çalışma sınırının daha fazla aşılması arıza riskini artırır.                     |
| Uzaktan sürülen araç röle kapsamasından çıkar.                               | Yeni uzaktan komut ulaşmaz. Araçtaki otonom kod çalışmayı sürdürebilir. Merkezde yalnızca önceden alınmış bilgiler kalır.                                          |
| Haberleşmesiz bir araç gecikir.                                              | Konum sensörü takılı olsa bile merkez canlı konumu göremez. Saha araması planlanan rotadan başlayabilir.                                                           |
| Dönüş için sürücü oksijeni yetersiz görünen bir sefer planlanır.             | Planlayıcı açığı gösterir. Oyuncu kalkabilir ve dönüş ikmalinin riskini üstlenebilir. Oksijen biterse çalışan ölür ve şirket itibar, ceza ve personel kaybı yaşar. |
| Yük hasarlı ve süre şartından erken teslim edilir.                           | Ödeme hasar oranında düşer ve erken teslim primi eklenir. Kaçan sıvı veya gaz teslim edilen miktardan düşer.                                                       |
| Gözetimsiz bir sefer ileri sarılırken sürücünün oksijeni uyarı eşiğine iner. | İleri sarma durur ve uyarı gösterilir. Oyuncu bir aracı sürerken saat 1× akar.                                                                                     |
| Ay’ın yakın yüzündeki üsten günler boyunca gökyüzü izlenir.                  | Dünya gökte yerinde kalır. Gün ve gece N-cisim simülasyonundan gelir; gündüz yaklaşık 2 gün sürer.                                                                 |

## 9. Görüşülen öneriler ve açık ayrıntılar

- Başlangıç ayarlarında sermaye, parça stoğu, çalışan ve araç ayrı ayrı seçilebilir. İkinci iş için uzun kiriş ve dönüşte parça satın alma birer görev örneğidir.
- Alt montajları kaydetme, aynalama ve başka araçta yeniden kullanma önerildi. Araç seferdeyken değişiklik çizimini hazırlamak da değerlendirilebilir. Fiziksel montajın üste yapılması kararlaştırıldı.
- COTS nadirliği tedarikçi sayısına, stok adedine veya teslim süresine yansıyabilir. Fiyatlar, araştırma ilerleyişi, kontratların rakipler arasında nasıl dağıtılacağı, lisans bedelleri ve simülatörün ücret tarifesi açık.
- Sıcaklık sınırının aşılma miktarı arıza riskini belirler. Maruz kalma süresinin katkısı, geçici hatanın kalıcı hasara dönüşme koşulları ve parça bazındaki belirtiler ayarlanacak. Simülatör, üretim sonrası kalite kontrol ve sahadaki arıza kaydı teşhis için ayrı fırsatlar sunabilir.
- Yerel kayıtlar için kalıcı bellek, ölçüm anının otomatik kaydı, tahmini kayıt süresi ve bellek dolunca eski verinin üzerine yazma veya kritik olaylara yer ayırma seçenekleri önerildi.
- Dahili sensörün sabit bir tasarım puanı bedeli olması önerildi. Editör sensörsüz bir model için yazılmış sıcaklık okumasını ücretsiz tespit edebilir. Simülatörde tuştan antene, alıcıdan yazılıma ve motora kadar bir komutun nerede kesildiğini izlemek arıza teşhisini kolaylaştırabilir.
- §5’teki “şirket puanı” ve “fiziksel prototip” tanımlanmadı. Sıcaklık aralığını genişletmenin bedelinin hangi kaynaktan ödeneceği ayarlanacak.
- Rakiplerin tam fiziksel çalışmasının, oyuncudan uzaktaki araçlar için nasıl performanslı simüle edileceği açık.
- Bağlantı koptuğunda eski komutların geçerlilik süresi, operatör komutu ile yerel koruma kodunun önceliği ve bağımsız acil durum vericisinin özellikleri açık. Kurtarma arayüzü yalnızca şirketin gerçekten edindiği bilgilerle çalışmalı.

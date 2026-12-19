# SolarSystem

Güneş, Dünya ve Ay’ın karşılıklı kütleçekimini simüle eden bir Unity projesi. Gök cisimlerinin konumu ve hızı çift hassasiyetle hesaplanır. Ay yüzeyinde araç sürebilir, yük taşıyabilir, serbest kamerayla sahneyi gezebilir ve simülasyon hızını değiştirebilirsiniz.

## Hedeflenen oyun

Oyuncu Ay’da bir nakliye şirketi kurar. Katı, sıvı ve gaz yükler için araç tasarlar, parçaları tedarik eder, üretimi planlar ve rakip şirketlerle kontratlar için yarışır. Şirket ilerledikçe roketlerle gezegenler arası taşıma da yapabilir. Oynanış kuralları, başlangıç görevleri ve geliştirme sırasında kullanılacak kabul senaryoları [Oyun tasarımı](docs/oyun-tasarimi.md) belgesindedir.

## Çalıştırma

1. Projeyi Unity Hub’a ekleyip [ProjectVersion.txt](ProjectSettings/ProjectVersion.txt) dosyasında belirtilen Unity sürümüyle açın.
2. Unity’nin paketleri çözümlemesini ve varlıkları içe aktarmasını bekleyin. URP, Input System ve diğer paketler [manifest.json](Packages/manifest.json) dosyasında tanımlıdır.
3. [Solar System](Assets/Scenes/Solar%20System.unity) sahnesini açıp **Play** düğmesine basın.

Derleme almak için **File → Build Profiles** menüsünde hedef platformu seçin, sahne listesinde **Solar System** sahnesinin etkin olduğunu kontrol edin ve **Build** düğmesine basın. [Unity Build Profiles kılavuzu](https://docs.unity.com/en-us/engine/6000.5/manual/building-and-publishing/build-settings/build-profiles)

## Kontroller

| Girdi                                          | İşlev                                                                                                                                                                                                                                                                                                                                                                                    |
| ---------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `F`                                            | Son sürülen (ya da ilk) aracın kumandasını alır; tekrar basınca bırakır, araç durup park eder.                                                                                                                                                                                                                                                                                           |
| `Tab`                                          | Sıradaki araca geçer.                                                                                                                                                                                                                                                                                                                                                                    |
| `W` `A` `S` `D`                                | Serbest kamerayı bakış yönüne göre hareket ettirir.                                                                                                                                                                                                                                                                                                                                      |
| Fare                                           | Bakış yönünü değiştirir; araçta kamerayı çevirir. Fare tekerleği dış kamerayı yakınlaştırır ya da uzaklaştırır.                                                                                                                                                                                                                                                                          |
| Araçta `W` / `S`, `A` / `D` (ya da ok tuşları) | İleri / geri (harekete ters yönde fren), sola / sağa direksiyon.                                                                                                                                                                                                                                                                                                                         |
| Araçta `B`                                     | Park frenini çeker ya da bırakır.                                                                                                                                                                                                                                                                                                                                                        |
| Araçta `G`                                     | Araç dururken 5 m içindeki yükü (yerde duran ya da araçtan kopup durmuş) alır; yük varsa indirir.                                                                                                                                                                                                                                                                                                                                 |
| `P`                                            | Parça panelini açar: tedarikçinin teklifleri ve eldeki parçalar. Satın alma arayüz modunda yapılır.                                                                                                                                                                                                                                                                                      |
| `V`                                            | Atölyede duran aracın garajını açar ya da kapatır (`Esc` de kapatır).                                                                                                                                                                                                                                                                                                                    |
| `R`                                            | Kurtarma çağırır: ilk basış aracı adlandırır (sürülen, yoksa son sürülen; `Tab` başkasını seçer), 5 s içinde ikinci `R` çağırır. Araç durmuş olmalı; bir saat oyun zamanı sonra üsse dik olarak konur.                                                                                                                                                                                   |
| Garajda                                        | Sol tık seçili parçayı yerleştirir, sağ tık ya da `Delete` söker, sağ tuşla sürüklemek kamerayı döndürür, tekerlek yakınlaştırır. `R` / `T` / `Y` parçayı çevirir (`Shift` ile ters yöne), `M` aynalar, `Shift`+tık grup için parça seçer, `Ctrl`+`Z` / `Ctrl`+`Y` geri alır / yineler, `Enter` montajı başlatır. `N` aşınmış tekerlekleri yenileme işini başlatır.                      |
| `F5` / `F9`                                    | Hızlı kayıt / hızlı yükleme.                                                                                                                                                                                                                                                                                                                                                             |
| Oyun kolu                                      | Tetikler: ileri / geri; sol çubuk: direksiyon; kuzey düğmesi: kumandayı al / bırak; doğu düğmesi: park freni; batı düğmesi: yük al / indir; sağ omuz: sıradaki araç.                                                                                                                                                                                                                     |
| Sol `Shift` / sol `Ctrl`                       | Basılı tutulduğunda kamera hareket hızını artırır / azaltır.                                                                                                                                                                                                                                                                                                                             |
| `Esc`                                          | Serbest kamera ile arayüz modu arasında geçiş yapar.                                                                                                                                                                                                                                                                                                                                     |
| `Boşluk`                                       | Saati duraklatır; tekrar basınca seçili hızla devam eder.                                                                                                                                                                                                                                                                                                                                |
| `.` / `,`                                      | Özel hızı bir basamak artırır / azaltır (7,5× ile 10 000× arası).                                                                                                                                                                                                                                                                                                                        |
| Zaman paneli                                   | Arayüz modunda **1×**, **2×**, **5×** ve özel hız (`−`/`+` ile seçilir). Seçili düğmeye tekrar basmak saati duraklatır: düğmede yazı kalkar, duraklatma simgesi görünür; bir daha basınca devam eder. Kamera modunda yalnız seçili düğme görünür. Sağ alttaki satır oyun saatini, hızı ve kare bütçesine takıldığında ulaşılan hızı gösterir; ileri sarmayı durduran olay üstünde yazar. |

Saat, kumanda alınınca 1×’e döner; ileri sarma yalnız araç freninde dururken çalışır. İnsansız araç üssün anteniyle bağlantı ister: bağlantı koparsa araç durur ve görüntü kesilir.

İnsanlı aracın sürücüsü giysisindeki oksijeni solur; sol alttaki panel kalan süreyi gösterir. Üssün anten direğine 30 m’den yakın durunca giysi dolar. Oksijen azalınca, ana tank bitince (30 dakikalık yedek kalır) ve sürücü ölünce ileri sarma durur.

İlk iş üste başlar: iki aracın arasındaki sandığı yükleyip turuncu direklerle işaretli alana götürün ve alanda durun. Üst ortadaki panel sıradaki adımı, uzaklığı, yönü ve şirketin bakiyesini gösterir.

## Proje yapısı

| Konum                              | İçerik                                                                                                   |
| ---------------------------------- | -------------------------------------------------------------------------------------------------------- |
| [Assets/Scenes](Assets/Scenes)     | Ana simülasyon sahnesi                                                                                   |
| [Assets/Scripts](Assets/Scripts)   | N-cisim fiziği, araçlar ve sürüş, yük ve kontratlar, giysi oksijeni, serbest kamera ve gök cismi üretimi |
| [Assets/Graphics](Assets/Graphics) | URP ayarları, shader’lar ve Dünya’nın hazır arazi ve okyanus ağları                                      |
| [Assets/UI](Assets/UI)             | UI Toolkit düzeni ve stilleri                                                                            |

## Belgeler

Her konu tek bir belgede yazar; diğerleri oraya bağlantı verir.

| Konu                                                         | Belge                                              |
| ------------------------------------------------------------ | -------------------------------------------------- |
| Hedeflenen oynanış, kabul senaryoları, açık tasarım konuları | [docs/oyun-tasarimi.md](docs/oyun-tasarimi.md)     |
| Kurulum, kontroller, derleme                                 | Bu dosya                                           |
| Kodun bugünkü mimarisi ve geliştirme kuralları               | [CLAUDE.md](CLAUDE.md)                             |
| Plan, yapılanlar, kararlar, ölçümler ve kaynaklar            | [docs/yol-haritasi.md](docs/yol-haritasi.md)       |
| Paralel çalışma ve iş paketleri                              | [docs/paralel-calisma.md](docs/paralel-calisma.md) |

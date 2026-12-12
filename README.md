# SolarSystem

Güneş, Dünya ve Ay’ın karşılıklı kütleçekimini simüle eden bir Unity projesi. Gök cisimlerinin konumu ve hızı çift hassasiyetle hesaplanır. Serbest kamerayla sahneyi gezebilir ve simülasyon hızını değiştirebilirsiniz.

## Hedeflenen oyun

Oyuncu Ay’da bir nakliye şirketi kurar. Katı, sıvı ve gaz yükler için araç tasarlar, parçaları tedarik eder, üretimi planlar ve rakip şirketlerle kontratlar için yarışır. Şirket ilerledikçe roketlerle gezegenler arası taşıma da yapabilir. Oynanış kuralları, başlangıç görevleri ve geliştirme sırasında kullanılacak kabul senaryoları [Oyun tasarımı](docs/oyun-tasarimi.md) belgesindedir.

## Çalıştırma

1. Projeyi Unity Hub’a ekleyip [ProjectVersion.txt](ProjectSettings/ProjectVersion.txt) dosyasında belirtilen Unity sürümüyle açın.
2. Unity’nin paketleri çözümlemesini ve varlıkları içe aktarmasını bekleyin. URP, Input System ve diğer paketler [manifest.json](Packages/manifest.json) dosyasında tanımlıdır.
3. [Solar System](Assets/Scenes/Solar%20System.unity) sahnesini açıp **Play** düğmesine basın.

Derleme almak için **File → Build Profiles** menüsünde hedef platformu seçin, sahne listesinde **Solar System** sahnesinin etkin olduğunu kontrol edin ve **Build** düğmesine basın. [Unity Build Profiles kılavuzu](https://docs.unity.com/en-us/engine/6000.5/manual/building-and-publishing/build-settings/build-profiles)

## Kontroller

| Girdi | İşlev |
| --- | --- |
| `W` `A` `S` `D` | Kamerayı bakış yönüne göre hareket ettirir. |
| Fare | Bakış yönünü değiştirir. |
| Sol `Shift` / sol `Ctrl` | Basılı tutulduğunda kamera hareket hızını artırır / azaltır. |
| `Esc` | Serbest kamera ile arayüz modu arasında geçiş yapar. |
| `Boşluk` | Saati duraklatır; tekrar basınca seçili hızla devam eder. |
| `.` / `,` | Özel hızı bir basamak artırır / azaltır (7,5× ile 10 000× arası). |
| Zaman paneli | Arayüz modunda **1×**, **2×**, **5×** ve özel hız (`−`/`+` ile seçilir). Seçili düğmeye tekrar basmak saati duraklatır: düğmede yazı kalkar, duraklatma simgesi görünür; bir daha basınca devam eder. Kamera modunda yalnız seçili düğme görünür. Sağ alttaki satır oyun saatini, hızı ve kare bütçesine takıldığında ulaşılan hızı gösterir; ileri sarmayı durduran olay üstünde yazar. |

## Proje yapısı

| Konum | İçerik |
| --- | --- |
| [Assets/Scenes](Assets/Scenes) | Ana simülasyon sahnesi |
| [Assets/Scripts](Assets/Scripts) | N-cisim fiziği, serbest kamera ve gök cismi üretimi |
| [Assets/Graphics](Assets/Graphics) | URP ayarları, shader’lar ve Dünya’nın hazır arazi ve okyanus ağları |
| [Assets/UI](Assets/UI) | UI Toolkit düzeni ve stilleri |

Simülasyon ve görüntüleme kodunun giriş noktaları [CLAUDE.md](CLAUDE.md) dosyasında yer alır.

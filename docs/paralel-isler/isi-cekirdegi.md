# Ortak ısı çekirdeği (Aşama 6.1)

Yol haritası Aşama 6.1: vakumda iletim ve ışınım, güneş ısınması, gece soğuması. Sıvı tanklar, yaşam desteği ve elektronik aynı modeli kullanacak; bu paket yalnız çekirdeği kurar.

## Dosyalar

Yalnız bunlar: `Assets/Scripts/Thermal/*.cs`, `Assets/Tests/EditMode/ThermalNetworkTests.cs`. Başka dosyaya dokunma.

## İstenen

- `ThermalNetwork` (saf C#, MonoBehaviour değil): düğümler (ısı kapasitesi J/K, sıcaklık K, iç ısı W), düğümler arası iletim bağları (G, W/K), her düğümün uzaya ışınımı (yayınım ε, alan m², görüş katsayısı, arka plan 3 K), güneş soğurması (soğurma α, güneşe dik izdüşüm alanı m², akı W/m²; akı ve yön çağıran taraftan gelir).
- `Step(double dt)`: ileri sarmada dt saatlerce olabilir, bu yüzden koşulsuz kararlı olmalı (geri Euler; ışınım terimi her adımda doğrusallaştırılıp birkaç Newton yinelemesiyle). Adım başına bellek ayırmaz. Belirlenimci.
- Durum dışa alınabilir ve geri yüklenebilir olmalı (`double[]` sıcaklıklar); kayda bağlama sonra (`ISaveable` ile) yapılacak.
- Sabitler SI birimlerinde, Stefan–Boltzmann 5.670374419e-8.

## Testler (EditMode, NUnit)

- Tek düğüm, yalnız ışınım: analitik soğuma eğrisiyle (küçük dt) karşılaştırma.
- Güneş altında tek levha: kararlı sıcaklık (αS·A = εσA·T⁴) %0,1 içinde; gerçek Ay yüzeyi verisiyle akıl yoklaması (öğle ~390 K).
- İki düğüm iletim: enerji korunumu (dış akı yokken toplam iç enerji sabit, 1e-9 göreli).
- dt = 1 saat ve dt = 1 s ile aynı kararlı duruma varış; büyük dt’de salınım ya da NaN yok.

## Kapsam dışı

Sahne bileşeni, araç parçalarına bağlama, gölge hesabı, sıvı faz değişimi.

# Parça tanımları (Aşama 3.1)

Yol haritası 3.1: parça tanımları (ScriptableObject): profil, malzeme, kütle, rijitlik, dayanım, maliyet; bağlantı noktaları ve eklemler. Tasarım belgesi §5 ve §6’yı oku. Rijit modüller tek gövdenin çocuk çarpıştırıcılarıdır ve `PartMass` ile tartılır (CLAUDE.md, Vehicles); bu yapıyı bozma.

## Dosyalar

Yalnız bunlar: `Assets/Scripts/Parts/*.cs`, `Assets/Tests/EditMode/PartDefinitionTests.cs`. `Assets/Scripts/Vehicles/` içindeki dosyalar değişmez; `PartMass` ile nasıl birleşeceğini raporda öner.

## İstenen

- `MaterialDefinition : ScriptableObject`: yoğunluk, elastisite modülü, akma dayanımı, kg başına maliyet, ısıl özellikler (ısı çekirdeği için: özgül ısı, iletkenlik, yayınım, soğurma).
- Profiller (saf C#): dolu/boş kutu, boru, I kiriş, levha. Kesit alanı, ikinci alan momentleri, kesit modülü, ağırlık merkezi; boy verilince kütle ve eylemsizlik tensörü.
- `PartDefinition : ScriptableObject`: kimlik (kayıt için kararlı string), ad, malzeme, profil ve boy ya da sabit kütle/eylemsizlik (hazır parçalar için), maliyet, bağlantı noktaları (konum, normal, tür, ızgara adımına oturma), eklem türü (sabit, menteşe, kayar; Aşama 1.9 kararını yol haritasından oku).
- `Validate()`: eksik malzeme, sıfır/negatif boy, çakışan bağlantı noktaları gibi hataları liste olarak döndürür.

## Testler

- Profil formülleri ders kitabı değerleriyle (ör. boru, I kiriş) 1e-9 göreli.
- Alüminyum 6061 kutu profil kütlesi elle hesaplananla aynı.
- `ScriptableObject.CreateInstance` ile kurulan tanımlarda `Validate` beklenen hataları bulur.

## Kapsam dışı

Asset oluşturma (Unity yok), garaj editörü, eklem kurulumu, sahne.

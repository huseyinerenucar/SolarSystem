# Arazi dörtlü ağacının parça bütçesi (inceleme 2026-12-18)

Bağlam: `CLAUDE.md` içindeki “Terrain” paragrafı ve yol haritasının 2.3 maddesi (karar, ölçümler ve sınırlar). `TerrainQuadtree` altı küp yüzünü kamera uzaklığına göre 8. düzeye kadar böler, Burst ile 65×65 parçalar kurar ve `Graphics.RenderMesh` ile çizer. Ölçüm (`Logs/Budgets/latest.json`, ana checkout’ta): her yükseklikte 900/900 parça, 139,8/144 MiB, çizilen 679. Yani ağaç sürekli kendi `maxChunks` sınırında duruyor ve bütçe testi sınırın kendisini ölçüyor.

## Dosyalar

Yalnız bunlar: `Assets/Scripts/Terrain/TerrainQuadtree.cs`, gerekirse `Assets/Scripts/Terrain/` altında yeni bir saf C# yardımcı dosya (seçim ve boşaltma mantığını test edilebilir kılmak için), testler: `Assets/Tests/EditMode/` altında yeni dosya. `Assets/Tests/PlayMode/TerrainQuadtreeTests.cs`’ye yalnız yeni test eklenebilir; mevcut testler değişmeden geçmeli.

Dokunma: `TerrainChunkStreamer.cs`, `MoonSurface.cs`, `MoonHeightField.cs`, `TerrainHeightCube.cs`, gölgelendiriciler, `PerformanceBudget.cs` (bütçe sayıları kullanıcı kararı; öneriyi raporda yaz), sahne ve asset’ler.

## İstenen

Önce kodu oku ve aşağıdaki teşhisi doğrula; yanlışsa raporda düzelt ve doğru nedene göre çalış.

1. **Ataların bellekte kalması.** `Select` gezdiği her düğüme `lastUsed = now` yazıyor; böylece çizilmeyen ataların ağları da “kullanılmış” sayılıp bellekte kalıyor. Sınır aşılınca ikinci geçiş çocukları hazır olan ataları siliyor ve geri birleşmede (kamera uzaklaşınca) aynı parça yeniden üretiliyor. Hedef: sabit kamerada yüklü parça sayısı sınırın belirgin altında dursun (çizilenler + sınırlı bir önbellek), geri birleşmede ata parça hazır olsun ya da delik açılmasın (şimdiki kural: ata yokken çocuklar çizilmeye devam eder; korunmalı). Hangi parçaların tutulacağına açık bir kural koy (ör. çizilenler, çizilenlerin doğrudan ataları ayrı küçük bir kotada, geri kalan en eski kullanılandan boşaltılır) ve kuralı yorumda anlat.
2. **Görüş yönü.** Seçim yalnız ufka ve uzaklığa bakıyor; kameranın arkasındaki parçalar aynı ayrıntıda yükleniyor. Bölme ölçütünü değiştirme (kamera dönünce arazi yeniden kurulmasın diye bilinçli olabilir; yol haritası 2.3’e bak). Yalnız kurulum isteklerinin önceliğine görüş konisini kat: koni içindeki parçalar önce kurulur. Gölge düşüren ama koni dışında kalan parçalar çizimden düşürülmez.
3. **Ayırma.** `requests.Sort(...)` ve boşaltmadaki `scratch.Sort(...)` lambdaları her çağrıda temsilci ayırıyor (biri `this` yakalıyor). Önbelleklenmiş karşılaştırıcı kullan; kare başına yönetilen ayırma kalmasın.
4. **Çizim çağrıları.** Kare başına yaklaşık 1360 `RenderMesh` çağrısı (parça + etek alt ağı). Etek ve gövde tek çağrıda çizilebiliyorsa (gölge ayarı farklı olduğu için ayrı olabilir) birleştir; değilse dokunma ve nedenini yaz.

Davranış korunur: 8. düzey parçalar çarpışma karolarıyla bit bit aynı kalır, etekler ve yüz kenarı normalleri değişmez, `farShadows`/yükseklik küpü bağlaması aynı kalır.

## Testler

EditMode: seçim ve boşaltma mantığı saf yardımcıya alınabiliyorsa, yapay bir kamera yolu (alçalma, sabit durma, yükselme, 180° dönme) boyunca: yüklü parça sayısı sabit kamerada sınırın altında bir değerde durur; geri birleşmede yeniden kurulan parça sayısı eski kurala göre azalır; çizilen küme her karede deliksizdir (her yaprak ya kendisi ya çocukları ya bir atasıyla kaplı); kare başına ayırma yok. Mantık `MonoBehaviour`’dan ayrılamıyorsa PlayMode testi yaz (burada çalıştıramazsın, derlenmesi yeter) ve bunu raporda söyle.

## Rapor

Teşhisin hangi kısımları kodla doğrulandı, hangi kural seçildi, beklenen parça sayısı ve bellek (hesapla; ölçemezsin) ve `PerformanceBudget.cs` içindeki dörtlü ağaç bütçeleri için önerdiğin yeni değerler. Ölçülmeyen her şeyi “ölçülmedi” diye yaz.

## Kapsam dışı

Geomorph ve LOD geçişleri, 9–10. düzey, normal dokuları, yükseklik örneğinin hızlandırılması, akıtıcı.

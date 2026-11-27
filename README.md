# Kişi Albümü

[![CI](https://github.com/ahmetarifcesur/kisi-albumu/actions/workflows/ci.yml/badge.svg)](https://github.com/ahmetarifcesur/kisi-albumu/actions/workflows/ci.yml)

Bir klasördeki fotoğrafları **içindeki kişilere göre** gruplayıp kişi kişi klasörleyen, klasörün yedeğini alabilen
bir **Windows masaüstü uygulaması**. Tamamen bilgisayarında çalışır: bulut yok, API yok, hesap yok.
Fotoğrafların bilgisayarından hiç çıkmaz.

## Kurulum

`Kur.bat` dosyasına çift tıkla. Uygulama derlenir, `%LOCALAPPDATA%\Programs\KisiAlbumu` klasörüne kurulur,
**masaüstüne** ve **Başlat menüsüne** "Kişi Albümü" kısayolu eklenir. Yönetici izni gerekmez.

- **Güncellemek için:** `Kur.bat`'ı yeniden çalıştır (uygulama kapalıyken).
- **Kaldırmak için:** `Kur.bat -Kaldir`. Fotoğraflarına ve uygulama verilerine dokunulmaz.

Gereksinimler: Windows 10/11, .NET 10 SDK ve Microsoft Edge WebView2. WebView2 Windows 11'de zaten yüklüdür;
eksikse uygulama indirme sayfasını açmayı önerir. İlk açılışta yüz tanıma modelleri **bir kez** indirilir;
sonrasında internet gerekmez.

## Özellikler

| | |
|---|---|
| **Tarama** | Klasör (isteğe bağlı alt klasörlerle) taranır, her fotoğraftaki yüzler bulunur ve benzerlerine göre otomatik gruplanır. Değişmemiş dosyalar tekrar taranmaz. Türkçe karakterli yollar sorunsuz çalışır. |
| **İki tanıma modeli** | **Hızlı (SFace):** küçük ve hızlı. **Doğru (ArcFace R50):** gözlük, başörtüsü, saç modeli ve ışık farklarına karşı çok daha sağlam. Model değiştirildiğinde yüzler yeniden hesaplanır; isimler ve düzeltmeler korunur. |
| **Kişiler** | Gruplara isim ver. Yanlış yüzleri "Bu kişi değil" ile çıkar, başka kişiye taşı. İki grubu birleştir (aynı ismi vermek de birleştirir). Yabancıları "Gizle". |
| **Hafıza** | İsim verdiğin kişiler sonra taradığın **başka klasörlerde de** otomatik tanınır. |
| **Fotoğraf ara** | Bir kişinin, ya da seçtiğin birkaç kişinin **birlikte** olduğu fotoğrafları bul. Önizlemede yüzlerin üzerinde isimler görünür. |
| **Düzenle** | Fotoğraflar `Hedef\Kişi Adı\` klasörlerine **kopyalanır** (önerilen) ya da **taşınır**. Birden fazla kişinin olduğu fotoğraflar her kişinin klasörüne ya da ortak klasöre gider. Kimsenin olmadığı fotoğraflar `Kişi Yok` klasörüne konur. |
| **Geri al** | Her düzenleme kaydedilir ve tek tıkla geri alınır. Kopyalar silinir, taşınanlar eski yerine döner. Sonradan değiştirdiğin dosyalara dokunulmaz. |
| **Yedekleme** | Klasörün tamamı (resim olmayanlar dahil) **ZIP** ya da **klasör kopyası** olarak yedeklenir ve dosya sayısıyla boyut üzerinden doğrulanır. "Taşı" modunda düzenlemeden önce otomatik yedek alınabilir. Yedekler boş bir klasöre geri yüklenir. Yedek silmek onu Geri Dönüşüm Kutusu'na gönderir. |

**Masaüstü kolaylıkları**

- **Sürükle-bırak:** Bir klasörü (ya da içindeki bir fotoğrafı) pencereye sürükle; taranmak üzere seçilir.
- **Tek pencere:** Uygulama zaten açıkken tekrar açmaya çalışırsan yeni pencere açılmaz, mevcut pencere öne gelir.
- **Görev çubuğunda ilerleme:** Tarama ya da yedekleme sürerken simgede ilerleme çubuğu görünür.
- **Bildirim:** Uzun bir iş sen başka bir pencereye geçmişken biterse Windows bildirimi gelir ve simge yanıp söner.
- **Güvenli kapatma:** Bir iş sürerken kapatmaya çalışırsan uyarır.
- **Pencere hafızası:** Boyut ve konum bir sonraki açılışta hatırlanır.
- **Kısayollar:** `Ctrl+1` … `Ctrl+5` sekmeler arasında geçiş.
- Komut satırından klasörle açılabilir: `KisiAlbumu.exe "D:\Fotoğraflar\Tatil"`.

**Güvenlik kuralları:** Hiçbir dosyanın üzerine yazılmaz. Aynı isimde farklı bir dosya varsa `ad (2).jpg` olur, birebir aynısı
varsa atlanır. Yedek, yedeklenen klasörün içine konamaz. Geri yükleme sadece boş klasöre yapılır.

## Hangi tanıma modelini seçmeliyim?

Gözlük, başörtüsü ya da saç modeli değişen fotoğraflarda **ArcFace**'i seç. Aynı yüze yapay olarak gözlük ve başörtüsü
çizerek yapılan ölçüm (kosinüs benzerliği; 1 = aynı):

| | SFace | ArcFace |
|---|---|---|
| Aynı kişi + gözlük | 0,77 – 0,81 | 0,85 |
| Aynı kişi + başörtüsü | 0,74 – 0,93 | 0,80 – 0,96 |
| Aynı kişi + ikisi birden | 0,49 – 0,71 | 0,61 – 0,75 |
| **Farklı iki kişi (en yüksek)** | **0,43** | **0,07** |

SFace'te farklı iki kişinin benzerliği kendi gruplama eşiğinin (0,42) üstüne çıkabiliyor; yani hem aynı kişiyi bölebiliyor
hem de farklı kişileri karıştırabiliyor. ArcFace'te aradaki fark çok geniş.

ArcFace'in bedeli: ~290 MB tek seferlik indirme, 2-3 kat yavaş tarama. Lisansı (InsightFace) yalnızca **ticari olmayan**
kullanıma izin verir; kişisel fotoğrafların için uygundur. Model dosyası bu depoda yoktur, uygulama içinden indirilir.

## Nasıl çalışır?

1. **Yüz bulma:** OpenCV'nin [YuNet](https://github.com/opencv/opencv_zoo/tree/main/models/face_detection_yunet) modeli yüzleri ve 5 noktayı (gözler, burun, ağız köşeleri) bulur.
2. **Hizalama:** Bu 5 nokta, standart bir 112×112 yüz şablonuna denk gelecek şekilde döndürülüp ölçeklenir (`FaceEngine.SimilarityTransform`).
3. **Yüz izi:** Seçili model ([SFace](https://github.com/opencv/opencv_zoo/tree/main/models/face_recognition_sface) 128, [ArcFace](https://github.com/deepinsight/insightface) 512 sayılık) her yüz için bir vektör üretir. Aynı kişinin vektörleri birbirine yakındır. Farklı modellerin vektörleri karşılaştırılamaz; bu yüzden her yüz hangi modelle hesaplandığını saklar.
4. **Gruplama** (`ClusterService`): Önce bilinen kişilerin referans izleriyle eşleştirilir. Kalanlar açgözlü merkez kümeleme, bir düzeltme turu ve benzer grupları birleştirme adımlarıyla gruplanır. Eşikler modele özeldir (`Recognizers`).

**Masaüstü yapısı:** Uygulamanın içinde küçük bir ASP.NET Core sunucusu çalışır ve yalnızca bu bilgisayardan, her açılışta
rastgele seçilen bir portta dinler. Pencere (WinForms + WebView2) arayüzü bu sunucudan gösterir. Sunucu, `localhost` dışındaki
istekleri ve özel başlık taşımayan değişiklik isteklerini reddeder.

## Proje yapısı

```
src/KisiAlbumu/
  Program.cs            Giriş noktası: pencereli mod ya da penceresiz (KISIALBUMU_HEADLESS=1) sunucu modu
  Endpoints.cs          Tüm /api uçları
  Desktop/              MainForm (pencere, sürükle-bırak, bildirim), SingleInstance, TaskbarProgress
  Faces/                FaceEngine (OpenCV), Recognizers (model tarifleri), ModelManager (indirme), ImageIo, VectorMath
  Services/             Scan, Cluster, People, Organize, Backup, Settings, FileOps, WindowsShell
  Jobs/JobRunner.cs     Uzun işleri tek tek arka planda çalıştırır, ilerleme bildirir
  Data/Db.cs            SQLite şeması ve eski veritabanlarını güncelleme (Dapper)
  wwwroot/              Arayüz (saf HTML/CSS/JS)
tests/KisiAlbumu.Tests/
  Unit/                 Dosya yardımcıları, isim temizleme/eşleştirme, vektör matematiği, resim okuma, iş kuyruğu
  Services/             Gerçek SQLite + gerçek dosyalarla: gruplama, kişi işlemleri, model değişimi, düzenleme/geri alma, yedekleme
  Api/                  Uygulamanın kendisi bellekte çalıştırılarak: güvenlik kontrolleri, uçlar
  Support/              Geçici veri klasörü, test veritabanı, yapay yüz izleri
Kur.bat / Kur.ps1       Kurulum, güncelleme ve kaldırma
```

## Geliştirme

```powershell
dotnet run --project src/KisiAlbumu
```

Pencereyle açılır. Tarayıcıdan denemek ya da otomatik test için penceresiz mod:
`$env:KISIALBUMU_HEADLESS="1"; dotnet run --project src/KisiAlbumu` → `http://localhost:5317`.
Gerçek verine dokunmadan denemek için `KISIALBUMU_DATA` ile başka bir veri klasörü verebilirsin.

## Testler

```powershell
dotnet test
```

105 test, yaklaşık 5 saniyede çalışır. Yüz tanıma modeli gerekmez: yüz izleri yapay olarak üretilir
(aynı "kişinin" yüzleri ortak bir vektörün gürültülü kopyalarıdır). Testler kendi geçici klasörlerinde çalışır;
gerçek verine ve fotoğraflarına dokunmaz.

Testlerin yakaladığı iki gerçek hata vardı, ikisi de düzeltildi:
- SQLite'ın `NOCASE`'i Türkçe harfleri tanımıyordu; "ELİF" ile "Elif" iki ayrı kişi oluyordu (`PeopleService.NameKey`).
- Silinen bir kişinin numarası yeni bir kişiye veriliyordu, ekranda yanlış kişi görünebiliyordu (tablolar artık `AUTOINCREMENT`).

Testlerin kapsamadığı yerler: gerçek yüz bulma/tanıma kalitesi (`FaceEngine`) ve masaüstü penceresi (`Desktop/`).
Bunlar model dosyaları, örnek fotoğraflar ve gerçek pencereyle elle denendi.

Uygulama verileri (veritabanı, küçük resimler, modeller, işlem kayıtları, pencere ayarı) `%LOCALAPPDATA%\KisiAlbumu`
altında tutulur. Bu klasörü silmek uygulamayı sıfırlar; fotoğraflarına bir şey olmaz.

## Bilinen sınırlamalar

- Yalnızca Windows'ta çalışır.
- HEIC (iPhone) fotoğrafları desteklenmiyor: JPG, PNG, WEBP, BMP ve TIFF destekleniyor.
- 40 pikselden küçük yüzler (uzaktaki kalabalıklar) atlanır.
- Koyu güneş gözlüğü ve başörtüsü birlikteyken yüz bulucu bazen yüzü hiç göremez.
- Çocukların yıllar içindeki fotoğrafları farklı kişiler gibi gruplanabilir. Bunları "Birleştir" ile düzelt.

Modeller: YuNet (MIT) ve SFace (Apache-2.0) [OpenCV Zoo](https://github.com/opencv/opencv_zoo);
ArcFace R50 [InsightFace](https://github.com/deepinsight/insightface) (yalnızca ticari olmayan kullanım).

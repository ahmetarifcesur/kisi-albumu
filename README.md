# Kişi Albümü

[![CI](https://github.com/ahmetarifcesur/kisi-albumu/actions/workflows/ci.yml/badge.svg)](https://github.com/ahmetarifcesur/kisi-albumu/actions/workflows/ci.yml)

Bir klasördeki fotoğrafları **içindeki kişilere göre** gruplayıp kişi kişi klasörleyen, klasörün yedeğini alabilen,
**tamamen bilgisayarında çalışan** bir uygulama. Bulut yok, API yok, hesap yok. Fotoğrafların bilgisayarından hiç çıkmaz.

## Başlatma

`Baslat.bat` dosyasına çift tıkla. Tarayıcıda `http://localhost:5317` açılır. Bu adres yalnızca senin bilgisayarından açılabilir.

Gereksinim: .NET 10 SDK (zaten kurulu). İlk açılışta uygulama yüz tanıma modellerini (~37 MB) **bir kez** indirmeyi önerir.
Sonrasında internet bağlantısı gerekmez.

## Özellikler

| | |
|---|---|
| **Tarama** | Klasör (isteğe bağlı alt klasörlerle) taranır, her fotoğraftaki yüzler bulunur ve benzerlerine göre otomatik gruplanır. Değişmemiş dosyalar tekrar taranmaz. Türkçe karakterli yollar sorunsuz çalışır. |
| **Kişiler** | Gruplara isim ver. Yanlış yüzleri "Bu kişi değil" ile çıkar, başka kişiye taşı. İki grubu birleştir (aynı ismi vermek de birleştirir). Yabancıları "Gizle". |
| **Hafıza** | İsim verdiğin kişiler sonra taradığın **başka klasörlerde de** otomatik tanınır. |
| **Fotoğraf ara** | Bir kişinin, ya da seçtiğin birkaç kişinin **birlikte** olduğu fotoğrafları bul. Önizlemede yüzlerin üzerinde isimler görünür. |
| **Düzenle** | Fotoğraflar `Hedef\Kişi Adı\` klasörlerine **kopyalanır** (önerilen) ya da **taşınır**. Birden fazla kişinin olduğu fotoğraflar her kişinin klasörüne ya da ortak klasöre gider. Kimsenin olmadığı fotoğraflar `Kişi Yok` klasörüne konur. |
| **Geri al** | Her düzenleme kaydedilir ve tek tıkla geri alınır. Kopyalar silinir, taşınanlar eski yerine döner. Sonradan değiştirdiğin dosyalara dokunulmaz. |
| **Yedekleme** | Klasörün tamamı (resim olmayanlar dahil) **ZIP** ya da **klasör kopyası** olarak yedeklenir ve dosya sayısıyla boyut üzerinden doğrulanır. "Taşı" modunda düzenlemeden önce otomatik yedek alınabilir. Yedekler boş bir klasöre geri yüklenir. Yedek silmek onu Geri Dönüşüm Kutusu'na gönderir. |

**Güvenlik kuralları:** Hiçbir dosyanın üzerine yazılmaz. Aynı isimde farklı bir dosya varsa `ad (2).jpg` olur, birebir aynısı varsa atlanır.
Yedek, yedeklenen klasörün içine konamaz. Geri yükleme sadece boş klasöre yapılır.

## Nasıl çalışır?

1. **Yüz bulma:** OpenCV'nin [YuNet](https://github.com/opencv/opencv_zoo/tree/main/models/face_detection_yunet) modeli yüzleri ve 5 noktayı (gözler, burun, ağız köşeleri) bulur.
2. **Hizalama:** Bu 5 nokta, standart bir 112×112 yüz şablonuna denk gelecek şekilde döndürülüp ölçeklenir (`FaceEngine.SimilarityTransform`).
3. **Yüz izi:** [SFace](https://github.com/opencv/opencv_zoo/tree/main/models/face_recognition_sface) modeli her yüz için 128 sayılık bir vektör üretir. Aynı kişinin vektörleri birbirine yakındır (kosinüs benzerliği).
4. **Gruplama** (`ClusterService`): Önce bilinen kişilerin referans izleriyle eşleştirilir (benzerlik ≥ 0,40). Kalanlar açgözlü merkez kümeleme, bir düzeltme turu ve benzer grupları birleştirme adımlarıyla gruplanır.

## Proje yapısı

```
src/KisiAlbumu/
  Program.cs            Sunucu, güvenlik ara katmanı (yalnızca localhost + özel başlık)
  Endpoints.cs          Tüm /api uçları
  Faces/                FaceEngine (OpenCV), ModelManager (model indirme), ImageIo, VectorMath
  Services/             ScanService, ClusterService, PeopleService, OrganizeService, BackupService, FileOps, WindowsShell
  Jobs/JobRunner.cs     Uzun işleri tek tek arka planda çalıştırır, ilerleme bildirir
  Data/Db.cs            SQLite şeması (Dapper)
  wwwroot/              Arayüz (saf HTML/CSS/JS)
tests/KisiAlbumu.Tests/
  Unit/                 Dosya yardımcıları, isim temizleme/eşleştirme, vektör matematiği, resim okuma, iş kuyruğu
  Services/             Gerçek SQLite + gerçek dosyalarla: gruplama, kişi işlemleri, düzenleme/geri alma, yedekleme
  Api/                  Uygulamanın kendisi bellekte çalıştırılarak: güvenlik kontrolleri, uçlar
  Support/              Geçici veri klasörü, test veritabanı, yapay yüz izleri
```

## Testler

```powershell
dotnet test
```

96 test, yaklaşık 5 saniyede çalışır. Yüz tanıma modeli gerekmez: yüz izleri yapay olarak üretilir
(aynı "kişinin" yüzleri ortak bir vektörün gürültülü kopyalarıdır). Testler kendi geçici klasörlerinde çalışır;
gerçek verine ve fotoğraflarına dokunmaz.

Testlerin yakaladığı iki gerçek hata vardı, ikisi de düzeltildi:
- SQLite'ın `NOCASE`'i Türkçe harfleri tanımıyordu; "ELİF" ile "Elif" iki ayrı kişi oluyordu (`PeopleService.NameKey`).
- Silinen bir kişinin numarası yeni bir kişiye veriliyordu, ekranda yanlış kişi görünebiliyordu (tablolar artık `AUTOINCREMENT`).

Testlerin kapsamadığı yer: gerçek yüz bulma/tanıma kalitesi (`FaceEngine`). Bu kısım, model dosyaları ve gerçek fotoğraflarla elle denendi.

Uygulama verileri (veritabanı, küçük resimler, modeller, işlem kayıtları) `%LOCALAPPDATA%\KisiAlbumu` altında tutulur.
Bu klasörü silmek uygulamayı sıfırlar; fotoğraflarına bir şey olmaz.

## Bilinen sınırlamalar

- HEIC (iPhone) fotoğrafları desteklenmiyor: JPG, PNG, WEBP, BMP ve TIFF destekleniyor.
- 40 pikselden küçük yüzler (uzaktaki kalabalıklar) atlanır.
- Profilden ya da çok karanlık çekilmiş yüzler bazen ayrı bir gruba düşebilir. Bunları "Birleştir" ile düzelt.
- Çocukların yıllar içindeki fotoğrafları farklı kişiler gibi gruplanabilir.

Modeller: YuNet (MIT) ve SFace (Apache-2.0), OpenCV Zoo.

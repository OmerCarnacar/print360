// ============================================================
//  Print360 - ORTAK YARDIMCILAR
//  Sunucu ajani, web paneli, masaustu paneli VE istemci ajani bu dosyayla
//  birlikte derlenir. Testler de (tests\) AYNI dosyayi derler: boylece test
//  edilen sey uretimdeki kodun KENDISIDIR, bir kopyasi degil. Kopya testler,
//  uretim kodu degistiginde de gecmeye devam eder ve hicbir seyi kanitlamaz.
// ============================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;

static class Ortak
{
    // ------------------------------------------------------------------
    // ASCII IS KIMLIGI (Base64Url)
    // Turkce harfler HTTP basliklarinda (ASCII tasir), sorgu dizesinde (kod
    // sayfasina gore cozulur) ve araya giren her katmanda bozulabiliyordu.
    // Kimlik olarak ADIN KENDISI tasinmaz: UTF-8 baytlarinin Base64Url'u
    // tasinir; icinde yalnizca A-Z a-z 0-9 - _ bulunur.
    // ------------------------------------------------------------------
    public static string B64Kodla(string s)
    {
        string b = Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? ""));
        return b.Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    // Base64Url degilse null doner (eski surum adi duz gonderebilir).
    public static string B64Coz(string s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            bool gecerli = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')
                        || (c >= '0' && c <= '9') || c == '-' || c == '_';
            if (!gecerli) return null;
        }
        string b = s.Replace('-', '+').Replace('_', '/');
        int kalan = b.Length % 4;
        if (kalan == 1) return null;
        if (kalan == 2) b += "==";
        else if (kalan == 3) b += "=";
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(b)); }
        catch { return null; }
    }

    // Yuzde-kodlu adi coz (eski surum sunucular). "%" yoksa oldugu gibi birakir.
    public static string YuzdeCoz(string s)
    {
        if (string.IsNullOrEmpty(s) || s.IndexOf('%') < 0) return s;
        try { return Uri.UnescapeDataString(s); } catch { return s; }
    }

    // ------------------------------------------------------------------
    // SORGU DIZESI COZUMU (UTF-8)
    // HttpListener.QueryString degerleri ISLETIM SISTEMININ ANSI kod
    // sayfasiyla cozer (Turkce sunucuda windows-1254); istemci UTF-8 kodlar.
    // "%C4%B1" (Turkce i) sunucuda bozuluyor, onaylanan is kuyrukta
    // bulunamiyor ve ayni is sonsuza kadar yeniden veriliyordu.
    // Ham URL'yi (RawUrl) kendimiz UTF-8 ile cozuyoruz.
    // ------------------------------------------------------------------
    public static string SorguDegeri(string rawUrl, string ad)
    {
        try
        {
            if (rawUrl == null) return null;
            int s = rawUrl.IndexOf('?');
            if (s < 0) return null;
            string[] parcalar = rawUrl.Substring(s + 1).Split('&');
            for (int i = 0; i < parcalar.Length; i++)
            {
                int e = parcalar[i].IndexOf('=');
                if (e < 0) continue;
                if (!string.Equals(parcalar[i].Substring(0, e), ad, StringComparison.OrdinalIgnoreCase)) continue;
                string deger = parcalar[i].Substring(e + 1).Replace("+", "%20");
                try { return Uri.UnescapeDataString(deger); } catch { return deger; }
            }
            return null;
        }
        catch { return null; }
    }

    // Arama kutusu: "fis" yazan FİŞ'i, "FILE" yazan file'i bulmali. Yalniz OrdinalIgnoreCase
    // i/İ ve ı/I eslerini tanimaz; yalniz tr-TR de i/I esini tanimaz. Ikisinden biri yeter.
    public static bool MetinIcerir(string metin, string aranan)
    {
        if (string.IsNullOrEmpty(aranan)) return true;
        metin = metin ?? "";
        return metin.IndexOf(aranan, StringComparison.OrdinalIgnoreCase) >= 0
            || new System.Globalization.CultureInfo("tr-TR").CompareInfo.IndexOf(metin, aranan, System.Globalization.CompareOptions.IgnoreCase) >= 0;
    }

    // ------------------------------------------------------------------
    // CSV ALANI (Excel formul enjeksiyonuna karsi)
    // Belge ve kullanici adlari disaridan gelir. "=", "+", "-", "@" ile
    // baslayan alan Excel'de FORMUL olarak yorumlanir (=cmd|'/c calc'!A1).
    // Basa tek tirnak koyunca Excel alani metin sayar.
    // ------------------------------------------------------------------
    public static string CsvAlan(string s)
    {
        s = s ?? "";
        if (s.Length > 0 && "=+-@".IndexOf(s[0]) >= 0) s = "'" + s;
        if (s.Contains(";") || s.Contains("\"") || s.Contains("\n"))
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }

    // ------------------------------------------------------------------
    // GUNLUK YAZIMI (kilitli)
    // Sunucuda istekler ThreadPool'da, istemcide yedi ayri thread ayni dosyaya
    // yazar. Kilitsiz es zamanli AppendAllText cagrilari "dosya kullanimda"
    // hatasi verir ve catch { } bunu SESSIZCE yutar: olcumde 7 thread x 200
    // satirin %56,8'i hic yazilmadi. Tum yazimlar tek kilitten gecer; virus
    // tarayici gibi disaridan kilitler icin kisa yeniden deneme yapilir.
    // ------------------------------------------------------------------
    static readonly object dosyaKilit = new object();
    public const long GunlukSiniri = 5 * 1024 * 1024;

    // Basariliysa null, degilse son hata mesajini doner.
    public static string DosyayaEkle(string dosya, string satir)
    {
        string hata = null;
        lock (dosyaKilit)
        {
            for (int i = 0; i < 5; i++)
            {
                try { File.AppendAllText(dosya, satir); return null; }
                catch (Exception ex) { hata = ex.Message; Thread.Sleep(50); }
            }
        }
        return hata;
    }

    // GUNLUGUN KENDISI YAZILAMAZSA (logs klasorune izin yok, disk dolu, dosya
    // kilitli) eskiden HICBIR iz kalmiyordu: sorunun kaydi tam da sorun yuzunden
    // yok oluyordu. Bu durumda %TEMP%\Print360-<ad> yedek gunlugune yazilir;
    // yedege gecis ve sebebi ilk satirda belirtilir.
    public static string YedekKlasor = Path.GetTempPath();
    static readonly HashSet<string> yedegeGecildi = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public static string YedekGunlukYolu(string dosya)
    {
        return Path.Combine(YedekKlasor, "Print360-" + Path.GetFileName(dosya));
    }

    // Gunluk 5 MB'i gecince ".1" olarak devredilir (tek kusak) - disk dolmaz.
    public static void Gunluk(string dosya, string mesaj)
    {
        lock (dosyaKilit)
        {
            try
            {
                var fi = new FileInfo(dosya);
                if (fi.Exists && fi.Length >= GunlukSiniri)
                {
                    string eski = dosya + ".1";
                    if (File.Exists(eski)) File.Delete(eski);
                    File.Move(dosya, eski);
                }
            }
            catch { }
        }
        string satir = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + mesaj + "\r\n";
        string hata = DosyayaEkle(dosya, satir);
        if (hata == null) return;
        string yedek = YedekGunlukYolu(dosya);
        bool ilk;
        lock (yedegeGecildi) ilk = yedegeGecildi.Add(dosya);
        if (ilk)
            DosyayaEkle(yedek, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  GUNLUK YAZILAMIYOR: " + dosya
                + " | hata: " + hata + " | kayitlar bu yedek dosyaya yaziliyor\r\n");
        DosyayaEkle(yedek, satir);
    }

    // ------------------------------------------------------------------
    // HATA AYIKLAMA MODU (makine geneli tek anahtar)
    // Acikken istemci, sunucu ajanlari ve panel HER adimi ayrintili yazar:
    // HTTP istekleri ve sureleri, yazici kararlari, motor cagrilari, dosya
    // durumlari. Anahtar bir dosyadir (icerik = bitis zamani): tepsiden ya da
    // panelden acilir, 24 saat sonra KENDILIGINDEN kapanir - unutulup gunlugu
    // sisirmesin. Ayar dosyasi degil dosya olmasinin sebebi: yonetici
    // yetkisi gerektirmeden ve ajanlari yeniden baslatmadan acilabilmesi.
    // ------------------------------------------------------------------
    public static string HataAyiklamaDosyasi = @"C:\Print360\hata-ayiklama.txt";
    public static Func<DateTime> HaSimdi = delegate { return DateTime.Now; };
    static DateTime _haBitis = DateTime.MinValue, _haOkuma = DateTime.MinValue;
    static string _haOkunanDosya;
    static readonly object _haKilit = new object();

    public static DateTime HataAyiklamaBitisi()
    {
        lock (_haKilit)
        {
            DateTime t = HaSimdi();
            if (_haOkunanDosya == HataAyiklamaDosyasi && (t - _haOkuma).TotalSeconds < 10) return _haBitis;
            _haOkuma = t; _haOkunanDosya = HataAyiklamaDosyasi;
            _haBitis = DateTime.MinValue;
            try
            {
                if (File.Exists(HataAyiklamaDosyasi))
                {
                    DateTime b;
                    string ic = File.ReadAllText(HataAyiklamaDosyasi).Trim();
                    if (DateTime.TryParseExact(ic, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture,
                                               System.Globalization.DateTimeStyles.None, out b)) _haBitis = b;
                }
            }
            catch { }
            return _haBitis;
        }
    }

    public static bool HataAyiklamaAcik() { return HataAyiklamaBitisi() > HaSimdi(); }

    // Acar (sure kadar) ya da kapatir. Basariliysa null, degilse hata mesaji.
    public static string HataAyiklamaAyarla(bool ac, TimeSpan sure)
    {
        try
        {
            if (ac)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(HataAyiklamaDosyasi));
                File.WriteAllText(HataAyiklamaDosyasi, HaSimdi().Add(sure).ToString("yyyy-MM-dd HH:mm:ss"));
            }
            else if (File.Exists(HataAyiklamaDosyasi)) File.Delete(HataAyiklamaDosyasi);
            lock (_haKilit) _haOkuma = DateTime.MinValue;   // hemen gecerli olsun
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern int GetOEMCP();
    public static Encoding KonsolKodlamasi()
    {
        try { return Encoding.GetEncoding(GetOEMCP()); } catch { return Encoding.Default; }
    }

    // Gizli bilgiyi maskele: "ClientKey=abc" -> "ClientKey=*** (3 karakter)"
    public static string GizliMaskele(string satir)
    {
        if (satir == null) return null;
        int e = satir.IndexOf('=');
        if (e <= 0) return satir;
        string ad = satir.Substring(0, e).Trim().ToLowerInvariant();
        if (ad == "clientkey" || ad == "password" || ad == "sifre" || ad == "pwd" || ad.Contains("password") || ad.Contains("sifre") || ad == "key")
        {
            string deger = satir.Substring(e + 1).Trim();
            return satir.Substring(0, e + 1) + (deger.Length == 0 ? "(bos)" : "*** (" + deger.Length + " karakter)");
        }
        return satir;
    }

    // ------------------------------------------------------------------
    // KLASOR DENETIMI (baslangicta). Klasor yoksa olusturulur; yazma izni,
    // disk doluluğu ayri ayri sinanir. Sorun yoksa bos liste doner.
    // Eskiden izin sorunu ilk iste, belirsiz bir "Erisim engellendi" ile
    // ortaya cikiyordu - hangi klasor, hangi kullanici belli degildi.
    // ------------------------------------------------------------------
    public const long AzBosAlanBayt = 500L * 1024 * 1024;

    public static List<string> KlasorDenetle(IEnumerable<string> klasorler)
    {
        var sorunlar = new List<string>();
        string kim = Environment.UserDomainName + "\\" + Environment.UserName;
        foreach (var k in klasorler)
        {
            try { Directory.CreateDirectory(k); }
            catch (Exception ex) { sorunlar.Add("KLASOR OLUSTURULAMADI: " + k + " | kullanici: " + kim + " | " + ex.Message); continue; }
            string deneme = Path.Combine(k, ".yazma-denemesi-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try { File.WriteAllText(deneme, "x"); File.Delete(deneme); }
            catch (Exception ex) { sorunlar.Add("YAZMA IZNI YOK: " + k + " | kullanici: " + kim + " | " + ex.Message); continue; }
            try
            {
                string kok = Path.GetPathRoot(Path.GetFullPath(k));
                if (!string.IsNullOrEmpty(kok) && !kok.StartsWith("\\\\"))
                {
                    var d = new DriveInfo(kok);
                    if (d.IsReady && d.AvailableFreeSpace < AzBosAlanBayt)
                        sorunlar.Add("DISK DOLMAK UZERE: " + kok + " bos alan " + (d.AvailableFreeSpace / (1024 * 1024)) + " MB ("
                                   + k + ") - yeni isler yazilamayabilir");
                }
            }
            catch { }
        }
        return sorunlar;
    }

    // ------------------------------------------------------------------
    // BAGLANTI HATASINI INSAN DILINE CEVIR. "Unable to connect to the remote
    // server" kimseye sorunun nerede oldugunu soylemiyordu. Her durum icin
    // OLASI SEBEP ve NEREYE BAKILACAGI yazilir.
    // ------------------------------------------------------------------
    public static string BaglantiHatasiAcikla(WebExceptionStatus durum, int httpKodu, string ham, string makine)
    {
        return BaglantiHatasiAcikla(durum, httpKodu, ham, makine, null);
    }

    // govde: sunucunun yanit govdesi (biliniyorsa). Print360 sifre reddinde
    // "YETKISIZ" doner; 403 baska bir govdeyle geldiyse onu Print360 degil,
    // aradaki bir VEKIL SUNUCU ya da guvenlik duvari vermistir. Eskiden her 403
    // "istemci sifresi reddedildi" sayiliyordu - yanlis yere yonlendiriyordu.
    public static string BaglantiHatasiAcikla(WebExceptionStatus durum, int httpKodu, string ham, string makine, string govde)
    {
        if (httpKodu == 407)
            return "VEKIL SUNUCU KIMLIK DOGRULAMASI ISTIYOR (407): bu makinenin Windows vekil (proxy) ayari Print360 "
                 + "sunucusuna giden baglantiyi kendi uzerinden geciriyor. Sunucu adresini vekil istisnalarina ekleyin. | " + ham;
        if (httpKodu == 403 && govde != null && govde.IndexOf("YETKISIZ", StringComparison.Ordinal) < 0)
            return "ERISIM ENGELLENDI (403) AMA YANIT PRINT360'TAN GELMIYOR: arada bir vekil sunucu (proxy) ya da "
                 + "guvenlik duvari baglantiyi engelliyor. Sunucu adresini vekil istisnalarina ekleyin. | " + ham;
        if (httpKodu == 403)
            return "ISTEMCI SIFRESI REDDEDILDI (403): bu makine sunucuda BASKA bir sifreyle kayitli. "
                 + "Print360.ini icindeki ClientKey'i sunucudakiyle ayni yapin ya da sunucu panelinden '"
                 + makine + "' kaydini silip istemciyi yeniden baslatin.";
        if (httpKodu == 404)
            return "SUNUCU ADRESI YANLIS ya da sunucu eski surumde (404): adres Print360 paneline mi gidiyor? | " + ham;
        if (httpKodu >= 500)
            return "SUNUCU HATASI (" + httpKodu + "): sunucu istegi isleyemedi - sunucudaki C:\\Print360\\logs\\dashboard.log'a bakin | " + ham;
        switch (durum)
        {
            case WebExceptionStatus.NameResolutionFailure:
                return "SUNUCU ADI COZULEMEDI (DNS): ad yanlis yazilmis ya da bu agdan gorunmuyor - IP adresiyle deneyin | " + ham;
            case WebExceptionStatus.ConnectFailure:
                return "SUNUCUYA BAGLANILAMADI: sunucu kapali, panel calismiyor ya da guvenlik duvari portu engelliyor | " + ham;
            case WebExceptionStatus.Timeout:
                return "ZAMAN ASIMI: sunucu yanit vermedi - ag cok yavas ya da sunucu asiri mesgul | " + ham;
            case WebExceptionStatus.TrustFailure:
                return "SERTIFIKA REDDEDILDI: sunucu sertifikasi degismis ya da Print360.ini'deki CertHash eslesmiyor | " + ham;
            case WebExceptionStatus.SecureChannelFailure:
                return "GUVENLI BAGLANTI KURULAMADI: TLS surumu uyusmuyor olabilir (eski Windows'ta TLS 1.2 kapali) "
                     + "ya da sunucu sertifikasi degismis / CertHash eslesmiyor | " + ham;
            case WebExceptionStatus.ReceiveFailure:
            case WebExceptionStatus.ConnectionClosed:
            case WebExceptionStatus.KeepAliveFailure:
                return "BAGLANTI AKTARIM SIRASINDA KOPTU: is sunucuda kuyrukta kalir ve yeniden indirilir | " + ham;
            case WebExceptionStatus.ProxyNameResolutionFailure:
                return "VEKIL SUNUCU (PROXY) BULUNAMADI: Windows proxy ayarlarini denetleyin | " + ham;
            default:
                return ham + " (" + durum + ")";
        }
    }

    public static string BaglantiHatasiAcikla(Exception ex, string makine)
    {
        var wex = ex as WebException;
        if (wex == null) return ex.Message;
        var r = wex.Response as HttpWebResponse;
        int kod = 0;
        string govde = null;
        try
        {
            if (r != null)
            {
                kod = (int)r.StatusCode;
                using (var st = r.GetResponseStream())
                {
                    var b = new byte[2048];
                    int n = st.Read(b, 0, b.Length);
                    govde = Encoding.UTF8.GetString(b, 0, Math.Max(0, n));
                }
            }
        }
        catch { }
        return BaglantiHatasiAcikla(wex.Status, kod, wex.Message, makine, govde);
    }

    // ------------------------------------------------------------------
    // VEKIL SUNUCU (PROXY) KARARI. .NET varsayilan olarak Windows'un vekil
    // ayarini kullanir. Bazi makinelerde bu ayar Print360 sunucusuna giden
    // baglantiyi da vekile yonlendirir ve vekil bunu engeller; ayni makine
    // RDP ile sunucuya DOGRUDAN baglanabildigi halde cikti alamaz. Tersi de
    // olabilir: sunucuya yalnizca vekil uzerinden ulasilir.
    // Kural: varsayilan (sistem ayari) ile baslanir; ulasilamazsa VE bu adres
    // icin bir vekil tanimliysa diger yol denenir. Calisan yol korunur.
    // ------------------------------------------------------------------
    public static volatile bool DogrudanBaglan;     // false: Windows vekil ayari (varsayilan)
    public static Func<Uri, Uri> VekilBul = delegate(Uri hedef)
    {
        try
        {
            var sp = WebRequest.GetSystemWebProxy();
            if (sp.IsBypassed(hedef)) return null;
            Uri v = sp.GetProxy(hedef);
            return (v == null || v == hedef || v.Equals(hedef)) ? null : v;
        }
        catch { return null; }
    };

    // Istege uygulanacak vekil: null = dogrudan; varsayilanda dokunulmaz.
    public static void VekilUygula(HttpWebRequest istek)
    {
        if (DogrudanBaglan) istek.Proxy = null;
    }

    // Ulasilamama hatasindan sonra cagrilir. Yol degistiyse gunluge yazilacak
    // aciklamayi, degismediyse null doner.
    public static string VekilDegerlendir(Uri hedef, WebExceptionStatus durum, int httpKodu)
    {
        bool ulasilamadi = durum == WebExceptionStatus.ConnectFailure || durum == WebExceptionStatus.Timeout
                        || durum == WebExceptionStatus.NameResolutionFailure || durum == WebExceptionStatus.ProxyNameResolutionFailure
                        || httpKodu == 407 || (httpKodu == 403 && !DogrudanBaglan);
        if (!ulasilamadi || hedef == null) return null;
        Uri vekil = VekilBul(hedef);
        if (vekil == null) return null;            // vekil yok: denenecek baska yol yok
        DogrudanBaglan = !DogrudanBaglan;
        return DogrudanBaglan
            ? "BAGLANTI YOLU DEGISTI: Windows vekil sunucusu (" + vekil + ") uzerinden ulasilamadi; sunucuya DOGRUDAN baglanilacak"
            : "BAGLANTI YOLU DEGISTI: dogrudan ulasilamadi; Windows vekil sunucusu (" + vekil + ") uzerinden denenecek";
    }

    // Panel icin sanal yazici satirlari: [yazici, kullanici, oturum durumu, bagli bilgisayar, port].
    // yazicilar: [ad, port, surucu]; oturumlar: [id, kullanici, istemci, durum, istasyon].
    public static List<string[]> SanalYaziciSatirlari(IEnumerable<string[]> yazicilar, IEnumerable<string[]> oturumlar)
    {
        var liste = oturumlar.ToList();
        var l = new List<string[]>();
        foreach (var y in yazicilar)
        {
            if (y.Length == 0 || !y[0].StartsWith("Print360", StringComparison.OrdinalIgnoreCase)) continue;
            int t = y[0].LastIndexOf(" - ", StringComparison.Ordinal);
            string u = t >= 0 ? y[0].Substring(t + 3).Trim() : "";
            string[] o = null;
            foreach (var x in liste)
            {
                if (x.Length < 5 || !string.Equals(x[1], u, StringComparison.OrdinalIgnoreCase)) continue;
                if (o == null || (x[3] == "Active" && o[3] != "Active")) o = x;
            }
            string durum = o == null ? "Oturum yok" : o[3] == "Active" ? "Bagli" : o[3] == "Disconnected" ? "Kopuk" : o[3];
            l.Add(new[] { y[0], u, durum, o == null ? "" : o[2], y.Length > 1 ? y[1] : "" });
        }
        l.Sort((a, b) => string.Compare(a[0], b[0], StringComparison.OrdinalIgnoreCase));
        return l;
    }

    // RDP ile bagli olup Print360 yazicisi olmayan kullanicilar. oturumlar: [id, kullanici, istemci,
    // durum, istasyon]. Yazici yoksa cikti Print360'a hic ulasmaz ve hicbir yerde iz kalmazdi.
    public static List<string> YazicisizKullanicilar(IEnumerable<string[]> oturumlar, IEnumerable<string> yazicilar)
    {
        var var_ = new HashSet<string>(yazicilar, StringComparer.OrdinalIgnoreCase);
        var l = new List<string>();
        foreach (var o in oturumlar)
        {
            if (o.Length < 5 || o[3] != "Active" || !o[4].StartsWith("RDP", StringComparison.OrdinalIgnoreCase)) continue;
            string u = (o[1] ?? "").Trim();
            if (u.Length == 0 || u.EndsWith("$") || u.IndexOfAny(new[] { '"', '\\', '/', ':', '*', '?', '<', '>', '|' }) >= 0) continue;
            if (var_.Contains("Print360 - " + u) || l.Exists(x => x.Equals(u, StringComparison.OrdinalIgnoreCase))) continue;
            l.Add(u);
        }
        return l;
    }

    // Sunucudan gelen is dosyasi yalnizca PDF/XPS olabilir. Tur denetimi olmadan sahte bir sunucu
    // "x__PDF.exe" gonderip istemcide program calistirabilirdi (PDF modu dosyayi kabukla acar).
    public static bool IsDosyasiTuruGecerli(string ad)
    {
        string u = (Path.GetExtension(ad ?? "") ?? "").ToLowerInvariant();
        return u == ".pdf" || u == ".xps";
    }

    public static string IsDosyaAdiGuvenli(string ad)
    {
        string s = ad ?? "";
        foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        if (s.Trim('.', ' ').Length == 0) s = "is";
        return IsDosyasiTuruGecerli(s) ? s : s + ".pdf";
    }

    // HATANIN TAM DOKUMU. Yalnizca ex.Message yazmak sebebi gizliyordu: hangi tur hata, hangi
    // soket/Windows kodu, HTTP yaniti, ic hata zinciri ve kodun neresinde oldugu kayboluyordu.
    // Sifre (key=...) maskelenir. Tek satirdir; ayni hata icin ayni metni uretir.
    public const string HATA_ONEKI = "[HATA ";
    public static string HataDetayi(Exception ex)
    {
        if (ex == null) return "";
        var sb = new StringBuilder(HATA_ONEKI);
        int derinlik = 0;
        for (var e = ex; e != null && derinlik < 6; e = e.InnerException, derinlik++)
        {
            if (derinlik > 0) sb.Append(" <- IC HATA: ");
            sb.Append(e.GetType().FullName).Append(": ").Append((e.Message ?? "").Replace("\r", " ").Replace("\n", " ").Trim());
            var w = e as WebException;
            if (w != null)
            {
                sb.Append(" (web durumu ").Append(w.Status);
                var r = w.Response as HttpWebResponse;
                if (r != null)
                {
                    try
                    {
                        sb.Append(", HTTP ").Append((int)r.StatusCode).Append(' ').Append(r.StatusDescription)
                          .Append(", adres ").Append(r.ResponseUri)
                          .Append(r.Headers["X-Print360"] != null ? ", yanit Print360'tan" : ", yanit Print360'tan DEGIL");
                    }
                    catch { }
                }
                sb.Append(')');
            }
            var so = e as System.Net.Sockets.SocketException;
            if (so != null) sb.Append(" (soket hatasi ").Append(so.SocketErrorCode).Append(", kod ").Append(so.NativeErrorCode).Append(')');
            var wn = e as System.ComponentModel.Win32Exception;
            if (wn != null && so == null) sb.Append(" (Windows hata kodu ").Append(wn.NativeErrorCode).Append(')');
            if (so == null && wn == null && w == null && e.HResult != 0) sb.Append(" (HRESULT 0x").Append(e.HResult.ToString("X8")).Append(')');
        }
        string yer = HataYeri(ex);
        if (yer.Length > 0) sb.Append(" | YER: ").Append(yer);
        sb.Append(']');
        return System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"(?i)\bkey=[^&\s,)]*", "key=***");
    }

    // Kendi kodumuzdaki son cagrilar (sistem kutuphanesi kareleri atlanir).
    static string HataYeri(Exception ex)
    {
        try
        {
            var st = new System.Diagnostics.StackTrace(ex, false);
            var l = new List<string>();
            foreach (var f in st.GetFrames() ?? new System.Diagnostics.StackFrame[0])
            {
                var m = f.GetMethod();
                if (m == null || m.DeclaringType == null) continue;
                string ns = m.DeclaringType.Namespace ?? "";
                if (ns.StartsWith("System") || ns.StartsWith("Microsoft")) continue;
                l.Add(m.DeclaringType.Name + "." + m.Name);
                if (l.Count == 4) break;
            }
            return string.Join(" < ", l.ToArray());
        }
        catch { return ""; }
    }

    // KULLANIMDAKI DLL'I DEGISTIR. Yuklu bir DLL'in uzerine yazilamaz ama ADI degistirilebilir:
    // yenisi yanina yazilir, eskisi kenara alinir, yenisi yerine gecer. Eskiyi yuklemis surecler
    // kapanana kadar eski kodla calisir. Donus: "ayni" | "degisti" | "yok" (hedef kurulu degil).
    public static string DllDegistir(string hedef, byte[] yeni)
    {
        if (yeni == null || yeni.Length == 0 || !File.Exists(hedef)) return "yok";
        byte[] eski;
        using (var fs = new FileStream(hedef, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        { eski = new byte[fs.Length]; int o = 0, n; while (o < eski.Length && (n = fs.Read(eski, o, eski.Length - o)) > 0) o += n; }
        if (eski.Length == yeni.Length)
        {
            bool ayni = true;
            for (int i = 0; i < eski.Length; i++) if (eski[i] != yeni[i]) { ayni = false; break; }
            if (ayni) return "ayni";
        }
        // Onceki degisimlerden kalanlar (artik yuklu degilse silinir)
        try { foreach (var f in Directory.GetFiles(Path.GetDirectoryName(hedef), Path.GetFileName(hedef) + ".*.old")) try { File.Delete(f); } catch { } } catch { }
        string gecici = hedef + ".yeni";
        File.WriteAllBytes(gecici, yeni);
        string kenar = hedef + "." + DateTime.Now.ToString("yyyyMMddHHmmssfff") + ".old";
        File.Move(hedef, kenar);
        try { File.Move(gecici, hedef); }
        catch { try { File.Move(kenar, hedef); } catch { } throw; }   // kayitli DLL yolu bos kalmasin
        try { File.Delete(kenar); } catch { }   // yuklu degilse hemen gider
        return "degisti";
    }

    // GUNCELLEME IMZASI. Istemci indirdigi exe'yi yalnizca dogru imzayla calistirir.
    public static bool ImzaGecerli(byte[] veri, byte[] imza, string acikAnahtarXml)
    {
        if (veri == null || imza == null || imza.Length == 0 || string.IsNullOrEmpty(acikAnahtarXml)) return false;
        try
        {
            using (var rsa = new System.Security.Cryptography.RSACryptoServiceProvider())
            {
                rsa.PersistKeyInCsp = false;
                rsa.FromXmlString(acikAnahtarXml);
                return rsa.VerifyData(veri, "SHA256", imza);
            }
        }
        catch { return false; }
    }

    // Durum penceresinin yazici adina ekledigi etiketleri atar. Eskiden secili satir metni
    // etiketiyle birlikte kaydediliyordu ("Xerox   [1. SIRA - benim yazicim]"): boyle bir
    // yazici olmadigi icin sira bozuluyor, "Siradan cikar" da gercek adi silemiyordu.
    public static string YaziciAdiTemizle(string ad)
    {
        string s = (ad ?? "").Trim();
        string eski;
        do
        {
            eski = s;
            s = System.Text.RegularExpressions.Regex.Replace(s,
                @"\s{2,}(\[(1\. SIRA - benim yazicim|\d+\. yedek)\]|\(Windows varsayilani\)|\(varsayilan\))$", "").Trim();
        } while (s != eski);
        return s;
    }

    // ------------------------------------------------------------------
    // YARIM DOSYA DENETIMI. Aktarim yarida kesilirse (RDP koptu, ag dustu)
    // dosya eksik kalir. Eskiden yaziciya gonderiliyor, PDF motoru anlamsiz bir
    // cikis koduyla dusuyor ya da yazicidan bozuk sayfa cikiyordu.
    // PDF: "%PDF" ile baslar, son 2 KB icinde "%%EOF" bulunur. XPS: ZIP (PK).
    // ------------------------------------------------------------------
    public static bool DosyaButunMu(string yol, out string neden)
    {
        neden = null;
        try
        {
            var fi = new FileInfo(yol);
            if (!fi.Exists) { neden = "dosya yok"; return false; }
            if (fi.Length == 0) { neden = "dosya BOS (0 bayt) - aktarim hic tamamlanmamis"; return false; }
            string uz = fi.Extension.ToLowerInvariant();
            using (var fs = new FileStream(yol, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var bas = new byte[4];
                int n = fs.Read(bas, 0, 4);
                if (uz == ".pdf")
                {
                    if (n < 4 || bas[0] != '%' || bas[1] != 'P' || bas[2] != 'D' || bas[3] != 'F')
                    { neden = "PDF basligi yok (%PDF) - dosya bozuk ya da PDF degil"; return false; }
                    int sonBoy = (int)Math.Min(2048, fi.Length);
                    fs.Seek(-sonBoy, SeekOrigin.End);
                    var son = new byte[sonBoy];
                    int okunan = 0;
                    while (okunan < sonBoy) { int r = fs.Read(son, okunan, sonBoy - okunan); if (r <= 0) break; okunan += r; }
                    string kuyruk = Encoding.ASCII.GetString(son, 0, okunan);
                    if (kuyruk.IndexOf("%%EOF", StringComparison.Ordinal) < 0)
                    { neden = "PDF YARIM: dosya sonu (%%EOF) yok, " + (fi.Length / 1024) + " KB - aktarim yarida kesilmis olabilir"; return false; }
                }
                else if (uz == ".xps" || uz == ".oxps")
                {
                    if (n < 2 || bas[0] != 'P' || bas[1] != 'K')
                    { neden = "XPS dosyasi bozuk (ZIP basligi yok)"; return false; }
                }
            }
            return true;
        }
        catch (Exception ex) { neden = "dosya okunamadi: " + ex.Message; return false; }
    }
}

// ------------------------------------------------------------------
// SUNUCU SAGLIGI. Istemci birden fazla sunucuyu SIRAYLA yoklar (kullanici
// birkac RDP sunucusuna bagli). Print360 olmayan ve guvenlik duvari paketleri
// sessizce dusuren bir sunucu her turda baglanti zaman asimina kadar
// (20-60 sn) bekletiyor, GERCEK sunucudan gelen cikti dakikalarca
// gecikiyordu. Ulasilamayan sunucu artan surelerle (30 sn, 1, 2, 4, 8, en
// fazla 10 dk) atlanir; ulasilinca hemen normale doner. Yalnizca ULASILAMAMA
// hatalari sayilir (403/500 gibi HTTP yanitlari sunucunun orada oldugunu gosterir).
// ------------------------------------------------------------------
class SunucuSagligi
{
    class Durum { public int Hata; public DateTime Sonraki; public string Sebep; }
    readonly Dictionary<string, Durum> d = new Dictionary<string, Durum>(StringComparer.OrdinalIgnoreCase);
    public Func<DateTime> Simdi = delegate { return DateTime.Now; };
    public static readonly TimeSpan EnFazla = TimeSpan.FromMinutes(10);

    // AG DEGISTI (VPN baglandi/koptu, yeni RDP oturumu): eski "ulasilamiyor" kararlari
    // gecersizdir. Eskiden bekleme suresi surerdi: VPN acildiktan sonra sunucu 10 dk'ya
    // kadar yoklanmiyor, istemci sunucuyu "gormuyordu".
    public void Sifirla() { lock (d) d.Clear(); }

    public bool HataVar(string url) { lock (d) return d.ContainsKey(url); }

    public bool Denenebilir(string url)
    {
        lock (d) { Durum x; return !d.TryGetValue(url, out x) || Simdi() >= x.Sonraki; }
    }

    // Ulasildi. Onceden ulasilamiyorduysa gunluge yazilacak satiri doner.
    public string Basarili(string url)
    {
        lock (d)
        {
            Durum x;
            if (!d.TryGetValue(url, out x)) return null;
            d.Remove(url);
            return "SUNUCU YENIDEN ERISILEBILIR: " + url + " (" + x.Hata + " basarisiz denemeden sonra)";
        }
    }

    // Ulasilamadi. Ilk kez ya da bekleme suresi degistiginde gunluge yazilacak satiri doner.
    public string Basarisiz(string url, string sebep)
    {
        lock (d)
        {
            Durum x;
            if (!d.TryGetValue(url, out x)) { x = new Durum(); d[url] = x; }
            x.Hata++;
            double sn = Math.Min(30 * Math.Pow(2, x.Hata - 1), EnFazla.TotalSeconds);
            x.Sonraki = Simdi().AddSeconds(sn);
            x.Sebep = sebep;
            return "SUNUCU ERISILEMIYOR: " + url + " | " + sebep + " | " + (sn < 60 ? (int)sn + " sn" : (int)(sn / 60) + " dk")
                 + " sonra yeniden denenecek (diger sunucular bu arada bekletilmez)";
        }
    }

    // Port acik ama baglanti kesiliyor. Daha once HIC calismamis bir adreste bu, orada
    // Print360 olmadigi anlamina gelir (bekleme suresine girer). Calismis sunucuda ise
    // aktarimin yarida kesilmesidir; o adres bekletilmez.
    public static bool BaglantiKapandiMi(WebExceptionStatus durum)
    {
        return durum == WebExceptionStatus.ReceiveFailure || durum == WebExceptionStatus.SendFailure
            || durum == WebExceptionStatus.ConnectionClosed || durum == WebExceptionStatus.KeepAliveFailure
            || durum == WebExceptionStatus.SecureChannelFailure || durum == WebExceptionStatus.TrustFailure
            || durum == WebExceptionStatus.ServerProtocolViolation;
    }

    public static bool UlasilamamaMi(WebExceptionStatus durum)
    {
        return durum == WebExceptionStatus.ConnectFailure || durum == WebExceptionStatus.Timeout
            || durum == WebExceptionStatus.NameResolutionFailure || durum == WebExceptionStatus.ProxyNameResolutionFailure;
    }
}

// ------------------------------------------------------------------
// TEKRAR FILTRESI: "anlik ama gurultusuz" gunluk.
// Ilk hata HEMEN yazilir; ayni hata tekrarlanirsa bastirilir ve sayilir;
// hata DEGISINCE ya da duzelince onceki hatanin kac kez tekrarlandigi yazilir.
// Eskiden ayni hata 2 dakikada bir yaziliyor, araya giren FARKLI hatalar
// da bu sure yuzunden kayboluyordu.
// ------------------------------------------------------------------
class TekrarFiltresi
{
    readonly object kilit = new object();
    string sonMesaj; int tekrar; DateTime ilkZaman, sonOzet;
    public TimeSpan OzetAraligi = TimeSpan.FromMinutes(5);
    public Func<DateTime> Simdi = delegate { return DateTime.Now; };

    // Yazilmasi gereken satirlari doner (0, 1 ya da 2 satir).
    public List<string> Hata(string mesaj)
    {
        var cik = new List<string>();
        lock (kilit)
        {
            DateTime t = Simdi();
            if (mesaj == sonMesaj)
            {
                tekrar++;
                if (t - sonOzet >= OzetAraligi)
                {
                    cik.Add("(devam ediyor) " + mesaj + " | " + ilkZaman.ToString("HH:mm:ss") + "'den beri " + (tekrar + 1) + " kez");
                    sonOzet = t;
                }
                return cik;
            }
            if (sonMesaj != null && tekrar > 0)
                cik.Add("(onceki hata " + (tekrar + 1) + " kez tekrarlandi, " + ilkZaman.ToString("HH:mm:ss") + " - " + t.ToString("HH:mm:ss") + ")");
            cik.Add(mesaj);
            sonMesaj = mesaj; tekrar = 0; ilkZaman = t; sonOzet = t;
        }
        return cik;
    }

    // Hata duzeldiginde cagrilir; bir hata vardiysa kapanis satirini doner.
    public string Duzeldi(string neYapildi)
    {
        lock (kilit)
        {
            if (sonMesaj == null) return null;
            string m = "DUZELDI: " + neYapildi + " | onceki hata " + (tekrar + 1) + " kez, "
                     + ilkZaman.ToString("HH:mm:ss") + " - " + Simdi().ToString("HH:mm:ss") + ": " + sonMesaj;
            sonMesaj = null; tekrar = 0;
            return m;
        }
    }
}

// ------------------------------------------------------------------
// TAKILMA IZLEYICI: bir dosya surekli "hazir degil" (kilitli, boyutu
// degisiyor) sayilip atlaniyorsa eskiden HICBIR iz kalmiyordu - is sonsuza
// kadar bekliyordu. Esik asilinca BIR KEZ, sebebiyle bildirilir.
// ------------------------------------------------------------------
class TakilmaIzleyici
{
    readonly Dictionary<string, DateTime> ilk = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> bildirildi = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public TimeSpan Esik = TimeSpan.FromMinutes(2);
    public Func<DateTime> Simdi = delegate { return DateTime.Now; };

    // Dosya hazir degil: esik asildiysa bildirilecek mesaji doner (bir kez).
    public string HazirDegil(string yol, string sebep)
    {
        lock (ilk)
        {
            DateTime t = Simdi(), bas;
            if (!ilk.TryGetValue(yol, out bas)) { ilk[yol] = t; return null; }
            if (t - bas < Esik || !bildirildi.Add(yol)) return null;
            return "TAKILDI: " + Path.GetFileName(yol) + " " + (int)(t - bas).TotalMinutes + " dakikadir islenemiyor | sebep: " + sebep
                 + " | klasor: " + Path.GetDirectoryName(yol);
        }
    }

    // Dosya islendi ya da kayboldu: kaydi temizle. Takildi bildirildiyse kapanis mesaji doner.
    public string Hazir(string yol)
    {
        lock (ilk)
        {
            ilk.Remove(yol);
            return bildirildi.Remove(yol) ? "TAKILMA COZULDU: " + Path.GetFileName(yol) + " islenebiliyor" : null;
        }
    }

    public void Temizle(IEnumerable<string> mevcut)
    {
        lock (ilk)
        {
            var kume = new HashSet<string>(mevcut, StringComparer.OrdinalIgnoreCase);
            foreach (var k in ilk.Keys.Where(x => !kume.Contains(x)).ToList()) { ilk.Remove(k); bildirildi.Remove(k); }
        }
    }
}

// ------------------------------------------------------------------
// PANEL OTURUMLARI (kilitli)
// Dinleyici cok is parcacikli oldugundan oturumlara ayni anda birden fazla
// thread dokunur. Kilitsiz Dictionary'ye es zamanli yazma ic yapiyi bozar;
// klasik sonucu %100 CPU'da sonsuz dongudur.
// ------------------------------------------------------------------
class OturumDeposu
{
    readonly object kilit = new object();
    readonly Dictionary<string, DateTime> oturumlar = new Dictionary<string, DateTime>();

    // Yeni oturum acar; suresi dolmuslari temizler. Yeni jetonu doner.
    public string Ac(TimeSpan sure)
    {
        string jeton = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        lock (kilit)
        {
            foreach (var k in oturumlar.Where(x => x.Value < DateTime.Now).Select(x => x.Key).ToList())
                oturumlar.Remove(k);
            oturumlar[jeton] = DateTime.Now.Add(sure);
        }
        return jeton;
    }

    public bool Gecerli(string jeton)
    {
        if (string.IsNullOrEmpty(jeton)) return false;
        lock (kilit)
        {
            DateTime bitis;
            return oturumlar.TryGetValue(jeton, out bitis) && bitis > DateTime.Now;
        }
    }

    public void Kapat(string jeton)
    {
        if (string.IsNullOrEmpty(jeton)) return;
        lock (kilit) oturumlar.Remove(jeton);
    }

    public int Sayi { get { lock (kilit) return oturumlar.Count; } }
}

// ------------------------------------------------------------------
// PANEL GIRIS SINIRI. Panel internete acik olabilir ve parola tahmini sinirsizdi.
// Bir adresten 5 hatali denemeden sonra 15 dk giris denenmez.
// ------------------------------------------------------------------
class GirisSiniri
{
    class Kayit { public int Hata; public DateTime Son; }
    readonly Dictionary<string, Kayit> d = new Dictionary<string, Kayit>();
    public const int EnFazla = 5;
    public static readonly TimeSpan Sure = TimeSpan.FromMinutes(15);

    public bool Engelli(string ip, DateTime simdi)
    {
        lock (d)
        {
            Kayit k;
            if (!d.TryGetValue(ip, out k)) return false;
            if (simdi - k.Son >= Sure) { d.Remove(ip); return false; }
            return k.Hata >= EnFazla;
        }
    }

    // Hatali deneme. Engel bu denemeyle basladiysa true doner (bir kez bildirilsin).
    public bool Hatali(string ip, DateTime simdi)
    {
        lock (d)
        {
            if (d.Count > 5000) d.Clear();
            Kayit k;
            if (!d.TryGetValue(ip, out k) || simdi - k.Son >= Sure) { k = new Kayit(); d[ip] = k; }
            k.Hata++; k.Son = simdi;
            return k.Hata == EnFazla;
        }
    }

    public void Basarili(string ip) { lock (d) d.Remove(ip); }
}

// ------------------------------------------------------------------
// RDP OTURUMU ALGILAMA. Eskiden yalnizca uzak port 3389'a bakiliyordu. VPN ya da
// guvenlik duvari arkasinda RDP cogu kez farkli porttan gider (or. sunucu:3390):
// istemci "RDP oturumu yok" der, Server= bossa sunucuyu HIC bulamazdi.
// Artik RDP istemcisi surecinin (mstsc/msrdc) baglantilari da sayilir.
// ------------------------------------------------------------------
class TcpKayit { public string Ip; public int Port; public int Pid; }

static class RdpAlgilama
{
    public static readonly string[] IstemciSurecleri = { "mstsc", "msrdc", "msrdcw" };

    public static List<string> Sec(IEnumerable<TcpKayit> baglantilar, ICollection<int> rdpSurecleri)
    {
        var liste = new List<string>();
        foreach (var c in baglantilar)
        {
            if (c.Port != 3389 && !rdpSurecleri.Contains(c.Pid)) continue;
            IPAddress a;
            // Yerel tunel (127.0.0.1) sunucunun adresi degildir
            if (!IPAddress.TryParse(c.Ip, out a) || IPAddress.IsLoopback(a) || a.Equals(IPAddress.Any)) continue;
            if (!liste.Contains(c.Ip)) liste.Add(c.Ip);
        }
        return liste;
    }

    // SUNUCU ARAMA adaylari. Tailscale: "tailscale status --json" ciktisindaki makineler
    // (kendi adreslerimiz haric). Hangi VPN olursa olsun calissin diye JSON kitapligi yok.
    public static List<string> TailscaleEslesleri(string json, ICollection<string> kendi)
    {
        var l = new List<string>();
        if (string.IsNullOrEmpty(json)) return l;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                     json, "\"TailscaleIPs\"\\s*:\\s*\\[\\s*\"(\\d+\\.\\d+\\.\\d+\\.\\d+)\""))
        {
            string ip = m.Groups[1].Value;
            if (kendi.Contains(ip) || l.Contains(ip)) continue;
            // Print360 sunucusu Windows'tur; kapali ya da Windows olmayan makine bosuna taranmaz.
            string nesne = KapsayanNesne(json, m.Index);
            if (System.Text.RegularExpressions.Regex.IsMatch(nesne, "\"Online\"\\s*:\\s*false")) continue;
            var os = System.Text.RegularExpressions.Regex.Match(nesne, "\"OS\"\\s*:\\s*\"([^\"]*)\"");
            if (os.Success && os.Groups[1].Value.Length > 0 && !os.Groups[1].Value.Equals("windows", StringComparison.OrdinalIgnoreCase)) continue;
            l.Add(ip);
        }
        return l;
    }

    // Verilen konumu iceren en yakin { ... } JSON nesnesi
    static string KapsayanNesne(string json, int konum)
    {
        int d = 0, bas = 0, son = json.Length;
        for (int i = konum; i >= 0; i--)
        {
            if (json[i] == '}') d++;
            else if (json[i] == '{') { if (d == 0) { bas = i; break; } d--; }
        }
        d = 0;
        for (int i = konum; i < json.Length; i++)
        {
            if (json[i] == '{') d++;
            else if (json[i] == '}') { if (d == 0) { son = i + 1; break; } d--; }
        }
        return json.Substring(bas, son - bas);
    }

    // VPN bagdastiricisinin bulundugu /24 (kendi adresi haric). Noktadan noktaya
    // (/32) baglantilarda komsu yoktur; o VPN'lerde sunucu RDP'den ya da Server= ile bulunur.
    public static List<string> AltAgAdaylari(string ip, string maske)
    {
        var l = new List<string>();
        if (maske == "255.255.255.255" || maske == "255.255.255.254") return l;
        var p = ip.Split('.');
        if (p.Length != 4) return l;
        for (int i = 1; i < 255; i++)
        {
            string a = p[0] + "." + p[1] + "." + p[2] + "." + i;
            if (a != ip) l.Add(a);
        }
        return l;
    }

    // baglanti.ini yalnizca bu anahtarlari ezebilir (CertHash, ClientKey gibi ayarlar haric).
    public static readonly string[] BaglantiAnahtarlari = { "Server", "Port", "UseHttps", "BaglantiAraci", "SunucuArama" };

    // Mevcut satirlara degerleri yazar: anahtar varsa degistirir, yoksa ekler.
    public static List<string> AyarlariYaz(IEnumerable<string> satirlar, IDictionary<string, string> degerler)
    {
        var l = new List<string>(satirlar);
        foreach (var kv in degerler)
        {
            int i = l.FindIndex(x => x.StartsWith(kv.Key + "=", StringComparison.OrdinalIgnoreCase));
            if (i >= 0) l[i] = kv.Key + "=" + kv.Value; else l.Add(kv.Key + "=" + kv.Value);
        }
        return l;
    }

    // "srv", "srv:9443", "https://srv:9443/" -> makine + port. Bos ya da gecersizse false.
    public static bool AdresAyir(string metin, out string makine, out string port)
    {
        makine = ""; port = "";
        string a = (metin ?? "").Trim();
        int s = a.IndexOf("://");
        if (s >= 0) a = a.Substring(s + 3);
        a = a.Split('/')[0];
        int i = a.LastIndexOf(':');
        if (i > 0 && a.IndexOf(':') == i) { port = a.Substring(i + 1); a = a.Substring(0, i); }
        if (a.Length == 0 || a.IndexOfAny(new[] { ' ', ',', ';', '\\' }) >= 0) return false;
        makine = a;
        return true;
    }

    // RDP PORTU PRINT360 PORTU DEGILDIR. Sahada RDP adresi 100.64.0.50:13389 idi; 13389
    // istemcinin Port ayarina girmis, istemci RDP servisine 3 sn'de bir HTTPS istegi atmisti.
    // Mstsc gecmisindeki "sunucu:port" satirindan RDP portu okunur (yoksa 0).
    public static int MruPortu(string kayit)
    {
        if (string.IsNullOrEmpty(kayit)) return 0;
        int i = kayit.LastIndexOf(':'), p;
        return i > 0 && kayit.IndexOf(':') == i && int.TryParse(kayit.Substring(i + 1), out p) && p > 0 && p < 65536 ? p : 0;
    }

    // Ayardaki Print360 portu: RDP portuysa yok sayilir.
    public static string GecerliPort(string ayar, ICollection<int> rdpPortlari)
    {
        int p;
        string a = (ayar ?? "").Trim();
        return int.TryParse(a, out p) && rdpPortlari.Contains(p) ? "" : a;
    }

    // "sunucu:port" RDP portuysa port atilir; yalnizca sunucu adi kalir.
    public static string SunucuGecerli(string ayar, ICollection<int> rdpPortlari)
    {
        string a = (ayar ?? "").Trim();
        int p = MruPortu(a);
        return p > 0 && rdpPortlari.Contains(p) ? a.Substring(0, a.LastIndexOf(':')) : a;
    }

    // Print360.ini satirlarindaki RDP portlarini temizler. Degisiklik yoksa null doner.
    public static List<string> AyarOnar(IList<string> satirlar, ICollection<int> rdpPortlari, List<string> notlar)
    {
        var l = new List<string>(satirlar);
        bool degisti = false;
        for (int i = 0; i < l.Count; i++)
        {
            string s = l[i];
            if (s.StartsWith("Port=", StringComparison.OrdinalIgnoreCase))
            {
                string eski = s.Substring(5), yeni = GecerliPort(eski, rdpPortlari);
                if (yeni != eski.Trim()) { l[i] = "Port=" + yeni; degisti = true; notlar.Add("Port=" + eski.Trim() + " bir RDP portu; silindi"); }
            }
            else if (s.StartsWith("Server=", StringComparison.OrdinalIgnoreCase))
            {
                string eski = s.Substring(7).Trim();
                var parca = new List<string>();
                foreach (var x in eski.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)) parca.Add(SunucuGecerli(x, rdpPortlari));
                string yeni = string.Join(",", parca.ToArray());
                if (yeni != eski && yeni.Replace(",", ";") != eski.Replace(",", ";")) { l[i] = "Server=" + yeni; degisti = true; notlar.Add("Server=" + eski + " icindeki RDP portu silindi"); }
            }
        }
        return degisti ? l : null;
    }

    // Ayni makinenin CALISTIGI bilinen adresi varken baska porttaki adresi eler.
    // Sahada: Port=13389 ayari yuzunden tarama 8443'u bulduktan sonra da 13389 her 3 sn'de
    // denenip hata veriyor, guncelleme ve bildirimler de o yanlis adrese gidiyordu.
    // Bilinen adres su an hatadaysa (sunucu port degistirmis olabilir) ikisi de denenir.
    public static string CalisanAdres(string url, IList<string> bilinen, Func<string, bool> sorunlu)
    {
        Uri u;
        if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return url;
        foreach (var b in bilinen)
        {
            Uri k;
            if (Uri.TryCreate(b, UriKind.Absolute, out k) && k.Host.Equals(u.Host, StringComparison.OrdinalIgnoreCase) && !sorunlu(b))
                return b;
        }
        return url;
    }

    public static List<string> YanlisPortlariEle(IList<string> adresler, IList<string> bilinen, Func<string, bool> sorunlu)
    {
        var l = new List<string>();
        foreach (var a in adresler)
        {
            string c = CalisanAdres(a, bilinen, sorunlu);
            if (!l.Exists(x => string.Equals(x, c, StringComparison.OrdinalIgnoreCase))) l.Add(c);
        }
        return l;
    }

    // Hizli taramanin portlari: ayardaki port, Print360 varsayilanlari, yaygin web portlari.
    public static List<int> HizliPortlar(string ayarPortu)
    {
        var l = new List<int>();
        int p;
        if (int.TryParse(ayarPortu, out p) && p > 0 && p < 65536) l.Add(p);
        foreach (var x in new[] { 8443, 8360, 9443, 9360, 443, 80, 8444, 8361, 10443, 18443, 4443, 5443, 7443, 8843,
                                  8080, 8081, 8000, 8888, 9000, 9080, 9090, 5000, 18360 })
            if (!l.Contains(x)) l.Add(x);
        return l;
    }

    // Web sunucusu olmayan iyi bilinen portlar: acik olsalar da sorulmaz.
    public static bool WebDisiPort(int p)
    {
        return p == 21 || p == 22 || p == 23 || p == 25 || p == 53 || p == 88 || p == 110 || p == 135 || p == 139 || p == 143
            || p == 389 || p == 445 || p == 464 || p == 636 || p == 1433 || p == 3306 || p == 3389 || p == 5432;
    }

    // Yanit gercekten Print360'tan mi? (eski sunucularda X-Print360 basligi yok: surum metni)
    public static bool Print360Yaniti(string baslik, string govde)
    {
        if (!string.IsNullOrEmpty(baslik)) return true;
        return govde != null && System.Text.RegularExpressions.Regex.IsMatch(govde.Trim(), @"^\d+(\.\d+){2,3}$");
    }

    // 100.64.0.0/10: Tailscale'in dagittigi adres araligi
    public static bool TailscaleAdresi(string ip)
    {
        var p = (ip ?? "").Split('.');
        int a, b;
        return p.Length == 4 && int.TryParse(p[0], out a) && int.TryParse(p[1], out b) && a == 100 && b >= 64 && b <= 127;
    }

    // Sunucuya ulasilamadiginda en olasi sebep. Portu yalnizca VPN'den acik kurulumlarda VPN kapaliyken
    // hata BEKLENEN durumdur; "sunucu kapali" demek yanlis yere baktirir. Bos: ipucu yok.
    public static string VpnIpucu(string url, ICollection<string> yerelIpler, int acikVpnSayisi)
    {
        Uri u;
        if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return "";
        if (TailscaleAdresi(u.Host))
        {
            foreach (var ip in yerelIpler) if (TailscaleAdresi(ip)) return "";
            return "TAILSCALE KAPALI: bu bilgisayar Tailscale agina bagli degil, " + u.Host + " adresine ulasilamaz. Tailscale'i acin; acilinca otomatik baglanir";
        }
        if (acikVpnSayisi == 0)
            return "VPN KAPALI: bu bilgisayarda acik VPN yok. Sunucuya yalnizca VPN'den erisiliyorsa VPN'i acin; acilinca otomatik baglanir";
        return "";
    }

    // Acik VPN bagdastiricilari (tani ve kullanici iletileri icin)
    public static bool VpnMi(string tur, string ad, string aciklama)
    {
        if (tur == "Ppp" || tur == "Tunnel") return true;
        string m = (ad + " " + aciklama).ToLowerInvariant();
        foreach (var k in new[] { "vpn", "wintun", "tap-windows", "wireguard", "fortinet", "fortissl", "anyconnect", "pangp", "globalprotect", "sonicwall", "tailscale", "zerotier" })
            if (m.Contains(k)) return true;
        return false;
    }

    public static List<string> AcikVpnler()
    {
        var l = new List<string>();
        try
        {
            foreach (var n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                if (n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                    && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback
                    && VpnMi(n.NetworkInterfaceType.ToString(), n.Name, n.Description))
                    l.Add(n.Description);
        }
        catch { }
        return l;
    }
}

// ------------------------------------------------------------------
// IS DOSYASI ADI:  <tarih>_<kullanici>[__TUR][~belge adi].pdf
// Is turu YALNIZCA '~' oncesinden okunur. Eskiden tum ad taraniyordu: belge adi
// "Rapor__SECTION_1" olunca yazici secim penceresi aciliyor, "Fatura__PDF" olunca
// cikti basilmak yerine PDF olarak aciliyordu.
// ------------------------------------------------------------------
static class IsAdi
{
    static string Bas(string ad) { int t = ad.IndexOf('~'); return t >= 0 ? ad.Substring(0, t) : ad; }

    // "PDF" | "SEC" | "SECTO" | ""
    public static string Tur(string ad)
    {
        string b = Bas(ad);
        if (b.IndexOf("__SECTO__", StringComparison.OrdinalIgnoreCase) >= 0) return "SECTO";
        if (b.IndexOf("__SEC", StringComparison.OrdinalIgnoreCase) >= 0) return "SEC";
        if (b.IndexOf("__PDF", StringComparison.OrdinalIgnoreCase) >= 0) return "PDF";
        return "";
    }

    // __SECTO__ ardindaki hex (yoksa "")
    public static string SectoHex(string ad)
    {
        string b = Bas(ad);
        int i = b.IndexOf("__SECTO__", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return "";
        string h = b.Substring(i + 9);
        int n = h.IndexOf('.');
        return n >= 0 ? h.Substring(0, n) : h;
    }

    // Tur ekini yalnizca belge adindan ONCEKI kisimda degistirir
    public static string TurDegistir(string ad, string eski, string yeni)
    {
        string b = Bas(ad);
        return b.Replace(eski, yeni) + ad.Substring(b.Length);
    }

    // Ad azami uzunluga sigmiyorsa once BELGE ADI kisaltilir (yalnizca gorunum icindir).
    // O da yetmezse gomulu yazici birakilir (__SEC): istemci yaziciyi kendisi sorar.
    // Eskiden uzun yazici + uzun belge adi Windows yol sinirini asiyor, is kuyruga
    // YAZILAMIYOR, secim penceresi 2 sn'de bir yeniden aciliyordu.
    public static string Sigdir(string ad, int azami, out string not)
    {
        not = null;
        if (ad.Length <= azami) return ad;
        const string uz = ".pdf";
        string govde = ad.EndsWith(uz, StringComparison.OrdinalIgnoreCase) ? ad.Substring(0, ad.Length - uz.Length) : ad;
        string kuyruk = ad.Substring(govde.Length);
        string b = Bas(govde), belge = govde.Length > b.Length ? govde.Substring(b.Length + 1) : "";
        int yer = azami - b.Length - kuyruk.Length - 1;   // 1: '~'
        if (yer >= 8 && belge.Length > 0)
        {
            not = "dosya adi uzun: belge adi kisaltildi";
            return b + "~" + belge.Substring(0, Math.Min(yer, belge.Length)).TrimEnd(' ', '.') + kuyruk;
        }
        if (b.Length + kuyruk.Length <= azami)
        {
            not = "dosya adi uzun: belge adi cikarildi";
            return b + kuyruk;
        }
        int i = b.IndexOf("__SECTO__", StringComparison.OrdinalIgnoreCase);
        if (i >= 0)
        {
            not = "yazici adi dosya adina sigmiyor: yazici istemcide sorulacak";
            b = b.Substring(0, i) + "__SEC";
            yer = azami - b.Length - kuyruk.Length - 1;
            return yer >= 8 && belge.Length > 0
                 ? b + "~" + belge.Substring(0, Math.Min(yer, belge.Length)).TrimEnd(' ', '.') + kuyruk
                 : b + kuyruk;
        }
        not = "dosya adi uzun";
        return b + kuyruk;
    }
}

// ------------------------------------------------------------------
// BELGE ADI ESLESTIRME (PrintService olay 307 -> spool isi)
// Eskiden kullanicinin SON 3 dk'daki EN YENI olayi aliniyordu: arka arkaya
// iki belge yazdirilinca (A, B) A islenirken B'nin olayi da gunlukte oldugu
// icin A'ya B'nin adi ve SAYFA SAYISI yaziliyordu (rapor, dosya adi ve kota
// yanlis). Artik: spool dosyasinin yazilma anina EN YAKIN ve daha once baska
// bir ise VERILMEMIS olay secilir. Her olay tek bir ise verilir.
// ------------------------------------------------------------------
class BelgeOlayiSecici
{
    readonly object kilit = new object();
    readonly Queue<long> sira = new Queue<long>();
    readonly HashSet<long> kullanilan = new HashSet<long>();
    public TimeSpan Pencere = TimeSpan.FromSeconds(90);

    // adaylar: (olay kayit no, olay zamani). Secilen olayin indeksi; yoksa -1.
    // Secilen olay "kullanildi" olarak isaretlenir.
    public int Sec(IList<KeyValuePair<long, DateTime>> adaylar, DateTime yazma)
    {
        lock (kilit)
        {
            int en = -1; double enFark = double.MaxValue;
            for (int i = 0; i < adaylar.Count; i++)
            {
                if (kullanilan.Contains(adaylar[i].Key)) continue;
                double fark = Math.Abs((adaylar[i].Value - yazma).TotalSeconds);
                if (fark > Pencere.TotalSeconds || fark >= enFark) continue;
                en = i; enFark = fark;
            }
            if (en >= 0)
            {
                kullanilan.Add(adaylar[en].Key); sira.Enqueue(adaylar[en].Key);
                while (sira.Count > 500) kullanilan.Remove(sira.Dequeue());
            }
            return en;
        }
    }
}

// ============================================================
//  Print360 - RDP Yazdirma ve Yonetim Cozumu
//  Gelistirici : Omer CARNACAR  <omer.carnacar@outlook.com.tr>
//  LinkedIn    : https://www.linkedin.com/in/omercarnacar/
//  Lisans      : GPL-3.0-or-later, acik kaynak (bkz. LICENSE, NOTICE)
//  Telif       : (c) 2026 Omer CARNACAR
// ============================================================
// Print360 Server Agent v2
// RDP sunucusunda, kullanici oturumunda calisir.
// - C:\Print360\spool\<kullanici>.pdf dosyasini izler; yeni cikti olustugunda
//   \\tsclient\<surucu>\Print360\jobs klasorune tasir (RDP surucu yonlendirmesi).
// - Her isi C:\Print360\stats\jobs.csv'ye kaydeder (belge adi + sayfa sayisi
//   PrintService olay gunlugunden alinir).
// - Istemcinin "basildi" kayitlarini (stats\printed.csv) periyodik olarak
//   sunucuya geri ceker -> C:\Print360\stats\clients\<makine>.csv
using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

static class ServerAgent
{
    static string user = Environment.UserName;
    static string spoolDir = @"C:\Print360\spool";
    // Uc sanal yazici / uc spool dosyasi (is turu modeli):
    //  ""    -> <u>.pdf         : atanan/varsayilan yaziciya sessiz baski
    //  "SEC" -> <u>.sec.pdf     : istemcide yazici secim penceresi
    //  "PDF" -> <u>.pdfview.pdf : istemcide PDF olarak ac/kaydet
    static readonly string[] jobTypes = { "", "SEC", "PDF" };
    static string logFile = @"C:\Print360\logs\server-" + user + ".log";
    static string jobsCsv = @"C:\Print360\stats\jobs.csv";
    static string clientsDir = @"C:\Print360\stats\clients";
    static string rulesCsv = @"C:\Print360\rules.csv";
    static string connLog = @"C:\Print360\logs\connections.log";
    // RDP istemci makinesinin adi. ORTAM DEGISKENINE GUVENILMEZ: ajan
    // zamanlanmis gorevden veya yukseltilmis baglamda baslarsa CLIENTNAME BOS
    // olur; o zaman is kuyruga hic yazilmaz ve spool'da birikirdi.
    // Bu yuzden once Windows'un WTS API'sine sorulur (kesin kaynak).
    static string clientName = IstemciAdiBul();

    const int WTS_CURRENT_SESSION_ID = -1;
    const int WTSClientName = 10;
    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool WTSQuerySessionInformation(IntPtr hServer, int sessionId, int wtsInfoClass,
                                                  out IntPtr ppBuffer, out uint pBytesReturned);
    [DllImport("wtsapi32.dll")]
    static extern void WTSFreeMemory(IntPtr pMemory);

    static string IstemciAdiBul()
    {
        // 1) WTS API - oturumun gercek RDP istemci adi
        try
        {
            IntPtr buf; uint n;
            if (WTSQuerySessionInformation(IntPtr.Zero, WTS_CURRENT_SESSION_ID, WTSClientName, out buf, out n))
            {
                try
                {
                    string ad = Marshal.PtrToStringUni(buf);
                    if (!string.IsNullOrEmpty(ad) && ad.Trim().Length > 0) return ad.Trim();
                }
                finally { WTSFreeMemory(buf); }
            }
        }
        catch { }
        // 2) Yedek: ortam degiskeni
        return (Environment.GetEnvironmentVariable("CLIENTNAME") ?? "").Trim();
    }
    static object csvLock = new object();
    static bool lastConn = false, firstConn = true;

    static void Main()
    {
        bool created;
        using (var mx = new Mutex(true, "Print360ServerAgent_" + user, out created))
        {
            if (!created) return; // zaten calisiyor
            Directory.CreateDirectory(Path.GetDirectoryName(logFile));
            Directory.CreateDirectory(spoolDir);
            Directory.CreateDirectory(clientsDir);
            Log("Ajan basladi (v" + Surum.Etiket + "). Spool: " + spoolDir + "\\" + user + ".*  Istemci: " + clientName);
            CiftOturumDenetle();
            // BASLANGIC DENETIMI: klasor izinleri ve disk alani. Eskiden izin
            // sorunu ilk iste belirsiz bir hata olarak ortaya cikiyordu.
            int sorun = 0;
            foreach (var m in Ortak.KlasorDenetle(new[] { spoolDir, @"C:\Print360\queue", Path.GetDirectoryName(logFile),
                                                          @"C:\Print360\stats", clientsDir, @"C:\Print360\archive" }))
            {
                Log("BASLANGIC SORUNU: " + m);
                Db.Alert("Kurulum", "'" + user + "' oturumu (" + (clientName.Length > 0 ? clientName : "?") + "): " + m);
                sorun++;
            }
            Log(sorun == 0 ? "Baslangic denetimi: klasorler yazilabilir, disk alani yeterli."
                           : "Baslangic denetimi: " + sorun + " sorun (yukarida).");
            VarsayilanYaziciAyarla(); // RDP oturumunda varsayilan = Print360 (dogrudan lokal PC'ye)
            SpoolKapilariniKur();     // arka arkaya isler birbirinin ciktisini silmesin
            // VC modu: istemciden gelen onay/sayac/heartbeat'i RDP kanalindan oku
            // (ayni "P360" kanali cift yonlu). Bayrak kapaliysa hicbir sey degismez.
            if (Db.VChannelAcik)
            {
                VChannel.DinlemeyeBasla(VChannelMesajIsle);
                Log("VC dinleme basladi: istemci onay/sayac/heartbeat RDP kanalindan gelecek.");
            }
            int tick = 0;
            while (true)
            {
                try
                {
                    foreach (var t in jobTypes)
                    {
                        string sp = SpoolPath(t);
                        if (File.Exists(sp)) SpoolKontrol(t, sp);
                    }
                    // Istemci adini tazele: ajan RDP oturumu tam kurulmadan baslamis
                    // olabilir VEYA ayni oturuma baska makineden baglanilmis olabilir.
                    IstemciAdiTazele();
                    if (++tick % 30 == 0) { PullClientStats(); CheckConnection(); VarsayilanYaziciAyarla(); SpoolKapilariniKur(); } // ~60 sn'de bir
                    if (tick % 1800 == 0) PurgeArchive(); // saatte bir: 90 gunden eski arsivi sil
                }
                catch (Exception ex) { Log("HATA: " + Ortak.HataDetayi(ex)); }
                Thread.Sleep(2000);
            }
        }
    }

    // AYNI KULLANICI, IKI OTURUM. Ajan kilidi oturuma ozeldir; ayni hesap iki
    // ayri RDP oturumu acarsa (farkli iki bilgisayardan) IKI ajan ayni spool
    // dosyasini izler ve cikti hangisi once yakalarsa ONUN bilgisayarina gider.
    // Bu yapisal bir sinirdir (spool dosyasi kullanici adina goredir); en
    // azindan SESSIZ kalmasin. Kilit dosyasi surec yasadikca acik tutulur.
    static FileStream oturumKilidi;
    static void CiftOturumDenetle()
    {
        string yol = @"C:\Print360\logs\oturum-" + user + ".lock";
        try
        {
            oturumKilidi = new FileStream(yol, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException)
        {
            string m = "'" + user + "' hesabi AYNI ANDA IKI RDP OTURUMUNDA acik (bu oturumun istemcisi: "
                     + (clientName.Length > 0 ? clientName : "?") + "). Ciktilar iki bilgisayardan birine RASTGELE gidebilir. "
                     + "Her kullanici tek oturum kullanmali ya da sunucuda 'kullanici basina tek oturum' ilkesi acilmali.";
            Log("UYARI: " + m);
            Db.Alert("Oturum", m);
        }
        catch { }
    }

    // ------------------------------------------------------------------
    // SPOOL DENETIMI. Uc durum eskiden SESSIZDI:
    //   1) dosya surekli kilitli / boyutu degisiyor -> is sonsuza kadar bekliyordu
    //   2) yazdiran uygulama yarida coktu -> dosya yarim kaliyor (%%EOF yok);
    //      boyutu degismedigi icin "hazir" sayilip YARIM PDF istemciye gidiyordu
    //   3) yavas bir uygulama 1 sn'den uzun durakladi -> yazilmakta olan dosya
    //      erken gonderiliyordu
    // Artik PDF butunlugu de sinanir; yarim dosya beklenir. 2 dakika sonra hala
    // sorunluysa bildirilir, yarim PDF ise spool\_bozuk klasorune alinir (silinmez).
    // ------------------------------------------------------------------
    static readonly TakilmaIzleyici spoolTakilma = new TakilmaIzleyici();

    static void Ayr(string m) { if (Ortak.HataAyiklamaAcik()) Log("[AYRINTI] " + m); }

    static void SpoolKontrol(string tur, string sp)
    {
        // Gonderilmis ama silinememis spool dosyasi: AYNI surumu yeniden gondermek
        // ciktiyi IKI KEZ bastirirdi. Yalnizca silmeyi yeniden dene.
        if (gonderilmisSpool != null && gonderilmisSpool == SpoolImzasi(sp))
        {
            if (SpoolSil(sp)) gonderilmisSpool = null;
            return;
        }
        string sebep;
        if (!SpoolHazir(sp, out sebep))
        {
            Ayr("Spool henuz hazir degil: " + Path.GetFileName(sp) + " | " + sebep);
            string m = spoolTakilma.HazirDegil(sp, sebep);
            if (m == null) return;
            Log("UYARI: " + m);
            Db.Alert("Spool", "'" + user + "': " + m);
            if (sebep.StartsWith("PDF YARIM") || sebep.StartsWith("PDF basligi") || sebep.StartsWith("dosya BOS"))
            {
                try
                {
                    string dir = Path.Combine(spoolDir, "_bozuk");
                    Directory.CreateDirectory(dir);
                    string hedef = Path.Combine(dir, DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Path.GetFileName(sp));
                    File.Move(sp, hedef);
                    spoolTakilma.Hazir(sp);
                    Log("YARIM BASKI kenara alindi: " + hedef + " - yazdiran uygulama islemi tamamlamadan durmus olabilir; "
                        + "kullanici belgeyi yeniden yazdirmali.");
                }
                catch (Exception ex) { Log("Yarim spool dosyasi tasinamadi: " + Ortak.HataDetayi(ex)); }
            }
            return;
        }
        string c = spoolTakilma.Hazir(sp);
        if (c != null) Log(c);
        Dispatch(tur, sp);
    }

    // IS GONDERILDIKTEN SONRA spool dosyasini kaldirir. Eskiden duz File.Delete'ti:
    // antivirus o an dosyayi tariyorsa istisna atiyor, dosya yerinde kaliyor ve
    // 2 sn sonra AYNI is yeniden gonderiliyordu (cikti iki kez basiliyordu).
    // Once birkac kez silmeyi dener, olmazsa kenara tasir; o da olmazsa false
    // doner ve cagiran dosyanin bu surumunu "gonderildi" olarak hatirlar.
    static string gonderilmisSpool;

    static string SpoolImzasi(string yol)
    {
        try { var fi = new FileInfo(yol); return fi.Exists ? yol + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks : null; }
        catch { return null; }
    }

    static bool SpoolSil(string yol)
    {
        string sonHata = null;
        for (int i = 0; i < 5; i++)
        {
            try { if (File.Exists(yol)) File.Delete(yol); return true; }
            catch (Exception ex) { sonHata = ex.Message; Thread.Sleep(300); }
        }
        try
        {
            string dir = Path.Combine(spoolDir, "_gonderildi");
            Directory.CreateDirectory(dir);
            File.Move(yol, Path.Combine(dir, DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + "_" + Path.GetFileName(yol)));
            Log("Gonderilen spool dosyasi silinemedi (" + sonHata + "), kenara tasindi: " + dir);
            return true;
        }
        catch (Exception ex)
        {
            Log("UYARI: gonderilen spool dosyasi silinemedi ve tasinamadi (" + Ortak.HataDetayi(ex) + "). Is TEKRAR GONDERILMEYECEK; "
              + "dosya serbest kalinca silinecek: " + yol);
            return false;
        }
    }

    static bool SpoolHazir(string path, out string sebep)
    {
        sebep = null;
        try
        {
            long s1 = new FileInfo(path).Length;
            if (s1 == 0) { sebep = "dosya BOS (0 bayt) - yazdirma surucusu henuz yazmadi"; return false; }
            Thread.Sleep(1000);
            long s2 = new FileInfo(path).Length;
            if (s1 != s2) { sebep = "boyutu degisiyor (" + s1 / 1024 + " -> " + s2 / 1024 + " KB) - hala yaziliyor"; return false; }
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }
        catch (Exception ex) { sebep = "dosya kilitli ya da erisilemiyor: " + ex.Message; return false; }
        string bozuk;
        if (!Ortak.DosyaButunMu(path, out bozuk)) { sebep = bozuk; return false; }
        return true;
    }

    static bool IsStable(string path)
    {
        try
        {
            long s1 = new FileInfo(path).Length;
            if (s1 == 0) return false;
            Thread.Sleep(1000);
            long s2 = new FileInfo(path).Length;
            if (s1 != s2) return false;
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            return true;
        }
        catch { return false; }
    }

    // RDP kanal baglantisinin durumunu izle ve degisimleri connections.log'a yaz
    static void CheckConnection()
    {
        bool now = false;
        foreach (char d in "CDEFGHIJKLMNOPQRSTUVWXYZ")
        {
            try { if (Directory.Exists(@"\\tsclient\" + d)) { now = true; break; } } catch { }
        }
        if (now != lastConn || firstConn)
        {
            string msg = now
                ? "SUNUCU: '" + user + "' oturumu istemciye baglandi (istemci: " + clientName + ")"
                : "SUNUCU: '" + user + "' oturumunun istemci baglantisi YOK (tsclient kapali/kopuk)";
            AppendLine(connLog, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg);
            Db.Exec("INSERT INTO ConnLog(Tarih,Olay) VALUES(GETDATE(),@o)", "@o", msg);
            if (!now && !firstConn) Db.Alert("RDP", "'" + user + "' oturumunun RDP surucu kanali koptu");
            Log(msg);
        }
        lastConn = now; firstConn = false;
    }

    // Yetki kurallari: once SQL (Rules tablosu), erisilemezse rules.csv
    static void LoadRule(string tip, string ad, out bool engel, out int kota)
    {
        engel = false; kota = 0;
        // Ad karsilastirmasi burada yapilir: SQLite'ta "=" BUYUK/kucuk harfe duyarlidir. Kural
        // "ayse" icin kayitliyken oturum "AYSE" adiyla acilirsa engel ve kota uygulanmiyordu.
        var dt = Db.Query("SELECT Engel, Kota, Ad FROM Rules WHERE Tip=@t", "@t", tip);
        if (dt != null)
        {
            foreach (System.Data.DataRow r in dt.Rows)
            {
                if (!string.Equals(Convert.ToString(r[2]), ad, StringComparison.OrdinalIgnoreCase)) continue;
                engel = engel || Convert.ToBoolean(r[0]);
                int k = Convert.ToInt32(r[1]);
                if (k > 0 && (kota == 0 || k < kota)) kota = k;
            }
            return;
        }
        try
        {
            if (!File.Exists(rulesCsv)) return;
            CsvKurali(File.ReadAllLines(rulesCsv), tip, ad, out engel, out kota);
        }
        catch { }
    }

    // Panel adi tirnak icinde ve CSV kacisiyla yazar: virgul iceren ad ("Muhasebe, Sube") eskiden
    // Split(',') ile bolunup HIC eslesmiyordu. Kurallar SQL'deki gibi birlestirilir.
    static void CsvKurali(string[] satirlar, string tip, string ad, out bool engel, out int kota)
    {
        engel = false; kota = 0;
        {
            foreach (var line in satirlar)
            {
                var p = SplitCsv(line);
                if (p.Length < 3 || !p[0].Trim().Equals(tip, StringComparison.OrdinalIgnoreCase)
                    || !p[1].Equals(ad, StringComparison.OrdinalIgnoreCase)) continue;
                engel = engel || p[2].Trim() == "1";
                int k;
                if (p.Length >= 4 && int.TryParse(p[3].Trim(), out k) && k > 0 && (kota == 0 || k < kota)) kota = k;
            }
        }
    }

    // Kullanicinin bugunku sayfa toplami (kota denetimi icin) - once SQL, sonra CSV
    static int TodayPages() { return BugunkuSayfa("Kullanici", user, 1); }

    // sutun: "Kullanici" ya da "Makine" (sabit, disaridan gelmez); csvSira: jobs.csv'deki alan sirasi
    static int BugunkuSayfa(string sutun, string ad, int csvSira)
    {
        var o = Db.Scalar("SELECT ISNULL(SUM(Sayfa),0) FROM Jobs WHERE UPPER(" + sutun + ")=UPPER(@u) AND Durum='OK' AND Tarih >= CAST(GETDATE() AS DATE)", "@u", ad);
        if (o != null) return Convert.ToInt32(o);
        int sum = 0;
        try
        {
            if (!File.Exists(jobsCsv)) return 0;
            string bugun = DateTime.Now.ToString("yyyy-MM-dd");
            foreach (var line in File.ReadAllLines(jobsCsv))
            {
                var p = SplitCsv(line);
                if (p.Length >= 5 && p[0].StartsWith(bugun) && string.Equals(p[csvSira], ad, StringComparison.OrdinalIgnoreCase)
                    && (p.Length < 9 || p[8] == "OK"))
                {
                    int n; if (int.TryParse(p[4], out n)) sum += n;
                }
            }
        }
        catch { }
        return sum;
    }

    [DllImport("winspool.drv", CharSet = CharSet.Auto, SetLastError = true)]
    static extern bool SetDefaultPrinter(string name);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PRINTER_DEFAULTS_A { public string pDatatype; public IntPtr pDevMode; public int DesiredAccess; }
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool OpenPrinter(string pPrinterName, out IntPtr phPrinter, ref PRINTER_DEFAULTS_A pDefault);
    [DllImport("winspool.drv", SetLastError = true)]
    static extern bool ClosePrinter(IntPtr hPrinter);

    // "Print360 - ali", "Print360 Yazici Sec - ali", "Print360 PDF - ali": kullanicinin kendi yazicilari
    static bool KendiYazicisiMi(string yazici, string kullanici)
    {
        if (string.IsNullOrEmpty(yazici) || string.IsNullOrEmpty(kullanici)) return false;
        yazici = yazici.Trim();
        if (!yazici.StartsWith("Print360", StringComparison.OrdinalIgnoreCase)) return false;
        int i = yazici.LastIndexOf(" - ", StringComparison.Ordinal);
        return i > 0 && string.Equals(yazici.Substring(i + 3).Trim(), kullanici.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    // Olay gunlugundeki sahip "ALAN\ali" ya da "ali" olabilir. Sahip bilinmiyorsa (gunluk kapali)
    // null doner: eski davranis. Bilinip bu kullanici DEGILSE sahibin adini doner.
    static string YabanciSahip(string sahip, string kullanici)
    {
        if (string.IsNullOrEmpty(sahip)) return null;
        string s = sahip.Trim();
        int b = s.LastIndexOf('\\'); if (b >= 0) s = s.Substring(b + 1);
        if (s.Length == 0 || string.Equals(s, (kullanici ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) return null;
        return s;
    }

    // BASKA KULLANICININ ISI. Print360 yazicilari herkese gorunur; MEHMET kullanicisi yanlislikla
    // "Print360 - AYSE"a yazdirirsa cikti AYSE'un spool dosyasina dusuyor ve bu ajan onu
    // AYSE'un BILGISAYARINA gonderiyordu: belge yanlis kisiye gidiyordu. Artik gonderilmez;
    // dosya spool\_baska-kullanici altina alinir (7 gun sonra silinir) ve uyari dusulur.
    static void YabanciIsiAyir(string spoolFile, string sahip, string doc)
    {
        string m = "'" + sahip + "' kullanicisi '" + user + "' kullanicisinin Print360 yazicisina yazdirdi"
                 + (doc.Length > 0 ? " (belge: " + doc + ")" : "") + ". Belge '" + user
                 + "' kullanicisinin bilgisayarina GONDERILMEDI. '" + sahip + "' kendi yazicisini (Print360 - " + sahip + ") secip yeniden yazdirmali.";
        try
        {
            string dir = Path.Combine(spoolDir, "_baska-kullanici");
            Directory.CreateDirectory(dir);
            File.Move(spoolFile, Path.Combine(dir, DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + "_" + sahip + "_" + Path.GetFileName(spoolFile)));
        }
        catch (Exception ex)
        {
            Log("Baska kullanicinin isi kenara alinamadi (" + ex.Message + "); yine de GONDERILMEYECEK.");
            if (!SpoolSil(spoolFile)) gonderilmisSpool = SpoolImzasi(spoolFile);
        }
        AppendCsv(jobsCsv, new[] { DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), user, clientName, doc, "", "", "", "",
                                   "ENGEL: baska kullanicinin isi (" + sahip + ")" });
        // Panel gecmisi veritabanindan okur: yalnizca CSV'ye yazilan kayit Isler sayfasinda gorunmuyordu.
        IsKaydiYaz(doc, 0, "", "", 0, "ENGEL: baska kullanicinin isi (" + sahip + ")");
        Log("UYARI: " + m);
        Db.Alert("Yanlis yazici", m);
    }

    static bool YaziciKurulu(string ad)
    {
        try
        {
            IntPtr h;
            var pd = new PRINTER_DEFAULTS_A { pDatatype = null, pDevMode = IntPtr.Zero, DesiredAccess = 0x00000008 };
            if (OpenPrinter(ad, out h, ref pd)) { ClosePrinter(h); return true; }
        }
        catch { }
        return false;
    }

    static bool varsayilanLoglandi = false;

    // Yazici adini dosya adina guvenli gomme (UTF-8 -> hex); client geri cozer.
    static string HexKodla(string s)
    {
        var b = System.Text.Encoding.UTF8.GetBytes(s);
        var sb = new System.Text.StringBuilder(b.Length * 2);
        foreach (var x in b) sb.Append(x.ToString("x2"));
        return sb.ToString();
    }

    // SUNUCUDA yazici secim penceresi: baslikta lokal PC adi, listede o PC'nin
    // yazicilari (PrinterHealth'ten). Donus:
    //   yazici adi  -> sunucuda secildi (ise gomulecek)
    //   ""          -> liste yok/hazir degil -> client kendi secsin (yedek akis)
    //   null        -> kullanici iptal etti
    static string sonSecimImzasi, sonSecim;
    const int SecimSuresiMs = 180000;

    static string SunucudaClientYaziciSec(string lokalPc)
    {
        // Bu client'in yazicilarini SQL'den al (heartbeat/YAZICI ile guncellenmis)
        var yazicilar = new System.Collections.Generic.List<string>();
        try
        {
            if (lokalPc.Length > 0)
            {
                var dt = Db.Query("SELECT Yazici, Durum FROM PrinterHealth WHERE Makine=@m ORDER BY Yazici", "@m", lokalPc);
                if (dt != null)
                    foreach (System.Data.DataRow r in dt.Rows)
                    {
                        string y = Convert.ToString(r[0]);
                        if (y.Length == 0) continue;
                        string d = Convert.ToString(r[1]);
                        yazicilar.Add(d.Length > 0 && d != "Hazir" ? y + "   (" + d + ")" : y);
                    }
            }
        }
        catch (Exception ex) { Log("SEC: client yazici listesi alinamadi: " + Ortak.HataDetayi(ex)); }

        if (yazicilar.Count == 0) { Log("SEC: '" + lokalPc + "' icin yazici listesi henuz yok - client tarafina devredildi."); return ""; }

        string secilen = null;
        bool suresiDoldu = false;
        var t = new Thread(() =>
        {
            try
            {
                using (var f = new System.Windows.Forms.Form())
                using (var cb = new System.Windows.Forms.ComboBox())
                using (var ok = new System.Windows.Forms.Button())
                using (var ipt = new System.Windows.Forms.Button())
                using (var lbl = new System.Windows.Forms.Label())
                {
                    f.Text = "Print360 - Yazici Sec";
                    f.FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedDialog;
                    f.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen;
                    f.MaximizeBox = false; f.MinimizeBox = false; f.TopMost = true;
                    f.ClientSize = new System.Drawing.Size(420, 130);
                    lbl.Text = "Lokal bilgisayar:  " + lokalPc + "\r\nHangi yaziciya basilsin?";
                    lbl.SetBounds(14, 12, 392, 40);
                    cb.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
                    cb.SetBounds(14, 56, 392, 26);
                    foreach (var y in yazicilar) cb.Items.Add(y);
                    cb.SelectedIndex = 0;
                    ok.Text = "Yazdir"; ok.SetBounds(230, 92, 84, 28);
                    ok.DialogResult = System.Windows.Forms.DialogResult.OK;
                    ipt.Text = "Iptal"; ipt.SetBounds(322, 92, 84, 28);
                    ipt.DialogResult = System.Windows.Forms.DialogResult.Cancel;
                    f.Controls.Add(lbl); f.Controls.Add(cb); f.Controls.Add(ok); f.Controls.Add(ipt);
                    f.AcceptButton = ok; f.CancelButton = ipt;
                    f.Shown += (s, e) => { f.Activate(); cb.Focus(); };
                    // Suresi dolunca pencere kapanir (eskiden ekranda acik kaliyordu)
                    var sure = new System.Windows.Forms.Timer { Interval = SecimSuresiMs };
                    sure.Tick += (s, e) => { sure.Stop(); suresiDoldu = true; f.DialogResult = System.Windows.Forms.DialogResult.Abort; };
                    f.FormClosed += (s, e) => sure.Dispose();
                    sure.Start();
                    if (f.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        // Etiketteki "   (Durum)" son ekini at, gercek yazici adini al
                        string y = Convert.ToString(cb.SelectedItem);
                        int p = y.IndexOf("   (");
                        secilen = p > 0 ? y.Substring(0, p) : y;
                    }
                }
            }
            catch (Exception ex) { Log("SEC penceresi hatasi: " + Ortak.HataDetayi(ex)); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        t.Join(SecimSuresiMs + 5000);
        // Secim yapilmadi diye belge KAYBOLMASIN: karar istemciye birakilir (kendi
        // yazici secim penceresini acar). Eskiden is iptal edilip siliniyordu.
        if (suresiDoldu || t.IsAlive) { Log("SEC: 3 dk secim yapilmadi; yazici istemcide sorulacak."); return ""; }
        return secilen;   // null = kullanici iptal etti, aksi halde secilen yazici
    }

    // Kullanicinin RDP oturumunda varsayilan yazici = "Print360 Yazici Sec - <kullanici>".
    // Boylece kullanici Ctrl+P -> Yazdir deyince LOKAL PC'sinde kendi yazicilarinin
    // listesi acilir, istedigini secer ve cikti oradan cikar (secim deneyimi).
    // Yonetici dogrudan-baski isterse varsayilani "Print360 - <kullanici>" yapabilir;
    // ajan Print360 ailesinden herhangi bir yazici varsayilan ise dokunmaz.
    static void VarsayilanYaziciAyarla()
    {
        try
        {
            Db.ConnStr();   // db.ini ayarlari yuklensin (VarsayilanYaziciModu)
            string mod = (Db.VarsayilanYaziciModu ?? "dogrudan").Trim().ToLowerInvariant();
            // TEK yazici modeli: ad her zaman "Print360 - <kullanici>"; davranisi
            // kurulumda secilen porta gore belirlenir. (Eski kurulumlardan kalan
            // ayri "Yazici Sec"/"PDF" yazicilari varsa onlar da yedek olarak denenir.)
            string hedef = "Print360 - " + user;
            if (!YaziciKurulu(hedef))
            {
                if (mod == "sec" && YaziciKurulu("Print360 Yazici Sec - " + user)) hedef = "Print360 Yazici Sec - " + user;
                else if (mod == "pdf" && YaziciKurulu("Print360 PDF - " + user)) hedef = "Print360 PDF - " + user;
            }
            // Windows 10+ "varsayilan yazicimi Windows yonetsin" -> kapat (klasik mod)
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                           @"Software\Microsoft\Windows NT\CurrentVersion\Windows"))
                    if (k != null && Convert.ToString(k.GetValue("LegacyDefaultPrinterMode")) != "1")
                        k.SetValue("LegacyDefaultPrinterMode", 1, Microsoft.Win32.RegistryValueKind.DWord);
            }
            catch { }

            // Mevcut varsayilan zaten bir Print360 yazicisiysa dokunma
            string mevcut = "";
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                           @"Software\Microsoft\Windows NT\CurrentVersion\Windows"))
                    if (k != null)
                    {
                        var d = Convert.ToString(k.GetValue("Device"));
                        if (d.Length > 0) mevcut = d.Split(',')[0];
                    }
            }
            catch { }
            // Yalnizca KENDI Print360 yazicisi kabul edilir. Eskiden herhangi bir "Print360..."
            // yeterliydi: varsayilan baska kullanicinin yazicisiysa (Print360 - MEHMET) duzeltilmiyor,
            // belgeler o kullanicinin bilgisayarina gidiyordu.
            if (KendiYazicisiMi(mevcut, user)) return;

            if (SetDefaultPrinter(hedef))
            {
                Log("Varsayilan yazici '" + hedef + "' olarak ayarlandi" +
                    (mevcut.Length > 0 ? " (onceki: " + mevcut + ")" : "") +
                    (mod == "sec" ? " - yazdirinca yazici secim listesi acilacak."
                     : mod == "pdf" ? " - cikti istemcide PDF olarak acilacak."
                     : " - cikti dogrudan istemcinin VARSAYILAN yazicisina gidecek."));
                varsayilanLoglandi = false;
            }
            else if (!varsayilanLoglandi)
            {
                Log("UYARI: Varsayilan yazici ayarlanamadi ('" + hedef + "' kurulu degil olabilir - Install-Server ile olusturun).");
                varsayilanLoglandi = true; // ayni uyariyi tekrarlamamak icin
            }
        }
        catch (Exception ex) { Log("Varsayilan yazici: " + Ortak.HataDetayi(ex)); }
    }

    // Her sanal yazici icin bir spool kapisi (bkz. Print360.SpoolKapisi.cs). Yazici sonradan
    // olusturulabildigi icin (panel otomatik kurar) dakikada bir yeniden bakilir.
    static readonly Dictionary<string, SpoolKapisi> kapilar = new Dictionary<string, SpoolKapisi>(StringComparer.OrdinalIgnoreCase);
    // Yazici silindiyse ya da portu degistiyse kapisi kapatilir (duraklattigi isleri birakir);
    // ayni adla yeniden kurulursa bayat tutamacli eski kapi yerine yenisi acilir.
    static void SpoolKapilariniKur()
    {
        try
        {
            var gorulen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in jobTypes)
            {
                string sp = SpoolPath(t);
                var yl = SpoolKapisi.PortaBagliYazicilar(sp);
                if (yl == null) return;   // okunamadi: mevcut kapilara dokunma
                foreach (var y in yl) gorulen[y] = sp;
            }
            foreach (var ad in new List<string>(kapilar.Keys))
            {
                if (gorulen.ContainsKey(ad)) continue;
                kapilar[ad].Dispose();
                kapilar.Remove(ad);
                Ayr("Spool kapisi kapatildi (yazici yok ya da portu degisti): '" + ad + "'");
            }
            foreach (var g in gorulen)
            {
                if (kapilar.ContainsKey(g.Key)) continue;
                var k = new SpoolKapisi(g.Key, g.Value, Log, Ayr);
                kapilar[g.Key] = k;
                k.Baslat();
                Ayr("Spool kapisi baslatildi: '" + g.Key + "' -> " + g.Value);
            }
        }
        catch (Exception ex) { Log("Spool kapisi kurulamadi: " + Ortak.HataDetayi(ex)); }
    }

    static string SpoolPath(string type)
    {
        return Path.Combine(spoolDir, user + (type == "SEC" ? ".sec.pdf" : type == "PDF" ? ".pdfview.pdf" : ".pdf"));
    }

    // Belge adini dosya adina gomulebilir hale getir (gecersiz karakterler,
    // uzunluk, ayirici '~'). Bos donerse dosya adi eskisi gibi tarih-saat olur.
    static string BelgeAdiTemizle(string doc)
    {
        if (string.IsNullOrEmpty(doc)) return "";
        doc = doc.Trim();
        // Bazi uygulamalar "Belge1 - Word" / "rapor.xlsx - Excel" gonderir: son eki at
        int tire = doc.LastIndexOf(" - ");
        if (tire > 0 && doc.Length - tire <= 20) doc = doc.Substring(0, tire).Trim();
        // Tam yol geldiyse yalniz dosya adini al
        try { if (doc.IndexOf('\\') >= 0 || doc.IndexOf('/') >= 0) doc = Path.GetFileName(doc); } catch { }
        var sb = new System.Text.StringBuilder();
        foreach (char c in doc)
        {
            if (c == '~' || c == '\\' || c == '/' || c == ':' || c == '*' || c == '?' ||
                c == '"' || c == '<' || c == '>' || c == '|' || c < 32) sb.Append('_');
            else sb.Append(c);
        }
        string s = sb.ToString().Trim(' ', '.', '_');
        if (s.Length > 60) s = s.Substring(0, 60).Trim();
        return s;
    }


    // ============================================================
    //  ADIM ADIM GUNLUK
    //  Bir isin sunucudaki yolculugunu ANLIK ve ACIKLAMALI yazar.
    //  Amac: "yazdirdim ama bir sey olmadi" dendiginde hangi adima kadar
    //  gelindigi tartismasiz gorulsun. Her satirda:
    //     [n/6] ETIKET   deger      -> ne yapildiginin aciklamasi
    //  Kapatmak icin db.ini icine  AyrintiliGunluk=0  yazilabilir.
    // ============================================================
    const int ADIM_SAYISI = 6;
    static bool? _ayrintili;

    static bool AyrintiliMi()
    {
        if (_ayrintili == null)
        {
            bool a = true;
            try
            {
                string ini = @"C:\Print360\db.ini";
                if (File.Exists(ini))
                    foreach (string satir in File.ReadAllLines(ini))
                        if (satir.TrimStart().StartsWith("AyrintiliGunluk", StringComparison.OrdinalIgnoreCase))
                        {
                            int e = satir.IndexOf('=');
                            if (e > 0) a = satir.Substring(e + 1).Trim() != "0";
                        }
            }
            catch { }
            _ayrintili = a;
        }
        return _ayrintili.Value;
    }

    static void Adim(int no, string etiket, string deger, string aciklama)
    {
        if (!AyrintiliMi()) return;
        Log(string.Format("[{0}/{1}] {2,-12} {3}{4}",
            no, ADIM_SAYISI, etiket, deger,
            string.IsNullOrEmpty(aciklama) ? "" : "   -> " + aciklama));
    }

    // ISTEMCI ADI SUREKLI TAZELENIR (her dongu turunda ve her isten hemen once).
    // Eskiden yalnizca BOS ise tazeleniyordu. Oysa RDP oturumu AYNI kalip
    // baglanan makine degisebilir: kullanici (veya sunucuyu yeniden baslatan
    // yonetici) once A makinesinden oturum acar, ajan "A" adini ezberler; sonra
    // kullanici ayni oturuma B makinesinden yeniden baglanir. Ajan hala "A"ya
    // gonderir: panelde "Gonderildi" yazar ama B'deki yazicidan cikti ALINMAZ.
    // Oturum kopukken WTS bos doner; o zaman son bilinen ad korunur.
    static void IstemciAdiTazele()
    {
        string yeni = IstemciAdiBul();
        if (yeni.Length == 0 || string.Equals(yeni, clientName, StringComparison.OrdinalIgnoreCase)) return;
        Log(clientName.Length == 0
            ? "Istemci adi belirlendi: " + yeni
            : "ISTEMCI DEGISTI: '" + clientName + "' -> '" + yeni
              + "' (ayni oturuma baska makineden baglanildi); ciktilar artik '" + yeni + "' makinesine gidecek");
        string eski = clientName;
        clientName = yeni;
        if (eski.Length > 0) BekleyenleriTasi(eski, yeni);
    }

    // Yanlis (eski) makinenin kuyrugunda kalan isleri SIMDI bagli olunan makineye
    // tasir. Mantik Kuyruk.KullaniciIsleriniTasi'dadir (tests\IstemciDegisimi sinar).
    static void BekleyenleriTasi(string eskiMakine, string yeniMakine)
    {
        try
        {
            int tasinan = Kuyruk.KullaniciIsleriniTasi(eskiMakine, yeniMakine, user);
            if (tasinan > 0)
                Log("Bekleyen " + tasinan + " is '" + eskiMakine + "' kuyrugundan '" + yeniMakine
                  + "' kuyruguna tasindi (kullanici artik bu makineden bagli).");
        }
        catch (Exception ex) { Log("Bekleyen isler tasinirken hata: " + Ortak.HataDetayi(ex)); }
    }

    static void Dispatch(string jobType, string spoolFile)
    {
        IstemciAdiTazele();   // is, o anda GERCEKTEN bagli olan makineye gitsin
        Ayr("Is yakalandi: " + Path.GetFileName(spoolFile) + " (" + jobType + ") | kullanici " + user + " | RDP istemcisi '" + clientName
            + "' | oturum " + System.Diagnostics.Process.GetCurrentProcess().SessionId + " | VC " + (Db.VChannelAcik ? "acik" : "kapali"));
        // ORIJINAL BELGE ADI: PrintService olay gunlugunden okunur ve dosya adina
        // '~' ayiricisiyla gomulur. Istemci bu kismi "Belge" olarak gosterir;
        // kullanici tarih-saat yerine gercek belge adini gorur.
        long spoolBoyut = 0;
        DateTime spoolYazma = DateTime.Now;
        try { var fi = new FileInfo(spoolFile); spoolBoyut = fi.Length; spoolYazma = fi.LastWriteTime; } catch { }
        Adim(1, "SPOOL", Path.GetFileName(spoolFile) + " (" + (spoolBoyut / 1024) + " KB)",
             "kullanici sanal yaziciya yazdirdi, cikti dosyaya dustu");

        string ilkDoc, ilkSayfa, sahip;
        LookupDocInfo(spoolYazma, out ilkDoc, out ilkSayfa, out sahip);
        string yabanci = YabanciSahip(sahip, user);
        if (yabanci != null) { YabanciIsiAyir(spoolFile, yabanci, ilkDoc); return; }
        string docSafe = BelgeAdiTemizle(ilkDoc);
        Adim(2, "BELGE ADI", (docSafe.Length > 0 ? docSafe : "(okunamadi)")
             + (string.IsNullOrEmpty(ilkSayfa) ? "" : " | " + ilkSayfa + " sayfa"),
             docSafe.Length > 0 ? "PrintService olay gunlugunden okundu"
                                : "olay gunlugunde kayit yok; dosya adi tarih-saat olacak");

        string name = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + "_" + user
                    + (jobType.Length > 0 ? "__" + jobType : "")
                    + (docSafe.Length > 0 ? "~" + docSafe : "") + ".pdf";

        // --- Yetki denetimi (sunucu tarafinda engel) ---
        bool uEngel, mEngel; int uKota, mKota;
        LoadRule("user", user, out uEngel, out uKota);
        LoadRule("machine", clientName, out mEngel, out mKota);
        string engelSebep = null;
        if (uEngel) engelSebep = "Kullanici engelli";
        else if (clientName.Length > 0 && mEngel) engelSebep = "Makine engelli";

        // Makine kotasi masaustu panelinde girilip kaydediliyordu ama HIC uygulanmiyordu.
        if (clientName.Length == 0) mKota = 0;
        byte[] pdfOn = null;
        if (engelSebep == null && (uKota > 0 || mKota > 0))
        {
            try { pdfOn = File.ReadAllBytes(spoolFile); } catch { }
            int sayfa; int.TryParse(ilkSayfa, out sayfa);
            if (sayfa == 0 && pdfOn != null) sayfa = CountPages(pdfOn);
            if (uKota > 0 && TodayPages() + sayfa > uKota) engelSebep = "Gunluk kota (" + uKota + " sayfa) asildi";
            else if (mKota > 0 && BugunkuSayfa("Makine", clientName, 2) + sayfa > mKota)
                engelSebep = "Makine gunluk kotasi (" + mKota + " sayfa) asildi";
        }
        if (engelSebep != null)
        {
            byte[] pdfE = pdfOn;
            if (pdfE == null) { try { pdfE = File.ReadAllBytes(spoolFile); } catch { } }
            string docE = ilkDoc, pagesE = ilkSayfa;
            if (pagesE.Length == 0 && pdfE != null) pagesE = CountPages(pdfE).ToString();
            // Eskiden duz File.Delete: dosya kilitliyse (antivirus) istisna atiyor, kayit
            // yazilmiyor ve ayni is 2 sn'de bir yeniden isleniyordu. Gonderilen isle ayni yol.
            if (!SpoolSil(spoolFile)) gonderilmisSpool = SpoolImzasi(spoolFile);
            if (pdfE != null) ArchiveJob(pdfE, name); // engellenen is de denetim icin arsivlenir
            string paperE = pdfE != null ? DetectPaper(pdfE) : "";
            string kbE = pdfE != null ? ((pdfE.Length + 1023) / 1024).ToString() : "";
            AppendCsv(jobsCsv, new[] {
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), user, clientName, docE, pagesE,
                name, paperE, kbE, "ENGEL: " + engelSebep });
            int pgE; int.TryParse(pagesE, out pgE); int kbEi; int.TryParse(kbE, out kbEi);
            IsKaydiYaz(docE, pgE, name, paperE, kbEi, "ENGEL: " + engelSebep);
            Db.Alert("Engel", "Yazdirma engellendi: " + user + " / " + (docE.Length > 0 ? docE : "belge") + " (" + engelSebep + ")");
            Log("ENGELLENDI (" + engelSebep + "): " + docE);
            return;
        }

        // --- SEC isi: yazici secimini SUNUCUDA yap (lokal PC adi + yazicilari goster) ---
        // Client'in yazicilari PrinterHealth tablosunda (VC YAZICI ya da HTTPS ile gelir).
        // Secilen yazici ise gomulur (__SECTO__<hex>); client dogrudan ona basar.
        if (jobType == "SEC")
        {
            // Is kuyruga yazilamayip bekletilirse pencere 2 sn'de bir yeniden acilmasin:
            // ayni spool dosyasi icin yapilan secim hatirlanir.
            string imza = SpoolImzasi(spoolFile), sec;
            if (imza != null && imza == sonSecimImzasi) sec = sonSecim;
            else
            {
                sec = SunucudaClientYaziciSec(clientName);
                sonSecimImzasi = imza; sonSecim = sec;
            }
            if (sec == null)   // kullanici iptal etti
            {
                // Silinemezse sessizce kaliyordu: 2 sn sonra ayni is yeniden "iptal" edilip
                // her seferinde yeni bir IPTAL kaydi yaziliyordu.
                if (!SpoolSil(spoolFile)) gonderilmisSpool = SpoolImzasi(spoolFile);
                AppendCsv(jobsCsv, new[] { DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    user, clientName, "", "0", name, "", "", "IPTAL: yazici secilmedi" });
                IsKaydiYaz(ilkDoc, 0, name, "", 0, "IPTAL: yazici secilmedi");
                Log("SEC: kullanici yazici secmedi, is iptal edildi.");
                return;
            }
            if (sec.Length > 0)   // sunucuda secildi -> ise gom; bos ise client kendi secer (yedek)
            {
                name = IsAdi.TurDegistir(name, "__SEC", "__SECTO__" + HexKodla(sec));
                Log("SEC: sunucuda yazici secildi -> '" + sec + "' (lokal PC: " + clientName + ")");
            }
        }

        // En uzun yol: C:\Print360\queue-suresi-dolan\<makine>\<ad>.gz.<gecici ek>
        string sigdirmaNotu;
        name = IsAdi.Sigdir(name, 255 - 18 - 31 - Math.Max(clientName.Length, 20) - 1, out sigdirmaNotu);
        if (sigdirmaNotu != null) Log(sigdirmaNotu + ": " + name);

        byte[] pdf = pdfOn;
        if (pdf == null) { try { pdf = File.ReadAllBytes(spoolFile); } catch { } }
        // NOT: Arsivleme, is BASARIYLA gonderildikten sonra yapilir. Aksi halde
        // gonderim basarisiz olup is spool'da kalinca her denemede yeniden
        // arsivlenip diski doldururdu.

        string kanal = null;

        // 1. kanal: RDP Virtual Channel (db.ini VirtualChannel=1 ise; ayar/port/firewall gerekmez)
        //           Kanal yoksa (istemci eklentisi kurulu degil / RDP disi) Gonder false doner.
        if (Db.VChannelAcik && pdf != null && VChannel.Gonder(name, pdf))
            kanal = "VirtualChannel";

        // 2. kanal: HTTPS/dosya kuyrugu (GZip sikistirmali, tsclient gerektirmez)
        string hedefMakine = clientName;
        if (hedefMakine.Length == 0)
        {
            // Ajan bir RDP oturumunda degilse (konsol/hizmet oturumu) istemci adi
            // bilinemez. Bu durumda TEK bir istemci cevrimiciyse ona gonderiyoruz;
            // aksi halde is spool'da bekler (yanlis makineye gonderilmez).
            hedefMakine = TekOnlineIstemci();
            if (hedefMakine.Length > 0)
                Log("Istemci adi bos - tek cevrimici istemciye yonlendiriliyor: " + hedefMakine);
        }
        Adim(3, "HEDEF", hedefMakine.Length > 0 ? hedefMakine : "(BELIRLENEMEDI)",
             hedefMakine.Length > 0
               ? "cikti bu makineye gonderilecek (RDP istemci adi)"
               : "ajan bir RDP oturumunda degil; is bekletilecek");
        if (kanal == null && pdf != null && hedefMakine.Length > 0 && QueueJob(pdf, name, hedefMakine))
            kanal = "HTTPS-kuyruk";
        Adim(4, "KANAL", kanal ?? "(ikisi de olmadi)",
             kanal == "VirtualChannel" ? "RDP sanal kanalindan dogrudan gonderildi"
           : kanal == "HTTPS-kuyruk"   ? "kuyruga yazildi; istemci yoklayinca alacak"
           : "sanal kanal yok ve kuyruga yazilamadi; tsclient denenecek");

        // 3. kanal (yedek): \\tsclient surucu yonlendirmesi
        if (kanal == null)
        {
            string jobsDir = FindClientDir("jobs", true);
            if (jobsDir == null)
            {
                if (clientName.Length == 0)
                    Log("UYARI: Is gonderilemedi - ISTEMCI ADI BELIRLENEMEDI. Ajan bir RDP " +
                        "oturumunda calismiyor olabilir (konsol/hizmet oturumu). Yazdiran kullanicinin " +
                        "KENDI RDP oturumunda 'Print360.ServerAgent.exe' calismalidir. Is bekletiliyor.");
                else
                    Log("UYARI: Is gonderilemedi ('" + clientName + "') - kuyruga yazilamadi ve " +
                        "\\\\tsclient bulunamadi. Is bekletiliyor.");
                return;
            }
            string tmp = Path.Combine(jobsDir, name + ".tmp");
            File.Copy(spoolFile, tmp, true);
            File.Move(tmp, Path.Combine(jobsDir, name));
            kanal = "tsclient";
        }
        if (!SpoolSil(spoolFile)) gonderilmisSpool = SpoolImzasi(spoolFile);
        Adim(5, "SPOOL SIL", Path.GetFileName(spoolFile),
             "is teslim edildi, gecici cikti dosyasi kaldirildi");
        if (pdf != null) ArchiveJob(pdf, name);   // gonderim basarili -> tek kez arsivle
        Adim(6, "TAMAM", name + " | " + kanal,
             "is teslim edildi ve arsivlendi; siradaki adim istemcide");

        // Belge adi is basinda zaten okundu; bos geldiyse (olay gunlugu gecikmis
        // olabilir) burada bir kez daha denenir.
        string doc = ilkDoc, pages = ilkSayfa;
        if (doc.Length == 0) LookupDocInfo(spoolYazma, out doc, out pages);
        string paper = pdf != null ? DetectPaper(pdf) : "";
        string kb = pdf != null ? ((pdf.Length + 1023) / 1024).ToString() : "";
        if (pages.Length == 0 && pdf != null) pages = CountPages(pdf).ToString();
        AppendCsv(jobsCsv, new[] {
            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), user, clientName, doc, pages, name, paper, kb, "OK" });
        int pg2; int.TryParse(pages, out pg2); int kb2; int.TryParse(kb, out kb2);
        if (!IsKaydiYaz(doc, pg2, name, paper, kb2, "OK"))
            Log("SQL yazilamadi (CSV'de kayitli): " + Db.Err);
        Log("Is gonderildi [" + kanal + "]: " + name + "  Belge: " + doc + "  Sayfa: " + pages + "  Kagit: " + paper + "  " + kb + " KB");
    }

    // Her isin PDF kopyasini sikistirilmis arsive al (panelden indirme + denetim icin)
    static void ArchiveJob(byte[] pdf, string name)
    {
        try
        {
            string dir = @"C:\Print360\archive\" + DateTime.Now.ToString("yyyy-MM");
            Directory.CreateDirectory(dir);
            using (var fs = File.Create(Path.Combine(dir, name + ".gz")))
            using (var gz = new GZipStream(fs, CompressionMode.Compress))
                gz.Write(pdf, 0, pdf.Length);
        }
        catch (Exception ex) { Log("Arsiv hatasi: " + Ortak.HataDetayi(ex)); }
    }

    // 90 gunden eski arsiv dosyalarini temizle
    static void PurgeArchive()
    {
        try
        {
            // Silinemeyip kenara alinan (zaten GONDERILMIS) spool kopyalari: 1 gun yeter
            string gonderildi = Path.Combine(spoolDir, "_gonderildi");
            if (Directory.Exists(gonderildi))
                foreach (var f in Directory.GetFiles(gonderildi))
                    if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-1))
                        try { File.Delete(f); } catch { }
            string baska = Path.Combine(spoolDir, "_baska-kullanici");
            if (Directory.Exists(baska))
                foreach (var f in Directory.GetFiles(baska))
                    if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-7))
                        try { File.Delete(f); } catch { }
            string root = @"C:\Print360\archive";
            if (!Directory.Exists(root)) return;
            foreach (var d in Directory.GetDirectories(root))
            {
                foreach (var f in Directory.GetFiles(d))
                    if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-90))
                        try { File.Delete(f); } catch { }
                if (Directory.GetFiles(d).Length == 0 && Directory.GetDirectories(d).Length == 0)
                    try { Directory.Delete(d); } catch { }
            }
        }
        catch { }
    }

    // Isi GZip ile sikistirip kuyruga al; istemci HTTPS API'den ceker.
    // MSSQL ZORUNLU DEGILDIR: kuyrugun kendisi DOSYA tabanlidir
    //   C:\Print360\queue\<makine>\<is-adi>.gz
    // SQL varsa ayrica JobQueue tablosuna da yazilir (panel raporlari icin),
    // ama SQL erisilemezse is YINE DE gonderilir - eskiden burada is duserdi.
    // Son 3 dakikada kalp atisi gelen istemciler; TAM OLARAK BIR tane varsa adini
    // dondur. Ajan RDP oturumunda degilse (istemci adi bos) is bu makineye gider.
    // Birden fazla istemci varsa BOS doner - yanlis makineye gonderme riski alinmaz.
    static string TekOnlineIstemci()
    {
        var adlar = new System.Collections.Generic.List<string>();
        try
        {
            var dt = Db.Query("SELECT Makine FROM Heartbeat WHERE SonGorulme > DATEADD(minute,-3,GETDATE())");
            if (dt != null)
                foreach (System.Data.DataRow r in dt.Rows)
                {
                    string m = Convert.ToString(r[0]).Trim();
                    if (m.Length > 0) adlar.Add(m);
                }
            else
            {
                // SQL yoksa dosya: "makine","sonGorulme","yazici","ip"
                string hb = @"C:\Print360\stats\heartbeat.csv";
                if (File.Exists(hb))
                    foreach (var ln in File.ReadAllLines(hb))
                    {
                        var f = SplitCsv(ln);
                        if (f.Length < 2 || f[0].Trim().Length == 0) continue;
                        DateTime t;
                        if (DateTime.TryParseExact(f[1], "yyyy-MM-dd HH:mm:ss",
                                System.Globalization.CultureInfo.InvariantCulture,
                                System.Globalization.DateTimeStyles.None, out t) &&
                            t > DateTime.Now.AddMinutes(-3))
                            adlar.Add(f[0].Trim());
                    }
            }
        }
        catch (Exception ex) { Log("Cevrimici istemci sorgusu: " + Ortak.HataDetayi(ex)); }

        var tekil = new System.Collections.Generic.List<string>();
        foreach (var a in adlar)
        {
            bool var_ = false;
            foreach (var t in tekil) if (string.Equals(t, a, StringComparison.OrdinalIgnoreCase)) { var_ = true; break; }
            if (!var_) tekil.Add(a);
        }
        if (tekil.Count == 1) return tekil[0];
        if (tekil.Count > 1)
            Log("Istemci adi bos ve " + tekil.Count + " istemci cevrimici - hedef belirsiz, is bekletiliyor.");
        return "";
    }

    static bool QueueJob(byte[] pdf, string name, string hedefMakine = null)
    {
        try
        {
            string m0 = !string.IsNullOrEmpty(hedefMakine) ? hedefMakine : clientName;
            string mak = Sanitize(m0.Length > 0 ? m0 : "bilinmeyen");
            string qDir = Path.Combine(@"C:\Print360\queue", mak);
            Directory.CreateDirectory(qDir);
            string path = Path.Combine(qDir, name + ".gz");
            Ayr("Kuyruga yaziliyor: " + path + " | hedef '" + mak + "' cevrimici: " + Kuyruk.Cevrimici(mak)
                + " (son gorulme " + Kuyruk.SonGorulme(mak).ToString("yyyy-MM-dd HH:mm:ss") + ")");
            // Atomik yazim: istemci yarim dosya cekmesin (.tmp -> rename)
            string tmp = path + ".tmp";
            using (var fs = File.Create(tmp))
            using (var gz = new GZipStream(fs, CompressionMode.Compress))
                gz.Write(pdf, 0, pdf.Length);
            if (File.Exists(path)) { try { File.Delete(path); } catch { } }
            File.Move(tmp, path);
            long gzLen = new FileInfo(path).Length;

            // SQL varsa kaydet (opsiyonel - basarisiz olsa da is kuyrukta kalir)
            if (!Db.Exec("INSERT INTO JobQueue(Makine,Dosya,Yol,BoyutKB,SikistirilmisKB,Olusturma,Durum) " +
                         "VALUES(@m,@f,@y,@b,@s,GETDATE(),'BEKLIYOR')",
                    "@m", m0, "@f", name, "@y", path,   // hedef makine (clientName bos olabilir)
                    "@b", (int)((pdf.Length + 1023) / 1024), "@s", (int)((gzLen + 1023) / 1024)))
                Log("Not: SQL kuyruk kaydi yazilamadi (is dosya kuyrugundan gidecek): " + Db.Err);

            Log("Kuyruga alindi [" + mak + "]: " + name + "  " + (pdf.Length / 1024) + " KB -> " + (gzLen / 1024) + " KB (GZip, %"
                + (pdf.Length > 0 ? 100 - (int)(gzLen * 100 / pdf.Length) : 0) + " kucultme)");

            // HEDEF CEVRIMDISIYSA SESSIZ KALMA. Is kuyruga yazilir (makine sonra
            // baglanirsa alir) ama kullanici su an cikti BEKLIYOR; bunu gunluge ve
            // panel uyarilarina acikca yaziyoruz. Eskiden is sessizce sonsuza
            // kadar bekliyor, panelde de "Gonderildi" gorunuyordu.
            if (!Kuyruk.Cevrimici(mak))
            {
                DateTime son = Kuyruk.SonGorulme(mak);
                string neden = son == DateTime.MinValue
                    ? "bu makine sunucuya HIC baglanmamis (Print360 Client kurulu mu, sunucu adresi dogru mu?)"
                    : "son baglanti " + son.ToString("yyyy-MM-dd HH:mm:ss") + " (Print360 Client calisiyor mu?)";
                Log("UYARI: HEDEF MAKINE CEVRIMDISI - '" + mak + "' su an isi ALAMAZ; " + neden
                  + ". Is kuyrukta bekleyecek.");
                Db.Alert("Kuyruk", "'" + user + "' kullanicisinin ciktisi '" + mak + "' makinesine gonderildi ama makine cevrimdisi: " + neden);
            }
            return true;
        }
        catch (Exception ex) { Log("Kuyruk hatasi: " + Ortak.HataDetayi(ex)); return false; }
    }

    // PrintService olay gunlugunden (Event 307) belge adi ve sayfa sayisi.
    // Parametreler: %1 is no, %2 belge, %3 kullanici, %4 makine, %5 yazici, %8 sayfa
    // Olay, spool dosyasinin yazilma anina gore secilir (bkz. Ortak BelgeOlayiSecici):
    // arka arkaya yazdirilan belgeler birbirinin adini/sayfa sayisini almaz.
    static readonly BelgeOlayiSecici belgeOlaylari = new BelgeOlayiSecici();

    static void LookupDocInfo(DateTime spoolYazma, out string doc, out string pages)
    {
        string sahip; LookupDocInfo(spoolYazma, out doc, out pages, out sahip);
    }

    static void LookupDocInfo(DateTime spoolYazma, out string doc, out string pages, out string sahip)
    {
        doc = ""; pages = ""; sahip = "";
        try
        {
            var q = new EventLogQuery("Microsoft-Windows-PrintService/Operational",
                        PathType.LogName, "*[System[(EventID=307)]]") { ReverseDirection = true };
            var adaylar = new List<KeyValuePair<long, DateTime>>();
            var bilgi = new List<string[]>();
            using (var reader = new EventLogReader(q))
            {
                for (int i = 0; i < 50; i++)
                {
                    var ev = reader.ReadEvent();
                    if (ev == null) break;
                    using (ev)
                    {
                        if (ev.TimeCreated.HasValue && ev.TimeCreated.Value < DateTime.Now.AddMinutes(-3)) break;
                        var p = ev.Properties;
                        string yz = p.Count >= 8 ? Convert.ToString(p[4].Value) : "";
                        if (p.Count >= 8 && ev.TimeCreated.HasValue && ev.RecordId.HasValue &&
                            yz.StartsWith("Print360", StringComparison.OrdinalIgnoreCase) &&
                            yz.EndsWith("- " + user, StringComparison.OrdinalIgnoreCase))
                        {
                            adaylar.Add(new KeyValuePair<long, DateTime>(ev.RecordId.Value, ev.TimeCreated.Value));
                            bilgi.Add(new[] { Convert.ToString(p[1].Value), Convert.ToString(p[7].Value), Convert.ToString(p[2].Value) });
                        }
                    }
                }
            }
            int sec = belgeOlaylari.Sec(adaylar, spoolYazma);
            if (sec >= 0) { doc = bilgi[sec][0]; pages = bilgi[sec][1]; sahip = bilgi[sec][2]; }
            else if (adaylar.Count > 0)
                Ayr("Belge adi: " + adaylar.Count + " aday olay var ama hicbiri bu ise (yazilma " + spoolYazma.ToString("HH:mm:ss")
                    + ") uymuyor ya da baska ise verildi");
        }
        catch (Exception ex) { Log("Belge adi okunamadi (olay gunlugu): " + Ortak.HataDetayi(ex)); }
    }

    // PDF'in ilk MediaBox kaydindan kagit boyutunu tespit et (A4, A5, A3, Letter...)
    public static string DetectPaper(byte[] pdf)
    {
        try
        {
            string text = System.Text.Encoding.GetEncoding(28591).GetString(pdf);
            var m = Regex.Match(text, @"/MediaBox\s*\[\s*([\d.\-]+)\s+([\d.\-]+)\s+([\d.\-]+)\s+([\d.\-]+)\s*\]");
            if (!m.Success) return "";
            double x0 = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            double y0 = double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            double x1 = double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
            double y1 = double.Parse(m.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture);
            double wmm = Math.Abs(x1 - x0) * 25.4 / 72.0, hmm = Math.Abs(y1 - y0) * 25.4 / 72.0;
            double a = Math.Min(wmm, hmm), b = Math.Max(wmm, hmm);   // dikey normalize
            var sizes = new[] {
                new { N = "A3",     W = 297.0, H = 420.0 },
                new { N = "A4",     W = 210.0, H = 297.0 },
                new { N = "A5",     W = 148.0, H = 210.0 },
                new { N = "A6",     W = 105.0, H = 148.0 },
                new { N = "Letter", W = 215.9, H = 279.4 },
                new { N = "Legal",  W = 215.9, H = 355.6 },
                new { N = "B4",     W = 250.0, H = 353.0 },
                new { N = "B5",     W = 176.0, H = 250.0 }
            };
            foreach (var s in sizes)
                if (Math.Abs(a - s.W) <= 6 && Math.Abs(b - s.H) <= 6) return s.N;
            return "Ozel " + Math.Round(a) + "x" + Math.Round(b) + "mm";
        }
        catch { return ""; }
    }

    // Olay gunlugu sayfa vermezse PDF'ten say
    public static int CountPages(byte[] pdf)
    {
        try
        {
            string text = System.Text.Encoding.GetEncoding(28591).GetString(pdf);
            int n = Regex.Matches(text, @"/Type\s*/Page[^s]").Count;
            return n > 0 ? n : 1;
        }
        catch { return 1; }
    }

    // Istemcideki basildi-kayitlarini sunucuya geri cek (cift tarafli senkron)
    // ---- VC ters yon: istemciden RDP kanalindan gelen mesajlari SQL'e isle ----
    // Dashboard'daki HTTP islevleriyle ayni tablolara yazar (Printed/Heartbeat/PrinterHealth),
    // boylece VC modunda da panel/raporlar aynen calisir (HTTPS gerekmez).
    static void VChannelMesajIsle(string tur, string icerik)
    {
        try
        {
            if (tur == "SAYAC")
            {
                // "date","machine","fileName","printer","durum"
                var f = SplitCsv(icerik.Trim());
                if (f.Length < 5) return;
                Db.BildirimAlanlariniKirp(f);
                DateTime pt;
                if (!DateTime.TryParseExact(f[0], "yyyy-MM-dd HH:mm:ss",
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out pt)) pt = DateTime.Now;
                Db.Exec("IF NOT EXISTS(SELECT 1 FROM Printed WHERE Dosya=@f AND Makine=@m AND Durum=@d) " +
                        "INSERT INTO Printed(Tarih,Makine,Dosya,Yazici,Durum) VALUES(@t,@m,@f,@y,@d)",
                    "@t", pt, "@m", f[1], "@f", f[2], "@y", f[3], "@d", f[4]);
                if (f[4].StartsWith("HATA", StringComparison.OrdinalIgnoreCase))
                    Db.Alert("Yazdirma", "Is BASILAMADI (VC): " + f[1] + " / " + f[2] + " (" + f[3] + ") - " + f[4]);
                Log("VC SAYAC: " + f[1] + " / " + f[2] + " (" + f[4] + ")");
            }
            else if (tur == "HB")
            {
                // machine=..;user=..;printer=..;os=..;ver=..
                var kv = ParsePairs(icerik);
                string makine = Al(kv, "machine"), yazici = Al(kv, "printer");
                string kUser = Al(kv, "user"), os = Al(kv, "os");
                if (makine.Length == 0) return;
                Db.Exec("IF EXISTS(SELECT 1 FROM Heartbeat WHERE Makine=@m) " +
                        "UPDATE Heartbeat SET SonGorulme=GETDATE(), " +
                        "Yazici=CASE WHEN @y='' THEN Yazici ELSE @y END, " +
                        "KullaniciAdi=CASE WHEN @u='' THEN KullaniciAdi ELSE @u END, " +
                        "OS=CASE WHEN @o='' THEN OS ELSE @o END WHERE Makine=@m " +
                        "ELSE INSERT INTO Heartbeat(Makine,SonGorulme,Yazici,IP,KullaniciAdi,OS) VALUES(@m,GETDATE(),@y,'',@u,@o)",
                    "@m", makine, "@y", yazici, "@u", kUser, "@o", os);
            }
            else if (tur == "YAZICI")
            {
                // ilk satir = makine, sonraki satirlar: "yazici","durum","hata","kuyruk"
                var satirlar = icerik.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                if (satirlar.Length < 2) return;
                string makine = satirlar[0].Trim();
                for (int i = 1; i < satirlar.Length; i++)
                {
                    var f = SplitCsv(satirlar[i]);
                    if (f.Length < 4) continue;
                    string yazici = f[0], durum = f[1], hata = f[2];
                    int q; int.TryParse(f[3], out q);
                    Db.Exec("IF EXISTS(SELECT 1 FROM PrinterHealth WHERE Makine=@m AND Yazici=@y) " +
                            "UPDATE PrinterHealth SET Durum=@d, Hata=@h, Kuyruk=@q, Guncelleme=GETDATE() WHERE Makine=@m AND Yazici=@y " +
                            "ELSE INSERT INTO PrinterHealth(Makine,Yazici,Durum,Hata,Kuyruk,Guncelleme) VALUES(@m,@y,@d,@h,@q,GETDATE())",
                        "@m", makine, "@y", yazici, "@d", durum, "@h", hata, "@q", q);
                }
            }
        }
        catch (Exception ex) { Log("VC mesaj islenemedi (" + tur + "): " + Ortak.HataDetayi(ex)); }
    }

    static System.Collections.Generic.Dictionary<string, string> ParsePairs(string s)
    {
        var d = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in (s ?? "").Split(';'))
        {
            int eq = p.IndexOf('=');
            if (eq > 0) d[p.Substring(0, eq).Trim()] = p.Substring(eq + 1).Trim();
        }
        return d;
    }
    static string Al(System.Collections.Generic.Dictionary<string, string> d, string k)
    {
        return d.ContainsKey(k) ? d[k] : "";
    }

    static void PullClientStats()
    {
        string statsDir = FindClientDir("stats", false);
        if (statsDir == null) return;
        string src = Path.Combine(statsDir, "printed.csv");
        if (!File.Exists(src)) return;
        string machine = clientName.Length > 0 ? clientName : user;
        string dst = Path.Combine(clientsDir, Sanitize(machine) + ".csv");
        try { File.Copy(src, dst, true); }
        catch (Exception ex) { Log("Istatistik cekilemedi: " + Ortak.HataDetayi(ex)); }
    }

    static string FindClientDir(string sub, bool create)
    {
        foreach (char d in "CDEFGHIJKLMNOPQRSTUVWXYZ")
        {
            string root = @"\\tsclient\" + d;
            try
            {
                if (!Directory.Exists(root)) continue;
                string dir = Path.Combine(root, @"Print360\" + sub);
                if (create) Directory.CreateDirectory(dir);
                else if (!Directory.Exists(dir)) return null;
                return dir;
            }
            catch { }
        }
        return null;
    }

    static string Sanitize(string s) { return Kuyruk.Sanitize(s); }   // tek kural: klasor adlari uyussun

    // Tum is kayitlari buradan: alanlar MSSQL sutun boylarina kirpilir. Uzun belge adi (web sayfasi
    // basligi) eskiden INSERT'i dusuruyordu; is panelde ve kota toplaminda hic gorunmuyordu.
    static bool IsKaydiYaz(string belge, int sayfa, string dosya, string kagit, int kb, string durum)
    {
        return Db.Exec("INSERT INTO Jobs(Tarih,Kullanici,Makine,Belge,Sayfa,Dosya,Kagit,KB,Durum) VALUES(GETDATE(),@u,@m,@b,@s,@f,@k,@kb,@d)",
            "@u", Db.Kirp(user, 100), "@m", Db.Kirp(clientName, 100), "@b", Db.Kirp(belge ?? "", 400), "@s", sayfa,
            "@f", Db.Kirp(dosya ?? "", 200), "@k", Db.Kirp(kagit ?? "", 50), "@kb", kb, "@d", Db.Kirp(durum, 100));
    }

    static void AppendCsv(string path, string[] fields)
    {
        lock (csvLock)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < fields.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('"').Append((fields[i] ?? "").Replace("\"", "\"\"")).Append('"');
            }
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try { File.AppendAllText(path, sb.ToString() + "\r\n"); return; }
                catch { Thread.Sleep(200); } // baska oturum yaziyor olabilir
            }
        }
    }

    // Basit CSV satir cozumleme (tirnakli alan destekli)
    static string[] SplitCsv(string line)
    {
        var fields = new System.Collections.Generic.List<string>();
        var cur = new System.Text.StringBuilder();
        bool inQ = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inQ)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                else if (c == '"') inQ = false;
                else cur.Append(c);
            }
            else
            {
                if (c == '"') inQ = true;
                else if (c == ',') { fields.Add(cur.ToString()); cur.Length = 0; }
                else cur.Append(c);
            }
        }
        fields.Add(cur.ToString());
        return fields.ToArray();
    }

    static void AppendLine(string path, string line)
    {
        lock (csvLock)
        {
            for (int i = 0; i < 5; i++)
            {
                try { File.AppendAllText(path, line + "\r\n"); return; }
                catch { Thread.Sleep(200); }
            }
        }
    }

    // Gunluk dosyasi 5 MB'i gecince .1 uzantisiyla devreder; iki kusak tutulur.
    // Boylece yogun sunucularda gunluk suresiz buyuyup diski doldurmaz.


    // Kilitli + devreden gunluk: bkz. Ortak.Gunluk
    static void Log(string msg) { Ortak.Gunluk(logFile, msg); }
}

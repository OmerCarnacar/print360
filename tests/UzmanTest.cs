// ============================================================
//  UZMAN TESTI - GERCEK SUNUCU + GERCEK ISTEMCI + ARIZA ENJEKSIYONU
// ============================================================
// Diger testler parcalari tek tek sinar. Bu test URETIMDEKI panel sunucusu
// kodunu (Dashboard.IstegiIsle) yerel bir portta, URETIMDEKI istemci kodunu
// (ClientAgent.FetchOneJob) ona bagli calistirir. Araya bir TCP vekili girer
// ve gercek ag arizalari uretir:
//   - indirmenin ORTASINDA baglanti kopmasi
//   - onayin (ACK) yolda kaybolmasi
//   - sunucunun kapali olmasi (baglanti reddi)
//   - guvenlik duvarinin paketi SESSIZCE dusurmesi (yanitsiz adres)
//   - yanlis istemci sifresi
//   - ayni makinede iki ajanin ayni anda yoklamasi
//   - istemcinin isi diske yazamamasi (zehirli is -> karantina)
//   - buyuk dosya (20 MB), Turkce ve ozel karakterli adlar
// Her senaryoda hem SONUC (dosya, kuyruk) hem GUNLUK (ne yazildi) denetlenir.
// Hicbir sey C:\Print360'a dokunmaz: tum yollar gecici klasore yonlendirilir.
//
//   derleme: tests\calistir.ps1 (UzmanTest girdisi)
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

partial class UzmanTest
{
    static int gecti, toplam;
    static void Kontrol(bool ok, string ad, string ayrinti = null)
    {
        toplam++; if (ok) gecti++;
        Console.WriteLine((ok ? "GECTI " : "KALDI ") + ad);
        if (!ok && ayrinti != null) Console.WriteLine("       -> " + ayrinti);
    }

    static string kok, sKuyruk, iJobs, iDone, iLog, sLog, iIni;
    static string makine = Environment.MachineName;
    static int sunucuPort;
    static Vekil vekil;
    static MethodInfo fetch, yoklanmali;
    const BindingFlags OZEL = BindingFlags.NonPublic | BindingFlags.Static;

    static int Main()
    {
        kok = Path.Combine(Path.GetTempPath(), "p360-uzman-" + Guid.NewGuid().ToString("N").Substring(0, 6));
        string uretimOnce = UretimDamgasi();
        try
        {
            Hazirla();
            Normal();
            BuyukDosya();
            IndirmeOrtasindaKopma();
            OnayYoldaKaybolur();
            IkiAjanAyniAnda();
            YanlisSifre();
            SunucuKapali();
            GuvenlikDuvariSessiz();
            ZehirliIsKarantina();
            BasildiBildirimi();
            BildirimBekletme();
            KalpAtisiVeAdDegisimi();
            CiftOnay();
            IkiSunucuGunlukSismesi();
            YanlisSifreVeVekil();
            RdpOturumDegisimi();
            TcpTablosuOkuma();
            SunucuTaramasi();
            IslenmisIsTekrarBasilmaz();
            BildirimDogruSunucuya();
            BildirimKabulu();
            PanelSayfalari();
            Gunlukler();
        }
        catch (Exception ex) { Kontrol(false, "BEKLENMEYEN ISTISNA", ex.ToString()); }
        finally
        {
            try { if (vekil != null) vekil.Durdur(); } catch { }
            try { Directory.Delete(kok, true); } catch { }
        }
        UretimeDokunulmadi(uretimOnce);
        Console.WriteLine();
        Console.WriteLine("Sonuc: " + gecti + "/" + toplam);
        return gecti == toplam ? 0 : 1;
    }

    // ------------------------------------------------------------------ ortam
    // Test, bu makinedeki GERCEK Print360 verisine dokunmamali. Bilinen veri
    // dosyalarinin varlik + son yazma zamani, test oncesi ve sonrasi karsilastirilir.
    static readonly string[] UretimDosyalari = {
        @"C:\Print360\stats\kimlikler.csv", @"C:\Print360\stats\heartbeat.csv", @"C:\Print360\stats\alerts.csv",
        @"C:\Print360\stats\jobs.csv", @"C:\Print360\stats\printers.csv", @"C:\Print360\print360.db",
        @"C:\Print360\logs\dashboard.log", @"C:\Print360\logs\connections.log", @"C:\Print360\logs\mail-last.txt" };

    static string UretimDamgasi()
    {
        var sb = new StringBuilder();
        foreach (var f in UretimDosyalari)
            sb.Append(f).Append('=').Append(File.Exists(f) ? File.GetLastWriteTimeUtc(f).Ticks.ToString() : "-").Append('|');
        return sb.ToString();
    }

    static void UretimeDokunulmadi(string once)
    {
        string sonra = UretimDamgasi();
        var degisen = new List<string>();
        var a = once.Split('|'); var b = sonra.Split('|');
        for (int i = 0; i < a.Length && i < b.Length; i++) if (a[i] != b[i]) degisen.Add(b[i].Split('=')[0]);
        Kontrol(degisen.Count == 0, @"test bu makinedeki gercek C:\Print360 verisine DOKUNMADI", string.Join(", ", degisen));
    }

    static void Ayarla(Type t, string alan, object deger)
    {
        var f = t.GetField(alan, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
        if (f == null) throw new Exception(t.Name + "." + alan + " bulunamadi");
        f.SetValue(null, deger);
    }

    static void Hazirla()
    {
        string s = Path.Combine(kok, "sunucu"), i = Path.Combine(kok, "istemci");
        foreach (var d in new[] { "queue", "logs", "stats\\clients" }) Directory.CreateDirectory(Path.Combine(s, d));
        foreach (var d in new[] { "jobs", "done", "failed", "logs", "stats", "vc-outbox" }) Directory.CreateDirectory(Path.Combine(i, d));
        sKuyruk = Path.Combine(s, "queue"); sLog = Path.Combine(s, "logs\\dashboard.log");
        iJobs = Path.Combine(i, "jobs"); iDone = Path.Combine(i, "done"); iLog = Path.Combine(i, "logs\\client.log");
        iIni = Path.Combine(i, "Print360.ini");

        // --- SUNUCU: tum yollar gecici klasore
        Kuyruk.Kok = sKuyruk;
        Kuyruk.SuresiDolanKok = Path.Combine(s, "queue-suresi-dolan");
        Kuyruk.AnlikSureMs = 0;
        Db.DbIniYolu = Path.Combine(s, "db.ini");            // yok: MSSQL denenmez (sa duzeltmesi)
        Db.SqliteDosya = Path.Combine(s, "print360.db");
        Db.UyariCsv = Path.Combine(s, "stats\\alerts.csv");
        Ortak.HataAyiklamaDosyasi = Path.Combine(kok, "hata-ayiklama.txt");
        Ortak.HataAyiklamaAyarla(true, TimeSpan.FromHours(1));   // ayrintili gunluk yollari da calissin
        var D = typeof(Dashboard);
        Ayarla(D, "logFile", sLog);
        Ayarla(D, "hbFile", Path.Combine(s, "stats\\heartbeat.csv"));
        Ayarla(D, "clientsDir", Path.Combine(s, "stats\\clients"));
        Ayarla(D, "jobsCsv", Path.Combine(s, "stats\\jobs.csv"));
        Ayarla(D, "connLog", Path.Combine(s, "logs\\connections.log"));
        Ayarla(D, "pwdFile", Path.Combine(s, "panel.pwd"));
        Ayarla(D, "rulesCsv", Path.Combine(s, "rules.csv"));
        Ayarla(D, "mailIni", Path.Combine(s, "mail.ini"));
        Ayarla(D, "mailLastFile", Path.Combine(s, "logs\\mail-last.txt"));
        // Kimlik defteri ILK kalp atisindan once yonlendirilmeli: eskiden yalnizca
        // senaryo 13'te yonlendiriliyordu ve onceki kalp atislari (performans testinin
        // 300 makinesi dahil) GERCEK C:\Print360\stats\kimlikler.csv'ye yaziliyordu.
        Ayarla(D, "kimlikDefteri", new KimlikDefteri(Path.Combine(s, "stats\\kimlikler.csv")));
        Kontrol(Db.EnsureSchema() && Db.MotorAdi.StartsWith("SQLite"),
                "sunucu veritabani: db.ini yokken MSSQL'e 'sa' ile DENENMEDEN dogrudan SQLite", Db.MotorAdi + " | " + Db.Err);

        // Gercek panel istek isleyicisi, yerel portta
        var isle = D.GetMethod("IstegiIsleGunluklu", OZEL);
        var dinleyici = new HttpListener();
        for (int dene = 0; ; dene++)
        {
            sunucuPort = 18500 + new Random().Next(0, 900);
            dinleyici.Prefixes.Clear();
            dinleyici.Prefixes.Add("http://localhost:" + sunucuPort + "/");
            try { dinleyici.Start(); break; } catch { if (dene > 20) throw; dinleyici = new HttpListener(); }
        }
        new Thread(delegate()
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = dinleyici.GetContext(); } catch { return; }
                ThreadPool.QueueUserWorkItem(delegate(object o) { try { isle.Invoke(null, new[] { o }); } catch { } }, c);
            }
        }) { IsBackground = true }.Start();
        vekil = new Vekil(sunucuPort);

        // --- ISTEMCI: tum yollar gecici klasore, sunucu = vekil
        var C = typeof(ClientAgent);
        Ayarla(C, "baseDir", i); Ayarla(C, "jobsDir", iJobs); Ayarla(C, "doneDir", iDone);
        Ayarla(C, "failedDir", Path.Combine(i, "failed")); Ayarla(C, "logFile", iLog);
        Ayarla(C, "iniFile", iIni); Ayarla(C, "vcOutbox", Path.Combine(i, "vc-outbox"));
        IniYaz("testkey", "localhost:" + vekil.Port);
        fetch = C.GetMethod("FetchOneJob", OZEL);
        yoklanmali = C.GetMethod("YoklanmaliMi", OZEL);
        C.GetMethod("TlsHazirla", OZEL).Invoke(null, null);
    }

    static void IniYaz(string anahtar, string sunucu)
    {
        File.WriteAllText(iIni, "Server=" + sunucu + "\r\nUseHttps=0\r\nClientKey=" + anahtar + "\r\n");
    }

    static string Url { get { return "http://localhost:" + vekil.Port; } }

    static bool Al(string url = null, string anahtar = "testkey")
    {
        try { return (bool)fetch.Invoke(null, new object[] { url ?? Url, anahtar }); }
        catch (TargetInvocationException) { return false; }   // uretimde JobPollLoop bunu yakalar
    }

    static byte[] Pdf(int boyut, int tohum)
    {
        var r = new Random(tohum);
        var b = new byte[boyut];
        r.NextBytes(b);                                   // sikistirilamaz: aktarim gercekten buyuk olsun
        var bas = Encoding.ASCII.GetBytes("%PDF-1.7\n");
        var son = Encoding.ASCII.GetBytes("\n%%EOF\n");
        Buffer.BlockCopy(bas, 0, b, 0, bas.Length);
        Buffer.BlockCopy(son, 0, b, b.Length - son.Length, son.Length);
        return b;
    }

    static void KuyrugaKoy(string ad, byte[] icerik, string mak = null)
    {
        string d = Path.Combine(sKuyruk, Kuyruk.Sanitize(mak ?? makine));
        Directory.CreateDirectory(d);
        string yol = Path.Combine(d, ad + ".gz");
        using (var fs = File.Create(yol))
        using (var gz = new GZipStream(fs, CompressionMode.Compress)) gz.Write(icerik, 0, icerik.Length);
        Thread.Sleep(15);   // olusturma zamanlari sirali olsun (kuyruk en eskiden verir)
    }

    static int KuyrukSayisi() { string d = Path.Combine(sKuyruk, Kuyruk.Sanitize(makine)); return Directory.Exists(d) ? Directory.GetFiles(d, "*.gz").Length : 0; }
    static string[] Jobs() { return Directory.GetFiles(iJobs).Select(Path.GetFileName).ToArray(); }
    static void JobsTemizle() { foreach (var f in Directory.GetFiles(iJobs)) File.Delete(f); }
    static string IstemciGunlugu() { try { using (var fs = new FileStream(iLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) using (var r = new StreamReader(fs)) return r.ReadToEnd(); } catch { return ""; } }
    static string SunucuGunlugu() { try { using (var fs = new FileStream(sLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) using (var r = new StreamReader(fs)) return r.ReadToEnd(); } catch { return ""; } }

    // ------------------------------------------------------------------ senaryolar
    static void Normal()
    {
        Console.WriteLine("--- 1. Normal teslim (Turkce ve ozel karakterli adlar)");
        var adlar = new[] { "20261012_090000_001_ayse~Şubat Faturası İçin Özet.pdf", "20261012_090001_002_ali~fiyat %50 & kâr = #1.pdf",
                            "20261012_090002_003_KUL1.pdf" };
        var icerik = new Dictionary<string, byte[]>();
        int t = 1;
        foreach (var a in adlar) { icerik[a] = Pdf(50 * 1024, t++); KuyrugaKoy(a, icerik[a]); }
        int n = 0;
        while (n < 10 && Al()) n++;
        bool hepsi = true;
        foreach (var a in adlar)
        {
            string yerel = a.Replace('?', '_');   // istemci gecersiz dosya adi karakterini degistirir
            string y = Path.Combine(iJobs, yerel);
            if (!File.Exists(y) || !File.ReadAllBytes(y).SequenceEqual(icerik[a])) { hepsi = false; Console.WriteLine("       eksik/bozuk: " + yerel); }
        }
        Kontrol(n == 3 && hepsi, "3 is indirildi, icerikler BAYT BAYT ayni (Turkce, %, &, =, # iceren adlar)", string.Join(" | ", Jobs()));
        Kontrol(KuyrukSayisi() == 0, "sunucu kuyrugu bosaldi (onaylar eslesti)", KuyrukSayisi() + " is kaldi");
        Kontrol(!Al(), "kuyruk bosken istemci 'is yok' aliyor", null);
        JobsTemizle();
    }

    static void BuyukDosya()
    {
        Console.WriteLine("--- 2. Buyuk dosya (20 MB, sikistirilamaz)");
        var b = Pdf(20 * 1024 * 1024, 42);
        KuyrugaKoy("20261012_091000_001_KUL1~Buyuk Rapor.pdf", b);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool ok = Al();
        string y = Path.Combine(iJobs, "20261012_091000_001_KUL1~Buyuk Rapor.pdf");
        Kontrol(ok && File.Exists(y) && File.ReadAllBytes(y).SequenceEqual(b) && KuyrukSayisi() == 0,
                "20 MB is butun geldi ve onaylandi (" + sw.ElapsedMilliseconds + " ms)", null);
        JobsTemizle();
    }

    static void IndirmeOrtasindaKopma()
    {
        Console.WriteLine("--- 3. Indirmenin ORTASINDA baglanti kopuyor");
        var b = Pdf(3 * 1024 * 1024, 7);
        string ad = "20261012_092000_001_KUL1~Kopan Indirme.pdf";
        KuyrugaKoy(ad, b);
        vekil.Mod = "indirmeyi-kes"; vekil.KesBayt = 256 * 1024;
        bool ok = Al();
        vekil.Mod = "normal";
        Kontrol(!ok && !File.Exists(Path.Combine(iJobs, ad)), "yarim dosya yaziciya gidecek yere (jobs) BIRAKILMADI", string.Join(" | ", Jobs()));
        Kontrol(Directory.GetFiles(iJobs, "*.tmp").Length == 0, "yarim gecici dosya (.tmp) temizlendi", string.Join(" | ", Jobs()));
        Kontrol(KuyrukSayisi() == 1, "is sunucuda kuyrukta KALDI (onay gitmedi)", KuyrukSayisi().ToString());
        string g = IstemciGunlugu();
        Kontrol(g.Contains("IS INDIRILEMEDI") && g.Contains("AKTARIM YARIDA KESILDI") && g.Contains("yeniden indirilecek"),
                "gunlukte: 'IS INDIRILEMEDI ... AKTARIM YARIDA KESILDI ... yeniden indirilecek' (eskiden HIC iz kalmiyordu)",
                g.Split('\n').LastOrDefault(l => l.Contains("INDIR")));
        ok = Al();
        string y = Path.Combine(iJobs, ad);
        Kontrol(ok && File.Exists(y) && File.ReadAllBytes(y).SequenceEqual(b) && KuyrukSayisi() == 0,
                "baglanti duzelince is BUTUN olarak geldi ve kuyruktan dustu", null);
        JobsTemizle();
    }

    static void OnayYoldaKaybolur()
    {
        Console.WriteLine("--- 4. Onay (ACK) sunucuya giderken kayboluyor");
        var b = Pdf(80 * 1024, 9);
        string ad = "20261012_093000_001_KUL1~Onayi Kaybolan.pdf";
        KuyrugaKoy(ad, b);
        vekil.Mod = "onayi-dusur";
        Al();
        vekil.Mod = "normal";
        Kontrol(File.Exists(Path.Combine(iJobs, ad)) && KuyrukSayisi() == 1, "is indirildi ama onay gitmedi: is sunucuda duruyor", KuyrukSayisi().ToString());
        string g = IstemciGunlugu();
        Kontrol(g.Contains("ONAY GONDERILEMEDI (baglanti)") && !g.Contains("ONAY REDDEDILDI"),
                "gunlukte 'ONAY GONDERILEMEDI (baglanti)' - 'REDDEDILDI' denmiyor (sunucu reddetmedi, yanit gelmedi)",
                g.Split('\n').LastOrDefault(l => l.Contains("ONAY")));
        Al();   // sunucu ayni isi yeniden verir
        var jobs = Jobs();
        Kontrol(jobs.Length == 1 && KuyrukSayisi() == 0,
                "sunucu isi yeniden verdi: istemci YENIDEN INDIRMEDI, yalnizca onayladi -> CIFT BASKI YOK",
                string.Join(" | ", jobs) + " / kuyruk " + KuyrukSayisi());
        JobsTemizle();
    }

    static void IkiAjanAyniAnda()
    {
        Console.WriteLine("--- 5. Ayni makinede iki ajan ayni anda yokluyor (20 is)");
        var icerik = new Dictionary<string, byte[]>();
        for (int i = 0; i < 20; i++)
        {
            string ad = "20261012_094000_" + i.ToString("000") + "_KUL1~Es Zamanli " + i + ".pdf";
            icerik[ad] = Pdf(120 * 1024, 100 + i); KuyrugaKoy(ad, icerik[ad]);
        }
        int hata = 0;
        ThreadStart ajan = delegate { try { for (int k = 0; k < 60; k++) { if (!Al()) { if (KuyrukSayisi() == 0) break; } } } catch { Interlocked.Increment(ref hata); } };
        var t1 = new Thread(ajan); var t2 = new Thread(ajan);
        t1.Start(); t2.Start(); t1.Join(); t2.Join();
        bool butun = icerik.All(kv => File.Exists(Path.Combine(iJobs, kv.Key)) && File.ReadAllBytes(Path.Combine(iJobs, kv.Key)).SequenceEqual(kv.Value));
        var jobs = Jobs();
        Kontrol(hata == 0 && butun && jobs.Length == 20 && KuyrukSayisi() == 0,
                "20 isin hepsi BIR kez ve butun geldi; bozuk/fazla dosya yok; kuyruk bos",
                "jobs " + jobs.Length + " | kuyruk " + KuyrukSayisi() + " | hata " + hata + " | " + string.Join(",", jobs.Where(j => j.EndsWith(".tmp")).ToArray()));
        JobsTemizle();
    }

    static void YanlisSifre()
    {
        Console.WriteLine("--- 6. Yanlis istemci sifresi");
        KuyrugaKoy("20261012_095000_001_KUL1~Sifre Testi.pdf", Pdf(10 * 1024, 11));
        bool ok = Al(null, "YANLIS-ANAHTAR");
        string g = IstemciGunlugu();
        Kontrol(!ok && KuyrukSayisi() == 1 && Jobs().Length == 0, "is VERILMEDI, sunucuda kaldi", null);
        Kontrol(g.Contains("ISTEMCI SIFRESI REDDEDILDI (403)") && g.Contains("ClientKey"),
                "gunlukte sebep ve cozum: 'ISTEMCI SIFRESI REDDEDILDI (403) ... ClientKey'", g.Split('\n').LastOrDefault(l => l.Contains("403")));
        Kontrol(SunucuGunlugu().Contains("hatali istemci sifresi"), "sunucu gunlugunde de yaziyor", null);
        Al();   // dogru anahtarla
        Kontrol(KuyrukSayisi() == 0, "dogru sifreyle is alindi", null);
        JobsTemizle();
    }

    static void SunucuKapali()
    {
        Console.WriteLine("--- 7. Sunucu kapali (baglanti reddediliyor)");
        int bos;
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); bos = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool ok = Al("http://localhost:" + bos);
        long ms = sw.ElapsedMilliseconds;
        string g = IstemciGunlugu();
        Kontrol(!ok && ms < 5000, "hizla vazgecildi (" + ms + " ms)", null);
        Kontrol(g.Contains("SUNUCUYA BAGLANILAMADI"), "gunlukte 'SUNUCUYA BAGLANILAMADI: sunucu kapali, panel calismiyor ya da guvenlik duvari...'",
                g.Split('\n').LastOrDefault(l2 => l2.Contains(bos.ToString())));
    }

    static void GuvenlikDuvariSessiz()
    {
        Console.WriteLine("--- 8. Guvenlik duvari paketi SESSIZCE dusuruyor (yanitsiz adres)");
        string kara = "http://10.255.255.1:8360";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool y1 = (bool)yoklanmali.Invoke(null, new object[] { kara });
        long ms1 = sw.ElapsedMilliseconds; sw.Restart();
        bool y2 = (bool)yoklanmali.Invoke(null, new object[] { kara });
        long ms2 = sw.ElapsedMilliseconds;
        Kontrol(!y1 && ms1 < 3500, "ilk denemede 2 sn'lik port denetimiyle elendi (" + ms1 + " ms; eskiden HTTP 20-60 sn beklerdi)", null);
        Kontrol(!y2 && ms2 < 200, "ikinci turda HIC beklemeden atlandi (" + ms2 + " ms) - gercek sunucu gecikmez", null);
        Kontrol(IstemciGunlugu().Contains("SUNUCU ERISILEMIYOR: " + kara), "gunlukte 'SUNUCU ERISILEMIYOR ... sonra yeniden denenecek'", null);
        Kontrol((bool)yoklanmali.Invoke(null, new object[] { Url }), "calisan sunucu etkilenmedi", null);
    }

    static void ZehirliIsKarantina()
    {
        Console.WriteLine("--- 9. Istemci isi diske yazamiyor (zehirli is) -> karantina, arkadaki is akar");
        var saat = DateTime.Now;
        Kuyruk.Simdi = delegate { return saat; };
        string zehir = "20261012_096000_001_KUL1~Yazilamayan.pdf", saglam = "20261012_096001_002_KUL1~Arkadaki.pdf";
        KuyrugaKoy(zehir, Pdf(20 * 1024, 21));
        KuyrugaKoy(saglam, Pdf(20 * 1024, 22));
        // Yalnizca BU isin adiyla klasor olusturulur: istemci o adla dosya yazamaz (ad bir klasore ait)
        Directory.CreateDirectory(Path.Combine(iJobs, zehir));
        for (int i = 0; i < 9; i++) { Al(); saat = saat.AddSeconds(30); }   // 4,5 dk boyunca hep ayni is
        bool karantinada = File.Exists(Path.Combine(Path.Combine(Path.Combine(sKuyruk, Kuyruk.Sanitize(makine)), "_sorunlu"), zehir + ".gz"));
        Al();
        Kontrol(karantinada, "8+ deneme ve 3+ dk sonra zehirli is KARANTINAYA alindi (silinmedi)", null);
        Kontrol(File.Exists(Path.Combine(iJobs, saglam)) && KuyrukSayisi() == 0, "ARKADAKI is beklemeden teslim edildi - kuyruk tikanmadi", string.Join(" | ", Jobs()));
        string g = IstemciGunlugu();
        Kontrol(g.Contains("IS INDIRILEMEDI") && g.Contains(zehir), "istemci gunlugunde her basarisizligin sebebi var", null);
        Kontrol(SunucuGunlugu().Contains("kenara alindi"), "sunucu gunlugunde karantina kaydi var", null);
        Kuyruk.Simdi = delegate { return DateTime.Now; };
        Directory.Delete(Path.Combine(iJobs, zehir));
        JobsTemizle();
    }

    // ---------------------------------------------------------------- son testler
    static object Cagir(Type t, string ad, params object[] a)
    {
        var m = t.GetMethod(ad, OZEL);
        if (m == null) throw new Exception(t.Name + "." + ad + " yok");
        try { return m.Invoke(null, a); } catch (TargetInvocationException ex) { throw ex.InnerException; }
    }

    static Dictionary<string, string[]> Basilanlar()
    {
        return (Dictionary<string, string[]>)Cagir(typeof(Dashboard), "LoadPrinted");
    }

    static int Satir(string metin, string aranan)
    {
        int n = 0, i = 0;
        while ((i = metin.IndexOf(aranan, i, StringComparison.Ordinal)) >= 0) { n++; i += aranan.Length; }
        return n;
    }

    static void BasildiBildirimi()
    {
        Console.WriteLine("--- 11. 'Basildi' bildirimi uctan uca (istemci -> sunucu -> panel)");
        Ayarla(typeof(ClientAgent), "printedCsv", Path.Combine(kok, "istemci\\stats\\printed.csv"));
        string ad = "20261015_090000_001_KUL1~Şirket İçi Özet.pdf";
        Cagir(typeof(ClientAgent), "RecordPrinted", ad, makine + " \\ Yazıcı Ğ-1", "OK", null);
        string[] kayit;
        bool var = Basilanlar().TryGetValue(ad, out kayit);
        Kontrol(var && kayit[3] == makine + " \\ Yazıcı Ğ-1", "panel isi 'Basildi' goruyor; Turkce belge ve yazici adi bozulmadi",
                var ? string.Join(" | ", kayit) : "panelde yok | istemci: " + IstemciGunlugu().Split('\n').LastOrDefault(x => x.Contains("BILDIRIM"))
                    + " | sunucu: " + SunucuGunlugu().Split('\n').LastOrDefault(x => x.Contains("printed") || x.Contains("Ingest") || x.Contains("hatasi"))
                    + " | panelin gordugu: " + string.Join(" ; ", Basilanlar().Keys.ToArray()) + " | Db.Err: " + Db.Err);
    }

    static void BildirimBekletme()
    {
        Console.WriteLine("--- 12. Sunucu kapaliyken 'basildi' bildirimi kaybolmuyor");
        int bos; var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); bos = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        IniYaz("testkey", "localhost:" + bos);
        string ad = "20261015_091000_001_KUL1~Bekleyen Bildirim.pdf";
        Cagir(typeof(ClientAgent), "RecordPrinted", ad, makine + " \\ HP", "OK", null);
        string bekleyen = Path.Combine(kok, "istemci\\stats\\gonderilemeyen-bildirimler.csv");
        Kontrol(File.Exists(bekleyen) && File.ReadAllText(bekleyen).Contains(ad) && !Basilanlar().ContainsKey(ad),
                "sunucu kapali: bildirim kalici dosyada bekliyor (eskiden kayboluyordu)", null);
        IniYaz("testkey", "localhost:" + vekil.Port);
        Cagir(typeof(ClientAgent), "BekleyenBildirimleriGonder", Url, "testkey", true);
        Kontrol(Basilanlar().ContainsKey(ad) && !File.Exists(bekleyen), "sunucu gelince gonderildi, bekleme dosyasi temizlendi", null);
        Kontrol(IstemciGunlugu().Contains("BEKLEYEN BILDIRIMLER GONDERILDI"), "gunlukte gonderim kaydi", null);
    }

    static string Post(string yol)
    {
        try { using (var wc = new WebClient()) return wc.UploadString("http://localhost:" + sunucuPort + yol, "POST", ""); }
        catch (WebException ex) { var r = ex.Response as HttpWebResponse; return r != null ? "HTTP " + (int)r.StatusCode : ex.Status.ToString(); }
    }

    static void KalpAtisiVeAdDegisimi()
    {
        Console.WriteLine("--- 13. Kalp atisi ve bilgisayar ADI DEGISIKLIGI (HTTP uzerinden)");
        var defter = new KimlikDefteri(Path.Combine(kok, "sunucu\\stats\\kimlikler.csv"));
        defter.Bekleme = TimeSpan.FromSeconds(2);
        Ayarla(typeof(Dashboard), "kimlikDefteri", defter);
        Post("/api/heartbeat?machine=MUHASEBE-ESKI&key=k1&iid=AAAA1111");
        Kuyruk.OnbellegiTemizle();
        Kontrol(Kuyruk.Cevrimici("MUHASEBE-ESKI"), "kalp atisindan sonra makine cevrimici", null);
        KuyrugaKoy("20261015_092000_001_ayse~Eski Adla Bekleyen.pdf", Pdf(5 * 1024, 31), "MUHASEBE-ESKI");
        KuyrugaKoy("20261015_092001_002_ali~Eski Adla Bekleyen 2.pdf", Pdf(5 * 1024, 32), "MUHASEBE-ESKI");
        Post("/api/heartbeat?machine=MUHASEBE-YENI&key=k1&iid=AAAA1111");   // ayni kurulum, yeni ad
        Thread.Sleep(2300);
        Post("/api/heartbeat?machine=MUHASEBE-YENI&key=k1&iid=AAAA1111");
        string yeniQ = Path.Combine(sKuyruk, "MUHASEBE-YENI");
        int tasinan = Directory.Exists(yeniQ) ? Directory.GetFiles(yeniQ, "*.gz").Length : 0;
        int kalan = Directory.GetFiles(Path.Combine(sKuyruk, "MUHASEBE-ESKI"), "*.gz").Length;
        Kontrol(tasinan == 2 && kalan == 0, "eski adla bekleyen 2 is yeni ada TASINDI", "yeni " + tasinan + " / eski " + kalan);
        Kontrol(SunucuGunlugu().Contains("BILGISAYAR ADI DEGISTI: 'MUHASEBE-ESKI' -> 'MUHASEBE-YENI'"), "sunucu gunlugunde ad degisikligi", null);
    }

    static void CiftOnay()
    {
        Console.WriteLine("--- 14. Ayni is iki kez onaylaniyor (iki ajan ayni isi indirdi)");
        KuyrugaKoy("20261015_093000_001_KUL1~Cift Onay A.pdf", Pdf(5 * 1024, 41));
        KuyrugaKoy("20261015_093001_002_KUL1~Cift Onay B.pdf", Pdf(5 * 1024, 42));
        string id;
        using (var wc = new WebClient())
        {
            wc.DownloadData("http://localhost:" + sunucuPort + "/api/jobs?machine=" + Uri.EscapeDataString(makine) + "&key=testkey");
            id = wc.ResponseHeaders["X-Job-Id"];
        }
        string yol = "/api/jobs/done?machine=" + Uri.EscapeDataString(makine) + "&key=testkey&id=" + id;
        string r1 = Post(yol), r2 = Post(yol);
        Kontrol(r1 == "OK", "ilk onay kabul", r1);
        Kontrol(r2 == "OK", "IKINCI onay da kabul (is zaten dusuruldu) - istemciye yanlis 'ONAY REDDEDILDI (500)' gitmiyor", r2);
        Kontrol(KuyrukSayisi() == 1, "diger is yerinde duruyor", KuyrukSayisi().ToString());
        while (Al()) { }
        JobsTemizle();
    }

    static void IkiSunucuGunlukSismesi()
    {
        Console.WriteLine("--- 15. Iki sunucu SIRAYLA hata veriyor: gunluk sisiyor mu?");
        string a = Url, b = "http://localhost:" + sunucuPort;   // ayni sunucu, iki farkli adres
        int once = Satir(IstemciGunlugu(), "IS ALINAMADI");
        for (int i = 0; i < 20; i++) { Al(a, "YANLIS"); Al(b, "YANLIS"); }   // 40 basarisiz yoklama (~2 dk'lik gercek yoklama)
        int eklenen = Satir(IstemciGunlugu(), "IS ALINAMADI") - once;
        string hataKaydi = File.ReadAllText(Path.Combine(Path.GetDirectoryName(iLog), "hatalar.log"));
        Kontrol(Satir(hataKaydi, "IS ALINAMADI") >= 40, "hatalar.log HER denemeyi yazdi (40 deneme, kesintisiz)", Satir(hataKaydi, "IS ALINAMADI").ToString());
        Kontrol(hataKaydi.Contains("System.Net.WebException") && hataKaydi.Contains("HTTP 403") && hataKaydi.Contains("YER: "), "kayitta hata turu, HTTP kodu ve kod yeri var", null);
        Kontrol(!hataKaydi.Contains("key=YANLIS") && !hataKaydi.Contains("key=testkey"), "hata kaydinda istemci sifresi GORUNMUYOR", null);
        Kontrol(eklenen <= 4, "40 basarisiz yoklamada en fazla 4 satir (sunucu basina ilk hata); eskiden her yoklama yaziliyordu",
                eklenen + " satir eklendi");
    }

    static void YanlisSifreVeVekil()
    {
        Console.WriteLine("--- 16. Yanlis sifre + Windows vekil ayari tanimli");
        var eskiBul = Ortak.VekilBul;
        Ortak.VekilBul = delegate(Uri u) { return new Uri("http://vekil.firma.local:8080/"); };
        Ortak.DogrudanBaglan = false;
        int once = Satir(IstemciGunlugu(), "BAGLANTI YOLU DEGISTI");
        for (int i = 0; i < 6; i++) Al(null, "YANLIS");
        int degisim = Satir(IstemciGunlugu(), "BAGLANTI YOLU DEGISTI") - once;
        Kontrol(degisim == 0 && !Ortak.DogrudanBaglan,
                "Print360'in kendi 403'u (sifre reddi) baglanti yolunu DEGISTIRMIYOR (vekil sorunu degil)", degisim + " degisim");
        Ortak.VekilBul = eskiBul; Ortak.DogrudanBaglan = false;
    }

    // REGRESYON: basilan isin dosyasi 'done'a tasinamazsa (antivirus kilidi) is
    // 2 sn sonra YENIDEN BASILIYORDU. Artik "islendi" olarak hatirlanir.
    static void IslenmisIsTekrarBasilmaz()
    {
        Console.WriteLine("--- 20. Islenen is dosyasi kilitli: is tekrar basilmaz");
        var C = typeof(ClientAgent);
        string ad = "20261130_101010_000_test~kilitli-fatura.pdf";
        string f = Path.Combine(iJobs, ad), d = Path.Combine(iDone, ad);
        File.WriteAllText(f, "%PDF-1.4 kilitli is %%EOF");
        using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            bool k = (bool)Cagir(C, "IsiKaldir", f, d);
            Kontrol(!k && File.Exists(f), "kilitliyken kaldirilamadigi dogru raporlandi (istisna yok)");
            Kontrol(Cagir(C, "IslenmisHedefi", f) as string == d, "dosya 'islendi' olarak hatirlaniyor");
        }
        string once = File.Exists(iLog) ? File.ReadAllText(iLog) : "";
        Cagir(C, "PrintJob", f);   // ana dongunun sonraki turu
        string sonra = File.Exists(iLog) ? File.ReadAllText(iLog) : "";
        string yeni = sonra.Length >= once.Length ? sonra.Substring(once.Length) : sonra;
        Kontrol(yeni.IndexOf("Yazdiriliyor: " + ad, StringComparison.Ordinal) < 0, "is YENIDEN BASILMADI", yeni);
        Kontrol(!File.Exists(f) && File.Exists(d), "kilit kalkinca dosya done klasorune tasindi");
        Kontrol(Cagir(C, "IslenmisHedefi", f) == null, "hatirlatma temizlendi");

        File.WriteAllText(f, "%PDF-1.4 ilk %%EOF");
        using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read)) Cagir(C, "IsiKaldir", f, d);
        File.WriteAllText(f, "%PDF-1.4 ayni adla yeni ve daha uzun bir is %%EOF");
        Kontrol(Cagir(C, "IslenmisHedefi", f) == null, "ayni adla yeni icerik yeni is sayilir (atlanmaz)");
        try { File.Delete(f); } catch { }
    }

    // REGRESYON: istemci birden fazla sunucudan is aliyorsa "basildi" bildirimi HEP
    // ilk sunucuya gidiyordu; ikinci sunucunun isi orada "Teslim edildi" kaliyordu.
    static void BildirimDogruSunucuya()
    {
        Console.WriteLine("--- 21. 'Basildi' bildirimi isin GELDIGI sunucuya gider");
        var C = typeof(ClientAgent);
        string bekleyen = Path.Combine(kok, "istemci\\stats\\gonderilemeyen-bildirimler.csv");
        try { File.Delete(bekleyen); } catch { }
        IniYaz("testkey", "localhost:" + vekil.Port);   // ayardaki ILK sunucu: calisan test sunucusu
        int bos; var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); bos = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        string ikinci = "http://localhost:" + bos;       // isi veren IKINCI sunucu (su an kapali)
        string ad = "20261203_101500_001_KUL2~Ikinci Sunucunun Isi.pdf";
        Cagir(C, "IsKaynagiHatirla", ad, ikinci);
        Cagir(C, "RecordPrinted", ad, makine + " \\ HP", "OK", null);
        Kontrol(!Basilanlar().ContainsKey(ad), "bildirim ilk sunucuya GITMEDI (eskiden yanlis sunucuya gidiyordu)");
        string icerik = File.Exists(bekleyen) ? File.ReadAllText(bekleyen) : "";
        Kontrol(icerik.StartsWith(ikinci + "\t") && icerik.Contains(ad), "kendi sunucusu icin hedefiyle bekletiliyor", icerik);
        Cagir(C, "BekleyenBildirimleriGonder", Url, "testkey", true);
        Kontrol(!Basilanlar().ContainsKey(ad) && File.Exists(bekleyen) && File.ReadAllText(bekleyen).Contains(ad),
                "baska sunucuya ulasilinca bu bildirim dosyada kaliyor");

        string ad2 = "20261203_101600_001_KUL2~Ilk Sunucunun Isi.pdf";
        File.AppendAllText(bekleyen, Url + "\t\"" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\",\"" + makine + "\",\"" + ad2 + "\",\"HP\",\"OK\"\r\n");
        Cagir(C, "BekleyenBildirimleriGonder", Url, "testkey", false);
        Kontrol(Basilanlar().ContainsKey(ad2), "hedefi bu sunucu olan bildirim gonderildi");
        string kalan = File.Exists(bekleyen) ? File.ReadAllText(bekleyen) : "";
        Kontrol(kalan.Contains(ad) && !kalan.Contains(ad2), "gonderilen cikarildi, diger sunucununki kaldi", kalan);

        string ad3 = "20261203_101700_001_KUL2~Kaynagi Bilinmeyen.pdf";
        Cagir(C, "RecordPrinted", ad3, makine + " \\ HP", "OK", null);
        Kontrol(Basilanlar().ContainsKey(ad3), "kaynagi bilinmeyen is eskisi gibi ayardaki sunucuya gider");
        try { File.Delete(bekleyen); } catch { }
    }

    // REGRESYON: sunucu 10.000 karakteri asan bildirim govdesini sessizce atip "OK"
    // diyordu (istemci bildirimi silip kaybediyordu); ayni HATA bildirimi yeniden
    // gelince panele her seferinde yeni uyari dusuyordu.
    static void BildirimKabulu()
    {
        Console.WriteLine("--- 22. Sunucu 'basildi' bildirimlerini kaybetmez, uyariyi tekrarlamaz");
        string url = "http://localhost:" + sunucuPort + "/api/printed?machine=" + Uri.EscapeDataString(makine) + "&key=testkey";
        var sb = new StringBuilder();
        string son = null;
        for (int i = 0; sb.Length < 12000; i++)
        {
            son = "20261207_0900_" + i.ToString("000") + "_KUL3~Uzun Liste Belgesi " + i + ".pdf";
            sb.Append("\"" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\",\"" + makine + "\",\"" + son + "\",\"HP\",\"OK\"\r\n");
        }
        string yanit;
        try { using (var wc = new WebClient()) { wc.Encoding = Encoding.UTF8; yanit = wc.UploadString(url, "POST", sb.ToString()); } }
        catch (WebException ex) { var r = ex.Response as HttpWebResponse; yanit = r != null ? "HTTP " + (int)r.StatusCode : ex.Status.ToString(); }
        Kontrol(yanit == "OK" && Basilanlar().ContainsKey(son), "12.000 karakterlik bildirim govdesi islendi (eskiden atilip 'OK' deniyordu)", yanit);

        string ad = "20261207_091500_001_KUL3~Basilamayan Belge.pdf";
        string satir = "\"" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\",\"" + makine + "\",\"" + ad + "\",\"HP\",\"HATA: kagit bitti\"\r\n";
        for (int i = 0; i < 3; i++)
            using (var wc = new WebClient()) { wc.Encoding = Encoding.UTF8; wc.UploadString(url, "POST", satir); }
        int uyari = Db.UyarilariOku(500).Count(u => string.Join("|", u).Contains(ad));
        Kontrol(uyari == 1, "ayni HATA bildirimi 3 kez geldi: panelde BIR uyari", uyari + " uyari");

        // REGRESYON: 9000 karakteri asan TEK bekleyen bildirim bos govdeyle gonderilip dosyadan
        // siliniyordu (kayboluyordu). Uzun hata metni MSSQL'de (Durum NVARCHAR(200)) kaydi da dusururdu.
        string bekleyen = Path.Combine(kok, "istemci\\stats\\gonderilemeyen-bildirimler.csv");
        try { File.Delete(bekleyen); } catch { }
        string ad4 = "20261230_100000_001_KUL3~Cok Uzun Hata.pdf";
        File.WriteAllText(bekleyen, Url + "\t\"" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\",\"" + makine + "\",\"" + ad4
            + "\",\"HP\",\"HATA: " + new string('x', 9500) + "\"\r\n");
        Cagir(typeof(ClientAgent), "BekleyenBildirimleriGonder", Url, "testkey", true);
        object k4 = Db.Scalar("SELECT COUNT(*) FROM Printed WHERE Dosya=@f", "@f", ad4);
        bool geldi = k4 != null && Convert.ToInt32(k4) == 1;
        Kontrol(geldi && !File.Exists(bekleyen), "9000 karakteri asan bildirim GONDERILDI (eskiden bos govdeyle gidip kayboluyordu)",
                geldi + " | dosya " + (File.Exists(bekleyen) ? "duruyor" : "yok"));
        object durumBoy = Db.Scalar("SELECT MAX(LENGTH(Durum)) FROM Printed WHERE Dosya=@f", "@f", ad4);
        Kontrol(durumBoy != null && durumBoy != DBNull.Value && Convert.ToInt32(durumBoy) == 200, "uzun durum metni 200 karaktere kirpilip kaydedildi", Convert.ToString(durumBoy));
        object uyariBoy = Db.Scalar("SELECT MAX(LENGTH(Mesaj)) FROM Alerts WHERE Mesaj LIKE @m", "@m", "%" + ad4 + "%");
        Kontrol(uyariBoy != null && uyariBoy != DBNull.Value && Convert.ToInt32(uyariBoy) <= 500, "uyari veritabanina 500 karakter sinirinda yazildi", Convert.ToString(uyariBoy));
    }

    static string Sayfa(string yol, string govde = null)
    {
        using (var wc = new WebClient())
        {
            wc.Encoding = Encoding.UTF8; wc.Proxy = null;
            string u = "http://localhost:" + sunucuPort + yol;
            if (govde == null) return wc.DownloadString(u);
            wc.Headers[HttpRequestHeader.ContentType] = "application/x-www-form-urlencoded";
            return wc.UploadString(u, "POST", govde);
        }
    }

    static void IsEkle(string gun, string kul, string belge, string dosya, int kb)
    {
        Db.Exec("INSERT INTO Jobs(Tarih,Kullanici,Makine,Belge,Sayfa,Dosya,Kagit,KB,Durum) VALUES(@t,@u,@m,@b,1,@f,'A4',@kb,'OK')",
            "@t", gun + " 10:00:00", "@u", kul, "@m", "OFIS-PC", "@b", belge, "@f", dosya, "@kb", kb);
    }

    static void PanelSayfalari()
    {
        Console.WriteLine("--- 23. Panel sayfalari: formlar silinmez, arama/rapor/disa aktarim dogru");
        const string YENILE = "http-equiv='refresh'";
        Kontrol(!Sayfa("/yetki").Contains(YENILE) && !Sayfa("/veritabani").Contains(YENILE) && !Sayfa("/tani").Contains(YENILE),
                "form/rapor sayfalari 15 sn'de bir YENILENMEZ (kaydedilmemis girisler siliniyordu)", null);
        Kontrol(Sayfa("/").Contains(YENILE), "genel bakis otomatik yenilenmeye devam ediyor", null);
        Kontrol(!Sayfa("/veritabani").Contains("CSV/dosya modundas"), "SQLite kullanilirken 'CSV modundasiniz' uyarisi yok", null);

        // Listede baska hicbir kaydi olmayan (AD'ye ulasilamiyor, hic yazdirmamis) engelli kisi
        Db.Exec("INSERT INTO Rules(Tip,Ad,Engel,Kota) VALUES('user','hic.yazdirmayan',1,0)");
        Db.Exec("INSERT INTO Rules(Tip,Ad,Engel,Kota) VALUES('machine','DEPO-PC',1,0)");
        string y = Sayfa("/yetki");
        Kontrol(y.Contains("name='b_u_hic.yazdirmayan' value='1' checked") && y.Contains("name='b_m_DEPO-PC' value='1' checked"),
                "kayitli kurallar formda gorunur (gorunmeyen kural kaydetmede siliniyordu)", null);
        Db.Exec("DELETE FROM Rules");

        string eski = DateTime.Today.AddDays(-200).ToString("yyyy-MM-dd"), gecen = DateTime.Today.AddDays(-100).ToString("yyyy-MM-dd");
        IsEkle(eski, "ayse", "ŞUBE FİŞİ", "t23_1.pdf", 1536);
        IsEkle(gecen, "ayse", "basilamayan", "t23_2.pdf", 10);
        Func<string, bool> Bulur = q => Sayfa("/isler?q=" + Uri.EscapeDataString(q)).Contains("t23_1.pdf");
        Kontrol(Bulur("ŞUBE"), "Turkce harfli arama calisiyor", null);
        Kontrol(Bulur("şube fişi"), "arama i/İ ve ş/Ş farkini gozetmez", null);
        Kontrol(!Bulur("olmayan belge"), "eslesmeyen arama bos doner", null);

        string aralik = "/periyot?from=&to=" + DateTime.Today.AddDays(-150).ToString("yyyy-MM-dd");
        string per = Sayfa(aralik);
        string gun = DateTime.Today.AddDays(-200).ToString("dd.MM ddd", new System.Globalization.CultureInfo("tr-TR"));
        string gun2 = DateTime.Today.AddDays(-100).ToString("dd.MM ddd", new System.Globalization.CultureInfo("tr-TR"));
        Kontrol(per.Contains(gun) && !per.Contains(gun2), "yalniz bitis tarihi verilince uygulaniyor (yok sayiliyordu)", null);
        string csvP = Sayfa("/export" + aralik.Replace("/periyot", "/periyot.csv"));
        Kontrol(csvP.Contains(eski) && !csvP.Contains(gecen), "Excel ciktisi sayfayla ayni araligi verir", csvP);

        Db.Exec("INSERT INTO Printed(Tarih,Makine,Dosya,Yazici,Durum) VALUES(GETDATE(),'OFIS-PC','t23_2.pdf','HP','HATA: kagit bitti')");
        string satir = Sayfa("/export/isler.csv").Split('\n').FirstOrDefault(l => l.Contains("basilamayan")) ?? "";
        Kontrol(satir.Contains("Basilamadi") && !satir.Contains("Teslim edildi"), "Excel'de basilamayan is 'Teslim edildi' gorunmez", satir);
        string kulSatir = Sayfa("/export/kullanicilar.csv").Split('\n').FirstOrDefault(l => l.StartsWith("ayse;")) ?? "";
        Kontrol(kulSatir.Contains(";1,5;"), "Excel'de MB ondalik virgulle (1.5 tarih oluyordu)", kulSatir);
        Db.Exec("DELETE FROM Jobs WHERE Dosya IN('t23_1.pdf','t23_2.pdf')");

        Db.Alert("Test", "okunmamis uyari");
        Sayfa("/uyarilar/okundu");
        Kontrol(Convert.ToInt32(Db.Scalar("SELECT COUNT(*) FROM Alerts WHERE Okundu=0")) > 0, "baglantiya tiklamak (GET) uyarilari okundu yapmaz", null);
        Sayfa("/uyarilar/okundu", "");
        Kontrol(Convert.ToInt32(Db.Scalar("SELECT COUNT(*) FROM Alerts WHERE Okundu=0")) == 0, "dugme (POST) okundu yapar", null);

        Kontrol(typeof(Dashboard).GetMethod("IcerikAdi", OZEL) != null
                && (string)Cagir(typeof(Dashboard), "IcerikAdi", "inline", "a~Şube; 1.pdf") == "inline; filename=\"a~_ube; 1.pdf\"; filename*=UTF-8''a~%C5%9Eube%3B%201.pdf",
                "PDF adi bosluk / ';' / Turkce harfte bozulmaz", null);

        foreach (var pw in new[] { "Ab;12", "x=y;Server=kotu", "'tek\"cift'" })
        {
            var b = new System.Data.SqlClient.SqlConnectionStringBuilder(Db.BaglantiDizesi("SRV", "Print360", "sa", pw, 4));
            Kontrol(b.Password == pw && b.DataSource == "SRV" && b.InitialCatalog == "Print360",
                    "ozel karakterli SQL parolasi baglanti dizesini bozmaz: " + pw, b.ConnectionString);
        }
        // Yetki kurallari tek islemde: yarim kalan kayit onceki kurallari silmez
        Kontrol(Db.KurallariYaz(new List<object[]> { new object[] { "user", "ayse", true, 0 }, new object[] { "user", "mehmet", false, 30 } }),
                "yetki kurallari yazildi", Db.Err);
        bool yarim = Db.KurallariYaz(new List<object[]> { new object[] { "user", "yeni", true, 0 }, new object[] { "user", null, true, 0 } });
        var kalan = Db.Query("SELECT Ad FROM Rules ORDER BY Ad");
        Kontrol(!yarim && kalan != null && kalan.Rows.Count == 2 && Convert.ToString(kalan.Rows[0][0]) == "ayse",
                "kayit yarida hata verirse onceki kurallar AYNEN kalir (bos liste ya da yarim liste yok)",
                yarim + " / " + (kalan == null ? "null" : kalan.Rows.Count.ToString()));
        Db.Exec("DELETE FROM Rules");
        string vk = Path.Combine(kok, "vt-yol");
        Directory.CreateDirectory(vk);
        Kontrol(Db.SqliteYolu(vk) == Path.Combine(vk, "data\\print360.db"), "yeni kurulumda veritabani data\\ altinda", null);
        File.WriteAllText(Path.Combine(vk, "print360.db"), "");
        Kontrol(Db.SqliteYolu(vk) == Path.Combine(vk, "print360.db"), "tasinmamis eski veritabani yerinde kullanilir", null);
        Directory.CreateDirectory(Path.Combine(vk, "data")); File.WriteAllText(Path.Combine(vk, "data\\print360.db"), "");
        Kontrol(Db.SqliteYolu(vk) == Path.Combine(vk, "data\\print360.db"), "tasinmissa data\\ altindaki kullanilir", null);

        var rz = typeof(Dashboard).GetMethod("RaporZamani", OZEL);
        Func<string, string, string, bool> Vakit = (saat, son, simdi) => rz != null && (bool)rz.Invoke(null, new object[] { saat, son, DateTime.Parse(simdi) });
        Kontrol(Vakit("8:00", "2026-12-15", "2026-12-16 08:00:10") && Vakit("08:00", "2026-12-15", "2026-12-16 08:00:10"), "rapor saati '8:00' da kabul edilir (rapor hic gitmiyordu)", null);
        Kontrol(Vakit("08:00", "2026-12-15", "2026-12-16 09:30:00"), "sunucu o dakikada kapaliysa rapor acilista gider", null);
        Kontrol(rz != null && !Vakit("08:00", "2026-12-16", "2026-12-16 09:30:00") && !Vakit("08:00", "2026-12-15", "2026-12-16 07:59:00"), "ayni gun ikinci kez ya da erken gitmez", null);
        Kontrol(rz != null && !Vakit("08:00", "", "2026-12-16 15:00:00"), "yeni ayarlandiysa gunun ortasinda hemen gitmez", null);
    }

    static void Gunlukler()
    {
        Console.WriteLine("--- 10. Hata ayiklama gunlukleri");
        string s = SunucuGunlugu(), i = IstemciGunlugu();
        Kontrol(s.Contains("[AYRINTI] HTTP GET /api/jobs") && s.Contains("[AYRINTI] HTTP POST /api/jobs/done"),
                "sunucu her istegi yazdi (yontem, yol, makine, IP, sonuc, sure)", null);
        Kontrol(i.Contains("[AYRINTI] HTTP GET") && i.Contains("ms"), "istemci her yoklamayi sureyle yazdi", null);
        Kontrol(!s.Contains("testkey") && !i.Contains("key=testkey"), "gunluklerde istemci sifresi GORUNMUYOR", null);
    }

    static int HttpKodu(string yol, string yontem)
    {
        try
        {
            var r = (HttpWebRequest)WebRequest.Create("http://localhost:" + sunucuPort + yol);
            r.Method = yontem; r.Proxy = null; if (yontem == "POST") r.ContentLength = 0;
            using (var y = (HttpWebResponse)r.GetResponse()) return (int)y.StatusCode;
        }
        catch (WebException ex) { var y = ex.Response as HttpWebResponse; return y != null ? (int)y.StatusCode : -1; }
    }

    static void SunucuTaramasi()
    {
        Console.WriteLine("--- 19. Sunucu arama: port taranir, gercek sunucu bulunur, baska servis sunucu sanilmaz");
        var yabanci = new HttpListener();
        var dinle = new TcpListener(IPAddress.Loopback, 0); dinle.Start();
        int bosPort = ((IPEndPoint)dinle.LocalEndpoint).Port; dinle.Stop();
        yabanci.Prefixes.Add("http://localhost:" + bosPort + "/");
        yabanci.Start();
        var t = new Thread(delegate ()
        {
            try
            {
                while (yabanci.IsListening)
                {
                    var c = yabanci.GetContext();
                    var b = Encoding.UTF8.GetBytes("<html>baska bir site</html>");
                    c.Response.OutputStream.Write(b, 0, b.Length); c.Response.Close();
                }
            }
            catch { }
        }) { IsBackground = true };
        t.Start();
        // Standart olmayan port: hizli listede yok, yalnizca port taramasi bulur
        var aralik = Enumerable.Range(Math.Max(1, sunucuPort - 300), 600);
        string bulunan = ClientAgent.HostTara("localhost", aralik);
        Kontrol(bulunan == "http://localhost:" + sunucuPort, "port taramasi sunucuyu farkli portta buldu", bulunan);
        Kontrol(ClientAgent.HostTara("localhost", new[] { bosPort }) == null, "baska servis sunucu sanilmadi", null);
        Kontrol(ClientAgent.HostTara("192.0.2.1", new[] { 8443 }) == null, "yanit vermeyen makine taramayi bozmaz", null);
        Kontrol(ClientAgent.HostTara("localhost", aralik, () => true) == null, "tarama durdurulabilir", null);
        int ilerleme = 0;
        ClientAgent.HostTara("localhost", Enumerable.Range(1, 300), null, n => ilerleme = n);
        Kontrol(ilerleme >= 256, "tam taramada ilerleme raporlanir", ilerleme.ToString());
        var pt = ClientAgent.HizliTara(new List<string> { "localhost", "olmayan-makine.invalid" }, new List<int> { sunucuPort }, null);
        Kontrol(pt.Count == 1 && pt[0] == "http://localhost:" + sunucuPort, "paralel taramada calisan makine bulunur", string.Join(",", pt.ToArray()));

        // Bulunan adres kaydedilir; Print360.ini'ye (salt okunur) dokunulmaz, CertHash ezilemez
        string ini = iIni, kayit = Path.Combine(Path.GetDirectoryName(iIni), "baglanti.ini");
        string iniOnce = File.ReadAllText(ini);
        ClientAgent.BaglantiKaydet("http://localhost:" + sunucuPort);
        var ayar = (Dictionary<string, string>)typeof(ClientAgent).GetMethod("ReadIni", OZEL).Invoke(null, null);
        Kontrol(File.ReadAllText(ini) == iniOnce && File.Exists(kayit), "kayit baglanti.ini'ye yazildi, Print360.ini degismedi", null);
        Kontrol(ayar["Server"] == "localhost:" + sunucuPort && ayar["UseHttps"] == "0" && ayar["Port"] == "", "kaydedilen baglanti ayarlardan okunuyor", ayar["Server"]);
        File.AppendAllText(kayit, "CertHash=SAHTE\r\nClientKey=SAHTE\r\n");
        ayar = (Dictionary<string, string>)typeof(ClientAgent).GetMethod("ReadIni", OZEL).Invoke(null, null);
        Kontrol((!ayar.ContainsKey("CertHash") || ayar["CertHash"] != "SAHTE") && (!ayar.ContainsKey("ClientKey") || ayar["ClientKey"] != "SAHTE"),
                "baglanti.ini sertifika ve sifre ayarini ezemez", null);
        File.Delete(kayit);

        // Yavas yanit veren gercek sunucu (ilk HTTPS 17-27 sn surebilir): 3 sn'de vazgecilmemeli
        var dn = new TcpListener(IPAddress.Loopback, 0); dn.Start();
        int yp = ((IPEndPoint)dn.LocalEndpoint).Port; dn.Stop();
        var yavas = new HttpListener(); yavas.Prefixes.Add("http://localhost:" + yp + "/"); yavas.Start();
        new Thread(delegate ()
        {
            try
            {
                while (yavas.IsListening)
                {
                    var c = yavas.GetContext();
                    Thread.Sleep(4000);
                    var b = Encoding.UTF8.GetBytes("2026.11.05.1000");
                    c.Response.OutputStream.Write(b, 0, b.Length); c.Response.Close();
                }
            }
            catch { }
        }) { IsBackground = true }.Start();
        Kontrol(ClientAgent.HostTara("localhost", new[] { yp }) == "http://localhost:" + yp, "yavas yanit veren sunucu kacirilmaz", null);
        yavas.Close();

        // RDP ucu yalnizca O makinede atlanir
        ClientAgent.rdpUclari.Add("localhost|" + sunucuPort);
        Kontrol(ClientAgent.HostTara("localhost", new[] { sunucuPort }) == null, "bilinen RDP ucuna HTTPS sorulmaz", null);
        ClientAgent.rdpUclari.Clear();
        ClientAgent.rdpUclari.Add("baska-makine|" + sunucuPort);
        Kontrol(ClientAgent.HostTara("localhost", new[] { sunucuPort }) != null, "baska makinenin RDP portu bu makinede sunucuyu engellemez", null);
        ClientAgent.rdpUclari.Clear();

        // Kimliksiz buyuk POST bellegi dolduramaz
        int buyukKod = -1;
        try
        {
            var br = (HttpWebRequest)WebRequest.Create("http://localhost:" + sunucuPort + "/api/printed?machine=BUYUK-PC&key=k9");
            br.Method = "POST"; br.Proxy = null;
            var bv = new byte[2 * 1024 * 1024];
            br.ContentLength = bv.Length;
            using (var st = br.GetRequestStream()) st.Write(bv, 0, bv.Length);
            using (var y = (HttpWebResponse)br.GetResponse()) buyukKod = (int)y.StatusCode;
        }
        catch (WebException ex) { var y = ex.Response as HttpWebResponse; buyukKod = y != null ? (int)y.StatusCode : 413; }
        Kontrol(buyukKod == 413, "2 MB govde reddedilir (413)", buyukKod.ToString());

        // RDP kanali varsayilan olarak kapali: eski isaret dosyasi istemciyi kanal moduna sokamaz
        string vcO = Path.Combine(Path.GetDirectoryName(iIni), "vc-outbox"); Directory.CreateDirectory(vcO);
        File.WriteAllText(Path.Combine(vcO, ".vc-aktif"), "1");
        var vcAcik = typeof(ClientAgent).GetMethod("VcAcik", OZEL);
        var bosCfg = new Dictionary<string, string>();
        Kontrol(!(bool)vcAcik.Invoke(null, new object[] { bosCfg }), "eski kanal isareti varken de istemci HTTPS kullanir (kanal varsayilan kapali)", null);
        typeof(ClientAgent).GetMethod("VcKalintisiniTemizle", OZEL).Invoke(null, null);
        Kontrol(!File.Exists(Path.Combine(vcO, ".vc-aktif")), "eski kanal isareti temizlendi", null);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(iIni), "vc-etkin.txt"), "x"); File.WriteAllText(Path.Combine(vcO, ".vc-aktif"), "1");
        Kontrol((bool)vcAcik.Invoke(null, new object[] { bosCfg }), "bilincli acilinca kanal kullanilir", null);
        File.Delete(Path.Combine(Path.GetDirectoryName(iIni), "vc-etkin.txt")); File.Delete(Path.Combine(vcO, ".vc-aktif"));

        // Kullanicinin kopyaladigi raporlar
        string ir = ClientAgent.HataRaporuMetni();
        Kontrol(ir.Contains("Surum") && ir.Contains(Environment.MachineName) && ir.Contains("Son hatalar"), "istemci raporu surum, makine ve son hatalari iceriyor", ir.Length.ToString());
        Kontrol(ir.Contains("Uzak masaustu (mstsc) cokmeleri"), "istemci raporunda RDP cokme kayitlari bolumu var", null);
        Kontrol(!ir.Contains("key=testkey") && !ir.Contains("key=YANLIS"), "istemci raporunda sifre gorunmuyor", null);
        // "Baglanti var ama neden yazdirmiyor?": sebep ozette duz cumleyle, gunluk satirlarindan ONCE
        string pcsv = (string)typeof(ClientAgent).GetField("printedCsv", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        string pEski = File.Exists(pcsv) ? File.ReadAllText(pcsv) : null;
        Directory.CreateDirectory(Path.GetDirectoryName(pcsv));
        File.AppendAllText(pcsv, "\"" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\",\"" + makine
            + "\",\"20261231_101500_001_KUL4~Teklif Mektubu.pdf\",\"HP Ofis\",\"HATA: kagit sikismasi\"\r\n");
        ClientAgent.WindowsKuyruguOku = y => new List<string[]>();   // test makinesinin gercek kuyrugu karismasin
        string ioz = ClientAgent.HataRaporuMetni();
        // Rapor penceresi: metin ALANDA gosterilir, panoya kendiliginden kopyalanmaz
        var frmTur = typeof(ClientAgent).GetNestedType("HataRaporuFormu", BindingFlags.NonPublic);
        string alanMetni = null, dugmeler = "";
        using (var frm = (System.Windows.Forms.Form)Activator.CreateInstance(frmTur, true))
        {
            frmTur.GetMethod("Yenile").Invoke(frm, null);
            foreach (System.Windows.Forms.Control c in frm.Controls)
            {
                if (c is System.Windows.Forms.TextBox) alanMetni = c.Text;
                foreach (System.Windows.Forms.Control d in c.Controls) if (d is System.Windows.Forms.Button) dugmeler += d.Text + ";";
            }
        }
        Kontrol(alanMetni != null && alanMetni.Contains("SON IS BASILAMADI") && dugmeler.Contains("Panoya kopyala"),
                "istemci rapor penceresi raporu alanda gosteriyor, kopyalama ayri dugmede", dugmeler);

        // Durum penceresi: kopyala dugmeleri var; liste yenilenince SECIM KAYBOLMAZ (eskiden 2 sn'de bir siliniyordu)
        var pencTur = typeof(ClientAgent).GetNestedType("DurumPenceresi", BindingFlags.NonPublic);
        string pencDugme = "";
        using (var penc = (System.Windows.Forms.Form)Activator.CreateInstance(pencTur, true))
        {
            var tara = new Queue<System.Windows.Forms.Control>(); tara.Enqueue(penc);
            while (tara.Count > 0)
            {
                var c = tara.Dequeue();
                foreach (System.Windows.Forms.Control d in c.Controls) tara.Enqueue(d);
                if (c is System.Windows.Forms.Button) pencDugme += c.Text + ";";
            }
        }
        Kontrol(pencDugme.Contains("Günlüğü kopyala;") && pencDugme.Contains("Hataları kopyala;") && pencDugme.Contains("Sınama gönder;") && pencDugme.Contains("1. sıra yap;"),
                "istemci penceresinde kopyala, sinama ve yazici secim dugmeleri var", pencDugme);
        using (var lf = new System.Windows.Forms.Form { ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new System.Drawing.Point(-4000, -4000) })
        using (var lv = new ClientAgent.Liste(new[] { "Yazici", "Durum" }, new[] { 1, 1 }))
        {
            lf.Controls.Add(lv); lf.Show();
            Action<string> dol = d => lv.Doldur(new List<string[]> { new[] { "A", d }, new[] { "B", "Hazir" } }, new List<string> { "iyi", "iyi" }, new List<object> { "A", "B" }, "bos");
            dol("Hazir"); lv.Items[1].Selected = true; dol("Hazir"); bool ayni = lv.SelectedItems.Count == 1;
            dol("Cevrimdisi");
            Kontrol(ayni && lv.SelectedItems.Count == 1 && (string)lv.SelectedItems[0].Tag == "B", "yazici listesi yenilenince secili yazici secili kalir", null);
        }
        using (var kutu = new System.Windows.Forms.TextBox { Multiline = true, Text = "birinci satir\r\nGET /api/jobs?machine=PC&key=gizli123 -> 200" })
        {
            string tum = ClientAgent.KopyalanacakMetin(kutu);
            kutu.Select(0, 7);
            Kontrol(tum.Contains("birinci satir") && tum.Contains("key=***") && !tum.Contains("gizli123")
                    && ClientAgent.KopyalanacakMetin(kutu) == "birinci",
                    "kopyalama: secim yoksa tamami, varsa yalniz secim; sifre maskeli", tum);
        }

        // SAHA: Print360 her isi "basildi" diyordu ama kagit cikmiyordu; is Windows kuyrugunda takiliydi
        var kq = new List<string[]> {
            new[] { @"C:\Print360\done\20261231_103230_312_KUL5~Belgeyi Yazdir.pdf", "Yazdiriliyor", "4" },
            new[] { "Baska Belge", "bekliyor", "30" } };
        Kontrol(ClientAgent.KuyruktakiIs(kq, "20261231_103230_312_KUL5~Belgeyi Yazdir.pdf").Count == 1
                && ClientAgent.KuyruktakiIs(kq, "20261231_103500_000_KUL5~Diger.pdf").Count == 0,
                "Windows kuyrugunda yalniz BU ise ait kayit eslesir (baskasinin isi sayilmaz)", null);
        string km = ClientAgent.KuyrukTakildiMesaji("20261231_103230_312_KUL5~Belgeyi Yazdir.pdf", "Ofis Yazici", kq, 90);
        Kontrol(km.Contains("YAZICIDAN CIKMADI") && km.Contains("Belgeyi Yazdir") && km.Contains("Ofis Yazici") && km.Contains("30 dk"),
                "takilan cikti icin gunluk satiri yaziciyi, kuyrugu ve cozumu soyluyor", km);
        File.AppendAllText(pcsv, "\"" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\",\"" + makine
            + "\",\"20261231_103230_312_KUL5~Belgeyi Yazdir.pdf\",\"" + makine + " \\ Ofis Yazici\",\"OK\"\r\n");
        ClientAgent.WindowsKuyruguOku = y => y == "Ofis Yazici" ? kq : new List<string[]>();
        string oz2 = ClientAgent.NedenOzeti(DateTime.Now);
        ClientAgent.WindowsKuyruguOku = y => new List<string[]>();
        var bagliAlan = typeof(ClientAgent).GetField("sunucuBagli", BindingFlags.NonPublic | BindingFlags.Static);
        object bagliEski = bagliAlan.GetValue(null);
        bagliAlan.SetValue(null, 1);
        string oz3 = ClientAgent.NedenOzeti(DateTime.Now);
        bagliAlan.SetValue(null, bagliEski);
        Kontrol(oz2.Contains("IS WINDOWS'A VERILDI AMA YAZICIDAN CIKMADI: 'Ofis Yazici'") && oz2.Contains("2 is bekliyor, en eskisi 30 dk"),
                "ozet: is Windows kuyrugunda takiliysa SONUC bunu soyluyor", oz2);
        Kontrol(!oz3.Contains("YAZICIDAN CIKMADI") && oz3.Contains("Son is BASILDI"), "kuyruk bosalinca takildi denmiyor", oz3);
        // Yazici sinamasi: her asama ayri kanitlanir (gercek yaziciya basilmaz, sahte motor/kuyruk/sayac)
        int sayac = 5; bool artsin = true; string basilan = null; List<string[]> sq = new List<string[]>();
        ClientAgent.YaziciBilgisiOku = y => y == "Yok Yazici" ? null : new[] { "USB001", "" };
        ClientAgent.SayacOku = y => sayac;
        ClientAgent.SinamaMotoru = (y, f) => { basilan = Encoding.ASCII.GetString(File.ReadAllBytes(f)); if (artsin) sayac++; if (sq != null && sq.Count > 0) sq[0][0] = f; return null; };
        ClientAgent.WindowsKuyruguOku = y => sq;
        Func<string, string> sina = y => { var sb = new StringBuilder(); bool ok = ClientAgent.SinamaYap(y, m => sb.AppendLine(m), 1); return ok + "\r\n" + sb; };
        string s1 = sina("Ofis Yazici (Kopya 1)");
        Kontrol(s1.StartsWith("True") && s1.Contains("[OK] 1/4") && s1.Contains("USB001") && s1.Contains("[OK] 4/4") && !s1.Contains("HATA")
                && basilan.StartsWith("%PDF-1.4") && basilan.Contains("Ofis Yazici \\(Kopya 1\\)"),
                "sinama: calisan yazicida dort asama da OK, sayfada yazici adi var", s1);
        artsin = false; string s2 = sina("Ofis Yazici");
        Kontrol(s2.StartsWith("False") && s2.Contains("4/4 Windows 'basıldı' saymadı"), "sinama: is kuyruktan silinirse 'basildi' DENMEZ", s2);
        sq = new List<string[]> { new[] { "", "Hata", "0" } }; string s3 = sina("Ofis Yazici");
        Kontrol(s3.StartsWith("False") && s3.Contains("3/4 Kuyrukta takıldı") && s3.Contains("durum: Hata"), "sinama: kuyrukta takilan sayfa acikca soylenir", s3);
        sq = null; sayac = -1; string s4 = sina("Ofis Yazici");
        Kontrol(s4.Contains("[?] 3/4") && s4.Contains("[?] 4/4") && !s4.Contains("[OK] 3/4"), "sinama: okunamayan kuyruk/sayac basari SAYILMAZ, dogrulanamadi denir", s4);
        string s5 = sina("Yok Yazici"), s6 = sina("Microsoft Print to PDF");
        Kontrol(s5.StartsWith("False") && s5.Contains("Yazıcı görülmüyor") && s6.StartsWith("False") && s6.Contains("sanal"), "sinama: kurulu olmayan ve sanal yazici reddedilir", s5 + s6);
        Kontrol(ClientAgent.SinamaYorumu("A (Kopya 1)", true, true, "A", new List<string>()).Contains("'1. sıra yap'")
                && ClientAgent.SinamaYorumu("A", false, true, "A", new List<string> { "A (Kopya 1)" }).Contains("'A (Kopya 1)'")
                && ClientAgent.SinamaYorumu("A", true, true, "a", new List<string>()).Contains("zaten bu yazıcıya"),
                "sinama: yanita gore dogru yonlendirme (1. sira / diger kopya)", null);
        Kontrol(ClientAgent.SayacAdi("Ofis (Kopya 1)") == ClientAgent.SayacAdi("ofis [kopya 1]"), "sayac adi parantezli yazici adiyla eslesir", null);

        // KUYRUK IZLEYICI: sonuc tek yerde kesinlesir; yerel kayit, istemci penceresi ve panel ayni seyi gosterir
        var t0 = DateTime.Now.AddMinutes(-10);
        string[] izAd = Enumerable.Range(1, 6).Select(n => "20261231_11000" + n + "_00" + n + "_KUL6~Izleme " + n + ".pdf").ToArray();
        Func<int, string> satirlari = n => { string h = ""; foreach (var ln in File.ReadAllLines(pcsv)) if (ln.Contains(izAd[n - 1])) h += (ln.Contains("\"OK\"") ? "OK" : ln.Contains("HATA") ? "HATA" : "?") + ";"; return h; };
        sq = new List<string[]>(); sayac = 10;
        Action<int, string> kuyrugaKoy = (n, d) => { sq = new List<string[]> { new[] { @"C:\x\" + izAd[n - 1], d, "0", "0" } }; };

        ClientAgent.IzlemeyeAl(izAd[0], "Ofis Yazici", null, 10, t0); kuyrugaKoy(1, "bekliyor");
        ClientAgent.IzlemeTuru(t0.AddSeconds(3));
        string i1a = satirlari(1); string gorunen1 = ClientAgent.IsListesi(50).First(x => x.Dosya == izAd[0]).Durum;
        sq = new List<string[]>(); sayac = 11; ClientAgent.IzlemeTuru(t0.AddSeconds(8));
        Kontrol(i1a == "" && gorunen1 == "Yazdırılıyor" && satirlari(1) == "OK;", "izleyici: is kuyruktayken 'basildi' DENMEZ, cikinca denir", i1a + "|" + gorunen1 + "|" + satirlari(1));

        ClientAgent.IzlemeyeAl(izAd[1], "Ofis Yazici", null, 11, t0); kuyrugaKoy(2, "Hata");
        ClientAgent.IzlemeTuru(t0.AddSeconds(60)); string i2a = satirlari(2);
        ClientAgent.IzlemeTuru(t0.AddSeconds(95)); ClientAgent.IzlemeTuru(t0.AddSeconds(200)); string i2b = satirlari(2);
        var g2 = ClientAgent.GenelDurum(ClientAgent.IsListesi(50).Where(x => x.Dosya == izAd[1]).ToList(), "Ofis Yazici", null, true, "", DateTime.Now);
        // ajan yeniden basladi: izleme diskten surer, yazici duzelince sonuc OK olur
        ClientAgent.IzlemeyiYukle(t0.AddSeconds(210)); int kalanIz = ClientAgent.IzlenenKopya().Count;
        sq = new List<string[]>(); sayac = 12; ClientAgent.IzlemeTuru(t0.AddSeconds(220));
        var son2 = ClientAgent.IsListesi(50).Where(x => x.Dosya == izAd[1]).ToList();
        Kontrol(i2a == "" && i2b == "HATA;" && g2[0] == "hata" && g2[1].Contains("Izleme 2"), "izleyici: takilan is BIR KEZ hata olarak bildirilir, pencerede ilk satirda gorunur", i2a + "|" + i2b + "|" + g2[1]);
        Kontrol(kalanIz == 1 && satirlari(2) == "HATA;OK;" && son2.Count == 1 && son2[0].Durum == "Basıldı", "izleyici: ajan yeniden baslasa da izler; sonradan basilan is 'Basildi'ya doner (tek satir)", kalanIz + "|" + satirlari(2) + "|" + son2.Count);

        ClientAgent.IzlemeyeAl(izAd[2], "Ofis Yazici", null, 12, t0); sq = new List<string[]>();
        ClientAgent.IzlemeTuru(t0.AddSeconds(3)); string i3a = satirlari(3); ClientAgent.IzlemeTuru(t0.AddSeconds(14));
        Kontrol(i3a == "" && satirlari(3) == "HATA;", "izleyici: kuyruktan SILINEN is 'basildi' sayilmaz", i3a + "|" + satirlari(3));

        sayac = 0; ClientAgent.IzlemeyeAl(izAd[3], "Ofis Yazici", null, 0, t0); ClientAgent.IzlemeTuru(t0.AddSeconds(3));
        Kontrol(satirlari(4) == "OK;", "izleyici: sayac tutmayan surucude is haksiz yere 'basilamadi' sayilmaz", satirlari(4));

        // Uzun is: sayfalar ilerledigi surece 90 sn gecse de takilmis sayilmaz
        sayac = 20; ClientAgent.IzlemeyeAl(izAd[4], "Ofis Yazici", null, 20, t0); kuyrugaKoy(5, "Yazdiriliyor");
        for (int sn = 30; sn <= 300; sn += 30) { sq[0][3] = (sn / 10).ToString(); ClientAgent.IzlemeTuru(t0.AddSeconds(sn)); }
        string i5a = satirlari(5); sq[0][1] = "Printed, Retained"; sayac = 21; ClientAgent.IzlemeTuru(t0.AddSeconds(305));
        Kontrol(i5a == "" && satirlari(5) == "OK;", "izleyici: ilerleyen uzun is takildi SANILMAZ; 'belgeleri sakla' acikken de biter", i5a + "|" + satirlari(5));

        // Ayni sonuc SUNUCUDA: takilan is once hata, basilinca Basildi
        Db.Exec("INSERT INTO Jobs(Tarih,Kullanici,Makine,Belge,Sayfa,Dosya,Kagit,KB,Durum) VALUES(GETDATE(),'KUL6','OFIS-PC','Izleme 6',1,@f,'A4',1,'OK')", "@f", izAd[5]);
        ClientAgent.IzlemeyeAl(izAd[5], "Ofis Yazici", "http://localhost:" + sunucuPort, 21, t0); kuyrugaKoy(6, "Hata");
        Func<string> panelDurumu = () => { string h; using (var wc = new WebClient()) { wc.Proxy = null; wc.Encoding = Encoding.UTF8; h = wc.DownloadString("http://localhost:" + sunucuPort + "/isler?q=Izleme%206"); }
            return h.Contains("Bas&#305;ld&#305;") ? "basildi" : h.Contains("Bas&#305;lamad&#305;") ? "basilamadi" : h.Contains("Teslim edildi") ? "teslim" : "?"; };
        ClientAgent.IzlemeTuru(t0.AddSeconds(5)); string p1 = panelDurumu();
        ClientAgent.IzlemeTuru(t0.AddSeconds(100)); string p2 = panelDurumu();
        sq = new List<string[]>(); sayac = 22; ClientAgent.IzlemeTuru(t0.AddSeconds(120)); string p3 = panelDurumu();
        Kontrol(p1 == "teslim" && p2 == "basilamadi" && p3 == "basildi", "SUNUCU PANELI istemciyle ayni sonucu gosterir: teslim -> basilamadi -> basildi", p1 + " -> " + p2 + " -> " + p3);
        Db.Exec("DELETE FROM Jobs WHERE Dosya=@f", "@f", izAd[5]); foreach (var x in izAd) Db.Exec("DELETE FROM Printed WHERE Dosya=@f", "@f", x);
        Kontrol(ClientAgent.IzlenenKopya().Count == 0, "izleyici: sonuclanan isler listeden duser", null);

        Kontrol(ClientAgent.Tr("Sunucuya ulasilamiyor: baglanti YOK | YAZICI cevrimdisi") == "Sunucuya ulaşılamıyor: bağlantı YOK | YAZICI çevrimdışı"
                && ClientAgent.Tr(@"C:\Print360\acik.log is") == @"C:\Print360\acik.log iş", "ekran metni Turkce harflerle gosterilir, dosya yolu degismez", ClientAgent.Tr(@"C:\Print360\acik.log is"));

        string[] kur = { "Ofis Yazici", "Ofis Yazici (Kopya 1)", "Ofis Yazici 2", "Depo (Copy 2)" };
        Kontrol(string.Join("|", ClientAgent.KopyaYazicilar("Ofis Yazici", kur).ToArray()) == "Ofis Yazici (Kopya 1)"
                && string.Join("|", ClientAgent.KopyaYazicilar("Ofis Yazici (Kopya 1)", kur).ToArray()) == "Ofis Yazici"
                && ClientAgent.KopyaYazicilar("Depo", kur).Count == 1 && ClientAgent.KopyaYazicilar("Ofis Yazici 2", kur).Count == 0,
                "ayni yazicinin ikinci kurulumu (Kopya 1) taninir, benzer adli baska yazici karismaz", null);
        if (pEski == null) File.Delete(pcsv); else File.WriteAllText(pcsv, pEski);
        int iSonuc = ioz.IndexOf("SON IS BASILAMADI"), iGunluk = ioz.IndexOf("--- Son gunluk");
        Kontrol(iSonuc >= 0 && ioz.Contains("NEDEN: kagit sikismasi") && ioz.Contains("Teklif Mektubu") && (iGunluk < 0 || iSonuc < iGunluk),
                "istemci raporu basilamayan isin NEDENINI en ustte duz cumleyle veriyor", ioz.Substring(0, Math.Min(ioz.Length, 900)));

        string ad5 = "20261231_102000_001_KUL4~Fatura Taslagi.pdf";
        Db.Exec("INSERT INTO Jobs(Tarih,Kullanici,Makine,Belge,Sayfa,Dosya,Kagit,KB,Durum) VALUES(GETDATE(),'KUL4','OFIS-PC','Fatura Taslagi',1,@f,'A4',1,'OK')", "@f", ad5);
        Db.Exec("INSERT INTO Printed(Tarih,Makine,Dosya,Yazici,Durum) VALUES(GETDATE(),'OFIS-PC',@f,'HP Ofis','HATA: yazici cevrimdisi')", "@f", ad5);
        string sr;
        using (var wc = new WebClient()) { wc.Proxy = null; wc.Encoding = Encoding.UTF8; sr = wc.DownloadString("http://localhost:" + sunucuPort + "/tani/metin"); }
        Db.Exec("DELETE FROM Jobs WHERE Dosya=@f", "@f", ad5); Db.Exec("DELETE FROM Printed WHERE Dosya=@f", "@f", ad5);
        Kontrol(sr.Contains("SURUMLER") && sr.Contains("SON GUNLUK"), "sunucu raporu panelden metin olarak alinir", sr.Length.ToString());
        int sOzet = sr.IndexOf("NEDEN YAZDIRMIYOR"), sSurum = sr.IndexOf("SURUMLER");
        Kontrol(sOzet >= 0 && sOzet < sSurum && sr.Contains("ISTEMCI YAZDIRAMADI (HP Ofis): yazici cevrimdisi") && sr.Contains("Fatura Taslagi"),
                "sunucu raporu en ustte her isin nerede kaldigini ve NEDENINI gosteriyor",
                sOzet >= 0 ? sr.Substring(sOzet, Math.Min(900, sr.Length - sOzet)) : "ozet yok");
        string tp;
        using (var wc = new WebClient()) { wc.Proxy = null; wc.Encoding = Encoding.UTF8; tp = wc.DownloadString("http://localhost:" + sunucuPort + "/tani"); }
        Kontrol(tp.Contains("/tani/metin") && tp.Contains("Sorun raporunu g&ouml;ster") && tp.Contains("id='rm'"), "tani sayfasinda rapor alani ve goster dugmesi var", null);
        int gosterBas = tp.IndexOf("Sorun raporunu g&ouml;ster"), dugmeBas = tp.LastIndexOf("<button", gosterBas);
        Kontrol(dugmeBas >= 0 && !tp.Substring(dugmeBas, gosterBas - dugmeBas).Contains("execCommand"),
                "rapor dugmesi dogrudan panoya KOPYALAMAZ (once alanda gosterilir)", null);

        string yzs;
        using (var wc = new WebClient()) { wc.Proxy = null; wc.Encoding = Encoding.UTF8; yzs = wc.DownloadString("http://localhost:" + sunucuPort + "/yazicilar"); }
        Kontrol(yzs.Contains("Sanal Yaz") && yzs.Contains("Ba&#287;l&#305; Bilgisayar"), "yazicilar sayfasinda sanal yazici bolumu var", null);

        // Sifresiz istemci acigi: kayitli makinenin isi sifresiz alinamaz
        var bosAyar = new Dictionary<string, string>();
        string a1 = ClientAgent.IstemciAnahtari(bosAyar), a2 = ClientAgent.IstemciAnahtari(bosAyar);
        Kontrol(a1.Length == 64 && a1 == a2, "sifresiz kurulumda kuruluma ozel sabit anahtar uretilir", a1);
        Kontrol(ClientAgent.IstemciAnahtari(new Dictionary<string, string> { { "ClientKey", "benim" } }) == "benim", "kurulumda girilen sifre korunur", null);
        const string M = "SIFRESIZ-PC";
        KuyrugaKoy("20261105_100000_001_KUL1~Gizli Belge.pdf", Pdf(5 * 1024, 77), M);
        Kontrol(HttpKodu("/api/heartbeat?machine=" + M + "&key=" + a1, "POST") == 200, "istemci ilk temasta anahtariyla kaydoldu", null);
        Kontrol(HttpKodu("/api/jobs?machine=" + M + "&key=", "GET") == 403, "SIFRESIZ ISTEK BASKASININ ISINI ALAMAZ (403)", null);
        Kontrol(HttpKodu("/api/jobs?machine=" + M + "&key=yanlis", "GET") == 403, "yanlis anahtar da alamaz", null);
        Kontrol(HttpKodu("/api/jobs?machine=" + M + "&key=" + a1, "GET") == 200, "dogru anahtarla is alinir", null);
        Kontrol(HttpKodu("/api/jobs?machine=" + new string('a', 65) + "&key=x", "GET") == 400, "asiri uzun makine adi reddedilir", null);
        Kontrol(ClientAgent.HostTara("olmayan-makine.invalid", new[] { 8443 }) == null, "cozulemeyen ad taramayi bozmaz", null);
        yabanci.Close();
    }

    static void TcpTablosuOkuma()
    {
        Console.WriteLine("--- 18. RDP farkli portta: Windows baglanti tablosu surec bilgisiyle okunuyor");
        var dinle = new TcpListener(IPAddress.Loopback, 0);
        dinle.Start();
        int port = ((IPEndPoint)dinle.LocalEndpoint).Port;
        using (var c = new TcpClient())
        {
            c.Connect(IPAddress.Loopback, port);
            using (var k = dinle.AcceptTcpClient())
            {
                int pid = System.Diagnostics.Process.GetCurrentProcess().Id;
                var t = ClientAgent.TcpTablosu();
                Kontrol(t.Exists(x => x.Ip == "127.0.0.1" && x.Port == port && x.Pid == pid),
                        "kendi baglantimiz adres, port ve surecle bulundu", t.Count + " kayit");
            }
        }
        dinle.Stop();
    }

    static void RdpOturumDegisimi()
    {
        // Etiketle kaydedilmis bozuk yazici sirasi okunurken onarilir, tekrarlar kalkar
        var yazDosya = (string)typeof(ClientAgent).GetProperty("KisiselYaziciDosyasi", OZEL | BindingFlags.Public).GetValue(null, null);
        Directory.CreateDirectory(Path.GetDirectoryName(yazDosya));
        File.WriteAllLines(yazDosya, new[] { "Xerox (Kopya 1)   [3. yedek]", "Xerox (Kopya 1)   [1. SIRA - benim yazicim]", "Xerox (Kopya 1)", "HP" });
        var onarilan = ClientAgent.KisiselYaziciListesi();
        Kontrol(onarilan.Count == 2 && onarilan[0] == "Xerox (Kopya 1)" && onarilan[1] == "HP", "bozuk yazici sirasi onarildi", string.Join(" > ", onarilan.ToArray()));
        File.Delete(yazDosya);
        Console.WriteLine("--- 17. Birden fazla RDP oturumu: acilan / kapanan / sira degisimi");
        List<string> ac, kap;
        var bir = new List<string> { "10.77.0.61" };
        var iki = new List<string> { "10.77.0.61", "10.77.0.70" };
        Kontrol(ClientAgent.RdpDegisimi(bir, iki, out ac, out kap) && ac.Count == 1 && ac[0] == "10.77.0.70" && kap.Count == 0,
                "ikinci sunucuya acilan oturum algilandi (eskiden yalnizca ilk oturum izleniyordu)", string.Join(",", ac));
        Kontrol(!ClientAgent.RdpDegisimi(iki, new List<string> { "10.77.0.70", "10.77.0.61" }, out ac, out kap),
                "baglanti sirasi degisince sahte ACILDI yok", null);
        Kontrol(ClientAgent.RdpDegisimi(iki, new List<string> { "10.77.0.70" }, out ac, out kap) && kap.Count == 1 && kap[0] == "10.77.0.61" && ac.Count == 0,
                "oturumlardan biri kapaninca o oturum KAPANDI olarak algilandi", string.Join(",", kap));
        Kontrol(ClientAgent.RdpDegisimi(bir, new List<string>(), out ac, out kap) && kap.Count == 1,
                "son oturum kapandi", null);
    }
}

// ------------------------------------------------------------------
// ARIZA ENJEKTE EDEN TCP VEKILI (istemci <-> vekil <-> sunucu)
//   normal         : baytlari aynen aktarir
//   indirmeyi-kes  : /api/jobs yanitinda KesBayt'tan sonra baglantiyi koparir
//   onayi-dusur    : POST /api/jobs/done istegini sunucuya iletmeden baglantiyi koparir
// Host basligi sunucu portuna cevrilir (HttpListener ana bilgisayar eslesmesi).
// ------------------------------------------------------------------
class Vekil
{
    static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
    public volatile string Mod = "normal";
    public volatile int KesBayt = 64 * 1024;
    public int Port;
    readonly int hedef;
    readonly TcpListener l;

    public Vekil(int hedefPort)
    {
        hedef = hedefPort;
        l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        Port = ((IPEndPoint)l.LocalEndpoint).Port;
        new Thread(Kabul) { IsBackground = true }.Start();
    }

    public void Durdur() { try { l.Stop(); } catch { } }

    void Kabul()
    {
        while (true)
        {
            TcpClient c;
            try { c = l.AcceptTcpClient(); } catch { return; }
            new Thread(delegate() { Isle(c); }) { IsBackground = true }.Start();
        }
    }

    void Isle(TcpClient istemci)
    {
        TcpClient sunucu = null;
        try
        {
            sunucu = new TcpClient("localhost", hedef);
            var ia = istemci.GetStream(); var sa = sunucu.GetStream();
            var durum = new int[] { 0 };   // 1 = son istek is indirme
            long gonderilen = 0;
            var kapat = new Action(delegate { try { istemci.Close(); } catch { } try { sunucu.Close(); } catch { } });

            var c2s = new Thread(delegate()
            {
                var b = new byte[65536]; int n;
                try
                {
                    while ((n = ia.Read(b, 0, b.Length)) > 0)
                    {
                        // Latin-1 her bayti tek karaktere birebir esler: Host basligi
                        // degistirilirken govdedeki UTF-8 baytlari (Turkce harfler) BOZULMAZ.
                        // (Ilk surumde ASCII kullanilmisti; Turkce govdeler '?' oluyordu -
                        // urun degil test vekili hatasiydi.)
                        string m = Latin1.GetString(b, 0, n);
                        if (m.Contains("GET /api/jobs?")) { durum[0] = 1; Interlocked.Exchange(ref gonderilen, 0); }
                        else if (m.StartsWith("GET ") || m.StartsWith("POST ")) durum[0] = 0;
                        if (Mod == "onayi-dusur" && m.Contains("POST /api/jobs/done")) { kapat(); return; }
                        m = m.Replace("Host: localhost:" + Port, "Host: localhost:" + hedef);
                        var o = Latin1.GetBytes(m);
                        sa.Write(o, 0, o.Length);
                    }
                }
                catch { }
                kapat();
            }) { IsBackground = true };
            c2s.Start();

            var buf = new byte[65536]; int k;
            while ((k = sa.Read(buf, 0, buf.Length)) > 0)
            {
                if (Mod == "indirmeyi-kes" && durum[0] == 1)
                {
                    long once = Interlocked.Add(ref gonderilen, k) - k;
                    if (once + k > KesBayt)
                    {
                        int kalan = (int)Math.Max(0, KesBayt - once);
                        if (kalan > 0) ia.Write(buf, 0, kalan);
                        kapat(); return;
                    }
                }
                ia.Write(buf, 0, k);
            }
        }
        catch { }
        finally { try { istemci.Close(); } catch { } try { if (sunucu != null) sunucu.Close(); } catch { } }
    }
}

// REGRESYON TESTI: gonderilen spool dosyasi silinemezse is IKI KEZ gonderilmemeli.
//
// URETIM KODUNU SINAR: server\Print360.ServerAgent.cs (+ Db, Ortak, License,
// Version, VChannel) ile birlikte derlenir; ozel uyeler yansimayla cagrilir.
//   derleme: csc /main:SunucuAjaniTest tests\SunucuAjani.cs server\Print360.ServerAgent.cs ...
//
// Eskiden: is kuyruga yazildiktan SONRA duz File.Delete(spool) yapiliyordu.
// Antivirus dosyayi o an tariyorsa istisna -> dosya yerinde kaliyor -> 2 sn sonra
// AYNI is yeniden gonderiliyor, cikti iki kez basiliyordu.
using System;
using System.IO;
using System.Reflection;

class SunucuAjaniTest
{
    static int gecti, toplam;
    const BindingFlags OZEL = BindingFlags.NonPublic | BindingFlags.Static;

    static void Kontrol(bool ok, string ad, string ayrinti)
    {
        toplam++; if (ok) gecti++;
        Console.WriteLine((ok ? "GECTI " : "KALDI ") + ad);
        if (!ok && ayrinti != null) Console.WriteLine("       -> " + ayrinti);
    }

    static object Cagir(string ad, params object[] a) { return typeof(ServerAgent).GetMethod(ad, OZEL).Invoke(null, a); }
    static void Ayarla(string ad, object d) { typeof(ServerAgent).GetField(ad, OZEL).SetValue(null, d); }
    static object Oku(string ad) { return typeof(ServerAgent).GetField(ad, OZEL).GetValue(null); }

    static int Main()
    {
        string kok = Path.Combine(Path.GetTempPath(), "p360-ajan-" + Guid.NewGuid().ToString("N").Substring(0, 6));
        string spool = Path.Combine(kok, "spool");
        Directory.CreateDirectory(spool);
        Directory.CreateDirectory(Path.Combine(kok, "logs"));
        Ayarla("spoolDir", spool);
        Ayarla("logFile", Path.Combine(kok, "logs", "server.log"));
        Ayarla("jobsCsv", Path.Combine(kok, "jobs.csv"));
        Ayarla("rulesCsv", Path.Combine(kok, "rules.csv"));
        Ayarla("connLog", Path.Combine(kok, "logs", "connections.log"));
        Db.DbIniYolu = Path.Combine(kok, "db.ini");
        Db.SqliteDosya = Path.Combine(kok, "print360.db");
        Db.UyariCsv = Path.Combine(kok, "alerts.csv");
        Kuyruk.Kok = Path.Combine(kok, "queue");
        try
        {
            Console.WriteLine("--- 1. Serbest dosya: silinir");
            string a = Path.Combine(spool, "ayse.pdf");
            File.WriteAllText(a, "%PDF-1.4 ... %%EOF");
            Kontrol((bool)Cagir("SpoolSil", a) && !File.Exists(a), "gonderilen spool dosyasi silindi", null);

            Console.WriteLine("--- 2. Dosya kilitli (antivirus taramasi): ne silinir ne tasinir");
            File.WriteAllText(a, "%PDF-1.4 ilk is %%EOF");
            string imza;
            using (new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                bool silindi = (bool)Cagir("SpoolSil", a);
                Kontrol(!silindi && File.Exists(a), "kilitliyken silinemedigi DOGRU raporlandi (istisna firlatilmadi)", null);
                imza = (string)Cagir("SpoolImzasi", a);
                Ayarla("gonderilmisSpool", imza);
                // Ana dongu 2 sn sonra ayni dosyayi gorur: YENIDEN GONDERMEMELI
                Cagir("SpoolKontrol", "", a);
                Kontrol(Directory.Exists(Kuyruk.Kok) == false || Directory.GetFiles(Kuyruk.Kok, "*", SearchOption.AllDirectories).Length == 0,
                        "ayni is YENIDEN gonderilmedi (kuyruk bos)", null);
                Kontrol((string)Oku("gonderilmisSpool") == imza, "dosya hala 'gonderildi' olarak hatirlaniyor", null);
            }

            Console.WriteLine("--- 3. Kilit kalkinca: ana dongu dosyayi siler, yeniden gondermez");
            Cagir("SpoolKontrol", "", a);
            Kontrol(!File.Exists(a) && Oku("gonderilmisSpool") == null, "kilit kalkinca silindi, hatirlatma temizlendi", null);

            Console.WriteLine("--- 4. Ayni dosyaya YENI is yazildi: eski imzayla karistirilmaz");
            File.WriteAllText(a, "%PDF-1.4 ilk is %%EOF");
            Ayarla("gonderilmisSpool", (string)Cagir("SpoolImzasi", a));
            System.Threading.Thread.Sleep(50);
            File.WriteAllText(a, "%PDF-1.4 ikinci, daha uzun bir is %%EOF");
            File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddSeconds(5));
            Kontrol((string)Cagir("SpoolImzasi", a) != (string)Oku("gonderilmisSpool"),
                    "yeni is farkli imza tasir (gonderilmis sayilip atlanmaz)", null);

            Console.WriteLine("--- 5. ENGELLENEN is, dosya kilitliyken: istisna yok, kayit BIR kez");
            Ayarla("gonderilmisSpool", null);
            string ku = (string)Oku("user");
            Db.Exec("INSERT INTO Rules(Tip,Ad,Engel,Kota) VALUES('user',@a,1,0)", "@a", ku);
            File.WriteAllText(Path.Combine(kok, "rules.csv"), "user," + ku + ",1,0\r\n");
            string jc = Path.Combine(kok, "jobs.csv");
            Func<string, int> Satir = d => File.Exists(jc) ? System.Linq.Enumerable.Count(File.ReadAllLines(jc), l => l.Contains(d)) : 0;
            File.WriteAllText(a, "%PDF-1.4 engellenecek is %%EOF");
            using (new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                string hata = null;
                try { Cagir("Dispatch", "", a); } catch (Exception ex) { hata = (ex.InnerException ?? ex).Message; }
                Kontrol(hata == null, "kilitli dosyada engel isi istisna atmadi", hata);
                Cagir("SpoolKontrol", "", a);   // ana dongunun sonraki turu
                Kontrol(Satir("ENGEL") == 1, "engel kaydi BIR kez yazildi", Satir("ENGEL") + " kayit");
            }
            Cagir("SpoolKontrol", "", a);
            Kontrol(!File.Exists(a) && Satir("ENGEL") == 1, "kilit kalkinca dosya silindi, is yeniden islenmedi", Satir("ENGEL") + " kayit");
            Db.Exec("DELETE FROM Rules");
            File.Delete(Path.Combine(kok, "rules.csv"));

            Console.WriteLine("--- 6. SEC iptali, dosya kilitliyken: IPTAL kaydi BIR kez");
            Ayarla("gonderilmisSpool", null);
            File.WriteAllText(a, "%PDF-1.4 iptal edilecek is %%EOF");
            Ayarla("sonSecimImzasi", (string)Cagir("SpoolImzasi", a));
            Ayarla("sonSecim", null);   // kullanici pencerede Iptal'e basti
            using (new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Cagir("Dispatch", "SEC", a);
                Cagir("SpoolKontrol", "SEC", a);
                Cagir("SpoolKontrol", "SEC", a);
            }
            Kontrol(Satir("IPTAL") == 1, "iptal kaydi BIR kez yazildi (eskiden her 2 sn'de bir)", Satir("IPTAL") + " kayit");
            Console.WriteLine("--- 7. Baska kullanicinin Print360 yazicisi");
            Func<string, string, bool> Kendi = (y, k) => (bool)Cagir("KendiYazicisiMi", y, k);
            Kontrol(Kendi("Print360 - AYSE", "ayse"), "kendi yazicisi taninir (buyuk/kucuk harf)", null);
            Kontrol(Kendi("Print360 Yazici Sec - ali", "ali") && Kendi("Print360 PDF - ali", "ali"), "eski SEC/PDF yazicilari da kendi sayilir", null);
            Kontrol(!Kendi("Print360 - MEHMET", "AYSE"), "baska kullanicinin yazicisi kendi SAYILMAZ (eskiden varsayilan olarak birakiliyordu)", null);
            Kontrol(!Kendi("Print360 - ALI", "LI") && !Kendi("HP LaserJet", "ali") && !Kendi("", "ali"), "benzer ad / baska yazici / bos", null);
            Func<string, string, string> Yab = (sh, k) => (string)Cagir("YabanciSahip", sh, k);
            Kontrol(Yab("MEHMET", "AYSE") == "MEHMET" && Yab("ALAN\\MEHMET", "AYSE") == "MEHMET", "baska sahip taninir (alan adli da)", null);
            Kontrol(Yab("ayse", "AYSE") == null && Yab("ALAN\\AYSE", "ayse") == null, "kendi isi yabanci sayilmaz", null);
            Kontrol(Yab("", "AYSE") == null && Yab(null, "AYSE") == null, "sahip bilinmiyorsa (gunluk kapali) eski davranis", null);

            Ayarla("gonderilmisSpool", null);
            File.WriteAllText(a, "%PDF-1.4 MEHMET'in faturasi %%EOF");
            Cagir("YabanciIsiAyir", a, "MEHMET", "Fatura 12");
            string baska = Path.Combine(spool, "_baska-kullanici");
            Kontrol(!File.Exists(a) && Directory.Exists(baska) && Directory.GetFiles(baska).Length == 1,
                    "baska kullanicinin isi GONDERILMEDI, kenara alindi", null);
            Kontrol(Directory.Exists(Kuyruk.Kok) == false || Directory.GetFiles(Kuyruk.Kok, "*", SearchOption.AllDirectories).Length == 0,
                    "kuyruga (bu kullanicinin bilgisayarina) hicbir sey yazilmadi", null);
            Kontrol(File.ReadAllText(Path.Combine(kok, "jobs.csv")).Contains("baska kullanicinin isi (MEHMET)"), "is gecmisine engel olarak islendi", null);
            object say = Db.Scalar("SELECT COUNT(*) FROM Jobs WHERE Durum LIKE 'ENGEL: baska kullanicinin isi%'");
            Kontrol(say != null && Convert.ToInt32(say) == 1, "engel VERITABANINA da yazildi (panel gecmisi oradan okur)", Convert.ToString(say));

            Console.WriteLine("--- 8. Engel ve kota, kullanici adinin buyuk/kucuk harfinden etkilenmez (SQLite)");
            Db.Exec("DELETE FROM Rules"); Db.Exec("DELETE FROM Jobs");
            Db.Exec("INSERT INTO Rules(Tip,Ad,Engel,Kota) VALUES('user','ayse',1,25)");
            var kural = new object[] { "user", "AYSE", false, 0 };
            Cagir("LoadRule", kural);
            Kontrol((bool)kural[2] && (int)kural[3] == 25, "'ayse' kurali 'AYSE' oturumuna uygulandi", kural[2] + " / " + kural[3]);
            kural = new object[] { "user", "MEHMET", false, 0 };
            Cagir("LoadRule", kural);
            Kontrol(!(bool)kural[2] && (int)kural[3] == 0, "baska kullaniciya uygulanmadi", null);
            string eskiAd = (string)Oku("user");
            Db.Exec("INSERT INTO Jobs(Tarih,Kullanici,Sayfa,Durum) VALUES(GETDATE(),'ayse',7,'OK')");
            Db.Exec("INSERT INTO Jobs(Tarih,Kullanici,Sayfa,Durum) VALUES(GETDATE(),'AYSE',5,'OK')");
            Ayarla("user", "AYSE");
            int bugunku = (int)Cagir("TodayPages");
            Ayarla("user", eskiAd);
            Kontrol(bugunku == 12, "gunluk sayfa toplami iki yazimi da sayar", bugunku.ToString());

            Console.WriteLine("--- 9. rules.csv yedegi: virgullu ad, birden fazla kural");
            string[] csv = { "\"user\",\"Muhasebe, Sube\",\"1\",\"0\"", "\"user\",\"ayse\",\"0\",\"40\"", "\"user\",\"AYSE\",\"0\",\"15\"",
                             "\"machine\",\"ayse\",\"1\",\"0\"" };
            kural = new object[] { csv, "user", "muhasebe, sube", false, 0 };
            Cagir("CsvKurali", kural);
            Kontrol((bool)kural[3], "virgul iceren addaki engel uygulandi", null);
            kural = new object[] { csv, "user", "Ayse", false, 0 };
            Cagir("CsvKurali", kural);
            Kontrol(!(bool)kural[3] && (int)kural[4] == 15, "ayni kisinin iki kuralinda en kucuk kota; makine kurali kullaniciya karismaz", kural[3] + " / " + kural[4]);

            Console.WriteLine("--- 10. Makine kotasi uygulanir (masaustu panelinde girilir, eskiden yok sayiliyordu)");
            Db.Exec("DELETE FROM Rules"); Db.Exec("DELETE FROM Jobs");
            Cagir("IstemciAdiTazele");
            string mak = (string)Oku("clientName");
            if (mak.Length == 0) { mak = "OFIS-PC"; Ayarla("clientName", mak); }
            Db.Exec("INSERT INTO Rules(Tip,Ad,Engel,Kota) VALUES('machine',@m,0,10)", "@m", mak.ToLowerInvariant());
            Db.Exec("INSERT INTO Jobs(Tarih,Kullanici,Makine,Sayfa,Durum) VALUES(GETDATE(),'MEHMET',@m,9,'OK')", "@m", mak);
            Db.Exec("INSERT INTO Jobs(Tarih,Kullanici,Makine,Sayfa,Durum) VALUES(GETDATE(),'MEHMET','BASKA-PC',50,'OK')");
            int makBugun = (int)Cagir("BugunkuSayfa", "Makine", mak, 2);
            Kontrol(makBugun == 9, "makinenin bugunku toplami yalniz o makineyi sayar", makBugun.ToString());
            Ayarla("gonderilmisSpool", null);
            File.WriteAllText(a, "%PDF-1.4 /Type /Page x /Type /Page y %%EOF");   // 2 sayfa: 9 + 2 > 10
            Cagir("Dispatch", "", a);
            object mEngel = Db.Scalar("SELECT COUNT(*) FROM Jobs WHERE Durum LIKE 'ENGEL: Makine gunluk kotasi%'");
            Kontrol(mEngel != null && Convert.ToInt32(mEngel) == 1, "makine kotasini asan is ENGELLENDI", Convert.ToString(mEngel));
            Kontrol(Directory.Exists(Kuyruk.Kok) == false || Directory.GetFiles(Kuyruk.Kok, "*.gz", SearchOption.AllDirectories).Length == 0,
                    "engellenen is istemciye gonderilmedi", null);
            Db.Exec("DELETE FROM Rules"); Db.Exec("DELETE FROM Jobs");

            Console.WriteLine("--- 11. Uzun belge adi kaydi dusurmez (MSSQL NVARCHAR(400))");
            bool yazildi = (bool)Cagir("IsKaydiYaz", new string('B', 650), 1, new string('d', 260) + ".pdf", "A4", 1, "OK");
            object boy = Db.Scalar("SELECT MAX(LENGTH(Belge)) FROM Jobs");
            object dboy = Db.Scalar("SELECT MAX(LENGTH(Dosya)) FROM Jobs");
            Kontrol(yazildi && Convert.ToInt32(boy) == 400 && Convert.ToInt32(dboy) == 200, "belge adi 400, dosya adi 200 karaktere kirpilip yazildi",
                    yazildi + " / " + boy + " / " + dboy);
            Db.Exec("DELETE FROM Jobs");
        }
        catch (Exception ex) { Kontrol(false, "BEKLENMEYEN ISTISNA", ex.ToString()); }
        finally { try { Directory.Delete(kok, true); } catch { } }
        Console.WriteLine();
        Console.WriteLine("Sonuc: " + gecti + "/" + toplam);
        return gecti == toplam ? 0 : 1;
    }
}

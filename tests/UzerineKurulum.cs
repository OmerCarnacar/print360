// REGRESYON TESTI: eski surumun UZERINE kurulum
//
// Her yeni surum, oncekinin biraktigi ve artik kullanilmayan ogeleri
// temizlemeli; bekleyen baski islerini ve kullanici verisini KORUMALI ve
// raporlamali. Eskiden kurulum yalnizca adini bildigi eski ogeleri siliyordu;
// listeye girmeyen her kalinti birikiyordu. Ustelik istemci kurulumu, ayni
// makinedeki SUNUCUNUN dosyalarini da siliyordu.
//
// URETIM KODUNU SINAR: setup\Print360.Setup.cs (Kurulum.KalintiTemizle,
// BekleyenRaporu, RunKalintiMi, GorevKalintiMi, KuralKalintiMi).
// Gercek bir sahte "C:\Print360" agaci gecici klasorde kurulup sinanir.
//   derleme: csc /main:UzerineKurulumTest tests\UzerineKurulum.cs setup\Print360.Setup.cs ...
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;

class UzerineKurulumTest
{
    static int gecti, toplam;
    static void Kontrol(bool ok, string ad, string ayrinti)
    {
        toplam++; if (ok) gecti++;
        Console.WriteLine((ok ? "GECTI " : "KALDI ") + ad);
        if (!ok && ayrinti != null) Console.WriteLine("       -> " + ayrinti);
    }

    static void Yaz(string kok, string yol, string icerik = "x")
    {
        string tam = Path.Combine(kok, yol);
        Directory.CreateDirectory(Path.GetDirectoryName(tam));
        File.WriteAllText(tam, icerik);
    }
    static void Process(string exe, string args)
    {
        var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
        p.StandardOutput.ReadToEnd(); p.WaitForExit();
    }
    static object K(string ad, params object[] a)
    {
        return typeof(Kurulum).GetMethod(ad, BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, a);
    }
    static bool Yazilir(string yol)
    {
        FileSystemSecurity acl = Directory.Exists(yol) ? (FileSystemSecurity)Directory.GetAccessControl(yol) : File.GetAccessControl(yol);
        return (bool)K("KullaniciYazabilir", acl);
    }

    // C:\Print360 tamamen "Users: Degistir" idi: RDP kullanicisi SYSTEM'in calistirdigi
    // Print360.Setup.exe'yi degistirip SYSTEM yetkisi alabilirdi.
    static void KlasorIzinleri(string k)
    {
        Console.WriteLine("--- Sunucu klasor izinleri: kok salt okunur, veri klasorleri yazilabilir");
        Yaz(k, "Print360.Setup.exe"); Yaz(k, "Print360.Dashboard.exe"); Yaz(k, "x64\\SQLite.Interop.dll");
        Yaz(k, "update\\Print360.ClientAgent.exe"); Yaz(k, "update\\Print360.ClientAgent.exe.sig");
        foreach (var d in new[] { "spool", "queue", "archive", "stats", "logs", "data" }) Directory.CreateDirectory(Path.Combine(k, d));
        // eski kurulumun biraktigi durum: kok herkese yazilabilir, bir exe'de de acik izin var
        Process("icacls.exe", "\"" + k + "\" /grant \"*S-1-5-32-545:(OI)(CI)M\" /C /Q");
        Process("icacls.exe", "\"" + Path.Combine(k, "Print360.Dashboard.exe") + "\" /grant \"*S-1-5-32-545:M\" /C /Q");
        Kontrol(Yazilir(k) && Yazilir(Path.Combine(k, "Print360.Setup.exe")), "baslangic: eski kurulum gibi herkes yazabiliyor", null);

        var sorun = (List<string>)K("SunucuIzinleri", k);
        Kontrol(sorun.Count == 0, "izinler sorunsuz uygulandi", string.Join(" | ", sorun.ToArray()));
        Kontrol(!Yazilir(k), "kok klasore kullanicilar YAZAMAZ", null);
        Kontrol(!Yazilir(Path.Combine(k, "Print360.Setup.exe")) && !Yazilir(Path.Combine(k, "Print360.Dashboard.exe")),
                "SYSTEM'in calistirdigi exe'ler kullanicilara salt okunur (acik izinli olan da)", null);
        Kontrol(!Yazilir(Path.Combine(k, "x64\\SQLite.Interop.dll")) && !Yazilir(Path.Combine(k, "update\\Print360.ClientAgent.exe")),
                "yerel DLL ve dagitilan istemci de salt okunur", null);
        bool hepsi = true;
        foreach (var d in new[] { "spool", "queue", "archive", "stats", "logs", "data" }) hepsi &= Yazilir(Path.Combine(k, d));
        Kontrol(hepsi, "ajanin yazdigi veri klasorleri yazilabilir (spool, queue, archive, stats, logs, data)", null);
        Kontrol(Directory.GetAccessControl(k).AreAccessRulesProtected, "C:\\ kalitimi kesildi (Authenticated Users: Degistir gecmez)", null);
        sorun = (List<string>)K("SunucuIzinleri", k);
        Kontrol(sorun.Count == 0 && !Yazilir(k), "ikinci kurulumda da ayni sonuc", null);
    }

    static void VeritabaniTasima(string k)
    {
        Console.WriteLine("--- Veritabani data\\ klasorune tasinir");
        Yaz(k, "print360.db", "ANA"); Yaz(k, "print360.db-wal", "WAL");
        var m = (List<string>)K("VeritabaniniTasi", k);
        Kontrol(!Var(k, "print360.db") && File.ReadAllText(Path.Combine(k, "data\\print360.db")) == "ANA"
                && File.ReadAllText(Path.Combine(k, "data\\print360.db-wal")) == "WAL", "ana dosya ve WAL birlikte tasindi", string.Join(" | ", m.ToArray()));
        Yaz(k, "print360.db", "ESKI");
        K("VeritabaniniTasi", k);
        Kontrol(File.ReadAllText(Path.Combine(k, "print360.db")) == "ESKI" && File.ReadAllText(Path.Combine(k, "data\\print360.db")) == "ANA",
                "ikisi de varsa hicbirinin uzerine yazilmaz", null);
        string k2 = Path.Combine(k, "kilitli");
        Yaz(k2, "print360.db", "ANA"); Yaz(k2, "print360.db-wal", "WAL");
        using (new FileStream(Path.Combine(k2, "print360.db"), FileMode.Open, FileAccess.Read, FileShare.Read))
            m = (List<string>)K("VeritabaniniTasi", k2);
        Kontrol(Var(k2, "print360.db") && Var(k2, "print360.db-wal") && File.ReadAllText(Path.Combine(k2, "data\\print360.db")) == "ANA"
                && File.ReadAllText(Path.Combine(k2, "data\\print360.db-wal")) == "WAL",
                "ana dosya silinemiyorsa (okumaya acik) data\\ klasorune KOPYALANIR: kilitli kokte kalmaz", string.Join(" | ", m.ToArray()));
        string k3 = Path.Combine(k, "tamkilit");
        Yaz(k3, "print360.db", "ANA"); Yaz(k3, "print360.db-wal", "WAL");
        using (new FileStream(Path.Combine(k3, "print360.db"), FileMode.Open, FileAccess.Read, FileShare.None))
            m = (List<string>)K("VeritabaniniTasi", k3);
        Kontrol(Var(k3, "print360.db") && Var(k3, "print360.db-wal") && !Var(k3, "data\\print360.db") && !Var(k3, "data\\print360.db-wal"),
                "tamamen kilitliyse hicbir sey tasinmaz, yarim kopya birakilmaz", string.Join(" | ", m.ToArray()));
        Kontrol(m.Count == 1 && m[0].StartsWith("UYARI: "), "bu durum kurulum sonunda UYARI olarak gosterilir", string.Join(" | ", m.ToArray()));
    }

    static bool Var(string kok, string yol) { return File.Exists(Path.Combine(kok, yol)) || Directory.Exists(Path.Combine(kok, yol)); }

    static int Main()
    {
        string kok = Path.Combine(Path.GetTempPath(), "p360-uzerine-" + Guid.NewGuid().ToString("N").Substring(0, 6));
        try
        {
            SunucuUzerineKurulum(Path.Combine(kok, "sunucu"));
            IstemciAyniMakinede(Path.Combine(kok, "ikisi"));
            BekleyenIsler(Path.Combine(kok, "rapor"));
            SistemOgeleri();
            KokundenTemizlik(Path.Combine(kok, "temizlik"));
            KlasorIzinleri(Path.Combine(kok, "izin"));
            VeritabaniTasima(Path.Combine(kok, "vt"));
        }
        finally
        {
            // Kilitli test klasoru: sahibi olarak izinleri sifirla, sonra sil
            try { Process("icacls.exe", "\"" + kok + "\" /reset /T /C /Q"); } catch { }
            try { Directory.Delete(kok, true); } catch { }
        }
        Console.WriteLine();
        Console.WriteLine("Sonuc: " + gecti + "/" + toplam);
        return gecti == toplam ? 0 : 1;
    }

    // Eski bir sunucu kurulumu: guncel ikililer + eski surum kalintilari + kullanici verisi
    static void SunucuUzerineKurulum(string k)
    {
        // bu surumun ikilileri (silinip yenisi kopyalanacak)
        Yaz(k, "Print360.ServerAgent.exe"); Yaz(k, "Print360.Dashboard.exe"); Yaz(k, "Print360.Panel.exe");
        Yaz(k, "System.Data.SQLite.dll"); Yaz(k, "x64\\SQLite.Interop.dll");
        // eski surum kalintilari
        Yaz(k, "Print360.KeyGen.exe");                 // eski lisans araci
        Yaz(k, "DevExpress.Xpf.Core.v23.dll");          // eski arayuz kutuphanesi
        Yaz(k, "Print360.Dashboard.pdb");
        Yaz(k, "Print360.ClientAgent.exe.new");         // yarim kalmis kendini guncelleme
        Yaz(k, "update.cmd");
        Yaz(k, "Install-Server.ps1");                    // eski PowerShell kurulumu
        Yaz(k, "x64\\eski-yardimci.dll");
        Yaz(k, "license.key", "MUSTERI-LISANSI");        // veri olabilir: SILINMEZ, kenara
        Yaz(k, "agent.log", "eski gunluk");              // eski surum kokte gunluk tutuyordu
        Yaz(k, "DevExpress\\tema.dll");                  // eski klasor
        Yaz(k, "lisans\\musteri.txt", "veri");
        // kullanici verisi ve ayarlar
        string[] veri = { "db.ini", "mail.ini", "panel.pwd", "cert-thumbprint.txt", "rules.csv", "print360.db",
                          "Print360.ico", "kurulum-sunucu.txt" };
        foreach (var v in veri) Yaz(k, v, "VERI");
        Yaz(k, "queue\\PC1\\20261001_090000_001_ali~Fatura.pdf.gz");
        Yaz(k, "spool\\ali.pdf");
        Yaz(k, "archive\\2026-09\\eski.pdf.gz");
        Yaz(k, "logs\\dashboard.log");
        Yaz(k, "stats\\jobs.csv");
        Yaz(k, "queue-suresi-dolan\\PC9\\eski.pdf.gz");

        var r = Kurulum.KalintiTemizle(k, true, new DateTime(2026, 10, 1, 10, 0, 0));
        string kalinti = Path.Combine(k, "eski-surum-kalintilari\\20261001_100000");

        Kontrol(!Var(k, "Print360.ServerAgent.exe") && !Var(k, "Print360.Dashboard.exe") && !Var(k, "System.Data.SQLite.dll"),
                "bu surumun ikilileri kaldirildi (yenisi kopyalanacak)", null);
        Kontrol(!Var(k, "Print360.KeyGen.exe") && !Var(k, "DevExpress.Xpf.Core.v23.dll") && !Var(k, "Print360.Dashboard.pdb")
             && !Var(k, "Print360.ClientAgent.exe.new") && !Var(k, "update.cmd") && !Var(k, "Install-Server.ps1"),
                "ADI BILINMEYEN eski ikili/betik kalintilari silindi", string.Join(" | ", r.ToArray()));
        Kontrol(!Var(k, "x64\\eski-yardimci.dll") && Var(k, "x64\\SQLite.Interop.dll"),
                "x64\\ icindeki eski dosya silindi, SQLite cekirdegi korundu (uzerine yazilacak)", null);
        Kontrol(!Var(k, "license.key") && File.Exists(Path.Combine(kalinti, "license.key"))
             && File.ReadAllText(Path.Combine(kalinti, "license.key")) == "MUSTERI-LISANSI",
                "bilinmeyen VERI dosyasi silinmedi, kenara alindi", null);
        Kontrol(File.Exists(Path.Combine(kalinti, "agent.log")) && Directory.Exists(Path.Combine(kalinti, "DevExpress"))
             && File.Exists(Path.Combine(kalinti, "lisans\\musteri.txt")),
                "bilinmeyen klasorler icerigiyle birlikte kenara alindi", null);
        bool veriTamam = true;
        foreach (var v in veri) if (!File.Exists(Path.Combine(k, v)) || File.ReadAllText(Path.Combine(k, v)) != "VERI") veriTamam = false;
        Kontrol(veriTamam, "ayarlar ve veritabani DOKUNULMADAN yerinde", null);
        Kontrol(Var(k, "queue\\PC1\\20261001_090000_001_ali~Fatura.pdf.gz") && Var(k, "spool\\ali.pdf")
             && Var(k, "archive\\2026-09\\eski.pdf.gz") && Var(k, "logs\\dashboard.log") && Var(k, "stats\\jobs.csv")
             && Var(k, "queue-suresi-dolan\\PC9\\eski.pdf.gz"),
                "bekleyen isler, spool, arsiv, gunluk ve istatistik korundu", null);
        Kontrol(r.Exists(x => x.StartsWith("KENARA ALINDI") && x.Contains("license.key"))
             && r.Exists(x => x.StartsWith("SILINDI") && x.Contains("Print360.KeyGen.exe")),
                "yapilan her islem satir satir raporlandi", null);

        // ikinci kurulum: yapacak is yok, kenara alinanlara dokunulmaz
        var r2 = Kurulum.KalintiTemizle(k, true, new DateTime(2026, 10, 2, 10, 0, 0));
        Kontrol(r2.Count == 0 && File.Exists(Path.Combine(kalinti, "license.key")),
                "tekrar kurulumda yeni kalinti yok, kenara alinanlar yerinde", string.Join(" | ", r2.ToArray()));
    }

    static void KokundenTemizlik(string k)
    {
        Directory.CreateDirectory(k);
        string kk = Path.Combine(k, Kurulum.KALINTI_KLASORU);
        Yaz(kk, "20260901_100000\\eski.dat");
        Yaz(kk, "20261020_100000\\yeni.dat");
        Yaz(k, "print360.db");
        var r = Kurulum.KalintiTemizle(k, true, new DateTime(2026, 11, 2, 10, 0, 0));
        Kontrol(!Directory.Exists(Path.Combine(kk, "20260901_100000")), "30 gunu gecen kenara alinmis dosyalar silinir (birikmez)", string.Join(" | ", r.ToArray()));
        Kontrol(File.Exists(Path.Combine(kk, "20261020_100000", "yeni.dat")), "yeni kenara alinanlar 30 gun geri alinabilir", null);
        Kontrol(File.Exists(Path.Combine(k, "print360.db")), "veri dosyasi korunur", null);
        Kurulum.KalintiTemizle(k, true, new DateTime(2027, 1, 1, 10, 0, 0));
        Kontrol(!Directory.Exists(kk), "hepsi dolunca kalinti klasoru de kalkar", null);

        Kontrol(Kurulum.KaldirmaKaydiKalintiMi("{ESKI-KIMLIK}_is1", "Print360 Client"), "eski kimlikli kurulum kaydi kalintidir", null);
        Kontrol(!Kurulum.KaldirmaKaydiKalintiMi("{7A3F2B10-360A-4B3B-9E01-PRINT360CLI}_is1", "Print360 Client"), "gecerli istemci kaydi korunur", null);
        Kontrol(!Kurulum.KaldirmaKaydiKalintiMi("{7A3F2B10-360A-4B3B-9E01-PRINT360SRV}_is1", "Print360 Server"), "gecerli sunucu kaydi korunur", null);
        Kontrol(!Kurulum.KaldirmaKaydiKalintiMi("{X}", "Baska Program"), "baska programa dokunulmaz", null);

        string eski = Path.Combine(k, "Print360Old"), veri = Path.Combine(k, "Print360"), calisan = Path.Combine(k, "Print360Client");
        Directory.CreateDirectory(eski); Directory.CreateDirectory(veri); Directory.CreateDirectory(calisan);
        Directory.CreateDirectory(Path.Combine(k, "Program"));
        Kontrol(Kurulum.KurulumKlasoruSilinebilirMi(eski, veri, calisan), "eski kurulum klasoru silinir", null);
        Kontrol(!Kurulum.KurulumKlasoruSilinebilirMi(veri, veri, calisan), "veri klasoru ASLA silinmez", null);
        Kontrol(!Kurulum.KurulumKlasoruSilinebilirMi(calisan, veri, calisan), "calisan kurulum silinmez", null);
        Kontrol(!Kurulum.KurulumKlasoruSilinebilirMi(Path.Combine(k, "Program"), veri, calisan), "adinda Print360 olmayan klasor silinmez", null);
        Kontrol(!Kurulum.KurulumKlasoruSilinebilirMi(k, Path.Combine(k, "Print360"), calisan), "veri klasorunun ust klasoru silinmez", null);
    }

    // Ayni makinede sunucu + istemci: istemci kurulumu SUNUCUNUN dosyalarini silmemeli
    static void IstemciAyniMakinede(string k)
    {
        Yaz(k, "Print360.ServerAgent.exe"); Yaz(k, "Print360.Dashboard.exe"); Yaz(k, "Print360.Panel.exe");
        Yaz(k, "System.Data.SQLite.dll");
        Yaz(k, "Print360.ClientAgent.exe"); Yaz(k, "Print360.VC.dll"); Yaz(k, "SumatraPDF.exe");
        Yaz(k, "Print360.ini", "VERI"); Yaz(k, "kimlik.txt", "VERI"); Yaz(k, "SumatraPDF-settings.txt", "VERI");
        Yaz(k, "jobs\\yazdirilacak.pdf"); Yaz(k, "vc-outbox\\a.msg"); Yaz(k, "sumatrapdfcache\\x.dat");

        var r = Kurulum.KalintiTemizle(k, false, DateTime.Now);
        Kontrol(Var(k, "Print360.ServerAgent.exe") && Var(k, "Print360.Dashboard.exe") && Var(k, "Print360.Panel.exe")
             && Var(k, "System.Data.SQLite.dll"),
                "istemci kurulumu ayni makinedeki SUNUCU dosyalarini silmiyor (eski hata)", string.Join(" | ", r.ToArray()));
        Kontrol(!Var(k, "Print360.ClientAgent.exe") && !Var(k, "Print360.VC.dll") && Var(k, "SumatraPDF.exe"),
                "istemcinin kendi ikilileri yenileniyor, SumatraPDF (16 MB) korunuyor", null);
        Kontrol(Var(k, "Print360.ini") && Var(k, "kimlik.txt") && Var(k, "SumatraPDF-settings.txt") && Var(k, "jobs\\yazdirilacak.pdf")
             && Var(k, "vc-outbox\\a.msg") && Var(k, "sumatrapdfcache\\x.dat") && !Var(k, "eski-surum-kalintilari"),
                "istemci verisi korundu, gereksiz kalinti klasoru olusmadi", null);
    }

    static void BekleyenIsler(string k)
    {
        var simdi = new DateTime(2026, 10, 1, 12, 0, 0);
        Action<string, DateTime> is_ = (yol, t) => { Yaz(k, yol); File.SetCreationTime(Path.Combine(k, yol), t); };
        is_("queue\\DESKTOP-TEST01\\20260821_193128_109_KUL1~Belgeyi Yazdir.pdf.gz", new DateTime(2026, 8, 21, 19, 31, 0));
        is_("queue\\DESKTOP-TEST01\\20260919_164250_935_KUL1.pdf.gz", new DateTime(2026, 9, 19, 16, 42, 0));
        is_("queue\\TESTPC2\\20261001_115000_001_KUL1.pdf.gz", new DateTime(2026, 10, 1, 11, 50, 0));
        is_("queue\\TESTPC2\\_sorunlu\\20260930_100000_001_KUL1.pdf.gz", new DateTime(2026, 9, 30, 10, 0, 0));
        Directory.CreateDirectory(Path.Combine(k, "queue\\BOS-PC"));
        Yaz(k, "spool\\KUL1.pdf");

        var r = Kurulum.BekleyenRaporu(k, true, simdi);
        string hepsi = string.Join("\n", r.ToArray());
        Kontrol(hepsi.Contains("BEKLEYEN 3 IS KORUNDU (2 makine, en eskisi 2026-08-21)"), "toplam, makine sayisi, en eski tarih", hepsi);
        Kontrol(hepsi.Contains("DESKTOP-TEST01: 2 is") && hepsi.Contains("TESTPC2: 1 is") && !hepsi.Contains("BOS-PC"),
                "makine bazinda dokum (bos klasor yazilmaz)", hepsi);
        Kontrol(hepsi.Contains("2 is 7 gunden eski") && hepsi.Contains("Yeniden gonder"),
                "eski islerin akibeti aciklaniyor (silinmez, yeniden gonderilebilir)", hepsi);
        Kontrol(hepsi.Contains("Karantinada 1 is") && hepsi.Contains("SPOOL'DA 1") && hepsi.Contains("KUL1.pdf"),
                "karantina ve spool da raporlaniyor", hepsi);

        string ik = Path.Combine(k, "istemci");
        Yaz(ik, "jobs\\a.pdf"); Yaz(ik, "jobs\\b.pdf"); Yaz(ik, "jobs\\yarim.pdf.tmp"); Yaz(ik, "failed\\c.pdf");
        string ir = string.Join("\n", Kurulum.BekleyenRaporu(ik, false, simdi).ToArray());
        Kontrol(ir.Contains("YAZDIRILMAMIS 2 IS") && ir.Contains("1 is"), "istemcide bekleyen ve basilamamis isler", ir);
        Kontrol(Kurulum.BekleyenRaporu(Path.Combine(k, "yok"), true, simdi)[0].Contains("bekleyen is yok"),
                "bos kurulumda 'bekleyen is yok'", null);
    }

    static void SistemOgeleri()
    {
        Kontrol(Kurulum.RunKalintiMi("Print360", @"C:\Print360\Print360.ServerAgent.exe")
             && Kurulum.RunKalintiMi("Print360Agent", "x")
             && Kurulum.RunKalintiMi("EskiAjan", @"""C:\Print360\Print360.Agent.exe"""),
                "Run: eski adlar ve C:\\Print360'a isaret eden bilinmeyen kayitlar kalinti", null);
        Kontrol(!Kurulum.RunKalintiMi("Print360ServerAgent", @"C:\Print360\x.exe") && !Kurulum.RunKalintiMi("Print360ClientAgent", "")
             && !Kurulum.RunKalintiMi("Print360Dashboard", "") && !Kurulum.RunKalintiMi("OneDrive", @"C:\Program Files\OneDrive.exe")
             && !Kurulum.RunKalintiMi("Baska", @"C:\Program Files\Print360Server\x.exe"),
                "Run: gecerli kayitlar ve baska programlar korunur", null);
        Kontrol(Kurulum.GorevKalintiMi(@"\Print360 Ajan") && Kurulum.GorevKalintiMi(@"\Print360\Eski Gorev")
             && !Kurulum.GorevKalintiMi(@"\Print360 Yazdirma Ajani") && !Kurulum.GorevKalintiMi(@"\Print360 Panel Sunucusu")
             && !Kurulum.GorevKalintiMi(@"\Microsoft\Windows\Defrag\ScheduledDefrag") && !Kurulum.GorevKalintiMi(""),
                "zamanlanmis gorev: eskiler kalinti, guncel ve baska gorevler korunur", null);
        Kontrol(Kurulum.KuralKalintiMi("Print360 Dashboard", "8360", "8443") && Kurulum.KuralKalintiMi("Print360 Dashboard HTTPS", "8360", "8443")
             && Kurulum.KuralKalintiMi("Print360 9443", "8360", "8443")
             && !Kurulum.KuralKalintiMi("Print360 8443", "8360", "8443") && !Kurulum.KuralKalintiMi("Remote Desktop", "8360", "8443"),
                "guvenlik duvari: eski PowerShell kurallari ve eski port kurallari kalinti", null);

        // Guncelleme sonrasi: masaustu olan hangi oturumda ajan YOK?
        var eksik = Kurulum.AjanEksikOturumlar(new[] { 0, 2, 3, 3, 5 }, new[] { 2, 5 });
        Kontrol(eksik.Count == 1 && eksik[0] == 3, "ajani olmayan kullanici oturumu bulunuyor (oturum 0 haric)",
                string.Join(",", eksik.ConvertAll(x => x.ToString()).ToArray()));
        Kontrol(Kurulum.AjanEksikOturumlar(new[] { 2 }, new[] { 2 }).Count == 0, "hepsinde ajan varsa eksik yok", null);
    }
}

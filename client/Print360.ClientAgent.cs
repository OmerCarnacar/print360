// ============================================================
//  Print360 - RDP Yazdirma ve Yonetim Cozumu
//  Gelistirici : Omer CARNACAR  <omer.carnacar@outlook.com.tr>
//  Lisans      : GPL-3.0-or-later, acik kaynak (bkz. LICENSE, NOTICE)
//  Telif       : (c) 2026 Omer CARNACAR
// ============================================================
// Print360 Client Agent
// Kullanicinin yerel bilgisayarinda calisir.
// C:\Print360\jobs klasorune dusen PDF/XPS islerini SumatraPDF ile
// varsayilan (veya Print360.ini'de tanimli) yaziciya sessizce basar.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static partial class ClientAgent
{
    static string baseDir = @"C:\Print360";
    static string jobsDir = @"C:\Print360\jobs";
    static string doneDir = @"C:\Print360\done";
    static string failedDir = @"C:\Print360\failed";
    static string logFile = @"C:\Print360\logs\client.log";
    static string iniFile = @"C:\Print360\Print360.ini";
    static string printedCsv = @"C:\Print360\stats\printed.csv";
    static string vcOutbox = @"C:\Print360\vc-outbox";

    // Gelistirici bilgisi (arayuzde tiklanabilir e-posta olarak gosterilir)
    const string GELISTIRICI = "Omer CARNACAR";
    const string EPOSTA = "omer.carnacar@outlook.com.tr";
    const string LINKEDIN = "https://www.linkedin.com/in/omercarnacar/";

    // LinkedIn profilini varsayilan tarayicida ac
    static void LinkedInAc()
    {
        try { Process.Start(new ProcessStartInfo(LINKEDIN) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            Log("LinkedIn acilamadi: " + Ortak.HataDetayi(ex));
            try
            {
                System.Windows.Forms.Clipboard.SetText(LINKEDIN);
                System.Windows.Forms.MessageBox.Show(
                    "Tarayici acilamadi.\r\nAdres panoya kopyalandi:\r\n\r\n" + LINKEDIN,
                    "Print360", System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Information);
            }
            catch { }
        }
    }

    // E-posta adresine tiklaninca varsayilan posta programini ac (konu hazir gelir)
    static void MailAc()
    {
        try
        {
            Process.Start(new ProcessStartInfo(
                "mailto:" + EPOSTA + "?subject=" + Uri.EscapeDataString("Print360 v" + Surum.V + " - " + Environment.MachineName))
            { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log("Posta programi acilamadi: " + Ortak.HataDetayi(ex));
            try
            {   // Posta istemcisi yoksa adresi panoya kopyala ve bildir
                System.Windows.Forms.Clipboard.SetText(EPOSTA);
                System.Windows.Forms.MessageBox.Show(
                    "Posta programi acilamadi.\r\nAdres panoya kopyalandi:\r\n\r\n" + EPOSTA,
                    "Print360", System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Information);
            }
            catch { }
        }
    }

    // --- Arayuzun okudugu canli durum (dongular gunceller) ---
    static bool durumOk;                 // sunucuya ulasilabiliyor mu
    static string durumMetin = "Baglanti bekleniyor...";
    static string durumKanal = "";       // "RDP Virtual Channel" | "HTTPS https://..."
    static DateTime durumZaman;          // son basarili temas
    static string sonYaziciRapor = "";   // HeartbeatLoop'ta uretilen WMI raporu (cache)
    static bool rdpAcik;                 // su an aktif RDP oturumu var mi (RdpIzleyici gunceller)
    static int sunucuBagli;              // su an ulasilabilen sunucu sayisi (tepsi ipucunda gosterilir)
    // Is cekme hatalari: ilk hata ANINDA, ayni hata tekrarlanirsa sayilir, hata
    // degisince ya da duzelince ozet yazilir (bkz. TekrarFiltresi).
    // SUNUCU BASINA ayri filtre: tek filtre, iki sunucu SIRAYLA hata verince
    // mesajlar her seferinde "degistigi" icin hicbir tekrari bastiramiyordu
    // (testte 40 basarisiz yoklama = 40 satir; gunde on binlerce satir).
    static readonly Dictionary<string, TekrarFiltresi> isHatalari = new Dictionary<string, TekrarFiltresi>(StringComparer.OrdinalIgnoreCase);
    static TekrarFiltresi IsHatasi(string baseUrl)
    {
        lock (isHatalari)
        {
            TekrarFiltresi f;
            if (!isHatalari.TryGetValue(baseUrl ?? "", out f)) { f = new TekrarFiltresi(); isHatalari[baseUrl ?? ""] = f; }
            return f;
        }
    }
    // Dosya surekli "hazir degil" sayiliyorsa bir kez bildir (bkz. TakilmaIzleyici).
    static readonly TakilmaIzleyici takilma = new TakilmaIzleyici();
    // MAKINE KIMLIGI: sunucu, AYNI bilgisayar adinin iki farkli kimlikle
    // baglandigini gorurse uyarir (iki makine ayni kuyrugu paylasir, cikti
    // yanlis makineden cikar).
    //
    // Yalnizca diskteki rastgele deger (kimlik.txt) YETMEZ: bu ozelligin hedefi
    // KLONLANMIS imajlardir ve klonlanan diskte kimlik.txt de aynen kopyalanir -
    // yani tespit tam da tasarlandigi durumda calismazdi. Bu yuzden donanim
    // kimligi (SMBIOS UUID) ile birlestirilir: klon disk ayni, donanim farkli.
    // Ucuz anakartlarda UUID hepsi ayni (FFFF...) olabilir; o zaman da disk
    // degeri farkli olacagindan ayrim yine yapilir. Ikisi birden ayniysa
    // tespit edilemez - yanlis alarm degil, yalnizca kacirma olur.
    // Ham UUID sunucuya gonderilmez; yalnizca ozeti (SHA-256, 32 hane).
    static string _kurulumKimligi;
    // SIFRESIZ ISTEMCI ACIGI: sifre kurulumda istege baglidir. Sifresiz makine sunucuya kaydolmuyor
    // ve adini bilen herkes o makinenin isini indirebiliyordu. Sifre yoksa bu kuruluma ozel,
    // kimlik.txt'den turetilen bir anahtar gonderilir; sunucu ilk temasta kaydeder.
    internal static string IstemciAnahtari(Dictionary<string, string> cfg)
    {
        string k = cfg.ContainsKey("ClientKey") ? cfg["ClientKey"].Trim() : "";
        if (k.Length > 0) return k;
        string iid = KurulumKimligi();
        string gizli = "";
        try { gizli = File.ReadAllText(Path.Combine(baseDir, "kimlik.txt")).Trim(); } catch { }
        if (gizli.Length == 0) return "";   // kimlik yazilamadiysa eski davranis
        using (var sha = System.Security.Cryptography.SHA256.Create())
        {
            var b = sha.ComputeHash(Encoding.UTF8.GetBytes(gizli + "|print360-anahtar|" + iid));
            return string.Concat(b.Select(x => x.ToString("x2")));
        }
    }

    static string KurulumKimligi()
    {
        if (_kurulumKimligi != null) return _kurulumKimligi;
        string disk = "";
        string yol = Path.Combine(baseDir, "kimlik.txt");
        try
        {
            if (File.Exists(yol)) disk = File.ReadAllText(yol).Trim();
            if (disk.Length < 16) { disk = Guid.NewGuid().ToString("N"); File.WriteAllText(yol, disk); }
        }
        catch { }
        string donanim = "";
        try
        {
            using (var ara = new System.Management.ManagementObjectSearcher("SELECT UUID FROM Win32_ComputerSystemProduct"))
                foreach (System.Management.ManagementObject o in ara.Get()) { donanim = Convert.ToString(o["UUID"]) ?? ""; break; }
        }
        catch { }
        if (disk.Length == 0 && donanim.Length == 0) return _kurulumKimligi = "";
        using (var sha = System.Security.Cryptography.SHA256.Create())
        {
            var b = sha.ComputeHash(Encoding.UTF8.GetBytes(disk + "|" + donanim.Trim().ToUpperInvariant()));
            var sb = new StringBuilder();
            for (int i = 0; i < 16; i++) sb.Append(b[i].ToString("x2"));
            return _kurulumKimligi = sb.ToString();
        }
    }

    // Sunucuya ulasilamadiysa ve bu adres icin Windows vekil ayari varsa diger
    // yolu (dogrudan <-> vekil) dene; degisikligi gunluge yaz.
    static void YoluDegerlendir(string baseUrl, Exception ex)
    {
        try
        {
            var wex = ex as WebException;
            if (wex == null) return;
            int kod = 0;
            var r = wex.Response as HttpWebResponse;
            try { if (r != null) kod = (int)r.StatusCode; } catch { }
            // Yanit Print360'in KENDISINDEN geldiyse (X-Print360 basligi) yol sorunu yoktur:
            // 403 sifre reddidir, vekil degistirmek anlamsiz (eskiden yol bosuna degisiyordu).
            bool bizden = false;
            try { bizden = r != null && r.Headers["X-Print360"] != null; } catch { }
            if (bizden) return;
            string m = Ortak.VekilDegerlendir(new Uri(baseUrl), wex.Status, kod);
            if (m != null) Log(m);
            else if (SunucuSagligi.UlasilamamaMi(wex.Status)
                     || (SunucuSagligi.BaglantiKapandiMi(wex.Status) && !BilinenAdres(baseUrl)))
            {
                // Yol degismediyse (vekil yok ya da iki yol da denendi) sunucu bekleme suresine girer.
                string vpn = VpnIpucu(baseUrl);
                string b = saglik.Basarisiz(baseUrl, wex.Status + (vpn.Length > 0 ? " | " + vpn : ""));
                if (b != null) Log(b);
            }
        }
        catch { }
    }

    // Baglanti hatasini INSAN DILINE cevir: sebep + nereye bakilacagi (Ortak.BaglantiHatasiAcikla).
    static string HataAcikla(Exception ex) { return Ortak.BaglantiHatasiAcikla(ex, Environment.MachineName); }

    // Ulasilamama hatasinda once VPN durumu soylenir (en olasi sebep ise).
    static string HataAcikla(Exception ex, string url)
    {
        var w = ex as WebException;
        string not = w != null && SunucuSagligi.UlasilamamaMi(w.Status) ? VpnIpucu(url) : "";
        return (not.Length > 0 ? not + " | " : "") + HataAcikla(ex);
    }

    // Bagdastirici listesini okumak 250+ ms surer ve hata yolunu yavaslatirdi. Okuma ARKA PLANDA
    // yapilir, hata yolu hic beklemez: 30 sn'den eskiyse ya da ag degistiyse tazelenir. Ilk
    // okuma bitene kadar ipucu verilmez (hatanin kendisi yine yazilir).
    static readonly object agKilit = new object();
    static List<string> agYerelIpler;
    static int agVpnSayisi;
    static DateTime agZamani = DateTime.MinValue;

    static bool agTazeleniyor;

    static void AgDurumunuTazele()
    {
        try
        {
            var yerel = new List<string>();
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                if (n.OperationalStatus == OperationalStatus.Up)
                    foreach (var a in n.GetIPProperties().UnicastAddresses)
                        if (a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) yerel.Add(a.Address.ToString());
            int vpn = RdpAlgilama.AcikVpnler().Count;
            lock (agKilit) { agYerelIpler = yerel; agVpnSayisi = vpn; agZamani = DateTime.Now; }
        }
        catch { }
        finally { lock (agKilit) agTazeleniyor = false; }
    }

    static string VpnIpucu(string url)
    {
        lock (agKilit)
        {
            if (!agTazeleniyor && (agYerelIpler == null || (DateTime.Now - agZamani).TotalSeconds >= 30))
            {
                agTazeleniyor = true;
                new Thread(AgDurumunuTazele) { IsBackground = true }.Start();
            }
            return agYerelIpler == null ? "" : RdpAlgilama.VpnIpucu(url, agYerelIpler, agVpnSayisi);
        }
    }

    static DateTime sonSurumUyarisi = DateTime.MinValue;   // "sunucu eski surumde" uyarisini kisitlar
    static string sonTekrarEdenIs;                      // sunucunun tekrar verdigi is (dongu korumasi)
    static DateTime sonTekrarUyari = DateTime.MinValue;
    static bool sonBildirilen;           // en son balon bildirimi yapilan durum
    static bool bildirimBasladi;         // ilk bildirim yapildi mi

    // Baglanti durumu degisince kullaniciyi tepsiden bilgilendir (bagli <-> kopuk).
    // Ayni durum tekrar ederse balon gosterilmez; tepsi ipucu her zaman guncellenir.
    static DateTime sonBaglantiBildirimi = DateTime.MinValue;

    // kisaBilgi: balonda gosterilecek KISA metin (uzun aciklama yalniz log/arayuzde)
    static void DurumBildir(bool ok, string baslik, string mesaj, string kisaBilgi = null)
    {
        if (string.IsNullOrEmpty(kisaBilgi)) kisaBilgi = mesaj;
        try
        {
            durumOk = ok;
            if (tepsi == null) return;   // arayuz kapaliysa (Arayuz=0) sessiz gec
            // Tepsi ipucu ve balon arayuz is parcacigina aittir (bkz. Bildir)
            var s = senkron;
            Action ipucuYaz = delegate { TepsiIpucuGuncelle(); };
            if (s != null && s.IsHandleCreated && s.InvokeRequired) s.BeginInvoke(ipucuYaz);
            else ipucuYaz();

            if (bildirimBasladi && ok == sonBildirilen) return;   // durum degismedi
            bool ilkDurum = !bildirimBasladi;
            sonBildirilen = ok; bildirimBasladi = true;
            Log((ok ? "BAGLANTI KURULDU: " : "BAGLANTI KESILDI: ") + mesaj);

            // GURULTU AZALTMA: kullanici surekli bildirimle rahatsiz edilmesin.
            //  - BAGLANDI  -> KISA bilgi balonu (3 sn)
            //  - KOPTU     -> BALON YOK; yalnizca log + tepsi ipucu + arayuz rengi
            //    (baglanti dalgalandiginda arka arkaya uyari cikmasi engellenir)
            //  - Ayrica ayni bilgi 10 dk icinde tekrar gosterilmez.
            if (!ok) return;
            if (!ilkDurum && (DateTime.Now - sonBaglantiBildirimi).TotalMinutes < 10) return;
            sonBaglantiBildirimi = DateTime.Now;
            Bildir("Baglandi", kisaBilgi, true);
        }
        catch { }
    }

    // VC modu: Print360.ini'de VCMode=1 ise onay/sayac/heartbeat HTTPS yerine
    // RDP sanal kanalindan gider (IP/port/HTTPS ayari gerekmez).
    // Mekanizma: mesaj vc-outbox'a .msg olarak birakilir; mstsc icindeki
    // Print360.VC.dll onu kanala yazar; sunucu VChannel.DinlemeyeBasla ile okur.
    // VCMode:  auto (VARSAYILAN) | 1 (zorla VC) | 0 (zorla HTTPS)
    //
    // auto = TAM KANAL MANTIGI, ama tahmine dayanmaz:
    //   mstsc icindeki Print360.VC.dll kanal acilinca
    //   C:\Print360\vc-outbox\.vc-aktif isaret dosyasini olusturur,
    //   kanal kapaninca siler. Isaret varsa her sey RDP kanalindan gider
    //   (IP/port/HTTPS gerekmez); yoksa otomatik HTTPS'e dusulur.
    //   Boylece eklenti kurulu olmayan makinede sistem sessizce olmez.

    // ============================================================
    //  RDP EKLENTI SAGLIK DENETIMI  (her aciliste)
    //  mstsc.exe, AddIns altinda kayitli DLL'i acilirken YUKLER. Kayit
    //  varken dosya yoksa (yarim kaldirma, dosyanin silinmesi, virus
    //  tarayicinin karantinaya almasi) UZAK MASAUSTU HIC ACILMAZ.
    //  Bu, kullanicinin Print360 ile iliskilendirmeyecegi bir arizadir.
    //  Bu yuzden ajan her aciliste kaydi dogrular ve bozuksa TEMIZLER.
    // ============================================================
    // RDP KANAL EKLENTISINI GUNCELLE. Otomatik guncelleme yalnizca bu exe'yi degistirir; eklenti
    // (Print360.VC.dll) eski kalirdi. Eski eklentideki bellek hatasi mstsc'yi cokertiyordu, bu
    // yuzden duzeltilmis eklenti exe'nin ICINDE tasinir (imza onu da kapsar) ve acilista
    // kurulu olanla karsilastirilir.
    internal static byte[] GomuluEklenti()
    {
        using (var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("Print360.VC.dll"))
        {
            if (s == null) return null;
            var b = new byte[s.Length]; int o = 0, n;
            while (o < b.Length && (n = s.Read(b, o, b.Length - o)) > 0) o += n;
            return b;
        }
    }

    static void RdpEklentisiniGuncelle()
    {
        try
        {
            string sonuc = Ortak.DllDegistir(Path.Combine(baseDir, "Print360.VC.dll"), GomuluEklenti());
            if (sonuc == "degisti")
                Log("RDP kanal eklentisi GUNCELLENDI (mstsc cokmesine yol acan bellek hatasi duzeltildi). "
                  + (RdpSurecleri().Count > 0 ? "ACIK UZAK MASAUSTU PENCERELERI eski eklentiyle calisiyor: kapatip yeniden acin." : "Yeni acilan uzak masaustu pencereleri yeni eklentiyi kullanir."));
        }
        catch (Exception ex) { Log("RDP kanal eklentisi guncellenemedi: " + Ortak.HataDetayi(ex)); }
    }

    // Son 7 gunde uzak masaustu istemcisinin cokme kayitlari (Windows olay gunlugu).
    internal static List<string> RdpCokmeleri()
    {
        var l = new List<string>();
        try
        {
            using (var g = new EventLog("Application"))
            {
                DateTime sinir = DateTime.Now.AddDays(-7);
                for (int i = g.Entries.Count - 1, bakilan = 0; i >= 0 && bakilan < 4000 && l.Count < 5; i--, bakilan++)
                {
                    EventLogEntry e;
                    try { e = g.Entries[i]; } catch { continue; }
                    if (e.TimeGenerated < sinir) break;
                    if (e.EntryType != EventLogEntryType.Error || (e.Source != "Application Error" && e.Source != "Application Hang")) continue;
                    string m = e.Message ?? "";
                    if (m.IndexOf("mstsc", StringComparison.OrdinalIgnoreCase) < 0 && m.IndexOf("Print360", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    l.Add(e.TimeGenerated.ToString("yyyy-MM-dd HH:mm:ss") + "  " + string.Join(" | ",
                        m.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Take(7).Select(x => x.Trim()).ToArray()));
                }
            }
        }
        catch (Exception ex) { l.Add("(olay gunlugu okunamadi: " + ex.Message + ")"); }
        return l;
    }

    static void RdpEklentiSagligi()
    {
        string[] koklar = {
            @"SOFTWARE\Microsoft\Terminal Server Client\Default\AddIns\Print360",
            @"SOFTWARE\WOW6432Node\Microsoft\Terminal Server Client\Default\AddIns\Print360"
        };
        foreach (string kok in koklar)
        {
            try
            {
                string yol = null;
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(kok))
                    if (k != null) yol = Convert.ToString(k.GetValue("Name"));
                if (string.IsNullOrEmpty(yol)) continue;
                if (File.Exists(yol)) continue;

                // Kayit var, dosya yok -> RDP acilmayabilir. Kaydi kaldir.
                string ust = kok.Substring(0, kok.LastIndexOf(Path.DirectorySeparatorChar));
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(ust, true))
                    if (k != null)
                    {
                        k.DeleteSubKeyTree("Print360", false);
                        Log("ONARIM: RDP eklenti kaydi bozuktu (dosya yok: " + yol + "). "
                          + "Kayit kaldirildi - uzak masaustu artik normal acilir.");
                    }
            }
            catch (Exception ex) { Log("RDP eklenti denetimi: " + Ortak.HataDetayi(ex)); }
        }
    }

    static bool VcAcik(Dictionary<string, string> cfg)
    {
        string m = cfg.ContainsKey("VCMode") ? cfg["VCMode"].Trim().ToLowerInvariant() : "auto";
        if (m == "0") return false;
        if (m == "1") return true;          // zorla (tanilama icin)
        return VcEtkin() && VcKanalCalisiyor();          // auto
    }

    // RDP KANALI VARSAYILAN OLARAK KAPALI. Kanal, isi ONAYSIZ ve YEDEKSIZ tasiyan tek yoldu
    // (sunucu "gonderdim" sayiyor, istemciye ulasmayan is kayboluyordu) ve eklentisi uzak
    // masaustu istemcisinin icinde calisiyordu. HTTPS kuyrugu onayli ve kaliciidir; VPN
    // uzerinden de calisir. Kanal yalnizca vc-etkin.txt varsa (kurulumda --vc 1) kullanilir.
    static bool VcEtkin() { return File.Exists(Path.Combine(baseDir, "vc-etkin.txt")); }

    // Kanal kapaliyken eski eklentiden kalan isaret ve mesajlari temizle: isaret kalirsa
    // istemci kanali acik sanip HTTPS'i seyrek yoklardi.
    static void VcKalintisiniTemizle()
    {
        if (VcEtkin()) return;
        try
        {
            string isaret = Path.Combine(vcOutbox, ".vc-aktif");
            if (File.Exists(isaret)) { File.Delete(isaret); Log("RDP kanali kapali: eski kanal isareti silindi, isler HTTPS ile alinacak."); }
        }
        catch { }
    }

    // Kanal gercekten ayakta mi? (isaret dosyasi + outbox tikanmamis)
    static bool VcKanalCalisiyor()
    {
        try
        {
            if (!File.Exists(Path.Combine(vcOutbox, ".vc-aktif"))) return false;
            // Eklenti mesajlari tuketmiyorsa (birikme varsa) kanali saglikli sayma
            return Directory.GetFiles(vcOutbox, "*.msg").Length <= 3;
        }
        catch { return false; }
    }

    // Ters protokol (istemci->sunucu):  [turUzunlugu:4 LE][tur][veriUzunlugu:4 LE][veri]
    static void VcYaz(string tur, string veri)
    {
        try
        {
            Directory.CreateDirectory(vcOutbox);
            byte[] t = Encoding.UTF8.GetBytes(tur);
            byte[] v = Encoding.UTF8.GetBytes(veri ?? "");
            using (var ms = new MemoryStream())
            {
                ms.Write(BitConverter.GetBytes(t.Length), 0, 4);
                ms.Write(t, 0, t.Length);
                ms.Write(BitConverter.GetBytes(v.Length), 0, 4);
                ms.Write(v, 0, v.Length);
                // Atomik birak: eklenti yalnizca tam .msg gorur (.tmp -> rename)
                string ad = Guid.NewGuid().ToString("N");
                string tmp = Path.Combine(vcOutbox, ad + ".tmp");
                string son = Path.Combine(vcOutbox, ad + ".msg");
                File.WriteAllBytes(tmp, ms.ToArray());
                File.Move(tmp, son);
            }
        }
        catch (Exception ex) { Log("VC outbox yazilamadi (" + tur + "): " + Ortak.HataDetayi(ex)); }
    }

    // HTTPS: TLS 1.2 + self-signed sertifika kabulu.
    // Print360.ini'de CertHash tanimliysa yalnizca o parmak izine sahip sertifika kabul edilir (pinning).
    static void TlsHazirla()
    {
        System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
        System.Net.ServicePointManager.ServerCertificateValidationCallback = (snd, cert, chain, err) =>
        {
            try
            {
                var cfg = ReadIni();
                string pin = cfg.ContainsKey("CertHash") ? cfg["CertHash"].Replace(" ", "").Replace(":", "").Trim() : "";
                if (pin.Length > 0)
                    return cert.GetCertHashString().Equals(pin, StringComparison.OrdinalIgnoreCase);
                return true; // pin yoksa self-signed kabul (kanal yine sifreli)
            }
            catch { return false; }
        };
    }

    // Arayuz (tepsi, pencereler, pano) ANA is parcaciginda calisir: STA olmali. Oznitelik eskiden
    // yanlislikla TlsHazirla()'nin ustundeydi; Main MTA calisiyor, pano islemleri hata veriyordu.
    [STAThread]
    static void Main()
    {
        TlsHazirla();
        // TANI PAKETI (komut satiri): ajan calisiyor olsa da calisir.
        //   Print360.ClientAgent.exe --tani            -> masaustune zip, sonunda yolunu gosterir
        //   Print360.ClientAgent.exe --tani --sessiz   -> pencere gostermez (BT uzaktan calistirir)
        //   Print360.ClientAgent.exe --hata-ayiklama ac|kapat
        var argv = Environment.GetCommandLineArgs();
        if (argv.Any(a => a.Equals("--tani", StringComparison.OrdinalIgnoreCase)))
        {
            bool sessiz = argv.Any(a => a.Equals("--sessiz", StringComparison.OrdinalIgnoreCase));
            try
            {
                string z = TaniPaketiOlustur(null);
                if (!sessiz) System.Windows.Forms.MessageBox.Show("Tani paketi olusturuldu:\r\n\r\n" + z
                    + "\r\n\r\nBu dosyayi destek icin gonderin. Belge icerikleri pakete DAHIL DEGILDIR.", "Print360");
            }
            catch (Exception ex)
            {
                Log("Tani paketi olusturulamadi: " + ex);
                if (!sessiz) System.Windows.Forms.MessageBox.Show("Tani paketi olusturulamadi:\r\n" + ex.Message, "Print360");
            }
            return;
        }
        int ha = Array.FindIndex(argv, a => a.Equals("--hata-ayiklama", StringComparison.OrdinalIgnoreCase));
        if (ha >= 0)
        {
            bool ac = ha + 1 >= argv.Length || !argv[ha + 1].Equals("kapat", StringComparison.OrdinalIgnoreCase);
            string h = Ortak.HataAyiklamaAyarla(ac, TimeSpan.FromHours(24));
            Log(h == null ? "Hata ayiklama modu komut satirindan " + (ac ? "ACILDI (24 saat)" : "KAPATILDI") : "Hata ayiklama modu degistirilemedi: " + h);
            return;
        }

        bool created;
        using (var mx = new Mutex(true, "Print360ClientAgent", out created))
        {
            // Zaten calisiyorsa: calisan ornege "durum penceresini ac" sinyali gonder
            // (kullanici kisayola/exe'ye tekrar tikladiginda arayuz acilsin).
            if (!created) { GosterSinyaliGonder(); return; }
            Directory.CreateDirectory(jobsDir);
            Directory.CreateDirectory(doneDir);
            Directory.CreateDirectory(failedDir);
            Directory.CreateDirectory(Path.Combine(baseDir, "logs"));
            Directory.CreateDirectory(Path.Combine(baseDir, "stats"));
            Log("Ajan basladi (v" + Surum.Etiket + "). Izlenen klasor: " + jobsDir
                + " | bilgisayar: " + Environment.MachineName + " | kullanici: " + Environment.UserName);
            BaslangicDenetimi();
            KimlikDenetimi();
        RdpEklentiSagligi();   // bozuk kayit RDP'yi actirmaz - onar
        RdpEklentisiniGuncelle();
        VcKalintisiniTemizle();
            VarsayilanYaziciyiKurDefaults();   // istemcide her zaman bir varsayilan bulunsun
            new Thread(RdpIzleyici) { IsBackground = true }.Start();   // RDP acilir acilmaz algila
            sonVpnDurumu = string.Join(", ", RdpAlgilama.AcikVpnler().ToArray());
            NetworkChange.NetworkAddressChanged += delegate { AgDegisti(); };   // VPN baglandi/koptu
            new Thread(SunucuAramaDongusu) { IsBackground = true }.Start();     // VPN'de sunucu ara
            new Thread(HeartbeatLoop) { IsBackground = true }.Start();
            new Thread(JobPollLoop) { IsBackground = true }.Start();
            new Thread(UpdateLoop) { IsBackground = true }.Start();

            // Arayuz (tepsi simgesi + durum penceresi). Print360.ini'de Arayuz=0 ise
            // eski sessiz davranis korunur (is dongusu ana thread'de calisir).
            var cfg0 = ReadIni();
            bool arayuz = !cfg0.ContainsKey("Arayuz") || cfg0["Arayuz"].Trim() != "0";
            if (arayuz)
            {
                new Thread(IsDongusu) { IsBackground = true }.Start();
                ArayuzuCalistir();   // mesaj dongusu - burada bloklar
            }
            else IsDongusu();
        }
    }

    // Jobs klasorunu izleyip basan ana is dongusu.
    static void IsDongusu()
    {
        while (true)
        {
            try
            {
                var dosyalar = Directory.GetFiles(jobsDir)
                         .Where(f => !f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(f => f).ToList();
                // TOPLU HAZIRLIK DENETIMI: eskiden HER dosya icin ayri 500 ms bekleniyordu
                // (20 islik bir yigin 10 sn bekliyordu). Boyutlar bir kez olculur, tek
                // 500 ms beklenir, sonra hepsi birlikte denetlenir.
                var sebepler = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var hazirlar = new HashSet<string>(HazirOlanlar(dosyalar, sebepler), StringComparer.OrdinalIgnoreCase);
                foreach (var f in dosyalar)
                {
                    string sebep;
                    if (!hazirlar.Contains(f))
                    {
                        sebepler.TryGetValue(f, out sebep);
                        if (sebep == null) sebep = "hazir degil";
                        Ayr("Is henuz hazir degil: " + Path.GetFileName(f) + " | " + sebep);
                        string m = takilma.HazirDegil(f, sebep);
                        if (m != null) Log("UYARI: " + m);
                        continue;
                    }
                    string c = takilma.Hazir(f);
                    if (c != null) Log(c);
                    // YARIM/BOZUK DOSYA yaziciya gonderilmez: anlamsiz hata ya da bozuk sayfa cikardi.
                    string bozuk;
                    if (!Ortak.DosyaButunMu(f, out bozuk))
                    {
                        Basarisiz(f, Path.GetFileName(f), "-", "YARIM/BOZUK DOSYA - " + bozuk);
                        continue;
                    }
                    PrintJob(f);
                }
                takilma.Temizle(dosyalar);
                Prune();
            }
            catch (Exception ex) { Log("HATA: " + Ortak.HataDetayi(ex)); }
            Thread.Sleep(2000);
        }
    }

    // Birden fazla dosyayi TEK beklemeyle denetler. Hazir olanlari doner;
    // hazir olmayanlarin sebebi 'sebepler'e yazilir.
    static List<string> HazirOlanlar(List<string> dosyalar, Dictionary<string, string> sebepler)
    {
        var hazir = new List<string>();
        if (dosyalar == null || dosyalar.Count == 0) return hazir;
        var ilk = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in dosyalar)
        {
            try
            {
                long b = new FileInfo(f).Length;
                if (b == 0) { if (sebepler != null) sebepler[f] = "dosya bos (0 bayt) - yazilmaya devam ediyor ya da aktarim kopmus"; continue; }
                ilk[f] = b;
            }
            catch (Exception ex) { if (sebepler != null) sebepler[f] = "dosya okunamadi: " + ex.Message; }
        }
        if (ilk.Count == 0) return hazir;
        Thread.Sleep(500);
        foreach (var kv in ilk)
        {
            try
            {
                long b = new FileInfo(kv.Key).Length;
                if (b != kv.Value) { if (sebepler != null) sebepler[kv.Key] = "boyutu degisiyor (" + kv.Value / 1024 + " -> " + b / 1024 + " KB) - hala yaziliyor"; continue; }
                using (File.Open(kv.Key, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                hazir.Add(kv.Key);
            }
            catch (Exception ex) { if (sebepler != null) sebepler[kv.Key] = "dosya kilitli ya da erisilemiyor: " + ex.Message; }
        }
        return hazir;
    }

    // Dosya islenmeye hazir mi? Degilse SEBEBI doner (takilma bildirimi icin).
    static bool HazirMi(string path, out string sebep)
    {
        sebep = null;
        try
        {
            long s1 = new FileInfo(path).Length;
            if (s1 == 0) { sebep = "dosya bos (0 bayt) - yazilmaya devam ediyor ya da aktarim kopmus"; return false; }
            Thread.Sleep(500);
            long s2 = new FileInfo(path).Length;
            if (s2 != s1) { sebep = "boyutu degisiyor (" + s1 / 1024 + " -> " + s2 / 1024 + " KB) - hala yaziliyor"; return false; }
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
            return true;
        }
        catch (Exception ex) { sebep = "dosya kilitli ya da erisilemiyor: " + ex.Message; return false; }
    }

    // ------------------------------------------------------------------
    // BASLANGIC DENETIMI: ajan her acilista once ortami sinar ve gordugu
    // her sorunu ACIKCA yazar. Eskiden bu sorunlar ilk iste, belirsiz bir
    // hata olarak ya da hic gorunmeden ortaya cikiyordu.
    //   - klasor izinleri ve bos disk alani
    //   - onceki oturumdan YARIM KALAN yazdirma (ajan baski sirasinda kapandi)
    //   - YARIM KALAN indirme (baglanti aktarim sirasinda koptu)
    //   - bilgisayar adinin degismesi
    // ------------------------------------------------------------------
    const string BaskiIsareti = ".basiliyor.tmp";

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool WTSQuerySessionInformation(IntPtr hServer, int sessionId, int wtsInfoClass,
                                                  out IntPtr ppBuffer, out uint pBytesReturned);
    [DllImport("wtsapi32.dll")]
    static extern void WTSFreeMemory(IntPtr pMemory);

    // ------------------------------------------------------------------
    // AJAN KIMLIK DENETIMI. Ajan, OTURUMU ACAN kullanici olarak ve yukseltilmemis
    // calismalidir: yazicilar (ozellikle ag yazicilari) ve varsayilan yazici
    // kullaniciya ozeldir. Kurulum "Yonetici olarak calistir" ile ya da baska
    // bir (BT) hesabiyla yapildiginda ajan o hesapla basliyordu; cikti yanlis
    // yaziciya gidiyor ya da "yazici yok" deniyordu. Sessiz kalmasin.
    // ------------------------------------------------------------------
    static void KimlikDenetimi()
    {
        try
        {
            string oturumSahibi = "";
            IntPtr b; uint n;
            if (WTSQuerySessionInformation(IntPtr.Zero, -1, 5 /*WTSUserName*/, out b, out n))
                try { oturumSahibi = (Marshal.PtrToStringUni(b) ?? "").Trim(); } finally { WTSFreeMemory(b); }
            string ben = Environment.UserName;
            if (oturumSahibi.Length > 0 && !oturumSahibi.Equals(ben, StringComparison.OrdinalIgnoreCase))
                Log("UYARI: AJAN YANLIS KULLANICIYLA CALISIYOR: ajan '" + ben + "' hesabiyla, oturum ise '" + oturumSahibi
                    + "' kullanicisina ait. Yazicilar ve varsayilan yazici '" + ben + "' hesabinindir; cikti yanlis yaziciya "
                    + "gidebilir. Oturumu kapatip acin (ajan oturum acilisinda dogru kullaniciyla baslar).");
            bool yuksek = new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
                          .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            if (yuksek)
                Log("UYARI: AJAN YONETICI YETKISIYLE (yukseltilmis) CALISIYOR. Gerekli degil; kullanicinin ag yazicilari "
                    + "gorunmeyebilir. Oturumu kapatip acin.");
        }
        catch (Exception ex) { Log("Kimlik denetimi yapilamadi: " + Ortak.HataDetayi(ex)); }
    }

    static void BaslangicDenetimi()
    {
        int sorun = 0;
        try
        {
            foreach (var m in Ortak.KlasorDenetle(new[] { baseDir, jobsDir, doneDir, failedDir,
                                                          Path.Combine(baseDir, "logs"), Path.Combine(baseDir, "stats") }))
            {
                Log("BASLANGIC SORUNU: " + m);
                sorun++;
            }
            if (sorun > 0)
                Bildir("Print360 klasor sorunu", sorun + " sorun bulundu; ayrinti: C:\\Print360\\logs\\client.log", false);
        }
        catch (Exception ex) { Log("Klasor denetimi yapilamadi: " + Ortak.HataDetayi(ex)); }

        try
        {
            // 1) Yazdirilirken kapanan isler (isaret dosyasi kaldi)
            foreach (var isaret in Directory.GetFiles(jobsDir, "*" + BaskiIsareti))
            {
                // Baska bir oturumdaki ajan bu isi SU AN basiyorsa isaret kilitlidir: dokunma.
                try { using (new FileStream(isaret, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } }
                catch (IOException) { continue; }
                string isDosyasi = isaret.Substring(0, isaret.Length - BaskiIsareti.Length);
                string zaman = "";
                try { zaman = File.ReadAllText(isaret).Trim(); } catch { }
                Log("YARIM KALDI: " + Path.GetFileName(isDosyasi) + " yazdirilirken ajan kapandi"
                    + (zaman.Length > 0 ? " (baski baslangici " + zaman + ")" : "")
                    + (File.Exists(isDosyasi) ? " - YENIDEN YAZDIRILACAK; yazici ilk denemeyi almissa CIKTI IKI KEZ GELEBILIR"
                                              : " - is dosyasi yok, yeniden denenmeyecek"));
                try { File.Delete(isaret); } catch { }
                sorun++;
            }
            // 2) Yarim kalan indirmeler (onay gonderilmedigi icin is sunucuda bekliyor)
            foreach (var tmp in Directory.GetFiles(jobsDir, "*.tmp"))
            {
                if (tmp.EndsWith(BaskiIsareti, StringComparison.OrdinalIgnoreCase)) continue;   // baska ajanin is kilidi
                long kb = 0; try { kb = new FileInfo(tmp).Length / 1024; } catch { }
                try { File.Delete(tmp); }
                catch { continue; }   // acik: baska bir oturumdaki ajan su an indiriyor
                Log("YARIM INDIRME silindi: " + Path.GetFileName(tmp) + " (" + kb + " KB) - baglanti aktarim sirasinda kopmus; "
                    + "onay gonderilmedigi icin is sunucuda kuyrukta bekliyor ve yeniden indirilecek");
                sorun++;
            }
        }
        catch (Exception ex) { Log("Yarim is denetimi yapilamadi: " + Ortak.HataDetayi(ex)); }

        // 2b) Onceki oturumdan gonderilememis "basildi" bildirimleri ve RDP kanalinda bekleyen mesajlar
        try
        {
            int b = BekleyenBildirimSayisi();
            if (b > 0)
            {
                Log("ONCEKI OTURUMDAN " + b + " GONDERILEMEMIS 'BASILDI' BILDIRIMI: sunucuya ulasilinca gonderilecek ("
                    + BekleyenBildirimDosyasi + ")");
                sorun++;
            }
            if (Directory.Exists(vcOutbox))
            {
                var eski = new DirectoryInfo(vcOutbox).GetFiles("*.msg").Where(f => f.CreationTime < DateTime.Now.AddHours(-1)).ToList();
                if (eski.Count > 0)
                {
                    Log("RDP KANALINDA BEKLEYEN " + eski.Count + " ESKI MESAJ (en eskisi "
                        + eski.Min(f => f.CreationTime).ToString("yyyy-MM-dd HH:mm") + "): RDP oturumu acilinca iletilir. "
                        + "Uzun sure iletilmiyorsa istemcide RDP eklentisi (Print360.VC.dll) yuklenmiyor olabilir.");
                    sorun++;
                }
            }
        }
        catch { }

        // 3) Bilgisayar adi degisti mi?
        try
        {
            string adDosyasi = Path.Combine(baseDir, "makine-adi.txt");
            string onceki = File.Exists(adDosyasi) ? File.ReadAllText(adDosyasi).Trim() : "";
            if (onceki.Length > 0 && !onceki.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            {
                Log("BILGISAYAR ADI DEGISTI: '" + onceki + "' -> '" + Environment.MachineName + "'. Sunucu bu makineyi "
                    + "kurulum kimliginden taniyip '" + onceki + "' adina bekleyen isleri yeni ada tasir (sunucu "
                    + "2026.10.01 ve ustu). Istemci sifresi yeni ad icin sunucuya yeniden kaydedilir.");
                sorun++;
            }
            if (!onceki.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                File.WriteAllText(adDosyasi, Environment.MachineName);
        }
        catch (Exception ex) { Log("Bilgisayar adi denetimi: " + Ortak.HataDetayi(ex)); }

        Log(sorun == 0 ? "Baslangic denetimi: sorun yok (klasorler yazilabilir, yarim is yok)."
                       : "Baslangic denetimi: " + sorun + " bulgu (yukaridaki satirlar).");
    }

    // ------------------------------------------------------------------
    // YAZICI ANLIK DURUMU. Sorun yoksa null; varsa okunabilir aciklama.
    // Cevrimdisi / kagit / toner / sikisma ve Windows kuyrugunda hataya
    // dusmus isler bildirilir. Eskiden SumatraPDF "basarili" dediyse is
    // "Basildi" sayiliyordu; yazici kagitsizsa cikti Windows kuyrugunda
    // bekliyor, kullanici nedenini bilmiyordu.
    // ------------------------------------------------------------------
    // Yazici durumu 30 sn hatirlanir: WMI sorgusu ~0,5 sn surer ve bir yigindaki
    // her is icin yeniden sorulmasi siradaki isleri geciktiriyordu.
    static readonly Dictionary<string, object[]> yaziciDurumOnbellek = new Dictionary<string, object[]>(StringComparer.OrdinalIgnoreCase);
    static string YaziciDurumuOnbellekli(string ad)
    {
        lock (yaziciDurumOnbellek)
        {
            object[] k;
            if (yaziciDurumOnbellek.TryGetValue(ad ?? "", out k) && (DateTime.Now - (DateTime)k[1]).TotalSeconds < 30) return (string)k[0];
        }
        string d = YaziciAnlikDurum(ad);
        lock (yaziciDurumOnbellek) yaziciDurumOnbellek[ad ?? ""] = new object[] { d, DateTime.Now };
        return d;
    }

    const int KUYRUK_IZLEME_SN = 90;

    // Windows yazdirma kuyrugundaki isler: { belge, durum, bekleme (dk) }. Okunamazsa null
    // (bos liste DEGIL: "kuyrukta is yok" ile "bakamadim" karismasin).
    internal static List<string[]> WindowsKuyrugu(string yazici)
    {
        var l = new List<string[]>();
        if (string.IsNullOrEmpty(yazici)) return l;
        try
        {
            using (var js = new System.Management.ManagementObjectSearcher("SELECT Name, Document, JobStatus, Status, TimeSubmitted FROM Win32_PrintJob"))
                foreach (System.Management.ManagementObject j in js.Get())
                {
                    string n = Convert.ToString(j["Name"]);
                    int vi = n.LastIndexOf(',');
                    if (!(vi > 0 ? n.Substring(0, vi).Trim() : n).Equals(yazici, StringComparison.OrdinalIgnoreCase)) continue;
                    string durum = (Convert.ToString(j["JobStatus"]) ?? "").Trim();
                    if (durum.Length == 0) durum = (Convert.ToString(j["Status"]) ?? "").Trim();
                    int dk = 0;
                    try { dk = (int)(DateTime.Now - System.Management.ManagementDateTimeConverter.ToDateTime(Convert.ToString(j["TimeSubmitted"]))).TotalMinutes; } catch { }
                    l.Add(new[] { Convert.ToString(j["Document"]) ?? "", durum.Length > 0 ? durum : "bekliyor", Math.Max(0, dk).ToString() });
                }
        }
        catch (Exception ex) { Ayr("Windows kuyrugu okunamadi: " + ex.Message); return null; }
        return l;
    }

    // Kuyruktaki islerden BU ise ait olanlar. Belge adi Windows'ta dosya adi (yol olabilir) ya da
    // gorunen ad olarak gecer. Baskasinin uzun suren isi bu is takilmis sanilmasin diye
    // eslesmeyen isler SAYILMAZ.
    internal static List<string[]> KuyruktakiIs(List<string[]> kuyruk, string dosya)
    {
        if (kuyruk == null) return null;
        string ad = Path.GetFileNameWithoutExtension(dosya ?? ""), gorunen = GorunenBelgeAdi(dosya ?? "");
        return kuyruk.Where(k => (ad.Length > 0 && k[0].IndexOf(ad, StringComparison.OrdinalIgnoreCase) >= 0)
                              || (gorunen.Length > 0 && k[0].IndexOf(gorunen, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
    }

    internal static string KuyrukTakildiMesaji(string dosya, string yazici, List<string[]> kuyruk, int sn)
    {
        var sb = new StringBuilder("UYARI: CIKTI YAZICIDAN CIKMADI: '" + GorunenBelgeAdi(dosya) + "' " + sn
            + " sn sonra hala Windows kuyrugunda ('" + yazici + "'");
        if (kuyruk != null && kuyruk.Count > 0)
        {
            var en = kuyruk.OrderByDescending(k => { int d; int.TryParse(k[2], out d); return d; }).First();
            sb.Append(", kuyrukta " + kuyruk.Count + " is, en eskisi " + en[2] + " dk, durum: " + en[1]);
        }
        sb.Append("). Print360 isi Windows'a teslim etti; sorun yazici ya da surucude: yazici acik ve bagli mi")
          .Append(" (USB/ag), ag yazicisinin adresi degisti mi? Ayarlar > Yazicilar > '" + yazici + "' > Kuyrugu ac ile bakin;")
          .Append(" takili isleri silip yaziciyi kapatip acin.");
        return sb.ToString();
    }

    static string YaziciAnlikDurum(string ad)
    {
        if (string.IsNullOrEmpty(ad)) return null;
        var sorunlar = new List<string>();
        try
        {
            string wql = ad.Replace("\\", "\\\\").Replace("'", "\\'");
            using (var ps = new System.Management.ManagementObjectSearcher(
                       "SELECT PrinterStatus, DetectedErrorState, WorkOffline FROM Win32_Printer WHERE Name='" + wql + "'"))
                foreach (System.Management.ManagementObject p in ps.Get())
                {
                    int st = 0; try { st = Convert.ToInt32(p["PrinterStatus"]); } catch { }
                    int err = 0; try { err = Convert.ToInt32(p["DetectedErrorState"]); } catch { }
                    bool off = false; try { off = p["WorkOffline"] != null && (bool)p["WorkOffline"]; } catch { }
                    string d = YaziciDurum(st, off);
                    if (off || st == 6 || st == 7) sorunlar.Add(d);
                    string h = YaziciHata(err);
                    if (h.Length > 0 && h != d) sorunlar.Add(h);
                }
            int hatali = 0; string ornek = "";
            using (var js = new System.Management.ManagementObjectSearcher("SELECT Name, JobStatus, Status FROM Win32_PrintJob"))
                foreach (System.Management.ManagementObject j in js.Get())
                {
                    string n = Convert.ToString(j["Name"]);
                    int vi = n.LastIndexOf(',');
                    if (!(vi > 0 ? n.Substring(0, vi).Trim() : n).Equals(ad, StringComparison.OrdinalIgnoreCase)) continue;
                    string js2 = Convert.ToString(j["JobStatus"]) ?? "", st2 = Convert.ToString(j["Status"]) ?? "";
                    string k = (js2 + " " + st2).ToLowerInvariant();
                    if (k.Contains("error") || k.Contains("offline") || k.Contains("paper") || k.Contains("blocked")
                        || k.Contains("intervention") || k.Contains("paused") || k.Contains("degraded"))
                    { hatali++; if (ornek.Length == 0) ornek = (js2.Length > 0 ? js2 : st2).Trim(); }
                }
            if (hatali > 0) sorunlar.Add("Windows kuyrugunda " + hatali + " is hatada (" + ornek + ")");
        }
        catch (Exception ex) { return "yazici durumu okunamadi: " + ex.Message; }
        return sorunlar.Count == 0 ? null : string.Join("; ", sorunlar.ToArray());
    }

    // ------------------------------------------------------------------
    // IS KILIDI. Ayni bilgisayarda iki Windows kullanicisi acikken (hizli
    // kullanici degistirme) her oturumda bir ajan calisir ve ikisi de AYNI
    // jobs klasorunu isler: ayni is iki kez basilabilir, "Yazici sec"
    // penceresi iki kez acilabilir. Isaret dosyasi is boyunca PAYLASIMSIZ acik
    // tutulur: ikinci ajan onu acamaz ve isi birakir. Ajan cokerse Windows
    // kilidi kendisi birakir; bir sonraki acilista "YARIM KALDI" denir.
    // ------------------------------------------------------------------
    static void PrintJob(string file)
    {
        string isaret = file + BaskiIsareti;
        FileStream kilit;
        try { kilit = new FileStream(isaret, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return; }   // baska bir oturumdaki ajan bu isi isliyor
        catch (Exception ex) { Log("UYARI: is kilidi alinamadi (" + Ortak.HataDetayi(ex) + "); is kilitsiz isleniyor: " + Path.GetFileName(file)); kilit = null; }
        try
        {
            if (kilit != null)
            {
                var b = Encoding.ASCII.GetBytes(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " oturum " + Process.GetCurrentProcess().SessionId
                                                + " (" + Environment.UserName + ")");
                kilit.SetLength(0); kilit.Write(b, 0, b.Length); kilit.Flush();
            }
            if (!File.Exists(file)) return;    // kilidi beklerken baska ajan bitirdi
            string bekleyenHedef = IslenmisHedefi(file);
            if (bekleyenHedef != null)
            {
                // Bu is ZATEN islendi (basildi/iptal/hata) ama dosyasi kaldirilamamisti:
                // yeniden basma, yalnizca kaldirmayi dene.
                if (IsiKaldir(file, bekleyenHedef)) Log("Islenmis is dosyasi sonunda kaldirildi: " + Path.GetFileName(file));
                return;
            }
            PrintJobIc(file);
        }
        finally
        {
            if (kilit != null) { try { kilit.Dispose(); } catch { } }
            try { File.Delete(isaret); } catch { }
        }
    }

    static void PrintJobIc(string file)
    {
        var cfg = ReadIni();
        string fname = Path.GetFileName(file);

        // RDP sanal kanalindan da dosya gelir: tur burada da denetlenir, program calistirilmaz
        if (!Ortak.IsDosyasiTuruGecerli(fname))
        {
            Basarisiz(file, fname, "-", "desteklenmeyen dosya turu (yalnizca PDF/XPS yazdirilir)");
            return;
        }

        // Is turu: __PDF -> goruntule/kaydet, __SEC -> yazici sec
        string isTuru = IsAdi.Tur(fname);   // yalnizca '~' oncesi: belge adi ture karismasin
        if (isTuru == "PDF")
        {
            PdfGoruntule(file);
            return;
        }

        string printer = cfg.ContainsKey("Printer") ? cfg["Printer"].Trim() : "";

        // Yazici SUNUCUDA secildi: dosya adina gomulu (__SECTO__<hex>) -> dogrudan ona bas
        if (isTuru == "SECTO")
        {
            string sunucudaSecilen = HexCoz(IsAdi.SectoHex(fname));
            if (sunucudaSecilen.Length > 0) { printer = sunucudaSecilen; Log("Yazici sunucuda secildi: " + printer); }
        }
        else if (isTuru == "SEC")
        {
            Log("Yazici secim penceresi aciliyor: " + fname);
            string secilen = YaziciSec();
            if (secilen == null)
            {
                IsiKaldir(file, Path.Combine(doneDir, fname));
                RecordPrinted(fname, Environment.MachineName + " \\ (secilmedi)", "IPTAL");
                Log("Kullanici yazdirmayi iptal etti: " + fname);
                return;
            }
            printer = secilen;
        }

        // --- Yazici cozumleme: atanan yoksa varsayilana, o da yoksa ilk gercek yaziciya duser ---
        string hedef = GecerliYazici(printer);
        if (hedef == null)
        {
            Basarisiz(file, fname, printer.Length > 0 ? printer : "-", "bu bilgisayarda kullanilabilir yazici yok");
            return;
        }
        if (printer.Length > 0 && !hedef.Equals(printer, StringComparison.OrdinalIgnoreCase))
            Log("UYARI: '" + printer + "' yazicisi bulunamadi; '" + hedef + "' kullanilacak");

        // --- Cift motorlu baski + 3 deneme ---
        string sumatra = cfg.ContainsKey("SumatraPath") ? cfg["SumatraPath"] : Path.Combine(baseDir, "SumatraPDF.exe");
        bool yedekAcik = !cfg.ContainsKey("YedekMotor") || cfg["YedekMotor"].Trim() != "0";
        string sonHata = "";
        bool basarili = false;
        Adim(4, "HEDEF YAZICI", hedef,
             "kisisel oncelik sirasindan secildi; kullanilamazsa yedege dusulur");
        Adim(5, "YAZDIRMA", fname,
             File.Exists(sumatra) ? "SumatraPDF motoru ile basiliyor (en fazla 3 deneme)"
                                  : "SumatraPDF yok; Windows printto motoru denenecek");
        Ayr("Yazici karari: istenen '" + (printer.Length > 0 ? printer : "(ayar yok)") + "' -> secilen '" + hedef
            + "' | kisisel sira: " + string.Join(" > ", KisiselYaziciListesi().ToArray()));
        string onDurum = YaziciDurumuOnbellekli(hedef);
        if (onDurum != null)
            Log("UYARI: YAZICI SORUNLU: '" + hedef + "' | " + onDurum
                + " | is yine de Windows kuyruguna verilecek; sorun giderilince basilir");
        int sayacOnce = BasilanIsSayaci(hedef);
        long boyutKb = 0; try { boyutKb = new FileInfo(file).Length / 1024; } catch { }
        Log("Yazdiriliyor: " + fname + " -> " + hedef + " (" + boyutKb + " KB)");
        // ISARET: ajan baski sirasinda kapanirsa bir sonraki acilista "YARIM KALDI" denir.
        try {
        for (int deneme = 1; deneme <= 3 && !basarili; deneme++)
        {
            var dkron = System.Diagnostics.Stopwatch.StartNew();
            // 1. motor: SumatraPDF (sessiz, guvenilir)
            if (File.Exists(sumatra))
            {
                try
                {
                    using (var p = Process.Start(new ProcessStartInfo
                    {
                        FileName = sumatra,
                        Arguments = "-print-to \"" + hedef + "\" -silent -exit-when-done \"" + file + "\"",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }))
                    {
                        Ayr("Motor: " + sumatra + " -print-to \"" + hedef + "\" (deneme " + deneme + ")");
                        if (!p.WaitForExit(120000)) { try { p.Kill(); } catch { } sonHata = "SumatraPDF zaman asimi"; }
                        else if (p.ExitCode == 0) { basarili = true; Ayr("Motor bitti: cikis 0 (" + dkron.ElapsedMilliseconds + " ms)"); }
                        else sonHata = "SumatraPDF cikis kodu " + p.ExitCode;
                    }
                }
                catch (Exception ex) { sonHata = "SumatraPDF: " + ex.Message; }
            }
            else sonHata = "SumatraPDF bulunamadi (" + sumatra + ")";

            // 2. motor (yedek): Windows 'printto' kanali (Adobe/kurulu PDF uygulamasi)
            if (!basarili && yedekAcik)
            {
                try
                {
                    var psi = new ProcessStartInfo(file)
                    {
                        Verb = "printto",
                        Arguments = "\"" + hedef + "\"",
                        UseShellExecute = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    var pp = Process.Start(psi);
                    if (pp != null) { try { pp.WaitForExit(120000); } catch { } }
                    basarili = true; // shell kabul ettiyse is Windows kuyruguna verildi
                    Log("Yedek motor (printto) kullanildi: " + fname);
                }
                catch (Exception ex) { sonHata += " | printto: " + ex.Message; }
            }
            if (!basarili)
            {
                Log("Deneme " + deneme + "/3 basarisiz (" + dkron.ElapsedMilliseconds + " ms): " + sonHata);
                Thread.Sleep(2000 * deneme);
            }
        }
        }
        finally { }   // is kilidi ve isaret dosyasi PrintJob'da yonetilir
        if (!basarili)
        {
            string sonDurum = YaziciAnlikDurum(hedef);
            Basarisiz(file, fname, YerelEtiket(hedef), sonHata + (sonDurum != null ? " | yazici: " + sonDurum : ""));
            return;
        }

        IsiKaldir(file, Path.Combine(doneDir, fname));
        Adim(6, "WINDOWS'A VERILDI", fname,
             "is Windows yazdirma kuyruguna verildi (yazicidan ciktigi 90 sn izlenir); dosya 'done' klasorune tasindi");
        RecordPrinted(fname, YerelEtiket(hedef));
        Adim(7, "RAPORLANDI", GorunenBelgeAdi(fname),
             "sunucuya 'basildi' bildirildi; panelde sayaclara islenir");
        Log("Windows'a verildi: " + fname + " -> " + hedef + " (yazicidan ciktigi izleniyor)");
        // Is Windows kuyruguna verildi; yazicidan CIKTI MI izlenir. Eskiden yalniz 1,5 sn sonra
        // yazici durumuna bir kez bakiliyordu: yazici "hata" gostermeden is kuyrukta bekleyince
        // (kapali/ag yazicisinin adresi degismis/surucu takili) gunlukte "BASILDI" yaziyor,
        // kagit ise hic cikmiyordu. ARKA PLANDA: siradaki isi geciktirmesin.
        string arkaHedef = hedef, arkaAd = fname;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                Thread.Sleep(1500);
                string sonra = YaziciAnlikDurum(arkaHedef);
                lock (yaziciDurumOnbellek) yaziciDurumOnbellek[arkaHedef] = new object[] { sonra, DateTime.Now };
                if (sonra != null)
                {
                    Log("UYARI: CIKTI WINDOWS KUYRUGUNDA BEKLIYOR: " + arkaAd + " -> '" + arkaHedef + "' | " + sonra);
                    Bildir("Cikti bekliyor", "Yazici: " + arkaHedef + "\r\n" + sonra, false);
                }
                var sw = Stopwatch.StartNew();
                List<string[]> kalan = null;
                while (sw.Elapsed.TotalSeconds < KUYRUK_IZLEME_SN)
                {
                    kalan = KuyruktakiIs(WindowsKuyrugu(arkaHedef), arkaAd);
                    if (kalan == null || kalan.Count == 0) break;
                    Thread.Sleep(5000);
                }
                if (kalan != null && kalan.Count > 0)
                {
                    string m = KuyrukTakildiMesaji(arkaAd, arkaHedef, WindowsKuyrugu(arkaHedef), (int)sw.Elapsed.TotalSeconds);
                    Log(m);
                    Bildir("Cikti yazicidan cikmadi", GorunenBelgeAdi(arkaAd) + "\r\nYazici: " + arkaHedef
                           + "\r\nIs Windows kuyrugunda bekliyor; yaziciyi ve kuyrugunu kontrol edin.", false);
                }
                else
                {
                    // Bildirim ancak BURADA: is kuyruktan cikmadan "yazdirildi" denmez
                    bool? saydi = kalan == null ? null : SayacArtti(arkaHedef, sayacOnce, 3000);
                    string belge = GorunenBelgeAdi(arkaAd);
                    if (kalan == null)
                    {
                        Log("DOGRULANAMADI: '" + belge + "' Windows'a verildi ama kuyruk okunamadi -> " + arkaHedef);
                        Bildir("Windows'a verildi", belge + "  ->  " + arkaHedef, true);
                    }
                    else if (saydi == false)
                    {
                        Log("UYARI: '" + belge + "' kuyruktan CIKTI ama Windows onu 'basildi' SAYMADI -> '" + arkaHedef
                            + "'. Is kuyruktan silinmis ya da iptal edilmis olabilir; kagidi kontrol edin.");
                        Bildir("Kagidi kontrol edin", belge + "\r\nYazici: " + arkaHedef + "\r\nWindows isi basildi saymadi.", false);
                    }
                    else
                    {
                        Log("YAZICIYA ILETILDI: '" + belge + "' -> '" + arkaHedef + "' | Windows kuyrugundan cikti"
                            + (saydi == true ? ", Windows 'basildi' saydi" : " (basilan is sayaci bu yazicida okunamiyor)"));
                        Bildir("Yazdirildi", belge + "  ->  " + arkaHedef, true);
                    }
                }
            }
            catch (Exception ex) { Log("Baski sonucu dogrulanamadi: " + arkaAd + " | " + Ortak.HataDetayi(ex)); }
        });
    }

    // Tepsiden balon bildirim (arayuz kapaliysa sessizce gecer).
    // Yazdirma bitince kullanici sonucu ANINDA gorur; log'a bakmasi gerekmez.
    //
    // ONEMLI: Bu metot ARKA PLAN is parcaciklarindan cagrilir (baski dongusu,
    // kalp atisi). NotifyIcon arayuz is parcacigina aittir; dogrudan cagirmak
    // capraz-thread erisimidir ve balon SESSIZCE gorunmez. Bu yuzden istek
    // 'senkron' penceresi uzerinden arayuz is parcacigina aktarilir.
    static void Bildir(string baslik, string mesaj, bool basarili)
    {
        try
        {
            if (tepsi == null) return;
            Action goster = delegate
            {
                try
                {
                    tepsi.ShowBalloonTip(basarili ? 3000 : 8000, "Print360 - " + baslik, mesaj,
                        basarili ? System.Windows.Forms.ToolTipIcon.Info
                                 : System.Windows.Forms.ToolTipIcon.Error);
                }
                catch { }
            };
            var s = senkron;
            if (s != null && s.IsHandleCreated && s.InvokeRequired) s.BeginInvoke(goster);
            else goster();
        }
        catch { }
    }

    // Kayitlarda yazicinin hangi LOKAL PC'ye ait oldugunu belli et:
    // "MAKINE \ Yazici Adi"  (RDP sunucusundaki 'Print360 - x' sanal yazicisiyla karismaz)
    static string YerelEtiket(string yazici)
    {
        return Environment.MachineName + " \\ " + yazici;
    }

    // Istenen yaziciyi kurulu yazicilarla eslestir (buyuk/kucuk harf duyarsiz);
    // yoksa varsayilan, o da yoksa ilk gercek (sanal olmayan) yazici.
    // ---- KISIYE OZEL YAZICI SECIMI ----
    // Ayni bilgisayarda birden fazla kullanici olabilir ve makinede 5-10 yazici
    // bulunabilir. Her Windows kullanicisi KENDI hedef yazicisini secer; secim
    // burada saklanir. Boylece is "kafasina gore" rastgele bir yaziciya gitmez.
    static string KisiselYaziciDosyasi
    {
        get
        {
            string ad = Environment.UserName;
            foreach (char c in Path.GetInvalidFileNameChars()) ad = ad.Replace(c, '_');
            return Path.Combine(baseDir, "stats", "yazici-" + ad + ".txt");
        }
    }

    // Kullanicinin ONCELIK SIRALI hedef yazici listesi (dosyada her satir bir yazici).
    // 1. sira yoksa/kapaliysa 2. sira denenir, o da yoksa 3. ... Boylece is asla
    // "kafasina gore" baska bir yaziciya gitmez; sira KULLANICININ belirledigidir.
    public static List<string> KisiselYaziciListesi()
    {
        var liste = new List<string>();
        try
        {
            string f = KisiselYaziciDosyasi;
            if (File.Exists(f))
                foreach (var ln in File.ReadAllLines(f, Encoding.UTF8))
                {
                    // Eski surumlerden kalan BOM'u da temizle
                    // Eski surumlerin etiketle kaydettigi adlar da onarilir
                    string s = Ortak.YaziciAdiTemizle(ln.Trim().TrimStart('﻿'));
                    if (s.Length == 0) continue;
                    bool var_ = false;
                    foreach (var x in liste) if (string.Equals(x, s, StringComparison.OrdinalIgnoreCase)) { var_ = true; break; }
                    if (!var_) liste.Add(s);
                }
        }
        catch { }
        return liste;
    }

    public static void KisiselYaziciListesiYaz(List<string> liste)
    {
        try
        {
            Directory.CreateDirectory(Path.Combine(baseDir, "stats"));
            // BOM'suz UTF-8: BOM, ilk satirdaki yazici adinin basina gorunmez bir
            // karakter ekleyip eslesmeyi bozabilir.
            File.WriteAllLines(KisiselYaziciDosyasi, (liste ?? new List<string>()).ToArray(),
                               new UTF8Encoding(false));
            Log("Hedef yazici sirasi (" + Environment.UserName + "): " +
                (liste == null || liste.Count == 0 ? "(Windows varsayilani)" : string.Join(" > ", liste.ToArray())));
        }
        catch (Exception ex) { Log("Yazici sirasi kaydedilemedi: " + Ortak.HataDetayi(ex)); }
    }

    // Yaziciyi 1. siraya al (varsa listeden cikarilip basa eklenir)
    public static void KisiselYaziciBirinciYap(string yazici)
    {
        if (string.IsNullOrEmpty(yazici)) return;
        var l = KisiselYaziciListesi();
        l.RemoveAll(x => string.Equals(x, yazici, StringComparison.OrdinalIgnoreCase));
        l.Insert(0, yazici);
        KisiselYaziciListesiYaz(l);
    }

    // Yedek olarak sona ekle
    public static void KisiselYaziciYedekEkle(string yazici)
    {
        if (string.IsNullOrEmpty(yazici)) return;
        var l = KisiselYaziciListesi();
        foreach (var x in l) if (string.Equals(x, yazici, StringComparison.OrdinalIgnoreCase)) return;
        l.Add(yazici);
        KisiselYaziciListesiYaz(l);
    }

    public static void KisiselYaziciCikar(string yazici)
    {
        var l = KisiselYaziciListesi();
        l.RemoveAll(x => string.Equals(x, yazici, StringComparison.OrdinalIgnoreCase));
        KisiselYaziciListesiYaz(l);
    }

    // Windows'un VARSAYILAN yazicisi (sanal olanlar sayilmaz)
    public static string WindowsVarsayilanYazici()
    {
        try
        {
            var vs = new System.Drawing.Printing.PrinterSettings();
            if (vs.IsValid && !SanalYazici(vs.PrinterName)) return vs.PrinterName;
        }
        catch { }
        return "";
    }

    // ILK CALISTIRMADA VARSAYILANI KUR:
    // Kullanici hic secim yapmadiysa liste bos kalir ve arayuzde "secilmedi"
    // gorunurdu. Bunun yerine Windows'un varsayilan yazicisi otomatik olarak
    // 1. siraya konur; kullanici isterse degistirir. Boylece istemcide her
    // zaman net bir varsayilan yazici bulunur.
    static void VarsayilanYaziciyiKurDefaults()
    {
        try
        {
            if (KisiselYaziciListesi().Count > 0) return;      // kullanici zaten secmis
            string v = WindowsVarsayilanYazici();
            if (v.Length == 0)
            {
                // Varsayilan sanal/yoksa: tek gercek yazici varsa onu al
                var gercek = new List<string>();
                foreach (string p in System.Drawing.Printing.PrinterSettings.InstalledPrinters)
                    if (!SanalYazici(p)) gercek.Add(p);
                if (gercek.Count == 1) v = gercek[0];
            }
            if (v.Length == 0) return;
            KisiselYaziciListesiYaz(new List<string> { v });
            Log("Varsayilan hedef yazici otomatik ayarlandi (Windows varsayilanindan): " + v);
        }
        catch (Exception ex) { Log("Varsayilan yazici kurulamadi: " + Ortak.HataDetayi(ex)); }
    }

    // Bir yazici SU AN kullanilabilir mi? (kurulu + cevrimdisi/hatali degil)
    static bool YaziciKullanilabilir(string ad, List<string> kurulu)
    {
        bool kuruluMu = false;
        foreach (var p in kurulu)
            if (p.Trim().Equals(ad.Trim(), StringComparison.OrdinalIgnoreCase)) { kuruluMu = true; break; }
        if (!kuruluMu) return false;
        // Saglik raporundan durum bak (heartbeat dongusu doldurur)
        try
        {
            foreach (var ln in (sonYaziciRapor ?? "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                var f = CsvAyir(ln);
                if (f.Length < 4) continue;
                if (!f[0].Trim().Equals(ad.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (f[1] == "Cevrimdisi" || f[2] == "Kagit bitti" || f[2] == "Cevrimdisi") return false;
                return true;
            }
        }
        catch { }
        return true;   // rapor yoksa kurulu olmasi yeterli
    }

    // Hedef yaziciyi belirle. ONCELIK SIRASI:
    //   1. Isle birlikte gelen ad (sunucuda secilmisse)
    //   2. KULLANICININ kendi SIRALI listesi: 1. sira -> yoksa 2. sira -> ...
    //   3. Print360.ini'deki Printer= (makine geneli)
    //   4. Windows VARSAYILAN yazicisi
    //   5. Makinede tek gercek yazici varsa o
    // Hicbiri yoksa null -> is "failed" olur ve kullanici uyarilir.
    // RASTGELE / YANLIS bir yaziciya ASLA gonderilmez.
    static string GecerliYazici(string istenen)
    {
        try
        {
            var kurulu = new List<string>();
            foreach (string p in System.Drawing.Printing.PrinterSettings.InstalledPrinters) kurulu.Add(p);

            // 1) Isle gelen ad
            if (!string.IsNullOrEmpty(istenen))
                foreach (var p in kurulu)
                    if (p.Trim().Equals(istenen.Trim(), StringComparison.OrdinalIgnoreCase)) return p;

            // 2) Kullanicinin SIRALI listesi - once kullanilabilir olani ara
            var sira = KisiselYaziciListesi();
            foreach (var aday in sira)
                if (YaziciKullanilabilir(aday, kurulu))
                    foreach (var p in kurulu)
                        if (p.Trim().Equals(aday.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            if (!string.Equals(aday, sira[0], StringComparison.OrdinalIgnoreCase))
                                Log("1. siradaki yazici kullanilamiyor; yedege gecildi: " + p);
                            return p;
                        }
            // Kullanilabilirlik saglanamadiysa listede KURULU olan ilkini yine de dene
            foreach (var aday in sira)
                foreach (var p in kurulu)
                    if (p.Trim().Equals(aday.Trim(), StringComparison.OrdinalIgnoreCase))
                    { Log("Siradaki yazicilar sorunlu gorunuyor; yine de deneniyor: " + p); return p; }

            // 3) ini'deki makine geneli ayar
            try
            {
                var cfg = ReadIni();
                string ini = cfg.ContainsKey("Printer") ? cfg["Printer"].Trim() : "";
                if (ini.Length > 0)
                    foreach (var p in kurulu)
                        if (p.Trim().Equals(ini, StringComparison.OrdinalIgnoreCase)) return p;
            }
            catch { }

            // 4) Windows VARSAYILAN yazicisi (sanal degilse)
            try
            {
                var vs = new System.Drawing.Printing.PrinterSettings();
                if (vs.IsValid && !SanalYazici(vs.PrinterName)) return vs.PrinterName;
            }
            catch { }

            // 5) Tek gercek yazici varsa belirsizlik yok
            var gercek = new List<string>();
            foreach (var p in kurulu) if (!SanalYazici(p)) gercek.Add(p);
            if (gercek.Count == 1) return gercek[0];

            Log("HEDEF YAZICI SECILMEMIS: bu bilgisayarda " + gercek.Count + " yazici var. " +
                "Print360 penceresi > Yazicilar sekmesinden kendi yazicinizi secin.");
            return null;
        }
        catch { return string.IsNullOrEmpty(istenen) ? null : istenen; }
    }

    // Tum denemeler tukendi: isi failed klasorune al, sunucuya HATA bildir (panelde uyari olur)

    // ============================================================
    //  ADIM ADIM GUNLUK
    //  Bir isin istemcideki yolculugunu ANLIK ve ACIKLAMALI yazar:
    //     [n/7] ETIKET   deger      -> ne yapildiginin aciklamasi
    //  Boylece "cikti gelmedi" dendiginde hangi adima kadar gelindigi
    //  tartismasiz gorulur. Kapatmak icin Print360.ini icine
    //  AyrintiliGunluk=0 yazilabilir.
    // ============================================================
    const int ADIM_SAYISI = 7;
    static bool? _ayrintili;

    static bool AyrintiliMi()
    {
        if (_ayrintili == null)
        {
            bool a = true;
            try
            {
                var cfg = ReadIni();
                if (cfg.ContainsKey("AyrintiliGunluk")) a = cfg["AyrintiliGunluk"].Trim() != "0";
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

    // ISLENMIS IS DOSYASINI KALDIRMA. Eskiden duz File.Move'du: dosya o an kilitliyse
    // (antivirus taramasi, PDF motoru henuz birakmadi) istisna atiyor, dosya jobs'ta
    // kaliyordu ve 2 sn sonra AYNI IS YENIDEN BASILIYORDU (cift cikti). "Yazici sec"
    // isinde pencere yeniden aciliyor, basarisiz iste her turda yeni HATA kaydi dusuyordu.
    // Birkac kez denenir; olmazsa dosya "islendi" olarak hatirlanir, bir daha islenmez.
    static readonly Dictionary<string, string[]> islenmis = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

    static string IsDosyaImzasi(string f)
    {
        try { var fi = new FileInfo(f); return fi.Exists ? fi.Length + "|" + fi.LastWriteTimeUtc.Ticks : null; }
        catch { return null; }
    }

    // Dosya islenmis ama kaldirilamamissa gidecegi yer; degilse null
    static string IslenmisHedefi(string file)
    {
        string[] k;
        lock (islenmis) if (!islenmis.TryGetValue(file, out k)) return null;
        if (k[0] == IsDosyaImzasi(file)) return k[1];
        lock (islenmis) islenmis.Remove(file);   // ayni adla YENI icerik: yeni is sayilir
        return null;
    }

    static bool IsiKaldir(string file, string dst)
    {
        string sonHata = null;
        for (int i = 0; i < 5; i++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(file, dst);
                lock (islenmis) islenmis.Remove(file);
                return true;
            }
            catch (Exception ex)
            {
                if (!File.Exists(file)) { lock (islenmis) islenmis.Remove(file); return true; }
                sonHata = ex.Message;
                Thread.Sleep(300);
            }
        }
        try
        {
            File.Delete(file);
            lock (islenmis) islenmis.Remove(file);
            Log("Islenen is dosyasi " + Path.GetDirectoryName(dst) + " klasorune tasinamadi (" + sonHata + "), silindi: " + Path.GetFileName(file));
            return true;
        }
        catch { }
        string imza = IsDosyaImzasi(file);
        if (imza != null) lock (islenmis) islenmis[file] = new[] { imza, dst };
        Log("UYARI: islenen is dosyasi kaldirilamadi (" + sonHata + "). Is TEKRAR ISLENMEYECEK; dosya serbest kalinca kaldirilacak: "
            + Path.GetFileName(file));
        return false;
    }

    static void Basarisiz(string file, string fname, string yazici, string neden)
    {
        IsiKaldir(file, Path.Combine(failedDir, fname));
        RecordPrinted(fname, yazici, "HATA: " + neden);
        Log("BASILAMADI (" + neden + "): " + fname + "  [dosya: " + failedDir + "]");
        Bildir("YAZDIRILAMADI", GorunenBelgeAdi(fname) + "\r\nYazici: " + yazici
                              + "\r\nSebep: " + neden, false);
    }

    // PDF modu: isi masaustune kaydet ve varsayilan PDF goruntuleyiciyle ac
    static void PdfGoruntule(string file)
    {
        string fname = Path.GetFileName(file);
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Print360 Belgeler");
            Directory.CreateDirectory(dir);
            string dst = Path.Combine(dir, IsAdi.TurDegistir(fname, "__PDF", ""));
            File.Copy(file, dst, true);
            IsiKaldir(file, Path.Combine(doneDir, fname));
            try { Process.Start(dst); } catch (Exception ex) { Log("PDF acilamadi (dosya masaustunde): " + Ortak.HataDetayi(ex)); }
            RecordPrinted(fname, "PDF olarak acildi");
            Log("PDF modunda teslim edildi: " + dst);
        }
        catch (Exception ex) { Log("PDF goruntule hatasi: " + Ortak.HataDetayi(ex)); }
    }

    // Kullaniciya gosterilecek BELGE ADI. Sunucu, orijinal belge adini dosya
    // adina '~' ayiricisiyla gomer:
    //   20260727_170635_543_admin~Fatura2026.pdf  ->  "Fatura2026"
    // Gomulu ad yoksa (olay gunlugu bos) dosya adi oldugu gibi gosterilir.
    static string GorunenBelgeAdi(string dosyaAdi)
    {
        try
        {
            int i = dosyaAdi.LastIndexOf('~');
            if (i < 0) return dosyaAdi;
            string s = dosyaAdi.Substring(i + 1);
            if (s.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);
            return s.Length > 0 ? s : dosyaAdi;
        }
        catch { return dosyaAdi; }
    }

    // Sunucunun dosya adina gomdugu hex yazici adini geri coz (UTF-8).
    static string HexCoz(string hex)
    {
        try
        {
            if (hex.Length == 0 || hex.Length % 2 != 0) return "";
            var b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return Encoding.UTF8.GetString(b);
        }
        catch { return ""; }
    }

    // Yazici secim modu: kullaniciya BU PC'nin yazici listesini goster (STA).
    // RDP tam ekran acikken bile gorunmesi icin en-ustte (TopMost) sahip pencereyle acilir.
    static string YaziciSec()
    {
        string secilen = null;
        var t = new Thread(() =>
        {
            try
            {
                using (var sahip = new System.Windows.Forms.Form
                {
                    TopMost = true,
                    ShowInTaskbar = true,
                    Text = "Print360 - [" + Environment.MachineName + "] yerel yazici secimi",
                    StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen,
                    Size = new System.Drawing.Size(1, 1),
                    FormBorderStyle = System.Windows.Forms.FormBorderStyle.None,
                    Opacity = 0
                })
                using (var dlg = new System.Windows.Forms.PrintDialog())
                {
                    sahip.Show();
                    sahip.Activate();
                    System.Windows.Forms.Application.DoEvents();
                    dlg.UseEXDialog = true;
                    dlg.AllowSomePages = false;
                    if (dlg.ShowDialog(sahip) == System.Windows.Forms.DialogResult.OK)
                        secilen = dlg.PrinterSettings.PrinterName;
                }
            }
            catch (Exception ex) { Log("Yazici secim penceresi hatasi: " + Ortak.HataDetayi(ex)); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        if (!t.Join(180000)) return null; // 3 dk icinde secim yapilmazsa iptal
        return secilen;
    }

    // Basilan isi kaydet: (1) yerel dosyaya (\\tsclient ile geri cekilir),
    // (2) sunucu tanimliysa dogrudan sunucuya POST (merkezi sayac, anlik)
    static void RecordPrinted(string fileName, string printer, string durum = "OK")
    {
        var fields = new[] { DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                             Environment.MachineName, fileName, printer, durum };
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < fields.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append('"').Append(fields[i].Replace("\"", "\"\"")).Append('"');
        }
        string line = sb.ToString();
        // Istatistik satiri da birden fazla thread'den yazilabilir.
        string csvHata = Ortak.DosyayaEkle(printedCsv, line + "\r\n");
        if (csvHata != null) Log("Istatistik yazilamadi: " + csvHata);
        PushToServer(line, IsKaynagi(fileName));
    }

    // ISIN GELDIGI SUNUCU. Istemci birden fazla sunucudan is alabilir (Server=SRV01,SRV02
    // ya da ayni anda birkac RDP oturumu). "Basildi" bildirimi eskiden HEP ilk sunucuya
    // gidiyordu: SRV02'nin isi SRV02 panelinde sonsuza kadar "Teslim edildi" kaliyor,
    // SRV01'e ise tanimadigi bir is sayilarak isleniyordu. Kaynak bilinmiyorsa (ajan
    // indirme ile baski arasinda yeniden basladi, RDP kanali, tsclient) eski davranis.
    static readonly Dictionary<string, string> isKaynaklari = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    static void IsKaynagiHatirla(string fname, string baseUrl)
    {
        lock (isKaynaklari)
        {
            if (isKaynaklari.Count > 500) isKaynaklari.Clear();   // sinirsiz buyumesin
            isKaynaklari[fname] = baseUrl;
        }
    }

    static string IsKaynagi(string fname)
    {
        string u;
        lock (isKaynaklari) if (isKaynaklari.TryGetValue(fname ?? "", out u)) { isKaynaklari.Remove(fname); return u; }
        return null;
    }

    // Otomatik guncelleme: sunucudaki surumu periyodik kontrol et; yeni surum varsa
    // yeni ajani indir, kendini degistir ve yeniden baslat (self-update).
    static void UpdateLoop()
    {
        Thread.Sleep(15000); // ilk aciliste 15 sn bekle (diger baslatmalar otursun)
        while (true)
        {
            try { GuncellemeKontrol(); }
            catch (Exception ex) { Log("Guncelleme kontrolu: " + Ortak.HataDetayi(ex)); }
            Thread.Sleep(30 * 60 * 1000); // 30 dakikada bir
        }
    }

    // Resmi surumleri dogrulayan acik anahtar (gizli degildir). Kendi derlemesini dagitanlar
    // kendi anahtarini uretip burayi degistirir (bkz. CONTRIBUTING).
    const string GUNCELLEME_ANAHTARI = "<RSAKeyValue><Modulus>pQWUNQWwx+n53pCyjgatbTjYUvILQ8dl85czX7Y1/Lvf28r6uTg+HrNoZzbAPt2X5ntHIb1yMHNfxERJlYOr/g+GH6wB8DTkCJpeev0wGxS+eguFv46CP51paJ+K9W2dreq9CDCjiGjveJ1kt5tQ1fyTuEcBJaCcYLV6V2MsS4pEJ4ULu7OcJjWlVkFTQr+b/7CuQQZosg+Lq0Lcyuu0y2yb2lu+QuGaBbSCGuqXmD5/JT1N1F4Pr+1xXSAcCk5gC461blskLoUGjlBXQF3yxVVVqgY+d4lHx5MfUH41ttNv4SVDND/vevVVZURBzwfww0VoMMYaZItqMH0PB9aAMhxstPHujpBJuf0VFJnduuj5E/ssdkugQTntJnf4fO9W694mW9R4Z84aI42EiEI6Z4hW42+niWtjlwSfuJH1sVNOI2IwETn0ANZ14svr4prJrErofeHtLEIsFkmV3yMp/MmipaglEGphAzgOVQSXNa10j0iA/Q4wZmA1xVgs3bV5</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";
    static DateTime sonImzaUyarisi = DateTime.MinValue;

    static void ImzaUyarisi(string sebep, string surum)
    {
        if ((DateTime.Now - sonImzaUyarisi).TotalHours < 6) return;
        sonImzaUyarisi = DateTime.Now;
        Log("GUNCELLEME REDDEDILDI: " + surum + " | " + sebep + ". Istemci kurulumunu elle guncelleyebilirsiniz.");
    }

    static void GuncellemeKontrol()
    {
        var cfg = ReadIni();
        string baseUrl = BaseUrl(cfg);
        if (baseUrl == null) return;
        string sunucuSurum;
        using (var wc = new P360WebClient()) sunucuSurum = wc.DownloadString(baseUrl + "/api/clientversion").Trim();
        Version sv, mv;
        if (!Version.TryParse(sunucuSurum, out sv) || !Version.TryParse(Surum.V, out mv)) return;
        if (sv < mv)
        {
            // SUNUCU ISTEMCIDEN ESKI. Eskiden burada SESSIZCE cikiliyordu; oysa
            // duzeltmelerin cogu sunucu tarafindadir ve sunucu eski kaldiysa
            // sorun surer. Sahada "guncelledim ama duzelmedi" durumunun en sik
            // sebebi buydu ve hicbir yerde gorunmuyordu.
            if ((DateTime.Now - sonSurumUyarisi).TotalHours >= 6)
            {
                sonSurumUyarisi = DateTime.Now;
                Log("UYARI: SUNUCU ESKI SURUMDE - sunucu " + sunucuSurum + ", bu istemci " + Surum.V
                  + ". Sunucu tarafindaki duzeltmeler ETKIN DEGIL; sunucuya da ayni surumu kurun.");
            }
            return;
        }
        Ayr("Guncelleme denetimi: sunucu " + sunucuSurum + ", bu istemci " + Surum.V);
        if (sv == mv) return; // guncel

        // IMZA DENETIMI. Sunucunun sertifikasi varsayilan olarak dogrulanmaz; imzasiz guncellemede
        // araya giren biri ya da sahte bir sunucu bu makinede kod calistirabilirdi.
        byte[] imza = null;
        try { using (var wc = new P360WebClient()) imza = wc.DownloadData(baseUrl + "/api/clientexe.sig"); }
        catch (WebException) { }
        if (imza == null || imza.Length == 0) { ImzaUyarisi("sunucu imza dosyasi vermiyor (sunucuyu ayni surume guncelleyin)", sunucuSurum); return; }

        Log("Yeni surum bulundu: " + sunucuSurum + " (mevcut " + Surum.V + "). Indiriliyor...");
        string cur = Process.GetCurrentProcess().MainModule.FileName;   // C:\Print360\Print360.ClientAgent.exe
        string yeni = cur + ".new";
        using (var wc = new P360WebClient()) wc.DownloadFile(baseUrl + "/api/clientexe", yeni);
        if (!File.Exists(yeni) || new FileInfo(yeni).Length < 4096) { try { File.Delete(yeni); } catch { } return; }
        if (!Ortak.ImzaGecerli(File.ReadAllBytes(yeni), imza, GUNCELLEME_ANAHTARI))
        {
            try { File.Delete(yeni); } catch { }
            ImzaUyarisi("IMZA GECERSIZ - dosya resmi surum degil, CALISTIRILMADI", sunucuSurum);
            return;
        }

        // INDIRILEN DOSYA GERCEKTEN DAHA YENI MI? Sunucu yanlis surum bildirirse
        // (eski sunucular panelin kendi surumunu bildirir) ayni dosyayi 30
        // dakikada bir indirip kendimizi yeniden baslatmak sonsuz donguydu.
        try
        {
            Version iv;
            string ivs = (FileVersionInfo.GetVersionInfo(yeni).FileVersion ?? "").Trim();
            if (!Version.TryParse(ivs, out iv) || iv <= mv)
            {
                Log("Guncelleme ATLANDI: sunucu " + sunucuSurum + " bildirdi ama dagittigi dosya " + (ivs.Length > 0 ? ivs : "(surumsuz)")
                  + " - mevcut surumden (" + Surum.V + ") yeni degil. Sunucudaki update klasoru guncellenmemis.");
                try { File.Delete(yeni); } catch { }
                return;
            }
        }
        catch (Exception ex) { Log("Indirilen guncelleme dogrulanamadi: " + Ortak.HataDetayi(ex)); try { File.Delete(yeni); } catch { } return; }

        // Guncelleyici: ajan kapansin -> yeni exe'yi eskinin uzerine yaz -> yeniden baslat
        string cmd = Path.Combine(baseDir, "update.cmd");
        File.WriteAllText(cmd,
            "@echo off\r\n" +
            "ping -n 3 127.0.0.1 >nul\r\n" +
            "taskkill /f /im Print360.ClientAgent.exe >nul 2>&1\r\n" +
            "ping -n 2 127.0.0.1 >nul\r\n" +
            "move /y \"" + yeni + "\" \"" + cur + "\" >nul\r\n" +
            "start \"\" \"" + cur + "\"\r\n" +
            "del \"%~f0\"\r\n");
        Log("Guncelleme " + sunucuSurum + " hazir; ajan yeniden baslatiliyor.");
        Process.Start(new ProcessStartInfo
        {
            FileName = cmd,
            WindowStyle = ProcessWindowStyle.Hidden,
            UseShellExecute = true
        });
        Environment.Exit(0);   // Mutex serbest kalir; guncelleyici yeni surumu baslatir
    }

    // Sunucu taban adresi: varsayilan HTTPS:8443; UseHttps=0 ile HTTP:8360'a donulur.
    static string sonRdpSunucu;   // RDP kapaninca son bilinen sunucu (bekleyen isler tamamlansin)
    static string sonOtoLog;

    // Kullanicinin RDP ile bagli oldugu sunucunun IP'sini bul (aktif 3389 baglantisi).
    // Boylece Server= bos/"auto" olsa bile client, sunucuyu ayar girmeden bulur.
    // AYNI ANDA ACIK TUM RDP oturumlarinin sunucu IP'leri.
    // Kullanici birden fazla sunucuya baglanabilir; is HANGISINDEN gelirse
    // gelsin alinmalidir. Tek bir sunucu secmek yanlis sunucuya bakmaya yol acardi.
    static List<string> RdpSunucularBul()
    {
        var kayitlar = new List<TcpKayit>();
        try
        {
            // IPv6 dahil: uzak port 3389 olan her baglanti
            foreach (var c in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections())
                if (c.RemoteEndPoint.Port == 3389 && c.State == TcpState.Established)
                    kayitlar.Add(new TcpKayit { Ip = c.RemoteEndPoint.Address.ToString(), Port = 3389, Pid = -1 });
            // Farkli porttan giden RDP (VPN / guvenlik duvari arkasi): mstsc'nin baglantilari
            var pidler = RdpSurecleri();
            if (pidler.Count > 0) kayitlar.AddRange(TcpTablosu());
            return RdpAlgilama.Sec(kayitlar, pidler);
        }
        catch (Exception ex)
        { if (sonOtoLog != Ortak.HataDetayi(ex)) { Log("Oto sunucu bulma: " + Ortak.HataDetayi(ex)); sonOtoLog = Ortak.HataDetayi(ex); } }
        return RdpAlgilama.Sec(kayitlar, new int[0]);
    }

    // Bu makinenin kullandigi RDP portlari: 3389, acik mstsc baglantilari ve mstsc gecmisi
    // (kayit defteri: RDP kapaliyken de bilinsin). 30 sn hatirlanir, hep buyur.
    static readonly HashSet<int> rdpPortDefteri = new HashSet<int> { 3389 };
    // Tarama icin kesin eslesme: port yalnizca O makinede RDP'dir. Port tek basina bakilsaydi,
    // RDP'si baska bir makinede 8443'ten giden kullanicida Print360'in 8443'u de atlanirdi.
    internal static readonly HashSet<string> rdpUclari = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static bool RdpUcuMu(string host, int port) { lock (rdpPortDefteri) return rdpUclari.Contains(host + "|" + port); }
    static DateTime rdpPortZamani = DateTime.MinValue;

    internal static HashSet<int> RdpPortlari()
    {
        lock (rdpPortDefteri)
        {
            if ((DateTime.Now - rdpPortZamani).TotalSeconds < 30) return new HashSet<int>(rdpPortDefteri);
            rdpPortZamani = DateTime.Now;
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Terminal Server Client\Default"))
                    if (k != null)
                        foreach (var ad in k.GetValueNames())
                        {
                            string mru = Convert.ToString(k.GetValue(ad)).Trim();
                            int p = RdpAlgilama.MruPortu(mru);
                            if (p > 0) { rdpPortDefteri.Add(p); rdpUclari.Add(mru.Substring(0, mru.LastIndexOf(':')) + "|" + p); }
                        }
                var pidler = RdpSurecleri();
                if (pidler.Count > 0)
                    foreach (var c in TcpTablosu())
                        if (pidler.Contains(c.Pid)) { rdpPortDefteri.Add(c.Port); rdpUclari.Add(c.Ip + "|" + c.Port); }
            }
            catch { }
            return new HashSet<int>(rdpPortDefteri);
        }
    }

    // Ayara yanlislikla girmis RDP portunu kalici olarak temizler. Print360.ini kullanicilara
    // SALT OKUNURDUR; duzeltilmis deger, onu ezen baglanti.ini'ye yazilir.
    static void AyarlariOnar()
    {
        try
        {
            var cfg = ReadIni();
            var notlar = new List<string>();
            var yeni = RdpAlgilama.AyarOnar(new[] { "Port=" + (cfg.ContainsKey("Port") ? cfg["Port"] : ""),
                                                    "Server=" + (cfg.ContainsKey("Server") ? cfg["Server"] : "") }, RdpPortlari(), notlar);
            if (yeni == null) return;
            BaglantiAyariYaz(new Dictionary<string, string> { { "Port", yeni[0].Substring(5) }, { "Server", yeni[1].Substring(7) } });
            foreach (var n in notlar) Log("AYAR DUZELTILDI: " + n + " (Print360 portu ayri bir porttur; istemci kendisi bulur).");
        }
        catch (Exception ex) { Log("AYAR DUZELTILEMEDI: " + Ortak.HataDetayi(ex)); }
    }

    static List<int> RdpSurecleri()
    {
        var l = new List<int>();
        foreach (var ad in RdpAlgilama.IstemciSurecleri)
            foreach (var p in Process.GetProcessesByName(ad))
                using (p) l.Add(p.Id);
        return l;
    }

    // Kurulu baglantilar ve sahip surecleri (IPv4). .NET'in listesinde surec bilgisi yok.
    [DllImport("iphlpapi.dll", SetLastError = true)]
    static extern uint GetExtendedTcpTable(IntPtr tablo, ref int boyut, bool sirali, int aile, int sinif, int ayrilmis);

    internal static List<TcpKayit> TcpTablosu()
    {
        const int AF_INET = 2, TCP_TABLE_OWNER_PID_CONNECTIONS = 4, MIB_TCP_STATE_ESTAB = 5;
        var l = new List<TcpKayit>();
        int boyut = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref boyut, false, AF_INET, TCP_TABLE_OWNER_PID_CONNECTIONS, 0);
        IntPtr p = Marshal.AllocHGlobal(boyut + 4096);
        try
        {
            boyut += 4096;
            if (GetExtendedTcpTable(p, ref boyut, false, AF_INET, TCP_TABLE_OWNER_PID_CONNECTIONS, 0) != 0) return l;
            int n = Marshal.ReadInt32(p);
            for (int i = 0; i < n; i++)
            {
                // Satir: durum, yerel adres, yerel port, uzak adres, uzak port, surec (6 x DWORD)
                int o = 4 + i * 24;
                if (Marshal.ReadInt32(p, o) != MIB_TCP_STATE_ESTAB) continue;
                long adres = (uint)Marshal.ReadInt32(p, o + 12);
                int ham = Marshal.ReadInt32(p, o + 16);
                l.Add(new TcpKayit { Ip = new IPAddress(adres).ToString(), Port = ((ham & 0xff) << 8) | ((ham >> 8) & 0xff), Pid = Marshal.ReadInt32(p, o + 20) });
            }
        }
        finally { Marshal.FreeHGlobal(p); }
        return l;
    }

    // ------------------------------------------------------------------
    // SUNUCU ARAMA. Sunucu kurulumda farkli bir port secmis olabilir (or. 9443) ve
    // hangi VPN'in kullanildigi bilinmez. Bu yuzden adres VE port aranir:
    //   HIZLI : yaygin Print360/web portlari (2 dk'da bir, bagli degilken)
    //   TAM   : 1-65535 (bagli degilken, hizli tarama bulamadiysa, makine basina 6 saatte bir)
    // Taranan makineler: RDP ile bagli olunanlar, Server= ayarindakiler, Tailscale
    // makineleri ve VPN agi (tam tarama VPN agina YAPILMAZ). Ofis/ev agi taranmaz.
    // Print360.ini: SunucuArama=0 kapatir, SunucuArama=hizli tam taramayi kapatir.
    // ------------------------------------------------------------------
    static readonly ManualResetEvent aramaTetik = new ManualResetEvent(false);
    static volatile bool aracTariyor;   // baglanti araci tararken arka plan taramasi durur
    static readonly Dictionary<string, DateTime> sonHizliTarama = new Dictionary<string, DateTime>();
    static readonly Dictionary<string, DateTime> sonTamTarama = new Dictionary<string, DateTime>();
    const int TamTaramaMakineSiniri = 16;
    static string BulunanDosya { get { return Path.Combine(Path.GetDirectoryName(iniFile), @"stats\bulunan-sunucular.txt"); } }

    static void SunucuAramaDongusu()
    {
        Thread.Sleep(20000);   // once normal yollar denensin
        BulunanlariYukle();
        while (true)
        {
            try { SunucuAramaTuru(); }
            catch (Exception ex) { Log("Sunucu arama: " + Ortak.HataDetayi(ex)); }
            aramaTetik.Reset(); aramaTetik.WaitOne(120000);   // 2 dk'da bir ya da ag degisince
        }
    }

    static void SunucuAramaTuru()
    {
        AyarlariOnar();
        var cfg = ReadIni();
        string mod = cfg.ContainsKey("SunucuArama") ? cfg["SunucuArama"].Trim().ToLowerInvariant() : "";
        if (mod == "0" || aracTariyor) return;
        bool bagli = sunucuBagli > 0;

        List<string> dogrudan, tailscale, vpnAgi;
        AramaHedefleri(cfg, out dogrudan, out tailscale, out vpnAgi);

        // Bagliyken yalnizca adresi henuz bilinmeyen RDP sunuculari, makine basina 30 dk'da bir
        var hizli = new List<string>();
        foreach (var h in dogrudan)
            if (!bagli || (!BilinenMakine(h) && SureDoldu(sonHizliTarama, h, TimeSpan.FromMinutes(30)))) hizli.Add(h);
        if (!bagli)
        {
            foreach (var h in tailscale) if (!hizli.Contains(h)) hizli.Add(h);
            foreach (var h in vpnAgi) if (!hizli.Contains(h)) hizli.Add(h);
        }
        if (hizli.Count == 0) return;

        var rdpPort = RdpPortlari();
        var portlar = RdpAlgilama.HizliPortlar(RdpAlgilama.GecerliPort(cfg.ContainsKey("Port") ? cfg["Port"] : "", rdpPort));
        var bulunan = HizliTara(hizli, portlar, null);
        foreach (var u in bulunan) BulunanEkle(u);

        // Hizli tarama bulamadi: tum portlar (VPN agina degil, sinirli sayida makineye)
        if (bulunan.Count == 0 && !bagli && mod != "hizli")
        {
            var tam = new List<string>(dogrudan);
            foreach (var h in tailscale) if (!tam.Contains(h)) tam.Add(h);
            int sayi = 0;
            foreach (var h in tam)
            {
                if (++sayi > TamTaramaMakineSiniri) break;
                if (!SureDoldu(sonTamTarama, h, TimeSpan.FromHours(6))) continue;
                if (sunucuBagli > 0) break;   // bu arada baglandik
                Log("SUNUCU ARAMA: " + h + " uzerinde tum portlar taraniyor (birkac dakika surebilir; kapatmak icin Print360.ini: SunucuArama=hizli)");
                string u = HostTara(h, Enumerable.Range(1, 65535));
                Log("SUNUCU ARAMA: " + h + " tam tarama bitti: " + (u ?? "Print360 bulunamadi"));
                if (u != null) { BulunanEkle(u); break; }
            }
        }
    }

    static void AramaHedefleri(Dictionary<string, string> cfg, out List<string> dogrudan, out List<string> tailscale, out List<string> vpnAgi)
    {
        // RDP ile baglanilan + Server= ile verilen makineler
        dogrudan = new List<string>(RdpSunucularBul());
        if (cfg.ContainsKey("Server"))
            foreach (var x in cfg["Server"].Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string h = x.Trim().Split(':')[0];
                if (h.Length > 0 && !h.Equals("auto", StringComparison.OrdinalIgnoreCase) && !dogrudan.Contains(h)) dogrudan.Add(h);
            }
        var kendi = new List<string>();
        vpnAgi = new List<string>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up) continue;
            bool vpn = RdpAlgilama.VpnMi(n.NetworkInterfaceType.ToString(), n.Name, n.Description);
            foreach (var a in n.GetIPProperties().UnicastAddresses)
            {
                if (a.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                string ip = a.Address.ToString();
                kendi.Add(ip);
                if (vpn && a.IPv4Mask != null)
                    foreach (var y in RdpAlgilama.AltAgAdaylari(ip, a.IPv4Mask.ToString()))
                        if (!vpnAgi.Contains(y)) vpnAgi.Add(y);
            }
        }
        tailscale = RdpAlgilama.TailscaleEslesleri(TailscaleDurumu(), kendi);
    }

    // Makineleri paralel tarar (en fazla 32 makine ayni anda).
    internal static List<string> HizliTara(List<string> makineler, List<int> portlar, Func<bool> iptal)
    {
        var bulunan = new List<string>();
        var kuyruk = new Queue<string>(makineler);
        var isler = new List<Thread>();
        for (int i = 0; i < Math.Min(32, makineler.Count); i++)
        {
            var t = new Thread(delegate ()
            {
                while (iptal == null || !iptal())
                {
                    string h;
                    lock (kuyruk) { if (kuyruk.Count == 0) return; h = kuyruk.Dequeue(); }
                    string u = HostTara(h, portlar, iptal);
                    if (u != null) lock (bulunan) bulunan.Add(u);
                }
            }) { IsBackground = true };
            t.Start(); isler.Add(t);
        }
        foreach (var t in isler) t.Join();
        return bulunan;
    }

    static bool SureDoldu(Dictionary<string, DateTime> defter, string h, TimeSpan sure)
    {
        DateTime t;
        if (defter.TryGetValue(h, out t) && DateTime.Now - t < sure) return false;
        defter[h] = DateTime.Now;
        return true;
    }

    static bool BilinenMakine(string h)
    {
        lock (sonCalisanSunucular)
            return sonCalisanSunucular.Exists(x => { try { return new Uri(x).Host.Equals(h, StringComparison.OrdinalIgnoreCase); } catch { return false; } });
    }

    // Bulunan adres dosyaya yazilir: yeniden baslayinca portlar bastan taranmasin.
    static void BulunanEkle(string u)
    {
        bool biliniyor;
        lock (sonCalisanSunucular) biliniyor = sonCalisanSunucular.Exists(x => string.Equals(x, u, StringComparison.OrdinalIgnoreCase));
        if (!biliniyor) Log("SUNUCU BULUNDU: " + u + " (tarama; ayar gerekmedi)");
        SunucuHatirla(u);
        saglik.Basarili(u);
        try
        {
            var satirlar = File.Exists(BulunanDosya) ? File.ReadAllLines(BulunanDosya).ToList() : new List<string>();
            if (!satirlar.Contains(u))
            {
                satirlar.Add(u);
                File.WriteAllLines(BulunanDosya, satirlar.Skip(Math.Max(0, satirlar.Count - 20)).ToArray());
            }
        }
        catch (Exception ex) { Ayr("Bulunan sunucu kaydedilemedi: " + ex.Message); }
        hbTetik.Set();
    }

    static void BulunanlariYukle()
    {
        try
        {
            if (!File.Exists(BulunanDosya)) return;
            foreach (var l in File.ReadAllLines(BulunanDosya))
                if (l.Trim().Length > 0) SunucuHatirla(l.Trim());
        }
        catch { }
    }

    static string TailscaleDurumu()
    {
        try
        {
            // 32-bit surecte ProgramFiles (x86) doner; Tailscale 64-bit klasorde olur
            string pf = Environment.GetEnvironmentVariable("ProgramW6432");
            if (string.IsNullOrEmpty(pf)) pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string exe = Path.Combine(pf, @"Tailscale\tailscale.exe");
            if (!File.Exists(exe)) return "";
            var psi = new ProcessStartInfo(exe, "status --json")
            { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
            using (var p = Process.Start(psi))
            {
                var oku = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(10000)) { try { p.Kill(); } catch { } return ""; }
                return oku.Result;
            }
        }
        catch (Exception ex) { Ayr("Tailscale durumu okunamadi: " + ex.Message); return ""; }
    }

    // Makinenin verilen portlarini tarar, acik olanlarda Print360 arar. HTTPS bulununca
    // durur; yalnizca HTTP bulunursa aramayi bitirip onu doner. Bulunamazsa null.
    internal static string HostTara(string host, IEnumerable<int> portlar, Func<bool> iptal = null, Action<int> ilerleme = null)
    {
        const int GRUP = 256;
        IPAddress ip;
        try
        {
            var adresler = Dns.GetHostAddresses(host);
            ip = adresler.FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) ?? adresler.FirstOrDefault();
        }
        catch { return null; }
        if (ip == null) return null;
        string yedek = null;
        var grup = new List<int>(GRUP);
        int biten = 0;
        foreach (var port in portlar)
        {
            grup.Add(port);
            if (grup.Count == GRUP)
            {
                if (iptal != null && iptal()) return yedek;
                string u = GrupTara(host, ip, grup, 600, ref yedek);
                biten += grup.Count; grup.Clear();
                if (ilerleme != null) ilerleme(biten);
                if (u != null) return u;
            }
        }
        if (iptal != null && iptal()) return yedek;
        // Kisa liste (hizli tarama): VPN'de ilk paket gecikebilir, daha uzun beklenir
        if (grup.Count > 0) { string u = GrupTara(host, ip, grup, grup.Count <= 64 ? 1500 : 600, ref yedek); if (u != null) return u; }
        return yedek;
    }

    static string GrupTara(string host, IPAddress ip, List<int> grup, int beklemeMs, ref string yedek)
    {
        var soketler = new List<KeyValuePair<int, System.Net.Sockets.Socket>>(grup.Count);
        var acik = new List<int>();
        try
        {
            foreach (var port in grup)
            {
                var s = new System.Net.Sockets.Socket(ip.AddressFamily, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
                soketler.Add(new KeyValuePair<int, System.Net.Sockets.Socket>(port, s));
                try { s.BeginConnect(ip, port, delegate (IAsyncResult r) { try { ((System.Net.Sockets.Socket)r.AsyncState).EndConnect(r); } catch { } }, s); } catch { }
            }
            Thread.Sleep(beklemeMs);
            foreach (var kv in soketler) { try { if (kv.Value.Connected) acik.Add(kv.Key); } catch { } }
        }
        finally { foreach (var kv in soketler) { try { kv.Value.Close(); } catch { } } }

        // Portlar PARALEL dogrulanir: bir porttaki yavas/sessiz servis digerlerini bekletmesin.
        RdpPortlari();   // defter guncel olsun
        var sonuclar = new List<string>();
        var isler = new List<Thread>();
        foreach (var port in acik.Take(32))
        {
            if (RdpAlgilama.WebDisiPort(port) || RdpUcuMu(host, port)) continue;   // RDP'ye HTTPS sorulmaz
            int pp = port;
            var t = new Thread(delegate ()
            {
                foreach (var sema in new[] { "https", "http" })
                {
                    string u = sema + "://" + host + ":" + pp;
                    if (Print360Mi(u)) { lock (sonuclar) sonuclar.Add(u); return; }
                }
            }) { IsBackground = true };
            t.Start(); isler.Add(t);
        }
        foreach (var t in isler) t.Join();
        string sifreli = sonuclar.FirstOrDefault(x => x.StartsWith("https:"));
        if (sifreli != null) return sifreli;
        if (yedek == null) yedek = sonuclar.FirstOrDefault();
        return null;
    }

    static bool Print360Mi(string u)
    {
        try
        {
            var r = (HttpWebRequest)WebRequest.Create(u + "/api/clientversion");
            // Ilk HTTPS el sikismasi sertifika zinciri yuzunden 17-27 sn surebilir (bkz. BAGLANTI
            // MALIYETI notu). Kisa sure gercek sunucuyu "Print360 degil" sayiyordu.
            r.Timeout = 30000; r.ReadWriteTimeout = 30000; Ortak.VekilUygula(r);
            using (var y = (HttpWebResponse)r.GetResponse())
            using (var sr = new StreamReader(y.GetResponseStream()))
                return RdpAlgilama.Print360Yaniti(y.Headers["X-Print360"], sr.ReadToEnd());
        }
        catch (Exception ex) { Ayr("Tarama: " + u + " Print360 degil: " + ex.Message); return false; }
    }

    // AG DEGISTI (VPN baglandi/koptu): eski kararlar ve eski yoldaki baglantilar gecersiz.
    // Bekleme sureleri sifirlanir, acik baglantilar kapatilir, sunucular hemen denenir.
    static string sonVpnDurumu = "", lastVpnNotu;
    static void AgDegisti()
    {
        try
        {
            saglik.Sifirla();
            lock (agKilit) agYerelIpler = null;
            Ortak.DogrudanBaglan = false;
            foreach (var u in SunucuAdresleri(ReadIni()))
                try { ServicePointManager.FindServicePoint(new Uri(u)).CloseConnectionGroup(null); } catch { }
            string vpn = string.Join(", ", RdpAlgilama.AcikVpnler().ToArray());
            lock (saglik)
                if (vpn != sonVpnDurumu)
                {
                    Log(vpn.Length > 0 ? "AG DEGISTI: VPN acik (" + vpn + ") - sunucular hemen yeniden deneniyor."
                                       : "AG DEGISTI: VPN kapandi - sunucular hemen yeniden deneniyor.");
                    sonVpnDurumu = vpn;
                }
            hbTetik.Set();
            aramaTetik.Set();
        }
        catch (Exception ex) { Log("Ag degisimi: " + Ortak.HataDetayi(ex)); }
    }

    // Geriye uyumluluk: tek sunucu isteyen yerler icin ilkini dondurur
    static string RdpAktifSunucu()
    {
        var l = RdpSunucularBul();
        return l.Count > 0 ? l[0] : null;
    }

    // Son kullanilan (calistigi dogrulanmis) sunucular - RDP kapansa da
    // bekleyen isler tamamlanabilsin diye hatirlanir.
    static readonly List<string> sonCalisanSunucular = new List<string>();

    // Sunucu erisilebilirligi (bkz. Ortak.SunucuSagligi) ve hizli port denetimi.
    static readonly SunucuSagligi saglik = new SunucuSagligi();

    // Bu sunucu yoklanmali mi? Bekleme suresindeyse hayir. Daha once HIC yanit
    // vermemis bir sunucuya once 2 sn'lik TCP denemesi yapilir: guvenlik duvari
    // paketi sessizce dusuruyorsa HTTP 20-60 sn beklerdi.
    static bool YoklanmaliMi(string baseUrl)
    {
        if (!saglik.Denenebilir(baseUrl)) return false;
        bool biliniyor;
        lock (sonCalisanSunucular) biliniyor = sonCalisanSunucular.Exists(x => string.Equals(x, baseUrl, StringComparison.OrdinalIgnoreCase));
        // Bilinen ama son denemede ulasilamayan sunucu (VPN kapali, kayitli adres eski)
        // da once kisa port denemesinden gecer; yoklama dongusu uzun zaman asimi beklemez.
        if (biliniyor && !saglik.HataVar(baseUrl)) return true;
        try
        {
            var u = new Uri(baseUrl);
            using (var t = new System.Net.Sockets.TcpClient())
            {
                var a = t.BeginConnect(u.Host, u.Port, null, null);
                if (a.AsyncWaitHandle.WaitOne(2000) && t.Connected) { t.EndConnect(a); return true; }
            }
        }
        catch { }
        string vpnIp = VpnIpucu(baseUrl);
        string m = saglik.Basarisiz(baseUrl, vpnIp.Length > 0 ? vpnIp
            : "port " + new Uri(baseUrl).Port + " 2 sn icinde yanit vermedi (Print360 yok ya da guvenlik duvari)");
        if (m != null) Log(m);
        return false;
    }

    static void SaglikBasarili(string baseUrl)
    {
        string m = saglik.Basarili(baseUrl);
        if (m != null) Log(m);
    }

    static void SunucuHatirla(string baseUrl)
    {
        lock (sonCalisanSunucular)
        {
            foreach (var x in sonCalisanSunucular)
                if (string.Equals(x, baseUrl, StringComparison.OrdinalIgnoreCase)) return;
            sonCalisanSunucular.Add(baseUrl);
        }
    }

    // Denenecek TUM sunucu adresleri.
    //   Server= ayari varsa yalnizca o; yoksa acik TUM RDP oturumlari
    //   (+ daha once calistigi dogrulanmis adresler).
    static List<string> SunucuAdresleri(Dictionary<string, string> cfg)
    {
        var sonuc = new List<string>();
        string server = cfg.ContainsKey("Server") ? cfg["Server"].Trim() : "";
        bool https = !cfg.ContainsKey("UseHttps") || cfg["UseHttps"].Trim() != "0";
        var rdpPort = RdpPortlari();
        string port = RdpAlgilama.GecerliPort(cfg.ContainsKey("Port") ? cfg["Port"] : "", rdpPort);

        Func<string, string> yap = delegate (string konak)
        {
            string k = konak;
            if (!k.Contains(":"))
            {
                string p = port.Length > 0 ? port : (https ? "8443" : "8360");
                k += ":" + p;
            }
            return (https ? "https://" : "http://") + k;
        };

        // Server= elle verilmisse: VIRGULLE birden fazla sunucu yazilabilir
        //   ornek:  Server=SRV01,SRV02,SRV03
        if (server.Length > 0 && !server.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var s in server.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string u = yap(RdpAlgilama.SunucuGecerli(s, rdpPort));
                bool v_ = false;
                foreach (var x in sonuc) if (string.Equals(x, u, StringComparison.OrdinalIgnoreCase)) { v_ = true; break; }
                if (!v_) sonuc.Add(u);
            }
            // ESKIDEN BURADA DONULUYORDU: Server= doluysa RDP ile baglanilan diger
            // sunucular HIC yoklanmiyor, onlardan yazdirilan isler bu makineye
            // ULASMIYORDU (sahada tani paketiyle bulundu: 6 RDP sunucusu, 1 yoklanan).
            // Artik elle verilen sunucular ONCE gelir, RDP sunuculari ardindan eklenir.
            // Print360 olmayanlar SunucuSagligi ile hizla elenir, kimseyi bekletmez.
        }

        foreach (var ip in RdpSunucularBul())
        {
            string u = yap(ip);
            bool var_ = false;
            foreach (var x in sonuc) if (string.Equals(x, u, StringComparison.OrdinalIgnoreCase)) { var_ = true; break; }
            if (!var_) sonuc.Add(u);
        }
        lock (sonCalisanSunucular)
            foreach (var u in sonCalisanSunucular)
            {
                bool var_ = false;
                foreach (var x in sonuc) if (string.Equals(x, u, StringComparison.OrdinalIgnoreCase)) { var_ = true; break; }
                if (!var_) sonuc.Add(u);
            }
        return CalisanlaraIndirge(sonuc);
    }

    static bool BilinenAdres(string url)
    {
        lock (sonCalisanSunucular)
            return sonCalisanSunucular.Exists(x => string.Equals(x, url, StringComparison.OrdinalIgnoreCase));
    }

    static List<string> BilinenAdresler() { lock (sonCalisanSunucular) return new List<string>(sonCalisanSunucular); }

    static List<string> CalisanlaraIndirge(List<string> adresler)
    {
        return RdpAlgilama.YanlisPortlariEle(adresler, BilinenAdresler(), saglik.HataVar);
    }

    static string RdpSunucusuBul()
    {
        string ip = RdpAktifSunucu();
        if (ip != null)
        {
            if (ip != sonRdpSunucu)
            {
                Log("RDP sunucusu otomatik bulundu: " + ip + " (ayar gerekmedi)");
                sonRdpSunucu = ip;
            }
            return ip;
        }
        return sonRdpSunucu;   // RDP o an kapaliysa son bilinen sunucuyu kullan
    }

    // RDP oturumu acilir/kapanirsa ANINDA tepki ver (5 sn'de bir bakar):
    // kalp atisi dongusunu uyandirir, boylece 60 sn beklenmez.
    static readonly ManualResetEvent hbTetik = new ManualResetEvent(false);

    // ESKIDEN yalnizca ILK oturumun IP'si izleniyordu: ikinci bir sunucuya acilan
    // oturum ne gunluge yaziliyor ne donguyu uyandiriyordu; birden fazla oturumdan
    // biri kapaninca hicbir sey yazilmiyordu; baglanti listesinin sirasi degisince
    // de sahte "ACILDI" satirlari cikiyordu. Artik oturumlarin KUMESI karsilastirilir.
    static void RdpIzleyici()
    {
        var onceki = new List<string>();
        while (true)
        {
            try
            {
                var simdi = RdpSunucularBul();
                List<string> acilan, kapanan;
                if (RdpDegisimi(onceki, simdi, out acilan, out kapanan))
                {
                    foreach (var s in acilan)
                        Log("RDP oturumu ACILDI: " + s + " - sunucuya hemen baglaniliyor.");
                    foreach (var s in kapanan)
                        Log("RDP oturumu KAPANDI: " + s + (simdi.Count > 0 ? " (acik kalan: " + string.Join(", ", simdi) + ")" : "."));
                    if (acilan.Count > 0)
                    {
                        sonRdpSunucu = acilan[acilan.Count - 1];
                        saglik.Sifirla();   // yeni oturum: bekleme suresi "hemen baglaniliyor"u engellemesin
                    }
                    rdpAcik = simdi.Count > 0;
                    onceki = simdi;
                    hbTetik.Set();   // kalp atisi dongusu hemen calissin
                }
            }
            catch { }
            Thread.Sleep(5000);
        }
    }

    // Iki RDP oturum listesi arasindaki fark (sira onemsiz). Degisim varsa true.
    internal static bool RdpDegisimi(List<string> onceki, List<string> simdi, out List<string> acilan, out List<string> kapanan)
    {
        acilan = simdi.Where(x => !onceki.Contains(x)).ToList();
        kapanan = onceki.Where(x => !simdi.Contains(x)).ToList();
        return acilan.Count > 0 || kapanan.Count > 0;
    }

    static string BaseUrl(Dictionary<string, string> cfg)
    {
        var rdpPort = RdpPortlari();
        string server = RdpAlgilama.SunucuGecerli(cfg.ContainsKey("Server") ? cfg["Server"].Split(',', ';')[0] : "", rdpPort);
        // Server bos veya "auto" ise: aktif RDP baglantisindan sunucuyu otomatik bul
        if (server.Length == 0 || server.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            server = RdpSunucusuBul();
            if (string.IsNullOrEmpty(server)) return null;  // henuz RDP acilmamis
        }
        bool https = !cfg.ContainsKey("UseHttps") || cfg["UseHttps"].Trim() != "0";
        // Server=host:port biciminde port verilmisse ona dokunma; yoksa Port ayarini
        // ya da varsayilani (HTTPS 8443 / HTTP 8360) kullan.
        if (!server.Contains(":"))
        {
            string port = RdpAlgilama.GecerliPort(cfg.ContainsKey("Port") ? cfg["Port"] : "", rdpPort);
            if (port.Length == 0) port = https ? "8443" : "8360";
            server += ":" + port;
        }
        // Guncelleme ve yedek bildirimler de calisan porta gitsin
        return RdpAlgilama.CalisanAdres((https ? "https://" : "http://") + server, BilinenAdresler(), saglik.HataVar);
    }

    // HTTPS is kanali: sunucudaki kuyrugu 3 sn'de bir yoklar, GZip'li isi indirip acar,
    // jobs klasorune birakir (yazdirma dongusu basar) ve sunucuya ACK gonderir.
    // tsclient yonlendirmesi kapali olsa bile yazdirma bu kanaldan calisir.
    // GUVENLIK AGI: VC modunda da HTTPS kuyrugu ARADA BIR yoklanir.
    // Sebep: kanalin acik sayilmasi ".vc-aktif" isaret dosyasinin VARLIGINA bakar.
    // RDP oturumu anormal koptugunda (mstsc oldurulur, ag gider) bu dosya geride
    // kalabiliyor; istemci kanali sonsuza kadar "acik" sanip HTTPS'i hic yoklamiyor
    // ve isler sunucu kuyrugunda birikip kaliyordu. Artik VC acik gorunse bile her
    // ~30 saniyede bir kuyruk yoklanir; kanal gercekten calisiyorsa kuyruk zaten
    // bostur ve bu istek bedelsizdir.
    const int VC_GUVENLIK_AGI = 10;   // 10 x 3 sn = ~30 sn

    static void JobPollLoop()
    {
        int tur = 0;
        while (true)
        {
            try
            {
                var cfg = ReadIni();
                tur++;
                // VC modu: is normalde dogrudan RDP kanalindan (Print360.VC.dll -> jobs)
                // gelir; kuyruk yoklamasi gereksizdir. Yine de yukaridaki sebeple
                // periyodik bir guvenlik yoklamasi yapilir.
                if (tur % 20 == 0) VcKalintisiniTemizle();   // eski eklenti acik bir pencerede isareti yeniden birakabilir
                bool vc = VcAcik(cfg);
                if (!vc || tur % VC_GUVENLIK_AGI == 0)
                {
                    if (vc) tur = 0;
                    // COKLU RDP: acik TUM sunucular yoklanir; is hangisinden
                    // gelirse gelsin alinir (tek sunucu secmek yanlis olurdu).
                    string key = IstemciAnahtari(cfg);
                    foreach (var baseUrl in SunucuAdresleri(cfg))
                    {
                        if (!YoklanmaliMi(baseUrl)) continue;   // erisilemeyen sunucu digerlerini bekletmesin
                        try
                        {
                            bool alindi = false;
                            // Kuyruk bosalana kadar - ama tur basina SERT sinirla.
                            // Sunucu bir isi kuyruktan dusuremezse while sonsuza
                            // kadar donerdi; sinir bunu kesin olarak engeller.
                            int sayac = 0;
                            while (sayac++ < 50 && FetchOneJob(baseUrl, key)) alindi = true;
                            if (alindi) SunucuHatirla(baseUrl);
                        }
                        catch { }   // bir sunucu erisilemezse digerleri denenmeye devam etsin
                    }
                }
            }
            catch (Exception ex) { Log("Is cekme dongusu: " + Ortak.HataDetayi(ex)); }
            Thread.Sleep(3000);
        }
    }

    // Keep-alive acik oldugu icin sunucu bosta kalan baglantiyi kapatmis olabilir;
    // .NET bunu ilk istekte anlar ve "baglanti kapatildi" hatasi verir. Bu, gecici
    // ve kendini duzelten bir durumdur: ikinci deneme taze baglanti acar. Bu yuzden
    // TEK SEFERLIK yeniden deneme yapiyoruz. Zaman asimi gibi gercek hatalarda
    // tekrar denemiyoruz - sadece dongunun bir sonraki turunu bekliyoruz.



    static bool FetchOneJob(string baseUrl, string key)
    {
        try { return FetchOneJobTek(baseUrl, key); }
        catch (WebException ex)
        {
            // NOT: istisna filtresi (catch ... when) bu derleyicide yok; durumu
            // govde icinde denetleyip ilgisiz hatalari yeniden firlatiyoruz.
            if (ex.Status != WebExceptionStatus.KeepAliveFailure &&
                ex.Status != WebExceptionStatus.ConnectionClosed) throw;
            Thread.Sleep(300);
            return FetchOneJobTek(baseUrl, key);   // taze baglantiyla bir kez daha
        }
    }

    static bool FetchOneJobTek(string baseUrl, string key)
    {
        // ADIM ADIM ZAMANLAMA: sorun sunucuda mi istemcide mi, gunlukten anlasilsin.
        //   1) yanit basligi beklenirken takiliyorsa  -> SUNUCU gec cevap veriyor
        //   2) indirme sirasinda takiliyorsa          -> AG / aktarim yavas
        //   3) onay (ACK) sirasinda takiliyorsa       -> SUNUCU mesgul
        // Her asamanin suresi ve aktarilan boyut kaydedilir.
        string asama = "baglanti kuruluyor";
        var kron = System.Diagnostics.Stopwatch.StartNew();
        long basligaKadar = 0, indirmeBitis = 0;
        long ham = 0, acilmis = 0;

        string qs = "?machine=" + Uri.EscapeDataString(Environment.MachineName) + "&key=" + Uri.EscapeDataString(key);
        var req = (HttpWebRequest)WebRequest.Create(baseUrl + "/api/jobs" + qs);
        req.Method = "GET";
        // ILK baglanti TLS dogrulamasi yuzunden 20+ saniye surebiliyor (bkz.
        // P360WebClient aciklamasi); eski 20 sn'lik sinir bu yuzden yetmiyordu.
        req.Timeout = 60000;
        req.ReadWriteTimeout = 120000;
        Ortak.VekilUygula(req);   // dogrudan / Windows vekil ayari (bkz. Ortak.VekilDegerlendir)
        try
        {
            asama = "sunucudan yanit bekleniyor";
            using (var resp = (HttpWebResponse)req.GetResponse())
            {
                basligaKadar = kron.ElapsedMilliseconds;
                Ayr("HTTP GET " + Maskeli(req.RequestUri.ToString()) + " -> " + (int)resp.StatusCode + " (" + basligaKadar + " ms, "
                    + (Ortak.DogrudanBaglan ? "dogrudan" : "vekil ayari") + ")"
                    + (resp.StatusCode == HttpStatusCode.NoContent ? " - kuyrukta is yok" : " - is var: " + resp.Headers["X-Job-Id"]));
                SaglikBasarili(baseUrl);
                string duzeldi = IsHatasi(baseUrl).Duzeldi("sunucudan yeniden is alinabiliyor (" + baseUrl + ")");
                if (duzeldi != null) Log(duzeldi);
                if (resp.StatusCode == HttpStatusCode.NoContent) return false;
                ham = resp.ContentLength;
                // Sunucu adlari YUZDE-KODLU gonderir (HTTP basliklari ASCII tasir;
                // Turkce harfler aksi halde bozuluyordu ve onay eslesmiyordu).
                // Kimlik AYNEN geri gonderilir - kodlu hali zaten URL-guvenli.
                string id = resp.Headers["X-Job-Id"] ?? "";
                // Once SAF ASCII basligi (yeni sunucu), yoksa yuzde-kodlu (eski sunucu).
                string fnameB64 = resp.Headers["X-File-Name-B64"];
                string fname = (fnameB64 != null) ? Ortak.B64Coz(fnameB64) : null;
                if (fname == null) fname = Ortak.YuzdeCoz(resp.Headers["X-File-Name"] ?? (id + ".pdf"));
                fname = Ortak.IsDosyaAdiGuvenli(fname);   // yol, ayrilmis ad ve tur denetimi
                IsKaynagiHatirla(fname, baseUrl);         // "basildi" bildirimi bu sunucuya gidecek
                string hedef = Path.Combine(jobsDir, fname);
                bool zatenVar = File.Exists(hedef) || File.Exists(Path.Combine(doneDir, fname));
                if (!zatenVar)
                {
                    asama = "is indiriliyor";
                    // GECICI AD SURECE VE IS PARCACIGINA OZEL: ayni PC'de iki ajan (iki
                    // Windows kullanicisi) ayni isi ayni anda indirirse ayni .tmp'ye
                    // yazip birbirinin dosyasini bozuyordu.
                    string tmp = hedef + "." + Process.GetCurrentProcess().Id + "." + Thread.CurrentThread.ManagedThreadId + ".tmp";
                    bool yazmaEvresi = false;   // hata diske yazarken mi (izin/disk) agdan okurken mi (baglanti)?
                    try
                    {
                        using (var gz = new System.IO.Compression.GZipStream(resp.GetResponseStream(),
                                   System.IO.Compression.CompressionMode.Decompress))
                        {
                            yazmaEvresi = true;
                            using (var fs = File.Create(tmp))
                            {
                                var buf = new byte[81920]; int n;
                                while (true)
                                {
                                    yazmaEvresi = false;
                                    n = gz.Read(buf, 0, buf.Length);
                                    if (n <= 0) break;
                                    yazmaEvresi = true;
                                    fs.Write(buf, 0, n); acilmis += n;
                                }
                            }
                        }
                        yazmaEvresi = true;
                        if (File.Exists(hedef)) { try { File.Delete(tmp); } catch { } }   // baska ajan once bitirdi
                        else File.Move(tmp, hedef);
                    }
                    catch (Exception ex)
                    {
                        // AKTARIM YARIDA KESILDIYSE eskiden HICBIR IZ kalmiyordu: hata
                        // WebException degil IOException/InvalidDataException olarak geliyor,
                        // ust katmandaki bos catch { } onu yutuyordu; yarim .tmp ortada kaliyordu.
                        try { File.Delete(tmp); } catch { }
                        string neden = !yazmaEvresi ? "AKTARIM YARIDA KESILDI (baglanti koptu ya da veri bozuk geldi)"
                                     : ex is UnauthorizedAccessException ? "DOSYA YAZILAMADI (jobs klasorune yazma izni yok)"
                                     : "DOSYA YAZILAMADI (disk dolu / dosya kilitli)";
                        HataKaydet("IS INDIRILEMEDI [" + baseUrl + "]: " + fname + " | " + neden + " | " + (acilmis / 1024)
                                   + " KB acilmisti, gecen " + kron.ElapsedMilliseconds + " ms", ex);
                        foreach (var satir in IsHatasi(baseUrl).Hata("IS INDIRILEMEDI [" + baseUrl + "]: " + fname + " | " + neden + " | "
                                     + Ortak.HataDetayi(ex)
                                     + " | onay gonderilmedi: is sunucuda kuyrukta kaldi, yeniden indirilecek"))
                            Ortak.Gunluk(logFile, satir + (satir.StartsWith("IS INDIRILEMEDI") ? " | " + (acilmis / 1024) + " KB acilmisti, gecen "
                                         + kron.ElapsedMilliseconds + " ms" : ""));
                        return false;
                    }
                    indirmeBitis = kron.ElapsedMilliseconds;
                    Adim(1, "IS BULUNDU", fname,
                         "sunucu kuyrugunda bekleyen is alindi (yanit " + basligaKadar + " ms)");
                    Adim(2, "INDIRILDI", (ham > 0 ? (ham / 1024) : 0) + " KB -> " + (acilmis / 1024) + " KB",
                         "sikistirilmis veri indirilip acildi (" + (indirmeBitis - basligaKadar) + " ms)");
                    Log(string.Format(
                        "Is alindi [HTTPS]: {0}  |  sunucu yaniti {1} ms  |  indirme {2} ms  |  {3} KB sikistirilmis -> {4} KB",
                        fname, basligaKadar, indirmeBitis - basligaKadar,
                        ham > 0 ? (ham / 1024) : 0, acilmis / 1024));
                }
                else indirmeBitis = kron.ElapsedMilliseconds;

                // ACK: kuyruktan dusur (dosya zaten alinmissa da onayla)
                bool onayOk = false;
                if (id.Length > 0)
                {
                    asama = "onay (ACK) gonderiliyor";
                    try
                    {
                        using (var wc = new P360WebClient())
                            wc.UploadString(baseUrl + "/api/jobs/done" + qs + "&id=" + id, "POST", "");
                        onayOk = true;
                        if (!zatenVar)
                        {
                            Adim(3, "ONAYLANDI", fname,
                                 "sunucuya teslim onayi gonderildi; is kuyruktan dusuruldu ("
                                 + (kron.ElapsedMilliseconds - indirmeBitis) + " ms)");
                            Log("Onay gonderildi: " + fname + "  (" + (kron.ElapsedMilliseconds - indirmeBitis) + " ms)");
                        }
                    }
                    catch (WebException wex)
                    {
                        // Sunucu 500 dondurduyse dosyayi silememis demektir. Bunu
                        // "OK" sanip donguye devam edersek ayni isi sonsuza kadar
                        // onaylariz (sahada saniyede 8 kez yasandi).
                        // Yanit HIC gelmediyse onay reddedilmedi, yolda KAYBOLDU: ayri anlatilir.
                        var cevap = wex.Response as HttpWebResponse;
                        if (cevap != null)
                            Log("ONAY REDDEDILDI (" + (int)cevap.StatusCode + "): " + fname + " | " + HataAcikla(wex));
                        else
                            Log("ONAY GONDERILEMEDI (baglanti): " + fname + " | " + HataAcikla(wex)
                                + " | is zaten alindi: sunucu yeniden verirse indirilmez, yalnizca yeniden onaylanir (cift baski olmaz)");
                    }
                }

                // SONSUZ DONGU KORUMASI: sunucu ayni isi arka arkaya veriyorsa
                // (silinemiyor), onay basarili gorunse bile dur. Bir sonraki
                // yoklama turunda tekrar denenir; bu arada gunluk dolmaz.
                if (zatenVar)
                {
                    if (sonTekrarEdenIs == fname)
                    {
                        if ((DateTime.Now - sonTekrarUyari).TotalMinutes >= 1)
                        {
                            sonTekrarUyari = DateTime.Now;
                            Log("UYARI: Sunucu ayni isi tekrar veriyor (kuyruktan dusuremiyor): " + fname
                              + " | onay " + (onayOk ? "kabul edildi" : "REDDEDILDI")
                              + " | sunucu bu isi kuyruktan silemiyor. Once SUNUCU SURUMUNU"
                              + " guncelleyin (2026.09.01.1248 ve ustu); duzelmezse sunucu"
                              + " gunlugunde 'Onaylanan is kuyrukta bulunamadi' satirina bakin.");
                        }
                        return false;
                    }
                    sonTekrarEdenIs = fname;
                    return false;
                }
                sonTekrarEdenIs = null;
                return onayOk;
            }
        }
        catch (WebException ex)
        {
            if (ex.Status != WebExceptionStatus.KeepAliveFailure &&
                ex.Status != WebExceptionStatus.ConnectionClosed)
            {
                // Hangi ASAMADA takildigini yaziyoruz: "sunucudan yanit bekleniyor"
                // goruluyorsa sorun SUNUCUDA, "is indiriliyor" goruluyorsa AG'da.
                // Ilk hata ANINDA yazilir; ayni hata tekrar ederse sayilir; FARKLI bir
                // hata hemen yazilir (eskiden 2 dk'lik kisitlama araya gireni yutuyordu).
                // Sure (ms) mesaja girmez: her denemede farkli olur, tekrar sayilamazdi.
                HataKaydet("IS ALINAMADI [" + baseUrl + "] asama: " + asama + " | gecen " + kron.ElapsedMilliseconds + " ms | " + HataAcikla(ex, baseUrl), ex);
                foreach (var satir in IsHatasi(baseUrl).Hata(string.Format("IS ALINAMADI [{0}] asama: {1} | durum: {2} | {3} | {4}",
                             baseUrl, asama, ex.Status, HataAcikla(ex, baseUrl), Ortak.HataDetayi(ex))))
                    Ortak.Gunluk(logFile, satir + (satir.StartsWith("IS ALINAMADI") ? " | gecen " + kron.ElapsedMilliseconds + " ms" : ""));
                YoluDegerlendir(baseUrl, ex);
                return false;
            }
            throw;   // gecici baglanti hatasi: cagiran tek sefer yeniden dener
        }
    }

    static void HeartbeatLoop()
    {
        Thread.Sleep(1500);   // tepsi simgesi kurulsun (ilk baglanti bildirimi balon olarak cikabilsin)
        bool lastOk = false, first = true;
        while (true)
        {
            var cfg = ReadIni();
            // Yazici saglik taramasi baglantidan BAGIMSIZ yapilir: sunucu yokken de
            // arayuzdeki yazici listesi dolu ve guncel kalir.
            try { sonYaziciRapor = YaziciSaglikRaporu(); }
            catch (Exception ex) { Log("Yazici taramasi: " + Ortak.HataDetayi(ex)); }
            // VC modu: heartbeat + yazici sagligi RDP kanalindan (HTTPS/IP/port gerekmez)
            if (VcAcik(cfg))
            {
                string prn2 = ""; try { prn2 = new System.Drawing.Printing.PrinterSettings().PrinterName; } catch { }
                string os2 = ""; try { os2 = Environment.OSVersion.VersionString; } catch { }
                VcYaz("HB", "machine=" + Environment.MachineName + ";user=" + Environment.UserName
                          + ";printer=" + prn2 + ";os=" + os2 + ";ver=" + Surum.V);
                try
                {
                    string r = sonYaziciRapor;
                    if (r.Length > 0) VcYaz("YAZICI", Environment.MachineName + "\n" + r);
                }
                catch (Exception ex) { Log("Yazici sagligi (VC): " + Ortak.HataDetayi(ex)); }
                // VC modunda gercek baglanti gostergesi: mstsc icindeki eklenti
                // vc-outbox'taki .msg dosyalarini tuketiyorsa kanal calisiyordur.
                // Dosyalar birikiyorsa (RDP kapali / eklenti yok) baglanti yok demektir.
                int bekleyen = 0;
                try { bekleyen = Directory.GetFiles(vcOutbox, "*.msg").Length; } catch { }
                bool vcCalisiyor = bekleyen <= 2;   // 1-2 mesaj gecici gecikme sayilir
                durumKanal = "RDP Virtual Channel (VC modu)";
                if (vcCalisiyor)
                {
                    durumZaman = DateTime.Now;
                    durumMetin = "Baglanti: RDP kanali uzerinden (HTTPS gerekmiyor)";
                    DurumBildir(true, "Print360 baglandi",
                        "RDP sanal kanali uzerinden calisiyor (ayar gerekmiyor).",
                        "RDP kanali uzerinden baglandi.");
                }
                else
                {
                    durumMetin = "RDP kanali yanit vermiyor (" + bekleyen + " mesaj bekliyor) - RDP oturumu acik mi?";
                    DurumBildir(false, "Print360 baglanti yok",
                        "RDP sanal kanali yanit vermiyor. RDP oturumu kapali olabilir.");
                }
                if (first) { Log("VC modu: onay/sayac/heartbeat RDP kanalindan gidiyor (HTTPS kapali)."); first = false; }
                hbTetik.Reset(); hbTetik.WaitOne(60000);   // RDP degisiminde erken uyanir
                continue;
            }
            // COKLU RDP: TUM acik sunuculara kalp atisi gonderilir. Kullanici ayni
            // anda 5 sunucuya baglanabilir; hepsi bu istemciyi "cevrimici" gormeli
            // ve is gonderebilmelidir.
            var sunucular = SunucuAdresleri(cfg);
            if (sunucular.Count > 0)
            {
                string prn = "";
                try { prn = new System.Drawing.Printing.PrinterSettings().PrinterName; } catch { }
                string os = "";
                try { os = Environment.OSVersion.VersionString; } catch { }
                string key = IstemciAnahtari(cfg);

                var basarili = new List<string>();
                string sonHataMesaji = "";
                foreach (var baseUrl in sunucular)
                {
                    if (!YoklanmaliMi(baseUrl)) { sonHataMesaji = "sunucu su an erisilemiyor (bekleme suresinde): " + baseUrl; continue; }
                    string url = baseUrl + "/api/heartbeat?machine=" + Uri.EscapeDataString(Environment.MachineName)
                               + "&printer=" + Uri.EscapeDataString(prn)
                               + "&user=" + Uri.EscapeDataString(Environment.UserName)
                               + "&os=" + Uri.EscapeDataString(os)
                               + "&key=" + Uri.EscapeDataString(key)
                               + "&iid=" + KurulumKimligi();
                    try
                    {
                        var hbKron = System.Diagnostics.Stopwatch.StartNew();
                        using (var wc = new P360WebClient()) wc.UploadString(url, "POST", "");
                        Ayr("Kalp atisi -> " + baseUrl + " OK (" + hbKron.ElapsedMilliseconds + " ms) | varsayilan yazici: " + prn);
                        basarili.Add(baseUrl);
                        SunucuHatirla(baseUrl);
                        SaglikBasarili(baseUrl);
                        try
                        {
                            string rapor = sonYaziciRapor;
                            if (rapor.Length > 0)
                                using (var wc = new P360WebClient())
                                {
                                    wc.Encoding = Encoding.UTF8;
                                    wc.UploadString(baseUrl + "/api/printers?machine=" + Uri.EscapeDataString(Environment.MachineName)
                                                  + "&key=" + Uri.EscapeDataString(key), "POST", rapor);
                                }
                        }
                        catch { }
                    }
                    catch (Exception ex)
                    {
                        sonHataMesaji = HataAcikla(ex, baseUrl);
                        HataKaydet("KALP ATISI BASARISIZ [" + baseUrl + "] | " + sonHataMesaji, ex);
                        YoluDegerlendir(baseUrl, ex);
                    }
                }

                if (basarili.Count > 0)
                {
                    for (int bi = 0; bi < basarili.Count; bi++)
                        try { BekleyenBildirimleriGonder(basarili[bi], key, bi == 0); } catch { }
                    if (!lastOk || first)
                        Log("BAGLANTI: " + basarili.Count + "/" + sunucular.Count + " sunucuya baglandi ("
                            + string.Join(", ", basarili.ToArray()) + ")");
                    lastOk = true;
                    durumZaman = DateTime.Now;
                    sunucuBagli = basarili.Count;   // tepsi ipucu bunu gosterir
                    durumKanal = basarili.Count == 1 ? basarili[0]
                               : basarili.Count + " sunucu: " + string.Join(" , ", basarili.ToArray());
                    durumMetin = "Baglanti: " + basarili.Count + " sunucuya baglandi"
                               + (sunucular.Count > basarili.Count
                                  ? " (" + (sunucular.Count - basarili.Count) + " sunucuda Print360 yok)" : "");
                    // Balonda KISA bilgi: "Sunucuya baglandi" (+ birden fazlaysa sayi)
                    DurumBildir(true, "Print360 baglandi",
                        basarili.Count + " sunucuya baglandi: " + string.Join(", ", basarili.ToArray()),
                        basarili.Count == 1 ? "Sunucuya baglandi." : basarili.Count + " sunucuya baglandi.");
                }
                else
                {
                    if (lastOk || first)
                        Log("BAGLANTI: Hicbir sunucuya ulasilamadi (" + sunucular.Count + " adres denendi): " + sonHataMesaji);
                    lastOk = false;
                    sunucuBagli = 0;
                    durumKanal = sunucular.Count + " adres denendi: " + string.Join(" , ", sunucular.ToArray());
                    VpnIpucu(sunucular[0]);   // ag durumu tazelensin
                    string vpnNotu = agVpnSayisi > 0
                        ? "VPN acik: VPN/guvenlik duvari kurali sunucunun Print360 portuna (HTTPS 8443) izin vermeli." : "";
                    if (vpnNotu.Length > 0 && (lastVpnNotu != vpnNotu)) { Log("BAGLANTI: " + vpnNotu); lastVpnNotu = vpnNotu; }
                    if (rdpAcik)
                    {
                        durumMetin = "UYARI: Acik RDP sunucularinin hicbirinde Print360 yanit vermiyor. " + vpnNotu;
                        DurumBildir(false, "Print360 sunucusu bulunamadi",
                            "RDP baglantisi var ama hicbir sunucuda Print360 yanit vermiyor.\r\n"
                            + (vpnNotu.Length > 0 ? vpnNotu : "Sunucuya Print360-Server-Setup.exe kurulu mu?"));
                    }
                    else
                    {
                        durumMetin = "Sunucuya ulasilamiyor: " + sonHataMesaji;
                        string agNotu = VpnIpucu(sunucular[0]);
                        DurumBildir(false, "Print360 baglanti yok", agNotu.Length > 0 ? agNotu : "Sunucuya ulasilamiyor.");
                    }
                }
                first = false;
            }
            else
            {
                durumKanal = "HTTPS (sunucu otomatik araniyor)";
                // RDP penceresi acik ama adres yok: yerel tunel ya da baglanti kurulmadi
                durumMetin = RdpSurecleri().Count > 0
                    ? "RDP penceresi acik ama sunucu adresi belirlenemedi (tunel/ag gecidi olabilir). Print360.ini'de Server= yazin."
                    : "RDP baglantisi bekleniyor - sunucu henuz bulunamadi";
                DurumBildir(false, "Print360 baglanti yok",
                    "Sunucu bulunamadi. RDP baglantisi acildiginda otomatik baglanacak.");
            }
            hbTetik.Reset(); hbTetik.WaitOne(60000);   // RDP acilinca/kapaninca erken uyanir
        }
    }

    // Yerel yazicilarin sagligi (WMI Win32_Printer + Win32_PrintJob).
    // Satir formati: "yazici","durum","hata","kuyruk"
    static string YaziciSaglikRaporu()
    {
        var sb = new StringBuilder();
        try
        {
            // Kuyruk uzunluklari (tek sorgu; Name = "Yazici, IsNo")
            var kuyruk = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var js = new System.Management.ManagementObjectSearcher("SELECT Name FROM Win32_PrintJob"))
                    foreach (System.Management.ManagementObject j in js.Get())
                    {
                        string n = Convert.ToString(j["Name"]);
                        int vi = n.LastIndexOf(',');
                        string yz = vi > 0 ? n.Substring(0, vi).Trim() : n;
                        int c; kuyruk.TryGetValue(yz, out c); kuyruk[yz] = c + 1;
                    }
            }
            catch { }

            using (var ps = new System.Management.ManagementObjectSearcher(
                       "SELECT Name, PrinterStatus, DetectedErrorState, WorkOffline FROM Win32_Printer"))
                foreach (System.Management.ManagementObject p in ps.Get())
                {
                    string ad = Convert.ToString(p["Name"]);
                    if (SanalYazici(ad)) continue;
                    int st = 0; try { st = Convert.ToInt32(p["PrinterStatus"]); } catch { }
                    int err = 0; try { err = Convert.ToInt32(p["DetectedErrorState"]); } catch { }
                    bool off = false; try { off = p["WorkOffline"] != null && (bool)p["WorkOffline"]; } catch { }
                    int q; kuyruk.TryGetValue(ad, out q);
                    sb.Append('"').Append(ad.Replace("\"", "\"\"")).Append("\",\"")
                      .Append(YaziciDurum(st, off)).Append("\",\"")
                      .Append(YaziciHata(err)).Append("\",\"").Append(q).Append("\"\r\n");
                }
        }
        catch (Exception ex) { Log("Yazici taramasi: " + Ortak.HataDetayi(ex)); }
        return sb.ToString();
    }

    static bool SanalYazici(string ad)
    {
        string[] sanal = { "Microsoft Print to PDF", "Microsoft XPS", "OneNote", "Fax", "Print360", "PDF24", "Foxit" };
        foreach (var s in sanal)
            if (ad.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    static string YaziciDurum(int st, bool off)
    {
        if (off) return "Cevrimdisi";
        switch (st)
        {
            case 3: return "Hazir";
            case 4: return "Yazdiriyor";
            case 5: return "Isiniyor";
            case 6: return "Durduruldu";
            case 7: return "Cevrimdisi";
            default: return "Bilinmiyor";
        }
    }

    static string YaziciHata(int err)
    {
        switch (err)
        {
            case 0: case 1: case 2: return "";
            case 3: return "Kagit az";
            case 4: return "Kagit bitti";
            case 5: return "Toner az";
            case 6: return "Toner bitti";
            case 7: return "Kapak acik";
            case 8: return "Kagit sikismasi";
            case 9: return "Cevrimdisi";
            case 10: return "Servis gerekli";
            case 11: return "Cikti tepsisi dolu";
            default: return "Hata #" + err;
        }
    }

    static void PushToServer(string csvLine, string kaynak = null)
    {
        var cfg = ReadIni();
        // VC modu: sayac/onay HTTPS yerine RDP kanalindan (ayar gerekmez)
        if (VcAcik(cfg)) { VcYaz("SAYAC", csvLine); return; }
        string baseUrl = kaynak ?? BaseUrl(cfg);
        if (baseUrl == null) return;
        string key = IstemciAnahtari(cfg);
        string url = baseUrl + "/api/printed?machine=" + Uri.EscapeDataString(Environment.MachineName)
                   + "&key=" + Uri.EscapeDataString(key);
        try
        {
            using (var wc = new P360WebClient())
            {
                wc.Encoding = Encoding.UTF8;
                wc.UploadString(url, "POST", csvLine);
            }
            Ayr("'Basildi' bildirimi sunucuya iletildi: " + csvLine);
        }
        catch (Exception ex)
        {
            // Eskiden yalnizca gunluge yaziliyordu ve "sunucu RDP surucu
            // yonlendirmesiyle geri ceker" varsayiliyordu; yonlendirme kapaliysa
            // BILDIRIM KAYBOLUYOR, is panelde sonsuza kadar "Teslim edildi"
            // kaliyordu. Artik kalici bir bekleme dosyasina yazilir ve sunucuya
            // ulasilinca gonderilir.
            BildirimBeklet(csvLine, kaynak);
            Log("BILDIRIM BEKLETILIYOR: 'basildi' bildirimi sunucuya iletilemedi; sunucuya ulasilinca gonderilecek | "
                + HataAcikla(ex));
        }
    }

    // ------------------------------------------------------------------
    // GONDERILEMEYEN BILDIRIMLER (kalici). Ajan kapanip acilsa, surum
    // guncellense de kaybolmaz.
    // ------------------------------------------------------------------
    static readonly object bildirimKilit = new object();
    static string BekleyenBildirimDosyasi { get { return Path.Combine(baseDir, "stats", "gonderilemeyen-bildirimler.csv"); } }

    // Satir bicimi: hedef sunucu biliniyorsa "<adres>\t<csv>", bilinmiyorsa yalniz "<csv>"
    // (eski surumlerin yazdigi satirlar da boyledir: ilk ulasilan sunucuya gider).
    static void BildirimBeklet(string csvLine, string kaynak = null)
    {
        lock (bildirimKilit)
        {
            try { File.AppendAllText(BekleyenBildirimDosyasi, (kaynak != null ? kaynak + "\t" : "") + csvLine.TrimEnd('\r', '\n') + "\r\n"); }
            catch (Exception ex) { Log("UYARI: bildirim bekletilemedi, KAYBOLACAK: " + Ortak.HataDetayi(ex) + " | " + csvLine); }
        }
    }

    static int BekleyenBildirimSayisi()
    {
        lock (bildirimKilit)
        {
            try { return File.Exists(BekleyenBildirimDosyasi) ? File.ReadAllLines(BekleyenBildirimDosyasi).Count(l => l.Trim().Length > 0) : 0; }
            catch { return 0; }
        }
    }

    // Sunucuya ulasildiginda cagrilir. Sunucu tek istekte 10.000 karakterden
    // uzun govdeyi reddettigi icin parcalar halinde gonderilir; gonderilen
    // satirlar dosyadan cikarilir, gonderilemeyenler kalir.
    static string BildirimHedefi(string satir, out string csv)
    {
        int t = satir.IndexOf('\t');
        if (t > 0 && satir.StartsWith("http", StringComparison.OrdinalIgnoreCase)) { csv = satir.Substring(t + 1); return satir.Substring(0, t); }
        csv = satir; return null;
    }

    // baseUrl'e ait bekleyen bildirimleri gonderir. varsayilan=true ise hedefi
    // belirtilmemis (eski) satirlar da bu sunucuya gider. Diger sunucularin satirlari
    // dosyada kalir; o sunucuya ulasilinca gonderilir.
    static void BekleyenBildirimleriGonder(string baseUrl, string key, bool varsayilan = true)
    {
        lock (bildirimKilit)
        {
            string dosya = BekleyenBildirimDosyasi;
            List<string> satirlar;
            try
            {
                if (!File.Exists(dosya)) return;
                satirlar = File.ReadAllLines(dosya).Where(l => l.Trim().Length > 0).ToList();
            }
            catch (Exception ex) { Log("Bekleyen bildirimler okunamadi: " + Ortak.HataDetayi(ex)); return; }
            if (satirlar.Count == 0) { try { File.Delete(dosya); } catch { } return; }
            var digerleri = new List<string>();
            var bizim = new List<string>(); var bizimSatir = new List<string>();
            foreach (var s in satirlar)
            {
                string csv, h = BildirimHedefi(s, out csv);
                // Hedef sunucuya 3 gundur ulasilamiyorsa (ayardan cikarilmis olabilir)
                // bildirim kaybolmasin: ilk ulasilan sunucuya gider (eski davranis).
                DateTime z;
                if (h != null && varsayilan && csv.Length > 21 && DateTime.TryParseExact(csv.Substring(1, 19), "yyyy-MM-dd HH:mm:ss",
                        System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out z)
                    && z < DateTime.Now.AddDays(-3)) h = null;
                if (h == null ? varsayilan : string.Equals(h.TrimEnd('/'), baseUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) { bizim.Add(csv); bizimSatir.Add(s); }
                else digerleri.Add(s);
            }
            if (bizim.Count == 0) return;
            satirlar = bizim;

            string url = baseUrl + "/api/printed?machine=" + Uri.EscapeDataString(Environment.MachineName)
                       + "&key=" + Uri.EscapeDataString(key);
            int gonderilen = 0;
            while (gonderilen < satirlar.Count)
            {
                var parca = new StringBuilder();
                int i = gonderilen;
                while (i < satirlar.Count && parca.Length + satirlar[i].Length + 2 < 9000) { parca.Append(satirlar[i]).Append("\r\n"); i++; }
                // Tek satir 9000'i asiyorsa TEK BASINA gonderilir. Eskiden yalniz sayac ilerliyor, BOS
                // govde gonderiliyordu: sunucu "OK" deyince satir dosyadan silinip kayboluyordu.
                if (i == gonderilen) { parca.Append(satirlar[i]).Append("\r\n"); i++; }
                try
                {
                    using (var wc = new P360WebClient()) { wc.Encoding = Encoding.UTF8; wc.UploadString(url, "POST", parca.ToString()); }
                    gonderilen = i;
                }
                catch (Exception ex)
                {
                    Log("Bekleyen bildirimler gonderilemedi (" + gonderilen + "/" + satirlar.Count + "): " + HataAcikla(ex));
                    break;
                }
            }
            try
            {
                // Gonderilemeyenler ve baska sunucularin satirlari geri yazilir (hedefleriyle)
                var kalan = digerleri.Concat(bizimSatir.Skip(gonderilen)).ToList();
                if (kalan.Count == 0) File.Delete(dosya);
                else File.WriteAllLines(dosya, kalan.ToArray());
            }
            catch { }
            if (gonderilen > 0)
                Log("BEKLEYEN BILDIRIMLER GONDERILDI: " + gonderilen + " 'basildi' bildirimi sunucuya iletildi"
                    + (gonderilen < satirlar.Count ? " (" + (satirlar.Count - gonderilen) + " kaldi)" : ""));
        }
    }

    // done klasorunde en fazla 200 dosya tut
    static void Prune()
    {
        var files = new DirectoryInfo(doneDir).GetFiles().OrderByDescending(f => f.CreationTime).Skip(200);
        foreach (var f in files) { try { f.Delete(); } catch { } }
        // failed klasoru HIC temizlenmiyordu: basilamayan her is diskte sonsuza
        // kadar kaliyordu. Inceleme icin son 100 dosya / 30 gun tutulur.
        try
        {
            if (Directory.Exists(failedDir))
            {
                var hepsi = new DirectoryInfo(failedDir).GetFiles().OrderByDescending(f => f.CreationTime).ToList();
                for (int i = 0; i < hepsi.Count; i++)
                    if (i >= 100 || hepsi[i].CreationTime < DateTime.Now.AddDays(-30))
                        try { hepsi[i].Delete(); } catch { }
            }
        }
        catch { }
    }

    static Dictionary<string, string> ReadIni()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Action<string, bool> oku = (yol, yalnizBaglanti) =>
        {
            if (!File.Exists(yol)) return;
            foreach (var line in File.ReadAllLines(yol))
            {
                var t = line.Trim();
                if (t.Length == 0 || t.StartsWith(";") || t.StartsWith("#")) continue;
                int i = t.IndexOf('=');
                if (i <= 0) continue;
                string k = t.Substring(0, i).Trim();
                if (yalnizBaglanti && !RdpAlgilama.BaglantiAnahtarlari.Contains(k, StringComparer.OrdinalIgnoreCase)) continue;
                d[k] = t.Substring(i + 1).Trim();
            }
        };
        oku(iniFile, false);
        try { oku(BaglantiDosyasi, true); } catch { }   // bozuk/kilitli kullanici dosyasi ajani durdurmasin
        return d;
    }


    // BAGLANTI MALIYETI OLCULDU: TCP el sikismasi ~25 ms, ama ILK HTTPS istegi
    // ~17-27 SANIYE suruyor. Sebep TLS el sikismasindaki sertifika zinciri
    // dogrulamasi: kendinden imzali sertifikanin iptal listesine ulasilamiyor ve
    // Windows zaman asimini bekliyor. Sonraki istekler ~70 ms - cunku baglanti
    // ve dogrulama sonucu yeniden kullaniliyor.
    //
    // Bu yuzden KEEP-ALIVE ACIK olmalidir: bedel bir kez odenir. Baglantiyi her
    // istekte kapatmak, her yoklamada 20+ saniyelik el sikismasi demek olur ve
    // istekler zaman asimina ugrar. (Bir sure oyle denendi, isler inmedi.)
    //
    // Keep-alive'in bilinen riski, sunucunun bosta kalan baglantiyi kapatmasi ve
    // .NET'in onu hala canli sanmasidir; bu FetchOneJob icinde tek seferlik
    // yeniden deneme ile karsilanir.
    class P360WebClient : WebClient
    {
        protected override WebRequest GetWebRequest(Uri adres)
        {
            var r = base.GetWebRequest(adres);
            var h = r as HttpWebRequest;
            if (h != null) { h.Timeout = 60000; h.ReadWriteTimeout = 120000; Ortak.VekilUygula(h); }
            return r;
        }
    }

    // Gunluk dosyasi 5 MB'i gecince .1 uzantisiyla devreder; iki kusak tutulur.
    // Boylece yogun sunucularda gunluk suresiz buyuyup diski doldurmaz.


    // Kilitli + devreden gunluk: bkz. Ortak.Gunluk (ajan yedi thread calistirir)
    static void Log(string msg)
    {
        Ortak.Gunluk(logFile, msg);
        if (msg != null && msg.Contains(Ortak.HATA_ONEKI)) Ortak.Gunluk(HataDosyasi, msg);   // tam hata kaydi
    }

    // KESINTISIZ HATA KAYDI. client.log tekrarlari ozetler (gunluk sismesin); hatalar.log HER
    // denemeyi filtresiz ve tam ayrintiyla yazar. 5 MB'de devreder.
    static string HataDosyasi { get { return Path.Combine(Path.GetDirectoryName(logFile), "hatalar.log"); } }
    static void HataKaydet(string baslik, Exception ex) { Ortak.Gunluk(HataDosyasi, baslik + " | " + Ortak.HataDetayi(ex)); }

    // ==================== ARAYUZ ====================
    // Tepsi simgesi + durum penceresi: baglanti durumu, yazici listesi, gorevler.
    static System.Windows.Forms.NotifyIcon tepsi;
    static DurumPenceresi pencere;
    static System.Windows.Forms.Form senkron;   // UI thread'ine Invoke koprusu

    static System.Drawing.Icon SimgeYukle()
    {
        try
        {
            string ico = Path.Combine(baseDir, "Print360.ico");
            if (File.Exists(ico)) return new System.Drawing.Icon(ico);
        }
        catch { }
        return System.Drawing.SystemIcons.Application;
    }

    // Tepsi simgesinin ipucu: fareyle uzerine gelindiginde CANLI durum gorunur.
    //   1. satir : bagli mi, kac sunucuya
    //   2. satir : hangi yaziciya basacak
    //   3. satir : bekleyen is varsa sayisi, yoksa son temas saati
    // NotifyIcon.Text .NET'te EN FAZLA 63 karakter kabul eder (asilirsa istisna
    // atar). Bu yuzden sabit satirlar once yazilir, yazici adi kalan yere gore
    // kisaltilir. UI is parcacigindan cagrilmalidir.
    const int IPUCU_SINIR = 63;

    static void TepsiIpucuGuncelle()
    {
        var t = tepsi;
        if (t == null) return;
        try
        {
            string s1 = "Print360 - " + (durumOk ? "BAGLI" : "BAGLANTI YOK");
            if (durumOk && sunucuBagli > 1) s1 += " (" + sunucuBagli + " sunucu)";

            int bekleyen = 0;
            try { bekleyen = Directory.GetFiles(jobsDir).Length; } catch { }

            string s3;
            // Kisa tutuluyor: her karakter yazici adindan calinir (bkz. IPUCU_SINIR)
            if (bekleyen > 0) s3 = "Bekleyen: " + bekleyen + " is";
            else if (durumOk && durumZaman > DateTime.MinValue) s3 = "Son temas: " + durumZaman.ToString("HH:mm");
            else if (rdpAcik) s3 = "Sunucu araniyor";
            else s3 = "RDP bekleniyor";

            string yazici = "";
            try { var l = KisiselYaziciListesi(); if (l.Count > 0) yazici = l[0]; } catch { }
            if (yazici.Length == 0) yazici = "(secilmedi)";

            // Yazici satirina kalan yer: sinir - digerleri - iki satir sonu - etiket
            int yer = IPUCU_SINIR - s1.Length - s3.Length - 2 - 8;   // "Yazici: " = 8
            if (yer < 6) { IpucuYaz(t, s1 + "\n" + s3); return; }    // sigmiyorsa yazici satirini atla
            if (yazici.Length > yer) yazici = yazici.Substring(0, yer - 2) + "..";
            IpucuYaz(t, s1 + "\nYazici: " + yazici + "\n" + s3);
        }
        catch { }
    }

    static void IpucuYaz(System.Windows.Forms.NotifyIcon t, string s)
    {
        if (s.Length > IPUCU_SINIR) s = s.Substring(0, IPUCU_SINIR);
        try { t.Text = s; } catch { }
    }

    static void ArayuzuCalistir()
    {
        System.Windows.Forms.Application.EnableVisualStyles();
        System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);

        tepsi = new System.Windows.Forms.NotifyIcon();
        tepsi.Icon = SimgeYukle();
        tepsi.Text = "Print360 istemci";
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Durum penceresi", null, delegate { PencereAc(); });
        menu.Items.Add("Sunucu baglantisi (tara / elle gir)...", null, delegate { BaglantiAraciAc(false); });
        menu.Items.Add("Hata raporu (destek icin)...", null, delegate { HataRaporunuGoster(); });
        menu.Items.Add("Yazdirma klasoru", null, delegate {
            try { Process.Start("explorer.exe", jobsDir); } catch { } });
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        // DESTEK: sorunlu makinede ayrintili kayit + tek tikla tani paketi
        var haMenu = new System.Windows.Forms.ToolStripMenuItem("Hata ayiklama modu (24 saat)");
        haMenu.Click += delegate { HataAyiklamaDegistir(); };
        menu.Items.Add(haMenu);
        menu.Items.Add("Tani paketi olustur (destek icin)", null, delegate
        {
            new Thread(delegate()
            {
                try
                {
                    Bildir("Tani paketi", "Hazirlaniyor (ag testleriyle 30 sn kadar surebilir)...", true);
                    string z = TaniPaketiOlustur(null);
                    Bildir("Tani paketi hazir", Path.GetFileName(z) + " masaustunde. Belge icerikleri dahil degildir.", true);
                    try { Process.Start("explorer.exe", "/select,\"" + z + "\""); } catch { }
                }
                catch (Exception ex) { Log("Tani paketi olusturulamadi: " + ex); Bildir("Tani paketi", "Olusturulamadi: " + Ortak.HataDetayi(ex), false); }
            }) { IsBackground = true }.Start();
        });
        menu.Opening += delegate
        {
            bool acik = Ortak.HataAyiklamaAcik();
            haMenu.Checked = acik;
            haMenu.Text = acik ? "Hata ayiklama modu ACIK (bitis " + Ortak.HataAyiklamaBitisi().ToString("dd.MM HH:mm") + ")"
                               : "Hata ayiklama modu (24 saat)";
        };
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Cikis", null, delegate {
            tepsi.Visible = false; Environment.Exit(0); });
        tepsi.ContextMenuStrip = menu;
        tepsi.DoubleClick += delegate { PencereAc(); };
        tepsi.Visible = true;
        // Baslangic balonu yok: ilk baglanti sonucunu HeartbeatLoop -> DurumBildir bildirir.

        // UI thread'ine is aktarmak icin gizli senkron penceresi (handle bu thread'e ait)
        senkron = new System.Windows.Forms.Form();
        senkron.ShowInTaskbar = false;
        senkron.FormBorderStyle = System.Windows.Forms.FormBorderStyle.None;
        senkron.Size = new System.Drawing.Size(1, 1);
        senkron.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
        senkron.Location = new System.Drawing.Point(-32000, -32000);
        var zorla = senkron.Handle;   // handle olussun (Invoke icin sart)

        // Tepsi ipucu duzenli tazelensin: kullanici fareyle uzerine geldiginde
        // bekleyen is sayisi ve son temas saati guncel gorunsun. Zamanlayici bu
        // (UI) is parcaciginda calisir; tepsi.Text dogrudan yazilabilir.
        var ipucuSaati = new System.Windows.Forms.Timer();
        ipucuSaati.Interval = 4000;
        ipucuSaati.Tick += delegate { TepsiIpucuGuncelle(); };
        ipucuSaati.Start();
        TepsiIpucuGuncelle();

        // Ikinci kez calistirilirsa (kisayol) mevcut ornek pencereyi acsin
        new Thread(GosterSinyaliniDinle) { IsBackground = true }.Start();
        new Thread(AcilisBaglantiKontrolu) { IsBackground = true }.Start();

        System.Windows.Forms.Application.Run(new System.Windows.Forms.ApplicationContext());
    }

    const string GOSTER_OLAY = "Print360ClientShowUI";

    static void GosterSinyaliniDinle()
    {
        try
        {
            using (var ev = new EventWaitHandle(false, EventResetMode.AutoReset, GOSTER_OLAY))
                while (true)
                {
                    ev.WaitOne();
                    // Pencere UI thread'inde olusturulmali -> senkron kopruden Invoke
                    try
                    {
                        var s = senkron;
                        if (s != null && s.IsHandleCreated) s.BeginInvoke((Action)PencereAc);
                    }
                    catch { }
                }
        }
        catch { }
    }

    // Calisan ornek varsa ona "pencereyi ac" sinyali gonder (true = gonderildi).
    static bool GosterSinyaliGonder()
    {
        try
        {
            EventWaitHandle ev;
            if (EventWaitHandle.TryOpenExisting(GOSTER_OLAY, out ev))
            {
                using (ev) { ev.Set(); return true; }
            }
        }
        catch { }
        return false;
    }

    static void PencereAc()
    {
        try
        {
            if (pencere == null || pencere.IsDisposed) pencere = new DurumPenceresi();
            pencere.Show();
            if (pencere.WindowState == System.Windows.Forms.FormWindowState.Minimized)
                pencere.WindowState = System.Windows.Forms.FormWindowState.Normal;
            pencere.BringToFront();
            pencere.Activate();
        }
        catch (Exception ex) { Log("Durum penceresi acilamadi: " + Ortak.HataDetayi(ex)); }
    }

    // printed.csv satirini alanlara ayir ("a","b",...)
    static string[] CsvAyir(string line)
    {
        var f = new List<string>();
        var cur = new StringBuilder();
        bool q = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (q)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                else if (c == '"') q = false;
                else cur.Append(c);
            }
            else
            {
                if (c == '"') q = true;
                else if (c == ',') { f.Add(cur.ToString()); cur.Length = 0; }
                else cur.Append(c);
            }
        }
        f.Add(cur.ToString());
        return f.ToArray();
    }

    class DurumPenceresi : System.Windows.Forms.Form
    {
        System.Windows.Forms.Panel ustPanel;
        System.Windows.Forms.Label lblDurum, lblKanal;
        System.Windows.Forms.ListView lvGorev, lvYazici;
        System.Windows.Forms.Label lblHedef;   // "Hedef siraniz: 1) ... 2) ..."
        System.Windows.Forms.TextBox txtLog, txtHata;
        System.Windows.Forms.Timer zamanlayici;
        static readonly System.Drawing.Color Mavi = System.Drawing.Color.FromArgb(0x3B, 0x82, 0xF6);
        static readonly System.Drawing.Color Indigo = System.Drawing.Color.FromArgb(0x63, 0x66, 0xF1);
        // Bagli durumu: yesil gradyan (emerald-600 -> emerald-800)
        static readonly System.Drawing.Color Yesil = System.Drawing.Color.FromArgb(0x15, 0x9A, 0x54);
        static readonly System.Drawing.Color YesilKoyu = System.Drawing.Color.FromArgb(0x0B, 0x6B, 0x3A);

        public DurumPenceresi()
        {
            Text = "Print360 - Istemci Durumu";
            ClientSize = new System.Drawing.Size(780, 560);
            MinimumSize = new System.Drawing.Size(660, 460);
            StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen;
            BackColor = System.Drawing.Color.White;
            Font = new System.Drawing.Font("Segoe UI", 9f);
            try { Icon = SimgeYukle(); } catch { }

            // --- Ust durum paneli (gradyan) ---
            ustPanel = new System.Windows.Forms.Panel();
            ustPanel.Dock = System.Windows.Forms.DockStyle.Top;
            ustPanel.Height = 112;
            ustPanel.Paint += delegate (object s, System.Windows.Forms.PaintEventArgs e)
            {
                // BAGLI = yesil, baglanti yok = kirmizi: durum bir bakista anlasilsin
                var c1 = durumOk ? Yesil : System.Drawing.Color.FromArgb(0xDC, 0x26, 0x26);
                var c2 = durumOk ? YesilKoyu : System.Drawing.Color.FromArgb(0x99, 0x1B, 0x1B);
                using (var b = new System.Drawing.Drawing2D.LinearGradientBrush(
                    ustPanel.ClientRectangle, c1, c2, 0f))
                    e.Graphics.FillRectangle(b, ustPanel.ClientRectangle);
            };
            lblDurum = new System.Windows.Forms.Label();
            lblDurum.ForeColor = System.Drawing.Color.White;
            lblDurum.Font = new System.Drawing.Font("Segoe UI", 12f, System.Drawing.FontStyle.Bold);
            lblDurum.SetBounds(18, 16, 740, 26);
            lblDurum.BackColor = System.Drawing.Color.Transparent;
            lblKanal = new System.Windows.Forms.Label();
            lblKanal.ForeColor = System.Drawing.Color.FromArgb(225, 235, 255);
            lblKanal.SetBounds(18, 44, 610, 62);
            lblKanal.BackColor = System.Drawing.Color.Transparent;
            ustPanel.Controls.Add(lblDurum);
            ustPanel.Controls.Add(lblKanal);
            var btnKopya = new System.Windows.Forms.Button();
            btnKopya.Text = "Hata raporu"; btnKopya.SetBounds(640, 46, 124, 30);
            btnKopya.BackColor = System.Drawing.Color.White; btnKopya.UseVisualStyleBackColor = false;
            btnKopya.Click += delegate { HataRaporunuGoster(); };   // once gosterilir, kopyalamayi kullanici yapar
            ustPanel.Controls.Add(btnKopya);

            // --- Sekmeler ---
            var tab = new System.Windows.Forms.TabControl();
            tab.Dock = System.Windows.Forms.DockStyle.Fill;
            tab.Padding = new System.Drawing.Point(12, 6);

            lvGorev = YeniListe(new string[] { "Zaman", "Belge", "Yazici", "Durum" },
                                new int[] { 130, 300, 200, 110 });
            var tpG = new System.Windows.Forms.TabPage("Gorevler");
            tpG.BackColor = System.Drawing.Color.White;
            tpG.Controls.Add(lvGorev);

            lvYazici = YeniListe(new string[] { "Yazici", "Durum", "Hata", "Kuyruk" },
                                 new int[] { 330, 140, 160, 70 });
            var tpY = new System.Windows.Forms.TabPage("Yazicilar");
            tpY.BackColor = System.Drawing.Color.White;

            // --- KISIYE OZEL YAZICI SECIMI ---
            // Makinede birden fazla yazici olabilir; is "kafasina gore" rastgele
            // bir yaziciya gitmesin diye her Windows kullanicisi KENDI hedefini secer.
            var secPanel = new System.Windows.Forms.Panel();
            secPanel.Dock = System.Windows.Forms.DockStyle.Bottom;
            secPanel.Height = 98;
            secPanel.BackColor = System.Drawing.Color.FromArgb(0xF3, 0xF6, 0xFB);

            lblHedef = new System.Windows.Forms.Label();
            lblHedef.SetBounds(12, 8, 740, 18);
            lblHedef.Font = new System.Drawing.Font("Segoe UI", 9f, System.Drawing.FontStyle.Bold);

            // Secili listedeki yazici adini al ("(varsayilan)" etiketi olmadan)
            Func<string> seciliAd = delegate
            {
                if (lvYazici.SelectedItems.Count == 0) return null;
                // Gercek ad Tag'de; satir metni etiket icerir
                return lvYazici.SelectedItems[0].Tag as string;
            };
            Action uyar = delegate
            {
                System.Windows.Forms.MessageBox.Show("Once listeden bir yazici secin.", "Print360",
                    System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
            };

            var btnBirinci = new System.Windows.Forms.Button();
            btnBirinci.Text = "1. SIRA yap (varsayilanim)";
            btnBirinci.SetBounds(12, 30, 210, 26);
            btnBirinci.Click += delegate
            {
                string ad = seciliAd(); if (ad == null) { uyar(); return; }
                KisiselYaziciBirinciYap(ad); Yenile();
            };

            var btnYedek = new System.Windows.Forms.Button();
            btnYedek.Text = "Yedek olarak ekle";
            btnYedek.SetBounds(230, 30, 150, 26);
            btnYedek.Click += delegate
            {
                string ad = seciliAd(); if (ad == null) { uyar(); return; }
                KisiselYaziciYedekEkle(ad); Yenile();
            };

            var btnCikar = new System.Windows.Forms.Button();
            btnCikar.Text = "Siradan cikar";
            btnCikar.SetBounds(388, 30, 120, 26);
            btnCikar.Click += delegate
            {
                string ad = seciliAd(); if (ad == null) { uyar(); return; }
                KisiselYaziciCikar(ad); Yenile();
            };

            // Windows'un varsayilan yazicisina geri don (tek tikla sifirlama)
            var btnVars = new System.Windows.Forms.Button();
            btnVars.Text = "Windows varsayilanina don";
            btnVars.SetBounds(516, 30, 190, 26);
            btnVars.Click += delegate
            {
                string v = WindowsVarsayilanYazici();
                if (v.Length == 0)
                {
                    System.Windows.Forms.MessageBox.Show(
                        "Windows varsayilan yazicisi bulunamadi (veya sanal bir yazici).",
                        "Print360", System.Windows.Forms.MessageBoxButtons.OK,
                        System.Windows.Forms.MessageBoxIcon.Warning);
                    return;
                }
                KisiselYaziciListesiYaz(new List<string> { v });
                Yenile();
            };

            // Sinama: yazici goruluyor mu, is kuyruktan cikiyor mu, kagit geliyor mu?
            var btnSinama = new System.Windows.Forms.Button();
            btnSinama.Text = "Sinama gonder";
            btnSinama.SetBounds(12, 63, 210, 26);
            btnSinama.Click += delegate
            {
                string ad = seciliAd(); if (ad == null) { uyar(); return; }
                using (var f = new SinamaFormu(ad)) f.ShowDialog(this);
                Yenile();
            };
            var lblSinama = new System.Windows.Forms.Label();
            lblSinama.Text = "Secili yaziciya bir sayfa basar ve gercekten basilip basilmadigini adim adim gosterir.";
            lblSinama.ForeColor = System.Drawing.Color.Gray;
            lblSinama.SetBounds(230, 68, 520, 18);
            secPanel.Controls.Add(btnSinama);
            secPanel.Controls.Add(lblSinama);

            secPanel.Controls.Add(lblHedef);
            secPanel.Controls.Add(btnBirinci);
            secPanel.Controls.Add(btnYedek);
            secPanel.Controls.Add(btnCikar);
            secPanel.Controls.Add(btnVars);
            tpY.Controls.Add(lvYazici);
            tpY.Controls.Add(secPanel);

            txtLog = new System.Windows.Forms.TextBox();
            txtLog.Multiline = true; txtLog.ReadOnly = true;
            txtLog.ScrollBars = System.Windows.Forms.ScrollBars.Vertical;
            txtLog.Dock = System.Windows.Forms.DockStyle.Fill;
            txtLog.BackColor = System.Drawing.Color.White;
            txtLog.Font = new System.Drawing.Font("Consolas", 8.5f);
            var tpL = new System.Windows.Forms.TabPage("Gunluk");
            tpL.Controls.Add(txtLog);
            tpL.Controls.Add(KopyalaCubugu(txtLog, "Gunlugu kopyala", "Son 200 satir, en yenisi ustte."));

            txtHata = new System.Windows.Forms.TextBox();
            txtHata.Multiline = true; txtHata.ReadOnly = true;
            txtHata.ScrollBars = System.Windows.Forms.ScrollBars.Vertical;
            txtHata.Dock = System.Windows.Forms.DockStyle.Fill;
            txtHata.BackColor = System.Drawing.Color.White;
            txtHata.Font = new System.Drawing.Font("Consolas", 8.5f);
            var tpH = new System.Windows.Forms.TabPage("Hatalar");
            tpH.Controls.Add(txtHata);
            tpH.Controls.Add(KopyalaCubugu(txtHata, "Hatalari kopyala", "Son 500 satir, en yenisi ustte."));
            tab.TabPages.Add(tpG); tab.TabPages.Add(tpY); tab.TabPages.Add(tpL); tab.TabPages.Add(tpH);

            // --- Alt cubuk ---
            var alt = new System.Windows.Forms.Panel();
            alt.Dock = System.Windows.Forms.DockStyle.Bottom;
            alt.Height = 46;
            var btnYenile = new System.Windows.Forms.Button();
            btnYenile.Text = "Yenile"; btnYenile.SetBounds(12, 9, 66, 28);
            btnYenile.Click += delegate { Yenile(); };
            var btnKlasor = new System.Windows.Forms.Button();
            btnKlasor.Text = "Yazdirma klasoru"; btnKlasor.SetBounds(84, 9, 116, 28);
            var btnBaglanti = new System.Windows.Forms.Button();
            btnBaglanti.Text = "Sunucu baglantisi"; btnBaglanti.SetBounds(206, 9, 120, 28);
            btnBaglanti.Click += delegate { BaglantiAraciAc(false); };
            btnKlasor.Click += delegate { try { Process.Start("explorer.exe", jobsDir); } catch { } };
            var lblSurum = new System.Windows.Forms.Label();
            lblSurum.Text = "Print360 v" + Surum.Etiket + "  -  " + Environment.MachineName
                          + "   |   Ucretsiz ve acik kaynak (GPL-3.0)";
            lblSurum.ForeColor = System.Drawing.Color.Gray;
            lblSurum.SetBounds(334, 6, 440, 16);

            // Gelistirici + tiklanabilir e-posta ve LinkedIn baglantilari
            var lnkMail = new System.Windows.Forms.LinkLabel();
            string mailMetin = "Gelistirici: " + GELISTIRICI + "  -  " + EPOSTA + "  -  LinkedIn";
            lnkMail.Text = mailMetin;
            lnkMail.Links.Clear();
            lnkMail.Links.Add(mailMetin.IndexOf(EPOSTA), EPOSTA.Length, "mail");
            lnkMail.Links.Add(mailMetin.LastIndexOf("LinkedIn"), "LinkedIn".Length, "linkedin");
            lnkMail.ForeColor = System.Drawing.Color.Gray;
            lnkMail.LinkColor = System.Drawing.Color.FromArgb(0x3B, 0x82, 0xF6);
            lnkMail.ActiveLinkColor = System.Drawing.Color.FromArgb(0x63, 0x66, 0xF1);
            lnkMail.SetBounds(334, 23, 440, 18);
            lnkMail.LinkClicked += delegate (object s, System.Windows.Forms.LinkLabelLinkClickedEventArgs e)
            {
                if (Convert.ToString(e.Link.LinkData) == "linkedin") LinkedInAc();
                else MailAc();
            };
            alt.Controls.Add(btnYenile); alt.Controls.Add(btnKlasor); alt.Controls.Add(btnBaglanti);
            alt.Controls.Add(lblSurum); alt.Controls.Add(lnkMail);

            Controls.Add(tab); Controls.Add(alt); Controls.Add(ustPanel);

            // Kapatinca uygulamadan cikma - tepsiye in
            FormClosing += delegate (object s, System.Windows.Forms.FormClosingEventArgs e)
            {
                if (e.CloseReason == System.Windows.Forms.CloseReason.UserClosing)
                { e.Cancel = true; Hide(); }
            };

            zamanlayici = new System.Windows.Forms.Timer();
            zamanlayici.Interval = 2000;
            zamanlayici.Tick += delegate { Yenile(); };
            zamanlayici.Start();
            Yenile();
        }

        static System.Windows.Forms.ListView YeniListe(string[] basliklar, int[] genislikler)
        {
            var lv = new System.Windows.Forms.ListView();
            lv.View = System.Windows.Forms.View.Details;
            lv.FullRowSelect = true;
            lv.GridLines = false;
            lv.Dock = System.Windows.Forms.DockStyle.Fill;
            lv.BorderStyle = System.Windows.Forms.BorderStyle.None;
            lv.HeaderStyle = System.Windows.Forms.ColumnHeaderStyle.Nonclickable;
            for (int i = 0; i < basliklar.Length; i++)
                lv.Columns.Add(basliklar[i], genislikler[i]);
            return lv;
        }

        void Yenile()
        {
            try
            {
                // --- Durum basligi ---
                bool vc = false;
                try { vc = VcAcik(ReadIni()); } catch { }
                string yas = durumZaman == default(DateTime)
                    ? "henuz temas yok"
                    : "son temas: " + durumZaman.ToString("HH:mm:ss");
                lblDurum.Text = (durumOk ? "BAGLI" : "BAGLI DEGIL") + "   -   " + Environment.MachineName
                              + (rdpAcik ? "   |   RDP oturumu ACIK" + (sonRdpSunucu != null ? " (" + sonRdpSunucu + ")" : "")
                                         : "   |   RDP oturumu yok");
                lblKanal.Text = (durumKanal.Length > 0 ? durumKanal : (vc ? "RDP Virtual Channel (VC modu)" : "HTTPS"))
                              + "\r\n" + durumMetin + "   (" + yas + ")";
                ustPanel.Invalidate();

                YenileGorevler();
                YenileYazicilar();
                YenileGunluk();
            }
            catch { }
        }

        void YenileGorevler()
        {
            var satirlar = new List<string[]>();
            // Bekleyen isler (jobs klasoru)
            try
            {
                foreach (var f in Directory.GetFiles(jobsDir)
                         .Where(x => !x.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)))
                {
                    var fi = new FileInfo(f);
                    satirlar.Add(new string[] { fi.CreationTime.ToString("dd.MM HH:mm:ss"),
                                                GorunenBelgeAdi(fi.Name), "-", "BEKLIYOR" });
                }
            }
            catch { }
            // Basilan/hatali isler (printed.csv, son kayitlar)
            try
            {
                if (File.Exists(printedCsv))
                {
                    var tum = File.ReadAllLines(printedCsv);
                    int bas = Math.Max(0, tum.Length - 200);
                    for (int i = tum.Length - 1; i >= bas; i--)
                    {
                        if (tum[i].Trim().Length == 0) continue;
                        var a = CsvAyir(tum[i]);
                        if (a.Length < 5) continue;
                        string zaman = a[0].Length >= 16 ? a[0].Substring(5, 11) : a[0];
                        satirlar.Add(new string[] { zaman, GorunenBelgeAdi(a[2]), a[3], a[4] });
                    }
                }
            }
            catch { }

            lvGorev.BeginUpdate();
            lvGorev.Items.Clear();
            foreach (var s in satirlar)
            {
                var it = new System.Windows.Forms.ListViewItem(s);
                string d = s[3].ToUpperInvariant();
                if (d.StartsWith("HATA")) it.ForeColor = System.Drawing.Color.Firebrick;
                else if (d.StartsWith("IPTAL")) it.ForeColor = System.Drawing.Color.DarkOrange;
                else if (d.StartsWith("BEKLIYOR")) it.ForeColor = System.Drawing.Color.RoyalBlue;
                else it.ForeColor = System.Drawing.Color.FromArgb(0x15, 0x7F, 0x3C);
                lvGorev.Items.Add(it);
            }
            lvGorev.EndUpdate();
        }

        void YenileYazicilar()
        {
            // WMI raporu (heartbeat'te uretilir) -> durum/hata/kuyruk sozlugu
            var bilgi = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var ln in (sonYaziciRapor ?? "").Split(new string[] { "\r\n", "\n" },
                                                                StringSplitOptions.RemoveEmptyEntries))
                {
                    var a = CsvAyir(ln);
                    if (a.Length >= 4) bilgi[a[0]] = new string[] { a[1], a[2], a[3] };
                }
            }
            catch { }

            string varsayilan = "";
            try { varsayilan = new System.Drawing.Printing.PrinterSettings().PrinterName; } catch { }

            // Kullanicinin oncelik sirasi
            var sira = KisiselYaziciListesi();
            if (lblHedef != null)
            {
                if (sira.Count == 0)
                {
                    string wv = WindowsVarsayilanYazici();
                    lblHedef.Text = wv.Length > 0
                        ? "VARSAYILAN YAZICINIZ: " + wv + "   (Windows varsayilani - degistirmek icin asagidan secin)"
                        : "VARSAYILAN YAZICI YOK - lutfen listeden bir yazici secip '1. SIRA yap' deyin.";
                }
                else
                {
                    var sb2 = new StringBuilder("VARSAYILAN YAZICINIZ (" + Environment.UserName + "): ");
                    sb2.Append(sira[0]);
                    if (sira.Count > 1)
                    {
                        sb2.Append("      Yedekler: ");
                        for (int i = 1; i < sira.Count; i++)
                            sb2.Append(i > 1 ? " > " : "").Append(i + 1).Append(") ").Append(sira[i]);
                    }
                    lblHedef.Text = sb2.ToString();
                }
            }

            lvYazici.BeginUpdate();
            lvYazici.Items.Clear();
            try
            {
                foreach (string ad in System.Drawing.Printing.PrinterSettings.InstalledPrinters)
                {
                    // Sanal yazicilar saglik taramasina girmez (durumu izlenmez)
                    string durum = SanalYazici(ad) ? "Sanal" : "-", hata = "", kuyruk = "";
                    if (bilgi.ContainsKey(ad))
                    { durum = bilgi[ad][0]; hata = bilgi[ad][1]; kuyruk = bilgi[ad][2]; }
                    bool vars = ad.Equals(varsayilan, StringComparison.OrdinalIgnoreCase);

                    // Kullanicinin sirasindaki yeri (1. sira = benim varsayilanim)
                    int sn = -1;
                    for (int i = 0; i < sira.Count; i++)
                        if (string.Equals(sira[i], ad, StringComparison.OrdinalIgnoreCase)) { sn = i + 1; break; }
                    string etiket = ad
                        + (sn == 1 ? "   [1. SIRA - benim yazicim]" : sn > 0 ? "   [" + sn + ". yedek]" : "")
                        + (vars && sn < 0 ? "   (Windows varsayilani)" : "");

                    var it = new System.Windows.Forms.ListViewItem(new string[] { etiket, durum, hata, kuyruk });
                    it.Tag = ad;
                    if (hata.Length > 0 || durum == "Cevrimdisi" || durum == "Durduruldu")
                        it.ForeColor = System.Drawing.Color.Firebrick;
                    else if (sn == 1)
                    {
                        it.ForeColor = System.Drawing.Color.FromArgb(0x0B, 0x6B, 0x3A);
                        it.Font = new System.Drawing.Font(lvYazici.Font, System.Drawing.FontStyle.Bold);
                    }
                    else if (vars) it.Font = new System.Drawing.Font(lvYazici.Font, System.Drawing.FontStyle.Bold);
                    lvYazici.Items.Add(it);
                }
            }
            catch (Exception ex)
            {
                lvYazici.Items.Add(new System.Windows.Forms.ListViewItem(
                    new string[] { "Yazicilar okunamadi: " + ex.Message, "", "", "" }));
            }
            lvYazici.EndUpdate();
        }

        void YenileGunluk()
        {
            try
            {
                Action<string, System.Windows.Forms.TextBox, int, string> doldur = (dosya, kutu, adet, bos) =>
                {
                    // Kullanici metin seciyorken yenileme secimi silmesin (kopyalayamadan kayboluyordu)
                    if (kutu.Focused && kutu.SelectionLength > 0) return;
                    if (!File.Exists(dosya)) { if (kutu.Text != bos) kutu.Text = bos; return; }
                    string[] tum;
                    using (var fs = new FileStream(dosya, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var sr = new StreamReader(fs))
                        tum = sr.ReadToEnd().Split(new string[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                    int bas = Math.Max(0, tum.Length - adet);
                    var sb = new StringBuilder();
                    for (int i = tum.Length - 1; i >= bas; i--) sb.AppendLine(tum[i]);
                    string yeni = sb.ToString();
                    if (kutu.Text != yeni) { kutu.Text = yeni; kutu.Select(0, 0); }   // odaklaninca tumu secilmesin
                };
                doldur(logFile, txtLog, 200, "");
                doldur(HataDosyasi, txtHata, 500, "Kayitli hata yok. (" + HataDosyasi + ")");
            }
            catch { }
        }
    }
}

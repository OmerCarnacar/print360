// ============================================================
//  Print360 Client - SUNUCU BAGLANTI ARACI
//  Gelistirici : Omer CARNACAR
//  Lisans      : GPL-3.0-or-later, acik kaynak (bkz. LICENSE, NOTICE)
//
//  Sunucuyu ve portunu tarar; bulunamazsa adres/port elle girilir. Sonuc
//  baglanti.ini'ye kaydedilir. Print360.ini kullanicilara SALT OKUNURDUR (ajan
//  kullanici hesabiyla calisir); baglanti.ini ise kullanici tarafindan yazilabilir
//  ve yalnizca baglanti ayarlarini ezer (bkz. RdpAlgilama.BaglantiAnahtarlari).
// ============================================================
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

static partial class ClientAgent
{
    static string BaglantiDosyasi { get { return Path.Combine(Path.GetDirectoryName(iniFile), "baglanti.ini"); } }

    static void BaglantiAyariYaz(Dictionary<string, string> degerler)
    {
        string yol = BaglantiDosyasi;
        var eski = File.Exists(yol) ? File.ReadAllLines(yol, System.Text.Encoding.UTF8) : new string[0];
        File.WriteAllLines(yol, RdpAlgilama.AyarlariYaz(eski, degerler).ToArray(), System.Text.Encoding.UTF8);
    }

    // Secilen adresi kaydeder ve hemen kullanir. Ayni makinenin eski adresleri unutulur.
    internal static void BaglantiKaydet(string url)
    {
        var u = new Uri(url);
        BaglantiAyariYaz(new Dictionary<string, string> {
            { "Server", u.Host + ":" + u.Port }, { "Port", "" },
            { "UseHttps", u.Scheme == "https" ? "1" : "0" } });
        lock (sonCalisanSunucular)
            sonCalisanSunucular.RemoveAll(x => { Uri k; return Uri.TryCreate(x, UriKind.Absolute, out k) && k.Host.Equals(u.Host, StringComparison.OrdinalIgnoreCase); });
        try
        {
            if (File.Exists(BulunanDosya))
                File.WriteAllLines(BulunanDosya, File.ReadAllLines(BulunanDosya).Where(x =>
                { Uri k; return !Uri.TryCreate(x.Trim(), UriKind.Absolute, out k) || !k.Host.Equals(u.Host, StringComparison.OrdinalIgnoreCase); }).ToArray());
        }
        catch { }
        saglik.Sifirla();
        BulunanEkle(url);
        Log("BAGLANTI KAYDEDILDI: " + url + " (" + BaglantiDosyasi + ")");
        hbTetik.Set();
    }

    // Acilista: sunucuya baglanilamadiysa ve gercekten gerekliyse araci ac. RDP acik degil ve
    // adres zaten kayitliysa acilmaz (dizustu evde, VPN kapali: her oturumda pencere cikmasin).
    static void AcilisBaglantiKontrolu()
    {
        Thread.Sleep(25000);   // normal yollar ve arka plan taramasi once denesin
        try
        {
            var cfg = ReadIni();
            if (cfg.ContainsKey("BaglantiAraci") && cfg["BaglantiAraci"].Trim() == "0") return;
            if (sunucuBagli > 0) return;
            bool adresVar = (cfg.ContainsKey("Server") && cfg["Server"].Trim().Length > 0) || BilinenAdresler().Count > 0;
            if (adresVar && !rdpAcik) return;
            Log("Sunucuya baglanilamadi: baglanti araci aciliyor.");
            var s = senkron;
            if (s != null && s.IsHandleCreated) s.BeginInvoke((Action)delegate { BaglantiAraciAc(true); });
        }
        catch (Exception ex) { Log("Baglanti araci: " + Ortak.HataDetayi(ex)); }
    }

    // KULLANICININ TEK TIKLA KOPYALADIGI RAPOR: hata ekranda okunur, destege yapistirilir.
    // Kullanicinin hangi dosyaya bakacagini bilmesi gerekmez. Sifre maskelidir.
    internal static string HataRaporuMetni()
    {
        var r = new System.Text.StringBuilder();
        r.AppendLine("=== Print360 hata raporu - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===");
        r.AppendLine("Surum      : " + Surum.Etiket);
        r.AppendLine("Bilgisayar : " + Environment.MachineName + "   Kullanici: " + Environment.UserName);
        r.AppendLine("Durum      : " + durumMetin);
        r.AppendLine("Kanal      : " + durumKanal);
        try { r.AppendLine("RDP        : " + string.Join(", ", RdpSunucularBul().ToArray())); } catch { }
        try { r.AppendLine("VPN        : " + string.Join(", ", RdpAlgilama.AcikVpnler().ToArray())); } catch { }
        try { r.AppendLine("Adresler   : " + string.Join(", ", SunucuAdresleri(ReadIni()).ToArray())); } catch { }
        try { r.Append(NedenOzeti(DateTime.Now)); } catch (Exception ex) { r.AppendLine("(ozet hazirlanamadi: " + ex.Message + ")"); }
        Action<string, string, int> ekle = (baslik, dosya, adet) =>
        {
            try
            {
                if (!File.Exists(dosya)) return;
                string[] tum;
                using (var fs = new FileStream(dosya, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs))
                    tum = sr.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                r.AppendLine().AppendLine("--- " + baslik);
                foreach (var s in tum.Skip(Math.Max(0, tum.Length - adet))) r.AppendLine(s);
            }
            catch { }
        };
        var cokme = RdpCokmeleri();
        r.AppendLine().AppendLine("--- Uzak masaustu (mstsc) cokmeleri, son 7 gun: " + (cokme.Count == 0 ? "kayit yok" : cokme.Count + " kayit"));
        foreach (var c in cokme) r.AppendLine(c);
        ekle("RDP kanal eklentisi gunlugu", Path.Combine(Path.GetDirectoryName(logFile), "vc-eklenti.log"), 15);
        ekle("Son hatalar", HataDosyasi, 40);
        ekle("Son gunluk", logFile, 30);
        return System.Text.RegularExpressions.Regex.Replace(r.ToString(), @"(?i)\bkey=[^&\s,)]*", "key=***");
    }

    // "BAGLANTI VAR AMA NEDEN YAZDIRMIYOR?" sorusunun cevabi, gunluk satirlarindan ONCE ve duz
    // cumleyle. Eskiden rapor yalnizca ham gunluk satirlarindan olusuyordu; sebebi bulmak icin
    // satirlari tek tek okumak gerekiyordu.
    internal static string NedenOzeti(DateTime simdi)
    {
        var r = new System.Text.StringBuilder();
        r.AppendLine().AppendLine("--- OZET: NEDEN YAZDIRMIYOR?");
        bool bagli = sunucuBagli > 0 || (durumKanal ?? "").IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) >= 0;
        r.AppendLine("Baglanti      : " + (bagli ? "VAR (" + durumKanal + ")" : "YOK - " + durumMetin));

        // Bu bilgisayara gelip HENUZ basilmamis isler (jobs klasoru)
        var bekleyen = new List<FileInfo>();
        try
        {
            if (Directory.Exists(jobsDir))
                bekleyen = new DirectoryInfo(jobsDir).GetFiles()
                    .Where(f => !f.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && !f.Name.StartsWith("."))
                    .OrderBy(f => f.CreationTime).ToList();
        }
        catch { }
        r.AppendLine("Bekleyen is   : " + (bekleyen.Count == 0 ? "yok"
            : bekleyen.Count + " is basilmayi bekliyor, en eskisi " + Sure(simdi - bekleyen[0].CreationTime) + " once geldi ("
              + GorunenBelgeAdi(bekleyen[0].Name) + ")"));

        // Son isler: "tarih","makine","dosya","yazici","durum"
        var son = new List<string[]>();
        try
        {
            if (File.Exists(printedCsv))
            {
                string[] tum;
                using (var fs = new FileStream(printedCsv, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs))
                    tum = sr.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                // Ayni isin birden cok sonucu olabilir (takildi -> basildi): yalniz SONUNCUSU gecerli
                var gorulen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int n = tum.Length - 1; n >= 0 && son.Count < 8; n--)
                {
                    var f = CsvAyir(tum[n]);
                    if (f.Length >= 5 && gorulen.Add(f[2])) son.Insert(0, f);
                }
            }
        }
        catch { }
        // Windows kuyrugu: Print360 isi teslim ettikten sonra yazicidan cikmayan isler burada kalir
        string sonYazici = son.Count > 0 ? son[son.Count - 1][3] : "";
        int ayr = sonYazici.IndexOf(" \\ ");
        if (ayr >= 0) sonYazici = sonYazici.Substring(ayr + 3);
        List<string[]> winKuyruk = new List<string[]>();
        string vars = "";
        try { vars = WindowsVarsayilanYazici() ?? ""; } catch { }
        foreach (var y in new[] { sonYazici, vars }.Where(x => x.Length > 0 && x != "-").Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var q = WindowsKuyruguOku(y);
            if (q == null || q.Count == 0) continue;
            int enEski = q.Max(k => { int d; int.TryParse(k[2], out d); return d; });
            r.AppendLine("Windows kuyrugu: '" + y + "' -> " + q.Count + " is bekliyor, en eskisi " + enEski + " dk (durum: " + q[0][1] + ")");
            if (enEski >= 1) winKuyruk.Add(new[] { y, q.Count.ToString(), enEski.ToString(), q[0][1] });
        }
        if (vars.Length > 0)
        {
            string d = null;
            try { d = YaziciAnlikDurum(vars); } catch { }
            r.AppendLine("Varsayilan    : " + vars + (d != null ? " | durum: " + d : ""));
        }
        var kopyalar = new List<string>();
        try { kopyalar = KopyaYazicilar(sonYazici, System.Drawing.Printing.PrinterSettings.InstalledPrinters.Cast<string>()); } catch { }
        string kopyaNotu = kopyalar.Count == 0 ? "" : "AYNI YAZICI BIRDEN FAZLA KURULU: isler '" + sonYazici + "' yazicisina gidiyor, ayrica '"
            + string.Join("', '", kopyalar.ToArray()) + "' var. Yazici baska USB girisine takilinca Windows ikinci bir kopya kurar, eskisi"
            + " calismayabilir. Print360 > Yazıcılar'da ikisine de 'Sınama gönder' yapın; kağıt çıkanı '1. sıra yap' ile seçin.";
        if (kopyaNotu.Length > 0) r.AppendLine("DIKKAT        : " + kopyaNotu);

        // SONUC: tek cumle
        string[] enSon = son.Count > 0 ? son[son.Count - 1] : null;
        DateTime enSonZaman = DateTime.MinValue;
        if (enSon != null) DateTime.TryParse(enSon[0], out enSonZaman);
        string sonuc;
        var suren = IzlenenKopya().Where(i => !i.Takildi).OrderByDescending(i => i.Baslangic).FirstOrDefault();
        if (suren != null && suren.Baslangic >= enSonZaman)
            sonuc = "SON IS SU ANDA YAZDIRILIYOR: " + GorunenBelgeAdi(suren.Dosya) + " -> '" + suren.Yazici + "', "
                  + Math.Max(0, (int)(simdi - suren.Baslangic).TotalSeconds) + " sn'dir Windows kuyrugunda. Sonuc birazdan kesinlesir; raporu yenileyin.";
        else if (enSon != null && enSon[4].StartsWith("HATA", StringComparison.OrdinalIgnoreCase))
            sonuc = "SON IS BASILAMADI (" + enSon[0] + ", " + GorunenBelgeAdi(enSon[2]) + ", yazici: " + enSon[3] + ") - NEDEN: "
                  + enSon[4].Substring(4).TrimStart(':', ' ');
        else if (winKuyruk.Count > 0)
            sonuc = "IS WINDOWS'A VERILDI AMA YAZICIDAN CIKMADI: '" + winKuyruk[0][0] + "' kuyrugunda " + winKuyruk[0][1]
                  + " is " + winKuyruk[0][2] + " dk'dir bekliyor (durum: " + winKuyruk[0][3] + "). Print360 tarafi tamam; sorun"
                  + " yazici ya da surucude: yazici acik ve bagli mi, ag adresi degisti mi? Ayarlar > Yazicilar > Kuyrugu ac ile bakin.";
        else if (bekleyen.Count > 0 && simdi - bekleyen[0].CreationTime > TimeSpan.FromMinutes(2))
            sonuc = "IS BU BILGISAYARA GELDI AMA BASILMADI: " + bekleyen.Count + " is " + Sure(simdi - bekleyen[0].CreationTime)
                  + "dir bekliyor. Yazdirma takilmis ya da yazici yanit vermiyor olabilir; asagidaki 'Son hatalar' bolumune bakin.";
        else if (!bagli)
            sonuc = "SUNUCUYA BAGLANTI YOK: isler bu bilgisayara ulasamiyor. " + durumMetin;
        else if (enSon == null || simdi - enSonZaman > TimeSpan.FromHours(24))
            sonuc = "BAGLANTI VAR AMA BU BILGISAYARA IS GELMEDI" + (enSon == null ? "" : " (son is: " + enSon[0] + ")")
                  + ". Sorun sunucu tarafinda: belge sunucuda Print360 yazicisina gonderildi mi, kullanicinin oturumunda"
                  + " sunucu ajani calisiyor mu? Sunucu panelinde Tani > 'Sorun raporunu goster' bolumune bakin.";
        else if (enSon[4] == "IPTAL")
            sonuc = "Son is IPTAL edildi (" + enSon[0] + ", " + GorunenBelgeAdi(enSon[2]) + "): yazici secim penceresinde secim yapilmadi.";
        else
            sonuc = "Son is BASILDI: Windows kuyrugundan cikti (" + enSon[0] + ", " + GorunenBelgeAdi(enSon[2]) + ", yazici: " + enSon[3] + ")."
                  + " Kagit cikmadiysa yaziciya bakin (dogru yazici mi, kagit/toner); yeni is gelmediyse sorun sunucu tarafindadir.";
        r.AppendLine("SONUC         : " + sonuc);
        if (son.Count > 0)
        {
            r.AppendLine("Son isler     :");
            foreach (var f in Enumerable.Reverse(son))
                r.AppendLine("  " + f[0] + " | " + GorunenBelgeAdi(f[2]) + " | " + f[3] + " | "
                             + (f[4] == "OK" ? "basildi" : f[4] == "IPTAL" ? "iptal" : "BASILAMADI: " + f[4].Substring(Math.Min(4, f[4].Length)).TrimStart(':', ' ')));
        }
        return r.ToString();
    }

    // Ayni yazicinin Windows'taki diger kurulumlari: "X" ile "X (Kopya 1)" / "X (Copy 1)"
    internal static List<string> KopyaYazicilar(string yazici, IEnumerable<string> kurulu)
    {
        Func<string, string> kok = a => System.Text.RegularExpressions.Regex.Replace(a ?? "", @"\s*\((kopya|copy)\s*\d+\)\s*$", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant).Trim();
        if (string.IsNullOrEmpty(yazici)) return new List<string>();
        return kurulu.Where(k => !k.Equals(yazici, StringComparison.OrdinalIgnoreCase)
                              && kok(k).Equals(kok(yazici), StringComparison.OrdinalIgnoreCase)).ToList();
    }

    // Testler sahte kuyruk verebilsin diye (WMI'ye bagli olmadan)
    internal static Func<string, List<string[]>> WindowsKuyruguOku = WindowsKuyrugu;

    static string Sure(TimeSpan t)
    {
        if (t.TotalMinutes < 1) return "az";
        if (t.TotalMinutes < 60) return (int)t.TotalMinutes + " dk";
        if (t.TotalHours < 48) return (int)t.TotalHours + " sa " + t.Minutes + " dk";
        return (int)t.TotalDays + " gun";
    }

    // Rapor (gunluk satirlari dahil) DOGRUDAN panoya kopyalanmaz: once bir metin alaninda
    // gosterilir. Kullanici neyi paylasacagini gorur, isterse bir kismini secer ya da
    // "Panoya kopyala" ile kendisi kopyalar.
    static HataRaporuFormu hataRaporuFormu;

    static void HataRaporunuGoster()
    {
        try
        {
            if (hataRaporuFormu == null || hataRaporuFormu.IsDisposed) hataRaporuFormu = new HataRaporuFormu();
            hataRaporuFormu.Yenile();
            hataRaporuFormu.Show();
            hataRaporuFormu.Activate();
        }
        catch (Exception ex) { Log("Hata raporu acilamadi: " + Ortak.HataDetayi(ex)); }
    }

    // Secim varsa yalniz secili kisim, yoksa alanin tamami. Sunucu sifresi her durumda maskelenir.
    internal static string KopyalanacakMetin(TextBox kutu)
    {
        string s = kutu.SelectionLength > 0 ? kutu.SelectedText : kutu.Text;
        return System.Text.RegularExpressions.Regex.Replace(s, @"(?i)\bkey=[^&\s,)]*", "key=***");
    }

    // Ortak kopyala dugmesi (hata raporu, Gunluk ve Hatalar sekmeleri)
    static void KopyalaBagla(Button dugme, TextBox kutu, string etiket)
    {
        dugme.Text = etiket;
        kutu.HideSelection = false;   // odak dugmeye gecince secili kisim gorunur kalsin
        dugme.Click += delegate
        {
            bool ok = false;
            try
            {
                string s = KopyalanacakMetin(kutu);
                if (s.Length > 0) { Clipboard.SetText(s); ok = true; }
            }
            catch (Exception ex) { Log("Panoya kopyalanamadi (" + etiket + "): " + Ortak.HataDetayi(ex)); }
            dugme.Text = ok ? "Kopyalandı" : "Kopyalanamadı";
            var t = new System.Windows.Forms.Timer { Interval = 2500 };
            t.Tick += delegate { t.Dispose(); if (!dugme.IsDisposed) dugme.Text = etiket; };
            t.Start();
        };
    }

    class HataRaporuFormu : Form
    {
        readonly TextBox metin = new TextBox();
        readonly Button btnKopyala = new Dugme("Panoya kopyala", true), btnYenile = new Dugme("Yenile"), btnKapat = new Dugme("Kapat");

        public HataRaporuFormu()
        {
            Text = "Print360 - Hata raporu";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(780, 520);
            MinimumSize = new Size(520, 320); Font = Tema.Yazi(9f); BackColor = Tema.Zemin;
            try { Icon = SimgeYukle(); } catch { }

            var bilgi = new Label { Text = "Desteğe gönderilecek rapor aşağıdadır. Paylaşmadan önce okuyabilir, "
                                         + "gerekirse yalnız bir kısmını seçip kopyalayabilirsiniz. Şifreler maskelidir.",
                                    AutoSize = false, Dock = DockStyle.Top, Height = 40, Padding = new Padding(10, 8, 10, 0) };
            metin.Multiline = true; metin.ReadOnly = true; metin.WordWrap = false;
            metin.ScrollBars = ScrollBars.Both; metin.Dock = DockStyle.Fill;
            metin.Font = Tema.Yazi(9f, FontStyle.Regular, "Consolas"); metin.BorderStyle = BorderStyle.FixedSingle;
            metin.BackColor = SystemColors.Window;

            var alt = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft,
                                            Padding = new Padding(8, 8, 8, 0) };
            btnKapat.Click += delegate { Close(); };
            KopyalaBagla(btnKopyala, metin, "Panoya kopyala");
            btnYenile.Click += delegate { Yenile(); };
            alt.Controls.Add(btnKapat); alt.Controls.Add(btnKopyala); alt.Controls.Add(btnYenile);

            Controls.Add(metin); Controls.Add(bilgi); Controls.Add(alt);
            CancelButton = btnKapat;
            Tema.Uygula(this);
        }

        public void Yenile()
        {
            try { metin.Text = HataRaporuMetni(); }
            catch (Exception ex) { metin.Text = "Rapor hazirlanamadi: " + Ortak.HataDetayi(ex); }
            metin.SelectionStart = 0; metin.SelectionLength = 0;
        }
    }

    // ---------------------------------------------------------------- YAZICI SINAMASI
    // SAHA: gunluk "basildi" diyordu, kagit cikmiyordu. Sinama her asamayi AYRI kanitlar:
    // yazici goruluyor -> is Windows'a verildi -> kuyruktan cikti -> Windows basildi saydi.
    // Kagidin geldigini yazilim goremez; onu kullaniciya sorar.

    // Yazicinin Windows'taki "basilan is" sayaci; okunamazsa -1
    internal static int BasilanIsSayaci(string yazici)
    {
        if (string.IsNullOrEmpty(yazici) || yazici.StartsWith("\\\\")) return -1;   // paylasilan yaziciyi uzak makine sayar
        try
        {
            using (var ps = new System.Management.ManagementObjectSearcher("SELECT Name, TotalJobsPrinted FROM Win32_PerfRawData_Spooler_PrintQueue"))
                foreach (System.Management.ManagementObject p in ps.Get())
                    if (SayacAdi(Convert.ToString(p["Name"])) == SayacAdi(yazici)) return Convert.ToInt32(p["TotalJobsPrinted"]);
        }
        catch { }
        return -1;
    }

    // Sayac adlarinda bazi isaretler degistirilir: ( ) -> [ ]  ve  / \ # -> _
    internal static string SayacAdi(string ad)
    {
        return (ad ?? "").Replace('(', '[').Replace(')', ']').Replace('/', '_').Replace('\\', '_').Replace('#', '_').Trim().ToUpperInvariant();
    }

    // true: arti, false: artmadi, null: sayac okunamiyor
    static bool? SayacArtti(string yazici, int once, int beklemeMs)
    {
        if (once < 0) return null;
        for (int gecen = 0; ; gecen += 500)
        {
            int s = SayacOku(yazici);
            if (s < 0) return null;
            if (s > once) return true;
            if (gecen >= beklemeMs) return false;
            Thread.Sleep(500);
        }
    }

    // Testler gercek yaziciya basmasin diye degistirilebilir
    internal static Func<string, int> SayacOku = BasilanIsSayaci;
    internal static Func<string, string, string> SinamaMotoru = SinamaBas;
    internal static Func<string, string[]> YaziciBilgisiOku = YaziciBilgisi;

    // { baglanti noktasi, durum }; Windows'ta boyle bir yazici yoksa null
    static string[] YaziciBilgisi(string yazici)
    {
        if (!System.Drawing.Printing.PrinterSettings.InstalledPrinters.Cast<string>()
                .Any(x => x.Equals(yazici, StringComparison.OrdinalIgnoreCase))) return null;
        string port = "?";
        try
        {
            using (var ps = new System.Management.ManagementObjectSearcher("SELECT Name, PortName FROM Win32_Printer"))
                foreach (System.Management.ManagementObject p in ps.Get())
                    if (yazici.Equals(Convert.ToString(p["Name"]), StringComparison.OrdinalIgnoreCase)) port = Convert.ToString(p["PortName"]);
        }
        catch { }
        return new[] { port, YaziciAnlikDurum(yazici) ?? "" };
    }

    // Gercek islerle ayni motor; hata yoksa null
    static string SinamaBas(string yazici, string pdf)
    {
        var cfg = ReadIni();
        string sumatra = cfg.ContainsKey("SumatraPath") ? cfg["SumatraPath"] : Path.Combine(baseDir, "SumatraPDF.exe");
        if (!File.Exists(sumatra)) return "SumatraPDF bulunamadi (" + sumatra + "); istemciyi yeniden kurun";
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = sumatra, Arguments = "-print-to \"" + yazici + "\" -silent -exit-when-done \"" + pdf + "\"",
            UseShellExecute = false, CreateNoWindow = true
        }))
        {
            if (!p.WaitForExit(120000)) { try { p.Kill(); } catch { } return "yazdirma motoru 120 sn icinde bitmedi"; }
            return p.ExitCode == 0 ? null : "yazdirma motoru cikis kodu " + p.ExitCode;
        }
    }

    // Tek sayfalik A4 PDF (yalniz yerlesik yazi tipi; ek dosya gerekmez)
    internal static byte[] SinamaPdf(string yazici, string port, DateTime zaman)
    {
        Func<string, string> y = s =>
        {
            const string tr = "\u00e7\u00c7\u011f\u011e\u0131\u0130\u00f6\u00d6\u015f\u015e\u00fc\u00dc", en = "cCgGiIoOsSuU";
            var b = new System.Text.StringBuilder();
            foreach (char c in s ?? "")
            {
                int i = tr.IndexOf(c); char k = i >= 0 ? en[i] : c;
                if (k == '(' || k == ')' || k == '\\') b.Append('\\');
                b.Append(k < 32 || k > 126 ? '?' : k);
            }
            return b.ToString();
        };
        var ic = new System.Text.StringBuilder("2 w 40 40 515 762 re S\n");
        ic.Append("BT /F1 30 Tf 70 730 Td (Print360 sinama sayfasi) Tj ET\n");
        ic.Append("BT /F1 13 Tf 70 685 Td 24 TL (Yazici: " + y(yazici) + ") Tj T* (Baglanti noktasi: " + y(port) + ") Tj T* (Bilgisayar: "
                  + y(Environment.MachineName) + ") Tj T* (Tarih: " + zaman.ToString("dd.MM.yyyy HH:mm:ss") + ") Tj T* (Surum: " + y(Surum.Etiket) + ") Tj ET\n");
        ic.Append("BT /F1 13 Tf 70 540 Td 22 TL (Bu sayfayi okuyorsaniz Print360 bu yaziciya yazdirabiliyor.) Tj T* (Print360 penceresinde 'Evet, kagit cikti' dugmesine basin.) Tj ET\n");
        for (int i = 0; i < 8; i++)
            ic.Append((i / 8.0).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + " g " + (70 + i * 56) + " 430 56 50 re f\n");
        string[] nesne = {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            "<< /Length " + ic.Length + " >>\nstream\n" + ic + "\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>" };
        var pdf = new System.Text.StringBuilder("%PDF-1.4\n"); var yer = new List<int>();
        for (int i = 0; i < nesne.Length; i++) { yer.Add(pdf.Length); pdf.Append((i + 1) + " 0 obj\n" + nesne[i] + "\nendobj\n"); }
        int xref = pdf.Length;
        pdf.Append("xref\n0 " + (nesne.Length + 1) + "\n0000000000 65535 f \n");
        foreach (int o in yer) pdf.Append(o.ToString("0000000000") + " 00000 n \n");
        pdf.Append("trailer\n<< /Size " + (nesne.Length + 1) + " /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
        return System.Text.Encoding.ASCII.GetBytes(pdf.ToString());
    }

    // Doner: true = is yaziciya iletildi (kagit kullaniciya sorulur), false = asama kaldi (nedeni yazildi)
    internal static bool SinamaYap(string yazici, Action<string> yaz, int beklemeSn)
    {
        Action<string> adim = m => { Log("SINAMA: " + m); yaz(m); };
        string pdf = null;
        try
        {
            if (SanalYazici(yazici)) { adim("[HATA] '" + yazici + "' sanal bir yazıcı; kağıt çıkarmaz. Gerçek yazıcıyı seçin."); return false; }
            string[] b = YaziciBilgisiOku(yazici);
            if (b == null) { adim("[HATA] 1/4 Yazıcı görülmüyor: Windows'ta '" + yazici + "' adlı yazıcı yok."); return false; }
            adim("[OK] 1/4 Yazıcı görülüyor: '" + yazici + "' | bağlantı noktası: " + b[0]
                 + (b[1].Length > 0 ? " | DİKKAT, yazıcı sorun bildiriyor: " + Tr(b[1]) : " | yazıcı sorun bildirmiyor"));

            int once = SayacOku(yazici);
            string ad = "Print360-Sinama-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".pdf";
            pdf = Path.Combine(Path.GetTempPath(), ad);
            File.WriteAllBytes(pdf, SinamaPdf(yazici, b[0], DateTime.Now));
            string hata = SinamaMotoru(yazici, pdf);
            if (hata != null) { adim("[HATA] 2/4 Windows'a verilemedi: " + Tr(hata)); return false; }
            adim("[OK] 2/4 Windows'a verildi: sınama sayfası yazdırma kuyruğuna girdi");

            var sw = System.Diagnostics.Stopwatch.StartNew();
            List<string[]> kalan;
            while (true)
            {
                kalan = KuyruktakiIs(WindowsKuyruguOku(yazici), ad);
                if (kalan == null || kalan.Count == 0 || sw.Elapsed.TotalSeconds >= beklemeSn) break;
                Thread.Sleep(1000);
            }
            if (kalan != null && kalan.Count > 0)
            {
                adim("[HATA] 3/4 Kuyrukta takıldı: " + (int)sw.Elapsed.TotalSeconds + " sn geçti, sayfa hâlâ bekliyor (durum: " + kalan[0][1]
                     + "). Yazıcı kapalı, kablosu çıkık ya da bu kurulum eski bir bağlantı noktasına bağlı olabilir. Kuyruktaki işi silmeyi unutmayın.");
                return false;
            }
            adim(kalan == null ? "[?] 3/4 Kuyruk okunamadı: sayfanın kuyruktan çıktığı doğrulanamadı"
                               : "[OK] 3/4 Kuyruktan çıktı (" + (int)sw.Elapsed.TotalSeconds + " sn)");

            bool? saydi = SayacArtti(yazici, once, 3000);
            if (saydi == false && once > 0)   // sayac bu yazicida calisiyor ama artmadi
            {
                adim("[HATA] 4/4 Windows 'basıldı' saymadı: iş kuyruktan silinmiş ya da iptal edilmiş olabilir.");
                return false;
            }
            adim(saydi == true ? "[OK] 4/4 Windows 'basıldı' saydı: veri yazıcıya gönderildi"
                               : "[?] 4/4 Windows bu yazıcıda basılan işi saymıyor; kağıda bakarak doğrulayın");
            return true;
        }
        catch (Exception ex) { adim("[HATA] Sınama tamamlanamadı: " + Ortak.HataDetayi(ex)); return false; }
        finally { try { if (pdf != null) File.Delete(pdf); } catch { } }
    }

    // Kullanicinin "kagit cikti mi?" yanitina gore ne yapilacagi
    internal static string SinamaYorumu(string yazici, bool kagitCikti, bool iletildi, string birinciSira, List<string> kopyalar)
    {
        if (kagitCikti)
            return "Bu yazıcı çalışıyor. " + (yazici.Equals(birinciSira ?? "", StringComparison.OrdinalIgnoreCase)
                ? "Print360 işleri zaten bu yazıcıya gönderiyor."
                : "Print360'ın 1. sırasındaki yazıcı bu değil (" + (string.IsNullOrEmpty(birinciSira) ? "seçim yapılmamış" : "'" + birinciSira + "'")
                  + "). İşler buraya gelsin istiyorsanız Yazıcılar bölümünde bu yazıcıyı seçip '1. sıra yap' düğmesine basın.");
        if (kopyalar.Count > 0)
            return "Kağıt çıkmadı. Aynı yazıcının başka bir kurulumu var: '" + string.Join("', '", kopyalar.ToArray())
                 + "'. Ona da 'Sınama gönder' yapın; kağıt çıkanı '1. sıra yap' ile seçin.";
        return iletildi ? "Kağıt çıkmadı ama veri bu yazıcıya gönderildi: doğru yazıcının başında mısınız, kağıt/toner var mı, ekranında hata var mı, sürücü doğru mu?"
                        : "Kağıt çıkmadı. Yukarıdaki [HATA] satırı nedeni gösteriyor; yazıcıyı ve bağlantısını düzeltip yeniden deneyin.";
    }

    class SinamaFormu : Form
    {
        readonly string yazici;
        readonly TextBox metin = new TextBox();
        readonly Label soru = new Label();
        readonly Button evet = new Dugme("Evet, kağıt çıktı", true), hayir = new Dugme("Hayır, çıkmadı"), kapat = new Dugme("Kapat");
        bool iletildi;

        public SinamaFormu(string yaziciAdi)
        {
            yazici = yaziciAdi;
            Text = "Print360 – Sınama: " + yazici; Font = Tema.Yazi(9f); BackColor = Tema.Zemin;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(700, 340); MinimumSize = new Size(560, 300);
            ShowInTaskbar = false;
            try { Icon = SimgeYukle(); } catch { }

            metin.Multiline = true; metin.ReadOnly = true; metin.ScrollBars = ScrollBars.Vertical;
            metin.Dock = DockStyle.Fill; metin.BackColor = SystemColors.Window; metin.Font = Tema.Yazi(10f); metin.BorderStyle = BorderStyle.FixedSingle;

            soru.Dock = DockStyle.Bottom; soru.Height = 34; soru.Padding = new Padding(10, 8, 10, 0);
            soru.Font = Tema.Yazi(10f, FontStyle.Bold);
            soru.Text = "Sınama sürüyor, bekleyin...";

            var alt = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(8, 6, 8, 0) };
            evet.Click += delegate { Yanit(true); };
            hayir.Click += delegate { Yanit(false); };
            kapat.Click += delegate { Close(); };
            evet.Enabled = hayir.Enabled = false;
            alt.Controls.Add(evet); alt.Controls.Add(hayir); alt.Controls.Add(kapat);
            Controls.Add(metin); Controls.Add(soru); Controls.Add(alt);
            CancelButton = kapat;
            Tema.Uygula(this);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = SinamaYap(yazici, m => Arayuz(delegate { metin.AppendText(m + "\r\n\r\n"); }), 30);
                Arayuz(delegate
                {
                    iletildi = ok;
                    soru.Text = "Yazıcıdan kağıt çıktı mı?";
                    evet.Enabled = hayir.Enabled = true;
                });
            });
        }

        void Arayuz(Action a)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch { }   // pencere kapatilmis olabilir
        }

        void Yanit(bool cikti)
        {
            evet.Enabled = hayir.Enabled = false;
            var sira = KisiselYaziciListesi();
            var kopya = new List<string>();
            try { kopya = KopyaYazicilar(yazici, System.Drawing.Printing.PrinterSettings.InstalledPrinters.Cast<string>()); } catch { }
            string y = SinamaYorumu(yazici, cikti, iletildi, sira.Count > 0 ? sira[0] : "", kopya);
            Log("SINAMA SONUCU: '" + yazici + "' | kullanici: " + (cikti ? "KAGIT CIKTI" : "KAGIT CIKMADI"));
            metin.AppendText(">> " + y + "\r\n");
            soru.Text = cikti ? "Yazıcı çalışıyor." : "Kağıt çıkmadı.";
        }
    }

    static BaglantiFormu baglantiFormu;

    static void BaglantiAraciAc(bool otomatik)
    {
        try
        {
            if (baglantiFormu == null || baglantiFormu.IsDisposed) baglantiFormu = new BaglantiFormu(otomatik);
            baglantiFormu.Show();
            baglantiFormu.Activate();
        }
        catch (Exception ex) { Log("Baglanti araci acilamadi: " + Ortak.HataDetayi(ex)); }
    }

    class BaglantiFormu : Form
    {
        readonly TextBox txtAdres = new TextBox(), txtPort = new TextBox();
        readonly CheckBox chkTam = new CheckBox(), chkSorma = new CheckBox();
        readonly Button btnTara = new Dugme("Tara"), btnBaglan = new Dugme("Bağlan ve kaydet", true), btnKapat = new Dugme("Kapat");
        readonly ListBox liste = new ListBox();
        readonly ProgressBar bar = new ProgressBar();
        readonly Label lblDurum = new Label();
        volatile bool iptal, calisiyor;
        readonly bool otomatik;

        public BaglantiFormu(bool otomatik)
        {
            this.otomatik = otomatik;
            Text = "Print360 – Sunucu bağlantısı"; Font = Tema.Yazi(9f); BackColor = Tema.Zemin;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(520, 410);
            try { Icon = SimgeYukle(); } catch { }

            var bilgi = new Label { Text = "Print360 sunucusu ve portu otomatik taranır. Bulunamazsa adresi ve portu aşağıya yazıp "
                                         + "\"Bağlan ve kaydet\" deyin. Buradaki port RDP portu değil, Print360 panel portudur." };
            bilgi.SetBounds(14, 12, 492, 34);
            var lblA = new Label { Text = "Sunucu adresi (boş = tümünü tara):" };
            lblA.SetBounds(14, 54, 300, 18);
            txtAdres.SetBounds(14, 74, 360, 24);
            var lblP = new Label { Text = "Port (boş = tara):" };
            lblP.SetBounds(386, 54, 120, 18);
            txtPort.SetBounds(386, 74, 120, 24);
            chkTam.Text = "Bulunamazsa tüm portları tara (makine başına yaklaşık 2,5 dk)";
            chkTam.Checked = true;
            chkTam.SetBounds(14, 104, 492, 22);
            btnTara.SetBounds(14, 132, 100, 30);
            btnBaglan.SetBounds(122, 132, 140, 30);
            bar.SetBounds(14, 172, 492, 16);
            lblDurum.SetBounds(14, 192, 492, 36);
            var lblL = new Label { Text = "Bulunan sunucular:" };
            lblL.SetBounds(14, 232, 300, 18);
            liste.SetBounds(14, 252, 492, 90);
            chkSorma.Text = "Açılışta bu pencereyi bir daha açma";
            chkSorma.SetBounds(14, 370, 330, 24);
            btnKapat.SetBounds(406, 366, 100, 30);
            Controls.AddRange(new Control[] { bilgi, lblA, txtAdres, lblP, txtPort, chkTam, btnTara, btnBaglan, bar, lblDurum, lblL, liste, chkSorma, btnKapat });
            Tema.Uygula(this);

            try
            {
                var cfg = ReadIni();
                string host, port;
                string sv = cfg.ContainsKey("Server") ? cfg["Server"].Split(',', ';')[0] : "";
                if (RdpAlgilama.AdresAyir(RdpAlgilama.SunucuGecerli(sv, RdpPortlari()), out host, out port)) { txtAdres.Text = host; txtPort.Text = port; }
                chkSorma.Checked = cfg.ContainsKey("BaglantiAraci") && cfg["BaglantiAraci"].Trim() == "0";
            }
            catch { }

            btnTara.Click += delegate { if (calisiyor) { iptal = true; btnTara.Enabled = false; } else TaramaBaslat(false); };
            btnBaglan.Click += delegate { Baglan(); };
            btnKapat.Click += delegate { Close(); };
            liste.SelectedIndexChanged += delegate { btnBaglan.Enabled = true; };
            chkSorma.CheckedChanged += delegate
            {
                try { BaglantiAyariYaz(new Dictionary<string, string> { { "BaglantiAraci", chkSorma.Checked ? "0" : "1" } }); }
                catch (Exception ex) { Durum("Ayar kaydedilemedi: " + ex.Message); }
            };
            FormClosing += delegate { iptal = true; aracTariyor = false; };
            Shown += delegate { if (otomatik) TaramaBaslat(true); };
        }

        void Arayuzde(Action a)
        {
            try { if (IsDisposed || !IsHandleCreated) return; if (InvokeRequired) BeginInvoke(a); else a(); } catch { }
        }

        void Durum(string m) { Arayuzde(delegate { lblDurum.Text = m; }); }

        // Otomatik acilista kayitli adres yanlis olabilir: tum hedefler taranir.
        void TaramaBaslat(bool hepsi)
        {
            calisiyor = true; iptal = false; aracTariyor = true;
            btnTara.Text = "Durdur";
            liste.Items.Clear();
            bar.Style = ProgressBarStyle.Marquee;
            string adres = hepsi ? "" : txtAdres.Text.Trim(), portMetin = hepsi ? "" : txtPort.Text.Trim();
            bool tam = chkTam.Checked;
            new Thread(delegate ()
            {
                string sonuc = null;
                int bulunan = 0;
                try { bulunan = Tara(adres, portMetin, tam, out sonuc); }
                catch (Exception ex) { Durum("Tarama hatasi: " + ex.Message); }
                Arayuzde(delegate
                {
                    calisiyor = false; aracTariyor = false;
                    btnTara.Text = "Tara"; btnTara.Enabled = true;
                    bar.Style = ProgressBarStyle.Blocks; bar.Value = 0;
                    if (iptal) lblDurum.Text = "Tarama durduruldu.";
                    else if (bulunan == 0) lblDurum.Text = "Print360 sunucusu bulunamadı. Sunucunun açık olduğunu kontrol edin ya da adresi ve portu elle yazıp \"Bağlan ve kaydet\" deyin.";
                    else if (bulunan == 1 && otomatik) Kaydet(sonuc);
                    else lblDurum.Text = bulunan + " sunucu bulundu. Listeden seçip \"Bağlan ve kaydet\" deyin.";
                });
            }) { IsBackground = true }.Start();
        }

        void Bulundu(string url)
        {
            Arayuzde(delegate { if (!liste.Items.Contains(url)) liste.Items.Add(url); if (liste.SelectedIndex < 0) liste.SelectedIndex = 0; });
        }

        int Tara(string adres, string portMetin, bool tam, out string ilk)
        {
            ilk = null;
            var cfg = ReadIni();
            var rdp = RdpPortlari();
            List<string> dogrudan, tailscale, vpnAgi;
            string host, adresPort;
            if (RdpAlgilama.AdresAyir(adres, out host, out adresPort))
            {
                dogrudan = new List<string> { host }; tailscale = new List<string>(); vpnAgi = new List<string>();
                if (portMetin.Length == 0) portMetin = adresPort;
            }
            else AramaHedefleri(cfg, out dogrudan, out tailscale, out vpnAgi);

            var hedefler = dogrudan.Concat(tailscale).Concat(vpnAgi).Distinct().ToList();
            if (hedefler.Count == 0)
            {
                Durum("Taranacak makine yok: RDP oturumu ya da VPN görünmüyor. Sunucu adresini yazın.");
                return 0;
            }
            var bulunan = new List<string>();
            int tek;
            var portlar = int.TryParse(portMetin, out tek) ? new List<int> { tek }
                        : RdpAlgilama.HizliPortlar(RdpAlgilama.GecerliPort(cfg.ContainsKey("Port") ? cfg["Port"] : "", rdp));
            Durum(hedefler.Count + " makinede " + portlar.Count + " port taranıyor...");
            foreach (var u in HizliTara(hedefler, portlar, () => iptal)) { bulunan.Add(u); Bulundu(u); }

            if (bulunan.Count == 0 && tam && !iptal && !int.TryParse(portMetin, out tek))
            {
                var derin = dogrudan.Concat(tailscale).Distinct().Take(TamTaramaMakineSiniri).ToList();
                Arayuzde(delegate { bar.Style = ProgressBarStyle.Blocks; bar.Maximum = 65535; bar.Value = 0; });
                foreach (var h in derin)
                {
                    if (iptal) break;
                    string hh = h;
                    Durum(hh + ": tüm portlar taranıyor...");
                    Arayuzde(delegate { bar.Value = 0; });
                    string u = HostTara(hh, Enumerable.Range(1, 65535), () => iptal,
                        n => Arayuzde(delegate { bar.Value = Math.Min(n, 65535); lblDurum.Text = hh + ": tüm portlar taranıyor (" + n + " / 65535)"; }));
                    if (u != null) { bulunan.Add(u); Bulundu(u); break; }
                }
            }
            if (bulunan.Count > 0) ilk = bulunan[0];
            return bulunan.Count;
        }

        void Baglan()
        {
            string secili = liste.SelectedItem as string;
            string host, adresPort;
            if (secili != null && txtPort.Text.Trim().Length == 0) { Kaydet(secili); return; }
            if (!RdpAlgilama.AdresAyir(txtAdres.Text, out host, out adresPort))
            {
                if (secili != null) { Kaydet(secili); return; }
                MessageBox.Show(this, "Sunucu adresini yazın ya da önce tarayın.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string pm = txtPort.Text.Trim().Length > 0 ? txtPort.Text.Trim() : adresPort;
            int port = 0;
            if (pm.Length > 0 && (!int.TryParse(pm, out port) || port < 1 || port > 65535))
            {
                MessageBox.Show(this, "Port 1-65535 arasında bir sayı olmalı.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (port > 0 && RdpPortlari().Contains(port))
            {
                MessageBox.Show(this, port + " bu bilgisayarın kullandığı bir RDP portu. Buraya Print360 panel portu yazılmalıdır "
                    + "(varsayılan 8443). Bilmiyorsanız portu boş bırakın, taransın.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            btnBaglan.Enabled = false;
            Durum("Bağlantı deneniyor: " + host + (port > 0 ? ":" + port : "") + " ...");
            int p = port; string h = host;
            new Thread(delegate ()
            {
                string url = null;
                try { url = p > 0 ? HostTara(h, new[] { p }) : HostTara(h, RdpAlgilama.HizliPortlar("")); }
                catch { }
                Arayuzde(delegate
                {
                    btnBaglan.Enabled = true;
                    if (url != null) { Kaydet(url); return; }
                    if (p == 0) { lblDurum.Text = h + " üzerinde Print360 bulunamadı. Portu yazın ya da \"Tara\" ile tüm portlara baktırın."; return; }
                    var c = MessageBox.Show(this, h + ":" + p + " Print360 olarak yanıt vermedi (kapalı, engelli ya da başka bir servis).\r\n\r\nYine de kaydedilsin mi?",
                                            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (c == DialogResult.Yes) Kaydet("https://" + h + ":" + p);
                    else lblDurum.Text = "Kaydedilmedi.";
                });
            }) { IsBackground = true }.Start();
        }

        void Kaydet(string url)
        {
            try
            {
                BaglantiKaydet(url);
                lblDurum.Text = "Kaydedildi: " + url + ". İstemci bu adrese bağlanıyor; ana pencereden izleyebilirsiniz.";
            }
            catch (Exception ex)
            {
                lblDurum.Text = "Kaydedilemedi: " + ex.Message;
                Log("BAGLANTI KAYDEDILEMEDI: " + url + " | " + Ortak.HataDetayi(ex));
            }
        }
    }
}

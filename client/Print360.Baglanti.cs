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
                foreach (var s in tum.Skip(Math.Max(0, tum.Length - 8)))
                {
                    var f = CsvAyir(s);
                    if (f.Length >= 5) son.Add(f);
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
            if (q.Count == 0) continue;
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
            + " calismayabilir. Ikisinden de sinama sayfasi basin; calisani Print360 > Yazicilar'da '1. SIRA yap' ile secin.";
        if (kopyaNotu.Length > 0) r.AppendLine("DIKKAT        : " + kopyaNotu);

        // SONUC: tek cumle
        string[] enSon = son.Count > 0 ? son[son.Count - 1] : null;
        DateTime enSonZaman = DateTime.MinValue;
        if (enSon != null) DateTime.TryParse(enSon[0], out enSonZaman);
        string sonuc;
        if (enSon != null && enSon[4].StartsWith("HATA", StringComparison.OrdinalIgnoreCase))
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
            sonuc = "Son is Windows'a verildi ve kuyruktan cikti (" + enSon[0] + ", " + GorunenBelgeAdi(enSon[2]) + ", yazici: " + enSon[3] + ")."
                  + " Kagit cikmadiysa yaziciya bakin (dogru yazici mi, kagit/toner); yeni is gelmediyse sorun sunucu tarafindadir.";
        r.AppendLine("SONUC         : " + sonuc);
        if (son.Count > 0)
        {
            r.AppendLine("Son isler     :");
            foreach (var f in Enumerable.Reverse(son))
                r.AppendLine("  " + f[0] + " | " + GorunenBelgeAdi(f[2]) + " | " + f[3] + " | "
                             + (f[4] == "OK" ? "Windows'a verildi" : f[4] == "IPTAL" ? "iptal" : "BASILAMADI: " + f[4].Substring(Math.Min(4, f[4].Length)).TrimStart(':', ' ')));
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

    class HataRaporuFormu : Form
    {
        readonly TextBox metin = new TextBox();
        readonly Button btnKopyala = new Button(), btnYenile = new Button(), btnKapat = new Button();

        public HataRaporuFormu()
        {
            Text = "Print360 - Hata raporu";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(780, 520);
            MinimumSize = new Size(520, 320);
            try { Icon = SimgeYukle(); } catch { }

            var bilgi = new Label { Text = "Destege gonderilecek rapor asagidadir. Paylasmadan once okuyabilir, "
                                         + "gerekirse yalniz bir kismini secip kopyalayabilirsiniz. Sifreler maskelidir.",
                                    AutoSize = false, Dock = DockStyle.Top, Height = 40, Padding = new Padding(10, 8, 10, 0) };
            metin.Multiline = true; metin.ReadOnly = true; metin.WordWrap = false;
            metin.ScrollBars = ScrollBars.Both; metin.Dock = DockStyle.Fill;
            metin.Font = new Font("Consolas", 9f);
            metin.BackColor = SystemColors.Window;

            var alt = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft,
                                            Padding = new Padding(8, 8, 8, 0) };
            btnKapat.Text = "Kapat"; btnKapat.Width = 100; btnKapat.Click += delegate { Close(); };
            btnKopyala.Text = "Panoya kopyala"; btnKopyala.Width = 130;
            btnKopyala.Click += delegate
            {
                bool ok = false;
                try
                {
                    string s = metin.SelectionLength > 0 ? metin.SelectedText : metin.Text;
                    if (s.Length > 0) { Clipboard.SetText(s); ok = true; }
                }
                catch (Exception ex) { Log("Hata raporu kopyalanamadi: " + Ortak.HataDetayi(ex)); }
                btnKopyala.Text = ok ? "Kopyalandi" : "Kopyalanamadi";
                var t = new System.Windows.Forms.Timer { Interval = 2500 };
                t.Tick += delegate { t.Dispose(); if (!btnKopyala.IsDisposed) btnKopyala.Text = "Panoya kopyala"; };
                t.Start();
            };
            btnYenile.Text = "Yenile"; btnYenile.Width = 100; btnYenile.Click += delegate { Yenile(); };
            alt.Controls.Add(btnKapat); alt.Controls.Add(btnKopyala); alt.Controls.Add(btnYenile);

            Controls.Add(metin); Controls.Add(bilgi); Controls.Add(alt);
            CancelButton = btnKapat;
        }

        public void Yenile()
        {
            try { metin.Text = HataRaporuMetni(); }
            catch (Exception ex) { metin.Text = "Rapor hazirlanamadi: " + Ortak.HataDetayi(ex); }
            metin.SelectionStart = 0; metin.SelectionLength = 0;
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
        readonly Button btnTara = new Button(), btnBaglan = new Button(), btnKapat = new Button();
        readonly ListBox liste = new ListBox();
        readonly ProgressBar bar = new ProgressBar();
        readonly Label lblDurum = new Label();
        volatile bool iptal, calisiyor;
        readonly bool otomatik;

        public BaglantiFormu(bool otomatik)
        {
            this.otomatik = otomatik;
            Text = "Print360 - Sunucu Baglantisi";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(520, 410);
            try { Icon = SimgeYukle(); } catch { }

            var bilgi = new Label { Text = "Print360 sunucusu ve portu otomatik taranir. Bulunamazsa adresi ve portu asagiya yazip "
                                         + "\"Baglan ve kaydet\" deyin. Buradaki port RDP portu DEGIL, Print360 panel portudur." };
            bilgi.SetBounds(14, 12, 492, 34);
            var lblA = new Label { Text = "Sunucu adresi (bos = tumunu tara):" };
            lblA.SetBounds(14, 54, 300, 18);
            txtAdres.SetBounds(14, 74, 360, 24);
            var lblP = new Label { Text = "Port (bos = tara):" };
            lblP.SetBounds(386, 54, 120, 18);
            txtPort.SetBounds(386, 74, 120, 24);
            chkTam.Text = "Bulunamazsa tum portlari tara (makine basina yaklasik 2,5 dk)";
            chkTam.Checked = true;
            chkTam.SetBounds(14, 104, 492, 22);
            btnTara.Text = "Tara"; btnTara.SetBounds(14, 132, 100, 30);
            btnBaglan.Text = "Baglan ve kaydet"; btnBaglan.SetBounds(122, 132, 140, 30);
            bar.SetBounds(14, 172, 492, 16);
            lblDurum.SetBounds(14, 192, 492, 36);
            var lblL = new Label { Text = "Bulunan sunucular:" };
            lblL.SetBounds(14, 232, 300, 18);
            liste.SetBounds(14, 252, 492, 90);
            chkSorma.Text = "Acilista bu pencereyi bir daha acma";
            chkSorma.SetBounds(14, 370, 330, 24);
            btnKapat.Text = "Kapat"; btnKapat.SetBounds(406, 366, 100, 30);
            Controls.AddRange(new Control[] { bilgi, lblA, txtAdres, lblP, txtPort, chkTam, btnTara, btnBaglan, bar, lblDurum, lblL, liste, chkSorma, btnKapat });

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
                    else if (bulunan == 0) lblDurum.Text = "Print360 sunucusu bulunamadi. Sunucunun acik oldugunu kontrol edin ya da adresi ve portu elle yazip \"Baglan ve kaydet\" deyin.";
                    else if (bulunan == 1 && otomatik) Kaydet(sonuc);
                    else lblDurum.Text = bulunan + " sunucu bulundu. Listeden secip \"Baglan ve kaydet\" deyin.";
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
                Durum("Taranacak makine yok: RDP oturumu ya da VPN gorunmuyor. Sunucu adresini yazin.");
                return 0;
            }
            var bulunan = new List<string>();
            int tek;
            var portlar = int.TryParse(portMetin, out tek) ? new List<int> { tek }
                        : RdpAlgilama.HizliPortlar(RdpAlgilama.GecerliPort(cfg.ContainsKey("Port") ? cfg["Port"] : "", rdp));
            Durum(hedefler.Count + " makinede " + portlar.Count + " port taraniyor...");
            foreach (var u in HizliTara(hedefler, portlar, () => iptal)) { bulunan.Add(u); Bulundu(u); }

            if (bulunan.Count == 0 && tam && !iptal && !int.TryParse(portMetin, out tek))
            {
                var derin = dogrudan.Concat(tailscale).Distinct().Take(TamTaramaMakineSiniri).ToList();
                Arayuzde(delegate { bar.Style = ProgressBarStyle.Blocks; bar.Maximum = 65535; bar.Value = 0; });
                foreach (var h in derin)
                {
                    if (iptal) break;
                    string hh = h;
                    Durum(hh + ": tum portlar taraniyor...");
                    Arayuzde(delegate { bar.Value = 0; });
                    string u = HostTara(hh, Enumerable.Range(1, 65535), () => iptal,
                        n => Arayuzde(delegate { bar.Value = Math.Min(n, 65535); lblDurum.Text = hh + ": tum portlar taraniyor (" + n + " / 65535)"; }));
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
                MessageBox.Show(this, "Sunucu adresini yazin ya da once tarayin.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string pm = txtPort.Text.Trim().Length > 0 ? txtPort.Text.Trim() : adresPort;
            int port = 0;
            if (pm.Length > 0 && (!int.TryParse(pm, out port) || port < 1 || port > 65535))
            {
                MessageBox.Show(this, "Port 1-65535 arasinda bir sayi olmali.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (port > 0 && RdpPortlari().Contains(port))
            {
                MessageBox.Show(this, port + " bu bilgisayarin kullandigi bir RDP portu. Buraya Print360 panel portu yazilmalidir "
                    + "(varsayilan 8443). Bilmiyorsaniz portu bos birakin, taransin.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            btnBaglan.Enabled = false;
            Durum("Baglanti deneniyor: " + host + (port > 0 ? ":" + port : "") + " ...");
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
                    if (p == 0) { lblDurum.Text = h + " uzerinde Print360 bulunamadi. Portu yazin ya da \"Tara\" ile tum portlara baktirin."; return; }
                    var c = MessageBox.Show(this, h + ":" + p + " Print360 olarak yanit vermedi (kapali, engelli ya da baska bir servis).\r\n\r\nYine de kaydedilsin mi?",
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
                lblDurum.Text = "Kaydedildi: " + url + ". Istemci bu adrese baglaniyor; durum penceresinden izleyebilirsiniz.";
            }
            catch (Exception ex)
            {
                lblDurum.Text = "Kaydedilemedi: " + ex.Message;
                Log("BAGLANTI KAYDEDILEMEDI: " + url + " | " + Ortak.HataDetayi(ex));
            }
        }
    }
}
